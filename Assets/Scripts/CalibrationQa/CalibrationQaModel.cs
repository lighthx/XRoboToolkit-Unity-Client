using System;
using System.Collections.Generic;
using UnityEngine;
using XRoboToolkit.UrdfOverlay;

namespace XRoboToolkit.CalibrationQa
{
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
        public float ReadyThreshold = 0.52f;
        public string Status = string.Empty;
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

        public bool IsReady =>
            string.Equals(Status, "ready", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Status, "passed", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Status, "ok", StringComparison.OrdinalIgnoreCase) ||
            CoverageRatio >= ReadyThreshold;
    }

    public sealed class QaTargetCoverage
    {
        public string TargetId = string.Empty;
        public string Kind = string.Empty;
        public string LabelZh = string.Empty;
        public string LabelEn = string.Empty;
        public string Status = string.Empty;
        public bool Ready;
        public float Progress;
        public float CoverageRatio;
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
    }

    /// <summary>
    /// Parsed payload for the frozen calib_live_qa_v1 HTTP contract
    /// (GET http://&lt;robot-ip&gt;:18888/api/qa-summary).
    /// </summary>
    public sealed class CalibrationQaSummary
    {
        public const int SupportedSchemaVersion = 1;
        public const int DefaultStaleAfterMs = 6000;

        public int SchemaVersion;
        public bool Active;
        public string State = "idle";
        public string Stage = "idle";
        public string SessionId = string.Empty;
        public long Seq;
        public long UpdatedAtMs;
        public int StaleAfterMs = DefaultStaleAfterMs;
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
                    ReadyToFinalize = OverlayJson.GetBool(root, "ready_to_finalize", false),
                    KeptSegmentsCount = (int)OverlayJson.GetLong(root, "kept_segments_count", 0),
                    PendingTasks = (int)OverlayJson.GetLong(root, "pending_tasks", 0),
                    OverallProgress = Mathf.Clamp01((float)OverlayJson.GetDouble(root, "overall_progress", 0.0)),
                    SummaryAdviceZh = OverlayJson.GetString(root, "summary_advice_zh", string.Empty),
                    SummaryAdviceEn = OverlayJson.GetString(root, "summary_advice_en", string.Empty),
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
            int rows = Mathf.Clamp((int)OverlayJson.GetLong(obj, "rows", 5), 1, 32);
            int cols = Mathf.Clamp((int)OverlayJson.GetLong(obj, "cols", 5), 1, 32);
            int cellTarget = Mathf.Max(1, (int)OverlayJson.GetLong(obj, "cell_target_count", 2));
            int[] cells = ParseIntGrid(obj, "coverage_cells", rows * cols);

            QaCameraCoverage cam = new QaCameraCoverage
            {
                CameraId = OverlayJson.GetString(obj, "camera_id", string.Empty).Trim(),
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
                CoverageRatio = Mathf.Clamp01((float)OverlayJson.GetDouble(obj, "coverage_ratio", 0.0)),
                ReadyThreshold = Mathf.Clamp01((float)OverlayJson.GetDouble(obj, "ready_threshold", 0.52)),
                Status = NormalizeToken(OverlayJson.GetString(obj, "status", string.Empty), string.Empty),
                MissingRegionsZh = ParseStringListOrSingle(obj, "missing_regions_zh"),
                AdviceZh = OverlayJson.GetString(obj, "advice_zh", string.Empty),
                AdviceEn = OverlayJson.GetString(obj, "advice_en", string.Empty),
                AdviceCode = OverlayJson.GetString(obj, "advice_code", string.Empty),
            };
            return cam;
        }

        private static QaTargetCoverage ParseTarget(Dictionary<string, object> obj)
        {
            string targetId = OverlayJson.GetString(obj, "target_id", string.Empty);
            if (string.IsNullOrEmpty(targetId))
            {
                targetId = OverlayJson.GetString(obj, "id", string.Empty);
            }

            string kind = OverlayJson.GetString(obj, "kind", string.Empty);
            if (string.IsNullOrEmpty(kind))
            {
                kind = OverlayJson.GetString(obj, "type", string.Empty);
            }

            int rows = Mathf.Clamp((int)OverlayJson.GetLong(obj, "rows", 5), 1, 32);
            int cols = Mathf.Clamp((int)OverlayJson.GetLong(obj, "cols", 5), 1, 32);
            int expectedLen = rows * cols;

            int samples = (int)OverlayJson.GetLong(obj, "samples",
                OverlayJson.GetLong(obj, "valid_pairs",
                    OverlayJson.GetLong(obj, "count", 0)));
            int targetSamples = (int)OverlayJson.GetLong(obj, "target",
                OverlayJson.GetLong(obj, "target_pairs",
                    OverlayJson.GetLong(obj, "target_samples", 0)));

            int[] cells = TryParseOptionalIntGrid(obj, "coverage_cells", expectedLen);
            int[] leftCells = TryParseOptionalIntGrid(obj, "left_coverage_cells", expectedLen);
            if (leftCells.Length == 0)
            {
                leftCells = TryParseOptionalIntGrid(obj, "left_cells", expectedLen);
            }
            if (leftCells.Length == 0)
            {
                Dictionary<string, object> leftObj = GetObject(obj, "left");
                if (leftObj != null)
                {
                    leftCells = TryParseOptionalIntGrid(leftObj, "coverage_cells", expectedLen);
                }
            }

            int[] rightCells = TryParseOptionalIntGrid(obj, "right_coverage_cells", expectedLen);
            if (rightCells.Length == 0)
            {
                rightCells = TryParseOptionalIntGrid(obj, "right_cells", expectedLen);
            }
            if (rightCells.Length == 0)
            {
                Dictionary<string, object> rightObj = GetObject(obj, "right");
                if (rightObj != null)
                {
                    rightCells = TryParseOptionalIntGrid(rightObj, "coverage_cells", expectedLen);
                }
            }

            return new QaTargetCoverage
            {
                TargetId = targetId.Trim(),
                Kind = NormalizeToken(kind, string.Empty),
                LabelZh = OverlayJson.GetString(obj, "label_zh", string.Empty),
                LabelEn = OverlayJson.GetString(obj, "label_en", string.Empty),
                Status = NormalizeToken(OverlayJson.GetString(obj, "status", string.Empty), string.Empty),
                Ready = OverlayJson.GetBool(obj, "ready", false),
                Progress = Mathf.Clamp01((float)OverlayJson.GetDouble(obj, "progress",
                    OverlayJson.GetDouble(obj, "coverage_ratio", 0.0))),
                CoverageRatio = Mathf.Clamp01((float)OverlayJson.GetDouble(obj, "coverage_ratio", 0.0)),
                Samples = samples,
                TargetSamples = targetSamples,
                Rows = rows,
                Cols = cols,
                CellTargetCount = Mathf.Max(1, (int)OverlayJson.GetLong(obj, "cell_target_count", 2)),
                CoverageCells = cells,
                LeftCoverageCells = leftCells,
                RightCoverageCells = rightCells,
                AdviceZh = OverlayJson.GetString(obj, "advice_zh", string.Empty),
                AdviceEn = OverlayJson.GetString(obj, "advice_en", string.Empty),
            };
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
