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
using Counter = UrdfOverlayTestUtil.Counter;

/// <summary>
/// Self-tests of the 3D URDF mesh overlay:
///  - MESH_ASSETS: Resources mesh_manifest + XRM1 pack (counts, bboxes, groups), OBJ parser, pack codec;
///  - DEX1: legacy *_dex1_motor_joint (rad) -> *_dex1_finger_joint_1 (m) fallback + mimic, live meters path;
///  - FILTER: torso / head (d435) never drawn, 4 cm near plane, 1.25x frustum + fold-back guards;
///  - GPU (needs a graphics device, skipped under -nographics): UrdfGhostMesh compiles with the two passes,
///    vertex-shader OpenCV projection (plumb_bob + tangential, equidistant fisheye, image_rotation 180,
///    SBS uv_rect) agrees with the C# model to sub-pixel, Z-prepass shades only the nearest surface,
///    near-plane / distortion-domain triangles produce zero fly-away pixels, real G1 frames align with
///    the CPU projection of every vertex.
/// Run: Unity -batchmode -projectPath . -executeMethod UrdfOverlayMeshSelfTest.Run -quit
/// </summary>
public static class UrdfOverlayMeshSelfTest
{
    public const string RealBundleFile = "g1_robot22_calib_bundle.json";
    public const string RealFrameFile = "g1_robot22_first_valid_frame.json";

    [MenuItem("Tools/Validation/URDF 3D Mesh Overlay Self-Test")]
    public static void Run()
    {
        try
        {
            int assets = RunMeshAssetTests();
            int dex1 = RunDex1Tests();
            int filter = RunFilterAndGuardTests();
            int style = RunStyleAndJointMarkerTests();
            int gpu = RunGpuTests(out string gpuNote);
            Debug.Log($"URDF_OVERLAY_MESH_ASSETS_SELF_TEST=PASS checks={assets}");
            Debug.Log($"URDF_OVERLAY_DEX1_SELF_TEST=PASS checks={dex1}");
            Debug.Log($"URDF_OVERLAY_FILTER_GUARD_SELF_TEST=PASS checks={filter}");
            Debug.Log($"URDF_OVERLAY_STYLE_JOINT_MARKER_SELF_TEST=PASS checks={style}");
            Debug.Log($"URDF_OVERLAY_GPU_SHADER_SELF_TEST={(gpu > 0 ? "PASS" : "SKIPPED")} checks={gpu} {gpuNote}");
            Debug.Log($"URDF_OVERLAY_MESH_SELF_TEST=PASS checks={assets + dex1 + filter + style + gpu}");
        }
        catch (Exception exception)
        {
            throw new BuildFailedException($"URDF 3D mesh overlay self-test failed: {exception}");
        }
    }

    public static CalibrationBundle LoadRealBundle()
    {
        return CalibrationBundleParser.Parse(File.ReadAllText(Path.Combine(UrdfOverlayTestUtil.TestDataDir, RealBundleFile)));
    }

    public static float[] LoadRealFrame()
    {
        Dictionary<string, object> root = OverlayJson.AsObject(OverlayJson.Parse(File.ReadAllText(Path.Combine(UrdfOverlayTestUtil.TestDataDir, RealFrameFile))));
        return OverlayJson.GetDoubleArray(root, "positions").Select(x => (float)x).ToArray();
    }

    // =====================================================================================
    // Mesh assets
    // =====================================================================================

    public static int RunMeshAssetTests()
    {
        Counter t = new Counter("MESH_ASSETS");
        TextAsset manifestAsset = Resources.Load<TextAsset>(UrdfMeshLibrary.ManifestResource);
        TextAsset packAsset = Resources.Load<TextAsset>(UrdfMeshLibrary.MeshPackResource);
        t.Check(manifestAsset != null && packAsset != null, "manifest + mesh pack load through Resources (packed into the APK)");
        t.Check(AssetDatabase.GetAssetPath(packAsset).StartsWith("Assets/Resources/", StringComparison.Ordinal), "pack lives under Assets/Resources");
        UrdfMeshManifest manifest = UrdfMeshManifest.Parse(manifestAsset.text);
        t.Check(manifest.SchemaVersion == 1 && manifest.Units.StartsWith("meters", StringComparison.Ordinal), "manifest schema 1, meters");
        t.Check(manifest.Links.Count == 27 && manifest.TotalLinks == 27 && manifest.TotalUniqueMeshes == 24, "27 links / 24 unique meshes");
        t.Check(manifest.Links.Count(l => l.PartGroup == UrdfMeshGroups.Torso || l.PartGroup == UrdfMeshGroups.Head) == 7 &&
                manifest.Links.Where(l => l.PartGroup == UrdfMeshGroups.Torso || l.PartGroup == UrdfMeshGroups.Head).All(l => !l.DefaultVisible),
            "torso/head links present in manifest but default_visible=false");

        List<UrdfMeshLinkDef> render = manifest.SelectRenderLinks();
        t.Check(render.Count == 20, $"20 render links ({render.Count})");
        t.Check(render.Count(l => l.PartGroup == UrdfMeshGroups.LeftArm) == 7 && render.Count(l => l.PartGroup == UrdfMeshGroups.RightArm) == 7,
            "7 links per arm");
        t.Check(render.Count(l => l.PartGroup == UrdfMeshGroups.LeftGripper) == 3 && render.Count(l => l.PartGroup == UrdfMeshGroups.RightGripper) == 3,
            "3 Dex1 links per gripper (base + 2 fingers)");
        t.Check(render.All(l => UrdfMeshGroups.IsDefaultRenderGroup(l.PartGroup)), "no torso/head link selected");
        t.Check(manifest.SelectRenderLinks(new[] { UrdfMeshGroups.Torso }).Count == 0, "torso cannot be selected (default_visible=false)");

        List<UrdfMeshData> pack = UrdfMeshBinary.Read(packAsset.bytes);
        t.Check(pack.Count == 17, $"17 unique arm/gripper meshes packed ({pack.Count})");
        foreach (UrdfMeshLinkDef link in render)
        {
            UrdfMeshData data = pack.FirstOrDefault(m => m.Name == link.MeshFile);
            t.Check(data != null, $"{link.MeshFile} packed");
            t.Check(data.VertexCount == link.Vertices && data.TriangleCount == link.Triangles, $"{link.MeshFile} counts match manifest");
            data.GetBounds(out double[] min, out double[] max);
            for (int a = 0; a < 3; a++)
            {
                t.Near(min[a], link.BboxMin[a], 2e-4, $"{link.MeshFile} bbox min[{a}] (raw URDF frame, no X mirror)");
                t.Near(max[a], link.BboxMax[a], 2e-4, $"{link.MeshFile} bbox max[{a}]");
            }
            t.Check(link.Scale.All(s => s == 1.0) && link.VisualOriginXyz.All(x => x == 0.0), $"{link.LinkName} visual origin/scale parsed");
        }
        t.Check(pack.Where(m => m.Name.StartsWith("torso", StringComparison.Ordinal) || m.Name.StartsWith("head", StringComparison.Ordinal) ||
                                m.Name.StartsWith("pelvis", StringComparison.Ordinal) || m.Name.StartsWith("waist", StringComparison.Ordinal) ||
                                m.Name.StartsWith("logo", StringComparison.Ordinal)).Count() == 0,
            "torso/head meshes are not shipped");

        UrdfMeshLibrary lib = UrdfMeshLibrary.Build(manifest, pack);
        try
        {
            t.Check(lib.Items.Count == 20 && lib.MissingMeshes.Count == 0 && lib.MeshesByFile.Count == 17, "library: 20 items over 17 GPU meshes");
            t.Check(lib.UniqueTriangles == 68752, $"unique triangles {lib.UniqueTriangles}");
            t.Check(lib.TotalTriangles == 91288, $"drawn triangles per view {lib.TotalTriangles}");
            foreach (UrdfMeshRenderItem item in lib.Items)
            {
                t.Check(item.Mesh != null && item.Mesh.vertexCount == item.Data.VertexCount && item.Mesh.GetIndexCount(0) == item.Data.Indices.Length,
                    $"{item.LinkName} GPU mesh");
                t.Check(item.Mesh.normals.Length == item.Data.VertexCount, $"{item.LinkName} has normals for the Fresnel rim");
                t.Check(item.ColorSlot == UrdfMeshGroups.ColorSlot(item.Group) && item.BoundsRadius > 0.005, $"{item.LinkName} color slot + bounds");
            }
            t.Check(lib.Items.Count(i => i.LinkName == "left_dex1_finger_link_1" || i.LinkName == "right_dex1_finger_link_2") == 2, "Dex1 fingers bound by link name");
        }
        finally
        {
            lib.Dispose();
        }

        // Codec round trip and corruption guards.
        UrdfMeshData probe = new UrdfMeshData { Name = "probe", Positions = new[] { 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, Indices = new[] { 0, 1, 2, 0, 2, 3 } };
        byte[] bytes = UrdfMeshBinary.Write(new[] { probe });
        UrdfMeshData back = UrdfMeshBinary.Read(bytes)[0];
        t.Check(back.Name == "probe" && back.Positions.SequenceEqual(probe.Positions) && back.Indices.SequenceEqual(probe.Indices), "XRM1 round trip");
        byte[] badMagic = (byte[])bytes.Clone();
        badMagic[0] ^= 0xFF;
        t.Check(Throws(() => UrdfMeshBinary.Read(badMagic)), "bad magic rejected");
        t.Check(Throws(() => UrdfMeshBinary.Read(bytes.Take(bytes.Length - 3).ToArray())), "truncated pack rejected");

        UrdfMeshData obj = UrdfObjParser.Parse("q", "# c\nv 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nf 1/1/1 2/2/2 3/3/3 4/4/4\nf -4 -3 -1\n");
        t.Check(obj.VertexCount == 4 && obj.TriangleCount == 3 && obj.Indices.SequenceEqual(new[] { 0, 1, 2, 0, 2, 3, 0, 1, 3 }),
            "OBJ: polygon fan, v/vt/vn tokens and negative indices");
        t.Check(Throws(() => UrdfObjParser.Parse("bad", "v 0 0 0\nf 1 2 3\n")), "OBJ face index out of range rejected");
        return t.Checks;
    }

    // =====================================================================================
    // Dex1 motor -> finger compatibility
    // =====================================================================================

    public static int RunDex1Tests()
    {
        Counter t = new Counter("DEX1");
        t.Near(UrdfForwardKinematics.Dex1MotorToFingerMeters(0.0), -0.02, 1e-15, "motor 0 rad -> -0.02 m");
        t.Near(UrdfForwardKinematics.Dex1MotorToFingerMeters(1.0), -0.02 + 0.00809090909090909, 1e-15, "motor 1 rad");
        t.Near(UrdfForwardKinematics.Dex1MotorToFingerMeters(5.22510672), -0.02 + 0.00809090909090909 * 5.22510672, 1e-12, "robot22 left motor 5.225 rad");
        t.Near(UrdfForwardKinematics.Dex1MotorToFingerMeters(100.0), 0.0245, 1e-15, "clamped to 0.0245 m");
        t.Near(UrdfForwardKinematics.Dex1MotorToFingerMeters(-3.0), -0.02, 1e-15, "clamped to -0.02 m");
        t.Near(UrdfForwardKinematics.Dex1MotorToFingerMeters(5.5), 0.0245, 1e-15, "5.5 rad hits the open limit exactly");

        // Historical robot22 MCAP: sei 29/30 = *_dex1_motor_joint (rad), finger sei_index = -1.
        CalibrationBundle bundle = LoadRealBundle();
        float[] q = LoadRealFrame();
        t.Check(bundle.SeiJointNames[29] == "left_dex1_motor_joint" && bundle.SeiJointNames[30] == "right_dex1_motor_joint", "legacy SEI names");
        t.Check(bundle.Joints.First(j => j.Name == "left_dex1_finger_joint_1").SeiIndex == -1, "legacy finger sei_index = -1");
        UrdfForwardKinematics fk = new UrdfForwardKinematics(bundle);
        t.Check(fk.Dex1MotorFallbackCount == 2, "both grippers use the motor fallback");
        fk.Compute(q);
        foreach ((string side, int idx) in new[] { ("left", 29), ("right", 30) })
        {
            double expected = Math.Min(0.0245, Math.Max(-0.02, -0.02 + 0.00809090909090909 * q[idx]));
            fk.TryGetJointValue($"{side}_dex1_finger_joint_1", out double f1);
            fk.TryGetJointValue($"{side}_dex1_finger_joint_2", out double f2);
            t.Near(f1, expected, 1e-9, $"{side} finger_joint_1 from motor {q[idx]:F4} rad");
            t.Near(f2, expected, 1e-9, $"{side} finger_joint_2 mimics joint_1 (multiplier 1)");
            fk.TryGetLinkPose($"{side}_dex1_base_link", out RigidTransform basePose);
            fk.TryGetLinkPose($"{side}_dex1_finger_link_1", out RigidTransform l1);
            fk.TryGetLinkPose($"{side}_dex1_finger_link_2", out RigidTransform l2);
            Vec3d d1 = basePose.Inverse().TransformPoint(l1.Translation);
            Vec3d d2 = basePose.Inverse().TransformPoint(l2.Translation);
            t.Near(d1.Y, -expected, 1e-9, $"{side} finger 1 slides along -Y (axis [0,-1,0])");
            t.Near(d2.Y, expected, 1e-9, $"{side} finger 2 slides along +Y (axis [0,1,0])");
            t.Check(Math.Abs(d1.X) < 1e-12 && Math.Abs(d2.Z) < 1e-12, $"{side} fingers move only along Y");
        }
        float[] nan = (float[])q.Clone();
        nan[29] = float.NaN;
        fk.Compute(nan);
        fk.TryGetJointValue("left_dex1_finger_joint_1", out double nanFinger);
        t.Check(nanFinger == 0.0, "NaN motor value ignored (no fallback, q = 0)");
        float[] shortQ = q.Take(29).ToArray();
        fk.Compute(shortQ);
        fk.TryGetJointValue("right_dex1_finger_joint_1", out double shortFinger);
        t.Check(shortFinger == 0.0, "missing motor slot -> no fallback");

        // Live eva-00 teleop_server: sei 29/30 = *_dex1_finger_joint_1 in meters (no conversion).
        string json = File.ReadAllText(Path.Combine(UrdfOverlayTestUtil.TestDataDir, RealBundleFile))
            .Replace("\"left_dex1_motor_joint\"", "\"left_dex1_finger_joint_1\"")
            .Replace("\"right_dex1_motor_joint\"", "\"right_dex1_finger_joint_1\"");
        CalibrationBundle live = CalibrationBundleParser.Parse(json);
        live.Joints.First(j => j.Name == "left_dex1_finger_joint_1").SeiIndex = 29;
        live.Joints.First(j => j.Name == "right_dex1_finger_joint_1").SeiIndex = 30;
        UrdfForwardKinematics liveFk = new UrdfForwardKinematics(live);
        t.Check(liveFk.Dex1MotorFallbackCount == 0, "live bundle: no fallback");
        float[] liveQ = (float[])q.Clone();
        liveQ[29] = 0.0123f;
        liveQ[30] = -0.015f;
        liveFk.Compute(liveQ);
        liveFk.TryGetJointValue("left_dex1_finger_joint_1", out double lf);
        liveFk.TryGetJointValue("right_dex1_finger_joint_2", out double rf2);
        t.Near(lf, 0.0123, 1e-7, "live meters used directly");
        t.Near(rf2, -0.015, 1e-7, "live mimic joint_2 follows");
        return t.Checks;
    }

    // =====================================================================================
    // torso/head filter, near plane and guards
    // =====================================================================================

    public static int RunFilterAndGuardTests()
    {
        Counter t = new Counter("FILTER");
        CalibrationBundle bundle = LoadRealBundle();
        float[] q = LoadRealFrame();
        CalibrationOverlayBuilder builder = new CalibrationOverlayBuilder();
        builder.SetBundle(bundle);
        OverlayFrame frame = new OverlayFrame();
        t.Check(builder.BuildWithPositions(12345, q, frame) == OverlayBuildResult.Ok && frame.ViewsRendered == 2, "real G1 head SBS builds");
        t.Check(frame.Lines.Count > 0, "arm skeleton fallback lines present");
        Color head = Hex("#76FF03"), torso = Hex("#FFD600"), leftLeg = Hex("#69F0AE"), rightLeg = Hex("#FFAB40");
        t.Check(frame.Lines.All(l => !Same(l.Color, head) && !Same(l.Color, torso) && !Same(l.Color, leftLeg) && !Same(l.Color, rightLeg)),
            "no torso/head/leg (#76FF03 diagonal) skeleton line in NORMAL head views");
        t.Check(bundle.SkeletonEdges.Where(e => !builder.IsSkeletonEdgeVisible(e)).All(e => e.Group == "torso" || e.Group == "head" || e.Group.EndsWith("_leg", StringComparison.Ordinal)),
            "only torso/head/leg edges hidden");
        t.Check(bundle.SkeletonEdges.Count(e => builder.IsSkeletonEdgeVisible(e)) == 20, "20 arm/gripper edges remain (10 per side)");

        // Root cause: d435_link is 2.78 cm in front of calibrated_head_optical.
        UrdfForwardKinematics fk = builder.Kinematics;
        CameraViewDef left = bundle.FindCamera(12345).Views[0];
        builder.TryGetModel(left, out CameraProjectionModel model);
        fk.TryGetLinkPose(left.OpticalLink, out RigidTransform worldFromOptical);
        RigidTransform cameraFromWorld = worldFromOptical.Inverse();
        fk.TryGetLinkPose("d435_link", out RigidTransform d435);
        fk.TryGetLinkPose("torso_link", out RigidTransform torsoPose);
        Vec3d d435c = cameraFromWorld.TransformPoint(d435.Translation);
        Vec3d torsoC = cameraFromWorld.TransformPoint(torsoPose.Translation);
        t.Near(d435c.Z, 0.0278, 0.002, "d435_link sits ~2.78 cm in front of the head-left optical center");
        t.Check(!model.TryProjectOverlayPoint(d435c, out _, out _), "d435_link rejected by the 4 cm near plane");
        Vec3d ca = torsoC, cb = d435c;
        bool kept = model.ClipSegmentToOverlayFrustum(ref ca, ref cb);
        t.Check(!kept || Math.Min(ca.Z, cb.Z) >= CameraProjectionModel.NearPlaneMeters - 1e-9,
            $"torso_link -> d435_link endpoint clipped at the 4 cm near plane (z {torsoC.Z:F3} -> {d435c.Z:F3}), never projected from 2.78 cm");
        t.Check(!bundle.SkeletonEdges.Where(e => e.ToLink == "d435_link").Any(builder.IsSkeletonEdgeVisible), "torso_link -> d435_link edge (group head) hidden by default");

        // Overlay domain guards.
        t.Near(model.GuardX, 1.25 * Math.Max(model.Cx, model.Width - model.Cx) / model.Fx, 1e-12, "guard |x/z| = 1.25 max(cx, W-cx)/fx");
        t.Near(model.GuardY, 1.25 * Math.Max(model.Cy, model.Height - model.Cy) / model.Fy, 1e-12, "guard |y/z| = 1.25 max(cy, H-cy)/fy");
        t.Check(!model.TryProjectOverlayPoint(new Vec3d(model.GuardX * 1.01, 0, 1), out _, out _), "outside frustum guard rejected");
        t.Check(model.TryProjectOverlayPoint(new Vec3d(model.GuardX * 0.99, 0, 1), out _, out _), "inside frustum guard accepted");
        CameraProjectionModel barrel = Model(new double[] { 500, 0, 640, 0, 500, 360, 0, 0, 1 }, new[] { -0.5, 0.0, 0.0, 0.0 }, 1280, 720);
        for (double r = 0.05; r < 1.2; r += 0.05)
        {
            double h = 1e-6;
            double numeric = ((r + h) * (1 - 0.5 * (r + h) * (r + h)) - (r - h) * (1 - 0.5 * (r - h) * (r - h))) / (2 * h);
            t.Near(barrel.RadialDerivative(r * r), numeric, 1e-6, $"d(r_d)/dr at r={r:F2}");
        }
        t.Check(!barrel.IsInsideOverlayDomain(0.85, 0), "fold-back region (d r_d/dr < 0) rejected");
        t.Check(barrel.IsInsideOverlayDomain(0.6, 0), "monotonic region accepted");
        // Rational model whose radial factor (1 + 0.3 r^2) / (1 + 2 r^2) decays below 0.2 while r_d stays monotonic.
        CameraProjectionModel radialFloor = Model(new double[] { 100, 0, 320, 0, 100, 240, 0, 0, 1 }, new[] { 0.3, 0.0, 0.0, 0.0, 0.0, 2.0, 0, 0 }, 640, 480);
        bool sawLowRadial = false;
        for (double r = 0.5; r < radialFloor.GuardX; r += 0.05)
        {
            double factor = (1 + 0.3 * r * r) / (1 + 2.0 * r * r);
            t.Check(radialFloor.RadialDerivative(r * r) > 0, $"rational model monotonic at r={r:F2}");
            t.Check(radialFloor.IsInsideOverlayDomain(r, 0) == factor > CameraProjectionModel.MinRadialFactor, $"radial factor {factor:F3} guard at r={r:F2}");
            sawLowRadial |= factor <= CameraProjectionModel.MinRadialFactor;
        }
        t.Check(sawLowRadial, "rational model exercises the radial > 0.2 guard");

        Vec3d a = new Vec3d(-5, 0, 1), b = new Vec3d(0.1, 0.05, 1);
        t.Check(model.ClipSegmentToOverlayFrustum(ref a, ref b) && Math.Abs(a.X / a.Z + model.GuardX) < 1e-9, "segment clipped exactly at the -x guard plane");
        Vec3d c0 = new Vec3d(0, 0, 0.01), c1 = new Vec3d(0.1, 0, 0.03);
        t.Check(!model.ClipSegmentToOverlayFrustum(ref c0, ref c1), "segment closer than the 4 cm near plane dropped");
        return t.Checks;
    }

    // =====================================================================================
    // High-contrast palette + active joint markers (CPU, also under -nographics)
    // =====================================================================================

    public static int RunStyleAndJointMarkerTests()
    {
        Counter t = new Counter("STYLE_MARKERS");

        // Palette: left = fluorescent orange #FF4500, right = vivid magenta #FF00A8; sharp near-opaque rims.
        string[] fills = { "#FF4500", "#FF4500", "#FF00A8", "#FF00A8" };
        string[] rims = { "#FF7A00", "#FF9E2C", "#FF4FD0", "#FF80DF" };
        t.Check(UrdfMeshOverlayRenderer.ShellColors.Length == 4 && UrdfMeshOverlayRenderer.RimColors.Length == 4, "4 color slots");
        for (int i = 0; i < 4; i++)
        {
            Color fill = UrdfMeshOverlayRenderer.ShellColors[i], rim = UrdfMeshOverlayRenderer.RimColors[i];
            t.Check(Same(fill, Hex(fills[i])), $"slot {i} fill {fills[i]}");
            t.Check(fill.a >= 0.34f && fill.a <= 0.42f, $"slot {i} fill alpha {fill.a:F2} in [0.34, 0.42]");
            t.Check(Same(rim, Hex(rims[i])), $"slot {i} rim {rims[i]}");
            t.Check(rim.a >= 0.93f && rim.a <= 0.97f, $"slot {i} rim alpha {rim.a:F2} ~0.95 (near-opaque outline)");
            Color.RGBToHSV(fill, out _, out float sat, out float val);
            t.Check(sat > 0.99f && val > 0.99f, $"slot {i} fill fully saturated (s={sat:F2}, v={val:F2})");
        }
        t.Check(UrdfMeshGroups.ColorSlot(UrdfMeshGroups.LeftArm) == 0 && UrdfMeshGroups.ColorSlot(UrdfMeshGroups.LeftGripper) == 1 &&
                UrdfMeshGroups.ColorSlot(UrdfMeshGroups.RightArm) == 2 && UrdfMeshGroups.ColorSlot(UrdfMeshGroups.RightGripper) == 3,
            "left arm/gripper -> orange slots 0/1, right arm/gripper -> magenta slots 2/3");
        Vector4 shape = UrdfMeshOverlayRenderer.RimShape;
        t.Check(shape.x > 0.5f && shape.y > shape.x && shape.y - shape.x <= 0.2f && shape.z >= 2.5f,
            $"Fresnel rim is sharp: narrow silhouette band [{shape.x:F2}, {shape.y:F2}], power {shape.z:F1}");
        string source = File.ReadAllText(Path.Combine(Application.dataPath, "Resources", "UrdfOverlay", "UrdfGhostMesh.shader"));
        t.Check(source.Contains("_RimShape") && source.Contains("pow(facing, _RimShape.z)") && source.Contains("smoothstep(_RimShape.x, _RimShape.y, facing)"),
            "shader uses the tunable sharp Fresnel (_RimShape)");
        t.Check(JointMarkerStyle.OutlineRadiusPx > JointMarkerStyle.FillRadiusPx && JointMarkerStyle.FillRadiusPx > JointMarkerStyle.CoreRadiusPx &&
                JointMarkerStyle.CoreRadiusPx > 0f, "marker = dark ring > yellow disc > white core");
        t.Check(Same(JointMarkerStyle.FillColor, Hex("#FFF500")) && JointMarkerStyle.FillColor.a == 1f && Same(JointMarkerStyle.CoreColor, Hex("#FFFFFF")),
            "marker fill #FFF500 (opaque) + white core");
        t.Check(JointMarkerStyle.OutlineColor.r < 0.1f && JointMarkerStyle.OutlineColor.a >= 0.85f, "marker outline dark and near-opaque");

        // Active joint selection: arm + gripper groups only, never torso / head / legs / fixed joints.
        CalibrationBundle bundle = LoadRealBundle();
        float[] q = LoadRealFrame();
        UrdfMeshManifest manifest = UrdfMeshManifest.Parse(Resources.Load<TextAsset>(UrdfMeshLibrary.ManifestResource).text);
        Dictionary<string, string> groups = UrdfJointMarkerSet.LinkGroupsFrom(manifest);
        t.Check(groups.ContainsValue(UrdfMeshGroups.Torso) && groups.ContainsValue(UrdfMeshGroups.Head), "full manifest map also lists torso/head links (must be rejected)");
        UrdfJointMarkerSet set = new UrdfJointMarkerSet();
        set.Bind(bundle, groups);
        IReadOnlyList<UrdfJointMarkerSet.ActiveJoint> joints = set.Joints;
        t.Check(joints.Count == 18, $"18 active joints (7 per arm + 2 Dex1 fingers per gripper), got {joints.Count}");
        t.Check(joints.Count(j => j.Group == UrdfMeshGroups.LeftArm) == 7 && joints.Count(j => j.Group == UrdfMeshGroups.RightArm) == 7,
            "7 arm joints per side");
        t.Check(joints.Count(j => j.Group == UrdfMeshGroups.LeftGripper) == 2 && joints.Count(j => j.Group == UrdfMeshGroups.RightGripper) == 2,
            "2 finger joints per gripper (finger_joint_1 + mimic finger_joint_2)");
        t.Check(joints.All(j => UrdfJointMarkerSet.IsMarkerGroup(j.Group) && j.Slot == UrdfMeshGroups.ColorSlot(j.Group)), "only left/right arm + gripper groups");
        t.Check(joints.All(j => !j.JointName.StartsWith("waist", StringComparison.Ordinal) && !j.JointName.Contains("hip") &&
                                !j.JointName.Contains("knee") && !j.JointName.Contains("ankle") && !j.JointName.StartsWith("head", StringComparison.Ordinal)),
            "no waist / torso / head / leg joints");
        Dictionary<string, UrdfJointDef> byName = bundle.Joints.ToDictionary(j => j.Name, j => j);
        t.Check(joints.All(j => !string.Equals(byName[j.JointName].Type, "fixed", StringComparison.OrdinalIgnoreCase)), "only non-fixed (active) joints");
        t.Check(!UrdfJointMarkerSet.IsMarkerGroup(UrdfMeshGroups.Torso) && !UrdfJointMarkerSet.IsMarkerGroup(UrdfMeshGroups.Head) &&
                !UrdfJointMarkerSet.IsMarkerGroup(null), "torso/head are never marker groups");

        // Projection: exact C# OpenCV model of every view, near plane + guards, inside the image, inside the view rect.
        CalibrationOverlayBuilder builder = new CalibrationOverlayBuilder { EmitSkeleton = false };
        builder.SetBundle(bundle);
        OverlayFrame frame = new OverlayFrame();
        int total = 0;
        foreach (int port in new[] { 12345, 12346, 12347 })
        {
            t.Check(builder.BuildWithPositions(port, q, frame) == OverlayBuildResult.Ok, $"{port}: FK built");
            CameraDef cam = bundle.FindCamera(port);
            int count = set.Build(builder, cam);
            total += count;
            t.Check(set.LastViewsRendered == cam.Views.Count, $"{port}: every view processed");
            // Independent reference: every joint origin that projects inside its view image is marked, nothing else.
            List<Vector2> expected = new List<Vector2>();
            foreach (CameraViewDef view in cam.Views)
            {
                builder.TryGetModel(view, out CameraProjectionModel model);
                builder.Kinematics.TryGetLinkPose(view.OpticalLink, out RigidTransform worldFromOptical);
                RigidTransform cameraFromWorld = worldFromOptical.Inverse();
                foreach (UrdfJointMarkerSet.ActiveJoint j in joints)
                {
                    builder.Kinematics.TryGetLinkPose(j.ChildLink, out RigidTransform pose);
                    Vec3d pc = cameraFromWorld.TransformPoint(pose.Translation);
                    if (pc.Z >= CameraProjectionModel.NearPlaneMeters && model.TryProjectOverlayPoint(pc, out double u, out double v) &&
                        u >= 0 && v >= 0 && u <= model.Width - 1 && v <= model.Height - 1)
                    {
                        double xN = view.UvRect[0] + (u + 0.5) / view.Width * view.UvRect[2];
                        double yN = view.UvRect[1] + (1.0 - (v + 0.5) / view.Height) * view.UvRect[3];
                        expected.Add(new Vector2((float)xN, (float)yN));
                    }
                }
            }
            t.Check(count == expected.Count && count + set.LastRejected == joints.Count * cam.Views.Count,
                $"{port}: {count} markers == C# reference {expected.Count} (rejected {set.LastRejected})");
            foreach (Vector2 e in expected)
            {
                t.Check(set.Markers.Any(m => (m.Position - e).magnitude < 1e-6f), $"{port}: marker at reference {e}");
            }
            foreach (JointMarker m in set.Markers)
            {
                t.Check(m.Position.x >= m.ClipRect.x && m.Position.x <= m.ClipRect.z && m.Position.y >= m.ClipRect.y && m.Position.y <= m.ClipRect.w,
                    $"{port}: marker inside its own view rect");
                t.Check(m.Depth >= CameraProjectionModel.NearPlaneMeters && m.Slot >= 0 && m.Slot < 4, $"{port}: marker depth >= 4 cm, valid slot");
            }
            for (int i = 1; i < set.Markers.Count; i++)
            {
                t.Check(set.Markers[i - 1].Depth >= set.Markers[i].Depth, $"{port}: markers sorted far-to-near");
            }
        }
        t.Check(total > 0, $"real G1 frame produces visible joint markers ({total})");

        // Zero stray markers: joints behind / too close to the lens or far outside the frustum are rejected.
        CameraViewDef headLeft = bundle.FindCamera(12345).Views[0];
        builder.BuildWithPositions(12345, q, frame);
        builder.TryGetModel(headLeft, out CameraProjectionModel headModel);
        t.Check(!headModel.TryProjectOverlayPoint(new Vec3d(0, 0, 0.03), out _, out _), "joint 3 cm in front of the lens rejected");
        t.Check(!headModel.TryProjectOverlayPoint(new Vec3d(0, 0, -0.5), out _, out _), "joint behind the camera rejected");
        t.Check(!headModel.TryProjectOverlayPoint(new Vec3d(headModel.GuardX * 1.2, 0, 1), out _, out _), "joint outside the 1.25x frustum rejected");

        // Unbound / no groups -> no markers; re-bind keeps the same selection.
        UrdfJointMarkerSet empty = new UrdfJointMarkerSet();
        empty.Bind(bundle, new Dictionary<string, string>());
        t.Check(empty.Joints.Count == 0 && empty.Build(builder, bundle.FindCamera(12345)) == 0, "no link groups -> no markers");
        set.Bind(bundle, groups);
        t.Check(set.Joints.Count == 18, "re-bind to the same bundle is a no-op");
        return t.Checks;
    }

    // =====================================================================================
    // GPU shader
    // =====================================================================================

    public static int RunGpuTests(out string note)
    {
        Counter t = new Counter("GPU");
        Shader shader = Resources.Load<Shader>(UrdfMeshOverlayRenderer.ShaderResource);
        string source = File.ReadAllText(Path.Combine(Application.dataPath, "Resources", "UrdfOverlay", "UrdfGhostMesh.shader"));
        int pass0 = source.IndexOf("Name \"URDF_ZPREPASS\"", StringComparison.Ordinal);
        int pass1 = source.IndexOf("Name \"URDF_GHOST_SHELL\"", StringComparison.Ordinal);
        if (!UrdfMeshOverlayTestKit.HasGpu)
        {
            note = "(no graphics device: run without -nographics)";
            return 0;
        }
        t.Check(shader != null && !ShaderUtil.ShaderHasError(shader) && shader.isSupported, "UrdfGhostMesh compiles without errors and is supported");
        t.Check(shader.passCount == 2, "two passes");
        string p0 = source.Substring(pass0, pass1 - pass0), p1 = source.Substring(pass1);
        t.Check(p0.Contains("ColorMask 0") && p0.Contains("ZWrite On") && p0.Contains("ZTest LEqual"), "pass 0 = Z-prepass (ColorMask 0, ZWrite On, ZTest LEqual)");
        t.Check(p1.Contains("ZWrite Off") && p1.Contains("ZTest Equal"), "pass 1 = shell (ZWrite Off, ZTest Equal)");
        Material probeMat = new Material(shader);
        t.Check(probeMat.GetPassName(0) == "URDF_ZPREPASS" && probeMat.GetPassName(1) == "URDF_GHOST_SHELL", "pass order");
        UnityEngine.Object.DestroyImmediate(probeMat);

        _maxCentroidErrorPx = 0;
        // Synthetic projection accuracy: small quads seen through strong lens models.
        double[] k1280 = { 600, 0, 655.5, 0, 610, 352.25, 0, 0, 1 };
        ProjectionCase(t, "plumb_bob k1/k2/p1/p2/k3", k1280, new[] { -0.28, 0.09, 0.0012, -0.0008, -0.012 }, "plumb_bob", 1280, 720, 0,
            new double[] { 0, 0, 1, 1 }, new Vec3d(0.42, 0.21, 1.0));
        ProjectionCase(t, "rational 8 coefficients", k1280, new[] { 0.3, -0.05, 0.001, 0.0005, 0.01, 0.6, -0.04, 0.02 }, "rational_polynomial", 1280, 720, 0,
            new double[] { 0, 0, 1, 1 }, new Vec3d(-0.5, -0.3, 1.1));
        ProjectionCase(t, "equidistant fisheye 55 deg", new double[] { 280, 0, 322, 0, 281, 238, 0, 0, 1 }, new[] { 0.05, -0.01, 0.002, -0.0005 }, "equidistant",
            640, 480, 0, new double[] { 0, 0, 1, 1 }, new Vec3d(1.1, 0.5, 0.8));
        ProjectionCase(t, "image_rotation 180", k1280, new[] { -0.2, 0.05, 0, 0, 0 }, "plumb_bob", 1280, 720, 180,
            new double[] { 0, 0, 1, 1 }, new Vec3d(0.3, -0.12, 0.9));
        ProjectionCase(t, "SBS right eye uv_rect", k1280, new[] { 0.05, -0.04, 0, 0, 0 }, "plumb_bob", 1280, 720, 0,
            new double[] { 0.5, 0, 0.5, 1 }, new Vec3d(-0.2, 0.1, 0.8));

        // Z-prepass: front quad alone vs front quad + hidden quad behind it -> identical pixels.
        Color32[] frontOnly = RenderSynthetic(k1280, new double[0], "plumb_bob", 1280, 720, 0, new double[] { 0, 0, 1, 1 },
            new[] { Quad(new Vec3d(0, 0, 1.0), 0.08) }, out _);
        Color32[] stacked = RenderSynthetic(k1280, new double[0], "plumb_bob", 1280, 720, 0, new double[] { 0, 0, 1, 1 },
            new[] { Quad(new Vec3d(0, 0, 1.0), 0.08), Quad(new Vec3d(0.01, 0.0, 1.3), 0.15), Quad(new Vec3d(-0.01, 0.01, 1.6), 0.2) }, out _);
        int centerX = 640, centerY = 360;
        Color32 f = frontOnly[centerY * 1280 + centerX], s = stacked[centerY * 1280 + centerX];
        t.Check(f.a > 0 && f.a < 200, $"front shell is translucent (alpha {f.a})");
        t.Check(f.r == s.r && f.g == s.g && f.b == s.b && f.a == s.a, $"Z-prepass + ZTest Equal: hidden shells add nothing ({f} vs {s})");
        int interior = 0, differing = 0;
        for (int y = 1; y < 719; y++)
        {
            for (int x = 1; x < 1279; x++)
            {
                bool full = true;
                for (int dy = -1; dy <= 1 && full; dy++)
                {
                    for (int dx = -1; dx <= 1 && full; dx++)
                    {
                        full = frontOnly[(y + dy) * 1280 + x + dx].a > 0;
                    }
                }
                if (!full)
                {
                    continue;
                }
                interior++;
                differing += frontOnly[y * 1280 + x].Equals(stacked[y * 1280 + x]) ? 0 : 1;
            }
        }
        t.Check(interior > 2000 && differing == 0, $"every front-shell pixel shaded exactly once: {differing}/{interior} interior pixels changed by hidden shells");
        t.Check(stacked.Count(p => p.a > 0) > frontOnly.Count(p => p.a > 0), "hidden shells still visible where they are not occluded");

        // High-contrast shell on a smooth sphere: saturated translucent fill at the center, sharp near-opaque
        // Fresnel outline only at the silhouette (orange for left slots, magenta for right slots).
        foreach ((string group, int slot) in new[] { (UrdfMeshGroups.LeftArm, 0), (UrdfMeshGroups.RightGripper, 3) })
        {
            Color32[] sphere = RenderSynthetic(k1280, new double[0], "plumb_bob", 1280, 720, 0, new double[] { 0, 0, 1, 1 },
                new[] { Sphere(new Vec3d(0, 0, 1.0), 0.1, 48, 32) }, out int spherePx, out _, out _, out _, group);
            Color fillC = UrdfMeshOverlayRenderer.ShellColors[slot], rimC = UrdfMeshOverlayRenderer.RimColors[slot];
            // Sphere center projects to (cx, cy) = (655.5, 352.25) -> RT pixel (655, 720 - 1 - 352).
            Color32 c = sphere[(720 - 1 - 352) * 1280 + 655];
            t.Check(Math.Abs(c.a - fillC.a * 255f) <= 4f, $"{group}: center fill alpha {c.a} ~ {fillC.a * 255f:F0} (0.34-0.42)");
            t.Check(Math.Abs(c.r - fillC.r * 255f) <= 40f && Math.Abs(c.g - fillC.g * 255f * 0.92f) <= 30f && Math.Abs(c.b - fillC.b * 255f * 0.92f) <= 30f,
                $"{group}: center colour saturated {c} vs {fillC}");
            double radiusPx = 600 * 0.1 / Math.Sqrt(1 - 0.01);
            int rimPx = 0, innerOpaque = 0;
            for (int y = 0; y < 720; y++)
            {
                for (int x = 0; x < 1280; x++)
                {
                    Color32 p = sphere[y * 1280 + x];
                    if (p.a < 220)
                    {
                        continue;
                    }
                    double r = Math.Sqrt((x + 0.5 - 656.0) * (x + 0.5 - 656.0) + (y + 0.5 - (720 - 352.75)) * (y + 0.5 - (720 - 352.75)));
                    if (r >= 0.8 * radiusPx)
                    {
                        rimPx++;
                    }
                    else
                    {
                        innerOpaque++;
                    }
                }
            }
            t.Check(rimPx > 150 && innerOpaque == 0, $"{group}: near-opaque outline ({rimPx} px, alpha >= 220) only at the silhouette (inner {innerOpaque})");
            Color32 edge = sphere[(720 - 1 - 352) * 1280 + 655 + (int)(radiusPx * 0.97)];
            t.Check(edge.a >= 220 && Math.Abs(edge.r - rimC.r * 255f) <= 20f && Math.Abs(edge.g - rimC.g * 255f) <= 30f && Math.Abs(edge.b - rimC.b * 255f) <= 30f,
                $"{group}: silhouette pixel {edge} ~ rim {rimC}");
            t.Check(spherePx > 9000, $"{group}: sphere covered ({spherePx} px)");
        }

        // Guards on the GPU: a triangle crossing behind the camera and one reaching into the fold-back zone draw nothing.
        UrdfMeshData behind = new UrdfMeshData { Name = "behind", Positions = new[] { -0.1f, 0f, 1f, 0.1f, 0f, 1f, 0.3f, 0.1f, -0.5f }, Indices = new[] { 0, 1, 2 } };
        RenderSynthetic(k1280, new double[0], "plumb_bob", 1280, 720, 0, new double[] { 0, 0, 1, 1 }, new[] { behind }, out int behindPx);
        t.Check(behindPx == 0, $"triangle with a vertex behind the near plane: 0 fly-away pixels ({behindPx})");
        UrdfMeshData fold = new UrdfMeshData { Name = "fold", Positions = new[] { 0f, 0f, 1f, 0.05f, 0.02f, 1f, 1.6f, 0f, 1f }, Indices = new[] { 0, 1, 2 } };
        RenderSynthetic(new double[] { 500, 0, 640, 0, 500, 360, 0, 0, 1 }, new[] { -0.5, 0, 0, 0 }, "plumb_bob", 1280, 720, 0,
            new double[] { 0, 0, 1, 1 }, new[] { fold }, out int foldPx);
        t.Check(foldPx == 0, $"triangle reaching the Brown-Conrady fold-back zone: 0 pixels ({foldPx})");
        UrdfMeshData near = new UrdfMeshData { Name = "near", Positions = new[] { -0.01f, -0.01f, 0.03f, 0.01f, -0.01f, 0.03f, 0f, 0.01f, 0.03f }, Indices = new[] { 0, 1, 2 } };
        RenderSynthetic(k1280, new double[0], "plumb_bob", 1280, 720, 0, new double[] { 0, 0, 1, 1 }, new[] { near }, out int nearPx);
        t.Check(nearPx == 0, $"geometry 3 cm in front of the lens (d435-like) not drawn ({nearPx})");

        // Real G1 frame: GPU coverage == CPU projection of every vertex; torso/head never rendered.
        CalibrationBundle bundle = LoadRealBundle();
        float[] q = LoadRealFrame();
        UrdfMeshLibrary.ResetShared();
        t.Check(UrdfMeshOverlayRenderer.TryCreate(out UrdfMeshOverlayRenderer renderer, out string error), $"renderer from Resources ({error})");
        try
        {
            t.Check(renderer.Library.Items.All(i => UrdfMeshGroups.IsDefaultRenderGroup(i.Group)), "renderer holds only arm/gripper meshes");
            CalibrationOverlayBuilder builder = new CalibrationOverlayBuilder { EmitSkeleton = false };
            builder.SetBundle(bundle);
            OverlayFrame frame = new OverlayFrame();
            foreach (int port in new[] { 12345, 12346, 12347 })
            {
                t.Check(builder.BuildWithPositions(port, q, frame) == OverlayBuildResult.Ok && frame.Lines.Count == 0, $"{port}: mesh mode builds FK only");
                t.Check(renderer.Render(builder, port), $"{port}: rendered");
                RenderTexture rt = renderer.Target;
                CameraDef cam = bundle.FindCamera(port);
                t.Check(rt.width == cam.Views[0].Width * (cam.StereoSbs ? 2 : 1) && rt.height == cam.Views[0].Height, $"{port}: RT matches video texture");
                Color32[] px = UrdfMeshOverlayTestKit.Readback(rt);
                double agreement = Agreement(builder, renderer, cam, px, rt.width, rt.height, out int projected);
                t.Check(projected > 200 && agreement >= 0.98, $"{port}: GPU vertex shader agrees with C# OpenCV projection ({agreement:P2} of {projected} vertices)");
                if (cam.StereoSbs)
                {
                    t.Check(renderer.LastViewsRendered == 2, "SBS: both eyes rendered into one RT");
                }
            }
            int before = renderer.RenderCount;
            renderer.ReleaseTarget();
            t.Check(renderer.Target == null && renderer.RenderCount == before, "release frees the RT");
        }
        finally
        {
            renderer?.Dispose();
        }
        note = $"max_centroid_err_px={_maxCentroidErrorPx:F3} device={SystemInfo.graphicsDeviceType} uvTop={SystemInfo.graphicsUVStartsAtTop} reversedZ={SystemInfo.usesReversedZBuffer}";
        return t.Checks;
    }

    private static double Agreement(CalibrationOverlayBuilder builder, UrdfMeshOverlayRenderer renderer, CameraDef cam, Color32[] px, int w, int h, out int projected)
    {
        projected = 0;
        int covered = 0;
        UrdfForwardKinematics fk = builder.Kinematics;
        foreach (CameraViewDef view in cam.Views)
        {
            builder.TryGetModel(view, out CameraProjectionModel model);
            fk.TryGetLinkPose(view.OpticalLink, out RigidTransform worldFromOptical);
            RigidTransform cameraFromWorld = worldFromOptical.Inverse();
            foreach (UrdfMeshRenderItem item in renderer.Library.Items)
            {
                fk.TryGetLinkPose(item.LinkName, out RigidTransform worldFromLink);
                RigidTransform m = cameraFromWorld * worldFromLink * item.VisualOrigin;
                float[] p = item.Data.Positions;
                for (int i = 0; i < p.Length; i += 3)
                {
                    if (model.TryProjectOverlayPoint(m.TransformPoint(new Vec3d(p[i], p[i + 1], p[i + 2])), out double u, out double v) &&
                        u >= 2 && v >= 2 && u <= model.Width - 3 && v <= model.Height - 3)
                    {
                        projected++;
                        covered += UrdfMeshOverlayTestKit.AlphaAt(px, w, h, view, u, v) > 0 ? 1 : 0;
                    }
                }
            }
        }
        return projected > 0 ? (double)covered / projected : 0;
    }

    private static double _maxCentroidErrorPx;

    /// <summary>UV sphere with shared vertices (smooth normals after RecalculateNormals) in the camera optical frame.</summary>
    private static UrdfMeshData Sphere(Vec3d center, double radius, int slices, int stacks)
    {
        List<float> pos = new List<float>();
        List<int> idx = new List<int>();
        for (int i = 0; i <= stacks; i++)
        {
            double phi = Math.PI * i / stacks;
            for (int j = 0; j < slices; j++)
            {
                double th = 2 * Math.PI * j / slices;
                pos.Add((float)(center.X + radius * Math.Sin(phi) * Math.Cos(th)));
                pos.Add((float)(center.Y + radius * Math.Cos(phi)));
                pos.Add((float)(center.Z + radius * Math.Sin(phi) * Math.Sin(th)));
            }
        }
        for (int i = 0; i < stacks; i++)
        {
            for (int j = 0; j < slices; j++)
            {
                int a = i * slices + j, b = i * slices + (j + 1) % slices, c = (i + 1) * slices + j, e = (i + 1) * slices + (j + 1) % slices;
                idx.AddRange(new[] { a, c, b, b, c, e });
            }
        }
        return new UrdfMeshData { Name = "sphere", Positions = pos.ToArray(), Indices = idx.ToArray() };
    }

    private static UrdfMeshData Quad(Vec3d center, double half)
    {
        float x0 = (float)(center.X - half), x1 = (float)(center.X + half), y0 = (float)(center.Y - half), y1 = (float)(center.Y + half), z = (float)center.Z;
        return new UrdfMeshData
        {
            Name = "quad",
            Positions = new[] { x0, y0, z, x1, y0, z, x1, y1, z, x0, y1, z },
            Indices = new[] { 0, 1, 2, 0, 2, 3 },
        };
    }

    private static void ProjectionCase(Counter t, string name, double[] k, double[] d, string model, int w, int h, int rotation, double[] uvRect, Vec3d center)
    {
        double half = 0.02 * center.Length;
        UrdfMeshData quad = Quad(center, half);
        Color32[] px = RenderSynthetic(k, d, model, w, h, rotation, uvRect, new[] { quad }, out int count, out CameraProjectionModel cpu, out int rtW, out int rtH);
        // CPU reference: centroid of the projected (distorted) quad, densely sampled.
        double su = 0, sv = 0;
        int n = 0;
        for (int iy = 0; iy <= 40; iy++)
        {
            for (int ix = 0; ix <= 40; ix++)
            {
                Vec3d p = new Vec3d(center.X - half + 2 * half * ix / 40.0, center.Y - half + 2 * half * iy / 40.0, center.Z);
                t.Check(cpu.TryProjectOverlayPoint(p, out double u, out double v), $"{name}: probe inside overlay domain");
                double xN = uvRect[0] + (u + 0.5) / w * uvRect[2];
                double yN = uvRect[1] + (1.0 - (v + 0.5) / h) * uvRect[3];
                su += xN * rtW;
                sv += yN * rtH;
                n++;
            }
        }
        su /= n;
        sv /= n;
        double gx = 0, gy = 0, wsum = 0;
        int outside = 0;
        for (int y = 0; y < rtH; y++)
        {
            for (int x = 0; x < rtW; x++)
            {
                if (px[y * rtW + x].a == 0)
                {
                    continue;
                }
                const int a = 1; // binary coverage (Fresnel alpha varies across the quad)
                double xN = (x + 0.5) / rtW;
                if (xN < uvRect[0] || xN > uvRect[0] + uvRect[2])
                {
                    outside++;
                }
                gx += (x + 0.5) * a;
                gy += (y + 0.5) * a;
                wsum += a;
            }
        }
        t.Check(count > 20, $"{name}: quad rasterized ({count} px)");
        gx /= wsum;
        gy /= wsum;
        double err = Math.Sqrt((gx - su) * (gx - su) + (gy - sv) * (gy - sv));
        _maxCentroidErrorPx = Math.Max(_maxCentroidErrorPx, err);
        t.Check(err < 0.75, $"{name}: GPU centroid ({gx:F2},{gy:F2}) vs C# OpenCV ({su:F2},{sv:F2}) err {err:F3} px");
        t.Check(outside == 0, $"{name}: nothing drawn outside the view's uv_rect");
    }

    private static Color32[] RenderSynthetic(double[] k, double[] d, string model, int w, int h, int rotation, double[] uvRect, UrdfMeshData[] meshes, out int covered)
    {
        return RenderSynthetic(k, d, model, w, h, rotation, uvRect, meshes, out covered, out _, out _, out _);
    }

    /// <summary>Renders meshes expressed directly in the camera optical frame through the production renderer + shader.</summary>
    private static Color32[] RenderSynthetic(double[] k, double[] d, string model, int w, int h, int rotation, double[] uvRect, UrdfMeshData[] meshes,
        out int covered, out CameraProjectionModel cpuModel, out int rtW, out int rtH, string partGroup = UrdfMeshGroups.LeftGripper)
    {
        string fmt(double x) => x.ToString("R", CultureInfo.InvariantCulture);
        StringBuilder json = new StringBuilder();
        json.Append("{\"schema_version\":1,\"available\":true,\"calib_hash32\":1,\"root_link\":\"cam\",\"sei_joint_names\":[],\"joints\":[");
        StringBuilder manifest = new StringBuilder("{\"schema_version\":1,\"units\":\"meters\",\"links\":[");
        for (int i = 0; i < meshes.Length; i++)
        {
            meshes[i].Name = $"probe_{i}.obj";
            json.Append(i > 0 ? "," : string.Empty).Append($"{{\"name\":\"j{i}\",\"type\":\"fixed\",\"parent_link\":\"cam\",\"child_link\":\"probe_{i}\"}}");
            manifest.Append(i > 0 ? "," : string.Empty).Append($"{{\"link_name\":\"probe_{i}\",\"mesh_file\":\"probe_{i}.obj\",\"part_group\":\"{partGroup}\",\"default_visible\":true}}");
        }
        json.Append(",{\"name\":\"jopt\",\"type\":\"fixed\",\"parent_link\":\"cam\",\"child_link\":\"opt\"}");
        manifest.Append("]}");
        json.Append($"],\"cameras\":[{{\"port\":1,\"stereo_sbs\":{(uvRect[2] < 1 ? "true" : "false")},\"views\":[{{\"eye\":\"x\",\"optical_link\":\"opt\",\"width\":{w},\"height\":{h},");
        json.Append($"\"uv_rect\":[{string.Join(",", uvRect.Select(fmt))}],\"K\":[{string.Join(",", k.Select(fmt))}],\"D\":[{string.Join(",", d.Select(fmt))}],");
        json.Append($"\"distortion_model\":\"{model}\",\"image_rotation\":{rotation}}}]}}]}}");
        CalibrationBundle bundle = CalibrationBundleParser.Parse(json.ToString());
        CalibrationOverlayBuilder builder = new CalibrationOverlayBuilder { EmitSkeleton = false };
        builder.SetBundle(bundle);
        if (builder.ModelErrors.Count > 0)
        {
            throw new InvalidOperationException(string.Join("; ", builder.ModelErrors));
        }
        builder.BuildWithPositions(1, new float[0], new OverlayFrame());
        builder.TryGetModel(bundle.Cameras[0].Views[0], out cpuModel);
        UrdfMeshLibrary lib = UrdfMeshLibrary.Build(UrdfMeshManifest.Parse(manifest.ToString()), meshes);
        UrdfMeshOverlayRenderer renderer = new UrdfMeshOverlayRenderer(lib, Resources.Load<Shader>(UrdfMeshOverlayRenderer.ShaderResource));
        try
        {
            if (!renderer.Render(builder, 1))
            {
                throw new InvalidOperationException("synthetic render failed");
            }
            rtW = renderer.Target.width;
            rtH = renderer.Target.height;
            Color32[] px = UrdfMeshOverlayTestKit.Readback(renderer.Target);
            covered = px.Count(p => p.a > 0);
            return px;
        }
        finally
        {
            renderer.Dispose();
            lib.Dispose();
        }
    }

    private static CameraProjectionModel Model(double[] k, double[] d, int w, int h)
    {
        CameraViewDef view = new CameraViewDef { Width = w, Height = h, K = k, D = d, DistortionModel = d.Length > 5 ? "rational_polynomial" : "plumb_bob" };
        if (!CameraProjectionModel.TryCreate(view, out CameraProjectionModel model, out string error))
        {
            throw new InvalidOperationException(error);
        }
        return model;
    }

    private static Color Hex(string hex)
    {
        CalibrationBundleParser.ParseColor(hex, out float r, out float g, out float b, out float a);
        return new Color(r, g, b, a);
    }

    private static bool Same(Color a, Color b)
    {
        return Mathf.Abs(a.r - b.r) < 0.004f && Mathf.Abs(a.g - b.g) < 0.004f && Mathf.Abs(a.b - b.b) < 0.004f;
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }
}
