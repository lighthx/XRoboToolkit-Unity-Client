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

    /// <summary>One straight piece of an arm centerline (normalized video coordinates, Unity bottom-left origin).</summary>
    public struct JointSegment
    {
        public Vector2 A;
        public Vector2 B;
        /// <summary>The view's own uv_rect (xMin, yMin, xMax, yMax): the line is clipped to it (no SBS bleed).</summary>
        public Vector4 ClipRect;
        /// <summary>Color slot of the child joint's group (0 left arm, 1 left gripper, 2 right arm, 3 right gripper).</summary>
        public int Slot;
    }

    /// <summary>
    /// Active-joint markers of the 3D overlay: every non-fixed URDF joint (revolute / continuous / prismatic,
    /// mimic included) whose child link belongs to <c>left_arm</c>, <c>right_arm</c>, <c>left_gripper</c> or
    /// <c>right_gripper</c> (torso / head / legs are never marked). The joint origin (= child link frame origin
    /// after FK) is projected with the exact C# OpenCV model of every view of the camera, including the 4 cm
    /// near plane, 1.25x frustum and distortion-domain guards (<see cref="CameraProjectionModel.TryProjectOverlayPoint"/>),
    /// and kept only when it lands inside the view image -> zero stray / fly-away markers.
    /// Centerline: every active joint is linked to its nearest active ancestor joint of the same set (walking up
    /// through fixed joints, e.g. wrist_yaw -> dex1 finger joints), so the lines follow the arm chain
    /// shoulder -> elbow -> wrist -> fingers and never reach the torso / head. Each link is subdivided in 3D and every
    /// piece projected with the same exact OpenCV model (curves follow the lens distortion); pieces whose ends fail
    /// the near / frustum / distortion guards are dropped, the rest is clipped to the view rect by the UI layer.
    /// Pure CPU, no allocations per frame after <see cref="Bind"/>.
    /// </summary>
    public sealed class UrdfJointMarkerSet
    {
        public static readonly string[] MarkerGroups =
        {
            UrdfMeshGroups.LeftArm, UrdfMeshGroups.RightArm, UrdfMeshGroups.LeftGripper, UrdfMeshGroups.RightGripper,
        };

        /// <summary>3D subdivisions of every centerline link (straight in 3D, curved by the lens in the image).</summary>
        public const int CenterlineSubdivisions = 8;

        public struct ActiveJoint
        {
            public string JointName;
            public string ChildLink;
            public string Group;
            public int Slot;
            /// <summary>Index (in <see cref="Joints"/>) of the nearest active ancestor joint of the set, -1 for chain roots.</summary>
            public int Parent;
        }

        private static readonly Comparison<JointMarker> FarToNear = (a, b) => b.Depth.CompareTo(a.Depth);

        private readonly List<ActiveJoint> _joints = new List<ActiveJoint>();
        private readonly List<int> _linkIndices = new List<int>();
        private readonly List<JointMarker> _markers = new List<JointMarker>();
        private readonly List<JointSegment> _segments = new List<JointSegment>();
        private Vec3d[] _jointCam = new Vec3d[0];
        private bool[] _jointOk = new bool[0];
        private CalibrationBundle _boundBundle;
        private UrdfForwardKinematics _indexedFk;

        public IReadOnlyList<ActiveJoint> Joints => _joints;
        public List<JointMarker> Markers => _markers;
        /// <summary>Projected centerline pieces of the last <see cref="Build(CalibrationOverlayBuilder, CameraDef)"/>.</summary>
        public List<JointSegment> Segments => _segments;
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
                    Parent = -1,
                });
                _linkIndices.Add(-1);
            }
            ResolveParents(bundle);
            _jointCam = new Vec3d[_joints.Count];
            _jointOk = new bool[_joints.Count];
        }

        /// <summary>Nearest active ancestor joint of the set for every selected joint (fixed joints are walked through).</summary>
        private void ResolveParents(CalibrationBundle bundle)
        {
            Dictionary<string, UrdfJointDef> byChild = new Dictionary<string, UrdfJointDef>(StringComparer.Ordinal);
            foreach (UrdfJointDef joint in bundle.Joints)
            {
                if (!string.IsNullOrEmpty(joint.ChildLink))
                {
                    byChild[joint.ChildLink] = joint;
                }
            }
            Dictionary<string, int> selected = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int j = 0; j < _joints.Count; j++)
            {
                selected[_joints[j].JointName] = j;
            }
            for (int j = 0; j < _joints.Count; j++)
            {
                string link = byChild.TryGetValue(_joints[j].ChildLink, out UrdfJointDef self) ? self.ParentLink : null;
                int parent = -1;
                for (int depth = 0; depth < 64 && !string.IsNullOrEmpty(link); depth++)
                {
                    if (!byChild.TryGetValue(link, out UrdfJointDef up))
                    {
                        break;
                    }
                    if (selected.TryGetValue(up.Name, out int index))
                    {
                        parent = index;
                        break;
                    }
                    if (IsActiveJointType(up.Type))
                    {
                        // An active joint outside the set (waist / torso): the chain starts here, never crosses it.
                        break;
                    }
                    link = up.ParentLink;
                }
                ActiveJoint aj = _joints[j];
                aj.Parent = parent;
                _joints[j] = aj;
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
                    _jointOk[j] = fk.TryGetLinkPose(_linkIndices[j], out RigidTransform worldFromLink);
                    if (!_jointOk[j])
                    {
                        continue;
                    }
                    Vec3d pc = cameraFromWorld.TransformPoint(worldFromLink.Translation);
                    _jointCam[j] = pc;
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
                for (int j = 0; j < _joints.Count; j++)
                {
                    int p = _joints[j].Parent;
                    if (p >= 0 && _jointOk[j] && _jointOk[p])
                    {
                        AddCenterline(model, r, clip, _jointCam[p], _jointCam[j], _joints[j].Slot);
                    }
                }
                LastViewsRendered++;
            }
            // Far-to-near so nearer joints overdraw farther ones where markers touch.
            _markers.Sort(FarToNear);
            return _markers.Count;
        }

        /// <summary>Subdivided, lens-exact projection of one 3D centerline link; pieces failing the guards are dropped.</summary>
        private void AddCenterline(CameraProjectionModel model, double[] uvRect, Vector4 clip, Vec3d from, Vec3d to, int slot)
        {
            Vector2 prev = default;
            bool prevOk = false;
            for (int k = 0; k <= CenterlineSubdivisions; k++)
            {
                double t = (double)k / CenterlineSubdivisions;
                Vec3d p = new Vec3d(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t, from.Z + (to.Z - from.Z) * t);
                bool ok = model.TryProjectOverlayPoint(p, out double u, out double v);
                Vector2 cur = ok ? ToNormalized(u, v, model.Width, model.Height, uvRect) : default;
                if (ok && prevOk && SegmentTouchesRect(prev, cur, clip))
                {
                    _segments.Add(new JointSegment { A = prev, B = cur, ClipRect = clip, Slot = slot });
                }
                prev = cur;
                prevOk = ok;
            }
        }

        private static bool SegmentTouchesRect(Vector2 a, Vector2 b, Vector4 rect)
        {
            return Mathf.Max(a.x, b.x) >= rect.x && Mathf.Min(a.x, b.x) <= rect.z && Mathf.Max(a.y, b.y) >= rect.y && Mathf.Min(a.y, b.y) <= rect.w;
        }

        /// <summary>
        /// Liang-Barsky clip of segment a-b to <paramref name="rect"/> (xMin, yMin, xMax, yMax); false when fully outside.
        /// Shared by the UI layer and the offline rasterizer.
        /// </summary>
        public static bool ClipSegment(ref Vector2 a, ref Vector2 b, Vector4 rect)
        {
            float t0 = 0f, t1 = 1f;
            Vector2 d = b - a;
            if (!ClipEdge(-d.x, a.x - rect.x, ref t0, ref t1) || !ClipEdge(d.x, rect.z - a.x, ref t0, ref t1) ||
                !ClipEdge(-d.y, a.y - rect.y, ref t0, ref t1) || !ClipEdge(d.y, rect.w - a.y, ref t0, ref t1))
            {
                return false;
            }
            Vector2 a0 = a;
            a = a0 + d * t0;
            b = a0 + d * t1;
            return true;
        }

        private static bool ClipEdge(float p, float q, ref float t0, ref float t1)
        {
            if (Mathf.Abs(p) < 1e-12f)
            {
                return q >= 0f;
            }
            float t = q / p;
            if (p < 0f)
            {
                t0 = Mathf.Max(t0, t);
            }
            else
            {
                t1 = Mathf.Min(t1, t);
            }
            return t0 <= t1;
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
            _segments.Clear();
            LastViewsRendered = 0;
            LastRejected = 0;
            return 0;
        }
    }

    /// <summary>
    /// Visual style of the three overlay layers (shared by the GPU composite, the UI layer and the offline rasterizer).
    /// Sizes are in "units": pixels of the reference 800 x 450 aspect-fit video rect of a floating camera window, so
    /// every window shows the same physical line widths whatever its stream resolution or SBS layout.
    /// Side 0 = left arm + left gripper (electric cyan #22D3EE), side 1 = right arm + right gripper (warm orange #F97316).
    /// </summary>
    public static class UrdfOverlayStyle
    {
        public const float ReferenceRectWidth = 800f;
        public const float ReferenceRectHeight = 450f;

        // Layer 2: unified silhouette (UrdfSilhouetteComposite.shader).
        /// <summary>Outline thickness outside the side silhouette.</summary>
        public const float OutlineWidthUnits = 2.4f;
        /// <summary>Soft dark contour shadow just outside the outline.</summary>
        public const float ShadowWidthUnits = 1.0f;
        /// <summary>Very light flat tint inside a side (0.16 - 0.20).</summary>
        public const float FillAlpha = 0.18f;
        public const float OutlineAlpha = 0.95f;
        /// <summary>Line colors (#22D3EE, #F97316), alpha = outline alpha.</summary>
        public static readonly Color[] LineColors =
        {
            new Color(0x22 / 255f, 0xD3 / 255f, 0xEE / 255f, OutlineAlpha),
            new Color(0xF9 / 255f, 0x73 / 255f, 0x16 / 255f, OutlineAlpha),
        };
        /// <summary>Fill tint (same hue as the line), alpha = fill alpha.</summary>
        public static readonly Color[] FillColors =
        {
            new Color(0x22 / 255f, 0xD3 / 255f, 0xEE / 255f, FillAlpha),
            new Color(0xF9 / 255f, 0x73 / 255f, 0x16 / 255f, FillAlpha),
        };
        /// <summary>Soft contour shadow #05080C at alpha 0.34 (keeps the outline crisp over white floors / walls).</summary>
        public static readonly Color ShadowColor = new Color(0x05 / 255f, 0x08 / 255f, 0x0C / 255f, 0.34f);
        /// <summary>Depth difference (m) needed before the nearer side takes the shared boundary.</summary>
        public const float DepthOwnershipEpsilonMeters = 0.01f;

        // Layer 3: centerline + joint markers (UrdfJointMarkerGraphic).
        public const float CenterlineWidthUnits = 1.6f;
        public const float CenterlineAlpha = 0.85f;
        /// <summary>Anti-aliasing feather (linear alpha ramp centered on every vector edge).</summary>
        public const float FeatherUnits = 0.8f;
        /// <summary>Joint marker: dark outer ring (1.2 units) around a saturated side-colored disc with a fine white center dot.</summary>
        public const float MarkerRingOuterRadiusUnits = 4.2f;
        public const float MarkerDiscRadiusUnits = 3.0f;
        public const float MarkerCoreRadiusUnits = 0.9f;
        public const int CircleSegments = 28;
        public static readonly Color MarkerRingColor = new Color(0x07 / 255f, 0x0A / 255f, 0x0E / 255f, 0.95f);
        public static readonly Color MarkerCoreColor = new Color(1f, 1f, 1f, 1f);

        /// <summary>0 = left side (slots 0, 1), 1 = right side (slots 2, 3).</summary>
        public static int Side(int slot)
        {
            return slot >= 2 ? 1 : 0;
        }

        /// <summary>Opaque saturated side color of a marker disc / centerline.</summary>
        public static Color SideColor(int slot)
        {
            Color c = LineColors[Side(slot)];
            c.a = 1f;
            return c;
        }

        /// <summary>
        /// Pixels per unit of a surface that shows the whole video aspect-fit in the reference rect (the overlay RT,
        /// or the displayed VideoImage rect): max(width / 800, height / 450).
        /// </summary>
        public static float UnitScale(float width, float height)
        {
            return Mathf.Max(width / ReferenceRectWidth, height / ReferenceRectHeight);
        }

        /// <summary>Linear anti-aliased coverage of a shape edge: 1 inside (d &lt; r - f/2), 0 outside (d &gt; r + f/2).</summary>
        public static float EdgeCoverage(float distance, float radius, float feather)
        {
            return Mathf.Clamp01((radius + 0.5f * feather - distance) / Mathf.Max(1e-4f, feather));
        }
    }
}
