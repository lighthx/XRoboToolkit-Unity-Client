using System;
using System.Collections.Generic;
using UnityEngine;

namespace XRoboToolkit.UrdfOverlay
{
    /// <summary>One projected active-joint marker (normalized video coordinates, Unity bottom-left origin).</summary>
    public struct JointMarker
    {
        /// <summary>Marker center in normalized video coordinates (0..1 over the whole video texture).</summary>
        public Vector2 Position;
        /// <summary>The view's own uv_rect (xMin, yMin, xMax, yMax): the marker disc is clipped to it (no SBS bleed).</summary>
        public Vector4 ClipRect;
        /// <summary>Color slot of the joint's group (0 left arm, 1 left gripper, 2 right arm, 3 right gripper).</summary>
        public int Slot;
        /// <summary>Camera-frame depth (m) of the joint origin; markers are emitted far-to-near.</summary>
        public float Depth;
    }

    /// <summary>
    /// Active-joint markers of the 3D overlay: every non-fixed URDF joint (revolute / continuous / prismatic,
    /// mimic included) whose child link belongs to <c>left_arm</c>, <c>right_arm</c>, <c>left_gripper</c> or
    /// <c>right_gripper</c> (torso / head / legs are never marked). The joint origin (= child link frame origin
    /// after FK) is projected with the exact C# OpenCV model of every view of the camera, including the 4 cm
    /// near plane, 1.25x frustum and distortion-domain guards (<see cref="CameraProjectionModel.TryProjectOverlayPoint"/>),
    /// and kept only when it lands inside the view image -> zero stray / fly-away markers.
    /// Pure CPU, no allocations per frame after <see cref="Bind"/>.
    /// </summary>
    public sealed class UrdfJointMarkerSet
    {
        public static readonly string[] MarkerGroups =
        {
            UrdfMeshGroups.LeftArm, UrdfMeshGroups.RightArm, UrdfMeshGroups.LeftGripper, UrdfMeshGroups.RightGripper,
        };

        public struct ActiveJoint
        {
            public string JointName;
            public string ChildLink;
            public string Group;
            public int Slot;
        }

        private static readonly Comparison<JointMarker> FarToNear = (a, b) => b.Depth.CompareTo(a.Depth);

        private readonly List<ActiveJoint> _joints = new List<ActiveJoint>();
        private readonly List<int> _linkIndices = new List<int>();
        private readonly List<JointMarker> _markers = new List<JointMarker>();
        private CalibrationBundle _boundBundle;
        private UrdfForwardKinematics _indexedFk;

        public IReadOnlyList<ActiveJoint> Joints => _joints;
        public List<JointMarker> Markers => _markers;
        public int LastViewsRendered { get; private set; }
        public int LastRejected { get; private set; }

        public static bool IsMarkerGroup(string group)
        {
            return group != null && Array.IndexOf(MarkerGroups, group) >= 0;
        }

        public static bool IsActiveJointType(string type)
        {
            return !string.IsNullOrEmpty(type) && !string.Equals(type, "fixed", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Link -> group map of the shipped mesh pack (only arm / gripper links).</summary>
        public static Dictionary<string, string> LinkGroupsFrom(UrdfMeshLibrary library)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (library != null)
            {
                foreach (UrdfMeshRenderItem item in library.Items)
                {
                    map[item.LinkName] = item.Group;
                }
            }
            return map;
        }

        /// <summary>Link -> group map from a mesh manifest (every link, including torso / head, which are then rejected).</summary>
        public static Dictionary<string, string> LinkGroupsFrom(UrdfMeshManifest manifest)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (manifest != null)
            {
                foreach (UrdfMeshLinkDef link in manifest.Links)
                {
                    map[link.LinkName] = link.PartGroup;
                }
            }
            return map;
        }

        /// <summary>Selects the active arm / gripper joints of <paramref name="bundle"/> (cached per bundle instance).</summary>
        public void Bind(CalibrationBundle bundle, IReadOnlyDictionary<string, string> linkGroups)
        {
            if (ReferenceEquals(bundle, _boundBundle) && bundle != null)
            {
                return;
            }
            _boundBundle = bundle;
            _indexedFk = null;
            _joints.Clear();
            _linkIndices.Clear();
            if (bundle == null || linkGroups == null)
            {
                return;
            }
            foreach (UrdfJointDef joint in bundle.Joints)
            {
                if (!IsActiveJointType(joint.Type) ||
                    !linkGroups.TryGetValue(joint.ChildLink ?? string.Empty, out string group) ||
                    !IsMarkerGroup(group))
                {
                    continue;
                }
                _joints.Add(new ActiveJoint
                {
                    JointName = joint.Name,
                    ChildLink = joint.ChildLink,
                    Group = group,
                    Slot = UrdfMeshGroups.ColorSlot(group),
                });
                _linkIndices.Add(-1);
            }
        }

        /// <summary>Projects the bound joints into every view of <paramref name="camera"/> using the FK state of <paramref name="builder"/>.</summary>
        public int Build(CalibrationOverlayBuilder builder, CameraDef camera)
        {
            return builder == null ? Clear() : Build(builder, camera, builder.Kinematics);
        }

        public int Build(CalibrationOverlayBuilder builder, CameraDef camera, UrdfForwardKinematics fk)
        {
            Clear();
            if (builder == null || camera == null || fk == null || _joints.Count == 0)
            {
                return 0;
            }
            if (!ReferenceEquals(fk, _indexedFk))
            {
                for (int j = 0; j < _joints.Count; j++)
                {
                    _linkIndices[j] = fk.GetLinkIndex(_joints[j].ChildLink);
                }
                _indexedFk = fk;
            }
            for (int vi = 0; vi < camera.Views.Count; vi++)
            {
                CameraViewDef view = camera.Views[vi];
                if (!builder.TryGetModel(view, out CameraProjectionModel model) ||
                    !fk.TryGetLinkPose(view.OpticalLink, out RigidTransform worldFromOptical))
                {
                    continue;
                }
                RigidTransform cameraFromWorld = worldFromOptical.Inverse();
                double[] r = view.UvRect;
                Vector4 clip = new Vector4((float)r[0], (float)r[1], (float)(r[0] + r[2]), (float)(r[1] + r[3]));
                for (int j = 0; j < _joints.Count; j++)
                {
                    if (!fk.TryGetLinkPose(_linkIndices[j], out RigidTransform worldFromLink))
                    {
                        continue;
                    }
                    Vec3d pc = cameraFromWorld.TransformPoint(worldFromLink.Translation);
                    if (!model.TryProjectOverlayPoint(pc, out double u, out double v) ||
                        !(u >= 0 && v >= 0 && u <= model.Width - 1 && v <= model.Height - 1))
                    {
                        LastRejected++;
                        continue;
                    }
                    _markers.Add(new JointMarker
                    {
                        Position = ToNormalized(u, v, model.Width, model.Height, r),
                        ClipRect = clip,
                        Slot = _joints[j].Slot,
                        Depth = (float)pc.Z,
                    });
                }
                LastViewsRendered++;
            }
            // Far-to-near so nearer joints overdraw farther ones where markers touch.
            _markers.Sort(FarToNear);
            return _markers.Count;
        }

        /// <summary>
        /// Stream pixel (OpenCV, top-left origin, after image_rotation) -> normalized video coordinates using the
        /// same pixel-center convention as the UrdfGhostMesh vertex shader ((u + 0.5) / width).
        /// </summary>
        public static Vector2 ToNormalized(double u, double v, int width, int height, double[] uvRect)
        {
            double x = uvRect[0] + (u + 0.5) / width * uvRect[2];
            double y = uvRect[1] + (1.0 - (v + 0.5) / height) * uvRect[3];
            return new Vector2((float)x, (float)y);
        }

        public int Clear()
        {
            _markers.Clear();
            LastViewsRendered = 0;
            LastRejected = 0;
            return 0;
        }
    }

    /// <summary>Visual style of the joint markers (shared by the UI graphic and the offline rasterizer).</summary>
    public static class JointMarkerStyle
    {
        /// <summary>Radii in reference pixels of an 800 px wide video rect (scaled with the displayed rect).</summary>
        public const float OutlineRadiusPx = 6.0f;
        public const float FillRadiusPx = 4.4f;
        public const float CoreRadiusPx = 1.7f;
        public const float ReferenceWidthPx = 800f;
        public const int CircleSegments = 20;

        /// <summary>Dark outer ring (#101010 at 0.9 alpha) for contrast over white / silver backgrounds.</summary>
        public static readonly Color OutlineColor = new Color(0.063f, 0.063f, 0.063f, 0.90f);
        /// <summary>Solid high-contrast yellow fill #FFF500.</summary>
        public static readonly Color FillColor = new Color(1.0f, 0.961f, 0.0f, 1.0f);
        /// <summary>White hot core #FFFFFF.</summary>
        public static readonly Color CoreColor = new Color(1.0f, 1.0f, 1.0f, 1.0f);
    }
}
