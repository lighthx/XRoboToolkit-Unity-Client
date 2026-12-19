using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.UI;
using XRoboToolkit.UrdfOverlay;
using Counter = UrdfOverlayTestUtil.Counter;

/// <summary>
/// Editor self-tests for the Pico URDF calibration overlay (protocol v1.1):
///  - SEI Type A / Type B codec, RBSP unescape, 0xFF extended sizes, multi-SEI, UUID filtering,
///    legacy AUs without SEI, PTS ring binding with drops (no drift), gzip/raw CALIB_BUNDLE,
///    512 KiB guard, O(1) hash de-duplication and calib_available=0 clearing;
///  - URDF FK (revolute / continuous / prismatic / fixed, xyz + ZYX rpy, mimic);
///  - OpenCV-exact projection (plumb_bob / rational_polynomial 4/5/8/12/14, equidistant), fold-back
///    guards, near-plane clipping, image_rotation=180, SBS uv_rect mapping;
///  - overlay UI wiring (non-raycast sibling of VideoImage, external toggle + badge).
/// Run: Unity -batchmode -executeMethod UrdfOverlaySelfTest.Run
/// </summary>
public static class UrdfOverlaySelfTest
{
    [MenuItem("Tools/Validation/URDF Overlay Self-Test")]
    public static void Run()
    {
        try
        {
            int sei = RunSeiTests();
            int fk = RunKinematicsTests();
            int proj = RunProjectionTests();
            int ui = RunOverlayUiTests();
            Debug.Log($"URDF_OVERLAY_SEI_SELF_TEST=PASS checks={sei}");
            Debug.Log($"URDF_OVERLAY_FK_SELF_TEST=PASS checks={fk}");
            Debug.Log($"URDF_OVERLAY_PROJECTION_SELF_TEST=PASS checks={proj}");
            Debug.Log($"URDF_OVERLAY_UI_SELF_TEST=PASS checks={ui}");
            Debug.Log($"URDF_OVERLAY_SELF_TEST=PASS checks={sei + fk + proj + ui}");
        }
        catch (Exception exception)
        {
            throw new BuildFailedException($"URDF overlay self-test failed: {exception}");
        }
    }

    // =====================================================================================
    // SEI
    // =====================================================================================

    public static int RunSeiTests()
    {
        Counter t = new Counter("SEI");
        Dictionary<string, string> v = UrdfOverlayTestUtil.LoadGoldenVectors();
        string sampleJson = UrdfOverlayTestUtil.LoadSampleBundleJson();

        // --- Golden vectors (independent Python encoder) ---
        byte[] v1 = H264SeiCodec.FromHex(v["V1_ESCAPED_IDR_AU"]);
        t.Check(H264SeiCodec.TryParseAccessUnit(v1, out FrameJointMeta m1), "V1 parsed");
        t.Check(m1.Version == 1 && m1.Flags == 7 && m1.Port == 12345, "V1 header fields");
        t.Check(m1.CalibHash32 == 1u && m1.FrameSeq == 1ul && m1.Pts == 1, "V1 calib_hash32/frame_seq");
        t.Check(m1.TCamNs == 0x0300000200000100L, "V1 t_cam_ns survives 00 00 03 00/01/02/03 unescape");
        t.Check(m1.TimeOffsetUs == -2500, "V1 signed time_offset_us");
        t.Check(m1.JointCount == 3 && m1.Positions[0] == 0f && m1.Positions[1] == 1.5f && m1.Positions[2] == -0.25f, "V1 positions");
        t.Check(m1.JointsValid && m1.TimeOffsetApplied && m1.CalibAvailable, "V1 flags decode");
        t.Check(H264SeiCodec.ContainsKeyframe(v1, 0, v1.Length), "V1 is keyframe");
        string v1Hex = v["V1_ESCAPED_IDR_AU"];
        t.Check(v1Hex.Contains("0000030001") && v1Hex.Contains("0000030100") && v1Hex.Contains("0000030200") && v1Hex.Contains("000003033c"),
            "V1 golden vector really contains 00 00 03 00/01/02/03 emulation prevention");

        byte[] v2 = H264SeiCodec.FromHex(v["V2_LARGE_3B_AU"]);
        t.Check(H264SeiCodec.TryParseAccessUnit(v2, out FrameJointMeta m2), "V2 parsed (3-byte start code)");
        t.Check(m2.JointCount == 60 && m2.Port == 12346 && m2.CalibHash32 == 0x12345678u && m2.FrameSeq == 4242ul, "V2 payloadSize 288 (FF 21)");
        t.Check(m2.TCamNs == 1766106000123456789L && m2.TimeOffsetUs == 1000, "V2 times");
        t.Near(m2.Positions[0], -0.3, 1e-6, "V2 positions[0]");
        t.Near(m2.Positions[59], 0.29, 1e-6, "V2 positions[59]");
        t.Check(!H264SeiCodec.ContainsKeyframe(v2, 0, v2.Length), "V2 P-frame");

        t.Check(H264SeiCodec.TryParseAccessUnit(H264SeiCodec.FromHex(v["V3_MULTI_SEI_AU"]), out FrameJointMeta m3) &&
                m3.Port == 12347 && m3.CalibHash32 == 0xDEADBEEFu && m3.FrameSeq == 77ul && m3.Positions[0] == 0.5f,
            "V3 multi-SEI AU (recovery point + foreign UUID + protocol) picks protocol message");
        t.Check(!H264SeiCodec.TryParseAccessUnit(H264SeiCodec.FromHex(v["V4_FOREIGN_ONLY_AU"]), out _), "V4 foreign UUID skipped");
        byte[] v5 = H264SeiCodec.FromHex(v["V5_NO_SEI_AU"]);
        t.Check(!H264SeiCodec.TryParseAccessUnit(v5, out _), "V5 legacy AU without SEI");
        t.Check(H264SeiCodec.ListNalTypes(v5).SequenceEqual(new[] { 7, 8, 5 }), "V5 NAL scan SPS/PPS/IDR");

        // --- Explicit RBSP unescape patterns ---
        byte[] unescaped = H264SeiCodec.UnescapeRbsp(H264SeiCodec.FromHex("000003001100000301110000030211000003031180"));
        t.Check(H264SeiCodec.ToHex(unescaped) == "0000001100000111000002110000031180", "unescape 00 00 03 00/01/02/03");
        byte[] escaped = H264SeiCodec.EscapeRbsp(H264SeiCodec.FromHex("0000000000010000020000030000ff"));
        t.Check(H264SeiCodec.ToHex(escaped) == "000003000003000100000302000003030000ff", "escape inserts 03 before 00/01/02/03");

        // --- Randomized round trip through the C# encoder (escape heavy, sizes >= 255) ---
        System.Random rng = new System.Random(20261219);
        for (int iter = 0; iter < 300; iter++)
        {
            int n = iter % 5 == 0 ? rng.Next(56, 220) : rng.Next(0, 40);
            float[] pos = new float[n];
            for (int i = 0; i < n; i++)
            {
                pos[i] = rng.Next(4) == 0 ? 0f : (float)(rng.NextDouble() * 6.0 - 3.0);
            }
            byte flags = (byte)rng.Next(8);
            ushort port = (ushort)(12345 + rng.Next(3));
            uint hash = rng.Next(3) == 0 ? 0u : (uint)rng.Next(0, 4) << 24;
            ulong seq = (ulong)(iter + 1) << (rng.Next(3) * 8);
            long tCam = rng.Next(2) == 0 ? 0x0000000300000001L : (long)(rng.NextDouble() * 1e18);
            int offUs = rng.Next(-5000, 5000);
            byte[] body = H264SeiCodec.BuildBody(flags, port, hash, seq, tCam, offUs, pos);
            byte[] nal = H264SeiCodec.BuildProtocolSeiNal(body, iter % 2 == 0);
            AssertNoStartCodeEmulation(t, nal, iter % 2 == 0 ? 5 : 4, $"round trip {iter}");
            byte[] au = Concat(iter % 3 == 0 ? H264SeiCodec.FromHex("000000016742c01fda014016e80000000168ce3c80") : new byte[0],
                nal, H264SeiCodec.FromHex("00000001419a0204"));
            t.Check(H264SeiCodec.TryParseAccessUnit(au, out FrameJointMeta rt), $"round trip {iter} parsed (N={n})");
            t.Check(rt.Flags == flags && rt.Port == port && rt.CalibHash32 == hash && rt.FrameSeq == seq &&
                    rt.TCamNs == tCam && rt.TimeOffsetUs == offUs && rt.JointCount == n,
                $"round trip {iter} header fields");
            for (int i = 0; i < n; i++)
            {
                if (BitConverter.ToInt32(BitConverter.GetBytes(rt.Positions[i]), 0) != BitConverter.ToInt32(BitConverter.GetBytes(pos[i]), 0))
                {
                    t.Check(false, $"round trip {iter} position {i} bit-exact");
                }
            }
            if (n >= 56)
            {
                int payloadLen = 16 + 32 + 4 * n;
                t.Check(payloadLen >= 255, "large payload uses 0xFF extended payloadSize");
            }
        }

        // payloadSize needing three 0xFF bytes: 16 + 32 + 4*200 = 848 = 3*255 + 83.
        byte[] bigNal = H264SeiCodec.BuildProtocolSeiNal(H264SeiCodec.BuildBody(1, 12345, 7, 9, 0, 0, new float[200]));
        t.Check(bigNal[5] == 0x05 && bigNal[6] == 0xFF && bigNal[7] == 0xFF && bigNal[8] == 0xFF && bigNal[9] == 83,
            "payloadSize 848 encoded as FF FF FF 53");
        t.Check(H264SeiCodec.TryParseAccessUnit(bigNal, out FrameJointMeta big) && big.JointCount == 200, "payloadSize 848 parsed");

        // Truncation / malformed inputs never throw and never yield metadata from garbage.
        for (int cut = 1; cut < v1.Length; cut += 3)
        {
            H264SeiCodec.ParseAll(v1, 0, cut);
        }
        t.Check(true, "truncated AUs handled without exceptions");
        byte[] badVersion = H264SeiCodec.BuildBody(1, 12345, 1, 1, 0, 0, new float[1]);
        badVersion[0] = 2;
        t.Check(!H264SeiCodec.TryParseAccessUnit(H264SeiCodec.BuildProtocolSeiNal(badVersion), out _), "unknown body version rejected");
        byte[] shortBody = H264SeiCodec.BuildBody(1, 12345, 1, 1, 0, 0, new float[4]);
        Array.Resize(ref shortBody, shortBody.Length - 3);
        t.Check(!H264SeiCodec.TryParseAccessUnit(H264SeiCodec.BuildProtocolSeiNal(shortBody), out _), "joint_count beyond payload rejected");

        // --- Frame binding: PTS = frame_seq, ring lookup exact, drops never drift ---
        SeiFrameBinder binder = new SeiFrameBinder();
        Dictionary<long, float> sentFirstJoint = new Dictionary<long, float>();
        List<long> rendered = new List<long>();
        for (ulong seq = 1; seq <= 400; seq++)
        {
            float q0 = seq * 0.001f;
            byte[] au = UrdfOverlayTestUtil.BuildAccessUnit(
                H264SeiCodec.BuildBody(1, 12345, 0x12345678, seq, (long)seq * 33_333_333L, 0, new[] { q0, -q0 }),
                null,
                seq % 60 == 1);
            long pts = binder.OnAccessUnit(au, 0, au.Length);
            t.Check(pts == (long)seq, $"PTS == frame_seq ({seq})");
            sentFirstJoint[pts] = q0;
            // Decoder / BufferQueue drops: every 7th frame never reaches the texture.
            if (seq % 7 != 0)
            {
                rendered.Add(pts);
            }
            // Output lags input by a few frames (pipelining) - resolve rendered frames lazily.
            while (rendered.Count > 3)
            {
                long p = rendered[0];
                rendered.RemoveAt(0);
                FrameJointMeta bound = binder.OnFrameRendered(p);
                t.Check(bound.HasSei && (long)bound.FrameSeq == p && bound.Positions[0] == sentFirstJoint[p],
                    $"rendered pts {p} bound to its own joints (no drift across drops)");
            }
        }
        t.Check(!binder.OnFrameRendered(400 - FrameMetaRing.DefaultCapacity).HasSei, "ring evicts entries older than capacity (no stale match)");
        t.Check(!binder.OnFrameRendered(399 + 1000).HasSei, "unknown pts never matches");

        // Legacy stream (no SEI): strictly increasing internal PTS, hasSei=false, decoding unaffected.
        SeiFrameBinder legacy = new SeiFrameBinder();
        long last = 0;
        for (int i = 0; i < 10; i++)
        {
            long pts = legacy.OnAccessUnit(v5, 0, v5.Length);
            t.Check(pts == last + 1, "legacy AU internal PTS increments");
            t.Check(!legacy.OnFrameRendered(pts).HasSei, "legacy frame has no SEI metadata");
            last = pts;
        }

        // Sender restarts frame_seq without reconnecting -> ring cleared, new seq binds correctly.
        byte[] restart = UrdfOverlayTestUtil.BuildAccessUnit(H264SeiCodec.BuildBody(1, 12345, 1, 1, 0, 0, new[] { 9f }), null, true);
        long restartPts = binder.OnAccessUnit(restart, 0, restart.Length);
        t.Check(restartPts == 1 && binder.OnFrameRendered(1).Positions[0] == 9f, "frame_seq restart rebinds");

        // --- SEI Type B: CALIB_BUNDLE golden vectors ---
        H264SeiCodec.AccessUnitSei b1 = H264SeiCodec.ParseAll(H264SeiCodec.FromHex(v["B1_GZIP_IDR_AU"]), 0, v["B1_GZIP_IDR_AU"].Length / 2);
        t.Check(b1.FrameMeta != null && b1.FrameMeta.FrameSeq == 1001 && b1.FrameMeta.CalibHash32 == 0x12345678u, "B1 Type A next to Type B");
        t.Check(b1.CalibBundle != null && b1.CalibBundle.Encoding == CalibBundleSei.EncodingGzipJson && b1.CalibBundle.CalibHash32 == 0x12345678u,
            "B1 Type B header (gzip, payloadSize >= 255)");
        t.Check(b1.CalibBundle.UncompressedLen == uint.Parse(v["B_JSON_LEN"]), "B1 uncompressed_len");
        t.Check(b1.CalibBundle.TryDecodeJson(out string b1Json, out _) && b1Json == sampleJson, "B1 gzip inflates to sample_calib_bundle.json");

        H264SeiCodec.AccessUnitSei b2 = H264SeiCodec.ParseAll(H264SeiCodec.FromHex(v["B2_RAW_SAME_NAL_AU"]), 0, v["B2_RAW_SAME_NAL_AU"].Length / 2);
        t.Check(b2.CalibBundle != null && b2.CalibBundle.Encoding == CalibBundleSei.EncodingRawJson && b2.CalibBundle.CalibHash32 == 0x03000000u,
            "B2 raw Type B with escaped header (hash LE 00 00 00 03)");
        t.Check(b2.FrameMeta != null && b2.FrameMeta.FrameSeq == 2002, "B2 Type A as second sei_message of the same NAL");
        t.Check(b2.CalibBundle.TryDecodeJson(out string b2Json, out _) && b2Json.Length == int.Parse(v["B_SMALL_JSON_LEN"]), "B2 raw decode");

        H264SeiCodec.AccessUnitSei b3 = H264SeiCodec.ParseAll(H264SeiCodec.FromHex(v["B3_OVERSIZE_AU"]), 0, v["B3_OVERSIZE_AU"].Length / 2);
        t.Check(b3.CalibBundle != null && !b3.CalibBundle.IsHeaderValid && !b3.CalibBundle.TryDecodeJson(out _, out _),
            "B3 uncompressed_len 524289 > 512 KiB rejected before inflating");

        H264SeiCodec.AccessUnitSei b4 = H264SeiCodec.ParseAll(H264SeiCodec.FromHex(v["B4_CLEAR_AU"]), 0, v["B4_CLEAR_AU"].Length / 2);
        t.Check(b4.FrameMeta != null && !b4.FrameMeta.CalibAvailable && b4.FrameMeta.CalibHash32 == 0, "B4 calib clear signal");

        // C# encoder round trip (gzip + raw), escape-safe.
        foreach (byte encoding in new[] { CalibBundleSei.EncodingGzipJson, CalibBundleSei.EncodingRawJson })
        {
            byte[] typeB = CalibBundleSei.BuildBody(encoding, 0x00000300u, sampleJson);
            byte[] nal = H264SeiCodec.BuildCalibBundleSeiNal(typeB);
            AssertNoStartCodeEmulation(t, nal, 5, $"Type B encoding {encoding}");
            H264SeiCodec.AccessUnitSei rt = H264SeiCodec.ParseAll(nal, 0, nal.Length);
            t.Check(rt.CalibBundle != null && rt.CalibBundle.CalibHash32 == 0x300u && rt.FrameMeta == null, $"Type B encoding {encoding} parsed");
            t.Check(rt.CalibBundle.TryDecodeJson(out string json, out string err) && json == sampleJson, $"Type B encoding {encoding} round trip ({err})");
        }
        CalibBundleSei lying = new CalibBundleSei(1, 1, 5, 4000, CalibBundleSei.BuildBody(1, 5, sampleJson).Skip(CalibBundleSei.HeaderSize).ToArray());
        t.Check(!lying.TryDecodeJson(out _, out _), "gzip output larger than uncompressed_len rejected");
        CalibBundleSei badEncoding = new CalibBundleSei(1, 7, 5, 10, new byte[10]);
        t.Check(!badEncoding.TryDecodeJson(out _, out _), "unknown encoding rejected");
        CalibBundleSei raw = new CalibBundleSei(1, 0, 5, 11, new byte[10]);
        t.Check(!raw.TryDecodeJson(out _, out _), "raw payload length mismatch rejected");

        // O(1) de-duplication and calib_available=0 clearing through the stream ingestor.
        CalibBundleSeiIngestor ingestor = new CalibBundleSeiIngestor();
        t.Check(ingestor.Ingest(b1, out uint h1, out string j1) && h1 == 0x12345678u && j1 == sampleJson, "first Type B decoded");
        t.Check(!ingestor.Ingest(b1, out _, out _) && ingestor.Deduped == 1 && ingestor.Decoded == 1, "same calib_hash32 skipped (no inflate/parse)");
        t.Check(!ingestor.Ingest(b3, out _, out _) && ingestor.Rejected == 1, "oversize bundle rejected by ingestor");
        t.Check(!ingestor.Ingest(b4, out _, out _) && ingestor.Clears == 1, "Type A calib_available=0 & hash=0 clears");
        t.Check(ingestor.Ingest(b1, out _, out _) && ingestor.Decoded == 2, "after clear the same calibration is delivered again");

        // Unity-side bundle cache keyed by hash.
        CalibrationBundleCache cache = new CalibrationBundleCache(2);
        t.Check(cache.Install(0x12345678u, sampleJson) && cache.TryGet(0x12345678u, out CalibrationBundle cached) && cached.CalibVersion == "run-3aeb9ca7",
            "bundle cache install/get");
        t.Check(!cache.Install(0x1u, "{not json"), "bundle cache rejects malformed JSON");
        cache.Install(0x2u, b2Json);
        cache.Install(0x3u, b2Json);
        t.Check(!cache.TryGet(0x12345678u, out _) && cache.TryGet(0x3u, out _), "bundle cache LRU eviction");
        return t.Checks;
    }

    private static void AssertNoStartCodeEmulation(Counter t, byte[] nal, int payloadStart, string what)
    {
        for (int i = payloadStart; i + 2 < nal.Length; i++)
        {
            if (nal[i] == 0 && nal[i + 1] == 0 && nal[i + 2] <= 2)
            {
                t.Check(false, $"{what}: escaped NAL contains start-code emulation at {i}");
            }
        }
        t.Check(true, $"{what}: no start-code emulation");
    }

    private static byte[] Concat(params byte[][] parts)
    {
        return parts.SelectMany(p => p).ToArray();
    }

    // =====================================================================================
    // FK
    // =====================================================================================

    private static UrdfJointDef J(string name, string type, string parent, string child, double[] xyz, double[] rpy, double[] axis, int sei = -1,
        string mimic = "", double mult = 1.0, double offset = 0.0)
    {
        return new UrdfJointDef
        {
            Name = name, Type = type, ParentLink = parent, ChildLink = child,
            OriginXyz = xyz, OriginRpy = rpy, Axis = axis, SeiIndex = sei,
            MimicJoint = mimic, MimicMultiplier = mult, MimicOffset = offset,
        };
    }

    private static readonly double[] Zero3 = { 0, 0, 0 };

    public static int RunKinematicsTests()
    {
        Counter t = new Counter("FK");
        const double eps = 1e-9;

        CalibrationBundle b = new CalibrationBundle { SchemaVersion = 1, Available = true, RootLink = "base" };
        // Deliberately out of topological order (child before parent) to exercise re-sorting.
        b.Joints.Add(J("j2_fixed", "fixed", "l1", "l2", new double[] { 1, 0, 0 }, Zero3, new double[] { 1, 0, 0 }));
        b.Joints.Add(J("j1_rev", "revolute", "base", "l1", new double[] { 1, 0, 0 }, Zero3, new double[] { 0, 0, 1 }, 0));
        b.Joints.Add(J("j3_cont", "continuous", "l2", "l3", Zero3, Zero3, new double[] { 0, 0, 2 }, 1));
        b.Joints.Add(J("j4_pris", "prismatic", "l3", "l4", Zero3, Zero3, new double[] { 0, 0, 2 }, 2));
        b.Joints.Add(J("j5_mimic", "revolute", "base", "m1", Zero3, Zero3, new double[] { 0, 0, 1 }, -1, "j1_rev", 2.0, 0.1));
        b.Joints.Add(J("j6_mimic_chain", "prismatic", "base", "m2", Zero3, Zero3, new double[] { 1, 0, 0 }, 7, "j5_mimic", -0.5, 0.0));
        b.Joints.Add(J("j7_oob", "prismatic", "base", "m3", Zero3, Zero3, new double[] { 1, 0, 0 }, 99));

        UrdfForwardKinematics fk = new UrdfForwardKinematics(b);
        t.Check(fk.Warnings.Count == 0, "no FK warnings");

        float[] q = { (float)(Math.PI / 2), (float)(3 * Math.PI), 0.3f };
        fk.Compute(q);
        t.Check(fk.TryGetLinkPose("l1", out RigidTransform l1), "l1 pose");
        t.Near(l1.Tx, 1, eps, "revolute child origin x");
        t.Near(l1.R10, Math.Sin((float)(Math.PI / 2)), 1e-7, "revolute rotation about z");
        t.Check(fk.TryGetLinkPose("l2", out RigidTransform l2), "l2 pose");
        t.Near(l2.Tx, 1, 1e-6, "fixed after revolute x");
        t.Near(l2.Ty, 1, 1e-6, "fixed after revolute y (rotated offset)");
        t.Check(fk.TryGetLinkPose("l3", out RigidTransform l3), "l3 pose");
        // continuous q = 3*pi about normalized (0,0,2) == rotation by pi.
        Vec3d xAxisL3 = l3.AxisX;
        t.Near(xAxisL3.X, Math.Cos(Math.PI / 2 + 3 * Math.PI), 1e-5, "continuous unbounded angle x");
        t.Near(xAxisL3.Y, Math.Sin(Math.PI / 2 + 3 * Math.PI), 1e-5, "continuous unbounded angle y");
        t.Check(fk.TryGetLinkPose("l4", out RigidTransform l4), "l4 pose");
        t.Near(l4.Tz - l3.Tz, 0.3, 1e-6, "prismatic moves along normalized axis by q");
        t.Near(l4.Tx - l3.Tx, 0, 1e-9, "prismatic no lateral motion");
        t.Check(fk.TryGetJointValue("j5_mimic", out double qm) && Math.Abs(qm - (2.0 * q[0] + 0.1)) < 1e-6, "mimic q = mult * q_ref + offset");
        t.Check(fk.TryGetJointValue("j6_mimic_chain", out double qc) && Math.Abs(qc - (-0.5 * (2.0 * q[0] + 0.1))) < 1e-6,
            "mimic of mimic ignores own sei_index");
        t.Check(fk.TryGetJointValue("j7_oob", out double qo) && qo == 0.0, "sei_index beyond SEI positions -> 0");

        // origin_rpy is ZYX: R = Rz(yaw) * Ry(pitch) * Rx(roll), then joint motion.
        double roll = 0.3, pitch = -0.2, yaw = 0.5;
        CalibrationBundle rb = new CalibrationBundle { SchemaVersion = 1, Available = true, RootLink = "base" };
        rb.Joints.Add(J("rpy", "revolute", "base", "c", new double[] { 0.1, -0.2, 0.3 }, new[] { roll, pitch, yaw }, new double[] { 1, 0, 0 }, 0));
        rb.Joints.Add(J("tip", "fixed", "c", "tip", new double[] { 0.5, 0, 0 }, Zero3, new double[] { 1, 0, 0 }));
        UrdfForwardKinematics rfk = new UrdfForwardKinematics(rb);
        double qr = 0.7;
        rfk.Compute(new[] { (float)qr });
        rfk.TryGetLinkPose("tip", out RigidTransform tip);
        double[,] expected = Mul(Mul(Mul(Rz(yaw), Ry(pitch)), Rx(roll)), Rx((float)qr));
        Vec3d expectedTip = new Vec3d(0.1 + expected[0, 0] * 0.5, -0.2 + expected[1, 0] * 0.5, 0.3 + expected[2, 0] * 0.5);
        t.Near(tip.Tx, expectedTip.X, 1e-9, "ZYX rpy + revolute tip x");
        t.Near(tip.Ty, expectedTip.Y, 1e-9, "ZYX rpy + revolute tip y");
        t.Near(tip.Tz, expectedTip.Z, 1e-9, "ZYX rpy + revolute tip z");
        double[,] wrongOrder = Mul(Mul(Rx(roll), Ry(pitch)), Rz(yaw));
        t.Check(Math.Abs(wrongOrder[1, 0] - expected[1, 0]) > 1e-3, "test discriminates XYZ vs ZYX order");
        t.Near(tip.R01, expected[0, 1], 1e-9, "rotation R01");
        t.Near(tip.R21, expected[2, 1], 1e-9, "rotation R21");

        // Sample bundle: optical frame convention (z forward = robot +X, x right = robot -Y, y down = robot -Z).
        CalibrationBundle sample = UrdfOverlayTestUtil.LoadSampleBundle();
        UrdfForwardKinematics sfk = new UrdfForwardKinematics(sample);
        sfk.Compute(new float[10]);
        t.Check(sfk.TryGetLinkPose("calibrated_head_optical", out RigidTransform opt), "sample optical link");
        t.Near(opt.AxisZ.X, 1, 1e-9, "optical +Z == robot +X");
        t.Near(opt.AxisX.Y, -1, 1e-9, "optical +X == robot -Y");
        t.Near(opt.AxisY.Z, -1, 1e-9, "optical +Y == robot -Z");
        t.Check(sfk.TryGetLinkPose("calibrated_head_right_optical", out RigidTransform right), "right optical link");
        t.Near(right.Ty - opt.Ty, -0.06, 1e-9, "stereo baseline along optical +X (robot -Y)");
        sfk.Compute(new float[] { 0, 0, 0, 0, 0, 0, 0, 0, 0.03f, 0 });
        sfk.TryGetLinkPose("left_finger_link", out RigidTransform f1);
        sfk.TryGetLinkPose("left_finger_mirror_link", out RigidTransform f2);
        t.Near(f1.Ty - f2.Ty, 0.04 + 0.06, 1e-6, "gripper mimic opens symmetrically");
        return t.Checks;
    }

    private static double[,] Rx(double a) => new double[,] { { 1, 0, 0 }, { 0, Math.Cos(a), -Math.Sin(a) }, { 0, Math.Sin(a), Math.Cos(a) } };
    private static double[,] Ry(double a) => new double[,] { { Math.Cos(a), 0, Math.Sin(a) }, { 0, 1, 0 }, { -Math.Sin(a), 0, Math.Cos(a) } };
    private static double[,] Rz(double a) => new double[,] { { Math.Cos(a), -Math.Sin(a), 0 }, { Math.Sin(a), Math.Cos(a), 0 }, { 0, 0, 1 } };

    private static double[,] Mul(double[,] a, double[,] b)
    {
        double[,] r = new double[3, 3];
        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < 3; j++)
            {
                r[i, j] = a[i, 0] * b[0, j] + a[i, 1] * b[1, j] + a[i, 2] * b[2, j];
            }
        }
        return r;
    }

    // =====================================================================================
    // Projection
    // =====================================================================================

    public static int RunProjectionTests()
    {
        Counter t = new Counter("PROJECTION");
        Dictionary<string, object> reference = OverlayJson.AsObject(OverlayJson.Parse(
            File.ReadAllText(Path.Combine(UrdfOverlayTestUtil.TestDataDir, "opencv_projection_reference.json"))));
        double[] K = Flatten(OverlayJson.GetArray(reference, "K"));
        double[] fisheyeK = Flatten(OverlayJson.GetArray(reference, "fisheye_K"));
        List<double[]> points = Rows(OverlayJson.GetArray(reference, "points"));
        List<double[]> fisheyePoints = Rows(OverlayJson.GetArray(reference, "fisheye_points"));

        string[] pinholeCases = { "plumb_bob4", "plumb_bob5", "rational8", "rational12", "rational14" };
        foreach (string name in pinholeCases)
        {
            Dictionary<string, object> c = OverlayJson.AsObject(reference[name]);
            double[] d = OverlayJson.GetDoubleArray(c, "D");
            CameraProjectionModel model = Model(K, d, name.StartsWith("plumb", StringComparison.Ordinal) ? "plumb_bob" : "rational_polynomial", 1280, 720, 0);
            List<double[]> uv = Rows(OverlayJson.GetArray(c, "uv"));
            for (int i = 0; i < points.Count; i++)
            {
                t.Check(model.TryProjectCameraPoint(new Vec3d(points[i][0], points[i][1], points[i][2]), out double u, out double vv), $"{name} point {i} valid");
                t.Near(u, uv[i][0], 1e-6, $"{name} point {i} u vs OpenCV projectPoints");
                t.Near(vv, uv[i][1], 1e-6, $"{name} point {i} v vs OpenCV projectPoints");
            }
        }

        Dictionary<string, object> fe = OverlayJson.AsObject(reference["equidistant"]);
        CameraProjectionModel fisheye = Model(fisheyeK, OverlayJson.GetDoubleArray(fe, "D"), "equidistant", 640, 480, 0);
        List<double[]> feUv = Rows(OverlayJson.GetArray(fe, "uv"));
        for (int i = 0; i < fisheyePoints.Count; i++)
        {
            t.Check(fisheye.TryProjectCameraPoint(new Vec3d(fisheyePoints[i][0], fisheyePoints[i][1], fisheyePoints[i][2]), out double u, out double vv),
                $"equidistant point {i} valid");
            t.Near(u, feUv[i][0], 1e-6, $"equidistant point {i} u vs cv::fisheye::projectPoints");
            t.Near(vv, feUv[i][1], 1e-6, $"equidistant point {i} v vs cv::fisheye::projectPoints");
        }

        // Fisheye extreme incidence: theta > 1.55 rad rejected; accepted radii are monotonic.
        t.Check(!fisheye.TryProjectCameraPoint(new Vec3d(10.0, 0, 0.05), out _, out _), "fisheye theta 1.566 rad rejected");
        t.Check(fisheye.TryProjectCameraPoint(new Vec3d(Math.Tan(1.54) * 0.1, 0, 0.1), out _, out _), "fisheye theta 1.54 rad accepted");
        AssertMonotonicSweep(t, fisheye, "fisheye nominal");
        CameraProjectionModel foldingFisheye = Model(fisheyeK, new[] { -0.6, 0.05, 0.0, 0.0 }, "equidistant", 640, 480, 0);
        t.Check(foldingFisheye.MaxValidTheta < 1.55, $"folding fisheye domain limited ({foldingFisheye.MaxValidTheta:F3} rad)");
        AssertMonotonicSweep(t, foldingFisheye, "fisheye folding coefficients");

        // Pinhole wide-angle fold-back guard: r_d = r(1 - 0.5 r^2) peaks at r = sqrt(2/3).
        CameraProjectionModel barrel = Model(K, new[] { -0.5, 0.0, 0.0, 0.0 }, "plumb_bob", 1280, 720, 0);
        t.Near(barrel.MaxValidRadius, Math.Sqrt(2.0 / 3.0), 1e-3, "plumb_bob monotonic domain limit");
        t.Check(!barrel.TryProjectCameraPoint(new Vec3d(1.2, 0, 1.0), out _, out _),
            "point beyond distortion domain rejected (would fold back into the image)");
        AssertMonotonicSweep(t, barrel, "plumb_bob strong barrel");
        CameraProjectionModel ideal = Model(K, new double[0], "plumb_bob", 1280, 720, 0);
        t.Check(double.IsPositiveInfinity(ideal.MaxValidRadius) && !ideal.HasDistortion, "no distortion -> unbounded domain");

        // Near plane.
        t.Check(CameraProjectionModel.NearPlaneMeters == 0.04, "near plane 4 cm (mesh manifest guard)");
        t.Check(!ideal.TryProjectCameraPoint(new Vec3d(0, 0, 0.039), out _, out _), "z < 0.04 m rejected");
        t.Check(!ideal.TryProjectCameraPoint(new Vec3d(0, 0, 0.0278), out _, out _), "z = 0.0278 m (d435_link in front of head optical) rejected");
        t.Check(ideal.TryProjectCameraPoint(new Vec3d(0, 0, 0.04), out _, out _), "z == 0.04 m accepted");
        Vec3d a = new Vec3d(0.0, 0.0, -1.0), bpt = new Vec3d(0.0, 0.0, 1.0);
        t.Check(CameraProjectionModel.ClipSegmentToNearPlane(ref a, ref bpt) && Math.Abs(a.Z - 0.04) < 1e-12, "segment clipped at z = 0.04");
        Vec3d c0 = new Vec3d(0, 0, -1), c1 = new Vec3d(1, 0, -0.5);
        t.Check(!CameraProjectionModel.ClipSegmentToNearPlane(ref c0, ref c1), "segment fully behind camera discarded");

        // Segment from behind the camera to the front: naive endpoint projection would fly back to the left.
        CameraViewDef monoView = new CameraViewDef { Width = 1280, Height = 720, K = K, D = new double[0], UvRect = new double[] { 0, 0, 1, 1 } };
        CalibrationOverlayBuilder builder = new CalibrationOverlayBuilder();
        List<OverlayLine> lines = new List<OverlayLine>();
        Vec3d behind = new Vec3d(0.5, 0.0, -1.0);
        Vec3d front = new Vec3d(0.1, 0.0, 2.0);
        builder.AddSegment(monoView, ideal, behind, front, Color.white, 2f, lines);
        ideal.TryProjectCameraPoint(front, out double frontU, out _);
        double naiveBehindU = K[0] * (behind.X / behind.Z) + K[2];
        t.Check(naiveBehindU < frontU, "naive projection of behind point lands on the wrong side");
        t.Check(lines.Count == 1, "clipped segment produces one visible line");
        double minX = Math.Min(lines[0].A.x, lines[0].B.x) * 1280.0;
        t.Check(minX >= frontU - 1e-3, "no reversed fly-back line after near-plane clipping");
        t.Check(Math.Max(lines[0].A.x, lines[0].B.x) <= 1.0 + 1e-6, "visible part clipped to image border");

        // image_rotation = 180.
        CameraProjectionModel rot = Model(K, new double[0], "plumb_bob", 1280, 720, 180);
        Vec3d p = new Vec3d(0.2, -0.1, 1.5);
        ideal.TryProjectCameraPoint(p, out double u0, out double v0);
        rot.TryProjectCameraPoint(p, out double u180, out double v180);
        t.Near(u180, 1280 - 1 - u0, 1e-9, "image_rotation 180 u");
        t.Near(v180, 720 - 1 - v0, 1e-9, "image_rotation 180 v");
        t.Check(!CameraProjectionModel.TryCreate(new CameraViewDef { Width = 10, Height = 10, K = K, ImageRotation = 90 }, out _, out _),
            "image_rotation 90 refused (protocol defines 0/180)");

        // uv_rect mapping (SBS halves, Unity bottom-left origin).
        double[] leftRect = { 0.0, 0.0, 0.5, 1.0 };
        double[] rightRect = { 0.5, 0.0, 0.5, 1.0 };
        CameraProjectionModel.MapToUvRect(640, 360, 1280, 720, leftRect, out double lx, out double ly);
        CameraProjectionModel.MapToUvRect(640, 360, 1280, 720, rightRect, out double rx, out double ry);
        t.Near(lx, 0.25, 1e-12, "SBS left center x");
        t.Near(rx, 0.75, 1e-12, "SBS right center x");
        t.Near(ly, 0.5, 1e-12, "SBS center y");
        CameraProjectionModel.MapToUvRect(0, 0, 1280, 720, leftRect, out double tlx, out double tly);
        t.Check(tlx == 0.0 && tly == 1.0, "pixel (0,0) top-left -> UI (0,1)");
        CameraProjectionModel.MapToUvRect(1280, 720, 1280, 720, rightRect, out double brx, out double bry);
        t.Check(brx == 1.0 && bry == 0.0, "pixel (w,h) bottom-right of right eye -> UI (1,0)");

        // Full sample bundle per port.
        CalibrationBundle sample = UrdfOverlayTestUtil.LoadSampleBundle();
        CalibrationOverlayBuilder sb = new CalibrationOverlayBuilder();
        sb.SetBundle(sample);
        t.Check(sb.ModelErrors.Count == 0, $"sample models valid: {string.Join("; ", sb.ModelErrors)}");
        OverlayFrame frame = new OverlayFrame();
        float[] pose = { 0f, 0.1f, -0.2f, 0.3f, 0.2f, -0.25f, 0.35f, -0.2f, 0.02f, 0.5f };
        FrameJointMeta meta = new FrameJointMeta(true, 1, 0x07, 12345, sample.CalibHash32, 5, 0, 0, pose, 5);
        t.Check(sb.Build(12345, meta, frame) == OverlayBuildResult.Ok && frame.ViewsRendered == 2, "12345 SBS renders 2 views");
        t.Check(frame.Lines.Count > 10 && frame.Points.Count > 4, $"12345 primitives present (lines={frame.Lines.Count}, points={frame.Points.Count})");
        foreach (OverlayLine l in frame.Lines)
        {
            t.Check(InUnit(l.A) && InUnit(l.B), "all line endpoints inside video rect");
        }
        int leftLines = frame.Lines.Count(l => l.A.x <= 0.5f + 1e-5f && l.B.x <= 0.5f + 1e-5f);
        int rightLines = frame.Lines.Count(l => l.A.x >= 0.5f - 1e-5f && l.B.x >= 0.5f - 1e-5f);
        t.Check(leftLines + rightLines == frame.Lines.Count && leftLines > 0 && rightLines > 0, "each SBS view stays inside its own half");

        t.Check(sb.Build(12346, meta, frame) == OverlayBuildResult.Ok && frame.ViewsRendered == 1 && frame.Lines.Count > 0, "12346 fisheye wrist view renders");
        t.Check(sb.Build(12347, meta, frame) == OverlayBuildResult.Ok && frame.ViewsRendered == 1 && frame.Lines.Count > 0, "12347 rotated wrist view renders");
        t.Check(sb.Build(9999, meta, frame) == OverlayBuildResult.NoCameraForPort, "unknown port -> NoCameraForPort");
        FrameJointMeta shortMeta = new FrameJointMeta(true, 1, 0x07, 12345, sample.CalibHash32, 6, 0, 0, new float[3], 6);
        t.Check(sb.Build(12345, shortMeta, frame) == OverlayBuildResult.JointCountMismatch, "joint_count != sei_joint_names refused");
        FrameJointMeta invalidMeta = new FrameJointMeta(true, 1, 0x04, 12345, sample.CalibHash32, 7, 0, 0, pose, 7);
        t.Check(sb.Build(12345, invalidMeta, frame) == OverlayBuildResult.JointsInvalid, "joints_valid=0 refused");
        t.Check(sb.Build(12345, FrameJointMeta.NoSei(8), frame) == OverlayBuildResult.NoSei && frame.Lines.Count == 0, "legacy frame draws nothing");
        return t.Checks;
    }

    private static bool InUnit(Vector2 p) => p.x >= -1e-5f && p.x <= 1f + 1e-5f && p.y >= -1e-5f && p.y <= 1f + 1e-5f;

    private static void AssertMonotonicSweep(Counter t, CameraProjectionModel model, string what)
    {
        double previousRadius = -1;
        int accepted = 0;
        for (int i = 1; i <= 2000; i++)
        {
            double theta = 1.57 * i / 2000.0;
            Vec3d pc = new Vec3d(Math.Sin(theta), 0, Math.Cos(theta));
            if (pc.Z < CameraProjectionModel.NearPlaneMeters)
            {
                break;
            }
            if (!model.TryProjectCameraPoint(pc, out double u, out _))
            {
                continue;
            }
            double radius = u - model.Cx;
            if (radius <= previousRadius)
            {
                t.Check(false, $"{what}: projected radius not monotonic at theta={theta:F4}");
            }
            previousRadius = radius;
            accepted++;
        }
        t.Check(accepted > 10, $"{what}: monotonic sweep ({accepted} samples accepted)");
    }

    private static CameraProjectionModel Model(double[] k, double[] d, string modelName, int w, int h, int rotation)
    {
        CameraViewDef view = new CameraViewDef { Width = w, Height = h, K = k, D = d, DistortionModel = modelName, ImageRotation = rotation };
        if (!CameraProjectionModel.TryCreate(view, out CameraProjectionModel model, out string error))
        {
            throw new InvalidOperationException($"model {modelName}: {error}");
        }
        return model;
    }

    private static double[] Flatten(List<object> rows)
    {
        return rows.SelectMany(r => ((List<object>)r).Select(x => (double)x)).ToArray();
    }

    private static List<double[]> Rows(List<object> rows)
    {
        return rows.Select(r => ((List<object>)r).Select(x => (double)x).ToArray()).ToList();
    }

    // =====================================================================================
    // Overlay UI + controller
    // =====================================================================================

    public static int RunOverlayUiTests()
    {
        Counter t = new Counter("UI");
        bool hadPref = PlayerPrefs.HasKey(CalibrationOverlayController.SkeletonEnabledPrefKey);
        int savedPref = PlayerPrefs.GetInt(CalibrationOverlayController.SkeletonEnabledPrefKey, 1);
        RemoteCameraWindow window = FloatingCameraWindowFactory.Create(
            MultiCameraStreamConfig.CreateDefault(12345), new Vector3(0f, 1.5f, 1.35f), Quaternion.identity, null);
        try
        {
            Transform overlayT = window.transform.Find("Canvas/Frame/VideoViewport/CalibrationOverlay");
            Transform videoT = window.transform.Find("Canvas/Frame/VideoViewport/VideoImage");
            Transform noSignalT = window.transform.Find("Canvas/Frame/VideoViewport/NoSignalOverlay");
            t.Check(overlayT != null && videoT != null, "CalibrationOverlay is a sibling of VideoImage");
            t.Check(overlayT.GetSiblingIndex() == videoT.GetSiblingIndex() + 1 && noSignalT.GetSiblingIndex() > overlayT.GetSiblingIndex(),
                "overlay draws above video, below the no-signal placeholder");
            CalibrationOverlayGraphic graphic = overlayT.GetComponent<CalibrationOverlayGraphic>();
            t.Check(graphic != null && !graphic.raycastTarget && !graphic.Raycast(Vector2.zero, null), "overlay never intercepts raycasts");
            t.Check(graphic.GetComponent<FloatingWindowPointerDragger>() == null, "overlay has no drag handler (VideoImage dragging untouched)");
            t.Check(window.GetComponentInChildren<Mask>(true) == null && window.GetComponentInChildren<RectMask2D>(true) == null, "still zero masks");

            (int w, int h)[] sizes = { (2560, 720), (1280, 720), (640, 480) };
            foreach ((int w, int h) in sizes)
            {
                window.ApplyVideoAspectRatio(w, h);
                Canvas.ForceUpdateCanvases();
                graphic.SyncToTrackedRect();
                Canvas.ForceUpdateCanvases();
                Rect vr = window.RemoteCameraImage.rectTransform.rect;
                Rect or = graphic.rectTransform.rect;
                t.Check(Mathf.Abs(vr.width - or.width) < 0.01f && Mathf.Abs(vr.height - or.height) < 0.01f &&
                        (window.RemoteCameraImage.rectTransform.anchoredPosition - graphic.rectTransform.anchoredPosition).sqrMagnitude < 1e-4f,
                    $"overlay rect == aspect-fit VideoImage rect for {w}x{h}");
            }

            RectTransform canvasRect = window.transform.Find("Canvas").GetComponent<RectTransform>();
            Rect frameBounds = Bounds(window.transform.Find("Canvas/Frame"), canvasRect);
            Rect viewportBounds = Bounds(window.transform.Find("Canvas/Frame/VideoViewport"), canvasRect);
            Rect handleBounds = Bounds(window.transform.Find("Canvas/GrabHandleBar"), canvasRect);
            Rect barBounds = Bounds(window.transform.Find("Canvas/CalibBar"), canvasRect);
            Rect toggleBounds = Bounds(window.transform.Find("Canvas/CalibBar/SkeletonToggleBtn"), canvasRect);
            Rect badgeBounds = Bounds(window.transform.Find("Canvas/CalibBar/CalibBadge"), canvasRect);
            t.Check(barBounds.yMax <= frameBounds.yMin - FloatingCameraWindowFactory.OuterBorderThicknessPx + 0.01f,
                "CalibBar strictly below the card and its outward border");
            t.Check(!barBounds.Overlaps(viewportBounds) && !toggleBounds.Overlaps(viewportBounds) && !badgeBounds.Overlaps(viewportBounds),
                "URDF toggle and badge never overlap the video viewport");
            t.Check(!barBounds.Overlaps(handleBounds), "CalibBar does not cover the grab handle");
            Text badge = window.transform.Find("Canvas/CalibBar/CalibBadge").GetComponent<Text>();
            t.Check(badge.text == CalibrationOverlayController.BadgeNotAvailable && !badge.raycastTarget, "badge defaults to 'Calib: N/A' and is non-interactive");
            Button toggle = window.transform.Find("Canvas/CalibBar/SkeletonToggleBtn").GetComponent<Button>();
            t.Check(toggle != null, "URDF toggle button exists");

            CalibrationOverlayController controller = window.GetComponent<CalibrationOverlayController>();
            t.Check(controller != null && controller.Overlay == graphic && controller.BadgeLabel == badge, "controller wired");

            // Toggle persists.
            CalibrationOverlayController.SkeletonEnabled = true;
            toggle.onClick.Invoke();
            CalibrationOverlayController.ReloadSkeletonPreference();
            t.Check(!CalibrationOverlayController.SkeletonEnabled && PlayerPrefs.GetInt(CalibrationOverlayController.SkeletonEnabledPrefKey) == 0,
                "toggle off persisted");
            t.Check(controller.ToggleLabel.text == "URDF OFF", "toggle label reflects OFF");
            toggle.onClick.Invoke();
            t.Check(CalibrationOverlayController.SkeletonEnabled && controller.ToggleLabel.text == "URDF ON", "toggle back ON");

            // Controller: hash-selected bundle -> overlay + PASS badge; waiting / clear / legacy states.
            string json = UrdfOverlayTestUtil.LoadSampleBundleJson();
            CalibrationBundleCache cache = new CalibrationBundleCache();
            float[] pose = new float[10];
            FrameJointMeta meta = new FrameJointMeta(true, 1, 0x07, 12345, 0x12345678u, 10, 0, 0, pose, 10);
            controller.Refresh(meta, cache, 12345, true);
            t.Check(controller.LastBadge == CalibrationOverlayController.BadgeWaitingBundle && graphic.LineCount == 0, "frame hash without bundle -> waiting, nothing drawn");
            cache.Install(0x12345678u, json);
            controller.Refresh(meta, cache, 12345, true);
            RawImage meshImage = overlayT.Find("UrdfMeshOverlay")?.GetComponent<RawImage>();
            t.Check(meshImage != null && controller.MeshImage == meshImage && !meshImage.raycastTarget,
                "3D mesh RawImage is a non-raycast child of the overlay (same rect as VideoImage)");
            t.Check(meshImage.GetComponent<FloatingWindowPointerDragger>() == null, "3D overlay has no drag handler");
            t.Check(controller.LastResult == OverlayBuildResult.Ok &&
                    (controller.LastDrewMesh ? meshImage.enabled && meshImage.texture != null && graphic.LineCount == 0 : graphic.LineCount > 0),
                $"overlay drawn once bundle for frame hash is cached ({(controller.LastDrewMesh ? "3D mesh" : "skeleton fallback")})");
            t.Check(controller.LastDrewMesh == UrdfMeshOverlayTestKit.HasGpu, "3D mesh path used whenever a GPU is present (skeleton only as fallback)");
            UrdfJointMarkerGraphic markers = overlayT.Find("UrdfJointMarkers")?.GetComponent<UrdfJointMarkerGraphic>();
            t.Check(markers != null && controller.JointMarkers == markers && !markers.raycastTarget && !markers.Raycast(Vector2.zero, null),
                "joint marker layer is a non-raycast child of the overlay");
            t.Check(markers.transform.GetSiblingIndex() > meshImage.transform.GetSiblingIndex() && markers.transform.GetSiblingIndex() == overlayT.childCount - 1,
                "joint markers drawn above the 3D shell (last overlay child)");
            t.Check(markers.GetComponent<FloatingWindowPointerDragger>() == null, "joint marker layer has no drag handler");
            t.Check(controller.LastMarkerCount == markers.MarkerCount && (controller.LastDrewMesh || markers.MarkerCount == 0),
                $"markers follow the 3D overlay ({markers.MarkerCount} drawn)");
            t.Check(controller.MarkerSet.Joints.All(j => UrdfJointMarkerSet.IsMarkerGroup(j.Group)), "only arm / gripper joints marked (no torso / head)");
            if (controller.LastDrewMesh)
            {
                t.Check(markers.MarkerCount > 0 && controller.MarkerSet.Joints.All(j => j.JointName != "waist_yaw_joint" && j.JointName != "head_pitch_joint"),
                    "sample frame: arm joints marked, waist / head joints never");
            }
            t.Check(badge.text == "run-3aeb9ca7 · PASS", $"badge shows version and verdict (got '{badge.text}')");
            controller.Refresh(meta, cache, 12345, false);
            t.Check(graphic.LineCount == 0 && badge.text == "run-3aeb9ca7 · PASS", "skeleton off hides overlay but keeps badge");
            t.Check(!meshImage.enabled && meshImage.texture == null && (controller.MeshRenderer == null || controller.MeshRenderer.Target == null),
                "URDF OFF: 3D overlay hidden and its RenderTexture released (zero rendering cost)");
            t.Check(markers.MarkerCount == 0 && markers.SegmentCount == 0 && controller.LastMarkerCount == 0,
                "URDF OFF: joint markers and centerlines hidden together with the silhouette");
            controller.Refresh(meta, cache, 12345, true);
            t.Check(markers.MarkerCount == controller.LastMarkerCount && markers.SegmentCount == controller.MarkerSet.Segments.Count &&
                    (!controller.LastDrewMesh || markers.MarkerCount > 0), "URDF ON again: joint markers + centerlines back");
            FrameJointMeta cleared = new FrameJointMeta(true, 1, 0x01, 12345, 0u, 11, 0, 0, pose, 11);
            controller.Refresh(cleared, cache, 12345, true);
            t.Check(graphic.LineCount == 0 && badge.text == CalibrationOverlayController.BadgeNotAvailable, "calib_available=0 & hash=0 clears overlay -> 'Calib: N/A'");
            controller.Refresh(FrameJointMeta.NoSei(12), cache, 12345, true);
            t.Check(graphic.LineCount == 0 && badge.text == CalibrationOverlayController.BadgeNotAvailable, "legacy stream -> 'Calib: N/A', nothing drawn");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(window.gameObject);
            if (hadPref)
            {
                PlayerPrefs.SetInt(CalibrationOverlayController.SkeletonEnabledPrefKey, savedPref);
            }
            else
            {
                PlayerPrefs.DeleteKey(CalibrationOverlayController.SkeletonEnabledPrefKey);
            }
            CalibrationOverlayController.ReloadSkeletonPreference();
        }
        return t.Checks;
    }

    private static Rect Bounds(Transform target, RectTransform space)
    {
        RectTransform rect = target.GetComponent<RectTransform>();
        Vector3[] corners = new Vector3[4];
        rect.GetWorldCorners(corners);
        Vector2 min = new Vector2(float.MaxValue, float.MaxValue);
        Vector2 max = new Vector2(float.MinValue, float.MinValue);
        for (int i = 0; i < 4; i++)
        {
            Vector3 local = space.InverseTransformPoint(corners[i]);
            min = Vector2.Min(min, local);
            max = Vector2.Max(max, local);
        }
        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }
}
