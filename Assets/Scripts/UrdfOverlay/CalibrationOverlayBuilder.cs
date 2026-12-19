using System;
using System.Collections.Generic;
using UnityEngine;

namespace XRoboToolkit.UrdfOverlay
{
    public struct OverlayLine
    {
        /// <summary>Endpoints in normalized video coordinates (0..1, Unity UI bottom-left origin).</summary>
        public Vector2 A;
        public Vector2 B;
        public Color Color;
        public float WidthPx;
    }

    public struct OverlayPoint
    {
        public Vector2 Position;
        public Color Color;
        public float SizePx;
    }

    /// <summary>Projected 2D primitives for one video stream, ready to be drawn by CalibrationOverlayGraphic.</summary>
    public sealed class OverlayFrame
    {
        public readonly List<OverlayLine> Lines = new List<OverlayLine>();
        public readonly List<OverlayPoint> Points = new List<OverlayPoint>();
        public int ViewsRendered;
        public string Status = string.Empty;

        public void Clear()
        {
            Lines.Clear();
            Points.Clear();
            ViewsRendered = 0;
            Status = string.Empty;
        }
    }

    public enum OverlayBuildResult
    {
        Ok,
        NoBundle,
        BundleUnavailable,
        NoSei,
        JointsInvalid,
        JointCountMismatch,
        NoCameraForPort,
        NoValidView,
    }

    /// <summary>
    /// Projects the URDF skeleton (skeleton_edges), joint markers and axis_links RGB triads
    /// into every view of the camera bound to a stream port, with near-plane clipping,
    /// distortion-domain guarding and image-bound clipping so nothing is drawn outside the
    /// view's uv_rect (never outside the aspect-fit video area).
    /// </summary>
    public sealed class CalibrationOverlayBuilder
    {
        public float SkeletonLineWidthPx = 3f;
        public float AxisLineWidthPx = 3f;
        public float JointPointSizePx = 7f;
        public double AxisLengthMeters = 0.08;
        /// <summary>Sub-samples per 3D segment when the view has lens distortion (lines curve).</summary>
        public int DistortedSegmentSamples = 16;

        /// <summary>
        /// When false only FK + view validation run (the 3D mesh renderer draws the overlay); skeleton
        /// lines / joint markers / axis triads are emitted only as the fallback path.
        /// </summary>
        public bool EmitSkeleton = true;

        /// <summary>
        /// Skeleton groups never drawn by default: the robot's own torso / head / camera-mount links
        /// (e.g. torso_link -> d435_link sits 2.8 cm in front of the head camera) and the legs.
        /// Only arm and gripper/hand groups remain.
        /// </summary>
        public static readonly HashSet<string> DefaultHiddenSkeletonGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "torso", "head", "pelvis", "waist", "left_leg", "right_leg",
        };

        public HashSet<string> HiddenSkeletonGroups = new HashSet<string>(DefaultHiddenSkeletonGroups, StringComparer.OrdinalIgnoreCase);

        public bool IsSkeletonEdgeVisible(SkeletonEdgeDef edge)
        {
            return edge != null && !HiddenSkeletonGroups.Contains(edge.Group ?? string.Empty);
        }

        public static readonly Color AxisXColor = new Color(1f, 0.231f, 0.188f, 1f);
        public static readonly Color AxisYColor = new Color(0.204f, 0.78f, 0.349f, 1f);
        public static readonly Color AxisZColor = new Color(0.039f, 0.518f, 1f, 1f);
        public static readonly Color JointColor = new Color(1f, 1f, 1f, 0.95f);

        private readonly Dictionary<CameraViewDef, CameraProjectionModel> _models = new Dictionary<CameraViewDef, CameraProjectionModel>();
        private readonly HashSet<string> _jointLinks = new HashSet<string>(StringComparer.Ordinal);
        private CalibrationBundle _bundle;
        private UrdfForwardKinematics _fk;

        public CalibrationBundle Bundle => _bundle;
        public UrdfForwardKinematics Kinematics => _fk;
        public List<string> ModelErrors { get; } = new List<string>();

        public void SetBundle(CalibrationBundle bundle)
        {
            if (ReferenceEquals(bundle, _bundle))
            {
                return;
            }
            _bundle = bundle;
            _models.Clear();
            _jointLinks.Clear();
            ModelErrors.Clear();
            _fk = null;
            if (bundle == null || !bundle.Available)
            {
                return;
            }
            _fk = new UrdfForwardKinematics(bundle);
            foreach (CameraDef cam in bundle.Cameras)
            {
                foreach (CameraViewDef view in cam.Views)
                {
                    if (CameraProjectionModel.TryCreate(view, out CameraProjectionModel model, out string error))
                    {
                        _models[view] = model;
                    }
                    else
                    {
                        ModelErrors.Add($"port {cam.Port} view '{view.Eye}/{view.CameraId}': {error}");
                    }
                }
            }
            foreach (SkeletonEdgeDef edge in bundle.SkeletonEdges)
            {
                if (!IsSkeletonEdgeVisible(edge))
                {
                    continue;
                }
                _jointLinks.Add(edge.FromLink);
                _jointLinks.Add(edge.ToLink);
            }
        }

        public bool TryGetModel(CameraViewDef view, out CameraProjectionModel model)
        {
            return _models.TryGetValue(view, out model);
        }

        public OverlayBuildResult Build(int port, FrameJointMeta meta, OverlayFrame output)
        {
            output.Clear();
            if (_bundle == null)
            {
                return Finish(output, OverlayBuildResult.NoBundle);
            }
            if (!_bundle.Available || _fk == null)
            {
                return Finish(output, OverlayBuildResult.BundleUnavailable);
            }
            if (meta == null || !meta.HasSei)
            {
                return Finish(output, OverlayBuildResult.NoSei);
            }
            if (!meta.JointsValid)
            {
                return Finish(output, OverlayBuildResult.JointsInvalid);
            }
            if (_bundle.SeiJointNames.Count > 0 && meta.JointCount != _bundle.SeiJointNames.Count)
            {
                return Finish(output, OverlayBuildResult.JointCountMismatch);
            }
            return BuildWithPositions(port, meta.Positions, output);
        }

        /// <summary>Builds primitives for explicit joint positions (Editor offline validation).</summary>
        public OverlayBuildResult BuildWithPositions(int port, IReadOnlyList<float> positions, OverlayFrame output)
        {
            output.Clear();
            if (_bundle == null || !_bundle.Available || _fk == null)
            {
                return Finish(output, _bundle == null ? OverlayBuildResult.NoBundle : OverlayBuildResult.BundleUnavailable);
            }
            CameraDef camera = _bundle.FindCamera(port);
            if (camera == null)
            {
                return Finish(output, OverlayBuildResult.NoCameraForPort);
            }

            _fk.Compute(positions);
            foreach (CameraViewDef view in camera.Views)
            {
                if (!_models.TryGetValue(view, out CameraProjectionModel model) ||
                    !_fk.TryGetLinkPose(view.OpticalLink, out RigidTransform worldFromOptical))
                {
                    continue;
                }
                if (EmitSkeleton)
                {
                    RenderView(view, model, worldFromOptical.Inverse(), output);
                }
                output.ViewsRendered++;
            }
            return Finish(output, output.ViewsRendered > 0 ? OverlayBuildResult.Ok : OverlayBuildResult.NoValidView);
        }

        private static OverlayBuildResult Finish(OverlayFrame output, OverlayBuildResult result)
        {
            output.Status = result.ToString();
            return result;
        }

        private void RenderView(CameraViewDef view, CameraProjectionModel model, RigidTransform cameraFromWorld, OverlayFrame output)
        {
            foreach (SkeletonEdgeDef edge in _bundle.SkeletonEdges)
            {
                if (!IsSkeletonEdgeVisible(edge) ||
                    !_fk.TryGetLinkPose(edge.FromLink, out RigidTransform a) ||
                    !_fk.TryGetLinkPose(edge.ToLink, out RigidTransform b))
                {
                    continue;
                }
                AddSegment(
                    view,
                    model,
                    cameraFromWorld.TransformPoint(a.Translation),
                    cameraFromWorld.TransformPoint(b.Translation),
                    new Color(edge.R, edge.G, edge.B, edge.A),
                    SkeletonLineWidthPx,
                    output.Lines);
            }

            foreach (string link in _jointLinks)
            {
                if (!_fk.TryGetLinkPose(link, out RigidTransform pose))
                {
                    continue;
                }
                Vec3d pc = cameraFromWorld.TransformPoint(pose.Translation);
                if (model.TryProjectOverlayPoint(pc, out double u, out double v) &&
                    u >= 0 && u <= model.Width && v >= 0 && v <= model.Height)
                {
                    CameraProjectionModel.MapToUvRect(u, v, model.Width, model.Height, view.UvRect, out double x, out double y);
                    output.Points.Add(new OverlayPoint
                    {
                        Position = new Vector2((float)x, (float)y),
                        Color = JointColor,
                        SizePx = JointPointSizePx,
                    });
                }
            }

            foreach (string link in _bundle.AxisLinks)
            {
                if (!_fk.TryGetLinkPose(link, out RigidTransform pose))
                {
                    continue;
                }
                Vec3d origin = pose.Translation;
                Vec3d o = cameraFromWorld.TransformPoint(origin);
                AddSegment(view, model, o, cameraFromWorld.TransformPoint(origin + pose.AxisX * AxisLengthMeters), AxisXColor, AxisLineWidthPx, output.Lines);
                AddSegment(view, model, o, cameraFromWorld.TransformPoint(origin + pose.AxisY * AxisLengthMeters), AxisYColor, AxisLineWidthPx, output.Lines);
                AddSegment(view, model, o, cameraFromWorld.TransformPoint(origin + pose.AxisZ * AxisLengthMeters), AxisZColor, AxisLineWidthPx, output.Lines);
            }
        }

        /// <summary>
        /// Frustum clip (near plane z = 4 cm + 1.25x guard planes) -> (sub-sample when distorted) ->
        /// guarded project -> 2D clip to image -> uv_rect map. Samples outside the distortion domain
        /// break the polyline so no folded "fly-back" lines appear.
        /// </summary>
        public void AddSegment(
            CameraViewDef view,
            CameraProjectionModel model,
            Vec3d a,
            Vec3d b,
            Color color,
            float widthPx,
            List<OverlayLine> lines)
        {
            if (!model.ClipSegmentToOverlayFrustum(ref a, ref b))
            {
                return;
            }

            int samples = model.HasDistortion ? Math.Max(1, DistortedSegmentSamples) : 1;
            bool havePrev = false;
            double pu = 0, pv = 0;
            for (int i = 0; i <= samples; i++)
            {
                Vec3d p = Vec3d.Lerp(a, b, (double)i / samples);
                if (!model.TryProjectOverlayPoint(p, out double u, out double v))
                {
                    havePrev = false;
                    continue;
                }
                if (havePrev)
                {
                    double x0 = pu, y0 = pv, x1 = u, y1 = v;
                    if (CameraProjectionModel.ClipSegment2D(ref x0, ref y0, ref x1, ref y1, 0, 0, model.Width, model.Height))
                    {
                        CameraProjectionModel.MapToUvRect(x0, y0, model.Width, model.Height, view.UvRect, out double nx0, out double ny0);
                        CameraProjectionModel.MapToUvRect(x1, y1, model.Width, model.Height, view.UvRect, out double nx1, out double ny1);
                        lines.Add(new OverlayLine
                        {
                            A = new Vector2((float)nx0, (float)ny0),
                            B = new Vector2((float)nx1, (float)ny1),
                            Color = color,
                            WidthPx = widthPx,
                        });
                    }
                }
                pu = u;
                pv = v;
                havePrev = true;
            }
        }
    }
}
