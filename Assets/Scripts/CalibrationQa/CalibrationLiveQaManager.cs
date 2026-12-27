using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Robot;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace XRoboToolkit.CalibrationQa
{
    /// <summary>
    /// Keeps any external QA ON/OFF button (in CalibBar or MultiCameraLauncherBar)
    /// synchronized with CalibrationLiveQaManager's global toggle state.
    /// </summary>
    public sealed class CalibrationQaToggleButtonView : MonoBehaviour
    {
        public Image ButtonImage;
        public Text ButtonLabel;

        private bool _subscribed;

        public void Initialize()
        {
            if (!_subscribed)
            {
                CalibrationLiveQaManager.QaOverlayEnabledChanged += HandleToggleChanged;
                _subscribed = true;
            }
            Refresh();
        }

        private void OnEnable()
        {
            Initialize();
        }

        private void OnDestroy()
        {
            if (_subscribed)
            {
                CalibrationLiveQaManager.QaOverlayEnabledChanged -= HandleToggleChanged;
                _subscribed = false;
            }
        }

        private void HandleToggleChanged(bool _)
        {
            if (this == null)
            {
                CalibrationLiveQaManager.QaOverlayEnabledChanged -= HandleToggleChanged;
                return;
            }
            Refresh();
        }

        public void Refresh()
        {
            bool on = CalibrationLiveQaManager.QaOverlayEnabled;
            if (ButtonLabel != null)
            {
                ButtonLabel.text = on ? "QA ON" : "QA OFF";
            }
            if (ButtonImage != null)
            {
                ButtonImage.color = on
                    ? SpatialUiStyle.ButtonSuccessColor
                    : SpatialUiStyle.ButtonNeutralColor;
            }
        }
    }

    /// <summary>
    /// Coordinates purely asynchronous LAN HTTP polling of http://&lt;robot-ip&gt;:27431/api/qa-summary
    /// (zero touch to 63901 teleop TCP), drives the auto-visibility state machine, pushes 5x5
    /// heatmap overlays onto all open floating camera windows, and manages the compact 2x2 overview card.
    /// </summary>
    public sealed class CalibrationLiveQaManager : MonoBehaviour
    {
        public const int HttpTimeoutSeconds = 1;
        private const float TickIntervalSeconds = 0.25f;

        private static CalibrationLiveQaManager _instance;
        private static bool _qaOverlayEnabled = true;

        public static CalibrationLiveQaManager Instance => _instance;

        public static bool QaOverlayEnabled
        {
            get => _qaOverlayEnabled;
            set => SetQaOverlayEnabled(value);
        }

        public static event Action<bool> QaOverlayEnabledChanged;

        private readonly CalibrationQaStateMachine _stateMachine = new CalibrationQaStateMachine();
        private readonly List<QaCameraCoverage> _portCamerasScratch = new List<QaCameraCoverage>(2);

        private MultiCameraWindowManager _windowManager;
        private UICameraCtrl _cameraCtrl;
        private CalibrationQaOverviewPanel _overviewPanel;
        private Coroutine _pollCoroutine;
        private string _intentQaSummaryUrl = string.Empty;
        private ResolvedQaEndpoint _activeEndpoint;
        private float _nextTickRealtime;
        private bool _forcePollNow;
        private int _hostCycleIndex;

        public CalibrationQaStateMachine StateMachine => _stateMachine;
        public ResolvedQaEndpoint ActiveEndpoint => _activeEndpoint;
        public CalibrationQaOverviewPanel OverviewPanel => _overviewPanel;

        public static void ToggleQaOverlay()
        {
            SetQaOverlayEnabled(!_qaOverlayEnabled);
        }

        public static void SetQaOverlayEnabled(bool enabled)
        {
            bool changed = _qaOverlayEnabled != enabled;
            _qaOverlayEnabled = enabled;
            if (_instance != null)
            {
                QaStateUpdateResult res = _instance._stateMachine.SetUserEnabled(enabled);
                if (res.VisibilityChanged || changed)
                {
                    _instance.ApplyVisualState();
                }
            }
            if (changed)
            {
                CrashProbe.Breadcrumb("calib_qa.toggle", $"enabled={enabled}");
                QaOverlayEnabledChanged?.Invoke(enabled);
            }
        }

        public static void ResetGlobalToggleForTests(bool enabled = true)
        {
            _qaOverlayEnabled = enabled;
            QaOverlayEnabledChanged?.Invoke(enabled);
        }

        public void Bind(MultiCameraWindowManager windowManager, UICameraCtrl cameraCtrl)
        {
            _windowManager = windowManager;
            _cameraCtrl = cameraCtrl;
        }

        private void Awake()
        {
            _instance = this;
            _stateMachine.SetUserEnabled(_qaOverlayEnabled);
            _intentQaSummaryUrl = LoadLaunchQaSummaryUrl();
        }

        private void OnEnable()
        {
            if (_pollCoroutine == null && Application.isPlaying)
            {
                _pollCoroutine = StartCoroutine(PollLoop());
            }
        }

        private void OnDisable()
        {
            if (_pollCoroutine != null)
            {
                StopCoroutine(_pollCoroutine);
                _pollCoroutine = null;
            }
        }

        private void OnDestroy()
        {
            if (_instance == this)
            {
                _instance = null;
            }
            if (_overviewPanel != null)
            {
                if (Application.isPlaying)
                {
                    Destroy(_overviewPanel.gameObject);
                }
                else
                {
                    DestroyImmediate(_overviewPanel.gameObject);
                }
                _overviewPanel = null;
            }
        }

        private void Update()
        {
            float now = Time.realtimeSinceStartup;
            if (now < _nextTickRealtime)
            {
                return;
            }
            _nextTickRealtime = now + TickIntervalSeconds;

            QaStateUpdateResult tickRes = _stateMachine.Tick(now);
            if (tickRes.VisibilityChanged || tickRes.DataChanged || tickRes.ClearedByStaleTimeout || tickRes.CollapsedAfterTerminalHold)
            {
                if (tickRes.ClearedByStaleTimeout)
                {
                    CrashProbe.Breadcrumb("calib_qa.stale_timeout", _stateMachine.LastTransitionReason, LogType.Warning);
                }
                else if (tickRes.CollapsedAfterTerminalHold)
                {
                    CrashProbe.Breadcrumb("calib_qa.terminal_collapsed", _stateMachine.LastTransitionReason);
                }
                ApplyVisualState();
            }
        }

        public void NotifyWindowOpened(RemoteCameraWindow window)
        {
            if (window == null)
            {
                return;
            }
            ApplyHeatmapToWindow(window);
        }

        public void RecenterOverviewPanel(Vector3 anchorPosition, Quaternion anchorRotation)
        {
            if (_overviewPanel == null || _overviewPanel.UserMoved)
            {
                return;
            }
            MultiCameraPortUtility.ComputeSpawnPose(
                0,
                1,
                anchorPosition,
                anchorRotation,
                out Vector3 pos,
                out Quaternion rot,
                distanceMeters: CalibrationQaOverviewPanel.DefaultDistanceMeters,
                arcStepDegrees: 0f,
                verticalOffsetMeters: CalibrationQaOverviewPanel.DefaultVerticalOffsetMeters);
            _overviewPanel.SetPose(pos, rot);
        }

        public CalibrationQaEndpointInputs CollectEndpointInputs()
        {
            return new CalibrationQaEndpointInputs
            {
                ManualHostOverride = CalibrationQaEndpointResolver.LoadHostOverride(),
                IntentQaSummaryUrl = _intentQaSummaryUrl,
                ActiveVideoPeerAddress = ResolveBestVideoPeerAddress(),
                ActiveAudioHost = _cameraCtrl != null ? _cameraCtrl.ActiveAudioHost : string.Empty,
                VisionStoreAddress = RemoteVisionAddressStore.Load(RemoteVisionAddressStore.LoadLastVideoSource()),
                TcpTargetIp = TcpHandler.GetTargetIP,
                PcServiceAddress = PcServiceAddressStore.Load(),
            };
        }

        private string ResolveBestVideoPeerAddress()
        {
            if (_windowManager == null)
            {
                return string.Empty;
            }

            // Prefer active HEAD (12345) peer first, then any playing window, then any listening window.
            if (_windowManager.TryGetWindow(MultiCameraPortUtility.HeadCameraPort, out RemoteCameraWindow head) &&
                head != null &&
                head.HasActiveSignal &&
                !CalibrationQaEndpointResolver.IsExcludedAutoHost(head.VideoPeerAddress))
            {
                return head.VideoPeerAddress;
            }

            IReadOnlyList<RemoteCameraWindow> windows = _windowManager.GetOpenWindows();
            string fallbackPeer = string.Empty;
            for (int i = 0; i < windows.Count; i++)
            {
                RemoteCameraWindow w = windows[i];
                if (w == null || CalibrationQaEndpointResolver.IsExcludedAutoHost(w.VideoPeerAddress))
                {
                    continue;
                }
                if (w.HasActiveSignal)
                {
                    return w.VideoPeerAddress;
                }
                if (string.IsNullOrEmpty(fallbackPeer))
                {
                    fallbackPeer = w.VideoPeerAddress;
                }
            }
            return fallbackPeer;
        }

        private IEnumerator PollLoop()
        {
            // Small initial delay so startup scene/windows finish initializing smoothly.
            yield return new WaitForSecondsRealtime(0.5f);

            while (enabled)
            {
                _forcePollNow = false;
                CalibrationQaEndpointInputs inputs = CollectEndpointInputs();
                ResolvedQaEndpoint resolved = CalibrationQaEndpointResolver.Resolve(in inputs);

                if (!string.Equals(resolved.Url, _activeEndpoint.Url, StringComparison.Ordinal))
                {
                    _activeEndpoint = resolved;
                    QaStateUpdateResult changeRes = _stateMachine.OnEndpointChanged();
                    if (changeRes.VisibilityChanged || changeRes.DataChanged)
                    {
                        ApplyVisualState();
                    }
                    else if (_overviewPanel != null)
                    {
                        _overviewPanel.SetEndpointDisplay(_activeEndpoint);
                    }
                }
                else
                {
                    _activeEndpoint = resolved;
                }

                if (_activeEndpoint.IsValid)
                {
                    yield return PollOnceAsync(_activeEndpoint.Url);
                }

                float waitSeconds = _stateMachine.ComputeNextPollDelaySeconds();
                float deadline = Time.realtimeSinceStartup + waitSeconds;
                while (Time.realtimeSinceStartup < deadline && !_forcePollNow)
                {
                    yield return null;
                }
            }
        }

        private IEnumerator PollOnceAsync(string url)
        {
            using (UnityWebRequest request = UnityWebRequest.Get(url))
            {
                request.timeout = HttpTimeoutSeconds;
                request.SetRequestHeader("Accept", "application/json");
                if (!string.IsNullOrEmpty(_stateMachine.LastEtag))
                {
                    request.SetRequestHeader("If-None-Match", _stateMachine.LastEtag);
                }

                UnityWebRequestAsyncOperation op = request.SendWebRequest();
                float guardDeadline = Time.realtimeSinceStartup + HttpTimeoutSeconds + 0.35f;
                while (!op.isDone)
                {
                    if (Time.realtimeSinceStartup > guardDeadline)
                    {
                        request.Abort();
                        break;
                    }
                    yield return null;
                }

                float now = Time.realtimeSinceStartup;
                QaStateUpdateResult result;

                if (request.responseCode == 304)
                {
                    string etag304 = request.GetResponseHeader("ETag");
                    result = _stateMachine.ApplyHttp304(now, etag304);
                }
                else if (request.result == UnityWebRequest.Result.Success && request.responseCode == 200)
                {
                    string body = request.downloadHandler != null ? request.downloadHandler.text : string.Empty;
                    string etag = request.GetResponseHeader("ETag");
                    if (CalibrationQaSummary.TryParse(body, out CalibrationQaSummary parsed, out string parseError))
                    {
                        bool wasUserEnabled = _qaOverlayEnabled;
                        result = _stateMachine.ApplyHttp200(parsed, etag, now);
                        // Sync static toggle if new session_id auto-restored visibility.
                        if (_stateMachine.UserEnabled != wasUserEnabled)
                        {
                            _qaOverlayEnabled = _stateMachine.UserEnabled;
                            QaOverlayEnabledChanged?.Invoke(_qaOverlayEnabled);
                        }
                    }
                    else
                    {
                        CrashProbe.Breadcrumb("calib_qa.parse_error", parseError, LogType.Warning);
                        result = _stateMachine.ApplyHttpError(now);
                    }
                }
                else
                {
                    result = _stateMachine.ApplyHttpError(now);
                }

                if (result.VisibilityChanged || result.DataChanged || result.ClearedByStaleTimeout || result.CollapsedAfterTerminalHold)
                {
                    ApplyVisualState();
                }
            }
        }

        public void ApplyVisualState()
        {
            // Update all open floating camera windows' 5x5 heatmap graphics.
            if (_windowManager != null)
            {
                IReadOnlyList<RemoteCameraWindow> windows = _windowManager.GetOpenWindows();
                for (int i = 0; i < windows.Count; i++)
                {
                    ApplyHeatmapToWindow(windows[i]);
                }
            }

            // Lazily instantiate and update the 2x2 overview card ONLY when active/visible.
            bool showOverview = _stateMachine.ShouldShowOverview;
            if (showOverview)
            {
                EnsureOverviewPanel();
                _overviewPanel.SetVisible(true);
                _overviewPanel.RenderSummary(_stateMachine.CurrentSummary, _activeEndpoint);
            }
            else if (_overviewPanel != null)
            {
                _overviewPanel.SetVisible(false);
            }
        }

        private void ApplyHeatmapToWindow(RemoteCameraWindow window)
        {
            if (window == null || window.CalibrationHeatmap == null)
            {
                return;
            }

            if (!_stateMachine.ShouldShowHeatmaps || _stateMachine.CurrentSummary == null)
            {
                window.CalibrationHeatmap.ClearAndHide();
                return;
            }

            CalibrationQaSummary summary = _stateMachine.CurrentSummary;
            summary.FindCamerasForPort(window.Port, _portCamerasScratch);
            window.CalibrationHeatmap.ApplyCameras(
                summary.Seq,
                summary.SessionId,
                visible: true,
                _portCamerasScratch);
        }

        private void EnsureOverviewPanel()
        {
            if (_overviewPanel != null)
            {
                return;
            }

            Vector3 viewerPos = Camera.main != null ? Camera.main.transform.position : new Vector3(0f, 1.4f, 0f);
            Quaternion viewerRot = Camera.main != null ? Camera.main.transform.rotation : Quaternion.identity;
            MultiCameraPortUtility.ComputeSpawnPose(
                0,
                1,
                viewerPos,
                viewerRot,
                out Vector3 pos,
                out Quaternion rot,
                distanceMeters: CalibrationQaOverviewPanel.DefaultDistanceMeters,
                arcStepDegrees: 0f,
                verticalOffsetMeters: CalibrationQaOverviewPanel.DefaultVerticalOffsetMeters);

            Transform parent = _windowManager != null ? _windowManager.FloatingRoot : null;
            _overviewPanel = CalibrationQaOverviewPanel.Create(
                parent,
                pos,
                rot,
                onHideRequested: () => SetQaOverlayEnabled(false),
                onHostOverrideSubmitted: HandleHostOverrideSubmitted,
                onHostOverrideCleared: HandleHostOverrideCleared,
                onHostCycleRequested: HandleHostCycleRequested);
        }

        private void HandleHostOverrideSubmitted(string rawHost)
        {
            if (CalibrationQaEndpointResolver.TrySaveHostOverride(rawHost, out string display))
            {
                _forcePollNow = true;
                CalibrationQaEndpointInputs inputs = CollectEndpointInputs();
                _activeEndpoint = CalibrationQaEndpointResolver.Resolve(in inputs);
                _overviewPanel?.SetEndpointDisplay(_activeEndpoint,
                    string.IsNullOrEmpty(display) ? "Reverted to Auto host." : $"Override saved: {display}");
            }
            else
            {
                _overviewPanel?.SetEndpointDisplay(_activeEndpoint, "Invalid host/URL.");
            }
        }

        private void HandleHostOverrideCleared()
        {
            CalibrationQaEndpointResolver.ClearHostOverride();
            _forcePollNow = true;
            CalibrationQaEndpointInputs inputs = CollectEndpointInputs();
            _activeEndpoint = CalibrationQaEndpointResolver.Resolve(in inputs);
            _overviewPanel?.SetEndpointDisplay(_activeEndpoint, "Auto host discovery active.");
        }

        private void HandleHostCycleRequested()
        {
            CalibrationQaEndpointInputs inputs = CollectEndpointInputs();
            List<string> candidates = CalibrationQaEndpointResolver.CollectAutoCandidates(in inputs);
            if (candidates.Count == 0)
            {
                _overviewPanel?.SetEndpointDisplay(_activeEndpoint, "No discovered hosts to cycle.");
                return;
            }

            _hostCycleIndex = (_hostCycleIndex + 1) % candidates.Count;
            string picked = candidates[_hostCycleIndex];
            HandleHostOverrideSubmitted(picked);
        }

        private static string LoadLaunchQaSummaryUrl()
        {
            string intentVal = ReadAndroidIntentStringExtra(CalibrationQaEndpointResolver.IntentExtraKey);
            if (!string.IsNullOrWhiteSpace(intentVal))
            {
                return intentVal.Trim();
            }

            try
            {
                string filePath = Path.Combine(Application.persistentDataPath, CalibrationQaEndpointResolver.ConfigFileName);
                if (File.Exists(filePath))
                {
                    return File.ReadAllText(filePath).Trim();
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Failed to read {CalibrationQaEndpointResolver.ConfigFileName}: {ex.Message}");
            }
            return string.Empty;
        }

        private static string ReadAndroidIntentStringExtra(string key)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (AndroidJavaClass unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (AndroidJavaObject activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
                using (AndroidJavaObject intent = activity?.Call<AndroidJavaObject>("getIntent"))
                {
                    if (intent != null && intent.Call<bool>("hasExtra", key))
                    {
                        return intent.Call<string>("getStringExtra", key);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"ReadAndroidIntentStringExtra({key}) failed: {ex.Message}");
            }
#endif
            return null;
        }
    }
}
