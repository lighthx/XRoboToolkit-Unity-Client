using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using XRoboToolkit.UrdfOverlay;

/// <summary>
/// Bakes the G1 + Dex1 visual mesh pack (mesh_manifest.json + Wavefront OBJs exported from the URDF
/// STLs, raw right-handed URDF meters) into runtime Resources:
///   Assets/Resources/UrdfOverlay/g1_dex1_mesh_manifest.json  (manifest, verbatim)
///   Assets/Resources/UrdfOverlay/g1_dex1_meshes.bytes        (XRM1 pack of the arm + gripper meshes)
/// OBJs are parsed here (never through Unity's model importer, which would mirror X), so vertices stay
/// in URDF link frames. torso / head meshes are not packed (never rendered by the overlay).
/// Run: Unity -batchmode -executeMethod UrdfMeshAssetBaker.BakeBatch  (XRBT_URDF_MESH_SRC=dir)
/// </summary>
public static class UrdfMeshAssetBaker
{
    public const string ResourceDir = "Assets/Resources/UrdfOverlay";
    public const string ManifestAssetPath = ResourceDir + "/g1_dex1_mesh_manifest.json";
    public const string PackAssetPath = ResourceDir + "/g1_dex1_meshes.bytes";

    [MenuItem("Tools/Validation/Bake URDF Mesh Pack...")]
    public static void BakeInteractive()
    {
        string dir = EditorUtility.OpenFolderPanel("G1 + Dex1 mesh directory (mesh_manifest.json)", string.Empty, string.Empty);
        if (!string.IsNullOrEmpty(dir))
        {
            Debug.Log(Bake(dir));
        }
    }

    public static void BakeBatch()
    {
        string dir = Environment.GetEnvironmentVariable("XRBT_URDF_MESH_SRC");
        if (string.IsNullOrWhiteSpace(dir))
        {
            throw new BuildFailedException("XRBT_URDF_MESH_SRC must point at the directory holding mesh_manifest.json");
        }
        Debug.Log(Bake(dir.Trim()));
    }

    public static string Bake(string sourceDir)
    {
        string manifestPath = Path.Combine(sourceDir, "mesh_manifest.json");
        string manifestJson = File.ReadAllText(manifestPath);
        UrdfMeshManifest manifest = UrdfMeshManifest.Parse(manifestJson);
        List<UrdfMeshLinkDef> links = manifest.SelectRenderLinks();
        List<UrdfMeshData> meshes = new List<UrdfMeshData>();
        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        int triangles = 0;
        foreach (UrdfMeshLinkDef link in links)
        {
            if (!seen.Add(link.MeshFile))
            {
                continue;
            }
            UrdfMeshData data = UrdfObjParser.Parse(link.MeshFile, File.ReadAllText(Path.Combine(sourceDir, link.MeshFile)));
            if (link.Vertices > 0 && data.VertexCount != link.Vertices)
            {
                throw new InvalidOperationException($"{link.MeshFile}: {data.VertexCount} vertices, manifest says {link.Vertices}");
            }
            if (link.Triangles > 0 && data.TriangleCount != link.Triangles)
            {
                throw new InvalidOperationException($"{link.MeshFile}: {data.TriangleCount} triangles, manifest says {link.Triangles}");
            }
            meshes.Add(data);
            triangles += data.TriangleCount;
        }

        string projectRoot = Directory.GetParent(Application.dataPath).FullName;
        Directory.CreateDirectory(Path.Combine(projectRoot, ResourceDir));
        File.WriteAllText(Path.Combine(projectRoot, ManifestAssetPath), manifestJson);
        byte[] pack = UrdfMeshBinary.Write(meshes);
        File.WriteAllBytes(Path.Combine(projectRoot, PackAssetPath), pack);
        AssetDatabase.ImportAsset(ManifestAssetPath, ImportAssetOptions.ForceUpdate);
        AssetDatabase.ImportAsset(PackAssetPath, ImportAssetOptions.ForceUpdate);
        return $"URDF_MESH_BAKE=PASS links={links.Count} meshes={meshes.Count} triangles={triangles} pack_bytes={pack.Length} -> {PackAssetPath}";
    }
}
