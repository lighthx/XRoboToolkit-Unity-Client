using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using XRoboToolkit.UrdfOverlay;

/// <summary>
/// Non-interactive UI graphic that draws projected URDF skeleton lines, joint markers and
/// axis triads on top of the aspect-fit VideoImage. It mirrors the VideoImage RectTransform
/// every frame so normalized video coordinates map 1:1 onto displayed video pixels, never
/// intercepts raycasts (dragging/grabbing keeps working) and never draws outside the video rect.
/// </summary>
[RequireComponent(typeof(CanvasRenderer))]
public sealed class CalibrationOverlayGraphic : MaskableGraphic
{
    public RectTransform TrackedVideoRect;

    private readonly List<OverlayLine> _lines = new List<OverlayLine>();
    private readonly List<OverlayPoint> _points = new List<OverlayPoint>();
    /// <summary>UI units per video pixel scale reference (line widths are specified in texture pixels of an 800px wide window).</summary>
    public float ReferenceWidthPx = 800f;

    public int LineCount => _lines.Count;
    public int PointCount => _points.Count;
    public IReadOnlyList<OverlayLine> Lines => _lines;
    public IReadOnlyList<OverlayPoint> Points => _points;

    protected override void Awake()
    {
        base.Awake();
        raycastTarget = false;
        color = Color.white;
    }

    public override bool Raycast(Vector2 sp, Camera eventCamera)
    {
        return false;
    }

    public void SetFrame(OverlayFrame frame)
    {
        _lines.Clear();
        _points.Clear();
        if (frame != null)
        {
            _lines.AddRange(frame.Lines);
            _points.AddRange(frame.Points);
        }
        SetVerticesDirty();
    }

    public void ClearFrame()
    {
        if (_lines.Count == 0 && _points.Count == 0)
        {
            return;
        }
        _lines.Clear();
        _points.Clear();
        SetVerticesDirty();
    }

    /// <summary>Copies the tracked VideoImage layout so both rects are identical.</summary>
    public void SyncToTrackedRect()
    {
        if (TrackedVideoRect == null)
        {
            return;
        }
        RectTransform self = rectTransform;
        if (self.anchorMin != TrackedVideoRect.anchorMin) self.anchorMin = TrackedVideoRect.anchorMin;
        if (self.anchorMax != TrackedVideoRect.anchorMax) self.anchorMax = TrackedVideoRect.anchorMax;
        if (self.pivot != TrackedVideoRect.pivot) self.pivot = TrackedVideoRect.pivot;
        if (self.anchoredPosition != TrackedVideoRect.anchoredPosition) self.anchoredPosition = TrackedVideoRect.anchoredPosition;
        if (self.sizeDelta != TrackedVideoRect.sizeDelta) self.sizeDelta = TrackedVideoRect.sizeDelta;
    }

    private void LateUpdate()
    {
        SyncToTrackedRect();
    }

    /// <summary>Maps normalized video coordinates (bottom-left origin) to local UI coordinates.</summary>
    public static Vector2 NormalizedToLocal(Rect rect, Vector2 normalized)
    {
        return new Vector2(rect.xMin + normalized.x * rect.width, rect.yMin + normalized.y * rect.height);
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        Rect rect = rectTransform.rect;
        if (rect.width <= 0f || rect.height <= 0f)
        {
            return;
        }
        float pxScale = rect.width / Mathf.Max(1f, ReferenceWidthPx);

        for (int i = 0; i < _lines.Count; i++)
        {
            OverlayLine line = _lines[i];
            Vector2 a = NormalizedToLocal(rect, Clamp01(line.A));
            Vector2 b = NormalizedToLocal(rect, Clamp01(line.B));
            Vector2 d = b - a;
            float len = d.magnitude;
            if (len < 1e-4f)
            {
                continue;
            }
            Vector2 n = new Vector2(-d.y, d.x) / len * (line.WidthPx * pxScale * 0.5f);
            AddQuad(vh, a - n, a + n, b + n, b - n, line.Color * color);
        }

        for (int i = 0; i < _points.Count; i++)
        {
            OverlayPoint p = _points[i];
            Vector2 c = NormalizedToLocal(rect, Clamp01(p.Position));
            float h = p.SizePx * pxScale * 0.5f;
            // Clamp the marker inside the video rect so it never spills over chrome.
            float x0 = Mathf.Max(rect.xMin, c.x - h), x1 = Mathf.Min(rect.xMax, c.x + h);
            float y0 = Mathf.Max(rect.yMin, c.y - h), y1 = Mathf.Min(rect.yMax, c.y + h);
            if (x1 <= x0 || y1 <= y0)
            {
                continue;
            }
            AddQuad(vh, new Vector2(x0, y0), new Vector2(x0, y1), new Vector2(x1, y1), new Vector2(x1, y0), p.Color * color);
        }
    }

    private static Vector2 Clamp01(Vector2 v)
    {
        return new Vector2(Mathf.Clamp01(v.x), Mathf.Clamp01(v.y));
    }

    private static void AddQuad(VertexHelper vh, Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, Color c)
    {
        int start = vh.currentVertCount;
        UIVertex vert = UIVertex.simpleVert;
        vert.color = c;
        vert.position = p0;
        vh.AddVert(vert);
        vert.position = p1;
        vh.AddVert(vert);
        vert.position = p2;
        vh.AddVert(vert);
        vert.position = p3;
        vh.AddVert(vert);
        vh.AddTriangle(start, start + 1, start + 2);
        vh.AddTriangle(start + 2, start + 3, start);
    }
}
