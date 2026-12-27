using System;
using System.Collections.Generic;
using com.picoxr.tobframwork.UI;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace XRoboToolkit.CalibrationQa
{
    /// <summary>
    /// Compact, draggable 3D WorldSpace 2x2 calibration QA overview card following SpatialUiStyle.
    /// Displays all 4 camera 5x5 coverage heatmaps (HEAD L / HEAD R / LEFT W / RIGHT W),
    /// stereo_overlap, handeye left/right, FK, handeye_pair, overall progress, ready_to_finalize,
    /// font-safe advice banner, manual hide button, and collapsible host override controls.
    /// Hidden completely whenever calibration is idle/inactive.
    /// </summary>
    public sealed class CalibrationQaOverviewPanel : MonoBehaviour
    {
        public const float CanvasScale = 0.00075f;
        public const float PanelWidthPx = 640f;
        public const float PanelHeightPx = 568f;
        public const float GrabHandleOffsetBelowCardPx = 24f;
        public const float GrabHandleColliderHeightPx = 36f;
        public const float DefaultDistanceMeters = 1.32f;
        // HEAD window top (with outward border) sits at +0.20325m at 1.35m;
        // overview bottom (including grab handle collider) sits 0.2445m below panel center.
        // +0.50m keeps >5.2cm world-Y clearance and >2.4deg ray clearance above HEAD top.
        public const float DefaultVerticalOffsetMeters = 0.50f;

        private sealed class CameraTileView
        {
            public string CameraId;
            public string DefaultLabelEn;
            public Text TitleText;
            public Text PercentText;
            public Image StatusBg;
            public Text StatusText;
            public CalibrationHeatmapGraphic Heatmap;
            public Text FootnoteText;
        }

        private sealed class MetricChipView
        {
            public Image Background;
            public Text LabelText;
            public Text ValueText;
        }

        private static readonly string[] CanonicalCameraIds =
        {
            "head_left",
            "head_right",
            "left_wrist",
            "right_wrist",
        };

        private static readonly string[] CanonicalCameraLabels =
        {
            "HEAD L",
            "HEAD R",
            "LEFT W",
            "RIGHT W",
        };

        private static readonly Color[] CanonicalCameraAccents =
        {
            SpatialUiStyle.HeadCameraColor,
            SpatialUiStyle.HeadCameraColor,
            SpatialUiStyle.LeftCameraColor,
            SpatialUiStyle.RightCameraColor,
        };

        private readonly CameraTileView[] _tiles = new CameraTileView[4];
        private MetricChipView _stereoChip;
        private MetricChipView _handeyeLeftChip;
        private MetricChipView _handeyeRightChip;
        private MetricChipView _fkChip;
        private MetricChipView _pairChip;

        private Image _stateDot;
        private Text _statePillText;
        private Image _statePillBg;
        private Text _endpointSubtitleText;
        private RectTransform _progressFillRect;
        private Text _progressLabelText;
        private Image _readyBadgeBg;
        private Text _readyBadgeText;
        private Text _adviceText;
        private Image _adviceAccentBar;

        private GameObject _hostEditorRow;
        private InputField _hostInputField;
        private Text _hostFeedbackText;

        private Action _onHideRequested;
        private Action<string> _onHostOverrideSubmitted;
        private Action _onHostOverrideCleared;
        private Action _onHostCycleRequested;

        private Font _font;
        private bool _fontSupportsCjk;
        private bool _userMoved;

        public bool UserMoved => _userMoved;
        public bool IsHostEditorOpen => _hostEditorRow != null && _hostEditorRow.activeSelf;
        public string LastRenderedAdvice => _adviceText != null ? _adviceText.text : string.Empty;
        public string LastStatePillText => _statePillText != null ? _statePillText.text : string.Empty;
        public string LastEndpointSubtitle => _endpointSubtitleText != null ? _endpointSubtitleText.text : string.Empty;

        public static CalibrationQaOverviewPanel Create(
            Transform parent,
            Vector3 worldPosition,
            Quaternion worldRotation,
            Action onHideRequested,
            Action<string> onHostOverrideSubmitted,
            Action onHostOverrideCleared,
            Action onHostCycleRequested)
        {
            int uiLayer = LayerMask.NameToLayer("UI");
            if (uiLayer < 0)
            {
                uiLayer = 5;
            }

            GameObject root = new GameObject("CalibrationQaOverviewPanel");
            root.layer = uiLayer;
            if (parent != null)
            {
                root.transform.SetParent(parent, false);
            }
            root.transform.position = worldPosition;
            root.transform.rotation = worldRotation;
            root.transform.localScale = Vector3.one;

            Rigidbody rb = root.AddComponent<Rigidbody>();
            rb.useGravity = false;
            rb.isKinematic = true;

            float widthMeters = PanelWidthPx * CanvasScale;
            float heightMeters = PanelHeightPx * CanvasScale;

            BoxCollider headerGrabCollider = root.AddComponent<BoxCollider>();
            headerGrabCollider.size = new Vector3(widthMeters * 0.72f, 56f * CanvasScale, 0.03f);
            headerGrabCollider.center = new Vector3(-widthMeters * 0.14f, (heightMeters - 56f * CanvasScale) * 0.5f, -0.01f);

            BoxCollider handleGrabCollider = root.AddComponent<BoxCollider>();
            handleGrabCollider.size = new Vector3(200f * CanvasScale, 36f * CanvasScale, 0.03f);
            handleGrabCollider.center = new Vector3(0f, -(heightMeters * 0.5f + 24f * CanvasScale), -0.01f);

            XRGrabInteractable grab = root.AddComponent<XRGrabInteractable>();
            grab.interactionLayers = InteractionLayerMask.GetMask("Default");
            grab.movementType = XRBaseInteractable.MovementType.Instantaneous;
            grab.trackPosition = true;
            grab.trackRotation = true;
            grab.throwOnDetach = false;
            grab.useDynamicAttach = true;
            grab.colliders.Clear();
            grab.colliders.Add(headerGrabCollider);
            grab.colliders.Add(handleGrabCollider);

            CalibrationQaOverviewPanel panel = root.AddComponent<CalibrationQaOverviewPanel>();
            panel._onHideRequested = onHideRequested;
            panel._onHostOverrideSubmitted = onHostOverrideSubmitted;
            panel._onHostOverrideCleared = onHostOverrideCleared;
            panel._onHostCycleRequested = onHostCycleRequested;
            grab.selectEntered.AddListener(_ => panel._userMoved = true);

            panel.BuildUi(grab);
            FloatingCameraWindowFactory.SetLayerRecursively(root, uiLayer);
            root.SetActive(false);
            return panel;
        }

        public void SetPose(Vector3 worldPosition, Quaternion worldRotation)
        {
            transform.position = worldPosition;
            transform.rotation = worldRotation;
            transform.localScale = Vector3.one;
        }

        public void SetVisible(bool visible)
        {
            if (gameObject.activeSelf != visible)
            {
                gameObject.SetActive(visible);
            }
        }

        public void ToggleHostEditor()
        {
            if (_hostEditorRow != null)
            {
                _hostEditorRow.SetActive(!_hostEditorRow.activeSelf);
            }
        }

        public void SetEndpointDisplay(ResolvedQaEndpoint endpoint, string hostFeedback = null)
        {
            if (_endpointSubtitleText != null)
            {
                string host = endpoint.IsValid ? endpoint.DisplayHost : "none";
                string src = string.IsNullOrEmpty(endpoint.Source) ? "none" : endpoint.Source;
                _endpointSubtitleText.text = CalibrationQaFontHelper.SanitizeToAscii($"Host: {host} ({src})");
            }
            if (_hostInputField != null && !_hostInputField.isFocused && endpoint.IsValid)
            {
                _hostInputField.text = endpoint.DisplayHost;
            }
            if (_hostFeedbackText != null && hostFeedback != null)
            {
                _hostFeedbackText.text = CalibrationQaFontHelper.SanitizeToAscii(hostFeedback);
            }
        }

        public void RenderSummary(CalibrationQaSummary summary, ResolvedQaEndpoint endpoint)
        {
            SetEndpointDisplay(endpoint);
            if (summary == null)
            {
                return;
            }

            // State / Stage pill
            string stateUpper = string.IsNullOrEmpty(summary.State) ? "IDLE" : summary.State.ToUpperInvariant();
            string stageUpper = string.IsNullOrEmpty(summary.Stage) ? "IDLE" : summary.Stage.ToUpperInvariant();
            if (_statePillText != null)
            {
                _statePillText.text = $"{stageUpper} | {stateUpper}";
            }

            Color stateColor = ResolveStateColor(summary);
            if (_stateDot != null) _stateDot.color = stateColor;
            if (_statePillBg != null) _statePillBg.color = SpatialUiStyle.WithAlpha(stateColor, 0.24f);

            // 2x2 Camera heatmap tiles
            for (int i = 0; i < _tiles.Length; i++)
            {
                CameraTileView tile = _tiles[i];
                QaCameraCoverage cam = summary.FindCameraById(tile.CameraId);
                RenderCameraTile(tile, summary.Seq, summary.SessionId, cam);
            }

            // Multi-task metrics
            RenderMetricChip(
                _stereoChip,
                "STEREO",
                $"{summary.StereoOverlap.ValidPairs}/{summary.StereoOverlap.TargetPairs}",
                summary.StereoOverlap.Ready);
            RenderMetricChip(
                _handeyeLeftChip,
                "HE-L",
                $"{summary.Handeye.Left.Samples}/{summary.Handeye.Left.Target}",
                summary.Handeye.Left.Ready);
            RenderMetricChip(
                _handeyeRightChip,
                "HE-R",
                $"{summary.Handeye.Right.Samples}/{summary.Handeye.Right.Target}",
                summary.Handeye.Right.Ready);
            RenderMetricChip(
                _fkChip,
                "FK",
                $"{summary.Fk.Samples}/{summary.Fk.Target}",
                summary.Fk.Ready);

            QaTargetCoverage pairTarget = summary.FindTargetById("handeye_pair:left_wrist_to_right_wrist");
            if (pairTarget != null)
            {
                int pct = Mathf.RoundToInt(Mathf.Clamp01(pairTarget.CoverageRatio > 0f ? pairTarget.CoverageRatio : pairTarget.Progress) * 100f);
                RenderMetricChip(_pairChip, "HE-PAIR", $"{pct}%", pairTarget.Ready);
            }
            else
            {
                RenderMetricChip(_pairChip, "SEG/PEND", $"{summary.KeptSegmentsCount}/{summary.PendingTasks}", summary.ReadyToFinalize);
            }

            // Overall progress bar + ready badge
            float progress = Mathf.Clamp01(summary.OverallProgress);
            if (_progressFillRect != null)
            {
                _progressFillRect.anchorMax = new Vector2(progress, 1f);
            }
            if (_progressLabelText != null)
            {
                int pct = Mathf.RoundToInt(progress * 100f);
                _progressLabelText.text = $"PROGRESS {pct}%  |  SEG {summary.KeptSegmentsCount}  |  PEND {summary.PendingTasks}";
            }
            if (_readyBadgeBg != null && _readyBadgeText != null)
            {
                if (summary.ReadyToFinalize)
                {
                    _readyBadgeBg.color = SpatialUiStyle.ButtonSuccessColor;
                    _readyBadgeText.text = "READY TO FINALIZE";
                }
                else if (summary.IsTerminalState)
                {
                    _readyBadgeBg.color = ResolveStateColor(summary);
                    _readyBadgeText.text = stateUpper;
                }
                else
                {
                    _readyBadgeBg.color = SpatialUiStyle.ButtonNeutralColor;
                    _readyBadgeText.text = "COLLECTING";
                }
            }

            // Font-safe advice banner (guaranteed zero tofu/squares)
            string defaultAscii = summary.ReadyToFinalize
                ? "Coverage ready. Finalize calibration on robot."
                : $"Calibration {stateUpper} ({stageUpper}) - move board across missing cells.";
            string safeAdvice = CalibrationQaFontHelper.SelectSafeText(
                _font,
                _fontSupportsCjk,
                summary.SummaryAdviceZh,
                summary.SummaryAdviceEn,
                defaultAscii);
            if (_adviceText != null)
            {
                _adviceText.text = safeAdvice;
            }
            if (_adviceAccentBar != null)
            {
                _adviceAccentBar.color = stateColor;
            }
        }

        private void RenderCameraTile(CameraTileView tile, long seq, string sessionId, QaCameraCoverage cam)
        {
            if (tile == null)
            {
                return;
            }
            if (cam == null)
            {
                tile.TitleText.text = tile.DefaultLabelEn;
                tile.PercentText.text = "--%";
                tile.StatusText.text = "WAIT";
                tile.StatusBg.color = SpatialUiStyle.ButtonNeutralColor;
                tile.Heatmap.ClearAndHide();
                tile.FootnoteText.text = "No camera data";
                return;
            }

            tile.TitleText.text = CalibrationQaFontHelper.SelectSafeText(
                _font,
                _fontSupportsCjk,
                cam.LabelZh,
                cam.LabelEn,
                tile.DefaultLabelEn);

            int pct = Mathf.RoundToInt(Mathf.Clamp01(cam.CoverageRatio) * 100f);
            tile.PercentText.text = $"{pct}%";

            bool ready = cam.IsReady;
            Color statusColor = ready
                ? SpatialUiStyle.StatusPlayingDotColor
                : (cam.CoverageRatio >= cam.ReadyThreshold * 0.5f
                    ? SpatialUiStyle.BorderHoverColor
                    : SpatialUiStyle.BorderLockedColor);
            tile.StatusBg.color = SpatialUiStyle.WithAlpha(statusColor, 0.25f);
            tile.StatusText.color = Color.Lerp(statusColor, Color.white, 0.35f);
            tile.StatusText.text = string.IsNullOrEmpty(cam.Status)
                ? (ready ? "READY" : "LOW")
                : CalibrationQaFontHelper.SanitizeToAscii(cam.Status.ToUpperInvariant());

            tile.Heatmap.ApplySingleCameraTile(seq, sessionId, cam);

            int totalCells = Mathf.Max(1, cam.Rows * cam.Cols);
            string fallbackFoot = $"{cam.CoveredCellCount}/{totalCells} cells";
            tile.FootnoteText.text = CalibrationQaFontHelper.SelectSafeText(
                _font,
                _fontSupportsCjk,
                cam.AdviceZh,
                cam.AdviceEn,
                fallbackFoot);
        }

        private static void RenderMetricChip(MetricChipView chip, string label, string value, bool ready)
        {
            if (chip == null)
            {
                return;
            }
            chip.LabelText.text = label;
            chip.ValueText.text = value;
            chip.Background.color = ready
                ? SpatialUiStyle.WithAlpha(SpatialUiStyle.StatusPlayingDotColor, 0.24f)
                : new Color(0.14f, 0.17f, 0.24f, 0.90f);
            chip.ValueText.color = ready
                ? Color.Lerp(SpatialUiStyle.StatusPlayingDotColor, Color.white, 0.35f)
                : SpatialUiStyle.StatusPlayingTextColor;
        }

        private static Color ResolveStateColor(CalibrationQaSummary summary)
        {
            if (summary == null)
            {
                return SpatialUiStyle.StatusWaitingDotColor;
            }
            if (string.Equals(summary.State, "succeeded", StringComparison.OrdinalIgnoreCase) || summary.ReadyToFinalize)
            {
                return SpatialUiStyle.StatusPlayingDotColor;
            }
            if (string.Equals(summary.State, "failed", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(summary.State, "aborted", StringComparison.OrdinalIgnoreCase))
            {
                return SpatialUiStyle.StatusNoSignalDotColor;
            }
            if (string.Equals(summary.State, "solving", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(summary.State, "verifying", StringComparison.OrdinalIgnoreCase))
            {
                return SpatialUiStyle.BorderLockedColor;
            }
            return SpatialUiStyle.BorderHoverColor;
        }

        private void BuildUi(XRGrabInteractable grab)
        {
            _font = CalibrationQaFontHelper.GetUiFont();
            _fontSupportsCjk = CalibrationQaFontHelper.SupportsCjk;

            Sprite roundedSprite = SpatialUiStyle.GetRoundedRectSprite();
            Sprite borderSprite = SpatialUiStyle.GetRoundedBorderSprite();
            Sprite pillSprite = SpatialUiStyle.GetPillSprite();
            Sprite circleSprite = SpatialUiStyle.GetCircleSprite();

            GameObject canvasObj = new GameObject(
                "Canvas",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(CanvasScaler),
                typeof(TrackedDeviceGraphicRaycasterEventCamera));
            canvasObj.transform.SetParent(transform, false);
            canvasObj.transform.localScale = Vector3.one * CanvasScale;

            TrackedDeviceGraphicRaycaster raycaster = canvasObj.GetComponent<TrackedDeviceGraphicRaycaster>();
            if (raycaster != null)
            {
                raycaster.checkFor3DOcclusion = false;
                raycaster.ignoreReversedGraphics = false;
            }

            Canvas canvas = canvasObj.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = Camera.main;

            RectTransform canvasRect = canvasObj.GetComponent<RectTransform>();
            canvasRect.sizeDelta = new Vector2(PanelWidthPx, PanelHeightPx);

            // Card background
            GameObject frameObj = CreateUiObject("Frame", canvasObj.transform);
            StretchFill(frameObj.GetComponent<RectTransform>());
            Image frameBg = frameObj.AddComponent<Image>();
            frameBg.sprite = roundedSprite;
            frameBg.type = Image.Type.Sliced;
            frameBg.color = SpatialUiStyle.CardBackgroundColor;
            frameBg.raycastTarget = true;
            AttachDragger(frameObj, grab);

            // Outer border
            GameObject borderObj = CreateUiObject("BorderOverlay", canvasObj.transform);
            StretchFill(borderObj.GetComponent<RectTransform>());
            Image borderImg = borderObj.AddComponent<Image>();
            borderImg.sprite = borderSprite;
            borderImg.type = Image.Type.Sliced;
            borderImg.color = SpatialUiStyle.BorderIdleColor;
            borderImg.raycastTarget = false;

            // Header bar (top 56px)
            GameObject headerObj = CreateUiObject("Header", frameObj.transform);
            RectTransform headerRect = headerObj.GetComponent<RectTransform>();
            headerRect.anchorMin = new Vector2(0f, 1f);
            headerRect.anchorMax = new Vector2(1f, 1f);
            headerRect.pivot = new Vector2(0.5f, 1f);
            headerRect.anchoredPosition = Vector2.zero;
            headerRect.sizeDelta = new Vector2(0f, 56f);
            Image headerBg = headerObj.AddComponent<Image>();
            headerBg.sprite = roundedSprite;
            headerBg.type = Image.Type.Sliced;
            headerBg.color = SpatialUiStyle.HeaderBackgroundColor;
            headerBg.raycastTarget = true;
            AttachDragger(headerObj, grab);

            GameObject dotObj = CreateUiObject("StateDot", headerObj.transform);
            RectTransform dotRect = dotObj.GetComponent<RectTransform>();
            dotRect.anchorMin = new Vector2(0f, 0.5f);
            dotRect.anchorMax = new Vector2(0f, 0.5f);
            dotRect.pivot = new Vector2(0f, 0.5f);
            dotRect.anchoredPosition = new Vector2(14f, 6f);
            dotRect.sizeDelta = new Vector2(11f, 11f);
            _stateDot = dotObj.AddComponent<Image>();
            _stateDot.sprite = circleSprite;
            _stateDot.color = SpatialUiStyle.BorderHoverColor;
            _stateDot.raycastTarget = false;

            Text titleTxt = CreateText("Title", headerObj.transform, _font, 18, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);
            RectTransform titleRect = titleTxt.rectTransform;
            titleRect.anchorMin = new Vector2(0f, 0.5f);
            titleRect.anchorMax = new Vector2(0f, 0.5f);
            titleRect.pivot = new Vector2(0f, 0.5f);
            titleRect.anchoredPosition = new Vector2(32f, 8f);
            titleRect.sizeDelta = new Vector2(150f, 24f);
            titleTxt.text = "CALIB LIVE QA";

            _endpointSubtitleText = CreateText("EndpointSubtitle", headerObj.transform, _font, 12, FontStyle.Normal, SpatialUiStyle.StatusWaitingTextColor, TextAnchor.MiddleLeft);
            RectTransform subRect = _endpointSubtitleText.rectTransform;
            subRect.anchorMin = new Vector2(0f, 0.5f);
            subRect.anchorMax = new Vector2(0f, 0.5f);
            subRect.pivot = new Vector2(0f, 0.5f);
            subRect.anchoredPosition = new Vector2(32f, -13f);
            subRect.sizeDelta = new Vector2(280f, 18f);
            _endpointSubtitleText.text = "Host: none";

            // State / stage pill
            GameObject pillObj = CreateUiObject("StatePill", headerObj.transform);
            RectTransform pillRect = pillObj.GetComponent<RectTransform>();
            pillRect.anchorMin = new Vector2(0.5f, 0.5f);
            pillRect.anchorMax = new Vector2(0.5f, 0.5f);
            pillRect.pivot = new Vector2(0.5f, 0.5f);
            pillRect.anchoredPosition = new Vector2(34f, 4f);
            pillRect.sizeDelta = new Vector2(198f, 30f);
            _statePillBg = pillObj.AddComponent<Image>();
            _statePillBg.sprite = pillSprite;
            _statePillBg.type = Image.Type.Sliced;
            _statePillBg.color = SpatialUiStyle.WithAlpha(SpatialUiStyle.BorderHoverColor, 0.22f);
            _statePillBg.raycastTarget = false;

            _statePillText = CreateText("StatePillLabel", pillObj.transform, _font, 13, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);
            StretchFill(_statePillText.rectTransform);
            _statePillText.text = "IDLE";

            CreateButton("HostBtn", headerObj.transform, _font, roundedSprite, "Host",
                new Vector2(-86f, 0f), new Vector2(68f, 34f), SpatialUiStyle.ButtonNeutralColor, ToggleHostEditor);
            CreateButton("HideBtn", headerObj.transform, _font, roundedSprite, "Hide",
                new Vector2(-12f, 0f), new Vector2(66f, 34f), SpatialUiStyle.ButtonDangerColor, () => _onHideRequested?.Invoke());

            // 2x2 Camera Heatmap Grid (y = -66 to -352 from top)
            float gridTop = -66f;
            float tileW = 300f;
            float tileH = 140f;
            float gapX = 12f;
            float gapY = 10f;
            float leftMargin = 14f;

            for (int i = 0; i < 4; i++)
            {
                int row = i / 2;
                int col = i % 2;
                float x = leftMargin + col * (tileW + gapX);
                float y = gridTop - row * (tileH + gapY);
                _tiles[i] = CreateCameraTile(
                    frameObj.transform,
                    CanonicalCameraIds[i],
                    CanonicalCameraLabels[i],
                    CanonicalCameraAccents[i],
                    new Vector2(x, y),
                    new Vector2(tileW, tileH),
                    roundedSprite,
                    pillSprite);
            }

            // Multi-task progress strip (y = -362, height 54)
            float stripTop = -364f;
            float chipW = 116f;
            float chipH = 52f;
            float chipGap = 8f;
            _stereoChip = CreateMetricChip(frameObj.transform, "StereoChip", new Vector2(14f + 0 * (chipW + chipGap), stripTop), new Vector2(chipW, chipH), roundedSprite, "STEREO", "0/0");
            _handeyeLeftChip = CreateMetricChip(frameObj.transform, "HeLeftChip", new Vector2(14f + 1 * (chipW + chipGap), stripTop), new Vector2(chipW, chipH), roundedSprite, "HE-L", "0/0");
            _handeyeRightChip = CreateMetricChip(frameObj.transform, "HeRightChip", new Vector2(14f + 2 * (chipW + chipGap), stripTop), new Vector2(chipW, chipH), roundedSprite, "HE-R", "0/0");
            _fkChip = CreateMetricChip(frameObj.transform, "FkChip", new Vector2(14f + 3 * (chipW + chipGap), stripTop), new Vector2(chipW, chipH), roundedSprite, "FK", "0/0");
            _pairChip = CreateMetricChip(frameObj.transform, "PairChip", new Vector2(14f + 4 * (chipW + chipGap), stripTop), new Vector2(chipW, chipH), roundedSprite, "HE-PAIR", "--");

            // Overall progress bar + ready badge (y = -426, height 44)
            GameObject progressSection = CreateUiObject("ProgressSection", frameObj.transform);
            RectTransform progSecRect = progressSection.GetComponent<RectTransform>();
            progSecRect.anchorMin = new Vector2(0f, 1f);
            progSecRect.anchorMax = new Vector2(1f, 1f);
            progSecRect.pivot = new Vector2(0.5f, 1f);
            progSecRect.anchoredPosition = new Vector2(0f, -424f);
            progSecRect.sizeDelta = new Vector2(-28f, 44f);

            _progressLabelText = CreateText("ProgressLabel", progressSection.transform, _font, 14, FontStyle.Bold, SpatialUiStyle.StatusPlayingTextColor, TextAnchor.MiddleLeft);
            RectTransform progLblRect = _progressLabelText.rectTransform;
            progLblRect.anchorMin = new Vector2(0f, 1f);
            progLblRect.anchorMax = new Vector2(0.68f, 1f);
            progLblRect.pivot = new Vector2(0f, 1f);
            progLblRect.anchoredPosition = Vector2.zero;
            progLblRect.sizeDelta = new Vector2(0f, 22f);
            _progressLabelText.text = "PROGRESS 0%";

            GameObject readyObj = CreateUiObject("ReadyBadge", progressSection.transform);
            RectTransform readyRect = readyObj.GetComponent<RectTransform>();
            readyRect.anchorMin = new Vector2(1f, 1f);
            readyRect.anchorMax = new Vector2(1f, 1f);
            readyRect.pivot = new Vector2(1f, 1f);
            readyRect.anchoredPosition = Vector2.zero;
            readyRect.sizeDelta = new Vector2(180f, 24f);
            _readyBadgeBg = readyObj.AddComponent<Image>();
            _readyBadgeBg.sprite = pillSprite;
            _readyBadgeBg.type = Image.Type.Sliced;
            _readyBadgeBg.color = SpatialUiStyle.ButtonNeutralColor;
            _readyBadgeBg.raycastTarget = false;
            _readyBadgeText = CreateText("ReadyBadgeText", readyObj.transform, _font, 12, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);
            StretchFill(_readyBadgeText.rectTransform);
            _readyBadgeText.text = "COLLECTING";

            GameObject trackObj = CreateUiObject("ProgressTrack", progressSection.transform);
            RectTransform trackRect = trackObj.GetComponent<RectTransform>();
            trackRect.anchorMin = new Vector2(0f, 0f);
            trackRect.anchorMax = new Vector2(1f, 0f);
            trackRect.pivot = new Vector2(0.5f, 0f);
            trackRect.anchoredPosition = new Vector2(0f, 2f);
            trackRect.sizeDelta = new Vector2(0f, 12f);
            Image trackBg = trackObj.AddComponent<Image>();
            trackBg.color = new Color(0.14f, 0.18f, 0.25f, 1f);
            trackBg.raycastTarget = false;

            GameObject fillObj = CreateUiObject("ProgressFill", trackObj.transform);
            _progressFillRect = fillObj.GetComponent<RectTransform>();
            _progressFillRect.anchorMin = new Vector2(0f, 0f);
            _progressFillRect.anchorMax = new Vector2(0f, 1f);
            _progressFillRect.offsetMin = Vector2.zero;
            _progressFillRect.offsetMax = Vector2.zero;
            Image fillImg = fillObj.AddComponent<Image>();
            fillImg.color = SpatialUiStyle.HeadCameraColor;
            fillImg.raycastTarget = false;

            // Advice Banner (bottom 76px)
            GameObject adviceBox = CreateUiObject("AdviceBanner", frameObj.transform);
            RectTransform adviceBoxRect = adviceBox.GetComponent<RectTransform>();
            adviceBoxRect.anchorMin = new Vector2(0f, 0f);
            adviceBoxRect.anchorMax = new Vector2(1f, 0f);
            adviceBoxRect.pivot = new Vector2(0.5f, 0f);
            adviceBoxRect.anchoredPosition = new Vector2(0f, 14f);
            adviceBoxRect.sizeDelta = new Vector2(-28f, 76f);
            Image adviceBg = adviceBox.AddComponent<Image>();
            adviceBg.sprite = roundedSprite;
            adviceBg.type = Image.Type.Sliced;
            adviceBg.color = new Color(0.05f, 0.07f, 0.11f, 0.96f);
            adviceBg.raycastTarget = false;

            GameObject accentBarObj = CreateUiObject("AdviceAccent", adviceBox.transform);
            RectTransform accentBarRect = accentBarObj.GetComponent<RectTransform>();
            accentBarRect.anchorMin = new Vector2(0f, 0f);
            accentBarRect.anchorMax = new Vector2(0f, 1f);
            accentBarRect.pivot = new Vector2(0f, 0.5f);
            accentBarRect.anchoredPosition = new Vector2(6f, 0f);
            accentBarRect.sizeDelta = new Vector2(5f, -16f);
            _adviceAccentBar = accentBarObj.AddComponent<Image>();
            _adviceAccentBar.color = SpatialUiStyle.BorderHoverColor;
            _adviceAccentBar.raycastTarget = false;

            _adviceText = CreateText("AdviceText", adviceBox.transform, _font, 16, FontStyle.Normal, SpatialUiStyle.StatusPlayingTextColor, TextAnchor.MiddleLeft);
            RectTransform advTxtRect = _adviceText.rectTransform;
            advTxtRect.anchorMin = Vector2.zero;
            advTxtRect.anchorMax = Vector2.one;
            advTxtRect.offsetMin = new Vector2(20f, 6f);
            advTxtRect.offsetMax = new Vector2(-12f, -6f);
            _adviceText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _adviceText.verticalOverflow = VerticalWrapMode.Truncate;
            _adviceText.resizeTextForBestFit = true;
            _adviceText.resizeTextMinSize = 12;
            _adviceText.resizeTextMaxSize = 17;
            _adviceText.text = "Waiting for calibration QA telemetry...";

            // Collapsible Host Override bar (sits over top of grid only when [Host] is clicked)
            BuildHostEditorRow(frameObj.transform, roundedSprite);

            // Bottom grab handle pill below card
            GameObject handleBarObj = CreateUiObject("GrabHandleBar", canvasObj.transform);
            RectTransform handleBarRect = handleBarObj.GetComponent<RectTransform>();
            handleBarRect.anchorMin = new Vector2(0.5f, 0f);
            handleBarRect.anchorMax = new Vector2(0.5f, 0f);
            handleBarRect.pivot = new Vector2(0.5f, 0.5f);
            handleBarRect.anchoredPosition = new Vector2(0f, -24f);
            handleBarRect.sizeDelta = new Vector2(200f, 32f);
            Image handleHit = handleBarObj.AddComponent<Image>();
            handleHit.color = new Color(0f, 0f, 0f, 0.001f);
            handleHit.raycastTarget = true;
            AttachDragger(handleBarObj, grab);

            GameObject pillHandleObj = CreateUiObject("GrabHandlePill", handleBarObj.transform);
            RectTransform pillHandleRect = pillHandleObj.GetComponent<RectTransform>();
            pillHandleRect.anchorMin = new Vector2(0.5f, 0.5f);
            pillHandleRect.anchorMax = new Vector2(0.5f, 0.5f);
            pillHandleRect.pivot = new Vector2(0.5f, 0.5f);
            pillHandleRect.sizeDelta = new Vector2(140f, 10f);
            Image pillHandleImg = pillHandleObj.AddComponent<Image>();
            pillHandleImg.sprite = pillSprite;
            pillHandleImg.type = Image.Type.Sliced;
            pillHandleImg.color = SpatialUiStyle.HandleIdleColor;
            pillHandleImg.raycastTarget = false;
        }

        private void BuildHostEditorRow(Transform parent, Sprite roundedSprite)
        {
            _hostEditorRow = CreateUiObject("HostOverrideRow", parent);
            RectTransform rowRect = _hostEditorRow.GetComponent<RectTransform>();
            rowRect.anchorMin = new Vector2(0f, 1f);
            rowRect.anchorMax = new Vector2(1f, 1f);
            rowRect.pivot = new Vector2(0.5f, 1f);
            rowRect.anchoredPosition = new Vector2(0f, -58f);
            rowRect.sizeDelta = new Vector2(-20f, 54f);
            Image rowBg = _hostEditorRow.AddComponent<Image>();
            rowBg.sprite = roundedSprite;
            rowBg.type = Image.Type.Sliced;
            rowBg.color = new Color(0.08f, 0.11f, 0.17f, 0.98f);
            rowBg.raycastTarget = true;

            GameObject inputObj = CreateUiObject("HostInput", _hostEditorRow.transform);
            RectTransform inputRect = inputObj.GetComponent<RectTransform>();
            inputRect.anchorMin = new Vector2(0f, 0.5f);
            inputRect.anchorMax = new Vector2(0f, 0.5f);
            inputRect.pivot = new Vector2(0f, 0.5f);
            inputRect.anchoredPosition = new Vector2(10f, 6f);
            inputRect.sizeDelta = new Vector2(300f, 32f);
            Image inputBg = inputObj.AddComponent<Image>();
            inputBg.color = new Color(0.03f, 0.05f, 0.09f, 1f);

            Text inputText = CreateText("Text", inputObj.transform, _font, 15, FontStyle.Normal, Color.white, TextAnchor.MiddleLeft);
            inputText.rectTransform.anchorMin = Vector2.zero;
            inputText.rectTransform.anchorMax = Vector2.one;
            inputText.rectTransform.offsetMin = new Vector2(8f, 2f);
            inputText.rectTransform.offsetMax = new Vector2(-8f, -2f);
            inputText.supportRichText = false;

            Text placeholder = CreateText("Placeholder", inputObj.transform, _font, 14, FontStyle.Italic, SpatialUiStyle.StatusWaitingTextColor, TextAnchor.MiddleLeft);
            placeholder.rectTransform.anchorMin = Vector2.zero;
            placeholder.rectTransform.anchorMax = Vector2.one;
            placeholder.rectTransform.offsetMin = new Vector2(8f, 2f);
            placeholder.rectTransform.offsetMax = new Vector2(-8f, -2f);
            placeholder.text = "Robot IP or http://ip:27431";

            _hostInputField = inputObj.AddComponent<InputField>();
            _hostInputField.targetGraphic = inputBg;
            _hostInputField.textComponent = inputText;
            _hostInputField.placeholder = placeholder;

            _hostFeedbackText = CreateText("HostFeedback", _hostEditorRow.transform, _font, 11, FontStyle.Normal, SpatialUiStyle.StatusWaitingTextColor, TextAnchor.MiddleLeft);
            RectTransform fbRect = _hostFeedbackText.rectTransform;
            fbRect.anchorMin = new Vector2(0f, 0f);
            fbRect.anchorMax = new Vector2(1f, 0f);
            fbRect.pivot = new Vector2(0f, 0f);
            fbRect.anchoredPosition = new Vector2(12f, 2f);
            fbRect.sizeDelta = new Vector2(-24f, 14f);
            _hostFeedbackText.text = "Override robot IP when video relay differs from robot.";

            CreateButton("ApplyHostBtn", _hostEditorRow.transform, _font, roundedSprite, "Apply",
                new Vector2(-170f, 6f), new Vector2(74f, 32f), SpatialUiStyle.ButtonSuccessColor,
                () => _onHostOverrideSubmitted?.Invoke(_hostInputField != null ? _hostInputField.text : string.Empty));
            CreateButton("NextHostBtn", _hostEditorRow.transform, _font, roundedSprite, "Cycle",
                new Vector2(-90f, 6f), new Vector2(74f, 32f), SpatialUiStyle.ButtonAccentColor,
                () => _onHostCycleRequested?.Invoke());
            CreateButton("AutoHostBtn", _hostEditorRow.transform, _font, roundedSprite, "Auto",
                new Vector2(-10f, 6f), new Vector2(72f, 32f), SpatialUiStyle.ButtonNeutralColor,
                () => _onHostOverrideCleared?.Invoke());

            _hostEditorRow.SetActive(false);
        }

        private CameraTileView CreateCameraTile(
            Transform parent,
            string cameraId,
            string labelEn,
            Color accentColor,
            Vector2 topLeftPos,
            Vector2 size,
            Sprite roundedSprite,
            Sprite pillSprite)
        {
            GameObject tileObj = CreateUiObject($"Tile_{cameraId}", parent);
            RectTransform tileRect = tileObj.GetComponent<RectTransform>();
            tileRect.anchorMin = new Vector2(0f, 1f);
            tileRect.anchorMax = new Vector2(0f, 1f);
            tileRect.pivot = new Vector2(0f, 1f);
            tileRect.anchoredPosition = topLeftPos;
            tileRect.sizeDelta = size;
            Image tileBg = tileObj.AddComponent<Image>();
            tileBg.sprite = roundedSprite;
            tileBg.type = Image.Type.Sliced;
            tileBg.color = new Color(0.10f, 0.13f, 0.19f, 0.94f);
            tileBg.raycastTarget = false;

            Text titleTxt = CreateText("Title", tileObj.transform, _font, 14, FontStyle.Bold, Color.Lerp(accentColor, Color.white, 0.35f), TextAnchor.MiddleLeft);
            RectTransform titleRect = titleTxt.rectTransform;
            titleRect.anchorMin = new Vector2(0f, 1f);
            titleRect.anchorMax = new Vector2(0.55f, 1f);
            titleRect.pivot = new Vector2(0f, 1f);
            titleRect.anchoredPosition = new Vector2(8f, -4f);
            titleRect.sizeDelta = new Vector2(0f, 22f);
            titleTxt.text = labelEn;

            Text pctTxt = CreateText("Percent", tileObj.transform, _font, 14, FontStyle.Bold, Color.white, TextAnchor.MiddleRight);
            RectTransform pctRect = pctTxt.rectTransform;
            pctRect.anchorMin = new Vector2(0.50f, 1f);
            pctRect.anchorMax = new Vector2(0.76f, 1f);
            pctRect.pivot = new Vector2(1f, 1f);
            pctRect.anchoredPosition = new Vector2(-4f, -4f);
            pctRect.sizeDelta = new Vector2(0f, 22f);
            pctTxt.text = "0%";

            GameObject statusObj = CreateUiObject("StatusPill", tileObj.transform);
            RectTransform statusRect = statusObj.GetComponent<RectTransform>();
            statusRect.anchorMin = new Vector2(1f, 1f);
            statusRect.anchorMax = new Vector2(1f, 1f);
            statusRect.pivot = new Vector2(1f, 1f);
            statusRect.anchoredPosition = new Vector2(-6f, -4f);
            statusRect.sizeDelta = new Vector2(64f, 20f);
            Image statusBg = statusObj.AddComponent<Image>();
            statusBg.sprite = pillSprite;
            statusBg.type = Image.Type.Sliced;
            statusBg.color = SpatialUiStyle.ButtonNeutralColor;
            statusBg.raycastTarget = false;
            Text statusTxt = CreateText("StatusLabel", statusObj.transform, _font, 11, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);
            StretchFill(statusTxt.rectTransform);
            statusTxt.text = "WAIT";

            // Heatmap backing box
            GameObject mapBox = CreateUiObject("HeatmapBox", tileObj.transform);
            RectTransform mapBoxRect = mapBox.GetComponent<RectTransform>();
            mapBoxRect.anchorMin = new Vector2(0f, 0f);
            mapBoxRect.anchorMax = new Vector2(1f, 1f);
            mapBoxRect.offsetMin = new Vector2(8f, 24f);
            mapBoxRect.offsetMax = new Vector2(-8f, -28f);
            Image mapBg = mapBox.AddComponent<Image>();
            mapBg.color = SpatialUiStyle.VideoViewportBackgroundColor;
            mapBg.raycastTarget = false;

            GameObject heatmapObj = CreateUiObject("HeatmapGrid", mapBox.transform);
            StretchFill(heatmapObj.GetComponent<RectTransform>());
            CalibrationHeatmapGraphic heatmap = heatmapObj.AddComponent<CalibrationHeatmapGraphic>();
            heatmap.CompactOverviewStyle = true;
            heatmap.raycastTarget = false;
            heatmap.enabled = false;

            Text footTxt = CreateText("Footnote", tileObj.transform, _font, 11, FontStyle.Normal, SpatialUiStyle.StatusWaitingTextColor, TextAnchor.MiddleLeft);
            RectTransform footRect = footTxt.rectTransform;
            footRect.anchorMin = new Vector2(0f, 0f);
            footRect.anchorMax = new Vector2(1f, 0f);
            footRect.pivot = new Vector2(0.5f, 0f);
            footRect.anchoredPosition = new Vector2(0f, 3f);
            footRect.sizeDelta = new Vector2(-16f, 18f);
            footTxt.verticalOverflow = VerticalWrapMode.Truncate;
            footTxt.text = "Waiting...";

            return new CameraTileView
            {
                CameraId = cameraId,
                DefaultLabelEn = labelEn,
                TitleText = titleTxt,
                PercentText = pctTxt,
                StatusBg = statusBg,
                StatusText = statusTxt,
                Heatmap = heatmap,
                FootnoteText = footTxt,
            };
        }

        private MetricChipView CreateMetricChip(
            Transform parent,
            string name,
            Vector2 topLeftPos,
            Vector2 size,
            Sprite roundedSprite,
            string label,
            string value)
        {
            GameObject obj = CreateUiObject(name, parent);
            RectTransform rect = obj.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = topLeftPos;
            rect.sizeDelta = size;
            Image bg = obj.AddComponent<Image>();
            bg.sprite = roundedSprite;
            bg.type = Image.Type.Sliced;
            bg.color = new Color(0.14f, 0.17f, 0.24f, 0.90f);
            bg.raycastTarget = false;

            Text lblTxt = CreateText("Label", obj.transform, _font, 12, FontStyle.Bold, SpatialUiStyle.StatusWaitingTextColor, TextAnchor.MiddleCenter);
            RectTransform lblRect = lblTxt.rectTransform;
            lblRect.anchorMin = new Vector2(0f, 0.52f);
            lblRect.anchorMax = new Vector2(1f, 1f);
            lblRect.offsetMin = Vector2.zero;
            lblRect.offsetMax = Vector2.zero;
            lblTxt.text = label;

            Text valTxt = CreateText("Value", obj.transform, _font, 15, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);
            RectTransform valRect = valTxt.rectTransform;
            valRect.anchorMin = new Vector2(0f, 0f);
            valRect.anchorMax = new Vector2(1f, 0.56f);
            valRect.offsetMin = Vector2.zero;
            valRect.offsetMax = Vector2.zero;
            valTxt.text = value;

            return new MetricChipView
            {
                Background = bg,
                LabelText = lblTxt,
                ValueText = valTxt,
            };
        }

        private void AttachDragger(GameObject target, XRGrabInteractable grab)
        {
            FloatingWindowPointerDragger dragger = target.AddComponent<FloatingWindowPointerDragger>();
            dragger.TargetRoot = transform;
            dragger.GrabInteractable = grab;
            dragger.OnDragStarted += () => _userMoved = true;
        }

        private static GameObject CreateUiObject(string name, Transform parent)
        {
            GameObject obj = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer));
            obj.transform.SetParent(parent, false);
            return obj;
        }

        private static void StretchFill(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }

        private static Text CreateText(
            string name,
            Transform parent,
            Font font,
            int fontSize,
            FontStyle style,
            Color color,
            TextAnchor alignment)
        {
            GameObject obj = CreateUiObject(name, parent);
            Text txt = obj.AddComponent<Text>();
            txt.font = font;
            txt.fontSize = fontSize;
            txt.fontStyle = style;
            txt.color = color;
            txt.alignment = alignment;
            txt.raycastTarget = false;
            return txt;
        }

        private static Button CreateButton(
            string name,
            Transform parent,
            Font font,
            Sprite sprite,
            string label,
            Vector2 anchoredPos,
            Vector2 size,
            Color bgColor,
            Action onClick)
        {
            GameObject btnObj = CreateUiObject(name, parent);
            RectTransform rect = btnObj.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(1f, 0.5f);
            rect.anchorMax = new Vector2(1f, 0.5f);
            rect.pivot = new Vector2(1f, 0.5f);
            rect.anchoredPosition = anchoredPos;
            rect.sizeDelta = size;

            Image img = btnObj.AddComponent<Image>();
            img.sprite = sprite;
            img.type = Image.Type.Sliced;
            img.color = bgColor;
            img.raycastTarget = true;

            Button btn = btnObj.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => onClick?.Invoke());

            Text txt = CreateText("Label", btnObj.transform, font, 15, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);
            StretchFill(txt.rectTransform);
            txt.text = label;
            return btn;
        }
    }
}
