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
    /// Offline twin of UrdfJointMarkerGraphic (layer 3): alpha-composites the feathered arm centerlines and the layered
    /// joint markers (dark ring, side-colored disc, white center dot) over a straight-alpha RGBA buffer (pixel [0] =
    /// bottom-left). Sizes use the same reference units as the UI layer (UrdfOverlayStyle.UnitScale of the buffer),
    /// the same linear feather coverage and the same per-view clipping.
    /// </summary>
    public static Color32[] WithJointMarkers(Color32[] overlay, int width, int height, System.Collections.Generic.IReadOnlyList<JointMarker> markers,
        System.Collections.Generic.IReadOnlyList<JointSegment> segments = null)
    {
        Color[] px = new Color[overlay.Length];
        for (int i = 0; i < px.Length; i++)
        {
            px[i] = overlay[i];
        }
        float unit = UrdfOverlayStyle.UnitScale(width, height);
        float feather = UrdfOverlayStyle.FeatherUnits * unit;
        if (segments != null)
        {
            float halfW = 0.5f * UrdfOverlayStyle.CenterlineWidthUnits * unit;
            for (int side = 0; side < 2; side++)
            {
                float[] cov = new float[px.Length];
                bool any = false;
                foreach (JointSegment s in segments)
                {
                    if (UrdfOverlayStyle.Side(s.Slot) != side)
                    {
                        continue;
                    }
                    Vector2 a = s.A, b = s.B;
                    if (!UrdfJointMarkerSet.ClipSegment(ref a, ref b, s.ClipRect))
                    {
                        continue;
                    }
                    Vector2 pa = new Vector2(a.x * width, a.y * height), pb = new Vector2(b.x * width, b.y * height);
                    Vector2 d = pb - pa;
                    float len = d.magnitude;
                    if (len < 1e-4f)
                    {
                        continue;
                    }
                    Vector2 dir = d / len;
                    float reach = halfW + feather;
                    int xs = Math.Max(0, (int)Math.Floor(Math.Min(pa.x, pb.x) - reach)), xe = Math.Min(width - 1, (int)Math.Ceiling(Math.Max(pa.x, pb.x) + reach));
                    int ys = Math.Max(0, (int)Math.Floor(Math.Min(pa.y, pb.y) - reach)), ye = Math.Min(height - 1, (int)Math.Ceiling(Math.Max(pa.y, pb.y) + reach));
                    for (int y = ys; y <= ye; y++)
                    {
                        for (int x = xs; x <= xe; x++)
                        {
                            Vector2 p = new Vector2(x + 0.5f, y + 0.5f);
                            if (!InClip(p, s.ClipRect, width, height))
                            {
                                continue;
                            }
                            Vector2 rel = p - pa;
                            float t = Vector2.Dot(rel, dir);
                            if (t < 0f || t > len)
                            {
                                continue;
                            }
                            float dist = Mathf.Abs(rel.x * dir.y - rel.y * dir.x);
                            float c = UrdfOverlayStyle.EdgeCoverage(dist, halfW, feather);
                            if (c > cov[y * width + x])
                            {
                                cov[y * width + x] = c;
                                any = true;
                            }
                        }
                    }
                }
                if (!any)
                {
                    continue;
                }
                Color lineColor = UrdfOverlayStyle.LineColors[side];
                for (int i = 0; i < px.Length; i++)
                {
                    if (cov[i] > 0f)
                    {
                        px[i] = Over(px[i], lineColor, UrdfOverlayStyle.CenterlineAlpha * cov[i]);
                    }
                }
            }
        }
        foreach (JointMarker m in markers)
        {
            Vector2 c = new Vector2(m.Position.x * width, m.Position.y * height);
            float[] radii =
            {
                UrdfOverlayStyle.MarkerRingOuterRadiusUnits * unit, UrdfOverlayStyle.MarkerDiscRadiusUnits * unit, UrdfOverlayStyle.MarkerCoreRadiusUnits * unit,
            };
            Color[] colors = { UrdfOverlayStyle.MarkerRingColor, UrdfOverlayStyle.SideColor(m.Slot), UrdfOverlayStyle.MarkerCoreColor };
            for (int layer = 0; layer < 3; layer++)
            {
                float r = radii[layer] + feather;
                int xs = Math.Max(0, (int)Math.Floor(c.x - r)), xe = Math.Min(width - 1, (int)Math.Ceiling(c.x + r));
                int ys = Math.Max(0, (int)Math.Floor(c.y - r)), ye = Math.Min(height - 1, (int)Math.Ceiling(c.y + r));
                for (int y = ys; y <= ye; y++)
                {
                    for (int x = xs; x <= xe; x++)
                    {
                        Vector2 p = new Vector2(x + 0.5f, y + 0.5f);
                        if (!InClip(p, m.ClipRect, width, height))
                        {
                            continue;
                        }
                        float cov = UrdfOverlayStyle.EdgeCoverage((p - c).magnitude, radii[layer], feather);
                        if (cov > 0f)
                        {
                            px[y * width + x] = Over(px[y * width + x], colors[layer], colors[layer].a * cov);
                        }
                    }
                }
            }
        }
        Color32[] result = new Color32[px.Length];
        for (int i = 0; i < px.Length; i++)
        {
            result[i] = px[i];
        }
        return result;
    }

    private static bool InClip(Vector2 p, Vector4 clip, int width, int height)
    {
        return p.x >= clip.x * width && p.x <= clip.z * width && p.y >= clip.y * height && p.y <= clip.w * height;
    }

    /// <summary>Straight-alpha source-over of <paramref name="src"/> (rgb) with alpha <paramref name="a"/> onto <paramref name="dst"/>.</summary>
    private static Color Over(Color dst, Color src, float a)
    {
        float outA = a + dst.a * (1f - a);
        if (outA <= 1e-6f)
        {
            return Color.clear;
        }
        Color rgb = (src * a + dst * dst.a * (1f - a)) / outA;
        rgb.a = outA;
        return rgb;
    }

    /// <summary>
    /// "Zero internal seams" check: for every pixel whose (2 radius + 1)^2 neighborhood in the arm mask is fully covered by
    /// one side only (deep inside a side silhouette, far from any outline), the final overlay must be exactly the flat
    /// fill tint of that side. Returns the number of interior pixels that are not (seams, rims, joint lines, holes).
    /// </summary>
    public static int CountInteriorSeams(Color32[] mask, Color32[] overlay, int width, int height, int radius, out int interior)
    {
        interior = 0;
        int seams = 0;
        for (int side = 0; side < 2; side++)
        {
            Color fill = UrdfOverlayStyle.FillColors[side];
            int[] full = new int[mask.Length];
            for (int i = 0; i < mask.Length; i++)
            {
                byte own = side == 0 ? mask[i].r : mask[i].g, other = side == 0 ? mask[i].g : mask[i].r;
                full[i] = own == 255 && other == 0 ? 1 : 0;
            }
            int[] horizontal = BoxAll(full, width, height, radius, true);
            int[] eroded = BoxAll(horizontal, width, height, radius, false);
            for (int i = 0; i < mask.Length; i++)
            {
                if (eroded[i] == 0)
                {
                    continue;
                }
                interior++;
                Color32 o = overlay[i];
                bool ok = Math.Abs(o.a - fill.a * 255f) <= 3f && Math.Abs(o.r - fill.r * 255f) <= 6f && Math.Abs(o.g - fill.g * 255f) <= 6f &&
                          Math.Abs(o.b - fill.b * 255f) <= 6f;
                seams += ok ? 0 : 1;
            }
        }
        return seams;
    }

    /// <summary>1 where every value in the 1D window [-radius, radius] (row or column) is 1 (out-of-image counts as 0).</summary>
    private static int[] BoxAll(int[] src, int width, int height, int radius, bool horizontal)
    {
        int[] dst = new int[src.Length];
        int lines = horizontal ? height : width, len = horizontal ? width : height;
        int[] prefix = new int[len + 1];
        for (int l = 0; l < lines; l++)
        {
            for (int k = 0; k < len; k++)
            {
                prefix[k + 1] = prefix[k] + src[horizontal ? l * width + k : k * width + l];
            }
            for (int k = 0; k < len; k++)
            {
                int a = k - radius, b = k + radius;
                if (a < 0 || b >= len)
                {
                    continue;
                }
                dst[horizontal ? l * width + k : k * width + l] = prefix[b + 1] - prefix[a] == 2 * radius + 1 ? 1 : 0;
            }
        }
        return dst;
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
