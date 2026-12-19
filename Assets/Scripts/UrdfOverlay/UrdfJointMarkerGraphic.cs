using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using XRoboToolkit.UrdfOverlay;

/// <summary>
/// Non-interactive UI layer drawing the active arm / gripper joint markers on top of the 3D URDF shell:
/// solid #FFF500 disc with a white core and a dark outer ring. It is the last child of the calibration
/// overlay (same aspect-fit rect as VideoImage, drawn after the mesh RawImage), never a raycast target,
/// and every disc is clipped to its own view's uv_rect so SBS eyes never bleed into each other.
/// </summary>
[RequireComponent(typeof(CanvasRenderer))]
public sealed class UrdfJointMarkerGraphic : MaskableGraphic
{
    private readonly List<JointMarker> _markers = new List<JointMarker>();
    /// <summary>Marker radii are given in pixels of a video rect this wide (scaled with the displayed rect).</summary>
    public float ReferenceWidthPx = JointMarkerStyle.ReferenceWidthPx;

    public int MarkerCount => _markers.Count;
    public IReadOnlyList<JointMarker> Markers => _markers;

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
        _markers.Clear();
        if (markers != null)
        {
            _markers.AddRange(markers);
        }
        SetVerticesDirty();
    }

    public void ClearMarkers()
    {
        if (_markers.Count == 0)
        {
            return;
        }
        _markers.Clear();
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        Rect rect = rectTransform.rect;
        if (rect.width <= 0f || rect.height <= 0f || _markers.Count == 0)
        {
            return;
        }
        float pxScale = rect.width / Mathf.Max(1f, ReferenceWidthPx);
        for (int i = 0; i < _markers.Count; i++)
        {
            JointMarker m = _markers[i];
            Vector2 c = new Vector2(rect.xMin + m.Position.x * rect.width, rect.yMin + m.Position.y * rect.height);
            Rect clip = Rect.MinMaxRect(
                rect.xMin + Mathf.Clamp01(m.ClipRect.x) * rect.width,
                rect.yMin + Mathf.Clamp01(m.ClipRect.y) * rect.height,
                rect.xMin + Mathf.Clamp01(m.ClipRect.z) * rect.width,
                rect.yMin + Mathf.Clamp01(m.ClipRect.w) * rect.height);
            AddDisc(vh, c, JointMarkerStyle.OutlineRadiusPx * pxScale, clip, JointMarkerStyle.OutlineColor * color);
            AddDisc(vh, c, JointMarkerStyle.FillRadiusPx * pxScale, clip, JointMarkerStyle.FillColor * color);
            AddDisc(vh, c, JointMarkerStyle.CoreRadiusPx * pxScale, clip, JointMarkerStyle.CoreColor * color);
        }
    }

    /// <summary>Triangle-fan disc; vertices are clamped into <paramref name="clip"/> (convex, stays inside the view).</summary>
    private static void AddDisc(VertexHelper vh, Vector2 center, float radius, Rect clip, Color c)
    {
        if (radius <= 0f)
        {
            return;
        }
        int start = vh.currentVertCount;
        UIVertex vert = UIVertex.simpleVert;
        vert.color = c;
        vert.position = Clamp(center, clip);
        vh.AddVert(vert);
        int n = JointMarkerStyle.CircleSegments;
        for (int k = 0; k < n; k++)
        {
            float a = k * (2f * Mathf.PI / n);
            vert.position = Clamp(center + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius, clip);
            vh.AddVert(vert);
        }
        for (int k = 0; k < n; k++)
        {
            vh.AddTriangle(start, start + 1 + k, start + 1 + (k + 1) % n);
        }
    }

    private static Vector3 Clamp(Vector2 p, Rect clip)
    {
        return new Vector3(Mathf.Clamp(p.x, clip.xMin, clip.xMax), Mathf.Clamp(p.y, clip.yMin, clip.yMax), 0f);
    }
}
