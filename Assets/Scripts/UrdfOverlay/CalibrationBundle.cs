using System;
using System.Collections.Generic;
using System.Globalization;

namespace XRoboToolkit.UrdfOverlay
{
    public sealed class UrdfJointDef
    {
        public string Name = string.Empty;
        public string Type = "fixed";
        public string ParentLink = string.Empty;
        public string ChildLink = string.Empty;
        public double[] OriginXyz = { 0, 0, 0 };
        public double[] OriginRpy = { 0, 0, 0 };
        public double[] Axis = { 1, 0, 0 };
        public string MimicJoint = string.Empty;
        public double MimicMultiplier = 1.0;
        public double MimicOffset = 0.0;
        public int SeiIndex = -1;
    }

    public sealed class SkeletonEdgeDef
    {
        public string FromLink = string.Empty;
        public string ToLink = string.Empty;
        public string Group = string.Empty;
        public string ColorHex = "#FFFFFF";
        public float R = 1f, G = 1f, B = 1f, A = 1f;
    }

    public sealed class CameraViewDef
    {
        public string Eye = string.Empty;
        public string CameraId = string.Empty;
        /// <summary>[rx, ry, rw, rh] normalized, Unity UI bottom-left origin for ry.</summary>
        public double[] UvRect = { 0, 0, 1, 1 };
        public string OpticalLink = string.Empty;
        public int Width;
        public int Height;
        /// <summary>Row-major 3x3 intrinsics.</summary>
        public double[] K = new double[9];
        public double[] D = new double[0];
        public string DistortionModel = "plumb_bob";
        public int ImageRotation;
        public double TimeOffsetMs;
    }

    public sealed class CameraDef
    {
        public int Port;
        public string CameraId = string.Empty;
        public bool StereoSbs;
        public List<CameraViewDef> Views = new List<CameraViewDef>();
    }

    /// <summary>CALIB_BUNDLE v1 (pico-urdf-overlay-protocol-v1.md section 2.1).</summary>
    public sealed class CalibrationBundle
    {
        public const int SupportedSchemaVersion = 1;

        public int SchemaVersion;
        public bool Available;
        public string Reason = string.Empty;
        public string CalibSha256 = string.Empty;
        public uint CalibHash32;
        public string CalibVersion = string.Empty;
        public string UpdatedAt = string.Empty;
        public string VerifyVerdict = string.Empty;
        public string RobotId = string.Empty;
        public string CalibDir = string.Empty;
        public string RootLink = string.Empty;
        public List<string> SeiJointNames = new List<string>();
        public List<UrdfJointDef> Joints = new List<UrdfJointDef>();
        public List<SkeletonEdgeDef> SkeletonEdges = new List<SkeletonEdgeDef>();
        public List<string> AxisLinks = new List<string>();
        public List<CameraDef> Cameras = new List<CameraDef>();

        public CameraDef FindCamera(int port)
        {
            for (int i = 0; i < Cameras.Count; i++)
            {
                if (Cameras[i].Port == port)
                {
                    return Cameras[i];
                }
            }
            return null;
        }

        /// <summary>Badge text such as "run-3aeb9ca7 · PASS" (ASCII-safe "|" variant available).</summary>
        public string FormatBadge()
        {
            if (!Available)
            {
                return "Calib: N/A";
            }
            string version = string.IsNullOrWhiteSpace(CalibVersion)
                ? (CalibHash32 != 0 ? $"0x{CalibHash32:x8}" : "unversioned")
                : CalibVersion.Trim();
            string verdict = string.IsNullOrWhiteSpace(VerifyVerdict) ? "UNVERIFIED" : VerifyVerdict.Trim().ToUpperInvariant();
            return $"{version} · {verdict}";
        }

        /// <summary>Computes calib_hash32 (uint32 LE of the first 4 bytes of the SHA-256) from calib_sha256 hex.</summary>
        public static bool TryHash32FromSha256(string sha256Hex, out uint hash32)
        {
            hash32 = 0;
            if (string.IsNullOrWhiteSpace(sha256Hex) || sha256Hex.Length < 8)
            {
                return false;
            }
            byte[] b = new byte[4];
            for (int i = 0; i < 4; i++)
            {
                if (!byte.TryParse(sha256Hex.Substring(2 * i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b[i]))
                {
                    return false;
                }
            }
            hash32 = (uint)(b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24));
            return true;
        }
    }

    public static class CalibrationBundleParser
    {
        public static bool TryParse(string json, out CalibrationBundle bundle, out string error)
        {
            bundle = null;
            error = null;
            try
            {
                bundle = Parse(json);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static CalibrationBundle Parse(string json)
        {
            Dictionary<string, object> root = OverlayJson.AsObject(OverlayJson.Parse(json));
            if (root == null)
            {
                throw new FormatException("CALIB_BUNDLE root must be a JSON object");
            }

            CalibrationBundle b = new CalibrationBundle
            {
                SchemaVersion = (int)OverlayJson.GetLong(root, "schema_version", 0),
                Available = OverlayJson.GetBool(root, "available", false),
                Reason = OverlayJson.GetString(root, "reason"),
                CalibSha256 = OverlayJson.GetString(root, "calib_sha256"),
                CalibHash32 = unchecked((uint)OverlayJson.GetLong(root, "calib_hash32", 0)),
                CalibVersion = OverlayJson.GetString(root, "calib_version"),
                UpdatedAt = OverlayJson.GetString(root, "updated_at"),
                VerifyVerdict = OverlayJson.GetString(root, "verify_verdict"),
                RobotId = OverlayJson.GetString(root, "robot_id"),
                CalibDir = OverlayJson.GetString(root, "calib_dir"),
                RootLink = OverlayJson.GetString(root, "root_link"),
                SeiJointNames = OverlayJson.GetStringList(root, "sei_joint_names"),
                AxisLinks = OverlayJson.GetStringList(root, "axis_links"),
            };

            if (b.SchemaVersion != CalibrationBundle.SupportedSchemaVersion)
            {
                throw new FormatException($"Unsupported CALIB_BUNDLE schema_version {b.SchemaVersion}");
            }
            if (b.CalibHash32 == 0 && CalibrationBundle.TryHash32FromSha256(b.CalibSha256, out uint derived))
            {
                b.CalibHash32 = derived;
            }
            if (!b.Available)
            {
                return b;
            }

            List<object> joints = OverlayJson.GetArray(root, "joints");
            if (joints != null)
            {
                foreach (object item in joints)
                {
                    Dictionary<string, object> j = OverlayJson.AsObject(item);
                    if (j == null)
                    {
                        continue;
                    }
                    b.Joints.Add(new UrdfJointDef
                    {
                        Name = OverlayJson.GetString(j, "name"),
                        Type = OverlayJson.GetString(j, "type", "fixed").Trim().ToLowerInvariant(),
                        ParentLink = OverlayJson.GetString(j, "parent_link"),
                        ChildLink = OverlayJson.GetString(j, "child_link"),
                        OriginXyz = Vec3(OverlayJson.GetDoubleArray(j, "origin_xyz"), 0.0, "origin_xyz"),
                        OriginRpy = Vec3(OverlayJson.GetDoubleArray(j, "origin_rpy"), 0.0, "origin_rpy"),
                        Axis = Vec3(OverlayJson.GetDoubleArray(j, "axis"), double.NaN, "axis"),
                        MimicJoint = OverlayJson.GetString(j, "mimic_joint") ?? string.Empty,
                        MimicMultiplier = OverlayJson.GetDouble(j, "mimic_multiplier", 1.0),
                        MimicOffset = OverlayJson.GetDouble(j, "mimic_offset", 0.0),
                        SeiIndex = (int)OverlayJson.GetLong(j, "sei_index", -1),
                    });
                }
            }

            List<object> edges = OverlayJson.GetArray(root, "skeleton_edges");
            if (edges != null)
            {
                foreach (object item in edges)
                {
                    Dictionary<string, object> e = OverlayJson.AsObject(item);
                    if (e == null)
                    {
                        continue;
                    }
                    SkeletonEdgeDef edge = new SkeletonEdgeDef
                    {
                        FromLink = OverlayJson.GetString(e, "from_link"),
                        ToLink = OverlayJson.GetString(e, "to_link"),
                        Group = OverlayJson.GetString(e, "group"),
                        ColorHex = OverlayJson.GetString(e, "color", "#FFFFFF"),
                    };
                    ParseColor(edge.ColorHex, out edge.R, out edge.G, out edge.B, out edge.A);
                    b.SkeletonEdges.Add(edge);
                }
            }

            List<object> cameras = OverlayJson.GetArray(root, "cameras");
            if (cameras != null)
            {
                foreach (object item in cameras)
                {
                    Dictionary<string, object> c = OverlayJson.AsObject(item);
                    if (c == null)
                    {
                        continue;
                    }
                    CameraDef cam = new CameraDef
                    {
                        Port = (int)OverlayJson.GetLong(c, "port", 0),
                        CameraId = OverlayJson.GetString(c, "camera_id"),
                        StereoSbs = OverlayJson.GetBool(c, "stereo_sbs", false),
                    };
                    List<object> views = OverlayJson.GetArray(c, "views");
                    if (views != null)
                    {
                        foreach (object vItem in views)
                        {
                            Dictionary<string, object> v = OverlayJson.AsObject(vItem);
                            if (v == null)
                            {
                                continue;
                            }
                            double[] k = OverlayJson.GetDoubleArray(v, "K");
                            if (k == null || k.Length != 9)
                            {
                                throw new FormatException($"camera {cam.Port} view K must have 9 elements");
                            }
                            double[] uv = OverlayJson.GetDoubleArray(v, "uv_rect") ?? new double[] { 0, 0, 1, 1 };
                            if (uv.Length != 4)
                            {
                                throw new FormatException($"camera {cam.Port} view uv_rect must have 4 elements");
                            }
                            cam.Views.Add(new CameraViewDef
                            {
                                Eye = OverlayJson.GetString(v, "eye"),
                                CameraId = OverlayJson.GetString(v, "camera_id"),
                                UvRect = uv,
                                OpticalLink = OverlayJson.GetString(v, "optical_link"),
                                Width = (int)OverlayJson.GetLong(v, "width", 0),
                                Height = (int)OverlayJson.GetLong(v, "height", 0),
                                K = k,
                                D = OverlayJson.GetDoubleArray(v, "D") ?? new double[0],
                                DistortionModel = OverlayJson.GetString(v, "distortion_model", "plumb_bob").Trim().ToLowerInvariant(),
                                ImageRotation = (int)OverlayJson.GetLong(v, "image_rotation", 0),
                                TimeOffsetMs = OverlayJson.GetDouble(v, "time_offset_ms", 0.0),
                            });
                        }
                    }
                    b.Cameras.Add(cam);
                }
            }

            return b;
        }

        private static double[] Vec3(double[] v, double fallback, string name)
        {
            if (v == null)
            {
                return double.IsNaN(fallback) ? new double[] { 1, 0, 0 } : new[] { fallback, fallback, fallback };
            }
            if (v.Length != 3)
            {
                throw new FormatException($"'{name}' must have 3 elements");
            }
            return v;
        }

        public static void ParseColor(string hex, out float r, out float g, out float b, out float a)
        {
            r = g = b = a = 1f;
            if (string.IsNullOrWhiteSpace(hex))
            {
                return;
            }
            string h = hex.Trim().TrimStart('#');
            if ((h.Length != 6 && h.Length != 8) ||
                !uint.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value))
            {
                return;
            }
            if (h.Length == 6)
            {
                value = (value << 8) | 0xFF;
            }
            r = ((value >> 24) & 0xFF) / 255f;
            g = ((value >> 16) & 0xFF) / 255f;
            b = ((value >> 8) & 0xFF) / 255f;
            a = (value & 0xFF) / 255f;
        }
    }
}
