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
/// Real G1 offline re-run of the 3D mesh overlay: replays the recorded protocol v1.1 streams
/// (normal + injected calibration) through the headset SEI -> CALIB_BUNDLE cache -> C# FK pipeline,
/// renders the per-side arm mask with the real UrdfGhostMesh shader (GPU, OpenCV distortion in the vertex
/// shader), the unified silhouette with UrdfSilhouetteComposite, adds the centerline / joint-marker layer and
/// composites everything over the decoded frame-0 images.
///
/// Inputs (XRBT_URDF_INTEROP_DIR): normal/ and injected/ (port_1234x.bin + calib_bundle.json),
/// head_frame0.png, left_wrist_frame0.png, right_wrist_frame0.png.
/// Outputs (XRBT_URDF_3D_OUT/raw): per variant/port overlay RGBA + composite PNGs, skeleton-fallback
/// composites, metrics.json (GPU vs CPU projection agreement, culling, Dex1 finger values, diagonal
/// line check). scripts/pico/compose_overlay_3d_comparison.py lays out the final comparison sheets.
/// Requires a GPU (run without -nographics).
/// Run: Unity -batchmode -projectPath . -executeMethod UrdfMeshOverlayComparison.Run -quit
/// </summary>
public static class UrdfMeshOverlayComparison
{
    private static readonly int[] Ports = { 12345, 12346, 12347 };
    private static readonly string[] Variants = { "normal", "injected" };

    [MenuItem("Tools/Validation/URDF 3D Mesh Overlay Real-G1 Comparison")]
    public static void Run()
    {
        try
        {
            Debug.Log("URDF_MESH_OVERLAY_COMPARISON=PASS " + Render());
        }
        catch (Exception exception)
        {
            throw new BuildFailedException($"URDF 3D overlay comparison failed: {exception}");
        }
    }

    private static string RequireEnv(string name)
    {
        string value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"{name} is not set");
        }
        return Path.GetFullPath(value.Trim());
    }

    private static string BaseImageFor(int port)
    {
        switch (port)
        {
            case 12345:
                return "head_frame0.png";
            case 12346:
                return "left_wrist_frame0.png";
            default:
                return "right_wrist_frame0.png";
        }
    }

    public static string Render()
    {
        if (!UrdfMeshOverlayTestKit.HasGpu)
        {
            throw new InvalidOperationException("a GPU device is required (do not pass -nographics)");
        }
        string inputDir = RequireEnv("XRBT_URDF_INTEROP_DIR");
        string outDir = Path.Combine(RequireEnv("XRBT_URDF_3D_OUT"), "raw");
        Directory.CreateDirectory(outDir);

        UrdfMeshLibrary.ResetShared();
        if (!UrdfMeshOverlayRenderer.TryCreate(out UrdfMeshOverlayRenderer renderer, out string error))
        {
            throw new InvalidOperationException(error);
        }

        StringBuilder metrics = new StringBuilder();
        metrics.Append("{\n  \"graphics_device\": ").Append(OverlayJson.Escape(SystemInfo.graphicsDeviceType.ToString()))
            .Append(",\n  \"uv_starts_at_top\": ").Append(SystemInfo.graphicsUVStartsAtTop ? "true" : "false")
            .Append(",\n  \"reversed_z\": ").Append(SystemInfo.usesReversedZBuffer ? "true" : "false")
            .Append(",\n  \"mesh_links\": ").Append(renderer.Library.Items.Count)
            .Append(",\n  \"mesh_unique_triangles\": ").Append(renderer.Library.UniqueTriangles)
            .Append(",\n  \"render_groups\": [").Append(string.Join(", ", UrdfMeshGroups.DefaultRenderGroups.Select(OverlayJson.Escape))).Append("]")
            .Append(",\n  \"runs\": [\n");
        List<string> runs = new List<string>();
        Dictionary<string, Vector2> dex1Centroids = new Dictionary<string, Vector2>();
        string summary = string.Empty;
        try
        {
            foreach (string variant in Variants)
            {
                foreach (int port in Ports)
                {
                    runs.Add(RenderOne(inputDir, outDir, variant, port, renderer, dex1Centroids, ref summary));
                }
            }
        }
        finally
        {
            renderer.Dispose();
        }
        metrics.Append(string.Join(",\n", runs)).Append("\n  ],\n  \"dex1_base_shift_px\": {");
        List<string> shifts = new List<string>();
        foreach (string key in dex1Centroids.Keys.Where(k => k.StartsWith("normal|", StringComparison.Ordinal)).ToList())
        {
            string other = "injected|" + key.Substring("normal|".Length);
            if (dex1Centroids.TryGetValue(other, out Vector2 b))
            {
                Vector2 a = dex1Centroids[key];
                shifts.Add($"{OverlayJson.Escape(key.Substring(7))}: {{\"du\": {F(b.x - a.x)}, \"dv\": {F(b.y - a.y)}, \"d\": {F((b - a).magnitude)}}}");
            }
        }
        metrics.Append(string.Join(", ", shifts)).Append("}\n}\n");
        string metricsPath = Path.Combine(outDir, "metrics.json");
        File.WriteAllText(metricsPath, metrics.ToString());
        return summary + $" metrics={metricsPath}";
    }

    private static string RenderOne(
        string inputDir,
        string outDir,
        string variant,
        int port,
        UrdfMeshOverlayRenderer renderer,
        Dictionary<string, Vector2> dex1Centroids,
        ref string summary)
    {
        UrdfMeshOverlayTestKit.ReplayedFrame replay = UrdfMeshOverlayTestKit.ReplayFirstValidFrame(Path.Combine(inputDir, variant, $"port_{port}.bin"));
        CalibrationOverlayBuilder builder = new CalibrationOverlayBuilder { EmitSkeleton = false };
        OverlayFrame frame = new OverlayFrame();
        OverlayBuildResult result = CalibrationOverlayController.Evaluate(replay.Meta, replay.Cache, port, builder, frame, out string badge);
        if (result != OverlayBuildResult.Ok)
        {
            throw new InvalidOperationException($"{variant}:{port} overlay result {result}");
        }
        if (!renderer.Render(builder, port))
        {
            throw new InvalidOperationException($"{variant}:{port} mesh render produced no view");
        }
        RenderTexture rt = renderer.Target;
        Color32[] overlay = UrdfMeshOverlayTestKit.Readback(rt);
        Color32[] mask = UrdfMeshOverlayTestKit.Readback(renderer.MaskTarget);
        UrdfMeshOverlayTestKit.WritePng(mask, rt.width, rt.height, outDir, $"{variant}_{port}_mask.png");
        Vector2 outlinePx = renderer.LastOutlinePx;
        int seamRadius = (int)Math.Ceiling(outlinePx.x + 1.2 * outlinePx.y) + 2;
        int seams = UrdfMeshOverlayTestKit.CountInteriorSeams(mask, overlay, rt.width, rt.height, seamRadius, out int interiorPx);
        Color32[] background = UrdfMeshOverlayTestKit.LoadPng(Path.Combine(inputDir, BaseImageFor(port)), out int bw, out int bh);
        if (bw != rt.width || bh != rt.height)
        {
            throw new InvalidOperationException($"{variant}:{port} base image {bw}x{bh} != overlay RT {rt.width}x{rt.height}");
        }
        string overlayPng = UrdfMeshOverlayTestKit.WritePng(overlay, rt.width, rt.height, outDir, $"{variant}_{port}_overlay_rgba.png");
        // Active arm / gripper joint markers (same C# FK + OpenCV projection + clipping as the headset UI layer).
        UrdfJointMarkerSet markerSet = new UrdfJointMarkerSet();
        markerSet.Bind(replay.Bundle, UrdfJointMarkerSet.LinkGroupsFrom(renderer.Library));
        int markerCount = markerSet.Build(builder, replay.Bundle.FindCamera(port));
        if (markerSet.Joints.Any(j => !UrdfJointMarkerSet.IsMarkerGroup(j.Group)))
        {
            throw new InvalidOperationException($"{variant}:{port} joint marker outside arm/gripper groups");
        }
        Color32[] overlayWithMarkers = UrdfMeshOverlayTestKit.WithJointMarkers(overlay, rt.width, rt.height, markerSet.Markers, markerSet.Segments);
        UrdfMeshOverlayTestKit.WritePng(overlayWithMarkers, rt.width, rt.height, outDir, $"{variant}_{port}_overlay_markers_rgba.png");
        string compositePng = UrdfMeshOverlayTestKit.WritePng(UrdfMeshOverlayTestKit.AlphaOver(background, overlayWithMarkers), rt.width, rt.height, outDir,
            $"{variant}_{port}_composite.png");

        // GPU (vertex shader) vs CPU (CameraProjectionModel) agreement on every gripper / wrist vertex.
        CameraDef camera = replay.Bundle.FindCamera(port);
        UrdfForwardKinematics fk = builder.Kinematics;
        int projected = 0, covered = 0, coverage = 0, outlinePixels = 0;
        foreach (Color32 c in mask)
        {
            coverage += c.a > 0 ? 1 : 0;
        }
        foreach (Color32 c in overlay)
        {
            outlinePixels += c.a >= 200 ? 1 : 0;
        }
        List<string> viewStats = new List<string>();
        foreach (CameraViewDef view in camera.Views)
        {
            builder.TryGetModel(view, out CameraProjectionModel model);
            fk.TryGetLinkPose(view.OpticalLink, out RigidTransform worldFromOptical);
            RigidTransform cameraFromWorld = worldFromOptical.Inverse();
            foreach (UrdfMeshRenderItem item in renderer.Library.Items)
            {
                if (!fk.TryGetLinkPose(item.LinkName, out RigidTransform worldFromLink))
                {
                    continue;
                }
                RigidTransform cameraFromMesh = cameraFromWorld * worldFromLink * item.VisualOrigin;
                double su = 0, sv = 0;
                int n = 0;
                float[] p = item.Data.Positions;
                for (int i = 0; i < p.Length; i += 3)
                {
                    Vec3d pc = cameraFromMesh.TransformPoint(new Vec3d(p[i] * item.Scale[0], p[i + 1] * item.Scale[1], p[i + 2] * item.Scale[2]));
                    if (!model.TryProjectOverlayPoint(pc, out double u, out double v) || u < 2 || v < 2 || u > model.Width - 3 || v > model.Height - 3)
                    {
                        continue;
                    }
                    projected++;
                    if (UrdfMeshOverlayTestKit.AlphaAt(mask, rt.width, rt.height, view, u, v) > 0)
                    {
                        covered++;
                    }
                    su += u;
                    sv += v;
                    n++;
                }
                if (n > 50 && item.LinkName.EndsWith("dex1_base_link", StringComparison.Ordinal))
                {
                    dex1Centroids[$"{variant}|{port}:{view.Eye}:{item.LinkName}"] = new Vector2((float)(su / n), (float)(sv / n));
                }
            }
            viewStats.Add(OverlayJson.Escape(view.Eye));
        }
        double agreement = projected > 0 ? (double)covered / projected : 0;

        // Dex1 finger fit against the real black fingers (dark pixels of the decoded frame): the legacy
        // motor-radian fallback vs. the pre-fix behaviour (finger sei_index = -1 -> q = 0 m).
        string fingerFit = "null";
        if (port != 12345)
        {
            float[] legacy = (float[])replay.Meta.Positions.Clone();
            foreach (string motor in new[] { "left_dex1_motor_joint", "right_dex1_motor_joint" })
            {
                int mi = replay.Bundle.SeiJointNames.IndexOf(motor);
                if (mi >= 0)
                {
                    legacy[mi] = (float)(-UrdfForwardKinematics.Dex1FingerMin / UrdfForwardKinematics.Dex1MotorToFingerScale);
                }
            }
            CameraViewDef wristView = camera.Views[0];
            builder.TryGetModel(wristView, out CameraProjectionModel wristModel);
            double[] withFallback = FingerDarkHit(fk, wristView, wristModel, renderer.Library, background, bw);
            fk.Compute(legacy);
            double[] withoutFallback = FingerDarkHit(fk, wristView, wristModel, renderer.Library, background, bw);
            fk.Compute(replay.Meta.Positions);
            fingerFit = $"{{\"motor_fallback\": [{F(withFallback[0])}, {F(withFallback[1])}], \"finger_q0_legacy\": [{F(withoutFallback[0])}, {F(withoutFallback[1])}]}}";
        }

        // Skeleton fallback (torso/head filtered, 4 cm near plane, 1.25x frustum guard) for the same frame.
        builder.EmitSkeleton = true;
        CalibrationOverlayController.Evaluate(replay.Meta, replay.Cache, port, builder, frame, out _);
        int headGroupLines = frame.Lines.Count(l => Math.Abs(l.Color.r - 0x76 / 255f) < 0.01f && Math.Abs(l.Color.g - 1f) < 0.01f && Math.Abs(l.Color.b - 0x03 / 255f) < 0.01f);
        Color32[] skeleton = Rasterized(frame, rt.width, rt.height);
        string skeletonPng = UrdfMeshOverlayTestKit.WritePng(UrdfMeshOverlayTestKit.AlphaOver(background, skeleton), rt.width, rt.height, outDir,
            $"{variant}_{port}_skeleton_fallback.png");

        fk.TryGetJointValue("left_dex1_finger_joint_1", out double leftFinger);
        fk.TryGetJointValue("right_dex1_finger_joint_1", out double rightFinger);
        fk.TryGetJointValue("left_dex1_finger_joint_2", out double leftFinger2);
        float[] q = replay.Meta.Positions;
        int lm = replay.Bundle.SeiJointNames.IndexOf("left_dex1_motor_joint");
        int rm = replay.Bundle.SeiJointNames.IndexOf("right_dex1_motor_joint");
        if (variant == "normal" && port == 12345)
        {
            File.WriteAllText(Path.Combine(outDir, "g1_robot22_first_valid_frame.json"),
                "{\n  \"source\": \"normal/port_12345.bin\",\n  \"frame_seq\": " + replay.Meta.FrameSeq + ",\n  \"positions\": [" +
                string.Join(", ", q.Select(x => x.ToString("R", CultureInfo.InvariantCulture))) + "]\n}\n");
        }
        if (agreement < 0.97)
        {
            throw new InvalidOperationException($"{variant}:{port} GPU/CPU projection agreement {agreement:P2} < 97%");
        }
        if (seams != 0)
        {
            throw new InvalidOperationException($"{variant}:{port} {seams} interior seam pixels inside the side silhouettes");
        }
        if (headGroupLines != 0)
        {
            throw new InvalidOperationException($"{variant}:{port} skeleton fallback still draws {headGroupLines} head-group (#76FF03) lines");
        }
        summary += $"[{variant}:{port} meshes={renderer.LastMeshesDrawn} culled={renderer.LastMeshesCulled} tris={renderer.LastTrianglesDrawn} markers={markerCount} " +
                   $"segments={markerSet.Segments.Count} seams={seams}/{interiorPx} " +
                   $"agree={agreement:P1} cover={coverage}px] ";
        return "    {" +
               $"\"variant\": {OverlayJson.Escape(variant)}, \"port\": {port}, \"badge\": {OverlayJson.Escape(badge)}, " +
               $"\"calib_hash32\": \"0x{replay.Meta.CalibHash32:x8}\", \"frame_seq\": {replay.Meta.FrameSeq}, \"access_unit_index\": {replay.AccessUnitIndex}, " +
               $"\"access_units\": {replay.AccessUnits}, \"valid_joint_frames\": {replay.ValidJointFrames}, " +
               $"\"views\": [{string.Join(", ", viewStats)}], \"rt\": [{rt.width}, {rt.height}], \"msaa\": {rt.antiAliasing}, " +
               $"\"meshes_drawn\": {renderer.LastMeshesDrawn}, \"meshes_culled\": {renderer.LastMeshesCulled}, \"triangles_drawn\": {renderer.LastTrianglesDrawn}, " +
               $"\"joint_markers\": {markerCount}, \"joint_marker_candidates\": {markerSet.Joints.Count}, \"joint_markers_rejected\": {markerSet.LastRejected}, " +
               $"\"centerline_segments\": {markerSet.Segments.Count}, \"outline_px\": [{F(outlinePx.x)}, {F(outlinePx.y)}], \"outline_pixels\": {outlinePixels}, " +
               $"\"interior_px\": {interiorPx}, \"interior_seam_px\": {seams}, " +
               $"\"coverage_px\": {coverage}, \"cpu_projected_vertices\": {projected}, \"gpu_covered_vertices\": {covered}, \"gpu_cpu_agreement\": {F(agreement)}, " +
               $"\"dex1_motor_rad\": [{F(lm >= 0 ? q[lm] : double.NaN)}, {F(rm >= 0 ? q[rm] : double.NaN)}], " +
               $"\"dex1_finger_m\": [{F(leftFinger)}, {F(rightFinger)}], \"left_finger_joint_2_m\": {F(leftFinger2)}, " +
               $"\"dex1_motor_fallbacks\": {fk.Dex1MotorFallbackCount}, \"skeleton_fallback_lines\": {frame.Lines.Count}, \"skeleton_head_group_lines\": {headGroupLines}, " +
               $"\"finger_dark_pixel_hit\": {fingerFit}, " +
               $"\"overlay_png\": {OverlayJson.Escape(overlayPng)}, \"composite_png\": {OverlayJson.Escape(compositePng)}, \"skeleton_png\": {OverlayJson.Escape(skeletonPng)}" +
               "}";
    }

    /// <summary>Per finger link of the view's own side: fraction of in-image projected vertices landing on dark (&lt;60) pixels.</summary>
    private static double[] FingerDarkHit(UrdfForwardKinematics fk, CameraViewDef view, CameraProjectionModel model, UrdfMeshLibrary lib, Color32[] image, int width)
    {
        string side = view.OpticalLink.Contains("left") ? "left" : "right";
        fk.TryGetLinkPose(view.OpticalLink, out RigidTransform worldFromOptical);
        RigidTransform cameraFromWorld = worldFromOptical.Inverse();
        double[] result = new double[2];
        for (int f = 0; f < 2; f++)
        {
            string link = $"{side}_dex1_finger_link_{f + 1}";
            UrdfMeshRenderItem item = lib.Items.First(i => i.LinkName == link);
            fk.TryGetLinkPose(link, out RigidTransform worldFromLink);
            RigidTransform cameraFromMesh = cameraFromWorld * worldFromLink * item.VisualOrigin;
            int n = 0, dark = 0;
            float[] p = item.Data.Positions;
            for (int i = 0; i < p.Length; i += 3)
            {
                if (!model.TryProjectOverlayPoint(cameraFromMesh.TransformPoint(new Vec3d(p[i], p[i + 1], p[i + 2])), out double u, out double v) ||
                    u < 0 || v < 0 || u >= model.Width || v >= model.Height)
                {
                    continue;
                }
                Color32 c = image[(model.Height - 1 - (int)v) * width + (int)u];
                n++;
                dark += (c.r + c.g + c.b) / 3 < 60 ? 1 : 0;
            }
            result[f] = n > 0 ? (double)dark / n : double.NaN;
        }
        return result;
    }

    private static Color32[] Rasterized(OverlayFrame frame, int width, int height)
    {
        Texture2D tex = UrdfOverlayTestUtil.Rasterize(frame, width, height, new Color32(0, 0, 0, 0));
        Color32[] px = tex.GetPixels32();
        UnityEngine.Object.DestroyImmediate(tex);
        return px;
    }

    private static string F(double value)
    {
        return double.IsNaN(value) ? "null" : value.ToString("0.######", CultureInfo.InvariantCulture);
    }
}
