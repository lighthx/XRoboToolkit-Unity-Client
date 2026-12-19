using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using XRoboToolkit.UrdfOverlay;

/// <summary>Shared helpers for the URDF overlay Editor self-tests and offline validator.</summary>
public static class UrdfOverlayTestUtil
{
    public static string TestDataDir => Path.Combine(Application.dataPath, "Editor", "UrdfOverlay", "TestData");

    public sealed class Counter
    {
        public int Checks;
        public string Suite;

        public Counter(string suite)
        {
            Suite = suite;
        }

        public void Check(bool condition, string what)
        {
            if (!condition)
            {
                throw new InvalidOperationException($"[{Suite}] check failed: {what}");
            }
            Checks++;
        }

        public void Near(double actual, double expected, double tolerance, string what)
        {
            if (double.IsNaN(actual) || Math.Abs(actual - expected) > tolerance)
            {
                throw new InvalidOperationException(
                    $"[{Suite}] check failed: {what}: expected {expected:R} +/- {tolerance}, got {actual:R}");
            }
            Checks++;
        }
    }

    public static Dictionary<string, string> LoadGoldenVectors()
    {
        Dictionary<string, string> vectors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in File.ReadAllLines(Path.Combine(TestDataDir, "sei_golden_vectors.txt")))
        {
            int eq = line.IndexOf('=');
            if (line.StartsWith("#", StringComparison.Ordinal) || eq <= 0)
            {
                continue;
            }
            vectors[line.Substring(0, eq)] = line.Substring(eq + 1).Trim();
        }
        return vectors;
    }

    public static string LoadSampleBundleJson()
    {
        return File.ReadAllText(Path.Combine(TestDataDir, "sample_calib_bundle.json"));
    }

    public static CalibrationBundle LoadSampleBundle()
    {
        return CalibrationBundleParser.Parse(LoadSampleBundleJson());
    }

    /// <summary>
    /// Returns a copy of the sample bundle JSON with an injected head-camera extrinsic error
    /// (yaw about the robot Z axis on head_camera_joint) and a new hash / version, simulating a
    /// robot-side calibration hot switch.
    /// </summary>
    public static string BuildPerturbedBundleJson(string baseJson, double yawRad, uint newHash, string newVersion)
    {
        CalibrationBundle probe = CalibrationBundleParser.Parse(baseJson);
        string target = "\"name\": \"head_camera_joint\"";
        int idx = baseJson.IndexOf(target, StringComparison.Ordinal);
        if (idx < 0)
        {
            throw new InvalidOperationException("head_camera_joint not found in bundle JSON");
        }
        int rpy = baseJson.IndexOf("\"origin_rpy\": [0.0, 0.0, 0.0]", idx, StringComparison.Ordinal);
        if (rpy < 0)
        {
            throw new InvalidOperationException("head_camera_joint origin_rpy not in expected form");
        }
        string replacement = $"\"origin_rpy\": [0.0, 0.0, {yawRad.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}]";
        string json = baseJson.Substring(0, rpy) + replacement +
                      baseJson.Substring(rpy + "\"origin_rpy\": [0.0, 0.0, 0.0]".Length);
        json = json.Replace($"\"calib_hash32\": {probe.CalibHash32}", $"\"calib_hash32\": {newHash}");
        json = json.Replace($"\"calib_version\": \"{probe.CalibVersion}\"", $"\"calib_version\": \"{newVersion}\"");
        json = json.Replace("\"verify_verdict\": \"pass\"", "\"verify_verdict\": \"fail\"");
        return json;
    }

    /// <summary>Synthetic Annex-B AU: [SPS, PPS] + [Type B] + Type A + IDR/P slice.</summary>
    public static byte[] BuildAccessUnit(byte[] typeABody, byte[] typeBBody, bool idr)
    {
        List<byte> au = new List<byte>(512);
        if (idr)
        {
            au.AddRange(H264SeiCodec.FromHex("000000016742c01fda014016e8"));
            au.AddRange(H264SeiCodec.FromHex("0000000168ce3c80"));
        }
        if (typeBBody != null)
        {
            au.AddRange(H264SeiCodec.BuildCalibBundleSeiNal(typeBBody));
        }
        if (typeABody != null)
        {
            au.AddRange(H264SeiCodec.BuildProtocolSeiNal(typeABody));
        }
        au.AddRange(idr ? H264SeiCodec.FromHex("000000016588840033ff") : H264SeiCodec.FromHex("00000001419a0204"));
        return au.ToArray();
    }

    /// <summary>CPU rasterizer for overlay previews (thick Bresenham lines + square joints).</summary>
    public static Texture2D Rasterize(OverlayFrame frame, int width, int height, Color32 background)
    {
        Texture2D tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
        Color32[] px = new Color32[width * height];
        for (int i = 0; i < px.Length; i++)
        {
            px[i] = background;
        }
        foreach (OverlayLine line in frame.Lines)
        {
            DrawLine(px, width, height,
                line.A.x * (width - 1), line.A.y * (height - 1),
                line.B.x * (width - 1), line.B.y * (height - 1),
                Mathf.Max(1, Mathf.RoundToInt(line.WidthPx * 0.5f)), line.Color);
        }
        foreach (OverlayPoint p in frame.Points)
        {
            int cx = Mathf.RoundToInt(p.Position.x * (width - 1));
            int cy = Mathf.RoundToInt(p.Position.y * (height - 1));
            int h = Mathf.Max(1, Mathf.RoundToInt(p.SizePx * 0.5f));
            for (int y = cy - h; y <= cy + h; y++)
            {
                for (int x = cx - h; x <= cx + h; x++)
                {
                    Plot(px, width, height, x, y, p.Color);
                }
            }
        }
        tex.SetPixels32(px);
        tex.Apply(false, false);
        return tex;
    }

    private static void DrawLine(Color32[] px, int w, int h, float x0, float y0, float x1, float y1, int radius, Color c)
    {
        float len = Mathf.Max(Mathf.Abs(x1 - x0), Mathf.Abs(y1 - y0));
        int steps = Mathf.Max(1, Mathf.CeilToInt(len));
        for (int i = 0; i <= steps; i++)
        {
            float t = (float)i / steps;
            int x = Mathf.RoundToInt(Mathf.Lerp(x0, x1, t));
            int y = Mathf.RoundToInt(Mathf.Lerp(y0, y1, t));
            for (int dy = -radius; dy <= radius; dy++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    Plot(px, w, h, x + dx, y + dy, c);
                }
            }
        }
    }

    private static void Plot(Color32[] px, int w, int h, int x, int y, Color c)
    {
        if (x < 0 || y < 0 || x >= w || y >= h)
        {
            return;
        }
        px[y * w + x] = c;
    }

    public static string WritePng(Texture2D tex, string directory, string fileName)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, fileName);
        File.WriteAllBytes(path, tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(tex);
        return path;
    }
}
