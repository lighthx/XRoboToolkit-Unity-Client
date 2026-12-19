using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using XRoboToolkit.UrdfOverlay;

/// <summary>
/// Layer 3 of the URDF overlay (non-interactive UI vector layer above the silhouette RawImage):
///  - thin anti-aliased arm centerlines (left #22D3EE / right #F97316, ~1.6 units, alpha 0.85) along the active
///    arm + gripper joint chain (never torso / head);
///  - layered joint markers: sharp dark outer ring, saturated side-colored disc, fine white center dot.
/// Every edge is a feathered (linear alpha ramp) mesh edge, so lines and dots stay smooth without MSAA. Sizes are
/// in reference units of the 800 x 450 video rect (<see cref="UrdfOverlayStyle"/>), scaled with the displayed rect.
/// It is the last child of the calibration overlay (same aspect-fit rect as VideoImage), never a raycast target, and
/// every line / disc is clipped to its own view's uv_rect so SBS eyes never bleed into each other.
/// </summary>
[RequireComponent(typeof(CanvasRenderer))]
public sealed class UrdfJointMarkerGraphic : MaskableGraphic
{
    private readonly List<JointMarker> _markers = new List<JointMarker>();
    private readonly List<JointSegment> _segments = new List<JointSegment>();

    public int MarkerCount => _markers.Count;
    public int SegmentCount => _segments.Count;
    public IReadOnlyList<JointMarker> Markers => _markers;
    public IReadOnlyList<JointSegment> Segments => _segments;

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

    public void SetMarkers(List<JointMarker> markers)
    {
        SetMarkers(markers, null);
    }

    public void SetMarkers(List<JointMarker> markers, List<JointSegment> segments)
    {
        _markers.Clear();
        _segments.Clear();
        if (markers != null)
        {
            _markers.AddRange(markers);
        }
        if (segments != null)
        {
            _segments.AddRange(segments);
        }
        SetVerticesDirty();
    }

    public void ClearMarkers()
    {
        if (_markers.Count == 0 && _segments.Count == 0)
        {
            return;
        }
        _markers.Clear();
        _segments.Clear();
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        Rect rect = rectTransform.rect;
        if (rect.width <= 0f || rect.height <= 0f || (_markers.Count == 0 && _segments.Count == 0))
        {
            return;
        }
        float unit = UrdfOverlayStyle.UnitScale(rect.width, rect.height);
        float feather = UrdfOverlayStyle.FeatherUnits * unit;

        // Centerlines first (below the joint markers).
        float halfWidth = 0.5f * UrdfOverlayStyle.CenterlineWidthUnits * unit;
        for (int i = 0; i < _segments.Count; i++)
        {
            JointSegment s = _segments[i];
            Vector2 a = s.A, b = s.B;
            if (!UrdfJointMarkerSet.ClipSegment(ref a, ref b, s.ClipRect))
            {
                continue;
            }
            Rect clip = ClipRectOf(rect, s.ClipRect);
            Color c = UrdfOverlayStyle.SideColor(s.Slot);
            c.a = UrdfOverlayStyle.CenterlineAlpha;
            AddLine(vh, ToRect(rect, a), ToRect(rect, b), halfWidth, feather, clip, c * color);
        }

        for (int i = 0; i < _markers.Count; i++)
        {
            JointMarker m = _markers[i];
            Vector2 c = ToRect(rect, m.Position);
            Rect clip = ClipRectOf(rect, m.ClipRect);
            AddDisc(vh, c, UrdfOverlayStyle.MarkerRingOuterRadiusUnits * unit, feather, clip, UrdfOverlayStyle.MarkerRingColor * color);
            AddDisc(vh, c, UrdfOverlayStyle.MarkerDiscRadiusUnits * unit, feather, clip, UrdfOverlayStyle.SideColor(m.Slot) * color);
            AddDisc(vh, c, UrdfOverlayStyle.MarkerCoreRadiusUnits * unit, feather, clip, UrdfOverlayStyle.MarkerCoreColor * color);
        }
    }

    private static Vector2 ToRect(Rect rect, Vector2 normalized)
    {
        return new Vector2(rect.xMin + normalized.x * rect.width, rect.yMin + normalized.y * rect.height);
    }

    private static Rect ClipRectOf(Rect rect, Vector4 clip)
    {
        return Rect.MinMaxRect(
            rect.xMin + Mathf.Clamp01(clip.x) * rect.width,
            rect.yMin + Mathf.Clamp01(clip.y) * rect.height,
            rect.xMin + Mathf.Clamp01(clip.z) * rect.width,
            rect.yMin + Mathf.Clamp01(clip.w) * rect.height);
    }

    /// <summary>
    /// Feathered triangle-fan disc: opaque up to radius - feather / 2, linear alpha ramp to 0 at radius + feather / 2.
    /// Vertices are clamped into <paramref name="clip"/> (convex, stays inside the view).
    /// </summary>
    private static void AddDisc(VertexHelper vh, Vector2 center, float radius, float feather, Rect clip, Color c)
    {
        if (radius <= 0f)
        {
            return;
        }
        float inner = Mathf.Max(0f, radius - 0.5f * feather);
        float outer = radius + 0.5f * feather;
        Color edge = c;
        edge.a = 0f;
        int start = vh.currentVertCount;
        UIVertex vert = UIVertex.simpleVert;
        vert.color = c;
        vert.position = Clamp(center, clip);
        vh.AddVert(vert);
        int n = UrdfOverlayStyle.CircleSegments;
        for (int k = 0; k < n; k++)
        {
            float a = k * (2f * Mathf.PI / n);
            Vector2 dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
            vert.color = c;
            vert.position = Clamp(center + dir * inner, clip);
            vh.AddVert(vert);
            vert.color = edge;
            vert.position = Clamp(center + dir * outer, clip);
            vh.AddVert(vert);
        }
        for (int k = 0; k < n; k++)
        {
            int i0 = start + 1 + 2 * k, o0 = i0 + 1;
            int i1 = start + 1 + 2 * ((k + 1) % n), o1 = i1 + 1;
            vh.AddTriangle(start, i0, i1);
            vh.AddTriangle(i0, o0, o1);
            vh.AddTriangle(i0, o1, i1);
        }
    }

    /// <summary>Feathered butt-capped line quad (solid core, linear alpha ramp on both long edges), clamped into the view.</summary>
    private static void AddLine(VertexHelper vh, Vector2 a, Vector2 b, float halfWidth, float feather, Rect clip, Color c)
    {
        Vector2 d = b - a;
        float len = d.magnitude;
        if (len < 1e-4f)
        {
            return;
        }
        Vector2 n = new Vector2(-d.y, d.x) / len;
        float inner = Mathf.Max(0f, halfWidth - 0.5f * feather);
        float outer = halfWidth + 0.5f * feather;
        Color edge = c;
        edge.a = 0f;
        int start = vh.currentVertCount;
        UIVertex vert = UIVertex.simpleVert;
        for (int k = 0; k < 4; k++)
        {
            vert.color = k == 0 || k == 3 ? edge : c;
            float offset = k == 0 ? -outer : k == 1 ? -inner : k == 2 ? inner : outer;
            vert.position = Clamp(a + n * offset, clip);
            vh.AddVert(vert);
            vert.position = Clamp(b + n * offset, clip);
            vh.AddVert(vert);
        }
        for (int k = 0; k < 3; k++)
        {
            int a0 = start + 2 * k, b0 = a0 + 1, a1 = a0 + 2, b1 = a0 + 3;
            vh.AddTriangle(a0, b0, b1);
            vh.AddTriangle(a0, b1, a1);
        }
    }

    private static Vector3 Clamp(Vector2 p, Rect clip)
    {
        return new Vector3(Mathf.Clamp(p.x, clip.xMin, clip.xMax), Mathf.Clamp(p.y, clip.yMin, clip.yMax), 0f);
    }
}
