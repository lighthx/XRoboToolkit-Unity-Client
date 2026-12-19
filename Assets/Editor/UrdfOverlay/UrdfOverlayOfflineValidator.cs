using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using XRoboToolkit.UrdfOverlay;

/// <summary>
/// Headset-free / robot-free end-to-end validator for the URDF calibration overlay.
///
/// Default mode (no environment): takes a CALIB_BUNDLE JSON (XRBT_CALIB_BUNDLE_JSON or the bundled
/// sample), synthesizes a protocol v1.1 stream (Type B on IDR + Type A every frame) including a
/// calibration hot switch to a bundle with an injected +1 deg head-camera yaw error, pushes every AU
/// through the same SEI -> PTS binding -> CALIB_BUNDLE cache -> FK -> projection pipeline used on the
/// headset, renders the overlays to PNGs and asserts:
///   - bundle A frames draw with "run-... · PASS", frames referencing a not-yet-received hash wait,
///     bundle B frames draw after its IDR, calib_available=0 frames clear the overlay;
///   - Type B de-duplication (each hash inflated once);
///   - projected pixel displacement between A and B matches the injected extrinsic error
///     (fx * tan(1 deg) ~ 10.6 px horizontally, negligible vertically).
///
/// Capture mode (XRBT_SEI_CAPTURE=path): replays a recorded [u32_be len][AU] stream (e.g. captured
/// from the robot / replay pusher with scripts/pico/record_sei_stream.py) through the same pipeline
/// and reports per-frame overlay state, rendering the last frame of every calibration.
///
/// Outputs go to Builds/UrdfOverlayOffline (override with XRBT_URDF_OFFLINE_OUT).
/// Run: Unity -batchmode -executeMethod UrdfOverlayOfflineValidator.Run
/// </summary>
public static class UrdfOverlayOfflineValidator
{
    public const uint PerturbedHash = 0x0FF5E7ABu;
    public const string PerturbedVersion = "run-offset-1deg";
    public const double InjectedYawRad = Math.PI / 180.0;

    [MenuItem("Tools/Validation/URDF Overlay Offline E2E Validator")]
    public static void Run()
    {
        try
        {
            string capture = Environment.GetEnvironmentVariable("XRBT_SEI_CAPTURE");
            string summary = string.IsNullOrWhiteSpace(capture) ? RunSynthetic() : RunCapture(capture.Trim());
            Debug.Log($"URDF_OVERLAY_OFFLINE_E2E=PASS {summary}");
        }
        catch (Exception exception)
        {
            throw new BuildFailedException($"URDF overlay offline E2E failed: {exception}");
        }
    }

    private static string OutputDir()
    {
        string configured = Environment.GetEnvironmentVariable("XRBT_URDF_OFFLINE_OUT");
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Builds", "UrdfOverlayOffline")
            : Path.GetFullPath(configured);
    }

    private static string LoadBundleJson(out string source)
    {
        string path = Environment.GetEnvironmentVariable("XRBT_CALIB_BUNDLE_JSON");
        if (!string.IsNullOrWhiteSpace(path))
        {
            source = Path.GetFullPath(path.Trim());
            return File.ReadAllText(source);
        }
        source = "Assets/Editor/UrdfOverlay/TestData/sample_calib_bundle.json";
        return UrdfOverlayTestUtil.LoadSampleBundleJson();
    }

    // ------------------------------------------------------------------------------------- synthetic

    private enum Expect
    {
        BundleA,
        Waiting,
        BundleB,
        Cleared,
    }

    public static string RunSynthetic()
    {
        UrdfOverlayTestUtil.Counter t = new UrdfOverlayTestUtil.Counter("OFFLINE");
        string jsonA = LoadBundleJson(out string source);
        CalibrationBundle bundleA = CalibrationBundleParser.Parse(jsonA);
        t.Check(bundleA.Available, $"bundle {source} available");
        uint hashA = bundleA.CalibHash32 != 0 ? bundleA.CalibHash32 : 0x12345678u;
        string jsonB = UrdfOverlayTestUtil.BuildPerturbedBundleJson(jsonA, InjectedYawRad, PerturbedHash, PerturbedVersion);
        int jointCount = bundleA.SeiJointNames.Count;
        int port = bundleA.Cameras.Count > 0 ? bundleA.Cameras[0].Port : 12345;

        SeiFrameBinder binder = new SeiFrameBinder();
        CalibBundleSeiIngestor ingestor = new CalibBundleSeiIngestor();
        CalibrationBundleCache cache = new CalibrationBundleCache();
        CalibrationOverlayBuilder builder = new CalibrationOverlayBuilder();
        OverlayFrame frame = new OverlayFrame();
        string outDir = OutputDir();
        Directory.CreateDirectory(outDir);

        byte[] typeBA = CalibBundleSei.BuildBody(CalibBundleSei.EncodingGzipJson, hashA, jsonA);
        byte[] typeBB = CalibBundleSei.BuildBody(CalibBundleSei.EncodingGzipJson, PerturbedHash, jsonB);
        int okA = 0, okB = 0, waiting = 0, cleared = 0;
        OverlayFrame lastA = null, lastB = null;
        StringBuilder timeline = new StringBuilder();
        Expect previous = Expect.BundleA;

        for (ulong seq = 1; seq <= 110; seq++)
        {
            bool idr = seq % 30 == 1;
            Expect expect = seq < 50 ? Expect.BundleA : seq < 61 ? Expect.Waiting : seq < 91 ? Expect.BundleB : Expect.Cleared;
            uint frameHash = expect == Expect.BundleA ? hashA : expect == Expect.Cleared ? 0u : PerturbedHash;
            byte flags = (byte)(expect == Expect.Cleared ? 0x03 : 0x07);
            byte[] typeB = !idr || expect == Expect.Cleared ? null : (expect == Expect.BundleA ? typeBA : typeBB);
            float[] positions = new float[jointCount];
            for (int j = 0; j < jointCount; j++)
            {
                positions[j] = (float)(0.25 * Math.Sin(seq * 0.05 + j));
            }
            byte[] au = UrdfOverlayTestUtil.BuildAccessUnit(
                H264SeiCodec.BuildBody(flags, (ushort)port, frameHash, seq, (long)seq * 16_666_667L, 0, positions),
                typeB,
                idr);

            // Decoder input side (same order as the Java client thread): Type B ingest, then PTS binding.
            H264SeiCodec.AccessUnitSei sei = H264SeiCodec.ParseAll(au, 0, au.Length);
            if (ingestor.Ingest(sei, out uint newHash, out string newJson))
            {
                t.Check(cache.Install(newHash, newJson), $"install bundle 0x{newHash:x8}");
            }
            long pts = binder.OnAccessUnit(au, 0, au.Length);
            FrameJointMeta meta = binder.OnFrameRendered(pts);
            OverlayBuildResult result = CalibrationOverlayController.Evaluate(meta, cache, port, builder, frame, out string badge);

            switch (expect)
            {
                case Expect.BundleA:
                    t.Check(result == OverlayBuildResult.Ok && frame.Lines.Count > 0, $"frame {seq}: bundle A overlay");
                    t.Check(badge == bundleA.FormatBadge(), $"frame {seq}: badge '{badge}'");
                    okA++;
                    lastA = Clone(frame);
                    break;
                case Expect.Waiting:
                    t.Check(result == OverlayBuildResult.NoBundle && frame.Lines.Count == 0 && badge == CalibrationOverlayController.BadgeWaitingBundle,
                        $"frame {seq}: new hash before its IDR waits (no stale overlay)");
                    waiting++;
                    break;
                case Expect.BundleB:
                    t.Check(result == OverlayBuildResult.Ok && frame.Lines.Count > 0, $"frame {seq}: bundle B overlay");
                    t.Check(badge == $"{PerturbedVersion} · FAIL", $"frame {seq}: hot-switched badge '{badge}'");
                    okB++;
                    lastB = Clone(frame);
                    break;
                case Expect.Cleared:
                    t.Check(result == OverlayBuildResult.BundleUnavailable && frame.Lines.Count == 0 &&
                            badge == CalibrationOverlayController.BadgeNotAvailable,
                        $"frame {seq}: calib_available=0 clears overlay");
                    cleared++;
                    break;
            }
            if (expect != previous || seq == 1)
            {
                timeline.Append($"seq={seq}:{expect}:{badge}; ");
                previous = expect;
            }
        }

        t.Check(ingestor.Decoded == 2, $"each CALIB_BUNDLE inflated exactly once (decoded={ingestor.Decoded})");
        t.Check(ingestor.Deduped >= 1, $"repeated IDR bundles de-duplicated in O(1) (deduped={ingestor.Deduped})");
        t.Check(ingestor.Clears == 1, "one clear transition");

        // Extrinsic hot-switch displacement in the first view of the port.
        CalibrationBundle bundleB = CalibrationBundleParser.Parse(jsonB);
        float[] pose = new float[jointCount];
        Displacement d = MeasureDisplacement(bundleA, bundleB, port, pose);
        CameraDef camera = bundleA.FindCamera(port);
        double fx = camera.Views[0].K[0];
        double expectedShift = fx * Math.Tan(InjectedYawRad);
        t.Check(d.Count >= 3, $"enough joints visible to measure displacement ({d.Count})");
        t.Near(d.MeanDu, expectedShift, expectedShift * 0.25, "hot-switch +1 deg yaw shifts projections right by ~fx*tan(1deg)");
        t.Check(Math.Abs(d.MeanDv) < 2.5, $"vertical shift negligible ({d.MeanDv:F3} px)");
        t.Check(d.MinDu > 0.5 * expectedShift, $"every visible joint moves (min du {d.MinDu:F2} px)");

        // Renders (Unity UI orientation: PNG row 0 is the bottom, like the overlay graphic).
        CameraViewDef v0 = camera.Views[0];
        int texW = camera.StereoSbs ? v0.Width * 2 : v0.Width;
        int texH = v0.Height;
        List<string> images = new List<string>
        {
            UrdfOverlayTestUtil.WritePng(UrdfOverlayTestUtil.Rasterize(lastA, texW, texH, new Color32(28, 30, 36, 255)), outDir, $"overlay_{port}_bundleA.png"),
            UrdfOverlayTestUtil.WritePng(UrdfOverlayTestUtil.Rasterize(lastB, texW, texH, new Color32(28, 30, 36, 255)), outDir, $"overlay_{port}_bundleB_offset.png"),
            UrdfOverlayTestUtil.WritePng(RenderDiff(bundleA, bundleB, port, pose, texW, texH), outDir, $"overlay_{port}_hot_switch_diff.png"),
        };
        foreach (CameraDef cam in bundleA.Cameras.Where(c => c.Port != port))
        {
            builder.SetBundle(bundleA);
            builder.BuildWithPositions(cam.Port, pose, frame);
            int w = cam.StereoSbs ? cam.Views[0].Width * 2 : cam.Views[0].Width;
            images.Add(UrdfOverlayTestUtil.WritePng(UrdfOverlayTestUtil.Rasterize(frame, w, cam.Views[0].Height, new Color32(28, 30, 36, 255)), outDir,
                $"overlay_{cam.Port}_bundleA.png"));
            t.Check(frame.Status == OverlayBuildResult.Ok.ToString(), $"port {cam.Port} renders ({frame.Status})");
        }

        string report = Path.Combine(outDir, "report.json");
        File.WriteAllText(report, "{\n" +
            $"  \"mode\": \"synthetic\",\n  \"bundle_source\": {OverlayJson.Escape(source)},\n" +
            $"  \"port\": {port},\n  \"frames_bundle_a\": {okA},\n  \"frames_waiting_idr\": {waiting},\n" +
            $"  \"frames_bundle_b\": {okB},\n  \"frames_cleared\": {cleared},\n" +
            $"  \"type_b_decoded\": {ingestor.Decoded},\n  \"type_b_deduped\": {ingestor.Deduped},\n" +
            $"  \"injected_yaw_deg\": 1.0,\n  \"expected_du_px\": {F(expectedShift)},\n" +
            $"  \"measured_mean_du_px\": {F(d.MeanDu)},\n  \"measured_mean_dv_px\": {F(d.MeanDv)},\n" +
            $"  \"measured_min_du_px\": {F(d.MinDu)},\n  \"measured_max_du_px\": {F(d.MaxDu)},\n  \"joints_measured\": {d.Count},\n" +
            $"  \"timeline\": {OverlayJson.Escape(timeline.ToString().Trim())},\n" +
            $"  \"images\": [{string.Join(", ", images.Select(OverlayJson.Escape))}],\n  \"checks\": {t.Checks}\n}}\n");

        return $"checks={t.Checks} frames(A={okA},wait={waiting},B={okB},clear={cleared}) " +
               $"typeB(decoded={ingestor.Decoded},deduped={ingestor.Deduped}) " +
               $"hot_switch_du={d.MeanDu:F2}px(expected {expectedShift:F2}) dv={d.MeanDv:F2}px report={report}";
    }

    private struct Displacement
    {
        public int Count;
        public double MeanDu, MeanDv, MinDu, MaxDu;
    }

    private static Displacement MeasureDisplacement(CalibrationBundle a, CalibrationBundle b, int port, float[] pose)
    {
        Dictionary<string, Vector2> pa = ProjectLinks(a, port, pose);
        Dictionary<string, Vector2> pb = ProjectLinks(b, port, pose);
        Displacement d = new Displacement { MinDu = double.MaxValue, MaxDu = double.MinValue };
        foreach (KeyValuePair<string, Vector2> kv in pa)
        {
            if (!pb.TryGetValue(kv.Key, out Vector2 other))
            {
                continue;
            }
            double du = other.x - kv.Value.x;
            double dv = other.y - kv.Value.y;
            d.Count++;
            d.MeanDu += du;
            d.MeanDv += dv;
            d.MinDu = Math.Min(d.MinDu, du);
            d.MaxDu = Math.Max(d.MaxDu, du);
        }
        if (d.Count > 0)
        {
            d.MeanDu /= d.Count;
            d.MeanDv /= d.Count;
        }
        return d;
    }

    /// <summary>Pixel projections (first view of the port) of every skeleton link that lands inside the image.</summary>
    private static Dictionary<string, Vector2> ProjectLinks(CalibrationBundle bundle, int port, float[] pose)
    {
        Dictionary<string, Vector2> result = new Dictionary<string, Vector2>();
        CameraViewDef view = bundle.FindCamera(port).Views[0];
        UrdfForwardKinematics fk = new UrdfForwardKinematics(bundle);
        fk.Compute(pose);
        if (!CameraProjectionModel.TryCreate(view, out CameraProjectionModel model, out string error))
        {
            throw new InvalidOperationException(error);
        }
        fk.TryGetLinkPose(view.OpticalLink, out RigidTransform worldFromOptical);
        RigidTransform cameraFromWorld = worldFromOptical.Inverse();
        foreach (string link in bundle.SkeletonEdges.SelectMany(e => new[] { e.FromLink, e.ToLink }).Distinct())
        {
            if (fk.TryGetLinkPose(link, out RigidTransform pose3) &&
                model.TryProjectCameraPoint(cameraFromWorld.TransformPoint(pose3.Translation), out double u, out double v) &&
                u >= 0 && v >= 0 && u <= model.Width && v <= model.Height)
            {
                result[link] = new Vector2((float)u, (float)v);
            }
        }
        return result;
    }

    private static Texture2D RenderDiff(CalibrationBundle a, CalibrationBundle b, int port, float[] pose, int w, int h)
    {
        CalibrationOverlayBuilder ba = new CalibrationOverlayBuilder();
        CalibrationOverlayBuilder bb = new CalibrationOverlayBuilder();
        ba.SetBundle(a);
        bb.SetBundle(b);
        OverlayFrame fa = new OverlayFrame();
        OverlayFrame fb = new OverlayFrame();
        ba.BuildWithPositions(port, pose, fa);
        bb.BuildWithPositions(port, pose, fb);
        OverlayFrame merged = new OverlayFrame();
        merged.Lines.AddRange(fa.Lines.Select(l => { l.Color = new Color(0.2f, 1f, 0.3f, 1f); return l; }));
        merged.Lines.AddRange(fb.Lines.Select(l => { l.Color = new Color(1f, 0.25f, 0.25f, 1f); return l; }));
        return UrdfOverlayTestUtil.Rasterize(merged, w, h, new Color32(12, 12, 16, 255));
    }

    private static OverlayFrame Clone(OverlayFrame f)
    {
        OverlayFrame c = new OverlayFrame { ViewsRendered = f.ViewsRendered, Status = f.Status };
        c.Lines.AddRange(f.Lines);
        c.Points.AddRange(f.Points);
        return c;
    }

    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------------------------- capture

    /// <summary>Replays a recorded [u32_be len][Annex-B AU] stream through the headset pipeline.</summary>
    public static string RunCapture(string capturePath)
    {
        byte[] data = File.ReadAllBytes(capturePath);
        string portText = Environment.GetEnvironmentVariable("XRBT_SEI_CAPTURE_PORT");
        int port = int.TryParse(portText, out int parsedPort) ? parsedPort : 0;
        string extraBundle = Environment.GetEnvironmentVariable("XRBT_CALIB_BUNDLE_JSON");

        SeiFrameBinder binder = new SeiFrameBinder();
        CalibBundleSeiIngestor ingestor = new CalibBundleSeiIngestor();
        CalibrationBundleCache cache = new CalibrationBundleCache();
        if (!string.IsNullOrWhiteSpace(extraBundle))
        {
            CalibrationBundle preload = CalibrationBundleParser.Parse(File.ReadAllText(extraBundle));
            cache.Install(preload.CalibHash32, File.ReadAllText(extraBundle));
        }
        CalibrationOverlayBuilder builder = new CalibrationOverlayBuilder();
        OverlayFrame frame = new OverlayFrame();
        Dictionary<OverlayBuildResult, int> histogram = new Dictionary<OverlayBuildResult, int>();
        Dictionary<uint, OverlayFrame> lastFrameByHash = new Dictionary<uint, OverlayFrame>();
        HashSet<string> badges = new HashSet<string>();
        int aus = 0, seiFrames = 0, keyframes = 0;
        ulong lastSeq = 0;
        int seqGaps = 0;
        int offset = 0;
        while (offset + 4 <= data.Length)
        {
            int len = (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];
            offset += 4;
            if (len <= 0 || offset + len > data.Length)
            {
                break;
            }
            H264SeiCodec.AccessUnitSei sei = H264SeiCodec.ParseAll(data, offset, len);
            if (ingestor.Ingest(sei, out uint hash, out string json))
            {
                cache.Install(hash, json);
            }
            keyframes += H264SeiCodec.ContainsKeyframe(data, offset, len) ? 1 : 0;
            long pts = binder.OnAccessUnit(data, offset, len);
            FrameJointMeta meta = binder.OnFrameRendered(pts);
            offset += len;
            aus++;
            if (meta.HasSei)
            {
                seiFrames++;
                if (port == 0)
                {
                    port = meta.Port;
                }
                if (lastSeq != 0 && meta.FrameSeq != lastSeq + 1)
                {
                    seqGaps++;
                }
                lastSeq = meta.FrameSeq;
            }
            OverlayBuildResult result = CalibrationOverlayController.Evaluate(meta, cache, port, builder, frame, out string badge);
            histogram[result] = histogram.TryGetValue(result, out int n) ? n + 1 : 1;
            badges.Add(badge);
            if (result == OverlayBuildResult.Ok)
            {
                lastFrameByHash[meta.CalibHash32] = Clone(frame);
            }
        }

        string outDir = OutputDir();
        Directory.CreateDirectory(outDir);
        List<string> images = new List<string>();
        foreach (KeyValuePair<uint, OverlayFrame> kv in lastFrameByHash)
        {
            cache.TryGet(kv.Key, out CalibrationBundle bundle);
            CameraDef cam = bundle?.FindCamera(port);
            int w = cam != null ? (cam.StereoSbs ? cam.Views[0].Width * 2 : cam.Views[0].Width) : 1280;
            int h = cam != null ? cam.Views[0].Height : 720;
            images.Add(UrdfOverlayTestUtil.WritePng(UrdfOverlayTestUtil.Rasterize(kv.Value, w, h, new Color32(28, 30, 36, 255)), outDir,
                $"capture_{port}_0x{kv.Key:x8}.png"));
        }
        string hist = string.Join(", ", histogram.Select(kv => $"{OverlayJson.Escape(kv.Key.ToString())}: {kv.Value}"));
        string report = Path.Combine(outDir, "capture_report.json");
        File.WriteAllText(report, "{\n" +
            $"  \"mode\": \"capture\",\n  \"capture\": {OverlayJson.Escape(Path.GetFullPath(capturePath))},\n  \"port\": {port},\n" +
            $"  \"access_units\": {aus},\n  \"sei_frames\": {seiFrames},\n  \"keyframes\": {keyframes},\n  \"frame_seq_gaps\": {seqGaps},\n" +
            $"  \"type_b_decoded\": {ingestor.Decoded},\n  \"type_b_deduped\": {ingestor.Deduped},\n  \"type_b_rejected\": {ingestor.Rejected},\n" +
            $"  \"type_b_last_error\": {OverlayJson.Escape(ingestor.LastError)},\n  \"calib_clears\": {ingestor.Clears},\n" +
            $"  \"overlay_results\": {{{hist}}},\n  \"badges\": [{string.Join(", ", badges.Select(OverlayJson.Escape))}],\n" +
            $"  \"images\": [{string.Join(", ", images.Select(OverlayJson.Escape))}]\n}}\n");
        if (aus == 0)
        {
            throw new InvalidOperationException($"capture {capturePath} contains no access units");
        }
        return $"capture aus={aus} sei={seiFrames} typeB={ingestor.Decoded} results=[{hist}] report={report}";
    }
}
