using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace XRoboToolkit.UrdfOverlay
{
    /// <summary>One drawable URDF visual: GPU mesh + link binding + visual origin/scale.</summary>
    public sealed class UrdfMeshRenderItem
    {
        public string LinkName;
        public string Group;
        public int ColorSlot;
        public Mesh Mesh;
        public UrdfMeshData Data;
        /// <summary>link_from_mesh: URDF &lt;visual&gt;&lt;origin xyz rpy&gt; with &lt;mesh scale&gt; folded in (float, column-vector).</summary>
        public Matrix4x4 LinkFromMesh;
        public RigidTransform VisualOrigin;
        public double[] Scale;
        /// <summary>Bounding sphere in link-local meters (CPU culling against the overlay frustum).</summary>
        public Vec3d BoundsCenterLink;
        public double BoundsRadius;
    }

    /// <summary>
    /// Runtime loader for the baked G1 + Dex1 visual mesh pack (Resources, no Editor APIs):
    /// mesh_manifest.json (TextAsset) + XRM1 binary pack (.bytes TextAsset). Only the left/right arm and
    /// gripper groups are turned into GPU meshes; torso / head links stay unloaded.
    /// </summary>
    public sealed class UrdfMeshLibrary : IDisposable
    {
        public const string ManifestResource = "UrdfOverlay/g1_dex1_mesh_manifest";
        public const string MeshPackResource = "UrdfOverlay/g1_dex1_meshes";

        private static UrdfMeshLibrary _shared;
        private static string _sharedError;

        public UrdfMeshManifest Manifest { get; private set; }
        public readonly List<UrdfMeshRenderItem> Items = new List<UrdfMeshRenderItem>();
        public readonly Dictionary<string, Mesh> MeshesByFile = new Dictionary<string, Mesh>(StringComparer.Ordinal);
        public int TotalTriangles { get; private set; }
        public int UniqueTriangles { get; private set; }
        public List<string> MissingMeshes { get; } = new List<string>();

        /// <summary>Lazily loads the shared library from Resources (once per process).</summary>
        public static bool TryGetShared(out UrdfMeshLibrary library, out string error)
        {
            if (_shared == null && _sharedError == null)
            {
                try
                {
                    _shared = LoadFromResources();
                }
                catch (Exception ex)
                {
                    _sharedError = ex.Message;
                    Debug.LogWarning($"[UrdfOverlay] 3D mesh pack unavailable, skeleton fallback: {ex.Message}");
                }
            }
            library = _shared;
            error = _sharedError;
            return library != null;
        }

        /// <summary>Drops the shared instance (tests / domain reload).</summary>
        public static void ResetShared()
        {
            _shared?.Dispose();
            _shared = null;
            _sharedError = null;
        }

        public static UrdfMeshLibrary LoadFromResources(ICollection<string> groups = null)
        {
            TextAsset manifest = Resources.Load<TextAsset>(ManifestResource);
            TextAsset pack = Resources.Load<TextAsset>(MeshPackResource);
            if (manifest == null || pack == null)
            {
                throw new InvalidOperationException($"Resources '{ManifestResource}' / '{MeshPackResource}' missing");
            }
            UrdfMeshManifest parsed = UrdfMeshManifest.Parse(manifest.text);
            List<UrdfMeshData> meshes = UrdfMeshBinary.Read(pack.bytes);
            Resources.UnloadAsset(pack);
            return Build(parsed, meshes, groups);
        }

        public static UrdfMeshLibrary Build(UrdfMeshManifest manifest, IList<UrdfMeshData> meshes, ICollection<string> groups = null)
        {
            UrdfMeshLibrary lib = new UrdfMeshLibrary { Manifest = manifest };
            Dictionary<string, UrdfMeshData> byName = new Dictionary<string, UrdfMeshData>(StringComparer.Ordinal);
            foreach (UrdfMeshData m in meshes)
            {
                byName[m.Name] = m;
            }
            foreach (UrdfMeshLinkDef link in manifest.SelectRenderLinks(groups))
            {
                if (!byName.TryGetValue(link.MeshFile, out UrdfMeshData data))
                {
                    lib.MissingMeshes.Add(link.MeshFile);
                    continue;
                }
                if (!lib.MeshesByFile.TryGetValue(link.MeshFile, out Mesh mesh))
                {
                    mesh = CreateMesh(data);
                    lib.MeshesByFile[link.MeshFile] = mesh;
                    lib.UniqueTriangles += data.TriangleCount;
                }
                RigidTransform origin = link.VisualOrigin;
                data.GetBounds(out double[] min, out double[] max);
                Vec3d center = new Vec3d((min[0] + max[0]) * 0.5, (min[1] + max[1]) * 0.5, (min[2] + max[2]) * 0.5);
                double maxScale = Math.Max(Math.Abs(link.Scale[0]), Math.Max(Math.Abs(link.Scale[1]), Math.Abs(link.Scale[2])));
                Vec3d half = new Vec3d((max[0] - min[0]) * 0.5, (max[1] - min[1]) * 0.5, (max[2] - min[2]) * 0.5);
                Vec3d scaledCenter = new Vec3d(center.X * link.Scale[0], center.Y * link.Scale[1], center.Z * link.Scale[2]);
                lib.Items.Add(new UrdfMeshRenderItem
                {
                    LinkName = link.LinkName,
                    Group = link.PartGroup,
                    ColorSlot = Math.Max(0, UrdfMeshGroups.ColorSlot(link.PartGroup)),
                    Mesh = mesh,
                    Data = data,
                    VisualOrigin = origin,
                    Scale = link.Scale,
                    LinkFromMesh = ToMatrix(origin, link.Scale),
                    BoundsCenterLink = origin.TransformPoint(scaledCenter),
                    BoundsRadius = half.Length * maxScale,
                });
                lib.TotalTriangles += data.TriangleCount;
            }
            return lib;
        }

        /// <summary>GPU mesh with raw URDF meter coordinates (no axis flip) and smooth normals for the Fresnel rim.</summary>
        public static Mesh CreateMesh(UrdfMeshData data)
        {
            Vector3[] vertices = new Vector3[data.VertexCount];
            for (int i = 0; i < vertices.Length; i++)
            {
                vertices[i] = new Vector3(data.Positions[3 * i], data.Positions[3 * i + 1], data.Positions[3 * i + 2]);
            }
            Mesh mesh = new Mesh
            {
                name = "urdf_" + data.Name,
                hideFlags = HideFlags.HideAndDontSave,
                indexFormat = vertices.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
            };
            mesh.vertices = vertices;
            mesh.SetIndices(data.Indices, MeshTopology.Triangles, 0, false);
            mesh.RecalculateNormals();
            // CommandBuffer.DrawMesh never culls; keep generous bounds anyway.
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 100f);
            mesh.UploadMeshData(false);
            return mesh;
        }

        public static Matrix4x4 ToMatrix(RigidTransform t, double[] scale = null)
        {
            double sx = scale != null ? scale[0] : 1, sy = scale != null ? scale[1] : 1, sz = scale != null ? scale[2] : 1;
            Matrix4x4 m = new Matrix4x4();
            m.m00 = (float)(t.R00 * sx); m.m01 = (float)(t.R01 * sy); m.m02 = (float)(t.R02 * sz); m.m03 = (float)t.Tx;
            m.m10 = (float)(t.R10 * sx); m.m11 = (float)(t.R11 * sy); m.m12 = (float)(t.R12 * sz); m.m13 = (float)t.Ty;
            m.m20 = (float)(t.R20 * sx); m.m21 = (float)(t.R21 * sy); m.m22 = (float)(t.R22 * sz); m.m23 = (float)t.Tz;
            m.m33 = 1f;
            return m;
        }

        public void Dispose()
        {
            foreach (Mesh mesh in MeshesByFile.Values)
            {
                if (mesh == null)
                {
                    continue;
                }
                if (Application.isPlaying)
                {
                    UnityEngine.Object.Destroy(mesh);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(mesh);
                }
            }
            MeshesByFile.Clear();
            Items.Clear();
        }
    }
}
