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
/// Comprehensive EditMode self-test suite for calib_live_qa_v1 live calibration QA:
///  - Frozen calib_live_qa_v1 JSON parsing (all top-level fields, 4 cameras, 9 targets, stereo/handeye/fk);
///  - HTTP 304 online keep-alive, seq deduplication & out-of-order rejection;
///  - Auto-visibility state machine (idle hidden -> active visible -> 6s terminal hold -> stale_after_ms clear -> QA OFF + new-session restore);
///  - uv_rect + row_major_top_left + 180-deg heatmap coordinate mapping, vertex bounds & zero-rebuild dedup;
///  - Endpoint IP priority resolution (excluding empty / 127.0.0.1 / localhost) + override & intent URL;
///  - Font safety (zero tofu/missing glyphs on ASCII-only LegacyRuntime.ttf);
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
            int sm = RunStateMachineTests();
            int geom = RunHeatmapGeometryAndMeshTests();
            int ep = RunEndpointResolutionTests();
            int font = RunFontSafetyTests();
            int ui = RunUiWiringTests();
            int total = parse + sm + geom + ep + font + ui;
            Debug.Log($"CALIB_LIVE_QA_SELF_TEST=PASS checks={total} (parse={parse}, sm={sm}, geom={geom}, endpoint={ep}, font={font}, ui={ui})");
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
        bool readyToFinalize = false)
    {
        string activeLit = active ? "true" : "false";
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
  ""ready_to_finalize"": {readyLit},
  ""kept_segments_count"": 14,
  ""pending_tasks"": 2,
  ""overall_progress"": 0.68,
  ""summary_advice_zh"": ""请将标定板移至左腕右上角补采"",
  ""summary_advice_en"": ""Move board to top-right of left wrist camera"",
  ""stereo_overlap"": {{ ""valid_pairs"": 16, ""target_pairs"": 20, ""ready"": false }},
  ""handeye"": {{
    ""left"": {{ ""samples"": 10, ""target"": 12, ""ready"": false }},
    ""right"": {{ ""samples"": 12, ""target"": 12, ""ready"": true }}
  }},
  ""fk"": {{ ""samples"": 18, ""target"": 18, ""ready"": true }},
  ""cameras"": [
    {{
      ""camera_id"": ""head_left"",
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
      ""coverage_cells"": [2,2,2,1,0, 2,2,2,2,1, 2,2,3,2,2, 1,2,2,2,0, 0,1,2,1,0],
      ""cell_target_count"": 2,
      ""coverage_ratio"": 0.60,
      ""ready_threshold"": 0.52,
      ""status"": ""ready"",
      ""missing_regions_zh"": [""右上"", ""左下""],
      ""advice_zh"": ""头部左目已达标"",
      ""advice_en"": ""Head L ready"",
      ""advice_code"": ""READY""
    }},
    {{
      ""camera_id"": ""head_right"",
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
      ""ready_threshold"": 0.52,
      ""status"": ""collecting"",
      ""missing_regions_zh"": [""左上"", ""底部""],
      ""advice_zh"": ""补采头部右目左上角"",
      ""advice_en"": ""Cover top-left of Head R"",
      ""advice_code"": ""FILL_CORNERS""
    }},
    {{
      ""camera_id"": ""left_wrist"",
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
      ""coverage_cells"": [2,2,1,0,0, 2,2,2,1,0, 2,2,2,2,1, 1,2,2,1,0, 0,1,1,0,0],
      ""cell_target_count"": 2,
      ""coverage_ratio"": 0.40,
      ""ready_threshold"": 0.52,
      ""status"": ""collecting"",
      ""missing_regions_zh"": [""右上"", ""右下""],
      ""advice_zh"": ""向右上移动标定板"",
      ""advice_en"": ""Move board top-right"",
      ""advice_code"": ""FILL_TOP_RIGHT""
    }},
    {{
      ""camera_id"": ""right_wrist"",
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
      ""ready_threshold"": 0.52,
      ""status"": ""ready"",
      ""missing_regions_zh"": [],
      ""advice_zh"": ""右腕已达标"",
      ""advice_en"": ""Right wrist ready"",
      ""advice_code"": ""READY""
    }}
  ],
  ""targets"": [
    {{ ""target_id"": ""intrinsic:head_left"", ""kind"": ""intrinsic"", ""ready"": true, ""coverage_ratio"": 0.60, ""status"": ""ready"" }},
    {{ ""target_id"": ""intrinsic:head_right"", ""kind"": ""intrinsic"", ""ready"": false, ""coverage_ratio"": 0.44, ""status"": ""collecting"" }},
    {{ ""target_id"": ""intrinsic:left_wrist"", ""kind"": ""intrinsic"", ""ready"": false, ""coverage_ratio"": 0.40, ""status"": ""collecting"" }},
    {{ ""target_id"": ""intrinsic:right_wrist"", ""kind"": ""intrinsic"", ""ready"": true, ""coverage_ratio"": 0.88, ""status"": ""ready"" }},
    {{
      ""target_id"": ""stereo:head"",
      ""kind"": ""stereo"",
      ""ready"": false,
      ""valid_pairs"": 16,
      ""target_pairs"": 20,
      ""left_coverage_cells"": [2,2,2,2,2, 2,2,2,2,2, 2,2,2,2,2, 1,1,1,1,1, 0,0,0,0,0],
      ""right_coverage_cells"": [1,2,2,2,2, 1,2,2,2,2, 1,2,2,2,2, 1,1,1,1,1, 0,0,0,0,0]
    }},
    {{
      ""target_id"": ""handeye_pair:left_wrist_to_right_wrist"",
      ""kind"": ""handeye_pair"",
      ""ready"": false,
      ""coverage_ratio"": 0.56,
      ""coverage_cells"": [2,2,2,1,0, 2,2,2,1,0, 2,2,2,1,0, 2,2,2,0,0, 0,0,0,0,0]
    }},
    {{ ""target_id"": ""handeye:left"", ""kind"": ""handeye"", ""ready"": false, ""samples"": 10, ""target"": 12 }},
    {{ ""target_id"": ""handeye:right"", ""kind"": ""handeye"", ""ready"": true, ""samples"": 12, ""target"": 12 }},
    {{ ""target_id"": ""fk"", ""kind"": ""fk"", ""ready"": true, ""samples"": 18, ""target"": 18 }}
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
        t.Check(!s.ReadyToFinalize && s.KeptSegmentsCount == 14 && s.PendingTasks == 2, "counts & ready_to_finalize");
        t.Near(s.OverallProgress, 0.68, 1e-5, "overall_progress");
        t.Check(s.SummaryAdviceZh.Contains("左腕") && s.SummaryAdviceEn.Contains("left wrist"), "summary advice zh/en");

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
        t.Check(headCams[0].MissingRegionsZh.Count == 2 && headCams[0].AdviceCode == "READY", "missing_regions_zh & advice_code");

        QaCameraCoverage rw = s.FindCameraById("right_wrist");
        t.Check(rw != null && rw.StreamPort == 12347 && rw.ImageRotation == 180 && rw.CellsCoordSpace == "stream" && rw.IsReady, "right_wrist 180 stream");

        // All 9 targets
        t.Check(s.Targets.Count == 9, "all 9 targets parsed");
        QaTargetCoverage stereoTarget = s.FindTargetById("stereo:head");
        t.Check(stereoTarget != null && stereoTarget.LeftCoverageCells.Length == 25 && stereoTarget.RightCoverageCells.Length == 25,
            "stereo:head dual 5x5 grids parsed");
        QaTargetCoverage pairTarget = s.FindTargetById("handeye_pair:left_wrist_to_right_wrist");
        t.Check(pairTarget != null && pairTarget.CoverageCells.Length == 25 && Math.Abs(pairTarget.CoverageRatio - 0.56f) < 1e-5f,
            "handeye_pair 5x5 grid parsed");

        // Reject bad schema or malformed JSON
        t.Check(!CalibrationQaSummary.TryParse("{\"schema_version\":2,\"active\":true}", out _, out _), "unsupported schema_version rejected");
        t.Check(!CalibrationQaSummary.TryParse("{bad json", out _, out _), "malformed JSON rejected");
        t.Check(!CalibrationQaSummary.TryParse("", out _, out _), "empty JSON rejected");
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
        CalibrationQaSummary.TryParse(BuildSamplePayloadJson(active: false, state: "succeeded", stage: "verify", sessionId: "S3", seq: 6, readyToFinalize: true), out CalibrationQaSummary s3Done, out _);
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

        // Calibration-grade non-occluding alpha ranges
        t.Check(CalibrationHeatmapGraphic.OverlayCoveredFill.a >= 0.10f && CalibrationHeatmapGraphic.OverlayCoveredFill.a <= 0.18f,
            "covered fill alpha in [0.10, 0.18]");
        t.Check(CalibrationHeatmapGraphic.OverlayMissingFill.a >= 0.04f && CalibrationHeatmapGraphic.OverlayMissingFill.a <= 0.08f,
            "missing fill alpha in [0.04, 0.08]");

        // Mesh vertex population + seq deduplication + ClearAndHide zero vertices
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

            using (VertexHelper vh = new VertexHelper())
            {
                graphic.PopulateMeshForRect(vh, graphicRect);
                t.Check(vh.currentVertCount > 0, $"populated vertices for 2 SBS 5x5 grids (verts={vh.currentVertCount})");
                UIVertex v = default;
                bool allInBounds = true;
                bool hasLeftHalf = false;
                bool hasRightHalf = false;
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
                }
                t.Check(allInBounds && hasLeftHalf && hasRightHalf, "all SBS heatmap vertices stay inside graphicRect and span both halves");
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

    private static int RunFontSafetyTests()
    {
        Counter t = new Counter("QA_FONT");

        // Simulating LegacyRuntime.ttf (ASCII-only, no CJK glyphs)
        Func<char, bool> asciiOnly = c => c >= 0x20 && c <= 0x7E;
        string s1 = CalibrationQaFontHelper.SelectSafeText(asciiOnly, "请移动标定板至右上角", "Move board to top-right", "QA ACTIVE");
        t.Check(s1 == "Move board to top-right" && CalibrationQaFontHelper.IsAsciiPrintable(s1),
            "ASCII-only font falls back from Chinese to EN with zero non-ASCII chars");

        // If EN also has stray non-ASCII punctuation, it is sanitized safely
        string s2 = CalibrationQaFontHelper.SelectSafeText(asciiOnly, "右腕完成", "Right wrist · 88% — ready", "READY");
        t.Check(CalibrationQaFontHelper.IsAsciiPrintable(s2) && s2.Contains("Right wrist") && s2.Contains("88%"),
            "non-ASCII punctuation sanitized for ASCII-only font");

        // If EN is empty and font is ASCII-only, uses asciiDefault (never returns tofu Chinese!)
        string s3 = CalibrationQaFontHelper.SelectSafeText(asciiOnly, "全部完成", "", "CALIB READY");
        t.Check(s3 == "CALIB READY" && CalibrationQaFontHelper.IsAsciiPrintable(s3),
            "empty EN falls back to asciiDefault on ASCII-only font");

        // Partial glyph support (missing 1 char) -> falls back to EN (zero partial tofu)
        Func<char, bool> missingOneChar = c => c != '板';
        string s4 = CalibrationQaFontHelper.SelectSafeText(missingOneChar, "移动标定板", "Move calibration board", "MOVE");
        t.Check(s4 == "Move calibration board", "missing single CJK glyph falls back cleanly to EN");

        // Full CJK font -> renders Chinese text
        Func<char, bool> fullCjk = _ => true;
        string s5 = CalibrationQaFontHelper.SelectSafeText(fullCjk, "请移动标定板", "Move board", "MOVE");
        t.Check(s5 == "请移动标定板", "full CJK font renders Chinese copy");

        return t.Checks;
    }

    private static int RunUiWiringTests()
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
            Transform videoT = window.transform.Find("Canvas/Frame/VideoViewport/VideoImage");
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

            // External CalibBar QA toggle button layout constraints (zero overlap with video, grab handle, URDF toggle, badge)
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

            // 2x2 Overview panel creation, hidden-by-default, rendering, and host override editor.
            // Spawn both HEAD window (slot 1 of 3) and overview panel at their exact production default poses
            // relative to viewerPos = (0, 1.5, 0) so we can assert zero occlusion (P1-1 regression).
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

            // P1-1 regression: default overview bottom (including GrabHandleBar & all BoxColliders)
            // must sit strictly above HEAD window top (including BorderOverlay, Header, VideoViewport)
            // both in world Y and in viewer-eye ray elevation (zero overlap / zero occlusion).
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

            CalibrationQaSummary.TryParse(BuildSamplePayloadJson(), out CalibrationQaSummary summary, out _);
            ResolvedQaEndpoint ep = new ResolvedQaEndpoint
            {
                Url = "http://192.168.123.164:27431/api/qa-summary",
                DisplayHost = "192.168.123.164",
                Source = "video_peer",
            };
            overview.SetVisible(true);
            overview.RenderSummary(summary, ep);
            t.Check(overview.LastStatePillText.Contains("INTRINSIC") && overview.LastStatePillText.Contains("STREAMING"),
                $"overview state pill rendered ({overview.LastStatePillText})");
            t.Check(overview.LastEndpointSubtitle.Contains("192.168.123.164"), "overview displays resolved host");
            t.Check(!string.IsNullOrEmpty(overview.LastRenderedAdvice), "overview advice banner populated");
            if (!CalibrationQaFontHelper.SupportsCjk)
            {
                t.Check(CalibrationQaFontHelper.IsAsciiPrintable(overview.LastRenderedAdvice),
                    "without CJK OS font, rendered advice is pure ASCII (zero tofu)");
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
