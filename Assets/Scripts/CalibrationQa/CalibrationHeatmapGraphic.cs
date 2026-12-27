using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace XRoboToolkit.CalibrationQa
{
    /// <summary>
    /// Non-interactive UI graphic drawing 5x5 live calibration coverage heatmaps.
    /// When mounted inside a floating camera's VideoViewport (sibling of VideoImage and
    /// CalibrationOverlay), it mirrors VideoImage's aspect-fit RectTransform 1:1 in LateUpdate,
    /// renders ultra-low-alpha fills + thin missing-cell borders so ChArUco corners stay
    /// unobstructed, skips vertex rebuilds whenever seq is unchanged, and disables itself
    /// (zero draw cost) when QA is hidden or idle.
    /// Also reusable inside the 2x2 Overview Card with CompactOverviewStyle = true.
    /// </summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class CalibrationHeatmapGraphic : MaskableGraphic
    {
        public struct HeatmapSlice
        {
            public Rect UvRect;
            public int Rows;
            public int Cols;
            public int[] Counts;
            public int TargetCount;
            public int ImageRotation;
            public string CellsCoordSpace;
            public string CellOrder;
        }

        // Calibration-grade video overlay palette:
        // - covered cells: ultra-low alpha (0.10-0.18) cyan/emerald tint
        // - missing cells: subtle warning tint (0.04-0.08) + crisp thin border
        public static readonly Color OverlayCoveredFill = new Color(0.16f, 0.86f, 0.68f, 0.14f);
        public static readonly Color OverlayPartialFill = new Color(0.22f, 0.76f, 0.96f, 0.11f);
        public static readonly Color OverlayMissingFill = new Color(0.98f, 0.42f, 0.28f, 0.06f);
        public static readonly Color OverlayCoveredBorder = new Color(0.20f, 0.88f, 0.72f, 0.30f);
        public static readonly Color OverlayPartialBorder = new Color(0.96f, 0.78f, 0.24f, 0.48f);
        public static readonly Color OverlayMissingBorder = new Color(0.98f, 0.52f, 0.26f, 0.56f);

        // High-contrast dark-backed palette for the compact 2x2 overview card mini-tiles.
        public static readonly Color OverviewCoveredFill = new Color(0.204f, 0.827f, 0.600f, 0.82f);
        public static readonly Color OverviewPartialFill = new Color(0.220f, 0.741f, 0.973f, 0.58f);
        public static readonly Color OverviewMissingFill = new Color(0.68f, 0.22f, 0.24f, 0.42f);
        public static readonly Color OverviewGridBorder = new Color(0.06f, 0.08f, 0.12f, 0.92f);

        public RectTransform TrackedVideoRect;
        public bool CompactOverviewStyle;
        public float ReferenceWidthPx = 800f;

        private readonly List<HeatmapSlice> _slices = new List<HeatmapSlice>(2);
        private long _appliedSeq = -1;
        private string _appliedSessionId = string.Empty;
        private bool _appliedVisible;

        public int SliceCount => _slices.Count;
        public long AppliedSeq => _appliedSeq;
        public int VertexRebuildCount { get; private set; }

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

        /// <summary>Copies the tracked VideoImage layout so both rects are 1:1 identical.</summary>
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

        /// <summary>
        /// Applies camera slices for a floating camera window. Skips SetVerticesDirty() when
        /// (sessionId, seq, visible) is unchanged. Disables the graphic and clears vertices when hidden.
        /// </summary>
        public bool ApplyCameras(
            long seq,
            string sessionId,
            bool visible,
            IReadOnlyList<QaCameraCoverage> cameras)
        {
            if (!visible || cameras == null || cameras.Count == 0)
            {
                return ClearAndHide();
            }

            string normalizedSession = sessionId ?? string.Empty;
            if (enabled &&
                _appliedVisible &&
                _appliedSeq == seq &&
                string.Equals(_appliedSessionId, normalizedSession, StringComparison.Ordinal) &&
                _slices.Count == cameras.Count)
            {
                return false;
            }

            _slices.Clear();
            for (int i = 0; i < cameras.Count; i++)
            {
                QaCameraCoverage cam = cameras[i];
                if (cam == null || cam.Rows <= 0 || cam.Cols <= 0)
                {
                    continue;
                }
                _slices.Add(BuildSlice(cam, cam.UvRect));
            }

            if (_slices.Count == 0)
            {
                return ClearAndHide();
            }

            _appliedSeq = seq;
            _appliedSessionId = normalizedSession;
            _appliedVisible = true;
            if (!enabled)
            {
                enabled = true;
            }
            SetVerticesDirty();
            VertexRebuildCount++;
            return true;
        }

        /// <summary>
        /// Applies a single camera coverage grid filling the entire mini-tile rect (uvRect = [0,0,1,1]).
        /// </summary>
        public bool ApplySingleCameraTile(long seq, string sessionId, QaCameraCoverage camera)
        {
            if (camera == null || camera.Rows <= 0 || camera.Cols <= 0)
            {
                return ClearAndHide();
            }

            string normalizedSession = sessionId ?? string.Empty;
            if (enabled &&
                _appliedVisible &&
                _appliedSeq == seq &&
                string.Equals(_appliedSessionId, normalizedSession, StringComparison.Ordinal) &&
                _slices.Count == 1)
            {
                return false;
            }

            _slices.Clear();
            _slices.Add(BuildSlice(camera, new Rect(0f, 0f, 1f, 1f)));
            _appliedSeq = seq;
            _appliedSessionId = normalizedSession;
            _appliedVisible = true;
            if (!enabled)
            {
                enabled = true;
            }
            SetVerticesDirty();
            VertexRebuildCount++;
            return true;
        }

        public bool ClearAndHide()
        {
            bool changed = _slices.Count > 0 || enabled || _appliedVisible;
            _slices.Clear();
            _appliedSeq = -1;
            _appliedSessionId = string.Empty;
            _appliedVisible = false;
            if (changed)
            {
                SetVerticesDirty();
                VertexRebuildCount++;
                enabled = false;
            }
            return changed;
        }

        private static HeatmapSlice BuildSlice(QaCameraCoverage cam, Rect uvRect)
        {
            int countLen = cam.Rows * cam.Cols;
            int[] counts = new int[countLen];
            if (cam.CoverageCells != null)
            {
                int copy = Mathf.Min(countLen, cam.CoverageCells.Length);
                Array.Copy(cam.CoverageCells, counts, copy);
            }
            return new HeatmapSlice
            {
                UvRect = uvRect,
                Rows = cam.Rows,
                Cols = cam.Cols,
                Counts = counts,
                TargetCount = Mathf.Max(1, cam.CellTargetCount),
                ImageRotation = cam.ImageRotation,
                CellsCoordSpace = cam.CellsCoordSpace ?? "stream",
                CellOrder = cam.CellOrder ?? "row_major_top_left",
            };
        }

        /// <summary>
        /// Pure coordinate mapping from (r, c) in row_major_top_left to local Unity UI Rect
        /// inside graphicRect using Unity bottom-left uv_rect = [rx, ry, rw, rh].
        /// If cells_coord_space != "stream" and image_rotation == 180, flips both row and col.
        /// </summary>
        public static Rect ComputeCellLocalRect(
            Rect graphicRect,
            Rect uvRect,
            int rows,
            int cols,
            int r,
            int c,
            string cellsCoordSpace,
            int imageRotation,
            string cellOrder = "row_major_top_left")
        {
            int safeRows = Mathf.Max(1, rows);
            int safeCols = Mathf.Max(1, cols);
            int dr = Mathf.Clamp(r, 0, safeRows - 1);
            int dc = Mathf.Clamp(c, 0, safeCols - 1);

            bool bottomLeftOrder = string.Equals(cellOrder, "row_major_bottom_left", StringComparison.OrdinalIgnoreCase);
            if (bottomLeftOrder)
            {
                dr = (safeRows - 1) - dr;
            }

            bool needs180Flip =
                !string.Equals(cellsCoordSpace, "stream", StringComparison.OrdinalIgnoreCase) &&
                imageRotation == 180;
            if (needs180Flip)
            {
                dr = (safeRows - 1) - dr;
                dc = (safeCols - 1) - dc;
            }

            float subX = graphicRect.xMin + uvRect.x * graphicRect.width;
            float subY = graphicRect.yMin + uvRect.y * graphicRect.height;
            float subW = uvRect.width * graphicRect.width;
            float subH = uvRect.height * graphicRect.height;

            float cellW = subW / safeCols;
            float cellH = subH / safeRows;

            float x0 = subX + dc * cellW;
            float y1 = subY + subH - dr * cellH;
            float y0 = y1 - cellH;
            return new Rect(x0, y0, cellW, cellH);
        }

        public static void SelectCellColors(
            int count,
            int targetCount,
            bool compactOverview,
            out Color fillColor,
            out Color borderColor)
        {
            int safeTarget = Mathf.Max(1, targetCount);
            if (compactOverview)
            {
                borderColor = OverviewGridBorder;
                if (count >= safeTarget)
                {
                    fillColor = OverviewCoveredFill;
                }
                else if (count > 0)
                {
                    fillColor = OverviewPartialFill;
                }
                else
                {
                    fillColor = OverviewMissingFill;
                }
                return;
            }

            if (count >= safeTarget)
            {
                fillColor = OverlayCoveredFill;
                borderColor = OverlayCoveredBorder;
            }
            else if (count > 0)
            {
                fillColor = OverlayPartialFill;
                borderColor = OverlayPartialBorder;
            }
            else
            {
                fillColor = OverlayMissingFill;
                borderColor = OverlayMissingBorder;
            }
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            PopulateMeshForRect(vh, rectTransform.rect);
        }

        /// <summary>Exposed for EditMode unit tests to inspect exact generated vertices.</summary>
        public void PopulateMeshForRect(VertexHelper vh, Rect rect)
        {
            vh.Clear();
            if (!enabled || _slices.Count == 0 || rect.width <= 0f || rect.height <= 0f)
            {
                return;
            }

            float pxScale = CompactOverviewStyle
                ? 1f
                : Mathf.Clamp(rect.width / Mathf.Max(1f, ReferenceWidthPx), 0.4f, 3f);

            for (int s = 0; s < _slices.Count; s++)
            {
                HeatmapSlice slice = _slices[s];
                int rows = slice.Rows;
                int cols = slice.Cols;
                if (rows <= 0 || cols <= 0 || slice.Counts == null)
                {
                    continue;
                }

                for (int r = 0; r < rows; r++)
                {
                    for (int c = 0; c < cols; c++)
                    {
                        int idx = r * cols + c;
                        int count = idx < slice.Counts.Length ? slice.Counts[idx] : 0;
                        Rect cell = ComputeCellLocalRect(
                            rect,
                            slice.UvRect,
                            rows,
                            cols,
                            r,
                            c,
                            slice.CellsCoordSpace,
                            slice.ImageRotation,
                            slice.CellOrder);

                        SelectCellColors(count, slice.TargetCount, CompactOverviewStyle, out Color fill, out Color border);
                        float borderPx = CompactOverviewStyle
                            ? 1.5f
                            : (count <= 0 ? 1.8f : 1.2f) * pxScale;
                        float inset = CompactOverviewStyle ? 0.5f : 0.75f * pxScale;

                        float x0 = cell.xMin + inset;
                        float y0 = cell.yMin + inset;
                        float x1 = cell.xMax - inset;
                        float y1 = cell.yMax - inset;
                        if (x1 <= x0 || y1 <= y0)
                        {
                            continue;
                        }

                        // Clamp thickness so inner quad stays valid even on very small tiles.
                        float maxT = Mathf.Min((x1 - x0) * 0.35f, (y1 - y0) * 0.35f);
                        float t = Mathf.Clamp(borderPx, 0.5f, Mathf.Max(0.5f, maxT));

                        // Interior fill quad (does not overlap border strips to avoid alpha double-blending).
                        float ix0 = x0 + t;
                        float iy0 = y0 + t;
                        float ix1 = x1 - t;
                        float iy1 = y1 - t;
                        if (ix1 > ix0 && iy1 > iy0 && fill.a > 0.001f)
                        {
                            AddAxisAlignedQuad(vh, ix0, iy0, ix1, iy1, fill * color);
                        }

                        // 4 sharp border strips (top, bottom, left, right).
                        if (border.a > 0.001f)
                        {
                            Color bc = border * color;
                            AddAxisAlignedQuad(vh, x0, y1 - t, x1, y1, bc);       // Top
                            AddAxisAlignedQuad(vh, x0, y0, x1, y0 + t, bc);       // Bottom
                            AddAxisAlignedQuad(vh, x0, y0 + t, x0 + t, y1 - t, bc); // Left
                            AddAxisAlignedQuad(vh, x1 - t, y0 + t, x1, y1 - t, bc); // Right
                        }
                    }
                }
            }
        }

        private static void AddAxisAlignedQuad(VertexHelper vh, float x0, float y0, float x1, float y1, Color c)
        {
            int start = vh.currentVertCount;
            UIVertex v = UIVertex.simpleVert;
            v.color = c;
            v.position = new Vector3(x0, y0, 0f);
            vh.AddVert(v);
            v.position = new Vector3(x0, y1, 0f);
            vh.AddVert(v);
            v.position = new Vector3(x1, y1, 0f);
            vh.AddVert(v);
            v.position = new Vector3(x1, y0, 0f);
            vh.AddVert(v);
            vh.AddTriangle(start, start + 1, start + 2);
            vh.AddTriangle(start + 2, start + 3, start);
        }
    }
}
