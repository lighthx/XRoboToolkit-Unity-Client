using System;
using System.Collections.Generic;

namespace XRoboToolkit.UrdfOverlay
{
    /// <summary>Double-precision 3D vector (right-handed robot/URDF frames, meters).</summary>
    public struct Vec3d
    {
        public double X, Y, Z;

        public Vec3d(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static Vec3d operator +(Vec3d a, Vec3d b) => new Vec3d(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3d operator -(Vec3d a, Vec3d b) => new Vec3d(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3d operator *(Vec3d a, double s) => new Vec3d(a.X * s, a.Y * s, a.Z * s);
        public static Vec3d Lerp(Vec3d a, Vec3d b, double t) => new Vec3d(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
        public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);

        public override string ToString() => $"({X:F6}, {Y:F6}, {Z:F6})";
    }

    /// <summary>Rigid transform p' = R p + t with a row-major 3x3 rotation (double precision).</summary>
    public struct RigidTransform
    {
        public double R00, R01, R02, R10, R11, R12, R20, R21, R22;
        public double Tx, Ty, Tz;

        public static RigidTransform Identity => new RigidTransform { R00 = 1, R11 = 1, R22 = 1 };

        public Vec3d Translation => new Vec3d(Tx, Ty, Tz);

        public static RigidTransform Translate(double x, double y, double z)
        {
            RigidTransform t = Identity;
            t.Tx = x;
            t.Ty = y;
            t.Tz = z;
            return t;
        }

        public static RigidTransform RotX(double a)
        {
            double c = Math.Cos(a), s = Math.Sin(a);
            return new RigidTransform { R00 = 1, R11 = c, R12 = -s, R21 = s, R22 = c };
        }

        public static RigidTransform RotY(double a)
        {
            double c = Math.Cos(a), s = Math.Sin(a);
            return new RigidTransform { R00 = c, R02 = s, R11 = 1, R20 = -s, R22 = c };
        }

        public static RigidTransform RotZ(double a)
        {
            double c = Math.Cos(a), s = Math.Sin(a);
            return new RigidTransform { R00 = c, R01 = -s, R10 = s, R11 = c, R22 = 1 };
        }

        /// <summary>Rotation by <paramref name="angle"/> about a (normalized internally) axis (Rodrigues).</summary>
        public static RigidTransform AxisAngle(double ax, double ay, double az, double angle)
        {
            double n = Math.Sqrt(ax * ax + ay * ay + az * az);
            if (n < 1e-12)
            {
                return Identity;
            }
            ax /= n;
            ay /= n;
            az /= n;
            double c = Math.Cos(angle), s = Math.Sin(angle), C = 1 - c;
            return new RigidTransform
            {
                R00 = c + ax * ax * C,
                R01 = ax * ay * C - az * s,
                R02 = ax * az * C + ay * s,
                R10 = ay * ax * C + az * s,
                R11 = c + ay * ay * C,
                R12 = ay * az * C - ax * s,
                R20 = az * ax * C - ay * s,
                R21 = az * ay * C + ax * s,
                R22 = c + az * az * C,
            };
        }

        /// <summary>URDF origin: Trans(xyz) * Rz(yaw) * Ry(pitch) * Rx(roll).</summary>
        public static RigidTransform FromXyzRpy(double[] xyz, double[] rpy)
        {
            RigidTransform rot = RotZ(rpy[2]) * RotY(rpy[1]) * RotX(rpy[0]);
            rot.Tx = xyz[0];
            rot.Ty = xyz[1];
            rot.Tz = xyz[2];
            return rot;
        }

        public static RigidTransform operator *(RigidTransform a, RigidTransform b)
        {
            return new RigidTransform
            {
                R00 = a.R00 * b.R00 + a.R01 * b.R10 + a.R02 * b.R20,
                R01 = a.R00 * b.R01 + a.R01 * b.R11 + a.R02 * b.R21,
                R02 = a.R00 * b.R02 + a.R01 * b.R12 + a.R02 * b.R22,
                R10 = a.R10 * b.R00 + a.R11 * b.R10 + a.R12 * b.R20,
                R11 = a.R10 * b.R01 + a.R11 * b.R11 + a.R12 * b.R21,
                R12 = a.R10 * b.R02 + a.R11 * b.R12 + a.R12 * b.R22,
                R20 = a.R20 * b.R00 + a.R21 * b.R10 + a.R22 * b.R20,
                R21 = a.R20 * b.R01 + a.R21 * b.R11 + a.R22 * b.R21,
                R22 = a.R20 * b.R02 + a.R21 * b.R12 + a.R22 * b.R22,
                Tx = a.R00 * b.Tx + a.R01 * b.Ty + a.R02 * b.Tz + a.Tx,
                Ty = a.R10 * b.Tx + a.R11 * b.Ty + a.R12 * b.Tz + a.Ty,
                Tz = a.R20 * b.Tx + a.R21 * b.Ty + a.R22 * b.Tz + a.Tz,
            };
        }

        public RigidTransform Inverse()
        {
            // R^T, -R^T t
            return new RigidTransform
            {
                R00 = R00, R01 = R10, R02 = R20,
                R10 = R01, R11 = R11, R12 = R21,
                R20 = R02, R21 = R12, R22 = R22,
                Tx = -(R00 * Tx + R10 * Ty + R20 * Tz),
                Ty = -(R01 * Tx + R11 * Ty + R21 * Tz),
                Tz = -(R02 * Tx + R12 * Ty + R22 * Tz),
            };
        }

        public Vec3d TransformPoint(Vec3d p)
        {
            return new Vec3d(
                R00 * p.X + R01 * p.Y + R02 * p.Z + Tx,
                R10 * p.X + R11 * p.Y + R12 * p.Z + Ty,
                R20 * p.X + R21 * p.Y + R22 * p.Z + Tz);
        }

        public Vec3d TransformDirection(Vec3d d)
        {
            return new Vec3d(
                R00 * d.X + R01 * d.Y + R02 * d.Z,
                R10 * d.X + R11 * d.Y + R12 * d.Z,
                R20 * d.X + R21 * d.Y + R22 * d.Z);
        }

        public Vec3d AxisX => new Vec3d(R00, R10, R20);
        public Vec3d AxisY => new Vec3d(R01, R11, R21);
        public Vec3d AxisZ => new Vec3d(R02, R12, R22);
    }

    /// <summary>
    /// Topological URDF forward kinematics over CALIB_BUNDLE.joints
    /// (pico-urdf-overlay-protocol-v1.md section 2.2.1):
    /// T_parent_child = Trans(origin_xyz) * Rz(yaw) * Ry(pitch) * Rx(roll) * JointMotion(type, axis, q).
    /// </summary>
    public sealed class UrdfForwardKinematics
    {
        private readonly List<UrdfJointDef> _orderedJoints = new List<UrdfJointDef>();
        private readonly RigidTransform[] _origins;
        private readonly int[] _parentLinkIndex;
        private readonly int[] _childLinkIndex;
        private readonly int[] _mimicRefIndex;
        /// <summary>Per joint: SEI index of the same-side legacy Dex1 motor joint (-1 when not applicable).</summary>
        private readonly int[] _dex1MotorSeiIndex;
        private readonly Dictionary<string, int> _linkIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _jointIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly List<string> _linkNames = new List<string>();
        private readonly double[] _q;
        private readonly double[] _qRaw;
        private readonly RigidTransform[] _linkPoses;
        private readonly bool[] _linkValid;

        public const string Dex1FingerJointSuffix = "_dex1_finger_joint_1";
        public const string Dex1MotorJointSuffix = "_dex1_motor_joint";
        /// <summary>hand_state_provider.cpp: q_finger_m = -0.02 + 0.00809090909090909 * q_motor_rad.</summary>
        public const double Dex1MotorToFingerScale = 0.00809090909090909;
        public const double Dex1FingerMin = -0.02;
        public const double Dex1FingerMax = 0.0245;

        /// <summary>
        /// Legacy MCAP compatibility (robot22 era): converts a raw Dex1 motor angle (rad) to the URDF
        /// prismatic finger_joint_1 position (m), clamped to the URDF limits [-0.02, 0.0245].
        /// </summary>
        public static double Dex1MotorToFingerMeters(double qMotorRad)
        {
            double q = Dex1FingerMin + Dex1MotorToFingerScale * qMotorRad;
            return q < Dex1FingerMin ? Dex1FingerMin : q > Dex1FingerMax ? Dex1FingerMax : q;
        }

        /// <summary>Number of finger joints driven through the legacy *_dex1_motor_joint fallback.</summary>
        public int Dex1MotorFallbackCount { get; }

        public string RootLink { get; }
        public IReadOnlyList<string> Warnings => _warnings;
        private readonly List<string> _warnings = new List<string>();

        public UrdfForwardKinematics(CalibrationBundle bundle)
        {
            if (bundle == null)
            {
                throw new ArgumentNullException(nameof(bundle));
            }

            List<UrdfJointDef> joints = bundle.Joints ?? new List<UrdfJointDef>();
            HashSet<string> childLinks = new HashSet<string>(StringComparer.Ordinal);
            foreach (UrdfJointDef j in joints)
            {
                childLinks.Add(j.ChildLink);
            }

            string root = bundle.RootLink;
            if (string.IsNullOrEmpty(root))
            {
                foreach (UrdfJointDef j in joints)
                {
                    if (!childLinks.Contains(j.ParentLink))
                    {
                        root = j.ParentLink;
                        break;
                    }
                }
            }
            RootLink = root ?? string.Empty;
            GetOrAddLink(RootLink);

            // Joints are expected in topological order; re-sort defensively (parents first).
            HashSet<string> known = new HashSet<string>(StringComparer.Ordinal) { RootLink };
            List<UrdfJointDef> remaining = new List<UrdfJointDef>(joints);
            bool progress = true;
            while (remaining.Count > 0 && progress)
            {
                progress = false;
                for (int i = 0; i < remaining.Count; i++)
                {
                    UrdfJointDef j = remaining[i];
                    if (known.Contains(j.ParentLink))
                    {
                        _orderedJoints.Add(j);
                        known.Add(j.ChildLink);
                        remaining.RemoveAt(i);
                        i--;
                        progress = true;
                    }
                }
            }
            foreach (UrdfJointDef orphan in remaining)
            {
                _warnings.Add($"joint '{orphan.Name}' is not connected to root '{RootLink}'");
            }

            int n = _orderedJoints.Count;
            _origins = new RigidTransform[n];
            _parentLinkIndex = new int[n];
            _childLinkIndex = new int[n];
            _mimicRefIndex = new int[n];
            _dex1MotorSeiIndex = new int[n];
            _q = new double[n];
            _qRaw = new double[n];
            for (int i = 0; i < n; i++)
            {
                UrdfJointDef j = _orderedJoints[i];
                _jointIndex[j.Name] = i;
                _origins[i] = RigidTransform.FromXyzRpy(j.OriginXyz, j.OriginRpy);
                _parentLinkIndex[i] = GetOrAddLink(j.ParentLink);
                _childLinkIndex[i] = GetOrAddLink(j.ChildLink);
            }
            for (int i = 0; i < n; i++)
            {
                string mimic = _orderedJoints[i].MimicJoint;
                _mimicRefIndex[i] = -1;
                if (!string.IsNullOrEmpty(mimic))
                {
                    if (_jointIndex.TryGetValue(mimic, out int refIndex))
                    {
                        _mimicRefIndex[i] = refIndex;
                    }
                    else
                    {
                        _warnings.Add($"joint '{_orderedJoints[i].Name}' mimics unknown joint '{mimic}'");
                    }
                }
            }

            // Dex1 dual compatibility: live teleop_server streams *_dex1_finger_joint_1 (meters, sei_index
            // 29/30); legacy MCAPs stream *_dex1_motor_joint (motor radians) leaving finger sei_index = -1.
            List<string> seiNames = bundle.SeiJointNames ?? new List<string>();
            int fallbacks = 0;
            for (int i = 0; i < n; i++)
            {
                _dex1MotorSeiIndex[i] = -1;
                UrdfJointDef j = _orderedJoints[i];
                if (j.SeiIndex >= 0 || j.Name == null || !j.Name.EndsWith(Dex1FingerJointSuffix, StringComparison.Ordinal))
                {
                    continue;
                }
                string motor = j.Name.Substring(0, j.Name.Length - Dex1FingerJointSuffix.Length) + Dex1MotorJointSuffix;
                int motorIndex = seiNames.IndexOf(motor);
                if (motorIndex < 0 && _jointIndex.TryGetValue(motor, out int motorJoint))
                {
                    motorIndex = _orderedJoints[motorJoint].SeiIndex;
                }
                if (motorIndex >= 0)
                {
                    _dex1MotorSeiIndex[i] = motorIndex;
                    fallbacks++;
                }
            }
            Dex1MotorFallbackCount = fallbacks;

            _linkPoses = new RigidTransform[_linkNames.Count];
            _linkValid = new bool[_linkNames.Count];
        }

        public int JointCount => _orderedJoints.Count;
        public IReadOnlyList<string> LinkNames => _linkNames;

        private int GetOrAddLink(string name)
        {
            name = name ?? string.Empty;
            if (!_linkIndex.TryGetValue(name, out int index))
            {
                index = _linkNames.Count;
                _linkIndex[name] = index;
                _linkNames.Add(name);
            }
            return index;
        }

        /// <summary>Joint motion transform for a joint value q.</summary>
        public static RigidTransform JointMotion(string type, double[] axis, double q)
        {
            switch (type)
            {
                case "revolute":
                case "continuous":
                    return RigidTransform.AxisAngle(axis[0], axis[1], axis[2], q);
                case "prismatic":
                {
                    double n = Math.Sqrt(axis[0] * axis[0] + axis[1] * axis[1] + axis[2] * axis[2]);
                    if (n < 1e-12)
                    {
                        return RigidTransform.Identity;
                    }
                    return RigidTransform.Translate(axis[0] / n * q, axis[1] / n * q, axis[2] / n * q);
                }
                default:
                    return RigidTransform.Identity; // fixed (floating/planar are not driven by SEI)
            }
        }

        /// <summary>Resolves q for every joint from SEI positions (sei_index) and mimic rules.</summary>
        private void ResolveJointValues(IReadOnlyList<float> seiPositions)
        {
            int n = _orderedJoints.Count;
            for (int i = 0; i < n; i++)
            {
                UrdfJointDef j = _orderedJoints[i];
                int idx = j.SeiIndex;
                _qRaw[i] = idx >= 0 && seiPositions != null && idx < seiPositions.Count ? seiPositions[idx] : 0.0;
                int motorIdx = _dex1MotorSeiIndex[i];
                if (idx < 0 && motorIdx >= 0 && seiPositions != null && motorIdx < seiPositions.Count)
                {
                    double qMotor = seiPositions[motorIdx];
                    if (!double.IsNaN(qMotor) && !double.IsInfinity(qMotor))
                    {
                        _qRaw[i] = Dex1MotorToFingerMeters(qMotor);
                    }
                }
            }
            // Mimic joints (support chains of mimics; bounded iterations guard cycles).
            for (int i = 0; i < n; i++)
            {
                _q[i] = ResolveMimic(i, 0);
            }
        }

        private double ResolveMimic(int i, int depth)
        {
            int r = _mimicRefIndex[i];
            if (r < 0 || depth > 16)
            {
                return _qRaw[i];
            }
            UrdfJointDef j = _orderedJoints[i];
            return j.MimicMultiplier * ResolveMimic(r, depth + 1) + j.MimicOffset;
        }

        /// <summary>Computes all link poses in the root frame for the given SEI joint positions.</summary>
        public void Compute(IReadOnlyList<float> seiPositions)
        {
            ResolveJointValues(seiPositions);
            for (int i = 0; i < _linkValid.Length; i++)
            {
                _linkValid[i] = false;
            }
            int rootIndex = _linkIndex[RootLink];
            _linkPoses[rootIndex] = RigidTransform.Identity;
            _linkValid[rootIndex] = true;

            for (int i = 0; i < _orderedJoints.Count; i++)
            {
                int parent = _parentLinkIndex[i];
                if (!_linkValid[parent])
                {
                    continue;
                }
                UrdfJointDef j = _orderedJoints[i];
                RigidTransform local = _origins[i] * JointMotion(j.Type, j.Axis, _q[i]);
                int child = _childLinkIndex[i];
                _linkPoses[child] = _linkPoses[parent] * local;
                _linkValid[child] = true;
            }
        }

        /// <summary>Link index for allocation-free per-frame pose queries (-1 when unknown).</summary>
        public int GetLinkIndex(string link)
        {
            return link != null && _linkIndex.TryGetValue(link, out int index) ? index : -1;
        }

        public bool TryGetLinkPose(int linkIndex, out RigidTransform pose)
        {
            if (linkIndex >= 0 && linkIndex < _linkValid.Length && _linkValid[linkIndex])
            {
                pose = _linkPoses[linkIndex];
                return true;
            }
            pose = RigidTransform.Identity;
            return false;
        }

        public bool TryGetLinkPose(string link, out RigidTransform pose)
        {
            if (link != null && _linkIndex.TryGetValue(link, out int index) && _linkValid[index])
            {
                pose = _linkPoses[index];
                return true;
            }
            pose = RigidTransform.Identity;
            return false;
        }

        public bool TryGetJointValue(string joint, out double q)
        {
            if (joint != null && _jointIndex.TryGetValue(joint, out int index))
            {
                q = _q[index];
                return true;
            }
            q = 0;
            return false;
        }
    }
}
