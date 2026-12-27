using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using XRoboToolkit.CalibrationQa;
using Counter = UrdfOverlayTestUtil.Counter;

/// <summary>
/// Comprehensive EditMode self-test suite for unified hard-gate calib_live_qa_v1 live calibration QA:
///  - Unified hard-gate JSON parsing: ready_coverage (priority over ready_threshold), corners_ok,
///    missing_corners, all_ready (priority over ready_to_finalize), new defaults (fisheye 0.72 /
///    pinhole 0.64 / stereo 0.52 &amp; 0.48, NEVER legacy 0.52), strict status=="ready" gating;
///  - Hard-gate color &amp; copy invariants (zero green highlight when unready, mandatory warning headline,
///    green ONLY on status=="ready" tile and all_ready==true top banner, zero leaked internal keys);
///  - 3-cell corner cluster ((0,1,5)/(3,4,9)/(15,20,21)/(19,23,24)) highlighting &amp; uv_rect/rotation mapping;
///  - HTTP 304 online keep-alive, seq deduplication &amp; out-of-order rejection;
///  - Auto-visibility state machine &amp; endpoint IP priority resolution;
///  - Font safety (CJK symbol adaptation + zero tofu/missing glyphs on ASCII-only LegacyRuntime.ttf);
///  - Floating window CalibrationHeatmap + CalibBar QaToggleBtn + 2x2 CalibrationQaOverviewPanel UI wiring.
/// </summary>
public static class CalibrationLiveQaSelfTest
{
    [MenuItem("Tools/Validation/Calibration Live QA Self-Test")]
    public static void Run()
    {
        try
        {
            int parse = RunContractParseTests();
            int gate = RunHardGateAndFallbackTests();
            int sm = RunStateMachineTests();
            int geom = RunHeatmapGeometryAndMeshTests();
            int ep = RunEndpointResolutionTests();
            int font = RunFontSafetyAndCopyTests();
            int ui = RunUiWiringAndHardGateVisualTests();
            int total = parse + gate + sm + geom + ep + font + ui;
            Debug.Log($"CALIB_LIVE_QA_SELF_TEST=PASS checks={total} (parse={parse}, gate={gate}, sm={sm}, geom={geom}, endpoint={ep}, font={font}, ui={ui})");
        }
        catch (Exception ex)
        {
            throw new BuildFailedException($"Calibration live QA self-test failed: {ex}");
        }
    }

    private static string BuildSamplePayloadJson(
        bool active = true,
        string state = "streaming",
        string stage = "intrinsic",
        string sessionId = "sess-2026-001",
        long seq = 42,
        int staleAfterMs = 6000,
        bool allReady = false,
        bool readyToFinalize = false)
    {
        string activeLit = active ? "true" : "false";
        string allReadyLit = allReady ? "true" : "false";
        string readyLit = readyToFinalize ? "true" : "false";
        return $@"{{
  ""schema_version"": 1,
  ""active"": {activeLit},
  ""state"": ""{state}"",
  ""stage"": ""{stage}"",
  ""session_id"": ""{sessionId}"",
  ""seq"": {seq},
  ""updated_at_ms"": 1766700000123,
  ""stale_after_ms"": {staleAfterMs},
  ""all_ready"": {allReadyLit},
  ""ready_to_finalize"": {readyLit},
  ""kept_segments_count"": 14,
  ""pending_tasks"": 2,
  ""overall_progress"": 0.68,
  ""summary_advice_zh"": ""请将标定板推向左腕左下和右下角补采"",
  ""summary_advice_en"": ""Move board to bottom-left and bottom-right of Left Wrist"",
  ""stereo_overlap"": {{ ""valid_pairs"": 16, ""target_pairs"": 20, ""ready"": false }},
  ""handeye"": {{
    ""left"": {{ ""samples"": 10, ""target"": 12, ""ready"": false }},
    ""right"": {{ ""samples"": 12, ""target"": 12, ""ready"": true }}
  }},
  ""fk"": {{ ""samples"": 18, ""target"": 18, ""ready"": true }},
  ""cameras"": [
    {{
      ""camera_id"": ""head_left"",
      ""distortion_model"": ""pinhole"",
      ""label_zh"": ""头部左目"",
      ""label_en"": ""HEAD L"",
      ""video_channel"": ""head_sbs"",
      ""stream_port"": 12345,
      ""view_eye"": ""left"",
      ""uv_rect"": [0.0, 0.0, 0.5, 1.0],
      ""image_rotation"": 0,
      ""cells_coord_space"": ""stream"",
      ""cell_order"": ""row_major_top_left"",
      ""rows"": 5,
      ""cols"": 5,
      ""coverage_cells"": [2,2,2,2,1, 2,2,2,2,2, 2,2,3,2,2, 2,2,2,2,2, 1,2,2,2,2],
      ""cell_target_count"": 2,
      ""coverage_ratio"": 0.92,
      ""ready_coverage"": 0.64,
      ""ready_threshold"": 0.52,
      ""corners_ok"": true,
      ""missing_corners"": [],
      ""status"": ""ready"",
      ""missing_regions_zh"": [],
      ""advice_zh"": ""头部左目已达标"",
      ""advice_en"": ""Head L ready"",
      ""advice_code"": ""READY""
    }},
    {{
      ""camera_id"": ""head_right"",
      ""distortion_model"": ""pinhole"",
      ""label_zh"": ""头部右目"",
      ""label_en"": ""HEAD R"",
      ""video_channel"": ""head_sbs"",
      ""stream_port"": 12345,
      ""view_eye"": ""right"",
      ""uv_rect"": [0.5, 0.0, 0.5, 1.0],
      ""image_rotation"": 0,
      ""cells_coord_space"": ""stream"",
      ""cell_order"": ""row_major_top_left"",
      ""rows"": 5,
      ""cols"": 5,
      ""coverage_cells"": [0,1,2,2,2, 1,2,2,2,2, 2,2,2,2,1, 0,1,2,1,0, 0,0,1,1,0],
      ""cell_target_count"": 2,
      ""coverage_ratio"": 0.44,
      ""ready_coverage"": 0.64,
      ""corners_ok"": false,
      ""missing_corners"": [""top_left"", ""bottom_left"", ""bottom_right""],
      ""status"": ""collecting"",
      ""missing_regions_zh"": [""左上"", ""左下"", ""右下""],
      ""advice_zh"": ""补采头部右目左上/左下/右下角"",
      ""advice_en"": ""Cover corners of Head R"",
      ""advice_code"": ""FILL_CORNERS""
    }},
    {{
      ""camera_id"": ""left_wrist"",
      ""distortion_model"": ""equidistant"",
      ""label_zh"": ""左腕相机"",
      ""label_en"": ""LEFT W"",
      ""video_channel"": ""left_wrist"",
      ""stream_port"": 12346,
      ""view_eye"": ""mono"",
      ""uv_rect"": [0.0, 0.0, 1.0, 1.0],
      ""image_rotation"": 0,
      ""cells_coord_space"": ""stream"",
      ""cell_order"": ""row_major_top_left"",
      ""rows"": 5,
      ""cols"": 5,
      ""coverage_cells"": [2,2,2,2,1, 2,2,2,2,2, 2,2,2,1,1, 1,1,1,1,0, 0,1,1,0,0],
      ""cell_target_count"": 2,
      ""coverage_ratio"": 0.48,
      ""ready_coverage"": 0.72,
      ""corners_ok"": false,
      ""missing_corners"": [""bottom_left"", ""bottom_right""],
      ""status"": ""collecting"",
      ""missing_regions_zh"": [""左下"", ""右下""],
      ""advice_zh"": ""请把标定板推到左下和右下角"",
      ""advice_en"": ""Move board to bottom-left and bottom-right"",
      ""advice_code"": ""FILL_BOTTOM_CORNERS""
    }},
    {{
      ""camera_id"": ""right_wrist"",
      ""distortion_model"": ""equidistant"",
      ""label_zh"": ""右腕相机"",
      ""label_en"": ""RIGHT W"",
      ""video_channel"": ""right_wrist"",
      ""stream_port"": 12347,
      ""view_eye"": ""mono"",
      ""uv_rect"": [0.0, 0.0, 1.0, 1.0],
      ""image_rotation"": 180,
      ""cells_coord_space"": ""stream"",
      ""cell_order"": ""row_major_top_left"",
      ""rows"": 5,
      ""cols"": 5,
      ""coverage_cells"": [2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,1, 1,1,2,2,2],
      ""cell_target_count"": 2,
      ""coverage_ratio"": 0.88,
      ""ready_coverage"": 0.72,
      ""corners_ok"": true,
      ""missing_corners"": [],
      ""status"": ""ready"",
      ""missing_regions_zh"": [],
      ""advice_zh"": ""右腕已达标"",
      ""advice_en"": ""Right wrist ready"",
      ""advice_code"": ""READY""
    }}
  ],
  ""targets"": [
    {{ ""target_id"": ""intrinsic:head_left"", ""kind"": ""intrinsic"", ""ready"": true, ""coverage_ratio"": 0.92, ""ready_coverage"": 0.64, ""corners_ok"": true, ""missing_corners"": [], ""status"": ""ready"" }},
    {{ ""target_id"": ""intrinsic:head_right"", ""kind"": ""intrinsic"", ""ready"": false, ""coverage_ratio"": 0.44, ""ready_coverage"": 0.64, ""corners_ok"": false, ""missing_corners"": [""top_left"", ""bottom_left"", ""bottom_right""], ""status"": ""collecting"" }},
    {{ ""target_id"": ""intrinsic:left_wrist"", ""kind"": ""intrinsic"", ""ready"": false, ""coverage_ratio"": 0.48, ""ready_coverage"": 0.72, ""corners_ok"": false, ""missing_corners"": [""bottom_left"", ""bottom_right""], ""status"": ""collecting"" }},
    {{ ""target_id"": ""intrinsic:right_wrist"", ""kind"": ""intrinsic"", ""ready"": true, ""coverage_ratio"": 0.88, ""ready_coverage"": 0.72, ""corners_ok"": true, ""missing_corners"": [], ""status"": ""ready"" }},
    {{
      ""target_id"": ""stereo:head"",
      ""kind"": ""stereo"",
      ""ready"": false,
      ""status"": ""collecting"",
      ""valid_pairs"": 16,
      ""target_pairs"": 20,
      ""left_coverage_cells"": [2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 1,1,1,1,1, 0,0,0,0,0],
      ""right_coverage_cells"": [1,2,2,2,2, 1,2,2,2,2, 1,2,2,2,2, 1,1,1,1,1, 0,0,0,0,0]
    }},
    {{
      ""target_id"": ""handeye_pair:left_wrist_to_right_wrist"",
      ""kind"": ""handeye_pair"",
      ""ready"": false,
      ""status"": ""collecting"",
      ""coverage_ratio"": 0.56,
      ""coverage_cells"": [2,2,2,1,0, 2,2,2,1,0, 2,2,2,1,0, 2,2,2,0,0, 0,0,0,0,0]
    }},
    {{ ""target_id"": ""handeye:left"", ""kind"": ""handeye"", ""ready"": false, ""samples"": 10, ""target"": 12 }},
    {{ ""target_id"": ""handeye:right"", ""kind"": ""handeye"", ""ready"": true, ""samples"": 12, ""target"": 12 }},
    {{ ""target_id"": ""fk"", ""kind"": ""fk"", ""ready"": true, ""samples"": 18, ""target"": 18 }}
  ]
}}";
    }

    private static string BuildAllReadyPayloadJson(long seq = 99)
    {
        return $@"{{
  ""schema_version"": 1,
  ""active"": true,
  ""state"": ""streaming"",
  ""stage"": ""intrinsic"",
  ""session_id"": ""sess-all-ready"",
  ""seq"": {seq},
  ""updated_at_ms"": 1766700099999,
  ""stale_after_ms"": 6000,
  ""all_ready"": true,
  ""ready_to_finalize"": true,
  ""kept_segments_count"": 24,
  ""pending_tasks"": 0,
  ""overall_progress"": 1.0,
  ""summary_advice_zh"": ""全部达标·可结束标定"",
  ""summary_advice_en"": ""All cameras ready. You can finalize calibration."",
  ""stereo_overlap"": {{ ""valid_pairs"": 24, ""target_pairs"": 20, ""ready"": true }},
  ""handeye"": {{
    ""left"": {{ ""samples"": 14, ""target"": 12, ""ready"": true }},
    ""right"": {{ ""samples"": 14, ""target"": 12, ""ready"": true }}
  }},
  ""fk"": {{ ""samples"": 20, ""target"": 18, ""ready"": true }},
  ""cameras"": [
    {{
      ""camera_id"": ""head_left"",
      ""distortion_model"": ""pinhole"",
      ""label_zh"": ""头部左目"",
      ""label_en"": ""HEAD L"",
      ""stream_port"": 12345,
      ""uv_rect"": [0.0, 0.0, 0.5, 1.0],
      ""coverage_cells"": [2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2],
      ""cell_target_count"": 2,
      ""coverage_ratio"": 0.88,
      ""ready_coverage"": 0.64,
      ""corners_ok"": true,
      ""missing_corners"": [],
      ""status"": ""ready""
    }},
    {{
      ""camera_id"": ""head_right"",
      ""distortion_model"": ""pinhole"",
      ""label_zh"": ""头部右目"",
      ""label_en"": ""HEAD R"",
      ""stream_port"": 12345,
      ""uv_rect"": [0.5, 0.0, 0.5, 1.0],
      ""coverage_cells"": [2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2],
      ""cell_target_count"": 2,
      ""coverage_ratio"": 0.84,
      ""ready_coverage"": 0.64,
      ""corners_ok"": true,
      ""missing_corners"": [],
      ""status"": ""ready""
    }},
    {{
      ""camera_id"": ""left_wrist"",
      ""distortion_model"": ""equidistant"",
      ""label_zh"": ""左腕相机"",
      ""label_en"": ""LEFT W"",
      ""stream_port"": 12346,
      ""uv_rect"": [0.0, 0.0, 1.0, 1.0],
      ""coverage_cells"": [2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2],
      ""cell_target_count"": 2,
      ""coverage_ratio"": 0.84,
      ""ready_coverage"": 0.72,
      ""corners_ok"": true,
      ""missing_corners"": [],
      ""status"": ""ready""
    }},
    {{
      ""camera_id"": ""right_wrist"",
      ""distortion_model"": ""equidistant"",
      ""label_zh"": ""右腕相机"",
      ""label_en"": ""RIGHT W"",
      ""stream_port"": 12347,
      ""uv_rect"": [0.0, 0.0, 1.0, 1.0],
      ""coverage_cells"": [2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2],
      ""cell_target_count"": 2,
      ""coverage_ratio"": 0.88,
      ""ready_coverage"": 0.72,
      ""corners_ok"": true,
      ""missing_corners"": [],
      ""status"": ""ready""
    }}
  ],
  ""targets"": [
    {{ ""target_id"": ""intrinsic:head_left"", ""kind"": ""intrinsic"", ""status"": ""ready"", ""ready"": true, ""coverage_ratio"": 0.88, ""ready_coverage"": 0.64, ""corners_ok"": true, ""missing_corners"": [] }},
    {{ ""target_id"": ""intrinsic:head_right"", ""kind"": ""intrinsic"", ""status"": ""ready"", ""ready"": true, ""coverage_ratio"": 0.84, ""ready_coverage"": 0.64, ""corners_ok"": true, ""missing_corners"": [] }},
    {{ ""target_id"": ""intrinsic:left_wrist"", ""kind"": ""intrinsic"", ""status"": ""ready"", ""ready"": true, ""coverage_ratio"": 0.84, ""ready_coverage"": 0.72, ""corners_ok"": true, ""missing_corners"": [] }},
    {{ ""target_id"": ""intrinsic:right_wrist"", ""kind"": ""intrinsic"", ""status"": ""ready"", ""ready"": true, ""coverage_ratio"": 0.88, ""ready_coverage"": 0.72, ""corners_ok"": true, ""missing_corners"": [] }},
    {{
      ""target_id"": ""stereo:head"",
      ""kind"": ""stereo"",
      ""status"": ""ready"",
      ""ready"": true,
      ""valid_pairs"": 24,
      ""target_pairs"": 20,
      ""left_coverage_ratio"": 0.60,
      ""right_coverage_ratio"": 0.56
    }},
    {{ ""target_id"": ""handeye:left"", ""kind"": ""handeye"", ""ready"": true, ""samples"": 14, ""target"": 12 }},
    {{ ""target_id"": ""handeye:right"", ""kind"": ""handeye"", ""ready"": true, ""samples"": 14, ""target"": 12 }},
    {{ ""target_id"": ""fk"", ""kind"": ""fk"", ""ready"": true, ""samples"": 20, ""target"": 18 }}
  ]
}}";
    }

    private static int RunContractParseTests()
    {
        Counter t = new Counter("QA_PARSE");
        string json = BuildSamplePayloadJson();
        t.Check(CalibrationQaSummary.TryParse(json, out CalibrationQaSummary s, out string err), $"valid calib_live_qa_v1 parsed ({err})");
        t.Check(s.SchemaVersion == 1 && s.Active && s.State == "streaming" && s.Stage == "intrinsic", "top-level state/stage/active");
        t.Check(s.SessionId == "sess-2026-001" && s.Seq == 42 && s.UpdatedAtMs == 1766700000123L && s.StaleAfterMs == 6000, "session/seq/timestamps");
        t.Check(s.HasAllReady && !s.AllReady && !s.IsAllReady && !s.ReadyToFinalize && s.KeptSegmentsCount == 14 && s.PendingTasks == 2, "counts & all_ready/ready_to_finalize");
        t.Near(s.OverallProgress, 0.68, 1e-5, "overall_progress");
        t.Check(s.SummaryAdviceZh.Contains("左腕") && s.SummaryAdviceEn.Contains("Left Wrist"), "summary advice zh/en");

        // Stereo / handeye / fk
        t.Check(s.StereoOverlap.ValidPairs == 16 && s.StereoOverlap.TargetPairs == 20 && !s.StereoOverlap.Ready, "stereo_overlap");
        t.Check(s.Handeye.Left.Samples == 10 && s.Handeye.Left.Target == 12 && !s.Handeye.Left.Ready, "handeye.left");
        t.Check(s.Handeye.Right.Samples == 12 && s.Handeye.Right.Target == 12 && s.Handeye.Right.Ready, "handeye.right");
        t.Check(s.Fk.Samples == 18 && s.Fk.Target == 18 && s.Fk.Ready, "fk");

        // 4 cameras
        t.Check(s.Cameras.Count == 4, "4 cameras parsed");
        List<QaCameraCoverage> headCams = new List<QaCameraCoverage>();
        s.FindCamerasForPort(12345, headCams);
        t.Check(headCams.Count == 2 && headCams[0].CameraId == "head_left" && headCams[1].CameraId == "head_right", "port 12345 binds head_left + head_right");
        t.Near(headCams[0].UvRect.x, 0.0, 1e-6, "head_left uv_rect x");
        t.Near(headCams[0].UvRect.width, 0.5, 1e-6, "head_left uv_rect w");
        t.Near(headCams[1].UvRect.x, 0.5, 1e-6, "head_right uv_rect x");
        t.Check(headCams[0].CoverageCells.Length == 25 && headCams[0].CellTargetCount == 2, "head_left 5x5 grid");
        t.Near(headCams[0].ReadyCoverage, 0.64, 1e-5, "ready_coverage takes priority over legacy ready_threshold=0.52");
        t.Check(headCams[0].IsReady && headCams[0].CornersOk && headCams[0].CoveredCornerCount == 4, "head_left passes strict hard gate");

        QaCameraCoverage lw = s.FindCameraById("left_wrist");
        t.Check(lw != null && !lw.IsReady && !lw.CornersOk && lw.CoveredCornerCount == 2 &&
                QaCornerClusters.HasCorner(lw.MissingCornerMask, QaCornerCluster.BottomLeft) &&
                QaCornerClusters.HasCorner(lw.MissingCornerMask, QaCornerCluster.BottomRight),
            "left_wrist parses ready_coverage=0.72, corners_ok=false, missing_corners=[bottom_left,bottom_right]");

        QaCameraCoverage rw = s.FindCameraById("right_wrist");
        t.Check(rw != null && rw.StreamPort == 12347 && rw.ImageRotation == 180 && rw.CellsCoordSpace == "stream" && rw.IsReady, "right_wrist 180 stream ready");

        // All 9 targets
        t.Check(s.Targets.Count == 9, "all 9 targets parsed");
        QaTargetCoverage stereoTarget = s.FindTargetById("stereo:head");
        t.Check(stereoTarget != null && stereoTarget.LeftCoverageCells.Length == 25 && stereoTarget.RightCoverageCells.Length == 25,
            "stereo:head dual 5x5 grids parsed");
        t.Near(stereoTarget.LeftReadyCoverage, 0.52, 1e-5, "stereo:head default left_ready_coverage = 0.52");
        t.Near(stereoTarget.RightReadyCoverage, 0.48, 1e-5, "stereo:head default right_ready_coverage = 0.48");
        QaTargetCoverage pairTarget = s.FindTargetById("handeye_pair:left_wrist_to_right_wrist");
        t.Check(pairTarget != null && pairTarget.CoverageCells.Length == 25 && Math.Abs(pairTarget.CoverageRatio - 0.56f) < 1e-5f,
            "handeye_pair 5x5 grid parsed");

        // Reject bad schema or malformed JSON
        t.Check(!CalibrationQaSummary.TryParse("{\"schema_version\":2,\"active\":true}", out _, out _), "unsupported schema_version rejected");
        t.Check(!CalibrationQaSummary.TryParse("{bad json", out _, out _), "malformed JSON rejected");
        t.Check(!CalibrationQaSummary.TryParse("", out _, out _), "empty JSON rejected");
        return t.Checks;
    }

    private static int RunHardGateAndFallbackTests()
    {
        Counter t = new Counter("QA_GATE");

        // 1. Default threshold fallbacks when ready_coverage & ready_threshold are omitted (NEVER legacy 0.52!)
        string omittedThresholdsJson = @"{
  ""schema_version"": 1,
  ""active"": true,
  ""state"": ""streaming"",
  ""stage"": ""intrinsic"",
  ""session_id"": ""sess-fallback"",
  ""seq"": 1,
  ""advice_zh"": ""顶层advice_zh回退文案"",
  ""cameras"": [
    { ""camera_id"": ""left_wrist"", ""coverage_ratio"": 0.60, ""status"": ""ready"", ""coverage_cells"": [2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 0,0,0,0,0, 0,0,0,0,0] },
    { ""camera_id"": ""custom_eq"", ""distortion_model"": ""equidistant"", ""coverage_ratio"": 0.72, ""status"": ""ready"", ""coverage_cells"": [2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2] },
    { ""camera_id"": ""custom_fish"", ""distortion_model"": ""fisheye"", ""coverage_ratio"": 0.70, ""status"": ""ready"", ""coverage_cells"": [2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2] },
    { ""camera_id"": ""head_left"", ""coverage_ratio"": 0.56, ""status"": ""ready"", ""coverage_cells"": [2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2] },
    { ""camera_id"": ""head_right"", ""distortion_model"": ""pinhole"", ""coverage_ratio"": 0.64, ""status"": ""ready"", ""coverage_cells"": [2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2] }
  ],
  ""targets"": [
    {
      ""target_id"": ""stereo:head"",
      ""kind"": ""stereo"",
      ""status"": ""ready"",
      ""ready"": true,
      ""left_coverage_ratio"": 0.51,
      ""right_coverage_ratio"": 0.48
    }
  ]
}";
        t.Check(CalibrationQaSummary.TryParse(omittedThresholdsJson, out CalibrationQaSummary fb, out string fbErr), $"fallback payload parsed ({fbErr})");
        t.Check(fb.SummaryAdviceZh == "顶层advice_zh回退文案", "top-level advice_zh fallback works when summary_advice_zh omitted");

        QaCameraCoverage lw = fb.FindCameraById("left_wrist");
        QaCameraCoverage eq = fb.FindCameraById("custom_eq");
        QaCameraCoverage fish = fb.FindCameraById("custom_fish");
        QaCameraCoverage hl = fb.FindCameraById("head_left");
        QaCameraCoverage hr = fb.FindCameraById("head_right");
        QaTargetCoverage st = fb.FindTargetById("stereo:head");

        t.Near(lw.ReadyCoverage, 0.72, 1e-5, "left_wrist default fallback is 0.72 (NOT legacy 0.52)");
        t.Near(eq.ReadyCoverage, 0.72, 1e-5, "distortion_model=equidistant default fallback is 0.72");
        t.Near(fish.ReadyCoverage, 0.72, 1e-5, "distortion_model=fisheye default fallback is 0.72");
        t.Near(hl.ReadyCoverage, 0.64, 1e-5, "head_left pinhole default fallback is 0.64 (NOT legacy 0.52)");
        t.Near(hr.ReadyCoverage, 0.64, 1e-5, "head_right pinhole default fallback is 0.64");
        t.Near(st.LeftReadyCoverage, 0.52, 1e-5, "stereo:head left default threshold = 0.52");
        t.Near(st.RightReadyCoverage, 0.48, 1e-5, "stereo:head right default threshold = 0.48");

        // Verify local 3-cell corner cluster fallback on left_wrist (bottom two rows zero -> missing BL (15,20,21) & BR (19,23,24))
        t.Check(!lw.CornersOk && lw.CoveredCornerCount == 2 &&
                !QaCornerClusters.HasCorner(lw.MissingCornerMask, QaCornerCluster.TopLeft) &&
                !QaCornerClusters.HasCorner(lw.MissingCornerMask, QaCornerCluster.TopRight) &&
                QaCornerClusters.HasCorner(lw.MissingCornerMask, QaCornerCluster.BottomLeft) &&
                QaCornerClusters.HasCorner(lw.MissingCornerMask, QaCornerCluster.BottomRight),
            "local 5x5 corner cluster fallback detects missing BL(15,20,21) & BR(19,23,24)");

        // Hard gate rejects coverage below new default thresholds even when status=="ready"
        t.Check(!lw.IsReady, "left_wrist 60% < 72% & missing corners is NOT ready");
        t.Check(eq.IsReady, "equidistant 72% >= 72% & 4/4 corners & status=ready IS ready");
        t.Check(!fish.IsReady, "fisheye 70% < 72% is NOT ready even with status=ready");
        t.Check(!hl.IsReady, "pinhole head_left 56% < 64% is NOT ready (must not use old 52%)");
        t.Check(hr.IsReady, "pinhole head_right 64% >= 64% & 4/4 corners & status=ready IS ready");
        t.Check(!st.IsReady, "stereo:head with left=0.51 < 0.52 is NOT ready");

        // 2. Strict status=="ready" check: "passed" / "ok" / "collecting" / "" NEVER count as ready!
        string nonReadyStatusesJson = @"{
  ""schema_version"": 1, ""active"": true, ""state"": ""streaming"", ""seq"": 2,
  ""all_ready"": false, ""ready_to_finalize"": true,
  ""cameras"": [
    { ""camera_id"": ""head_left"", ""coverage_ratio"": 0.96, ""ready_coverage"": 0.64, ""corners_ok"": true, ""missing_corners"": [], ""status"": ""passed"" },
    { ""camera_id"": ""head_right"", ""coverage_ratio"": 0.96, ""ready_coverage"": 0.64, ""corners_ok"": true, ""missing_corners"": [], ""status"": ""ok"" },
    { ""camera_id"": ""left_wrist"", ""coverage_ratio"": 0.96, ""ready_coverage"": 0.72, ""corners_ok"": true, ""missing_corners"": [], ""status"": ""collecting"" },
    { ""camera_id"": ""right_wrist"", ""coverage_ratio"": 0.96, ""ready_coverage"": 0.72, ""corners_ok"": false, ""missing_corners"": [""右下""], ""status"": ""ready"" }
  ]
}";
        CalibrationQaSummary.TryParse(nonReadyStatusesJson, out CalibrationQaSummary strictS, out _);
        t.Check(!strictS.FindCameraById("head_left").IsReady, "status=passed is NOT ready (strict status==ready only)");
        t.Check(!strictS.FindCameraById("head_right").IsReady, "status=ok is NOT ready (strict status==ready only)");
        t.Check(!strictS.FindCameraById("left_wrist").IsReady, "status=collecting is NOT ready even at 96% coverage");
        t.Check(!strictS.FindCameraById("right_wrist").IsReady &&
                QaCornerClusters.HasCorner(strictS.FindCameraById("right_wrist").MissingCornerMask, QaCornerCluster.BottomRight),
            "status=ready with 1 missing corner (右下) is NOT ready");
        t.Check(!strictS.IsAllReady, "all_ready=false overrides ready_to_finalize=true");

        // 3. Top-level all_ready=true CANNOT relax an unready camera (1 missing corner cluster!)
        string serverBuggyAllReadyJson = @"{
  ""schema_version"": 1, ""active"": true, ""state"": ""streaming"", ""seq"": 3,
  ""all_ready"": true, ""ready_to_finalize"": true,
  ""cameras"": [
    { ""camera_id"": ""head_left"", ""coverage_ratio"": 0.88, ""ready_coverage"": 0.64, ""corners_ok"": true, ""missing_corners"": [], ""status"": ""ready"" },
    { ""camera_id"": ""left_wrist"", ""coverage_ratio"": 0.80, ""ready_coverage"": 0.72, ""corners_ok"": true, ""missing_corners"": [""top_left""], ""status"": ""ready"" }
  ]
}";
        CalibrationQaSummary.TryParse(serverBuggyAllReadyJson, out CalibrationQaSummary noRelax, out _);
        t.Check(!noRelax.FindCameraById("left_wrist").IsReady && !noRelax.IsAllReady,
            "even 1 missing corner blocks both camera and top-level IsAllReady (never relaxes)");

        // 4. Legacy ready_to_finalize fallback when all_ready omitted, still constrained by per-camera gates
        string legacyFallbackReadyJson = @"{
  ""schema_version"": 1, ""active"": true, ""state"": ""streaming"", ""seq"": 4,
  ""ready_to_finalize"": true,
  ""cameras"": [
    { ""camera_id"": ""head_left"", ""coverage_ratio"": 0.80, ""ready_threshold"": 0.64, ""corners_ok"": true, ""missing_corners"": [], ""status"": ""ready"" }
  ]
}";
        CalibrationQaSummary.TryParse(legacyFallbackReadyJson, out CalibrationQaSummary legacyOk, out _);
        t.Check(!legacyOk.HasAllReady && legacyOk.IsAllReady, "ready_to_finalize fallback succeeds when all cameras pass hard gates");
        t.Near(legacyOk.FindCameraById("head_left").ReadyCoverage, 0.64, 1e-5, "legacy ready_threshold honored when ready_coverage omitted");

        // 5. All-ready payload passes every hard gate
        CalibrationQaSummary.TryParse(BuildAllReadyPayloadJson(), out CalibrationQaSummary allOk, out _);
        t.Check(allOk.IsAllReady && allOk.ReadyCameraCount == 4 && !allOk.HasAnyUnreadyCamera,
            "full all_ready payload passes every camera, target, and top-level gate");

        // 6. P1-1 regression: real live_qa_http payload format omitting corners_ok / missing_corners / all_ready
        //    with corner-cluster cell counts == 1 (and cell_target_count == 2) + stereo dual grids with count == 1.
        //    Local fallback MUST use > 0 (matching robot live_qa_http & StarBase), NOT >= cell_target_count,
        //    so ready_to_finalize=true yields IsAllReady=true!
        string realServerFormatJson = @"{
  ""schema_version"": 1,
  ""active"": true,
  ""state"": ""streaming"",
  ""stage"": ""intrinsic"",
  ""session_id"": ""sess-real-live-qa"",
  ""seq"": 5,
  ""ready_to_finalize"": true,
  ""stereo_overlap"": { ""valid_pairs"": 22, ""target_pairs"": 20, ""ready"": true },
  ""handeye"": {
    ""left"": { ""samples"": 12, ""target"": 12, ""ready"": true },
    ""right"": { ""samples"": 12, ""target"": 12, ""ready"": true }
  },
  ""fk"": { ""samples"": 18, ""target"": 18, ""ready"": true },
  ""cameras"": [
    {
      ""camera_id"": ""head_left"",
      ""status"": ""ready"",
      ""cell_target_count"": 2,
      ""coverage_cells"": [1,0,1,0,1, 0,1,1,1,0, 1,1,2,1,1, 0,1,1,1,0, 1,0,1,0,1]
    },
    {
      ""camera_id"": ""head_right"",
      ""status"": ""ready"",
      ""cell_target_count"": 2,
      ""coverage_cells"": [0,1,1,1,0, 1,1,1,1,1, 1,1,2,1,1, 1,1,1,1,1, 0,1,1,1,0]
    },
    {
      ""camera_id"": ""left_wrist"",
      ""status"": ""ready"",
      ""cell_target_count"": 2,
      ""coverage_cells"": [1,1,1,1,1, 1,1,1,1,1, 1,1,1,1,1, 0,0,0,0,1, 1,0,0,0,1]
    },
    {
      ""camera_id"": ""right_wrist"",
      ""status"": ""ready"",
      ""cell_target_count"": 2,
      ""coverage_cells"": [0,0,1,0,0, 1,1,1,1,1, 1,1,1,1,1, 1,1,1,1,1, 0,1,1,1,0]
    }
  ],
  ""targets"": [
    {
      ""target_id"": ""stereo:head"",
      ""kind"": ""stereo"",
      ""status"": ""ready"",
      ""ready"": true,
      ""cell_target_count"": 2,
      ""valid_pairs"": 22,
      ""target_pairs"": 20,
      ""left_coverage_cells"": [1,1,1,1,1, 1,1,1,1,1, 1,1,1,0,0, 0,0,0,0,0, 0,0,0,0,0],
      ""right_coverage_cells"": [1,1,1,1,1, 1,1,1,1,1, 1,1,0,0,0, 0,0,0,0,0, 0,0,0,0,0]
    }
  ]
}";
        t.Check(CalibrationQaSummary.TryParse(realServerFormatJson, out CalibrationQaSummary realS, out string realErr),
            $"P1-1: real live_qa_http payload parsed ({realErr})");
        QaCameraCoverage realHl = realS.FindCameraById("head_left");
        QaCameraCoverage realLw = realS.FindCameraById("left_wrist");
        QaTargetCoverage realStereo = realS.FindTargetById("stereo:head");
        t.Check(realHl != null && realHl.CornersOk && realHl.CoveredCornerCount == 4 && realHl.IsReady,
            $"P1-1: head_left count=1 cells pass >0 corner & coverage gate (cov={realHl.CoverageRatio:F2}, req={realHl.ReadyCoverage:F2})");
        t.Check(realLw != null && realLw.CornersOk && realLw.CoveredCornerCount == 4 && realLw.IsReady,
            $"P1-1: left_wrist count=1 cells pass >0 corner & 0.72 coverage gate (cov={realLw.CoverageRatio:F2}, req={realLw.ReadyCoverage:F2})");
        t.Near(realStereo.LeftCoverageRatio, 13.0 / 25.0, 1e-5, "P1-1: stereo left_coverage_cells uses >0 (13/25 = 0.52)");
        t.Near(realStereo.RightCoverageRatio, 12.0 / 25.0, 1e-5, "P1-1: stereo right_coverage_cells uses >0 (12/25 = 0.48)");
        t.Check(realStereo.IsReady && realS.IsAllReady,
            "P1-1: real server format with ready_to_finalize=true and count=1 corners/stereo grids evaluates IsAllReady=true");

        return t.Checks;
    }

    private static int RunStateMachineTests()
    {
        Counter t = new Counter("QA_SM");
        CalibrationQaStateMachine sm = new CalibrationQaStateMachine();

        // 1. Starts hidden idle with 5s probe interval
        t.Check(sm.Phase == QaVisibilityPhase.HiddenIdle && !sm.ShouldShowAnyUi, "starts HiddenIdle");
        t.Near(sm.ComputeNextPollDelaySeconds(), 5.0, 1e-5, "idle probe interval = 5s");

        // Idle server response stays hidden
        CalibrationQaSummary.TryParse(BuildSamplePayloadJson(active: false, state: "idle", stage: "idle", seq: 1), out CalibrationQaSummary idlePayload, out _);
        QaStateUpdateResult rIdle = sm.ApplyHttp200(idlePayload, "\"e0\"", 10.0f);
        t.Check(sm.Phase == QaVisibilityPhase.HiddenIdle && !sm.ShouldShowAnyUi && !rIdle.VisibilityChanged, "idle payload stays hidden");

        // Idle error backoff (5s -> 8s -> 10s)
        sm.ApplyHttpError(15.0f);
        t.Near(sm.ComputeNextPollDelaySeconds(), 5.0, 1e-5, "idle failure 1 backoff = 5s");
        sm.ApplyHttpError(20.0f);
        t.Near(sm.ComputeNextPollDelaySeconds(), 8.0, 1e-5, "idle failure 2 backoff = 8s");
        sm.ApplyHttpError(28.0f);
        t.Near(sm.ComputeNextPollDelaySeconds(), 10.0, 1e-5, "idle failure 3 backoff = 10s");

        // 2. Active calibration starts -> auto-shows heatmaps + overview, switches to 1-2 Hz polling
        CalibrationQaSummary.TryParse(BuildSamplePayloadJson(active: true, state: "streaming", sessionId: "S1", seq: 10, staleAfterMs: 6000), out CalibrationQaSummary s1Seq10, out _);
        QaStateUpdateResult rAct = sm.ApplyHttp200(s1Seq10, "\"etag-10\"", 30.0f);
        t.Check(sm.Phase == QaVisibilityPhase.ActiveVisible && sm.ShouldShowHeatmaps && sm.ShouldShowOverview && rAct.DataChanged && rAct.VisibilityChanged,
            "active:true transitions to ActiveVisible");
        t.Check(sm.ConsecutiveFailures == 0 && sm.LastEtag == "\"etag-10\"" && sm.CurrentSeq == 10, "resets failures & stores ETag/seq");
        float activeInterval = sm.ComputeNextPollDelaySeconds();
        t.Check(activeInterval >= 0.5f && activeInterval <= 1.0f, $"active poll interval in 1-2 Hz range ({activeInterval:F2}s)");

        // 3. HTTP 304 Not Modified keeps session alive past stale_after_ms without rebuilding mesh
        QaStateUpdateResult r304a = sm.ApplyHttp304(34.0f);
        t.Check(!r304a.DataChanged && !r304a.VisibilityChanged && Math.Abs(sm.LastValidContactRealtime - 34.0f) < 1e-5f,
            "304 updates lastValidContactRealtime without DataChanged");
        QaStateUpdateResult rTickAlive = sm.Tick(38.0f); // 8s since seq=10, but only 4s since 304!
        t.Check(!rTickAlive.ClearedByStaleTimeout && sm.Phase == QaVisibilityPhase.ActiveVisible,
            "304 prevented false stale timeout when seq did not increment");

        // 4. Duplicate seq on HTTP 200 does not trigger DataChanged, still refreshes contact time
        QaStateUpdateResult rDup = sm.ApplyHttp200(s1Seq10, "\"etag-10\"", 40.0f);
        t.Check(!rDup.DataChanged && !rDup.DroppedOutOfOrderSeq && Math.Abs(sm.LastValidContactRealtime - 40.0f) < 1e-5f,
            "duplicate seq refreshes liveness with DataChanged=false");

        // 5. Out-of-order seq < current is dropped without overwriting LastEtag or refreshing keep-alive
        CalibrationQaSummary.TryParse(BuildSamplePayloadJson(active: true, state: "streaming", sessionId: "S1", seq: 9), out CalibrationQaSummary s1Seq9, out _);
        QaStateUpdateResult rStaleSeq = sm.ApplyHttp200(s1Seq9, "\"etag-9\"", 41.0f);
        t.Check(rStaleSeq.DroppedOutOfOrderSeq && !rStaleSeq.DataChanged && sm.CurrentSeq == 10,
            "out-of-order seq dropped without regressing state");
        t.Check(sm.LastEtag == "\"etag-10\"" && Math.Abs(sm.LastValidContactRealtime - 40.0f) < 1e-5f,
            "dropped out-of-order 200 preserves previous accepted ETag and does not refresh liveness");

        // 6. Manual QA OFF hides current session S1, but new session S2 auto-restores visibility!
        QaStateUpdateResult rUserOff = sm.SetUserEnabled(false);
        t.Check(sm.Phase == QaVisibilityPhase.ActiveUserHidden && !sm.ShouldShowAnyUi && rUserOff.VisibilityChanged,
            "manual QA OFF hides UI");
        CalibrationQaSummary.TryParse(BuildSamplePayloadJson(active: true, state: "solving", sessionId: "S1", seq: 11), out CalibrationQaSummary s1Seq11, out _);
        sm.ApplyHttp200(s1Seq11, "\"etag-11\"", 42.0f);
        t.Check(sm.Phase == QaVisibilityPhase.ActiveUserHidden && !sm.ShouldShowAnyUi && sm.CurrentSeq == 11,
            "same session S1 stays hidden after QA OFF");
        CalibrationQaSummary.TryParse(BuildSamplePayloadJson(active: true, state: "streaming", sessionId: "S2", seq: 1), out CalibrationQaSummary s2Seq1, out _);
        QaStateUpdateResult rNewSess = sm.ApplyHttp200(s2Seq1, "\"etag-s2-1\"", 43.0f);
        t.Check(sm.UserEnabled && sm.Phase == QaVisibilityPhase.ActiveVisible && sm.ShouldShowHeatmaps && sm.ShouldShowOverview && rNewSess.VisibilityChanged,
            "new session_id S2 auto-restores QA visibility");

        // 7. Active error backoff (1s -> 2s -> 5s) + stale_after_ms (6s) immediately clears grid & hides
        sm.ApplyHttpError(44.0f);
        t.Near(sm.ComputeNextPollDelaySeconds(), 1.0, 1e-5, "active failure 1 backoff = 1s");
        sm.ApplyHttpError(46.0f);
        t.Near(sm.ComputeNextPollDelaySeconds(), 2.0, 1e-5, "active failure 2 backoff = 2s");
        sm.ApplyHttpError(48.0f);
        t.Near(sm.ComputeNextPollDelaySeconds(), 5.0, 1e-5, "active failure 3 backoff = 5s");
        t.Check(sm.Phase == QaVisibilityPhase.ActiveVisible, "still visible at 5.0s <= 6.0s");

        QaStateUpdateResult rStale = sm.Tick(49.5f); // 49.5 - 43.0 = 6.5s > 6.0s
        t.Check(rStale.ClearedByStaleTimeout && rStale.VisibilityChanged && rStale.DataChanged &&
                sm.Phase == QaVisibilityPhase.HiddenIdle && sm.CurrentSummary == null && sm.LastEtag == string.Empty,
            "stale_after_ms clears summary, ETag, and collapses to HiddenIdle");

        // 8. Terminal state (succeeded / failed / aborted) holds overview for ~6s then auto-collapses and stays dismissed
        CalibrationQaSummary.TryParse(BuildSamplePayloadJson(active: true, state: "verifying", sessionId: "S3", seq: 5), out CalibrationQaSummary s3Active, out _);
        sm.ApplyHttp200(s3Active, "\"etag-s3-5\"", 60.0f);
        CalibrationQaSummary.TryParse(BuildSamplePayloadJson(active: false, state: "succeeded", stage: "verify", sessionId: "S3", seq: 6, allReady: true, readyToFinalize: true), out CalibrationQaSummary s3Done, out _);
        QaStateUpdateResult rTerm = sm.ApplyHttp200(s3Done, "\"etag-s3-6\"", 61.0f);
        t.Check(sm.Phase == QaVisibilityPhase.TerminalHoldVisible && sm.ShouldShowOverview && !sm.ShouldShowHeatmaps && rTerm.DataChanged,
            "terminal succeeded enters TerminalHoldVisible (overview shown, video heatmap cleared)");
        t.Check(!sm.Tick(66.5f).CollapsedAfterTerminalHold && sm.ShouldShowOverview, "terminal hold still visible at 5.5s");
        QaStateUpdateResult rCollapse = sm.Tick(67.1f); // 6.1s >= 6.0s
        t.Check(rCollapse.CollapsedAfterTerminalHold && rCollapse.VisibilityChanged && sm.Phase == QaVisibilityPhase.HiddenIdle && !sm.ShouldShowAnyUi,
            "terminal hold auto-collapses after 6s");
        // Subsequent idle probe returning same S3:succeeded must NOT re-open card
        sm.ApplyHttp200(s3Done, "\"etag-s3-6\"", 72.0f);
        t.Check(sm.Phase == QaVisibilityPhase.HiddenIdle && !sm.ShouldShowAnyUi,
            "dismissed terminal state does not re-open on subsequent probes");

        // 9. P1-2 regression: high seq 200 -> out-of-order low seq 200 (with new ETag) dropped & ETag unchanged
        // -> subsequent 304 for stale ETag cannot falsely keep alive stale heatmap past stale_after_ms
        CalibrationQaStateMachine smP1 = new CalibrationQaStateMachine();
        CalibrationQaSummary.TryParse(BuildSamplePayloadJson(active: true, state: "streaming", sessionId: "S4", seq: 20, staleAfterMs: 6000), out CalibrationQaSummary s4Seq20, out _);
        CalibrationQaSummary.TryParse(BuildSamplePayloadJson(active: true, state: "streaming", sessionId: "S4", seq: 15, staleAfterMs: 6000), out CalibrationQaSummary s4Seq15, out _);
        smP1.ApplyHttp200(s4Seq20, "\"etag-20\"", 100.0f);
        QaStateUpdateResult p1Drop = smP1.ApplyHttp200(s4Seq15, "\"etag-15\"", 104.0f);
        t.Check(p1Drop.DroppedOutOfOrderSeq && smP1.CurrentSeq == 20 && smP1.LastEtag == "\"etag-20\"" &&
                Math.Abs(smP1.LastValidContactRealtime - 100.0f) < 1e-5f,
            "P1-2: dropped low-seq 200 keeps accepted ETag \"etag-20\" and original contact timestamp");
        QaStateUpdateResult p1Bad304 = smP1.ApplyHttp304(105.0f, "\"etag-15\"");
        t.Check(Math.Abs(smP1.LastValidContactRealtime - 100.0f) < 1e-5f && !p1Bad304.ClearedByStaleTimeout,
            "P1-2: 304 carrying mismatched stale ETag does not refresh keep-alive");
        QaStateUpdateResult p1Expire = smP1.Tick(106.5f);
        t.Check(p1Expire.ClearedByStaleTimeout && smP1.Phase == QaVisibilityPhase.HiddenIdle &&
                smP1.CurrentSummary == null && smP1.LastEtag == string.Empty,
            "P1-2: stale heatmap clears after stale_after_ms without being kept alive");
        smP1.ApplyHttp304(107.0f, "\"etag-15\"");
        t.Check(smP1.Phase == QaVisibilityPhase.HiddenIdle && !smP1.ShouldShowAnyUi,
            "P1-2: subsequent 304 after stale clear cannot revive hidden state");

        return t.Checks;
    }

    private static int RunHeatmapGeometryAndMeshTests()
    {
        Counter t = new Counter("QA_GEOM");
        Rect graphicRect = new Rect(-400f, -225f, 800f, 450f);
        Rect leftUv = new Rect(0f, 0f, 0.5f, 1f);
        Rect rightUv = new Rect(0.5f, 0f, 0.5f, 1f);
        Rect fullUv = new Rect(0f, 0f, 1f, 1f);

        // Head left (0,0) top-left -> x in [-400,-320], y in [135,225]
        Rect hlTopLeft = CalibrationHeatmapGraphic.ComputeCellLocalRect(graphicRect, leftUv, 5, 5, 0, 0, "stream", 0);
        t.Near(hlTopLeft.xMin, -400f, 1e-4, "head_left (0,0) xMin");
        t.Near(hlTopLeft.xMax, -320f, 1e-4, "head_left (0,0) xMax");
        t.Near(hlTopLeft.yMin, 135f, 1e-4, "head_left (0,0) yMin (top row)");
        t.Near(hlTopLeft.yMax, 225f, 1e-4, "head_left (0,0) yMax (top edge)");

        // Head right (4,4) bottom-right -> x in [320,400], y in [-225,-135]
        Rect hrBotRight = CalibrationHeatmapGraphic.ComputeCellLocalRect(graphicRect, rightUv, 5, 5, 4, 4, "stream", 0);
        t.Near(hrBotRight.xMin, 320f, 1e-4, "head_right (4,4) xMin");
        t.Near(hrBotRight.xMax, 400f, 1e-4, "head_right (4,4) xMax");
        t.Near(hrBotRight.yMin, -225f, 1e-4, "head_right (4,4) yMin (bottom edge)");
        t.Near(hrBotRight.yMax, -135f, 1e-4, "head_right (4,4) yMax");

        // cells_coord_space == "stream" with image_rotation == 180 does NOT double-flip
        Rect streamRot = CalibrationHeatmapGraphic.ComputeCellLocalRect(graphicRect, fullUv, 5, 5, 0, 0, "stream", 180);
        t.Near(streamRot.xMin, -400f, 1e-4, "stream + rot180 keeps top-left x");
        t.Near(streamRot.yMax, 225f, 1e-4, "stream + rot180 keeps top-left y");

        // cells_coord_space != "stream" with image_rotation == 180 flips (0,0) -> (4,4) bottom-right
        Rect rawRot = CalibrationHeatmapGraphic.ComputeCellLocalRect(graphicRect, fullUv, 5, 5, 0, 0, "raw", 180);
        t.Near(rawRot.xMax, 400f, 1e-4, "raw + rot180 flips x to right edge");
        t.Near(rawRot.yMin, -225f, 1e-4, "raw + rot180 flips y to bottom edge");

        // Exact 5x5 three-cell corner cluster mapping: (0,1,5), (3,4,9), (15,20,21), (19,23,24)
        int classifiedCornerCells = 0;
        for (int idx = 0; idx < 25; idx++)
        {
            int r = idx / 5;
            int c = idx % 5;
            bool isCorner = QaCornerClusters.TryClassifyCell(5, 5, r, c, out QaCornerCluster cl);
            if (idx == 0 || idx == 1 || idx == 5)
            {
                t.Check(isCorner && cl == QaCornerCluster.TopLeft, $"cell {idx} in TL (0,1,5)");
                classifiedCornerCells++;
            }
            else if (idx == 3 || idx == 4 || idx == 9)
            {
                t.Check(isCorner && cl == QaCornerCluster.TopRight, $"cell {idx} in TR (3,4,9)");
                classifiedCornerCells++;
            }
            else if (idx == 15 || idx == 20 || idx == 21)
            {
                t.Check(isCorner && cl == QaCornerCluster.BottomLeft, $"cell {idx} in BL (15,20,21)");
                classifiedCornerCells++;
            }
            else if (idx == 19 || idx == 23 || idx == 24)
            {
                t.Check(isCorner && cl == QaCornerCluster.BottomRight, $"cell {idx} in BR (19,23,24)");
                classifiedCornerCells++;
            }
            else
            {
                t.Check(!isCorner, $"cell {idx} is NOT in any 3-cell corner cluster");
            }
        }
        t.Check(classifiedCornerCells == 12, "exact 12 cells belong to the 4 three-cell corner clusters");

        // Calibration-grade non-occluding alpha ranges (including missing corner cluster highlight!)
        t.Check(CalibrationHeatmapGraphic.OverlayCoveredFill.a >= 0.10f && CalibrationHeatmapGraphic.OverlayCoveredFill.a <= 0.18f,
            "covered fill alpha in [0.10, 0.18]");
        t.Check(CalibrationHeatmapGraphic.OverlayMissingFill.a >= 0.04f && CalibrationHeatmapGraphic.OverlayMissingFill.a <= 0.08f,
            "missing fill alpha in [0.04, 0.08]");
        t.Check(CalibrationHeatmapGraphic.OverlayMissingCornerFill.a > 0f && CalibrationHeatmapGraphic.OverlayMissingCornerFill.a <= 0.10f,
            "missing corner cluster fill alpha stays non-occluding (<= 0.10)");

        // Mesh vertex population + seq deduplication + missing corner cluster L-bracket geometry + ClearAndHide
        GameObject host = new GameObject("TestHeatmapGraphic", typeof(RectTransform), typeof(CanvasRenderer), typeof(CalibrationHeatmapGraphic));
        try
        {
            CalibrationHeatmapGraphic graphic = host.GetComponent<CalibrationHeatmapGraphic>();
            CalibrationQaSummary.TryParse(BuildSamplePayloadJson(), out CalibrationQaSummary summary, out _);
            List<QaCameraCoverage> headCams = new List<QaCameraCoverage>();
            summary.FindCamerasForPort(12345, headCams);

            t.Check(graphic.ApplyCameras(42, "S1", true, headCams) && graphic.enabled && graphic.VertexRebuildCount == 1,
                "first ApplyCameras enables graphic and triggers rebuild");
            t.Check(!graphic.ApplyCameras(42, "S1", true, headCams) && graphic.VertexRebuildCount == 1,
                "identical seq skips SetVerticesDirty()");
            t.Check(graphic.GetSliceMissingCornerMask(0) == 0 && graphic.GetSliceMissingCornerMask(1) != 0,
                "head_left has 0 missing corners while head_right carries missing corner mask");

            Color32 expectedBracket = CalibrationHeatmapGraphic.OverlayMissingCornerBracket;
            using (VertexHelper vh = new VertexHelper())
            {
                graphic.PopulateMeshForRect(vh, graphicRect);
                t.Check(vh.currentVertCount > 0, $"populated vertices for 2 SBS 5x5 grids (verts={vh.currentVertCount})");
                UIVertex v = default;
                bool allInBounds = true;
                bool hasLeftHalf = false;
                bool hasRightHalf = false;
                int bracketVertsLeftHalf = 0;
                int bracketVertsRightHalf = 0;
                for (int i = 0; i < vh.currentVertCount; i++)
                {
                    vh.PopulateUIVertex(ref v, i);
                    if (v.position.x < graphicRect.xMin - 0.1f || v.position.x > graphicRect.xMax + 0.1f ||
                        v.position.y < graphicRect.yMin - 0.1f || v.position.y > graphicRect.yMax + 0.1f)
                    {
                        allInBounds = false;
                    }
                    if (v.position.x < -1f) hasLeftHalf = true;
                    if (v.position.x > 1f) hasRightHalf = true;
                    if (v.color.r == expectedBracket.r && v.color.g == expectedBracket.g &&
                        v.color.b == expectedBracket.b && v.color.a == expectedBracket.a)
                    {
                        if (v.position.x < 0f) bracketVertsLeftHalf++;
                        else bracketVertsRightHalf++;
                    }
                }
                t.Check(allInBounds && hasLeftHalf && hasRightHalf, "all SBS heatmap vertices stay inside graphicRect and span both halves");
                t.Check(bracketVertsLeftHalf == 0 && bracketVertsRightHalf > 0,
                    $"missing corner L-brackets emitted ONLY on right SBS half (left={bracketVertsLeftHalf}, right={bracketVertsRightHalf})");
            }

            // Test raw + image_rotation=180 corner cluster flip (TL (0,1,5) flips to bottom-right quadrant)
            QaCameraCoverage rotCam = new QaCameraCoverage
            {
                CameraId = "right_wrist",
                Rows = 5,
                Cols = 5,
                CoverageCells = new int[25],
                CellTargetCount = 2,
                UvRect = fullUv,
                CellsCoordSpace = "raw",
                ImageRotation = 180,
                MissingCornerMask = QaCornerClusters.TopLeftBit,
            };
            graphic.ApplyCameras(43, "S1", true, new List<QaCameraCoverage> { rotCam });
            using (VertexHelper vhRot = new VertexHelper())
            {
                graphic.PopulateMeshForRect(vhRot, graphicRect);
                UIVertex v = default;
                int bracketVertsInBotRight = 0;
                int bracketVertsElsewhere = 0;
                for (int i = 0; i < vhRot.currentVertCount; i++)
                {
                    vhRot.PopulateUIVertex(ref v, i);
                    if (v.color.r == expectedBracket.r && v.color.g == expectedBracket.g &&
                        v.color.b == expectedBracket.b && v.color.a == expectedBracket.a)
                    {
                        // Flipped TL (0,1,5) lands on cols {3,4} (x >= 80) and rows {3,4} (y <= -45)
                        if (v.position.x >= 79.5f && v.position.y <= -44.5f) bracketVertsInBotRight++;
                        else bracketVertsElsewhere++;
                    }
                }
                t.Check(bracketVertsInBotRight > 0 && bracketVertsElsewhere == 0,
                    $"raw+rot180 flips TL(0,1,5) warning bracket cleanly to bottom-right (inBR={bracketVertsInBotRight}, other={bracketVertsElsewhere})");
            }

            graphic.ClearAndHide();
            t.Check(!graphic.enabled && graphic.SliceCount == 0, "ClearAndHide disables graphic");
            using (VertexHelper vhEmpty = new VertexHelper())
            {
                graphic.PopulateMeshForRect(vhEmpty, graphicRect);
                t.Check(vhEmpty.currentVertCount == 0, "hidden graphic emits 0 vertices");
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(host);
        }

        return t.Checks;
    }

    private static int RunEndpointResolutionTests()
    {
        Counter t = new Counter("QA_ENDPOINT");

        // Full priority chain: video_peer > audio_host > vision_store > tcp_target > pc_store
        CalibrationQaEndpointInputs all = new CalibrationQaEndpointInputs
        {
            ActiveVideoPeerAddress = "192.168.10.11",
            ActiveAudioHost = "192.168.10.12",
            VisionStoreAddress = "192.168.10.13",
            TcpTargetIp = "192.168.10.14",
            PcServiceAddress = "192.168.10.15",
        };
        ResolvedQaEndpoint r1 = CalibrationQaEndpointResolver.Resolve(in all);
        t.Check(r1.Source == "video_peer" && r1.Url == "http://192.168.10.11:27431/api/qa-summary", $"priority 1 video_peer ({r1.Url})");

        // Loopback 127.0.0.1 in video_peer is skipped -> falls back to audio_host
        all.ActiveVideoPeerAddress = "127.0.0.1";
        ResolvedQaEndpoint r2 = CalibrationQaEndpointResolver.Resolve(in all);
        t.Check(r2.Source == "audio_host" && r2.Url == "http://192.168.10.12:27431/api/qa-summary", "loopback skipped -> audio_host");

        // Empty / localhost audio_host skipped -> vision_store
        all.ActiveAudioHost = "localhost";
        ResolvedQaEndpoint r3 = CalibrationQaEndpointResolver.Resolve(in all);
        t.Check(r3.Source == "vision_store" && r3.Url == "http://192.168.10.13:27431/api/qa-summary", "priority 3 vision_store");

        // Vision store empty -> tcp_target
        all.VisionStoreAddress = "";
        ResolvedQaEndpoint r4 = CalibrationQaEndpointResolver.Resolve(in all);
        t.Check(r4.Source == "tcp_target" && r4.Url == "http://192.168.10.14:27431/api/qa-summary", "priority 4a tcp_target");

        // tcp_target default 127.0.0.1 skipped -> pc_store
        all.TcpTargetIp = "127.0.0.1";
        ResolvedQaEndpoint r5 = CalibrationQaEndpointResolver.Resolve(in all);
        t.Check(r5.Source == "pc_store" && r5.Url == "http://192.168.10.15:27431/api/qa-summary", "priority 4b pc_store");

        // Intent extra qa_summary_url overrides auto sources (relay != robot IP)
        all.ActiveVideoPeerAddress = "192.168.10.11";
        all.IntentQaSummaryUrl = "http://10.0.0.88:19999/api/qa-summary";
        ResolvedQaEndpoint rIntent = CalibrationQaEndpointResolver.Resolve(in all);
        t.Check(rIntent.Source == "intent" && rIntent.Url == "http://10.0.0.88:19999/api/qa-summary", "intent qa_summary_url takes precedence over auto");

        // Manual host override from overview card takes highest precedence
        all.ManualHostOverride = "10.0.0.99";
        ResolvedQaEndpoint rOverride = CalibrationQaEndpointResolver.Resolve(in all);
        t.Check(rOverride.Source == "override" && rOverride.Url == "http://10.0.0.99:27431/api/qa-summary", "manual override takes precedence");

        // All empty/loopback -> invalid
        CalibrationQaEndpointInputs empty = new CalibrationQaEndpointInputs
        {
            ActiveVideoPeerAddress = "127.0.0.1",
            ActiveAudioHost = "0.0.0.0",
            TcpTargetIp = "::1",
        };
        t.Check(!CalibrationQaEndpointResolver.Resolve(in empty).IsValid, "all loopback/empty yields invalid endpoint");

        // Persistence round-trip
        string savedBefore = CalibrationQaEndpointResolver.LoadHostOverride();
        try
        {
            t.Check(CalibrationQaEndpointResolver.TrySaveHostOverride("192.168.50.7:27431", out string disp) &&
                    disp == "192.168.50.7" &&
                    CalibrationQaEndpointResolver.LoadHostOverride() == "192.168.50.7:27431",
                "host override persistence round-trip");
            CalibrationQaEndpointResolver.ClearHostOverride();
            t.Check(CalibrationQaEndpointResolver.LoadHostOverride() == string.Empty, "host override clear");
        }
        finally
        {
            if (string.IsNullOrEmpty(savedBefore))
            {
                CalibrationQaEndpointResolver.ClearHostOverride();
            }
            else
            {
                CalibrationQaEndpointResolver.TrySaveHostOverride(savedBefore, out _);
            }
        }

        return t.Checks;
    }

    private static int RunFontSafetyAndCopyTests()
    {
        Counter t = new Counter("QA_FONT");

        // Simulating LegacyRuntime.ttf (ASCII-only, no CJK glyphs)
        Func<char, bool> asciiOnly = c => c >= 0x20 && c <= 0x7E;
        string s1 = CalibrationQaFontHelper.SelectSafeText(asciiOnly, "未达标·继续采集（勿停止）", "NOT READY - KEEP COLLECTING (DO NOT STOP)", "NOT READY");
        t.Check(s1 == "NOT READY - KEEP COLLECTING (DO NOT STOP)" && CalibrationQaFontHelper.IsAsciiPrintable(s1),
            "ASCII-only font falls back from Chinese warning to EN warning with zero non-ASCII chars");

        // Non-ASCII punctuation & >= symbol sanitized cleanly on ASCII-only font
        string s2 = CalibrationQaFontHelper.SelectSafeText(asciiOnly, "当前 48% / 需 ≥72%", "48% / ≥72% · Corners 2/4", "NOT READY");
        t.Check(CalibrationQaFontHelper.IsAsciiPrintable(s2) && s2.Contains("48%") && s2.Contains(">=72%"),
            "non-ASCII >= and middot sanitized cleanly for ASCII-only font");

        // CJK font lacking only '≥' preserves Chinese by adapting '≥' -> '>='
        Func<char, bool> cjkWithoutGeq = c => c != '≥';
        string s3 = CalibrationQaFontHelper.SelectSafeText(cjkWithoutGeq, "当前 48% / 需 ≥72% · 角簇 2/4", "48% / >=72%", "NOT READY");
        t.Check(s3.Contains("当前 48%") && s3.Contains(">=72%") && s3.Contains("角簇 2/4"),
            "CJK font missing '≥' adapts symbol to '>=' without dropping Chinese copy");

        // Partial CJK glyph support (missing Chinese char) -> falls back cleanly to EN (zero partial tofu)
        Func<char, bool> missingOneChar = c => c != '板';
        string s4 = CalibrationQaFontHelper.SelectSafeText(missingOneChar, "移动标定板", "Move calibration board", "MOVE");
        t.Check(s4 == "Move calibration board", "missing single CJK glyph falls back cleanly to EN");

        // Full CJK font -> renders Chinese text directly
        Func<char, bool> fullCjk = _ => true;
        string s5 = CalibrationQaFontHelper.SelectSafeText(fullCjk, "未达标·继续采集（勿停止）", "NOT READY", "NOT READY");
        t.Check(s5 == "未达标·继续采集（勿停止）", "full CJK font renders Chinese hard-gate headline");

        // Plain copy formatting & zero internal key leakage checks
        CalibrationQaSummary.TryParse(BuildSamplePayloadJson(), out CalibrationQaSummary notReady, out _);
        string zhHeadline = CalibrationQaCopyFormatter.FormatGateHeadlineZh(notReady);
        string enHeadline = CalibrationQaCopyFormatter.FormatGateHeadlineEn(notReady);
        string zhDetail = CalibrationQaCopyFormatter.FormatGateDetailZh(notReady);
        string enDetail = CalibrationQaCopyFormatter.FormatGateDetailEn(notReady);
        string zhAdvice = CalibrationQaCopyFormatter.FormatSummaryAdviceZh(notReady);
        string enAdvice = CalibrationQaCopyFormatter.FormatSummaryAdviceEn(notReady);
        QaCameraCoverage lw = notReady.FindCameraById("left_wrist");
        string lwProgZh = CalibrationQaCopyFormatter.FormatCameraProgressZh(lw);
        string lwProgEn = CalibrationQaCopyFormatter.FormatCameraProgressEn(lw);

        t.Check(zhHeadline == "未达标·继续采集（勿停止）", $"unready Zh headline exact ({zhHeadline})");
        t.Check(enHeadline == "NOT READY - KEEP COLLECTING (DO NOT STOP)", $"unready En headline exact ({enHeadline})");
        t.Check(lwProgZh.Contains("48%") && lwProgZh.Contains("≥72%") && lwProgZh.Contains("角簇 2/4") && lwProgZh.Contains("缺左下/右下"),
            $"unready Zh camera progress shows gap & missing corners ({lwProgZh})");
        t.Check(lwProgEn.Contains("48%") && lwProgEn.Contains(">=72%") && lwProgEn.Contains("Corners 2/4") && lwProgEn.Contains("BL/BR"),
            $"unready En camera progress shows gap & missing corners ({lwProgEn})");
        t.Check(!CalibrationQaCopyFormatter.ContainsInternalKeyLeak(zhHeadline) &&
                !CalibrationQaCopyFormatter.ContainsInternalKeyLeak(zhDetail) &&
                !CalibrationQaCopyFormatter.ContainsInternalKeyLeak(zhAdvice) &&
                !CalibrationQaCopyFormatter.ContainsInternalKeyLeak(enHeadline) &&
                !CalibrationQaCopyFormatter.ContainsInternalKeyLeak(enDetail) &&
                !CalibrationQaCopyFormatter.ContainsInternalKeyLeak(enAdvice),
            "formatted operator copy has zero internal schema keys");

        // Deliberately polluted backend advice containing internal keys is sanitized completely
        string pollutedJson = @"{
  ""schema_version"": 1, ""active"": true, ""state"": ""streaming"", ""seq"": 50, ""all_ready"": false,
  ""summary_advice_zh"": ""left_wrist 未达 ready_coverage，missing_corners 包含 top_left 和 bottom_right"",
  ""summary_advice_en"": ""left_wrist failed ready_coverage with missing_corners top_left bottom_right"",
  ""cameras"": [
    {
      ""camera_id"": ""left_wrist"", ""coverage_ratio"": 0.48, ""ready_coverage"": 0.72,
      ""corners_ok"": false, ""missing_corners"": [""top_left"", ""bottom_right""], ""status"": ""collecting""
    }
  ]
}";
        CalibrationQaSummary.TryParse(pollutedJson, out CalibrationQaSummary polluted, out _);
        string sanitizedZh = CalibrationQaCopyFormatter.FormatSummaryAdviceZh(polluted);
        string sanitizedEn = CalibrationQaCopyFormatter.FormatSummaryAdviceEn(polluted);
        t.Check(!CalibrationQaCopyFormatter.ContainsInternalKeyLeak(sanitizedZh) && sanitizedZh.Contains("左腕相机"),
            $"polluted Zh advice sanitized without internal keys ({sanitizedZh})");
        t.Check(!CalibrationQaCopyFormatter.ContainsInternalKeyLeak(sanitizedEn) && sanitizedEn.Contains("Left Wrist"),
            $"polluted En advice sanitized without internal keys ({sanitizedEn})");

        // Missing-corner plain Chinese guidance when backend omits summary_advice_zh
        string noAdviceJson = @"{
  ""schema_version"": 1, ""active"": true, ""state"": ""streaming"", ""seq"": 51, ""all_ready"": false,
  ""cameras"": [
    {
      ""camera_id"": ""left_wrist"", ""coverage_ratio"": 0.76, ""ready_coverage"": 0.72,
      ""corners_ok"": false, ""missing_corners"": [""top_left"", ""bottom_right""], ""status"": ""collecting""
    }
  ]
}";
        CalibrationQaSummary.TryParse(noAdviceJson, out CalibrationQaSummary noAdv, out _);
        string genAdviceZh = CalibrationQaCopyFormatter.FormatSummaryAdviceZh(noAdv);
        t.Check(genAdviceZh.Contains("缺左上/右下角，请把标定板推到对应角落") && !CalibrationQaCopyFormatter.ContainsInternalKeyLeak(genAdviceZh),
            $"generated plain Zh corner guidance ({genAdviceZh})");

        // P1-2 regression: when IsAllReady == false, contradictory backend "can finish / completed / ready to finalize"
        // advice MUST NOT be passed through; formatter MUST output gap-driven "keep collecting" copy instead.
        string contradictoryZhJson = @"{
  ""schema_version"": 1, ""active"": true, ""state"": ""streaming"", ""seq"": 52, ""all_ready"": false,
  ""summary_advice_zh"": ""采集已完成，全部达标，可以结束标定并提交"",
  ""summary_advice_en"": ""Coverage ready. Safe to finish and ready to finalize."",
  ""cameras"": [
    {
      ""camera_id"": ""left_wrist"", ""coverage_ratio"": 0.48, ""ready_coverage"": 0.72,
      ""corners_ok"": false, ""missing_corners"": [""bottom_left"", ""bottom_right""], ""status"": ""collecting""
    }
  ]
}";
        CalibrationQaSummary.TryParse(contradictoryZhJson, out CalibrationQaSummary contraSum, out _);
        string contraOutZh = CalibrationQaCopyFormatter.FormatSummaryAdviceZh(contraSum);
        string contraOutEn = CalibrationQaCopyFormatter.FormatSummaryAdviceEn(contraSum);
        t.Check(!CalibrationQaCopyFormatter.ContainsContradictoryReadyOrFinishCopy(contraOutZh) &&
                !contraOutZh.Contains("可以结束") && !contraOutZh.Contains("已完成") && !contraOutZh.Contains("可提交") &&
                contraOutZh.Contains("48%") && contraOutZh.Contains("72%") && contraOutZh.Contains("缺左下/右下"),
            $"P1-2: contradictory Zh finish advice suppressed when unready ({contraOutZh})");
        t.Check(!CalibrationQaCopyFormatter.ContainsContradictoryReadyOrFinishCopy(contraOutEn) &&
                !contraOutEn.ToLowerInvariant().Contains("ready to finalize") &&
                !contraOutEn.ToLowerInvariant().Contains("safe to finish") &&
                contraOutEn.Contains("48%") && contraOutEn.Contains(">=72%") && contraOutEn.Contains("BL/BR"),
            $"P1-2: contradictory En finish advice suppressed when unready ({contraOutEn})");

        // P1-2 edge case: all cameras individually ready, but top-level all_ready=false (e.g. stereo/handeye pending)
        // with contradictory backend "可结束标定" -> falls back to explicit "尚未全部达标，请继续采集，切勿提前停止".
        string contradictoryNoWorstJson = @"{
  ""schema_version"": 1, ""active"": true, ""state"": ""streaming"", ""seq"": 53, ""all_ready"": false,
  ""summary_advice_zh"": ""已达标，可停止采集"",
  ""summary_advice_en"": ""All ready, you can stop collecting."",
  ""cameras"": [
    { ""camera_id"": ""head_left"", ""coverage_ratio"": 0.88, ""ready_coverage"": 0.64, ""corners_ok"": true, ""missing_corners"": [], ""status"": ""ready"" }
  ]
}";
        CalibrationQaSummary.TryParse(contradictoryNoWorstJson, out CalibrationQaSummary contraNoWorst, out _);
        string contraFallbackZh = CalibrationQaCopyFormatter.FormatSummaryAdviceZh(contraNoWorst);
        string contraFallbackEn = CalibrationQaCopyFormatter.FormatSummaryAdviceEn(contraNoWorst);
        t.Check(!CalibrationQaCopyFormatter.ContainsContradictoryReadyOrFinishCopy(contraFallbackZh) &&
                contraFallbackZh.Contains("尚未全部达标") && contraFallbackZh.Contains("切勿提前停止"),
            $"P1-2: contradictory Zh advice falls back to explicit do-not-stop copy ({contraFallbackZh})");
        t.Check(!CalibrationQaCopyFormatter.ContainsContradictoryReadyOrFinishCopy(contraFallbackEn) &&
                contraFallbackEn.ToLowerInvariant().Contains("keep collecting"),
            $"P1-2: contradictory En advice falls back to explicit keep-collecting copy ({contraFallbackEn})");

        // P1-2 R2 regression: real robot live_qa_http.py English copy "All targets ready, finish recording"
        // with ready_to_finalize=true while PICO hard gate evaluates IsAllReady=false MUST be discarded
        // structurally (and also caught by phrase guard when ready_to_finalize=false).
        string realRobotFinishCopyJson = @"{
  ""schema_version"": 1, ""active"": true, ""state"": ""streaming"", ""seq"": 54,
  ""ready_to_finalize"": true,
  ""summary_advice_zh"": ""覆盖充分，可结束录制"",
  ""summary_advice_en"": ""All targets ready, finish recording"",
  ""cameras"": [
    {
      ""camera_id"": ""left_wrist"", ""coverage_ratio"": 0.60, ""ready_coverage"": 0.72,
      ""corners_ok"": false, ""missing_corners"": [""bottom_left""], ""status"": ""collecting""
    }
  ]
}";
        CalibrationQaSummary.TryParse(realRobotFinishCopyJson, out CalibrationQaSummary r2Contra, out _);
        string r2Zh = CalibrationQaCopyFormatter.FormatSummaryAdviceZh(r2Contra);
        string r2En = CalibrationQaCopyFormatter.FormatSummaryAdviceEn(r2Contra);
        t.Check(!r2Contra.IsAllReady && r2Contra.ReadyToFinalize, "P1-2 R2: hard gate keeps IsAllReady=false when camera unready despite ready_to_finalize=true");
        t.Check(!r2Zh.Contains("结束录制") && !r2Zh.Contains("All targets ready") && !r2Zh.Contains("finish recording") &&
                r2Zh.Contains("60%") && r2Zh.Contains("72%") && r2Zh.Contains("缺左下"),
            $"P1-2 R2: structural guard drops backend Zh finish copy when server ready_to_finalize disagrees ({r2Zh})");
        t.Check(!r2En.ToLowerInvariant().Contains("finish recording") && !r2En.ToLowerInvariant().Contains("all targets ready") &&
                r2En.Contains("60%") && r2En.Contains(">=72%") && r2En.Contains("BL"),
            $"P1-2 R2: structural guard drops real robot En 'All targets ready, finish recording' ({r2En})");
        t.Check(CalibrationQaCopyFormatter.ContainsContradictoryReadyOrFinishCopy("All targets ready, finish recording"),
            "P1-2 R2: phrase list also catches 'All targets ready, finish recording' as double insurance");

        // All-ready headline
        CalibrationQaSummary.TryParse(BuildAllReadyPayloadJson(), out CalibrationQaSummary readySum, out _);
        t.Check(CalibrationQaCopyFormatter.FormatGateHeadlineZh(readySum) == "全部达标·可结束标定", "all_ready Zh headline exact");
        t.Check(CalibrationQaCopyFormatter.FormatGateHeadlineEn(readySum) == "ALL READY - CAN FINALIZE", "all_ready En headline exact");

        return t.Checks;
    }

    private static int RunUiWiringAndHardGateVisualTests()
    {
        Counter t = new Counter("QA_UI");
        bool savedToggle = CalibrationLiveQaManager.QaOverlayEnabled;
        CalibrationLiveQaManager.ResetGlobalToggleForTests(true);

        RemoteCameraWindow window = FloatingCameraWindowFactory.Create(
            MultiCameraStreamConfig.CreateDefault(12345),
            new Vector3(0f, 1.5f, 1.35f),
            Quaternion.identity,
            null);
        CalibrationQaOverviewPanel overview = null;
        try
        {
            Transform urdfOverlayT = window.transform.Find("Canvas/Frame/VideoViewport/CalibrationOverlay");
            Transform heatmapT = window.transform.Find("Canvas/Frame/VideoViewport/CalibrationHeatmap");
            Transform noSignalT = window.transform.Find("Canvas/Frame/VideoViewport/NoSignalOverlay");

            t.Check(heatmapT != null && window.CalibrationHeatmap != null, "CalibrationHeatmap created and wired on RemoteCameraWindow");
            t.Check(heatmapT.GetSiblingIndex() == urdfOverlayT.GetSiblingIndex() + 1 && noSignalT.GetSiblingIndex() > heatmapT.GetSiblingIndex(),
                "CalibrationHeatmap sits above CalibrationOverlay and below NoSignalOverlay");
            t.Check(!window.CalibrationHeatmap.enabled && !window.CalibrationHeatmap.raycastTarget && !window.CalibrationHeatmap.Raycast(Vector2.zero, null),
                "CalibrationHeatmap starts disabled (0 cost) and never intercepts raycasts");
            t.Check(window.GetComponentInChildren<Mask>(true) == null && window.GetComponentInChildren<RectMask2D>(true) == null,
                "floating window retains 0 masks / 0 clipping");

            // Mirrors VideoImage rect 1:1 across aspect ratios
            foreach ((int w, int h) in new[] { (2560, 720), (1280, 720), (640, 480) })
            {
                window.ApplyVideoAspectRatio(w, h);
                Canvas.ForceUpdateCanvases();
                window.CalibrationHeatmap.SyncToTrackedRect();
                Canvas.ForceUpdateCanvases();
                Rect vr = window.RemoteCameraImage.rectTransform.rect;
                Rect hr = window.CalibrationHeatmap.rectTransform.rect;
                t.Check(Mathf.Abs(vr.width - hr.width) < 0.01f && Mathf.Abs(vr.height - hr.height) < 0.01f,
                    $"CalibrationHeatmap matches VideoImage aspect-fit rect for {w}x{h}");
            }

            // External CalibBar QA toggle button layout constraints
            RectTransform canvasRect = window.transform.Find("Canvas").GetComponent<RectTransform>();
            Rect viewportBounds = Bounds(window.transform.Find("Canvas/Frame/VideoViewport"), canvasRect);
            Rect handleBounds = Bounds(window.transform.Find("Canvas/GrabHandleBar"), canvasRect);
            Rect urdfBtnBounds = Bounds(window.transform.Find("Canvas/CalibBar/SkeletonToggleBtn"), canvasRect);
            Rect qaBtnBounds = Bounds(window.transform.Find("Canvas/CalibBar/QaToggleBtn"), canvasRect);
            Rect badgeBounds = Bounds(window.transform.Find("Canvas/CalibBar/CalibBadge"), canvasRect);

            t.Check(!qaBtnBounds.Overlaps(viewportBounds), "QaToggleBtn never overlaps VideoViewport");
            t.Check(!qaBtnBounds.Overlaps(handleBounds), "QaToggleBtn never overlaps GrabHandleBar");
            t.Check(!qaBtnBounds.Overlaps(urdfBtnBounds), "QaToggleBtn does not overlap SkeletonToggleBtn");
            t.Check(!qaBtnBounds.Overlaps(badgeBounds), "QaToggleBtn does not overlap CalibBadge");

            Button qaBtn = window.transform.Find("Canvas/CalibBar/QaToggleBtn").GetComponent<Button>();
            Text qaLbl = qaBtn.GetComponentInChildren<Text>(true);
            t.Check(qaLbl.text == "QA ON", "QaToggleBtn starts as QA ON");
            qaBtn.onClick.Invoke();
            t.Check(!CalibrationLiveQaManager.QaOverlayEnabled && qaLbl.text == "QA OFF", "clicking QaToggleBtn switches to QA OFF");
            qaBtn.onClick.Invoke();
            t.Check(CalibrationLiveQaManager.QaOverlayEnabled && qaLbl.text == "QA ON", "clicking QaToggleBtn switches back to QA ON");

            // 2x2 Overview panel creation, P1-1 clearance above HEAD window
            Vector3 viewerPos = new Vector3(0f, 1.5f, 0f);
            Quaternion viewerRot = Quaternion.identity;
            MultiCameraPortUtility.ComputeSpawnPose(
                MultiCameraPortUtility.ResolveSlotIndex(MultiCameraPortUtility.HeadCameraPort, 1),
                3,
                viewerPos,
                viewerRot,
                out Vector3 headSpawnPos,
                out Quaternion headSpawnRot);
            window.transform.position = headSpawnPos;
            window.transform.rotation = headSpawnRot;

            MultiCameraPortUtility.ComputeSpawnPose(
                0,
                1,
                viewerPos,
                viewerRot,
                out Vector3 overviewSpawnPos,
                out Quaternion overviewSpawnRot,
                distanceMeters: CalibrationQaOverviewPanel.DefaultDistanceMeters,
                arcStepDegrees: 0f,
                verticalOffsetMeters: CalibrationQaOverviewPanel.DefaultVerticalOffsetMeters);

            bool hideCalled = false;
            overview = CalibrationQaOverviewPanel.Create(
                null,
                overviewSpawnPos,
                overviewSpawnRot,
                onHideRequested: () => hideCalled = true,
                onHostOverrideSubmitted: null,
                onHostOverrideCleared: null,
                onHostCycleRequested: null);
            t.Check(!overview.gameObject.activeSelf, "overview panel starts hidden");
            t.Check(overview.GetComponent<XRGrabInteractable>() != null &&
                    overview.GetComponentInChildren<FloatingWindowPointerDragger>(true) != null,
                "overview panel is draggable via XRGrabInteractable + FloatingWindowPointerDragger");

            overview.SetVisible(true);
            Canvas.ForceUpdateCanvases();
            float headMaxWorldY = MaxWorldY(window.transform.Find("Canvas/BorderOverlay"), window.GetComponents<BoxCollider>());
            float overviewMinWorldY = MinWorldY(
                overview.transform.Find("Canvas/Frame"),
                overview.transform.Find("Canvas/GrabHandleBar"),
                overview.GetComponents<BoxCollider>());
            t.Check(overviewMinWorldY > headMaxWorldY + 0.02f,
                $"P1-1: overview bottom ({overviewMinWorldY:F4}m) strictly above HEAD top ({headMaxWorldY:F4}m)");
            float headTopElev = Mathf.Atan2(headMaxWorldY - viewerPos.y, headSpawnPos.z - viewerPos.z);
            float overviewBotElev = Mathf.Atan2(overviewMinWorldY - viewerPos.y, overviewSpawnPos.z - viewerPos.z);
            t.Check(overviewBotElev > headTopElev + 0.01f,
                $"P1-1: overview bottom ray elevation ({overviewBotElev * Mathf.Rad2Deg:F2}deg) > HEAD top ({headTopElev * Mathf.Rad2Deg:F2}deg)");

            // Case A: Partially ready payload (head_left & right_wrist ready; head_right & left_wrist unready; all_ready=false)
            CalibrationQaSummary.TryParse(BuildSamplePayloadJson(), out CalibrationQaSummary summary, out _);
            ResolvedQaEndpoint ep = new ResolvedQaEndpoint
            {
                Url = "http://192.168.123.164:27431/api/qa-summary",
                DisplayHost = "192.168.123.164",
                Source = "video_peer",
            };
            overview.RenderSummary(summary, ep);

            t.Check(overview.LastStatePillText.Contains("INTRINSIC") && overview.LastStatePillText.Contains("STREAMING"),
                $"overview state pill rendered ({overview.LastStatePillText})");
            t.Check(overview.LastEndpointSubtitle.Contains("192.168.123.164"), "overview displays resolved host");

            // STRICT NON-GREEN COLOR ASSERTIONS when not all ready!
            t.Check(!CalibrationQaOverviewPanel.IsGreenHighlight(overview.LastGateBannerColor) &&
                    !CalibrationQaOverviewPanel.IsGreenHighlight(overview.LastGateBannerAccentColor) &&
                    !CalibrationQaOverviewPanel.IsGreenHighlight(overview.LastReadyBadgeColor) &&
                    !CalibrationQaOverviewPanel.IsGreenHighlight(overview.LastProgressFillColor) &&
                    !CalibrationQaOverviewPanel.IsGreenHighlight(overview.LastStateDotColor) &&
                    !CalibrationQaOverviewPanel.IsGreenHighlight(overview.LastAdviceAccentColor),
                "unready state NEVER uses green highlight on banner, badge, progress bar, dot, or advice accent");

            // Unready tiles MUST NOT be green; ONLY status==ready tiles light green
            t.Check(CalibrationQaOverviewPanel.IsGreenHighlight(overview.GetTileStatusColor("head_left")),
                "ready head_left tile lights green");
            t.Check(CalibrationQaOverviewPanel.IsGreenHighlight(overview.GetTileStatusColor("right_wrist")),
                "ready right_wrist tile lights green");
            t.Check(!CalibrationQaOverviewPanel.IsGreenHighlight(overview.GetTileStatusColor("head_right")) &&
                    !CalibrationQaOverviewPanel.IsGreenHighlight(overview.GetTilePercentColor("head_right")),
                "unready head_right tile NEVER lights green");
            t.Check(!CalibrationQaOverviewPanel.IsGreenHighlight(overview.GetTileStatusColor("left_wrist")) &&
                    !CalibrationQaOverviewPanel.IsGreenHighlight(overview.GetTilePercentColor("left_wrist")),
                "unready left_wrist tile NEVER lights green");

            // Overview mini-tile heatmap carries missing corner mask and renders bracket vertices
            CalibrationHeatmapGraphic lwTileMap = overview.GetTileHeatmap("left_wrist");
            t.Check(lwTileMap != null &&
                    QaCornerClusters.HasCorner(lwTileMap.GetSliceMissingCornerMask(0), QaCornerCluster.BottomLeft) &&
                    QaCornerClusters.HasCorner(lwTileMap.GetSliceMissingCornerMask(0), QaCornerCluster.BottomRight),
                "overview 2x2 tile heatmap carries missing corner cluster mask for left_wrist");

            // Banner headline & copy assertions (mode-aware for CJK vs ASCII headless)
            bool hasCjk = CalibrationQaFontHelper.SupportsCjk;
            if (hasCjk)
            {
                t.Check(overview.LastGateBannerTitle.Contains("未达标") && overview.LastGateBannerTitle.Contains("勿停止"),
                    $"CJK top banner warns not ready ({overview.LastGateBannerTitle})");
                t.Check(overview.GetTileFootnoteText("left_wrist").Contains("48%") &&
                        overview.GetTileFootnoteText("left_wrist").Contains("72%") &&
                        overview.GetTileFootnoteText("left_wrist").Contains("缺左下/右下"),
                    $"CJK left_wrist tile shows progress & missing corners ({overview.GetTileFootnoteText("left_wrist")})");
            }
            else
            {
                t.Check(overview.LastGateBannerTitle == CalibrationQaCopyFormatter.NotReadyHeadlineEn &&
                        CalibrationQaFontHelper.IsAsciiPrintable(overview.LastGateBannerTitle),
                    $"ASCII top banner warns not ready ({overview.LastGateBannerTitle})");
                t.Check(overview.GetTileFootnoteText("left_wrist").Contains("48%") &&
                        overview.GetTileFootnoteText("left_wrist").Contains(">=72%") &&
                        overview.GetTileFootnoteText("left_wrist").Contains("BL/BR"),
                    $"ASCII left_wrist tile shows progress & missing corners ({overview.GetTileFootnoteText("left_wrist")})");
                t.Check(CalibrationQaFontHelper.IsAsciiPrintable(overview.LastRenderedAdvice),
                    "without CJK OS font, rendered advice is pure ASCII (zero tofu)");
            }
            t.Check(!CalibrationQaCopyFormatter.ContainsInternalKeyLeak(overview.LastGateBannerTitle) &&
                    !CalibrationQaCopyFormatter.ContainsInternalKeyLeak(overview.LastGateBannerDetail) &&
                    !CalibrationQaCopyFormatter.ContainsInternalKeyLeak(overview.LastRenderedAdvice) &&
                    !CalibrationQaCopyFormatter.ContainsInternalKeyLeak(overview.GetTileFootnoteText("left_wrist")),
                "rendered overview panel strings contain zero leaked internal keys");

            // Case B: High coverage (80% >= 72%) but missing ONLY 1 corner cluster -> STILL NOT READY & NEVER GREEN!
            string oneCornerMissingJson = @"{
  ""schema_version"": 1, ""active"": true, ""state"": ""streaming"", ""stage"": ""intrinsic"", ""seq"": 43,
  ""all_ready"": false, ""ready_to_finalize"": false, ""overall_progress"": 0.92,
  ""cameras"": [
    { ""camera_id"": ""head_left"", ""coverage_ratio"": 0.88, ""ready_coverage"": 0.64, ""corners_ok"": true, ""missing_corners"": [], ""status"": ""ready"" },
    { ""camera_id"": ""head_right"", ""coverage_ratio"": 0.84, ""ready_coverage"": 0.64, ""corners_ok"": true, ""missing_corners"": [], ""status"": ""ready"" },
    { ""camera_id"": ""left_wrist"", ""coverage_ratio"": 0.80, ""ready_coverage"": 0.72, ""corners_ok"": false, ""missing_corners"": [""bottom_right""], ""status"": ""collecting"" },
    { ""camera_id"": ""right_wrist"", ""coverage_ratio"": 0.88, ""ready_coverage"": 0.72, ""corners_ok"": true, ""missing_corners"": [], ""status"": ""ready"" }
  ]
}";
            CalibrationQaSummary.TryParse(oneCornerMissingJson, out CalibrationQaSummary oneCornerSum, out _);
            overview.RenderSummary(oneCornerSum, ep);
            t.Check(!CalibrationQaOverviewPanel.IsGreenHighlight(overview.LastGateBannerAccentColor) &&
                    !CalibrationQaOverviewPanel.IsGreenHighlight(overview.LastReadyBadgeColor) &&
                    !CalibrationQaOverviewPanel.IsGreenHighlight(overview.LastProgressFillColor) &&
                    !CalibrationQaOverviewPanel.IsGreenHighlight(overview.GetTileStatusColor("left_wrist")),
                "missing even 1 corner cluster keeps both tile and top banner non-green warning");

            // Case C: Full all_ready==true payload -> top banner, badge, progress bar, and all 4 tiles light green!
            CalibrationQaSummary.TryParse(BuildAllReadyPayloadJson(seq: 99), out CalibrationQaSummary allReadySum, out _);
            overview.RenderSummary(allReadySum, ep);
            t.Check(CalibrationQaOverviewPanel.IsGreenHighlight(overview.LastGateBannerAccentColor) &&
                    CalibrationQaOverviewPanel.IsGreenHighlight(overview.LastReadyBadgeColor) &&
                    CalibrationQaOverviewPanel.IsGreenHighlight(overview.LastProgressFillColor) &&
                    CalibrationQaOverviewPanel.IsGreenHighlight(overview.LastStateDotColor),
                "all_ready==true lights green on top banner accent, ready badge, progress bar, and state dot");
            t.Check(CalibrationQaOverviewPanel.IsGreenHighlight(overview.GetTileStatusColor("head_left")) &&
                    CalibrationQaOverviewPanel.IsGreenHighlight(overview.GetTileStatusColor("head_right")) &&
                    CalibrationQaOverviewPanel.IsGreenHighlight(overview.GetTileStatusColor("left_wrist")) &&
                    CalibrationQaOverviewPanel.IsGreenHighlight(overview.GetTileStatusColor("right_wrist")),
                "all_ready==true lights green on all 4 ready camera tiles");
            if (hasCjk)
            {
                t.Check(overview.LastGateBannerTitle.Contains("全部达标") && overview.LastGateBannerTitle.Contains("可结束标定"),
                    $"CJK all_ready headline rendered ({overview.LastGateBannerTitle})");
            }
            else
            {
                t.Check(overview.LastGateBannerTitle == CalibrationQaCopyFormatter.AllReadyHeadlineEn,
                    $"ASCII all_ready headline rendered ({overview.LastGateBannerTitle})");
            }

            t.Check(!overview.IsHostEditorOpen, "host editor starts collapsed");
            overview.ToggleHostEditor();
            t.Check(overview.IsHostEditorOpen, "host editor toggles open");
            Button hideBtn = overview.transform.Find("Canvas/Frame/Header/HideBtn").GetComponent<Button>();
            hideBtn.onClick.Invoke();
            t.Check(hideCalled, "overview Hide button triggers hide callback");
        }
        finally
        {
            if (window != null) UnityEngine.Object.DestroyImmediate(window.gameObject);
            if (overview != null) UnityEngine.Object.DestroyImmediate(overview.gameObject);
            CalibrationLiveQaManager.ResetGlobalToggleForTests(savedToggle);
        }

        return t.Checks;
    }

    private static Rect Bounds(Transform target, RectTransform space)
    {
        RectTransform rect = target.GetComponent<RectTransform>();
        Vector3[] corners = new Vector3[4];
        rect.GetWorldCorners(corners);
        Vector2 min = new Vector2(float.MaxValue, float.MaxValue);
        Vector2 max = new Vector2(float.MinValue, float.MinValue);
        for (int i = 0; i < 4; i++)
        {
            Vector3 local = space.InverseTransformPoint(corners[i]);
            min = Vector2.Min(min, local);
            max = Vector2.Max(max, local);
        }
        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }

    private static float MaxWorldY(Transform uiTarget, BoxCollider[] colliders)
    {
        float maxY = float.NegativeInfinity;
        if (uiTarget != null)
        {
            RectTransform rt = uiTarget.GetComponent<RectTransform>();
            if (rt != null)
            {
                Vector3[] corners = new Vector3[4];
                rt.GetWorldCorners(corners);
                for (int i = 0; i < 4; i++)
                {
                    if (corners[i].y > maxY) maxY = corners[i].y;
                }
            }
        }
        if (colliders != null)
        {
            for (int i = 0; i < colliders.Length; i++)
            {
                BoxCollider c = colliders[i];
                if (c == null) continue;
                Vector3 topLocal = c.center + new Vector3(0f, c.size.y * 0.5f, 0f);
                float topWorldY = c.transform.TransformPoint(topLocal).y;
                if (topWorldY > maxY) maxY = topWorldY;
            }
        }
        return maxY;
    }

    private static float MinWorldY(Transform frameTarget, Transform handleTarget, BoxCollider[] colliders)
    {
        float minY = float.PositiveInfinity;
        Transform[] targets = { frameTarget, handleTarget };
        for (int t = 0; t < targets.Length; t++)
        {
            if (targets[t] == null) continue;
            RectTransform rt = targets[t].GetComponent<RectTransform>();
            if (rt == null) continue;
            Vector3[] corners = new Vector3[4];
            rt.GetWorldCorners(corners);
            for (int i = 0; i < 4; i++)
            {
                if (corners[i].y < minY) minY = corners[i].y;
            }
        }
        if (colliders != null)
        {
            for (int i = 0; i < colliders.Length; i++)
            {
                BoxCollider c = colliders[i];
                if (c == null) continue;
                Vector3 botLocal = c.center - new Vector3(0f, c.size.y * 0.5f, 0f);
                float botWorldY = c.transform.TransformPoint(botLocal).y;
                if (botWorldY < minY) minY = botWorldY;
            }
        }
        return minY;
    }
}
