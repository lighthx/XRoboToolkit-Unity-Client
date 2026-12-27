using System;
using System.Collections;
using UnityEngine;
using LitJson;
using Robot;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using XRoboToolkit.CalibrationQa;
using XRoboToolkit.UrdfOverlay;

/// <summary>
/// Display window of a remote H.264 camera stream over TCP.
/// Supports both the legacy head-locked single-window mode (:12345) and
/// independent draggable floating windows with dedicated MediaDecoder instances.
/// </summary>
public class RemoteCameraWindow : MonoBehaviour
{
    public RawImage RemoteCameraImage;
    public CustomButton listenBtn;

    [Header("Floating Window Options")]
    [Tooltip("When true, locks the window to Camera.main every frame (legacy single-camera mode).")]
    public bool FollowHead = true;

    [Tooltip("When true, notifies legacy TcpHandler with StartReceivePcCamera / StopReceivePcCamera.")]
    public bool NotifyLegacyPcCamera = true;

    [Tooltip("When true, this window is managed as an independent floating window rather than toggling listenBtn.")]
    public bool IsFloatingWindow = false;

    [Tooltip("Optional status label updated with port/FPS health info.")]
    public Text StatusLabel;

    [Tooltip("Optional status indicator dot colored by stream state (playing/waiting/stopped).")]
    public Image StatusDotImage;

    [Tooltip("Optional AspectRatioFitter keeping the decoded video strictly aspect-fit without stretch or crop.")]
    public AspectRatioFitter VideoAspectRatioFitter;

    [Tooltip("Optional viewport RectTransform containing the aspect-fit video RawImage.")]
    public RectTransform VideoViewportRect;

    [Tooltip("Optional opaque placeholder shown when waiting or when signal is lost to prevent stale frames.")]
    public GameObject NoSignalOverlay;

    [Tooltip("Optional text label inside NoSignalOverlay.")]
    public Text NoSignalLabel;

    [Tooltip("Optional live calibration QA 5x5 coverage heatmap overlay graphic.")]
    public CalibrationHeatmapGraphic CalibrationHeatmap;

    [Tooltip("Smooth follow interpolation speed for floating window Follow mode.")]
    public float SmoothFollowPositionSpeed = 6f;

    [Tooltip("Smooth follow rotation interpolation speed for floating window Follow mode.")]
    public float SmoothFollowRotationSpeed = 6f;

    private MediaDecoder _decoder;
    private Texture2D _texture;
    public Texture2D Texture => _texture;

    private bool _listening;
    private bool _isPlaying;
    private bool _hasActiveSignal;
    private bool _everReceivedFrame;
    private bool _isLocked;
    private bool _smoothFollowHead;
    private bool _hasFollowOffset;
    private bool _isPointerDragging;
    private Vector3 _followLocalPosition;
    private Quaternion _followLocalRotation = Quaternion.identity;
    private XRGrabInteractable _grabInteractable;
    private int _port;
    private string _streamId;
    private string _windowTitle;
    private Coroutine _listenCoroutine;
    private FrameJointMeta _currentFrameMeta;
    private int _frameMetaVersion;
    private string _videoPeerAddress = string.Empty;
    private int _videoConnectionSerial;
    private readonly CalibrationBundleCache _calibBundles = new CalibrationBundleCache();

    private float _nextDecoderPollRealtime;
    private float _nextHealthRealtime;
    private float _nextServerCheckRealtime;
    private float _lastFrameReceivedRealtime = -1f;
    private int _currentVideoWidth;
    private int _currentVideoHeight;
    private int _decoderPolls;
    private int _textureUpdates;
    private int _hitchFrames;
    private double _decoderPollTotalMs;
    private double _decoderPollMaxMs;
    private float _frameDeltaMaxMs;
    private float _lastMeasuredFps;

    public const float SignalLossTimeoutSeconds = 2.5f;
    private const float HealthIntervalSeconds = 5f;
    private const float ServerLivenessCheckIntervalSeconds = 1.5f;
    private const float HitchThresholdMs = 25f;

    public bool IsListening => _listening;
    public bool IsPlaying => _isPlaying;
    public bool HasActiveSignal => _hasActiveSignal;
    public bool IsLocked => _isLocked;
    public bool SmoothFollowHead => _smoothFollowHead;
    public int Port => _port;
    public string StreamId => _streamId;
    public string WindowTitle => _windowTitle;
    public float LastMeasuredFps => _lastMeasuredFps;
    public float LastFrameReceivedRealtime => _lastFrameReceivedRealtime;
    public int CurrentVideoWidth => _currentVideoWidth;
    public int CurrentVideoHeight => _currentVideoHeight;
    public float CurrentVideoAspectRatio =>
        _currentVideoWidth > 0 && _currentVideoHeight > 0
            ? (float)_currentVideoWidth / _currentVideoHeight
            : 0f;

    /// <summary>SEI metadata bound to the currently displayed video frame (null before the first frame).</summary>
    public FrameJointMeta CurrentFrameMeta => _currentFrameMeta;

    /// <summary>Incremented whenever <see cref="CurrentFrameMeta"/> is replaced by a newly displayed frame.</summary>
    public int FrameMetaVersion => _frameMetaVersion;

    /// <summary>IP of the current TCP video sender (robot or replay machine), for diagnostics.</summary>
    public string VideoPeerAddress => _videoPeerAddress;

    /// <summary>Incremented on every accepted TCP video connection.</summary>
    public int VideoConnectionSerial => _videoConnectionSerial;

    public bool DecoderSupportsFrameMetadata => _decoder != null && _decoder.SupportsFrameMetadata;

    /// <summary>CALIB_BUNDLEs received in-band (SEI Type B), keyed by calib_hash32.</summary>
    public CalibrationBundleCache CalibBundles => _calibBundles;

    public event Action<RemoteCameraWindow> OnWindowClosed;
    public event Action<RemoteCameraWindow, bool> OnLockStateChanged;
    public event Action<RemoteCameraWindow, bool> OnFollowModeChanged;

    private int _resolutionWidth = 2160;
    private int _resolutionHeight = 2160 / 2 * 4 / 3;
    private int _videoFps = 60;
    private int _bitrate = 40 * 1024 * 1024;

    private void Awake()
    {
        if (FollowHead && Camera.main != null)
        {
            transform.position = Camera.main.transform.position;
            transform.rotation = Camera.main.transform.rotation;
        }
    }

    public void ConfigureFloating(string streamId, string title, int port = 0)
    {
        IsFloatingWindow = true;
        FollowHead = false;
        NotifyLegacyPcCamera = false;
        _grabInteractable = GetComponent<XRGrabInteractable>();
        if (port > 0)
        {
            _port = port;
        }
        _streamId = string.IsNullOrWhiteSpace(streamId)
            ? (_port > 0 ? $"cam_{_port}" : $"cam_{GetInstanceID()}")
            : streamId;
        _windowTitle = string.IsNullOrWhiteSpace(title)
            ? (_port > 0 ? MultiCameraPortUtility.GetDefaultTitleForPort(_port) : _streamId)
            : title.Trim();
        _everReceivedFrame = false;
        _lastFrameReceivedRealtime = -1f;
        SetNoSignalVisualState("Waiting", "WAITING");
    }

    /// <summary>
    /// Dynamically adapts the floating video display area to preserve the exact source
    /// aspect ratio (Aspect-Fit inside VideoViewport, 0 stretch, 0 crop, 100% opaque).
    /// </summary>
    public void ApplyVideoAspectRatio(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        _currentVideoWidth = width;
        _currentVideoHeight = height;
        float aspect = (float)width / height;

        if (RemoteCameraImage != null)
        {
            RemoteCameraImage.color = Color.white;
            RemoteCameraImage.uvRect = new Rect(0f, 0f, 1f, 1f);
        }

        if (VideoAspectRatioFitter == null && RemoteCameraImage != null)
        {
            VideoAspectRatioFitter = RemoteCameraImage.GetComponent<AspectRatioFitter>();
        }

        if (VideoAspectRatioFitter != null)
        {
            VideoAspectRatioFitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            VideoAspectRatioFitter.aspectRatio = aspect;
            VideoAspectRatioFitter.SetLayoutHorizontal();
            VideoAspectRatioFitter.SetLayoutVertical();
        }
    }

    /// <summary>
    /// Marks a newly decoded video frame at the given timestamp, updating aspect ratio
    /// and switching from No-Signal placeholder to live opaque video rendering.
    /// </summary>
    public void NotifyFrameReceived(float realtimeNow, int decodedWidth = 0, int decodedHeight = 0)
    {
        _lastFrameReceivedRealtime = realtimeNow;
        _everReceivedFrame = true;

        if (decodedWidth > 0 && decodedHeight > 0 &&
            (decodedWidth != _currentVideoWidth || decodedHeight != _currentVideoHeight))
        {
            ApplyVideoAspectRatio(decodedWidth, decodedHeight);
            CrashProbe.Breadcrumb(
                "remote_video.aspect_changed",
                $"stream={_streamId} port={_port} size={decodedWidth}x{decodedHeight} aspect={CurrentVideoAspectRatio:F4}");
        }

        if (!_hasActiveSignal)
        {
            _hasActiveSignal = true;
            _isPlaying = true;
            if (RemoteCameraImage != null)
            {
                RemoteCameraImage.color = Color.white;
                RemoteCameraImage.uvRect = new Rect(0f, 0f, 1f, 1f);
                RemoteCameraImage.enabled = true;
            }
            if (NoSignalOverlay != null)
            {
                NoSignalOverlay.SetActive(false);
            }
            RefreshStatusLabel("Playing");
            CrashProbe.Breadcrumb(
                "remote_video.playing",
                $"stream={_streamId} port={_port} has_texture={HasBoundTexture()} size={_currentVideoWidth}x{_currentVideoHeight}");
        }
    }

    /// <summary>
    /// Checks whether the stream has exceeded SignalLossTimeoutSeconds without a new frame.
    /// When timed out, hides the stale RawImage and activates the opaque No-Signal overlay.
    /// </summary>
    public bool EvaluateSignalTimeout(float realtimeNow)
    {
        if (!_hasActiveSignal || _lastFrameReceivedRealtime < 0f)
        {
            return false;
        }

        float silentSeconds = realtimeNow - _lastFrameReceivedRealtime;
        if (silentSeconds < SignalLossTimeoutSeconds)
        {
            return false;
        }

        SetNoSignalVisualState("No Signal", "WAITING");
        CrashProbe.Breadcrumb(
            "remote_video.signal_lost",
            $"stream={_streamId} port={_port} silent_sec={silentSeconds:F2}");
        return true;
    }

    public void SetNoSignalVisualState(string headerStatus, string overlayReason)
    {
        _hasActiveSignal = false;
        _isPlaying = false;
        _lastMeasuredFps = 0f;

        if (IsFloatingWindow)
        {
            if (RemoteCameraImage != null)
            {
                RemoteCameraImage.enabled = false;
            }
            if (NoSignalOverlay != null)
            {
                NoSignalOverlay.SetActive(true);
            }
            if (NoSignalLabel != null)
            {
                NoSignalLabel.text = FormatNoSignalOverlayText(_port, overlayReason);
            }
        }

        RefreshStatusLabel(headerStatus);
    }

    public void SetLocked(bool locked)
    {
        if (_isLocked == locked)
        {
            ApplyGrabLockState();
            return;
        }

        _isLocked = locked;
        ApplyGrabLockState();
        CrashProbe.Breadcrumb(
            "floating_window.lock_changed",
            $"stream={_streamId} port={_port} locked={_isLocked}");
        OnLockStateChanged?.Invoke(this, _isLocked);
    }

    public void ToggleLock()
    {
        SetLocked(!_isLocked);
    }

    public void SetSmoothFollow(bool follow)
    {
        if (_smoothFollowHead == follow)
        {
            return;
        }

        _smoothFollowHead = follow;
        if (_smoothFollowHead)
        {
            if (Camera.main != null)
            {
                CaptureFollowOffset(Camera.main.transform.position, Camera.main.transform.rotation);
            }
            else
            {
                CaptureFollowOffset(new Vector3(0f, 1.4f, 0f), Quaternion.identity);
            }
        }
        else
        {
            _hasFollowOffset = false;
        }

        CrashProbe.Breadcrumb(
            "floating_window.follow_changed",
            $"stream={_streamId} port={_port} follow={_smoothFollowHead}");
        OnFollowModeChanged?.Invoke(this, _smoothFollowHead);
    }

    public void ToggleSmoothFollow()
    {
        SetSmoothFollow(!_smoothFollowHead);
    }

    public void CaptureFollowOffset(Vector3 viewerPosition, Quaternion viewerRotation)
    {
        MultiCameraPortUtility.ComputeReferenceAnchor(
            viewerPosition,
            viewerRotation,
            out Vector3 anchorPos,
            out Quaternion anchorRot);
        MultiCameraPortUtility.WorldToAnchorLocal(
            transform.position,
            transform.rotation,
            anchorPos,
            anchorRot,
            out _followLocalPosition,
            out _followLocalRotation);
        _hasFollowOffset = true;
    }

    public void NotifyPointerDragState(bool dragging)
    {
        _isPointerDragging = dragging;
        if (!dragging && _smoothFollowHead && Camera.main != null)
        {
            CaptureFollowOffset(Camera.main.transform.position, Camera.main.transform.rotation);
        }
    }

    public void NotifyGrabEnded()
    {
        if (_smoothFollowHead && Camera.main != null)
        {
            CaptureFollowOffset(Camera.main.transform.position, Camera.main.transform.rotation);
        }
    }

    public void StepSmoothFollow(Vector3 viewerPosition, Quaternion viewerRotation, float deltaTime)
    {
        if (!_smoothFollowHead || deltaTime <= 0f)
        {
            return;
        }

        if (!_hasFollowOffset)
        {
            CaptureFollowOffset(viewerPosition, viewerRotation);
            return;
        }

        MultiCameraPortUtility.ComputeReferenceAnchor(
            viewerPosition,
            viewerRotation,
            out Vector3 anchorPos,
            out Quaternion anchorRot);
        MultiCameraPortUtility.AnchorLocalToWorld(
            _followLocalPosition,
            _followLocalRotation,
            anchorPos,
            anchorRot,
            out Vector3 targetPos,
            out Quaternion targetRot);

        float posT = 1f - Mathf.Exp(-Mathf.Max(0.1f, SmoothFollowPositionSpeed) * deltaTime);
        float rotT = 1f - Mathf.Exp(-Mathf.Max(0.1f, SmoothFollowRotationSpeed) * deltaTime);
        transform.position = Vector3.Lerp(transform.position, targetPos, Mathf.Clamp01(posT));
        transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, Mathf.Clamp01(rotT));
    }

    private void ApplyGrabLockState()
    {
        if (_grabInteractable == null)
        {
            _grabInteractable = GetComponent<XRGrabInteractable>();
        }
        if (_grabInteractable != null)
        {
            _grabInteractable.enabled = !_isLocked;
        }
    }

    public void StartListen(int width, int height, int fps, int bitrate, int port)
    {
        if (_listening)
        {
            return;
        }

        _listening = true;
        _port = port;
        _resolutionWidth = width;
        _resolutionHeight = height;
        _videoFps = fps;
        _bitrate = bitrate;
        if (string.IsNullOrWhiteSpace(_streamId))
        {
            _streamId = $"cam_{port}";
        }
        if (string.IsNullOrWhiteSpace(_windowTitle))
        {
            _windowTitle = MultiCameraPortUtility.GetDefaultTitleForPort(port);
        }
        ResetPerformanceWindow();
        _everReceivedFrame = false;
        _lastFrameReceivedRealtime = -1f;
        ApplyVideoAspectRatio(_resolutionWidth, _resolutionHeight);
        SetNoSignalVisualState("Waiting", "WAITING");

        _listenCoroutine = StartCoroutine(OnStartListen(port));
    }

    public void StopListen()
    {
        if (_listenCoroutine != null)
        {
            StopCoroutine(_listenCoroutine);
            _listenCoroutine = null;
        }

        if (_decoder != null)
        {
            _decoder.Dispose();
            _decoder = null;
        }

        bool wasListening = _listening;
        _listening = false;
        _isPlaying = false;
        _currentFrameMeta = null;
        _frameMetaVersion++;
        _hasActiveSignal = false;
        _lastFrameReceivedRealtime = -1f;
        _lastMeasuredFps = 0f;

        if (_texture != null)
        {
            if (RemoteCameraImage != null)
            {
                RemoteCameraImage.texture = null;
            }
            Destroy(_texture);
            _texture = null;
        }

        if (wasListening && NotifyLegacyPcCamera)
        {
            TcpHandler.SendFunctionValue("StopReceivePcCamera", "");
        }

        SetNoSignalVisualState("Stopped", "STOPPED");
    }

    private void OnDisable()
    {
        bool wasListening = _listening;
        StopListen();
        if (wasListening)
        {
            Debug.Log($"RemoteCameraWindow OnDisable (stream={_streamId}, port={_port})");
        }
    }

    private void OnDestroy()
    {
        StopListen();
    }

    public void OnCloseBtn()
    {
        if (IsFloatingWindow)
        {
            StopListen();
            OnWindowClosed?.Invoke(this);
            Destroy(gameObject);
            return;
        }

        // Legacy single-window mode: notify the owner instead of changing only
        // the visual toggle. The Listen-off callback sends CLOSE_CAMERA, revokes
        // audio, and disconnects the managed control socket before hiding.
        if (listenBtn != null)
        {
            listenBtn.SetOnAndNotify(false);
        }
        gameObject.SetActive(false);
    }

    public IEnumerator OnStartListen(int port)
    {
        Debug.Log($"StartListen stream={_streamId} port={port} floating={IsFloatingWindow}");

        _texture = new Texture2D(_resolutionWidth, _resolutionHeight, TextureFormat.RGB24, false, false);
        if (RemoteCameraImage != null)
        {
            RemoteCameraImage.texture = _texture;
        }
        yield return null;

        if (!_listening || _texture == null)
        {
            _listenCoroutine = null;
            yield break;
        }

        if (Application.platform != RuntimePlatform.Android)
        {
            FillTextureForBench(_texture);
        }

        _decoder = new MediaDecoder();
        _decoder.Initialize((int)_texture.GetNativeTexturePtr(), _resolutionWidth, _resolutionHeight);
        _decoder.StartServer(port, false);
        yield return null;

        if (!_listening)
        {
            _listenCoroutine = null;
            yield break;
        }

        if (NotifyLegacyPcCamera)
        {
            JsonData cameraParam = new JsonData();
            cameraParam["ip"] = Utils.GetLocalIPv4();
            cameraParam["port"] = port;
            cameraParam["width"] = _resolutionWidth;
            cameraParam["height"] = _resolutionHeight;
            cameraParam["fps"] = _videoFps;
            cameraParam["bitrate"] = _bitrate;
            TcpHandler.SendFunctionValue("StartReceivePcCamera", cameraParam.ToJson());
        }

        _listenCoroutine = null;
    }

    private void LateUpdate()
    {
        if (!IsFloatingWindow && FollowHead && Camera.main != null)
        {
            transform.position = Camera.main.transform.position;
            transform.rotation = Camera.main.transform.rotation;
            return;
        }

        if (IsFloatingWindow && _smoothFollowHead && Camera.main != null)
        {
            bool activelyDragged = _isPointerDragging || (_grabInteractable != null && _grabInteractable.isSelected);
            if (!activelyDragged)
            {
                StepSmoothFollow(
                    Camera.main.transform.position,
                    Camera.main.transform.rotation,
                    Time.unscaledDeltaTime);
            }
        }
    }

    /// <summary>
    /// Off-Android (Editor bench mode) the managed receiver does not decode pixels; show a
    /// neutral dark frame so the projected calibration overlay is clearly visible.
    /// </summary>
    private static void FillTextureForBench(Texture2D texture)
    {
        if (texture == null)
        {
            return;
        }
        Color32[] pixels = new Color32[texture.width * texture.height];
        Color32 fill = new Color32(28, 30, 36, 255);
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = fill;
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, false);
    }

    private void CaptureDecoderFrameMetadata()
    {
        if (_decoder == null)
        {
            return;
        }

        if (_decoder.RefreshConnectionInfo())
        {
            _videoConnectionSerial = _decoder.ConnectionSerial;
            _videoPeerAddress = _decoder.PeerAddress;
            CrashProbe.Breadcrumb(
                "remote_video.connected",
                $"stream={_streamId} port={_port} peer={_videoPeerAddress} serial={_videoConnectionSerial} sei_decoder={_decoder.SupportsFrameMetadata}");
        }

        // Install in-band CALIB_BUNDLEs (SEI Type B) before binding the frame that may reference them.
        while (_decoder.TryDequeueCalibBundle(out uint calibHash, out string calibJson))
        {
            bool installed = _calibBundles.Install(calibHash, calibJson);
            CrashProbe.Breadcrumb(
                "urdf_overlay.calib_bundle",
                $"stream={_streamId} port={_port} hash=0x{calibHash:x8} bytes={calibJson.Length} installed={installed} err={_calibBundles.LastError}");
            LogWindow.Info(installed
                ? $"[UrdfOverlay] :{_port} CALIB_BUNDLE 0x{calibHash:x8} installed ({calibJson.Length} bytes)"
                : $"[UrdfOverlay] :{_port} CALIB_BUNDLE 0x{calibHash:x8} rejected: {_calibBundles.LastError}");
        }

        FrameJointMeta meta = _decoder.CurrentFrameMeta;
        if (!ReferenceEquals(meta, _currentFrameMeta))
        {
            _currentFrameMeta = meta;
            _frameMetaVersion++;
        }
    }

    private void Update()
    {
        if (_texture == null || _decoder == null || !_decoder.CanPoll)
        {
            return;
        }

        float now = Time.realtimeSinceStartup;
        float frameDeltaMs = Time.unscaledDeltaTime * 1000f;
        _frameDeltaMaxMs = Mathf.Max(_frameDeltaMaxMs, frameDeltaMs);
        if (frameDeltaMs >= HitchThresholdMs)
        {
            _hitchFrames++;
        }

        // JNI polling at the headset display refresh rate adds main-thread work
        // without producing more video frames. Poll at twice the negotiated video
        // rate (bounded to 30-60 Hz) and upload only when the decoder has a new frame.
        float pollRate = Mathf.Clamp(Mathf.Max(1, _videoFps) * 2f, 30f, 60f);
        if (now >= _nextDecoderPollRealtime)
        {
            _nextDecoderPollRealtime = now + 1f / pollRate;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            bool hasFrame = _decoder.IsUpdateFrame();
            if (hasFrame)
            {
                _decoder.UpdateTexture();
                GL.InvalidateState();
                CaptureDecoderFrameMetadata();
                _textureUpdates++;
                int decodedW = 0;
                int decodedH = 0;
                if (!_decoder.TryGetDecodedFrameSize(out decodedW, out decodedH) || decodedW <= 0 || decodedH <= 0)
                {
                    decodedW = _texture != null ? _texture.width : _resolutionWidth;
                    decodedH = _texture != null ? _texture.height : _resolutionHeight;
                }
                NotifyFrameReceived(now, decodedW, decodedH);
            }
            double elapsedMs =
                (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 /
                System.Diagnostics.Stopwatch.Frequency;
            _decoderPolls++;
            _decoderPollTotalMs += elapsedMs;
            _decoderPollMaxMs = System.Math.Max(_decoderPollMaxMs, elapsedMs);
        }

        // Clear stale frames promptly if no new decoded frame arrives within SignalLossTimeoutSeconds.
        EvaluateSignalTimeout(now);

        // com.picovr.robotassistantlib.MediaDecoder's TCP ServerSocket is single-shot:
        // once a sender disconnects, its tcpThread exits and closes the ServerSocket.
        // Immediately clear any stale frame and automatically restart the TCP listener
        // so subsequent senders can reconnect.
        if (_listening && now >= _nextServerCheckRealtime)
        {
            _nextServerCheckRealtime = now + ServerLivenessCheckIntervalSeconds;
            CaptureDecoderFrameMetadata();
            if (!_decoder.IsServerThreadAlive())
            {
                if (_hasActiveSignal)
                {
                    SetNoSignalVisualState("No Signal", "WAITING");
                    CrashProbe.Breadcrumb(
                        "remote_video.disconnected",
                        $"stream={_streamId} port={_port}");
                }
                _decoder.StartServer(_port, false);
                CrashProbe.Breadcrumb(
                    "remote_video.server_restarted",
                    $"stream={_streamId} port={_port}");
            }
        }

        if (now >= _nextHealthRealtime)
        {
            float windowSeconds = HealthIntervalSeconds;
            _lastMeasuredFps = _textureUpdates / windowSeconds;
            bool playingNow = _hasActiveSignal && _textureUpdates > 0;
            _isPlaying = playingNow;
            double averagePollMs = _decoderPolls > 0
                ? _decoderPollTotalMs / _decoderPolls
                : 0.0;
            CrashProbe.Breadcrumb(
                "remote_video.health",
                $"stream={_streamId} port={_port} state={(playingNow ? "playing" : (_everReceivedFrame ? "no_signal" : "waiting"))} " +
                $"has_texture={HasBoundTexture()} configured={_resolutionWidth}x{_resolutionHeight}@{_videoFps} " +
                $"decoded={_currentVideoWidth}x{_currentVideoHeight} bitrate={_bitrate} texture_fps={_lastMeasuredFps:F1} " +
                $"polls={_decoderPolls} poll_avg_ms={averagePollMs:F3} " +
                $"poll_max_ms={_decoderPollMaxMs:F3} hitch_frames={_hitchFrames} " +
                $"frame_max_ms={_frameDeltaMaxMs:F1}");
            if (playingNow)
            {
                RefreshStatusLabel($"{_lastMeasuredFps:F1} fps");
            }
            else if (!_hasActiveSignal)
            {
                RefreshStatusLabel(_everReceivedFrame ? "No Signal" : "Waiting");
            }
            ResetPerformanceWindow();
        }
    }

    private bool HasBoundTexture()
    {
        return _texture != null && RemoteCameraImage != null && RemoteCameraImage.texture == _texture;
    }

    public static string FormatNoSignalOverlayText(int port, string reason)
    {
        string trimmedReason = string.IsNullOrWhiteSpace(reason) ? "WAITING" : reason.Trim().ToUpperInvariant();
        return port > 0
            ? $"NO SIGNAL\n{trimmedReason} :{port}"
            : $"NO SIGNAL\n{trimmedReason}";
    }

    public static string FormatStatusText(string windowTitle, int port, string status)
    {
        string trimmedStatus = string.IsNullOrWhiteSpace(status) ? "Waiting" : status.Trim();
        bool isWaiting = string.Equals(trimmedStatus, "Waiting", StringComparison.OrdinalIgnoreCase);
        bool isNoSignal = string.Equals(trimmedStatus, "No Signal", StringComparison.OrdinalIgnoreCase);
        bool isStopped = string.Equals(trimmedStatus, "Stopped", StringComparison.OrdinalIgnoreCase);
        if (isWaiting || isNoSignal || isStopped)
        {
            return port > 0 ? $"{trimmedStatus} :{port}" : trimmedStatus;
        }

        return trimmedStatus;
    }

    public void RefreshStatusLabel(string status)
    {
        string trimmedStatus = string.IsNullOrWhiteSpace(status) ? "Waiting" : status.Trim();
        bool isWaiting = string.Equals(trimmedStatus, "Waiting", StringComparison.OrdinalIgnoreCase);
        bool isNoSignal = string.Equals(trimmedStatus, "No Signal", StringComparison.OrdinalIgnoreCase);
        bool isStopped = string.Equals(trimmedStatus, "Stopped", StringComparison.OrdinalIgnoreCase);
        bool isPlayingStatus = !isWaiting && !isNoSignal && !isStopped;

        if (StatusLabel != null)
        {
            StatusLabel.text = FormatStatusText(_windowTitle, _port, trimmedStatus);
            StatusLabel.color = isPlayingStatus
                ? SpatialUiStyle.StatusPlayingTextColor
                : SpatialUiStyle.StatusWaitingTextColor;
        }

        if (StatusDotImage != null)
        {
            if (isPlayingStatus)
            {
                StatusDotImage.color = SpatialUiStyle.StatusPlayingDotColor;
            }
            else if (isNoSignal)
            {
                StatusDotImage.color = SpatialUiStyle.StatusNoSignalDotColor;
            }
            else if (isStopped)
            {
                StatusDotImage.color = SpatialUiStyle.StatusStoppedDotColor;
            }
            else
            {
                StatusDotImage.color = SpatialUiStyle.StatusWaitingDotColor;
            }
        }
    }

    private void ResetPerformanceWindow()
    {
        float now = Time.realtimeSinceStartup;
        _nextDecoderPollRealtime = now;
        _nextHealthRealtime = now + HealthIntervalSeconds;
        _nextServerCheckRealtime = now + ServerLivenessCheckIntervalSeconds;
        _decoderPolls = 0;
        _textureUpdates = 0;
        _hitchFrames = 0;
        _decoderPollTotalMs = 0.0;
        _decoderPollMaxMs = 0.0;
        _frameDeltaMaxMs = 0f;
    }
}
