using System;
using System.Collections.Generic;
using UnityEngine;
using XRoboToolkit.UrdfOverlay;

namespace XRoboToolkit.CalibrationQa
{
    public enum QaCornerCluster
    {
        TopLeft = 0,
        TopRight = 1,
        BottomLeft = 2,
        BottomRight = 3,
    }

    /// <summary>
    /// Canonical 5x5 row-major top-left 3-cell corner clusters shared across
    /// StarBase Web, Calibration Web, and PICO live QA:
    ///   - Top-Left     (左上): (0, 1, 5)
    ///   - Top-Right    (右上): (3, 4, 9)
    ///   - Bottom-Left  (左下): (15, 20, 21)
    ///   - Bottom-Right (右下): (19, 23, 24)
    /// </summary>
    public static class QaCornerClusters
    {
        public const int TopLeftBit = 1 << 0;
        public const int TopRightBit = 1 << 1;
        public const int BottomLeftBit = 1 << 2;
        public const int BottomRightBit = 1 << 3;
        public const int AllCornersMask = TopLeftBit | TopRightBit | BottomLeftBit | BottomRightBit;

        public static readonly int[] TopLeftIndices = { 0, 1, 5 };
        public static readonly int[] TopRightIndices = { 3, 4, 9 };
        public static readonly int[] BottomLeftIndices = { 15, 20, 21 };
        public static readonly int[] BottomRightIndices = { 19, 23, 24 };

        public static readonly QaCornerCluster[] All =
        {
            QaCornerCluster.TopLeft,
            QaCornerCluster.TopRight,
            QaCornerCluster.BottomLeft,
            QaCornerCluster.BottomRight,
        };

        public static int ToBit(QaCornerCluster cluster)
        {
            return 1 << (int)cluster;
        }

        public static bool HasCorner(int mask, QaCornerCluster cluster)
        {
            return (mask & ToBit(cluster)) != 0;
        }

        public static int[] GetIndices(QaCornerCluster cluster)
        {
            switch (cluster)
            {
                case QaCornerCluster.TopLeft: return TopLeftIndices;
                case QaCornerCluster.TopRight: return TopRightIndices;
                case QaCornerCluster.BottomLeft: return BottomLeftIndices;
                case QaCornerCluster.BottomRight: return BottomRightIndices;
                default: return Array.Empty<int>();
            }
        }

        public static string ToCanonicalToken(QaCornerCluster cluster)
        {
            switch (cluster)
            {
                case QaCornerCluster.TopLeft: return "top_left";
                case QaCornerCluster.TopRight: return "top_right";
                case QaCornerCluster.BottomLeft: return "bottom_left";
                case QaCornerCluster.BottomRight: return "bottom_right";
                default: return string.Empty;
            }
        }

        public static string ToLabelZh(QaCornerCluster cluster)
        {
            switch (cluster)
            {
                case QaCornerCluster.TopLeft: return "左上";
                case QaCornerCluster.TopRight: return "右上";
                case QaCornerCluster.BottomLeft: return "左下";
                case QaCornerCluster.BottomRight: return "右下";
                default: return string.Empty;
            }
        }

        public static string ToShortLabelEn(QaCornerCluster cluster)
        {
            switch (cluster)
            {
                case QaCornerCluster.TopLeft: return "TL";
                case QaCornerCluster.TopRight: return "TR";
                case QaCornerCluster.BottomLeft: return "BL";
                case QaCornerCluster.BottomRight: return "BR";
                default: return string.Empty;
            }
        }

        public static bool TryClassifyCell(int rows, int cols, int r, int c, out QaCornerCluster cluster)
        {
            cluster = QaCornerCluster.TopLeft;
            if (rows != 5 || cols != 5 || r < 0 || r >= 5 || c < 0 || c >= 5)
            {
                return false;
            }

            int idx = r * 5 + c;
            switch (idx)
            {
                case 0:
                case 1:
                case 5:
                    cluster = QaCornerCluster.TopLeft;
                    return true;
                case 3:
                case 4:
                case 9:
                    cluster = QaCornerCluster.TopRight;
                    return true;
                case 15:
                case 20:
                case 21:
                    cluster = QaCornerCluster.BottomLeft;
                    return true;
                case 19:
                case 23:
                case 24:
                    cluster = QaCornerCluster.BottomRight;
                    return true;
                default:
                    return false;
            }
        }

        public static bool TryParseToken(string raw, out QaCornerCluster cluster)
        {
            cluster = QaCornerCluster.TopLeft;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string trimmed = raw.Trim();
            if (trimmed.Contains("左上"))
            {
                cluster = QaCornerCluster.TopLeft;
                return true;
            }
            if (trimmed.Contains("右上"))
            {
                cluster = QaCornerCluster.TopRight;
                return true;
            }
            if (trimmed.Contains("左下"))
            {
                cluster = QaCornerCluster.BottomLeft;
                return true;
            }
            if (trimmed.Contains("右下"))
            {
                cluster = QaCornerCluster.BottomRight;
                return true;
            }

            string norm = trimmed.ToLowerInvariant().Replace("-", "_").Replace(" ", "_");
            switch (norm)
            {
                case "top_left":
                case "topleft":
                case "tl":
                case "upper_left":
                case "upperleft":
                case "ul":
                case "left_top":
                case "lefttop":
                case "lt":
                case "nw":
                    cluster = QaCornerCluster.TopLeft;
                    return true;
                case "top_right":
                case "topright":
                case "tr":
                case "upper_right":
                case "upperright":
                case "ur":
                case "right_top":
                case "righttop":
                case "rt":
                case "ne":
                    cluster = QaCornerCluster.TopRight;
                    return true;
                case "bottom_left":
                case "bottomleft":
                case "bl":
                case "lower_left":
                case "lowerleft":
                case "ll":
                case "left_bottom":
                case "leftbottom":
                case "lb":
                case "sw":
                    cluster = QaCornerCluster.BottomLeft;
                    return true;
                case "bottom_right":
                case "bottomright":
                case "br":
                case "lower_right":
                case "lowerright":
                case "lr":
                case "right_bottom":
                case "rightbottom":
                case "rb":
                case "se":
                    cluster = QaCornerCluster.BottomRight;
                    return true;
                default:
                    return false;
            }
        }

        public static bool TryClassifyIndexSet(IReadOnlyList<int> indices, out QaCornerCluster cluster)
        {
            cluster = QaCornerCluster.TopLeft;
            if (indices == null || indices.Count == 0)
            {
                return false;
            }

            int tl = 0, tr = 0, bl = 0, br = 0;
            for (int i = 0; i < indices.Count; i++)
            {
                int idx = indices[i];
                if (idx == 0 || idx == 1 || idx == 5) tl++;
                else if (idx == 3 || idx == 4 || idx == 9) tr++;
                else if (idx == 15 || idx == 20 || idx == 21) bl++;
                else if (idx == 19 || idx == 23 || idx == 24) br++;
            }

            if (tl > 0 && tr == 0 && bl == 0 && br == 0) { cluster = QaCornerCluster.TopLeft; return true; }
            if (tr > 0 && tl == 0 && bl == 0 && br == 0) { cluster = QaCornerCluster.TopRight; return true; }
            if (bl > 0 && tl == 0 && tr == 0 && br == 0) { cluster = QaCornerCluster.BottomLeft; return true; }
            if (br > 0 && tl == 0 && tr == 0 && bl == 0) { cluster = QaCornerCluster.BottomRight; return true; }
            return false;
        }

        /// <summary>
        /// Computes missing 3-cell corner clusters directly from a 5x5 row-major coverage grid.
        /// Each cluster requires at least one cell with count &gt;= cellTargetCount.
        /// Fails closed (returns AllCornersMask) when the grid is missing or malformed.
        /// </summary>
        public static int ComputeMissingMaskFromGrid(int[] cells, int rows, int cols, int cellTargetCount)
        {
            if (rows != 5 || cols != 5 || cells == null || cells.Length < 25)
            {
                return AllCornersMask;
            }

            int target = Mathf.Max(1, cellTargetCount);
            int mask = 0;
            for (int i = 0; i < All.Length; i++)
            {
                QaCornerCluster cluster = All[i];
                int[] indices = GetIndices(cluster);
                bool covered = false;
                for (int j = 0; j < indices.Length; j++)
                {
                    if (cells[indices[j]] >= target)
                    {
                        covered = true;
                        break;
                    }
                }
                if (!covered)
                {
                    mask |= ToBit(cluster);
                }
            }
            return mask;
        }

        public static int CountMissing(int mask)
        {
            int count = 0;
            for (int i = 0; i < All.Length; i++)
            {
                if (HasCorner(mask, All[i]))
                {
                    count++;
                }
            }
            return count;
        }

        public static int CountCovered(int mask)
        {
            return 4 - CountMissing(mask);
        }

        public static string FormatMissingListZh(int mask)
        {
            if (mask == 0)
            {
                return string.Empty;
            }
            List<string> parts = new List<string>(4);
            for (int i = 0; i < All.Length; i++)
            {
                if (HasCorner(mask, All[i]))
                {
                    parts.Add(ToLabelZh(All[i]));
                }
            }
            return string.Join("/", parts);
        }

        public static string FormatMissingListEn(int mask)
        {
            if (mask == 0)
            {
                return string.Empty;
            }
            List<string> parts = new List<string>(4);
            for (int i = 0; i < All.Length; i++)
            {
                if (HasCorner(mask, All[i]))
                {
                    parts.Add(ToShortLabelEn(All[i]));
                }
            }
            return string.Join("/", parts);
        }

        public static List<string> MaskToCanonicalTokens(int mask)
        {
            List<string> tokens = new List<string>(4);
            for (int i = 0; i < All.Length; i++)
            {
                if (HasCorner(mask, All[i]))
                {
                    tokens.Add(ToCanonicalToken(All[i]));
                }
            }
            return tokens;
        }
    }

    public sealed class QaStereoOverlap
    {
        public int ValidPairs;
        public int TargetPairs;
        public bool Ready;
    }

    public sealed class QaSampleProgress
    {
        public int Samples;
        public int Target;
        public bool Ready;
    }

    public sealed class QaHandeyeSummary
    {
        public QaSampleProgress Left = new QaSampleProgress();
        public QaSampleProgress Right = new QaSampleProgress();
    }

    public sealed class QaCameraCoverage
    {
        public string CameraId = string.Empty;
        public string DistortionModel = string.Empty;
        public string LabelZh = string.Empty;
        public string LabelEn = string.Empty;
        public string VideoChannel = string.Empty;
        public int StreamPort;
        public string ViewEye = "mono";
        public Rect UvRect = new Rect(0f, 0f, 1f, 1f);
        public int ImageRotation;
        public string CellsCoordSpace = "stream";
        public string CellOrder = "row_major_top_left";
        public int Rows = 5;
        public int Cols = 5;
        public int[] CoverageCells = Array.Empty<int>();
        public int CellTargetCount = 2;
        public float CoverageRatio;
        public float ReadyCoverage = CalibrationQaSummary.DefaultPinholeReadyCoverage;
        public float ReadyThreshold
        {
            get => ReadyCoverage;
            set => ReadyCoverage = value;
        }
        public string Status = string.Empty;
        public bool HasServerCornersOk;
        public bool ServerCornersOk;
        public bool HasServerMissingCorners;
        public List<string> MissingCorners = new List<string>();
        public int MissingCornerMask;
        public List<string> MissingRegionsZh = new List<string>();
        public string AdviceZh = string.Empty;
        public string AdviceEn = string.Empty;
        public string AdviceCode = string.Empty;

        public int CoveredCellCount
        {
            get
            {
                int target = Mathf.Max(1, CellTargetCount);
                int count = 0;
                if (CoverageCells != null)
                {
                    for (int i = 0; i < CoverageCells.Length; i++)
                    {
                        if (CoverageCells[i] >= target)
                        {
                            count++;
                        }
                    }
                }
                return count;
            }
        }

        public bool HasCoverageMet => CoverageRatio + 1e-5f >= ReadyCoverage;

        public bool CornersOk =>
            (!HasServerCornersOk || ServerCornersOk) &&
            MissingCornerMask == 0 &&
            (MissingCorners == null || MissingCorners.Count == 0);

        public int MissingCornerCount
        {
            get
            {
                int maskCount = QaCornerClusters.CountMissing(MissingCornerMask);
                if (maskCount > 0)
                {
                    return maskCount;
                }
                if (!CornersOk)
                {
                    return Mathf.Clamp(MissingCorners != null && MissingCorners.Count > 0 ? MissingCorners.Count : 1, 1, 4);
                }
                return 0;
            }
        }

        public int CoveredCornerCount => Mathf.Clamp(4 - MissingCornerCount, 0, 4);

        /// <summary>
        /// Unified strict hard gate for a single camera:
        ///   1) status == "ready" (never accepts "passed"/"ok"/empty or coverage-only relaxation)
        ///   2) coverage_ratio &gt;= ready_coverage
        ///   3) 4/4 three-cell corner clusters satisfied (corners_ok == true and missing_corners empty)
        /// </summary>
        public bool IsReady =>
            string.Equals(Status, "ready", StringComparison.OrdinalIgnoreCase) &&
            HasCoverageMet &&
            CornersOk;
    }

    public sealed class QaTargetCoverage
    {
        public string TargetId = string.Empty;
        public string Kind = string.Empty;
        public string DistortionModel = string.Empty;
        public string LabelZh = string.Empty;
        public string LabelEn = string.Empty;
        public string Status = string.Empty;
        public bool Ready;
        public float Progress;
        public float CoverageRatio;
        public float ReadyCoverage;
        public float ReadyThreshold
        {
            get => ReadyCoverage;
            set => ReadyCoverage = value;
        }
        public float LeftCoverageRatio;
        public float RightCoverageRatio;
        public float LeftReadyCoverage = CalibrationQaSummary.DefaultStereoLeftReadyCoverage;
        public float RightReadyCoverage = CalibrationQaSummary.DefaultStereoRightReadyCoverage;
        public bool HasLeftCoverageData;
        public bool HasRightCoverageData;
        public bool HasServerCornersOk;
        public bool ServerCornersOk;
        public bool HasServerMissingCorners;
        public List<string> MissingCorners = new List<string>();
        public int MissingCornerMask;
        public int Samples;
        public int TargetSamples;
        public int Rows = 5;
        public int Cols = 5;
        public int CellTargetCount = 2;
        public int[] CoverageCells = Array.Empty<int>();
        public int[] LeftCoverageCells = Array.Empty<int>();
        public int[] RightCoverageCells = Array.Empty<int>();
        public string AdviceZh = string.Empty;
        public string AdviceEn = string.Empty;

        public bool IsStereoDualGrid =>
            string.Equals(Kind, "stereo", StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrEmpty(TargetId) && TargetId.StartsWith("stereo:", StringComparison.OrdinalIgnoreCase)) ||
            (LeftCoverageCells != null && LeftCoverageCells.Length > 0) ||
            (RightCoverageCells != null && RightCoverageCells.Length > 0);

        public bool IsSingleCameraTarget =>
            string.Equals(Kind, "intrinsic", StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrEmpty(TargetId) && TargetId.StartsWith("intrinsic:", StringComparison.OrdinalIgnoreCase));

        public bool CornersOk =>
            (!HasServerCornersOk || ServerCornersOk) &&
            MissingCornerMask == 0 &&
            (MissingCorners == null || MissingCorners.Count == 0);

        public bool IsReady
        {
            get
            {
                bool statusOk = !string.IsNullOrEmpty(Status)
                    ? string.Equals(Status, "ready", StringComparison.OrdinalIgnoreCase)
                    : Ready;
                if (!statusOk)
                {
                    return false;
                }
                if (!CornersOk)
                {
                    return false;
                }
                if (IsStereoDualGrid)
                {
                    if (HasLeftCoverageData && LeftCoverageRatio + 1e-5f < LeftReadyCoverage)
                    {
                        return false;
                    }
                    if (HasRightCoverageData && RightCoverageRatio + 1e-5f < RightReadyCoverage)
                    {
                        return false;
                    }
                    if (TargetSamples > 0 && Samples < TargetSamples)
                    {
                        return false;
                    }
                    return true;
                }
                if (IsSingleCameraTarget)
                {
                    return CoverageRatio + 1e-5f >= ReadyCoverage;
                }
                if (ReadyCoverage > 0f && CoverageCells != null && CoverageCells.Length > 0)
                {
                    if (CoverageRatio + 1e-5f < ReadyCoverage)
                    {
                        return false;
                    }
                }
                if (TargetSamples > 0 && Samples < TargetSamples)
                {
                    return false;
                }
                return true;
            }
        }
    }

    /// <summary>
    /// Parsed payload for the unified calib_live_qa_v1 HTTP contract
    /// (GET http://&lt;robot-ip&gt;:27431/api/qa-summary).
    /// </summary>
    public sealed class CalibrationQaSummary
    {
        public const int SupportedSchemaVersion = 1;
        public const int DefaultStaleAfterMs = 6000;

        // Unified fallback thresholds across StarBase Web, Calibration Web, and PICO
        // (NEVER fall back to the legacy 0.52 monocular threshold).
        public const float DefaultFisheyeReadyCoverage = 0.72f;
        public const float DefaultPinholeReadyCoverage = 0.64f;
        public const float DefaultStereoLeftReadyCoverage = 0.52f;
        public const float DefaultStereoRightReadyCoverage = 0.48f;

        public int SchemaVersion;
        public bool Active;
        public string State = "idle";
        public string Stage = "idle";
        public string SessionId = string.Empty;
        public long Seq;
        public long UpdatedAtMs;
        public int StaleAfterMs = DefaultStaleAfterMs;
        public bool HasAllReady;
        public bool AllReady;
        public bool ReadyToFinalize;
        public int KeptSegmentsCount;
        public int PendingTasks;
        public float OverallProgress;
        public string SummaryAdviceZh = string.Empty;
        public string SummaryAdviceEn = string.Empty;

        public QaStereoOverlap StereoOverlap = new QaStereoOverlap();
        public QaHandeyeSummary Handeye = new QaHandeyeSummary();
        public QaSampleProgress Fk = new QaSampleProgress();

        public List<QaCameraCoverage> Cameras = new List<QaCameraCoverage>();
        public List<QaTargetCoverage> Targets = new List<QaTargetCoverage>();

        public bool IsTerminalState =>
            string.Equals(State, "succeeded", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(State, "failed", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(State, "aborted", StringComparison.OrdinalIgnoreCase);

        public bool IsActiveState =>
            Active &&
            !IsTerminalState &&
            !string.Equals(State, "idle", StringComparison.OrdinalIgnoreCase);

        public float StaleAfterSeconds => Mathf.Max(1.0f, (StaleAfterMs > 0 ? StaleAfterMs : DefaultStaleAfterMs) / 1000f);

        public int ReadyCameraCount
        {
            get
            {
                int count = 0;
                if (Cameras != null)
                {
                    for (int i = 0; i < Cameras.Count; i++)
                    {
                        if (Cameras[i] != null && Cameras[i].IsReady)
                        {
                            count++;
                        }
                    }
                }
                return count;
            }
        }

        public bool HasAnyUnreadyCamera
        {
            get
            {
                if (Cameras == null || Cameras.Count == 0)
                {
                    return false;
                }
                for (int i = 0; i < Cameras.Count; i++)
                {
                    if (Cameras[i] != null && !Cameras[i].IsReady)
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        /// <summary>
        /// Unified top-level readiness hard gate:
        ///   - Prioritizes server top-level all_ready; falls back to ready_to_finalize when all_ready is omitted.
        ///   - NEVER relaxes: every camera, target, stereo/handeye/fk gate must also be ready.
        /// </summary>
        public bool IsAllReady
        {
            get
            {
                bool serverTopReady = HasAllReady ? AllReady : ReadyToFinalize;
                if (!serverTopReady)
                {
                    return false;
                }

                if (Cameras != null)
                {
                    for (int i = 0; i < Cameras.Count; i++)
                    {
                        if (Cameras[i] != null && !Cameras[i].IsReady)
                        {
                            return false;
                        }
                    }
                }

                if (Targets != null)
                {
                    for (int i = 0; i < Targets.Count; i++)
                    {
                        if (Targets[i] != null && !Targets[i].IsReady)
                        {
                            return false;
                        }
                    }
                }

                if (StereoOverlap != null && StereoOverlap.TargetPairs > 0 && !StereoOverlap.Ready)
                {
                    return false;
                }
                if (Handeye != null)
                {
                    if (Handeye.Left != null && Handeye.Left.Target > 0 && !Handeye.Left.Ready)
                    {
                        return false;
                    }
                    if (Handeye.Right != null && Handeye.Right.Target > 0 && !Handeye.Right.Ready)
                    {
                        return false;
                    }
                }
                if (Fk != null && Fk.Target > 0 && !Fk.Ready)
                {
                    return false;
                }

                return true;
            }
        }

        public QaCameraCoverage FindMostLaggingCamera()
        {
            if (Cameras == null || Cameras.Count == 0)
            {
                return null;
            }

            QaCameraCoverage worst = null;
            float worstScore = float.PositiveInfinity;
            for (int i = 0; i < Cameras.Count; i++)
            {
                QaCameraCoverage cam = Cameras[i];
                if (cam == null || cam.IsReady)
                {
                    continue;
                }
                float denom = Mathf.Max(0.01f, cam.ReadyCoverage);
                float ratioNorm = Mathf.Clamp01(cam.CoverageRatio / denom);
                float cornerPenalty = cam.MissingCornerCount * 0.25f;
                float score = ratioNorm - cornerPenalty;
                if (worst == null || score < worstScore)
                {
                    worst = cam;
                    worstScore = score;
                }
            }
            return worst;
        }

        public static bool IsFisheyeCamera(string cameraOrTargetId, string distortionModel)
        {
            if (!string.IsNullOrWhiteSpace(distortionModel))
            {
                string dm = distortionModel.Trim().ToLowerInvariant();
                if (dm.Contains("equidistant") || dm.Contains("fisheye") || dm.Contains("kannala"))
                {
                    return true;
                }
                if (dm.Contains("pinhole") || dm.Contains("radtan") || dm.Contains("plumb_bob"))
                {
                    return false;
                }
            }

            if (!string.IsNullOrWhiteSpace(cameraOrTargetId))
            {
                string id = cameraOrTargetId.Trim().ToLowerInvariant();
                if (id.Contains("wrist") || id.Contains("fisheye"))
                {
                    return true;
                }
            }

            return false;
        }

        public static float ResolveDefaultCameraReadyCoverage(string cameraOrTargetId, string distortionModel)
        {
            return IsFisheyeCamera(cameraOrTargetId, distortionModel)
                ? DefaultFisheyeReadyCoverage
                : DefaultPinholeReadyCoverage;
        }

        public void FindCamerasForPort(int port, List<QaCameraCoverage> results)
        {
            if (results == null)
            {
                return;
            }
            results.Clear();
            if (port <= 0 || Cameras == null)
            {
                return;
            }
            for (int i = 0; i < Cameras.Count; i++)
            {
                QaCameraCoverage cam = Cameras[i];
                if (cam != null && cam.StreamPort == port)
                {
                    results.Add(cam);
                }
            }
        }

        public QaCameraCoverage FindCameraById(string cameraId)
        {
            if (string.IsNullOrEmpty(cameraId) || Cameras == null)
            {
                return null;
            }
            for (int i = 0; i < Cameras.Count; i++)
            {
                QaCameraCoverage cam = Cameras[i];
                if (cam != null && string.Equals(cam.CameraId, cameraId, StringComparison.OrdinalIgnoreCase))
                {
                    return cam;
                }
            }
            return null;
        }

        public QaTargetCoverage FindTargetById(string targetId)
        {
            if (string.IsNullOrEmpty(targetId) || Targets == null)
            {
                return null;
            }
            for (int i = 0; i < Targets.Count; i++)
            {
                QaTargetCoverage target = Targets[i];
                if (target != null && string.Equals(target.TargetId, targetId, StringComparison.OrdinalIgnoreCase))
                {
                    return target;
                }
            }
            return null;
        }

        public static bool TryParse(string json, out CalibrationQaSummary summary, out string error)
        {
            summary = null;
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "empty JSON payload";
                return false;
            }

            try
            {
                Dictionary<string, object> root = OverlayJson.AsObject(OverlayJson.Parse(json));
                if (root == null)
                {
                    error = "root JSON is not an object";
                    return false;
                }

                int schemaVersion = (int)OverlayJson.GetLong(root, "schema_version", -1);
                if (schemaVersion != SupportedSchemaVersion)
                {
                    error = $"unsupported schema_version: {schemaVersion}";
                    return false;
                }

                bool hasAllReady = TryGetBool(root, "all_ready", out bool allReady);
                bool readyToFinalize = OverlayJson.GetBool(root, "ready_to_finalize", false);

                string summaryAdviceZh = OverlayJson.GetString(root, "summary_advice_zh", string.Empty);
                if (string.IsNullOrWhiteSpace(summaryAdviceZh))
                {
                    summaryAdviceZh = OverlayJson.GetString(root, "advice_zh", string.Empty);
                }
                string summaryAdviceEn = OverlayJson.GetString(root, "summary_advice_en", string.Empty);
                if (string.IsNullOrWhiteSpace(summaryAdviceEn))
                {
                    summaryAdviceEn = OverlayJson.GetString(root, "advice_en", string.Empty);
                }

                CalibrationQaSummary parsed = new CalibrationQaSummary
                {
                    SchemaVersion = schemaVersion,
                    Active = OverlayJson.GetBool(root, "active", false),
                    State = NormalizeToken(OverlayJson.GetString(root, "state", "idle"), "idle"),
                    Stage = NormalizeToken(OverlayJson.GetString(root, "stage", "idle"), "idle"),
                    SessionId = OverlayJson.GetString(root, "session_id", string.Empty).Trim(),
                    Seq = OverlayJson.GetLong(root, "seq", 0),
                    UpdatedAtMs = OverlayJson.GetLong(root, "updated_at_ms", 0),
                    StaleAfterMs = (int)OverlayJson.GetLong(root, "stale_after_ms", DefaultStaleAfterMs),
                    HasAllReady = hasAllReady,
                    AllReady = hasAllReady ? allReady : readyToFinalize,
                    ReadyToFinalize = readyToFinalize,
                    KeptSegmentsCount = (int)OverlayJson.GetLong(root, "kept_segments_count", 0),
                    PendingTasks = (int)OverlayJson.GetLong(root, "pending_tasks", 0),
                    OverallProgress = Mathf.Clamp01((float)OverlayJson.GetDouble(root, "overall_progress", 0.0)),
                    SummaryAdviceZh = summaryAdviceZh,
                    SummaryAdviceEn = summaryAdviceEn,
                };

                if (parsed.StaleAfterMs <= 0)
                {
                    parsed.StaleAfterMs = DefaultStaleAfterMs;
                }

                Dictionary<string, object> stereoObj = GetObject(root, "stereo_overlap");
                if (stereoObj != null)
                {
                    parsed.StereoOverlap = new QaStereoOverlap
                    {
                        ValidPairs = (int)OverlayJson.GetLong(stereoObj, "valid_pairs", 0),
                        TargetPairs = (int)OverlayJson.GetLong(stereoObj, "target_pairs", 0),
                        Ready = OverlayJson.GetBool(stereoObj, "ready", false),
                    };
                }

                Dictionary<string, object> handeyeObj = GetObject(root, "handeye");
                if (handeyeObj != null)
                {
                    parsed.Handeye = new QaHandeyeSummary
                    {
                        Left = ParseSampleProgress(GetObject(handeyeObj, "left")),
                        Right = ParseSampleProgress(GetObject(handeyeObj, "right")),
                    };
                }

                Dictionary<string, object> fkObj = GetObject(root, "fk");
                if (fkObj != null)
                {
                    parsed.Fk = ParseSampleProgress(fkObj);
                }

                List<object> camerasArr = OverlayJson.GetArray(root, "cameras");
                if (camerasArr != null)
                {
                    for (int i = 0; i < camerasArr.Count; i++)
                    {
                        Dictionary<string, object> camObj = OverlayJson.AsObject(camerasArr[i]);
                        if (camObj == null)
                        {
                            continue;
                        }
                        parsed.Cameras.Add(ParseCamera(camObj));
                    }
                }

                List<object> targetsArr = OverlayJson.GetArray(root, "targets");
                if (targetsArr != null)
                {
                    for (int i = 0; i < targetsArr.Count; i++)
                    {
                        Dictionary<string, object> targetObj = OverlayJson.AsObject(targetsArr[i]);
                        if (targetObj == null)
                        {
                            continue;
                        }
                        parsed.Targets.Add(ParseTarget(targetObj));
                    }
                }

                summary = parsed;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static QaSampleProgress ParseSampleProgress(Dictionary<string, object> obj)
        {
            if (obj == null)
            {
                return new QaSampleProgress();
            }
            return new QaSampleProgress
            {
                Samples = (int)OverlayJson.GetLong(obj, "samples", 0),
                Target = (int)OverlayJson.GetLong(obj, "target", 0),
                Ready = OverlayJson.GetBool(obj, "ready", false),
            };
        }

        private static QaCameraCoverage ParseCamera(Dictionary<string, object> obj)
        {
            string cameraId = OverlayJson.GetString(obj, "camera_id", string.Empty).Trim();
            string distortionModel = NormalizeToken(OverlayJson.GetString(obj, "distortion_model", string.Empty), string.Empty);
            int rows = Mathf.Clamp((int)OverlayJson.GetLong(obj, "rows", 5), 1, 32);
            int cols = Mathf.Clamp((int)OverlayJson.GetLong(obj, "cols", 5), 1, 32);
            int cellTarget = Mathf.Max(1, (int)OverlayJson.GetLong(obj, "cell_target_count", 2));
            int[] cells = ParseIntGrid(obj, "coverage_cells", rows * cols);

            float defaultReadyCoverage = ResolveDefaultCameraReadyCoverage(cameraId, distortionModel);
            float readyCoverage = defaultReadyCoverage;
            if (TryGetDouble(obj, "ready_coverage", out double rc))
            {
                readyCoverage = Mathf.Clamp01((float)rc);
            }
            else if (TryGetDouble(obj, "ready_threshold", out double rt))
            {
                readyCoverage = Mathf.Clamp01((float)rt);
            }

            float coverageRatio;
            if (TryGetDouble(obj, "coverage_ratio", out double cr))
            {
                coverageRatio = Mathf.Clamp01((float)cr);
            }
            else
            {
                coverageRatio = ComputeCoverageRatio(cells, cellTarget);
            }

            bool hasServerCornersOk = TryGetBool(obj, "corners_ok", out bool serverCornersOk);
            bool hasServerMissingCorners = TryParseMissingCorners(
                obj,
                "missing_corners",
                out List<string> missingCorners,
                out int missingCornerMask);

            // Local 4/4 three-cell corner cluster fallback whenever missing_corners is omitted,
            // or when server explicitly reports corners_ok=false without specifying which corners.
            if (!hasServerMissingCorners)
            {
                missingCornerMask = QaCornerClusters.ComputeMissingMaskFromGrid(cells, rows, cols, cellTarget);
                missingCorners = QaCornerClusters.MaskToCanonicalTokens(missingCornerMask);
            }
            else if (hasServerCornersOk && !serverCornersOk && missingCornerMask == 0 && missingCorners.Count == 0)
            {
                int localMask = QaCornerClusters.ComputeMissingMaskFromGrid(cells, rows, cols, cellTarget);
                if (localMask != 0)
                {
                    missingCornerMask = localMask;
                    missingCorners = QaCornerClusters.MaskToCanonicalTokens(localMask);
                }
            }

            return new QaCameraCoverage
            {
                CameraId = cameraId,
                DistortionModel = distortionModel,
                LabelZh = OverlayJson.GetString(obj, "label_zh", string.Empty),
                LabelEn = OverlayJson.GetString(obj, "label_en", string.Empty),
                VideoChannel = OverlayJson.GetString(obj, "video_channel", string.Empty),
                StreamPort = (int)OverlayJson.GetLong(obj, "stream_port", 0),
                ViewEye = NormalizeToken(OverlayJson.GetString(obj, "view_eye", "mono"), "mono"),
                UvRect = ParseUvRect(obj, "uv_rect"),
                ImageRotation = NormalizeRotation((int)OverlayJson.GetLong(obj, "image_rotation", 0)),
                CellsCoordSpace = NormalizeToken(OverlayJson.GetString(obj, "cells_coord_space", "stream"), "stream"),
                CellOrder = NormalizeToken(OverlayJson.GetString(obj, "cell_order", "row_major_top_left"), "row_major_top_left"),
                Rows = rows,
                Cols = cols,
                CoverageCells = cells,
                CellTargetCount = cellTarget,
                CoverageRatio = coverageRatio,
                ReadyCoverage = readyCoverage,
                Status = NormalizeToken(OverlayJson.GetString(obj, "status", string.Empty), string.Empty),
                HasServerCornersOk = hasServerCornersOk,
                ServerCornersOk = serverCornersOk,
                HasServerMissingCorners = hasServerMissingCorners,
                MissingCorners = missingCorners,
                MissingCornerMask = missingCornerMask,
                MissingRegionsZh = ParseStringListOrSingle(obj, "missing_regions_zh"),
                AdviceZh = OverlayJson.GetString(obj, "advice_zh", string.Empty),
                AdviceEn = OverlayJson.GetString(obj, "advice_en", string.Empty),
                AdviceCode = OverlayJson.GetString(obj, "advice_code", string.Empty),
            };
        }

        private static QaTargetCoverage ParseTarget(Dictionary<string, object> obj)
        {
            string targetId = OverlayJson.GetString(obj, "target_id", string.Empty);
            if (string.IsNullOrEmpty(targetId))
            {
                targetId = OverlayJson.GetString(obj, "id", string.Empty);
            }
            targetId = targetId.Trim();

            string kind = OverlayJson.GetString(obj, "kind", string.Empty);
            if (string.IsNullOrEmpty(kind))
            {
                kind = OverlayJson.GetString(obj, "type", string.Empty);
            }
            kind = NormalizeToken(kind, string.Empty);
            string distortionModel = NormalizeToken(OverlayJson.GetString(obj, "distortion_model", string.Empty), string.Empty);

            int rows = Mathf.Clamp((int)OverlayJson.GetLong(obj, "rows", 5), 1, 32);
            int cols = Mathf.Clamp((int)OverlayJson.GetLong(obj, "cols", 5), 1, 32);
            int expectedLen = rows * cols;
            int cellTarget = Mathf.Max(1, (int)OverlayJson.GetLong(obj, "cell_target_count", 2));

            int samples = (int)OverlayJson.GetLong(obj, "samples",
                OverlayJson.GetLong(obj, "valid_pairs",
                    OverlayJson.GetLong(obj, "count", 0)));
            int targetSamples = (int)OverlayJson.GetLong(obj, "target",
                OverlayJson.GetLong(obj, "target_pairs",
                    OverlayJson.GetLong(obj, "target_samples", 0)));

            Dictionary<string, object> leftObj = GetObject(obj, "left");
            Dictionary<string, object> rightObj = GetObject(obj, "right");

            int[] cells = TryParseOptionalIntGrid(obj, "coverage_cells", expectedLen);
            int[] leftCells = TryParseOptionalIntGrid(obj, "left_coverage_cells", expectedLen);
            if (leftCells.Length == 0)
            {
                leftCells = TryParseOptionalIntGrid(obj, "left_cells", expectedLen);
            }
            if (leftCells.Length == 0 && leftObj != null)
            {
                leftCells = TryParseOptionalIntGrid(leftObj, "coverage_cells", expectedLen);
            }

            int[] rightCells = TryParseOptionalIntGrid(obj, "right_coverage_cells", expectedLen);
            if (rightCells.Length == 0)
            {
                rightCells = TryParseOptionalIntGrid(obj, "right_cells", expectedLen);
            }
            if (rightCells.Length == 0 && rightObj != null)
            {
                rightCells = TryParseOptionalIntGrid(rightObj, "coverage_cells", expectedLen);
            }

            bool isStereo = string.Equals(kind, "stereo", StringComparison.OrdinalIgnoreCase) ||
                            targetId.StartsWith("stereo:", StringComparison.OrdinalIgnoreCase) ||
                            leftCells.Length > 0 ||
                            rightCells.Length > 0;
            bool isSingleCam = string.Equals(kind, "intrinsic", StringComparison.OrdinalIgnoreCase) ||
                               targetId.StartsWith("intrinsic:", StringComparison.OrdinalIgnoreCase);

            float defaultReadyCoverage = isStereo
                ? DefaultStereoLeftReadyCoverage
                : (isSingleCam ? ResolveDefaultCameraReadyCoverage(targetId, distortionModel) : 0f);
            float readyCoverage = defaultReadyCoverage;
            if (TryGetDouble(obj, "ready_coverage", out double rc))
            {
                readyCoverage = Mathf.Clamp01((float)rc);
            }
            else if (TryGetDouble(obj, "ready_threshold", out double rt))
            {
                readyCoverage = Mathf.Clamp01((float)rt);
            }

            float leftReadyCoverage = DefaultStereoLeftReadyCoverage;
            if (TryGetDouble(obj, "left_ready_coverage", out double lrc)) leftReadyCoverage = Mathf.Clamp01((float)lrc);
            else if (TryGetDouble(leftObj, "ready_coverage", out double nlrc)) leftReadyCoverage = Mathf.Clamp01((float)nlrc);
            else if (TryGetDouble(obj, "left_ready_threshold", out double lrt)) leftReadyCoverage = Mathf.Clamp01((float)lrt);
            else if (TryGetDouble(leftObj, "ready_threshold", out double nlrt)) leftReadyCoverage = Mathf.Clamp01((float)nlrt);

            float rightReadyCoverage = DefaultStereoRightReadyCoverage;
            if (TryGetDouble(obj, "right_ready_coverage", out double rrc)) rightReadyCoverage = Mathf.Clamp01((float)rrc);
            else if (TryGetDouble(rightObj, "ready_coverage", out double nrrc)) rightReadyCoverage = Mathf.Clamp01((float)nrrc);
            else if (TryGetDouble(obj, "right_ready_threshold", out double rrt)) rightReadyCoverage = Mathf.Clamp01((float)rrt);
            else if (TryGetDouble(rightObj, "ready_threshold", out double nrrt)) rightReadyCoverage = Mathf.Clamp01((float)nrrt);

            bool hasLeftCov = false;
            float leftCovRatio = 0f;
            if (TryGetDouble(obj, "left_coverage_ratio", out double lcr))
            {
                leftCovRatio = Mathf.Clamp01((float)lcr);
                hasLeftCov = true;
            }
            else if (TryGetDouble(leftObj, "coverage_ratio", out double nlcr))
            {
                leftCovRatio = Mathf.Clamp01((float)nlcr);
                hasLeftCov = true;
            }
            else if (leftCells.Length > 0)
            {
                leftCovRatio = ComputeCoverageRatio(leftCells, cellTarget);
                hasLeftCov = true;
            }

            bool hasRightCov = false;
            float rightCovRatio = 0f;
            if (TryGetDouble(obj, "right_coverage_ratio", out double rcr))
            {
                rightCovRatio = Mathf.Clamp01((float)rcr);
                hasRightCov = true;
            }
            else if (TryGetDouble(rightObj, "coverage_ratio", out double nrcr))
            {
                rightCovRatio = Mathf.Clamp01((float)nrcr);
                hasRightCov = true;
            }
            else if (rightCells.Length > 0)
            {
                rightCovRatio = ComputeCoverageRatio(rightCells, cellTarget);
                hasRightCov = true;
            }

            float coverageRatio = TryGetDouble(obj, "coverage_ratio", out double cov)
                ? Mathf.Clamp01((float)cov)
                : (cells.Length > 0 ? ComputeCoverageRatio(cells, cellTarget) : 0f);

            bool hasServerCornersOk = TryGetBool(obj, "corners_ok", out bool serverCornersOk);
            bool hasServerMissingCorners = TryParseMissingCorners(
                obj,
                "missing_corners",
                out List<string> missingCorners,
                out int missingCornerMask);

            if (isSingleCam && !hasServerMissingCorners && cells.Length >= 25)
            {
                missingCornerMask = QaCornerClusters.ComputeMissingMaskFromGrid(cells, rows, cols, cellTarget);
                missingCorners = QaCornerClusters.MaskToCanonicalTokens(missingCornerMask);
            }

            return new QaTargetCoverage
            {
                TargetId = targetId,
                Kind = kind,
                DistortionModel = distortionModel,
                LabelZh = OverlayJson.GetString(obj, "label_zh", string.Empty),
                LabelEn = OverlayJson.GetString(obj, "label_en", string.Empty),
                Status = NormalizeToken(OverlayJson.GetString(obj, "status", string.Empty), string.Empty),
                Ready = OverlayJson.GetBool(obj, "ready", false),
                Progress = Mathf.Clamp01((float)OverlayJson.GetDouble(obj, "progress",
                    OverlayJson.GetDouble(obj, "coverage_ratio", 0.0))),
                CoverageRatio = coverageRatio,
                ReadyCoverage = readyCoverage,
                LeftCoverageRatio = leftCovRatio,
                RightCoverageRatio = rightCovRatio,
                LeftReadyCoverage = leftReadyCoverage,
                RightReadyCoverage = rightReadyCoverage,
                HasLeftCoverageData = hasLeftCov,
                HasRightCoverageData = hasRightCov,
                HasServerCornersOk = hasServerCornersOk,
                ServerCornersOk = serverCornersOk,
                HasServerMissingCorners = hasServerMissingCorners,
                MissingCorners = missingCorners,
                MissingCornerMask = missingCornerMask,
                Samples = samples,
                TargetSamples = targetSamples,
                Rows = rows,
                Cols = cols,
                CellTargetCount = cellTarget,
                CoverageCells = cells,
                LeftCoverageCells = leftCells,
                RightCoverageCells = rightCells,
                AdviceZh = OverlayJson.GetString(obj, "advice_zh", string.Empty),
                AdviceEn = OverlayJson.GetString(obj, "advice_en", string.Empty),
            };
        }

        private static bool TryParseMissingCorners(
            Dictionary<string, object> obj,
            string key,
            out List<string> tokens,
            out int mask)
        {
            tokens = new List<string>();
            mask = 0;
            if (obj == null || !obj.TryGetValue(key, out object raw) || raw == null)
            {
                return false;
            }

            if (raw is List<object> arr)
            {
                for (int i = 0; i < arr.Count; i++)
                {
                    ParseMissingCornerEntry(arr[i], tokens, ref mask);
                }
                return true;
            }

            if (raw is string single)
            {
                if (!string.IsNullOrWhiteSpace(single))
                {
                    ParseMissingCornerEntry(single, tokens, ref mask);
                }
                return true;
            }

            return false;
        }

        private static void ParseMissingCornerEntry(object item, List<string> tokens, ref int mask)
        {
            if (item == null)
            {
                return;
            }

            if (item is string s)
            {
                string trimmed = s.Trim();
                if (string.IsNullOrEmpty(trimmed))
                {
                    return;
                }
                if (QaCornerClusters.TryParseToken(trimmed, out QaCornerCluster cluster))
                {
                    mask |= QaCornerClusters.ToBit(cluster);
                    string canonical = QaCornerClusters.ToCanonicalToken(cluster);
                    if (!tokens.Contains(canonical))
                    {
                        tokens.Add(canonical);
                    }
                }
                else if (!tokens.Contains(trimmed))
                {
                    tokens.Add(trimmed);
                }
                return;
            }

            if (item is List<object> idxList)
            {
                List<int> indices = new List<int>(idxList.Count);
                for (int i = 0; i < idxList.Count; i++)
                {
                    if (idxList[i] is double d && !double.IsNaN(d) && !double.IsInfinity(d))
                    {
                        indices.Add((int)Math.Round(d));
                    }
                }
                if (QaCornerClusters.TryClassifyIndexSet(indices, out QaCornerCluster cluster))
                {
                    mask |= QaCornerClusters.ToBit(cluster);
                    string canonical = QaCornerClusters.ToCanonicalToken(cluster);
                    if (!tokens.Contains(canonical))
                    {
                        tokens.Add(canonical);
                    }
                }
                return;
            }

            if (item is Dictionary<string, object> dict)
            {
                string[] nameKeys = { "corner", "name", "id", "key", "label", "label_zh", "region" };
                for (int i = 0; i < nameKeys.Length; i++)
                {
                    string val = OverlayJson.GetString(dict, nameKeys[i], string.Empty);
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        ParseMissingCornerEntry(val, tokens, ref mask);
                        return;
                    }
                }
                List<object> cellsArr = OverlayJson.GetArray(dict, "cells");
                if (cellsArr != null)
                {
                    ParseMissingCornerEntry(cellsArr, tokens, ref mask);
                }
            }
        }

        private static float ComputeCoverageRatio(int[] cells, int cellTargetCount)
        {
            if (cells == null || cells.Length == 0)
            {
                return 0f;
            }
            int target = Mathf.Max(1, cellTargetCount);
            int covered = 0;
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i] >= target)
                {
                    covered++;
                }
            }
            return Mathf.Clamp01((float)covered / cells.Length);
        }

        private static bool TryGetDouble(Dictionary<string, object> obj, string key, out double value)
        {
            value = 0.0;
            if (obj != null && obj.TryGetValue(key, out object v) && v is double d && !double.IsNaN(d) && !double.IsInfinity(d))
            {
                value = d;
                return true;
            }
            return false;
        }

        private static bool TryGetBool(Dictionary<string, object> obj, string key, out bool value)
        {
            value = false;
            if (obj != null && obj.TryGetValue(key, out object v) && v is bool b)
            {
                value = b;
                return true;
            }
            return false;
        }

        private static Dictionary<string, object> GetObject(Dictionary<string, object> obj, string key)
        {
            if (obj != null && obj.TryGetValue(key, out object v))
            {
                return v as Dictionary<string, object>;
            }
            return null;
        }

        private static Rect ParseUvRect(Dictionary<string, object> obj, string key)
        {
            List<object> list = OverlayJson.GetArray(obj, key);
            if (list == null || list.Count != 4)
            {
                return new Rect(0f, 0f, 1f, 1f);
            }

            float[] values = new float[4];
            for (int i = 0; i < 4; i++)
            {
                if (!(list[i] is double d) || double.IsNaN(d) || double.IsInfinity(d))
                {
                    return new Rect(0f, 0f, 1f, 1f);
                }
                values[i] = (float)d;
            }

            float rx = Mathf.Clamp01(values[0]);
            float ry = Mathf.Clamp01(values[1]);
            float rw = Mathf.Clamp(values[2], 0f, 1f - rx);
            float rh = Mathf.Clamp(values[3], 0f, 1f - ry);
            if (rw <= 1e-4f || rh <= 1e-4f)
            {
                return new Rect(0f, 0f, 1f, 1f);
            }
            return new Rect(rx, ry, rw, rh);
        }

        private static int[] ParseIntGrid(Dictionary<string, object> obj, string key, int expectedLen)
        {
            int[] parsed = TryParseOptionalIntGrid(obj, key, expectedLen);
            if (parsed.Length == expectedLen)
            {
                return parsed;
            }

            int[] result = new int[expectedLen];
            int copyCount = Mathf.Min(parsed.Length, expectedLen);
            for (int i = 0; i < copyCount; i++)
            {
                result[i] = parsed[i];
            }
            return result;
        }

        private static int[] TryParseOptionalIntGrid(Dictionary<string, object> obj, string key, int expectedLen)
        {
            List<object> list = OverlayJson.GetArray(obj, key);
            if (list == null || list.Count == 0)
            {
                return Array.Empty<int>();
            }

            List<int> flat = new List<int>(Mathf.Max(expectedLen, list.Count));
            for (int i = 0; i < list.Count; i++)
            {
                object item = list[i];
                if (item is double d && !double.IsNaN(d) && !double.IsInfinity(d))
                {
                    flat.Add(Mathf.Max(0, (int)Math.Round(d)));
                }
                else if (item is List<object> rowList)
                {
                    for (int j = 0; j < rowList.Count; j++)
                    {
                        if (rowList[j] is double rd && !double.IsNaN(rd) && !double.IsInfinity(rd))
                        {
                            flat.Add(Mathf.Max(0, (int)Math.Round(rd)));
                        }
                        else
                        {
                            flat.Add(0);
                        }
                    }
                }
                else
                {
                    flat.Add(0);
                }
            }
            return flat.ToArray();
        }

        private static List<string> ParseStringListOrSingle(Dictionary<string, object> obj, string key)
        {
            List<string> result = new List<string>();
            if (obj == null || !obj.TryGetValue(key, out object v) || v == null)
            {
                return result;
            }

            if (v is List<object> arr)
            {
                for (int i = 0; i < arr.Count; i++)
                {
                    if (arr[i] is string s && !string.IsNullOrWhiteSpace(s))
                    {
                        result.Add(s.Trim());
                    }
                }
            }
            else if (v is string single && !string.IsNullOrWhiteSpace(single))
            {
                result.Add(single.Trim());
            }
            return result;
        }

        private static int NormalizeRotation(int degrees)
        {
            int mod = ((degrees % 360) + 360) % 360;
            return mod == 180 ? 180 : 0;
        }

        private static string NormalizeToken(string raw, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return fallback;
            }
            return raw.Trim().ToLowerInvariant();
        }
    }
}
