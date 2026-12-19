using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace XRoboToolkit.UrdfOverlay
{
    /// <summary>Mesh part groups of mesh_manifest.json.</summary>
    public static class UrdfMeshGroups
    {
        public const string LeftArm = "left_arm";
        public const string RightArm = "right_arm";
        public const string LeftGripper = "left_gripper";
        public const string RightGripper = "right_gripper";
        public const string Torso = "torso";
        public const string Head = "head";

        /// <summary>Groups rendered by the 3D overlay. torso / head (camera-mount links around the head optical frame) are never drawn.</summary>
        public static readonly string[] DefaultRenderGroups = { LeftArm, RightArm, LeftGripper, RightGripper };

        public static bool IsDefaultRenderGroup(string group)
        {
            return Array.IndexOf(DefaultRenderGroups, group) >= 0;
        }

        /// <summary>Stable color slot per group (0 left arm, 1 left gripper, 2 right arm, 3 right gripper).</summary>
        public static int ColorSlot(string group)
        {
            switch (group)
            {
                case LeftArm:
                    return 0;
                case LeftGripper:
                    return 1;
                case RightArm:
                    return 2;
                case RightGripper:
                    return 3;
                default:
                    return -1;
            }
        }
    }

    /// <summary>One link entry of mesh_manifest.json (URDF &lt;visual&gt; of a link).</summary>
    public sealed class UrdfMeshLinkDef
    {
        public string LinkName = string.Empty;
        public string MeshFile = string.Empty;
        public string PartGroup = string.Empty;
        public bool DefaultVisible;
        public bool InCalibBundle;
        public double[] VisualOriginXyz = { 0, 0, 0 };
        public double[] VisualOriginRpy = { 0, 0, 0 };
        public double[] Scale = { 1, 1, 1 };
        public int Vertices;
        public int Triangles;
        public double[] BboxMin = { 0, 0, 0 };
        public double[] BboxMax = { 0, 0, 0 };

        /// <summary>link_from_mesh = Trans(xyz) * Rz * Ry * Rx (URDF visual origin); scale applied separately.</summary>
        public RigidTransform VisualOrigin => RigidTransform.FromXyzRpy(VisualOriginXyz, VisualOriginRpy);
    }

    /// <summary>mesh_manifest.json (G1 29-DOF + Dex1 visual mesh pack, schema_version 1).</summary>
    public sealed class UrdfMeshManifest
    {
        public const int SupportedSchemaVersion = 1;

        public int SchemaVersion;
        public string RobotModel = string.Empty;
        public string Units = string.Empty;
        public int TotalUniqueMeshes;
        public int TotalLinks;
        public readonly List<UrdfMeshLinkDef> Links = new List<UrdfMeshLinkDef>();

        public static UrdfMeshManifest Parse(string json)
        {
            Dictionary<string, object> root = OverlayJson.AsObject(OverlayJson.Parse(json));
            if (root == null)
            {
                throw new FormatException("mesh manifest root must be a JSON object");
            }
            UrdfMeshManifest m = new UrdfMeshManifest
            {
                SchemaVersion = (int)OverlayJson.GetLong(root, "schema_version", 0),
                RobotModel = OverlayJson.GetString(root, "robot_model"),
                Units = OverlayJson.GetString(root, "units"),
                TotalUniqueMeshes = (int)OverlayJson.GetLong(root, "total_unique_meshes", 0),
                TotalLinks = (int)OverlayJson.GetLong(root, "total_links", 0),
            };
            if (m.SchemaVersion != SupportedSchemaVersion)
            {
                throw new FormatException($"unsupported mesh manifest schema_version {m.SchemaVersion}");
            }
            List<object> links = OverlayJson.GetArray(root, "links");
            if (links == null)
            {
                throw new FormatException("mesh manifest has no 'links'");
            }
            foreach (object item in links)
            {
                Dictionary<string, object> l = OverlayJson.AsObject(item);
                if (l == null)
                {
                    continue;
                }
                UrdfMeshLinkDef def = new UrdfMeshLinkDef
                {
                    LinkName = OverlayJson.GetString(l, "link_name"),
                    MeshFile = OverlayJson.GetString(l, "mesh_file"),
                    PartGroup = OverlayJson.GetString(l, "part_group"),
                    DefaultVisible = OverlayJson.GetBool(l, "default_visible", false),
                    InCalibBundle = OverlayJson.GetBool(l, "in_calib_bundle", false),
                    VisualOriginXyz = Vec3(OverlayJson.GetDoubleArray(l, "visual_origin_xyz"), 0, "visual_origin_xyz"),
                    VisualOriginRpy = Vec3(OverlayJson.GetDoubleArray(l, "visual_origin_rpy"), 0, "visual_origin_rpy"),
                    Scale = Vec3(OverlayJson.GetDoubleArray(l, "scale"), 1, "scale"),
                    Vertices = (int)OverlayJson.GetLong(l, "vertices", 0),
                    Triangles = (int)OverlayJson.GetLong(l, "triangles", 0),
                };
                Dictionary<string, object> bbox = OverlayJson.AsObject(l.TryGetValue("bbox_m", out object b) ? b : null);
                if (bbox != null)
                {
                    def.BboxMin = Vec3(OverlayJson.GetDoubleArray(bbox, "min"), 0, "bbox_m.min");
                    def.BboxMax = Vec3(OverlayJson.GetDoubleArray(bbox, "max"), 0, "bbox_m.max");
                }
                if (string.IsNullOrEmpty(def.LinkName) || string.IsNullOrEmpty(def.MeshFile))
                {
                    throw new FormatException("mesh manifest link requires link_name and mesh_file");
                }
                m.Links.Add(def);
            }
            return m;
        }

        /// <summary>Links drawn by the overlay: default_visible and inside one of the render groups.</summary>
        public List<UrdfMeshLinkDef> SelectRenderLinks(ICollection<string> groups = null)
        {
            List<UrdfMeshLinkDef> result = new List<UrdfMeshLinkDef>();
            foreach (UrdfMeshLinkDef l in Links)
            {
                bool inGroup = groups != null ? groups.Contains(l.PartGroup) : UrdfMeshGroups.IsDefaultRenderGroup(l.PartGroup);
                if (inGroup && l.DefaultVisible)
                {
                    result.Add(l);
                }
            }
            return result;
        }

        private static double[] Vec3(double[] v, double fallback, string name)
        {
            if (v == null)
            {
                return new[] { fallback, fallback, fallback };
            }
            if (v.Length != 3)
            {
                throw new FormatException($"'{name}' must have 3 elements");
            }
            return v;
        }
    }

    /// <summary>Raw indexed triangle mesh in URDF link-local meters (right-handed, never axis-flipped).</summary>
    public sealed class UrdfMeshData
    {
        public string Name = string.Empty;
        /// <summary>x,y,z per vertex.</summary>
        public float[] Positions = new float[0];
        /// <summary>3 indices per triangle.</summary>
        public int[] Indices = new int[0];

        public int VertexCount => Positions.Length / 3;
        public int TriangleCount => Indices.Length / 3;

        public void GetBounds(out double[] min, out double[] max)
        {
            min = new[] { double.MaxValue, double.MaxValue, double.MaxValue };
            max = new[] { double.MinValue, double.MinValue, double.MinValue };
            for (int i = 0; i < Positions.Length; i += 3)
            {
                for (int a = 0; a < 3; a++)
                {
                    double p = Positions[i + a];
                    if (p < min[a]) min[a] = p;
                    if (p > max[a]) max[a] = p;
                }
            }
        }
    }

    /// <summary>Minimal Wavefront OBJ reader (v + f, polygon fan triangulation, negative indices).</summary>
    public static class UrdfObjParser
    {
        public static UrdfMeshData Parse(string name, string text)
        {
            List<float> positions = new List<float>(4096);
            List<int> indices = new List<int>(8192);
            List<int> face = new List<int>(8);
            using (StringReader reader = new StringReader(text))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length < 2)
                    {
                        continue;
                    }
                    if (line[0] == 'v' && line[1] == ' ')
                    {
                        string[] p = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                        if (p.Length < 4)
                        {
                            throw new FormatException($"{name}: bad vertex '{line}'");
                        }
                        positions.Add(float.Parse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture));
                        positions.Add(float.Parse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture));
                        positions.Add(float.Parse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture));
                    }
                    else if (line[0] == 'f' && line[1] == ' ')
                    {
                        string[] p = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                        face.Clear();
                        int vertexCount = positions.Count / 3;
                        for (int i = 1; i < p.Length; i++)
                        {
                            string token = p[i];
                            int slash = token.IndexOf('/');
                            int idx = int.Parse(slash >= 0 ? token.Substring(0, slash) : token, NumberStyles.Integer, CultureInfo.InvariantCulture);
                            idx = idx > 0 ? idx - 1 : vertexCount + idx;
                            if (idx < 0 || idx >= vertexCount)
                            {
                                throw new FormatException($"{name}: face index out of range in '{line}'");
                            }
                            face.Add(idx);
                        }
                        for (int i = 1; i + 1 < face.Count; i++)
                        {
                            indices.Add(face[0]);
                            indices.Add(face[i]);
                            indices.Add(face[i + 1]);
                        }
                    }
                }
            }
            return new UrdfMeshData { Name = name, Positions = positions.ToArray(), Indices = indices.ToArray() };
        }
    }

    /// <summary>
    /// Compact little-endian mesh pack ("XRM1") shipped in Resources as a .bytes TextAsset:
    /// magic u32, version u32, count u32, then per mesh: name (u16 len + UTF-8), vertex_count u32,
    /// triangle_count u32, index_size u8 (2|4), float32 xyz[vertex_count], indices[3*triangle_count].
    /// </summary>
    public static class UrdfMeshBinary
    {
        public const uint Magic = 0x314D5258; // "XRM1" little-endian
        public const uint Version = 1;

        public static byte[] Write(IList<UrdfMeshData> meshes)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
                {
                    w.Write(Magic);
                    w.Write(Version);
                    w.Write((uint)meshes.Count);
                    foreach (UrdfMeshData m in meshes)
                    {
                        byte[] name = Encoding.UTF8.GetBytes(m.Name ?? string.Empty);
                        w.Write((ushort)name.Length);
                        w.Write(name);
                        w.Write((uint)m.VertexCount);
                        w.Write((uint)m.TriangleCount);
                        bool small = m.VertexCount <= ushort.MaxValue;
                        w.Write((byte)(small ? 2 : 4));
                        for (int i = 0; i < m.VertexCount * 3; i++)
                        {
                            w.Write(m.Positions[i]);
                        }
                        for (int i = 0; i < m.TriangleCount * 3; i++)
                        {
                            if (small)
                            {
                                w.Write((ushort)m.Indices[i]);
                            }
                            else
                            {
                                w.Write((uint)m.Indices[i]);
                            }
                        }
                    }
                }
                return ms.ToArray();
            }
        }

        public static List<UrdfMeshData> Read(byte[] data)
        {
            if (data == null || data.Length < 12)
            {
                throw new FormatException("mesh pack too short");
            }
            List<UrdfMeshData> result = new List<UrdfMeshData>();
            using (MemoryStream ms = new MemoryStream(data, false))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                if (r.ReadUInt32() != Magic)
                {
                    throw new FormatException("mesh pack magic mismatch");
                }
                uint version = r.ReadUInt32();
                if (version != Version)
                {
                    throw new FormatException($"unsupported mesh pack version {version}");
                }
                uint count = r.ReadUInt32();
                if (count > 4096)
                {
                    throw new FormatException($"implausible mesh count {count}");
                }
                for (uint m = 0; m < count; m++)
                {
                    int nameLen = r.ReadUInt16();
                    string name = Encoding.UTF8.GetString(r.ReadBytes(nameLen));
                    long vertexCount = r.ReadUInt32();
                    long triangleCount = r.ReadUInt32();
                    int indexSize = r.ReadByte();
                    long needed = vertexCount * 12 + triangleCount * 3 * indexSize;
                    if ((indexSize != 2 && indexSize != 4) || needed > ms.Length - ms.Position)
                    {
                        throw new FormatException($"mesh '{name}' truncated or invalid");
                    }
                    float[] positions = new float[vertexCount * 3];
                    for (long i = 0; i < positions.Length; i++)
                    {
                        positions[i] = r.ReadSingle();
                    }
                    int[] indices = new int[triangleCount * 3];
                    for (long i = 0; i < indices.Length; i++)
                    {
                        int idx = indexSize == 2 ? r.ReadUInt16() : (int)r.ReadUInt32();
                        if (idx < 0 || idx >= vertexCount)
                        {
                            throw new FormatException($"mesh '{name}' index out of range");
                        }
                        indices[i] = idx;
                    }
                    result.Add(new UrdfMeshData { Name = name, Positions = positions, Indices = indices });
                }
            }
            return result;
        }
    }
}
