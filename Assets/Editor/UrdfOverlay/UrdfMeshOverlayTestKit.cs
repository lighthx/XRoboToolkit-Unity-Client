using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using XRoboToolkit.UrdfOverlay;

/// <summary>Editor helpers for the 3D mesh overlay tests and offline renders (GPU readback, compositing, capture replay).</summary>
public static class UrdfMeshOverlayTestKit
{
    public static bool HasGpu => SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null;

    /// <summary>Reads an (optionally MSAA) RT back; pixel [0] is the bottom-left (Unity texture convention).</summary>
    public static Color32[] Readback(RenderTexture rt)
    {
        RenderTexture resolved = RenderTexture.GetTemporary(rt.width, rt.height, 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(rt, resolved);
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = resolved;
        Texture2D tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
        tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
        tex.Apply(false, false);
        RenderTexture.active = previous;
        RenderTexture.ReleaseTemporary(resolved);
        Color32[] px = tex.GetPixels32();
        UnityEngine.Object.DestroyImmediate(tex);
        return px;
    }

    /// <summary>Loads a PNG (pixel [0] = bottom-left).</summary>
    public static Color32[] LoadPng(string path, out int width, out int height)
    {
        Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!tex.LoadImage(File.ReadAllBytes(path)))
        {
            throw new InvalidOperationException($"cannot decode {path}");
        }
        width = tex.width;
        height = tex.height;
        Color32[] px = tex.GetPixels32();
        UnityEngine.Object.DestroyImmediate(tex);
        return px;
    }

    /// <summary>Straight-alpha "over" (same as the default UI RawImage blend SrcAlpha / OneMinusSrcAlpha).</summary>
    public static Color32[] AlphaOver(Color32[] background, Color32[] overlay)
    {
        if (background.Length != overlay.Length)
        {
            throw new ArgumentException("size mismatch");
        }
        Color32[] result = new Color32[background.Length];
        for (int i = 0; i < background.Length; i++)
        {
            Color32 b = background[i], o = overlay[i];
            int a = o.a;
            result[i] = new Color32(
                (byte)((o.r * a + b.r * (255 - a) + 127) / 255),
                (byte)((o.g * a + b.g * (255 - a) + 127) / 255),
                (byte)((o.b * a + b.b * (255 - a) + 127) / 255),
                255);
        }
        return result;
    }

    /// <summary>
    /// Offline twin of UrdfJointMarkerGraphic: alpha-composites the joint markers (dark ring, #FFF500 disc, white core)
    /// over a straight-alpha RGBA buffer (pixel [0] = bottom-left). Radii scale with the texture width exactly like the
    /// UI layer scales with the displayed video rect (reference 800 px); 4x4 supersampled, clipped to each view rect.
    /// </summary>
    public static Color32[] WithJointMarkers(Color32[] overlay, int width, int height, System.Collections.Generic.IReadOnlyList<JointMarker> markers)
    {
        Color32[] px = (Color32[])overlay.Clone();
        float scale = width / JointMarkerStyle.ReferenceWidthPx;
        float[] radii = { JointMarkerStyle.OutlineRadiusPx * scale, JointMarkerStyle.FillRadiusPx * scale, JointMarkerStyle.CoreRadiusPx * scale };
        Color[] colors = { JointMarkerStyle.OutlineColor, JointMarkerStyle.FillColor, JointMarkerStyle.CoreColor };
        foreach (JointMarker m in markers)
        {
            float cx = m.Position.x * width, cy = m.Position.y * height;
            float x0c = m.ClipRect.x * width, y0c = m.ClipRect.y * height, x1c = m.ClipRect.z * width, y1c = m.ClipRect.w * height;
            for (int layer = 0; layer < 3; layer++)
            {
                float r = radii[layer];
                int xs = Math.Max(0, (int)Math.Floor(cx - r)), xe = Math.Min(width - 1, (int)Math.Ceiling(cx + r));
                int ys = Math.Max(0, (int)Math.Floor(cy - r)), ye = Math.Min(height - 1, (int)Math.Ceiling(cy + r));
                for (int y = ys; y <= ye; y++)
                {
                    for (int x = xs; x <= xe; x++)
                    {
                        int inside = 0;
                        for (int sy = 0; sy < 4; sy++)
                        {
                            for (int sx = 0; sx < 4; sx++)
                            {
                                float px0 = x + (sx + 0.5f) / 4f, py0 = y + (sy + 0.5f) / 4f;
                                if (px0 < x0c || px0 > x1c || py0 < y0c || py0 > y1c)
                                {
                                    continue;
                                }
                                float dx = px0 - cx, dy = py0 - cy;
                                inside += dx * dx + dy * dy <= r * r ? 1 : 0;
                            }
                        }
                        if (inside == 0)
                        {
                            continue;
                        }
                        float a = colors[layer].a * inside / 16f;
                        Color dst = px[y * width + x];
                        float outA = a + dst.a * (1f - a);
                        Color rgb = outA > 1e-6f ? (colors[layer] * a + dst * dst.a * (1f - a)) / outA : Color.clear;
                        rgb.a = outA;
                        px[y * width + x] = rgb;
                    }
                }
            }
        }
        return px;
    }

    public static string WritePng(Color32[] px, int width, int height, string directory, string fileName)
    {
        Texture2D tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
        tex.SetPixels32(px);
        tex.Apply(false, false);
        return UrdfOverlayTestUtil.WritePng(tex, directory, fileName);
    }

    /// <summary>Alpha of the pixel at OpenCV view pixel (u, v) inside uv_rect (max over a (2r+1)^2 neighborhood).</summary>
    public static int AlphaAt(Color32[] px, int width, int height, CameraViewDef view, double u, double v, int radius = 1)
    {
        double xN = view.UvRect[0] + (u + 0.5) / view.Width * view.UvRect[2];
        double yN = view.UvRect[1] + (1.0 - (v + 0.5) / view.Height) * view.UvRect[3];
        int cx = (int)Math.Floor(xN * width);
        int cy = (int)Math.Floor(yN * height);
        int best = 0;
        for (int y = cy - radius; y <= cy + radius; y++)
        {
            for (int x = cx - radius; x <= cx + radius; x++)
            {
                if (x >= 0 && y >= 0 && x < width && y < height)
                {
                    best = Math.Max(best, px[y * width + x].a);
                }
            }
        }
        return best;
    }

    public sealed class ReplayedFrame
    {
        public FrameJointMeta Meta;
        public CalibrationBundleCache Cache;
        public CalibrationBundle Bundle;
        public int AccessUnitIndex;
        public int AccessUnits;
        public int ValidJointFrames;
    }

    /// <summary>
    /// Replays a recorded [u32_be len][Annex-B AU] stream through the headset SEI pipeline and returns the
    /// first frame with valid joints whose calibration bundle has been received.
    /// </summary>
    public static ReplayedFrame ReplayFirstValidFrame(string capturePath)
    {
        byte[] data = File.ReadAllBytes(capturePath);
        SeiFrameBinder binder = new SeiFrameBinder();
        CalibBundleSeiIngestor ingestor = new CalibBundleSeiIngestor();
        CalibrationBundleCache cache = new CalibrationBundleCache();
        ReplayedFrame found = null;
        int offset = 0, index = 0, valid = 0;
        while (offset + 4 <= data.Length)
        {
            int len = (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];
            offset += 4;
            if (len <= 0 || offset + len > data.Length)
            {
                break;
            }
            H264SeiCodec.AccessUnitSei sei = H264SeiCodec.ParseAll(data, offset, len);
            if (ingestor.Ingest(sei, out uint hash, out string json))
            {
                cache.Install(hash, json);
            }
            long pts = binder.OnAccessUnit(data, offset, len);
            FrameJointMeta meta = binder.OnFrameRendered(pts);
            offset += len;
            if (meta.HasSei && meta.JointsValid)
            {
                valid++;
                if (found == null && cache.TryGet(meta.CalibHash32, out CalibrationBundle bundle) && bundle.Available)
                {
                    found = new ReplayedFrame { Meta = meta, Cache = cache, Bundle = bundle, AccessUnitIndex = index };
                }
            }
            index++;
        }
        if (found == null)
        {
            throw new InvalidOperationException($"{capturePath}: no SEI frame with valid joints and a received CALIB_BUNDLE");
        }
        found.AccessUnits = index;
        found.ValidJointFrames = valid;
        return found;
    }
}
