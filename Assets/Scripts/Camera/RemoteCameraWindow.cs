using System;
using System.Collections;
using UnityEngine;
using LitJson;
using Robot;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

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

    [Tooltip("Smooth follow interpolation speed for floating window Follow mode.")]
    public float SmoothFollowPositionSpeed = 6f;

    [Tooltip("Smooth follow rotation interpolation speed for floating window Follow mode.")]
    public float SmoothFollowRotationSpeed = 6f;

    private MediaDecoder _decoder;
    private Texture2D _texture;
    public Texture2D Texture => _texture;

    private bool _listening;
    private bool _isPlaying;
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

    private float _nextDecoderPollRealtime;
    private float _nextHealthRealtime;
    private float _nextServerCheckRealtime;
    private int _decoderPolls;
    private int _textureUpdates;
    private int _hitchFrames;
    private double _decoderPollTotalMs;
    private double _decoderPollMaxMs;
    private float _frameDeltaMaxMs;
    private float _lastMeasuredFps;

    private const float HealthIntervalSeconds = 5f;
    private const float ServerLivenessCheckIntervalSeconds = 1.5f;
    private const float HitchThresholdMs = 25f;

    public bool IsListening => _listening;
    public bool IsPlaying => _isPlaying;
    public bool IsLocked => _isLocked;
    public bool SmoothFollowHead => _smoothFollowHead;
    public int Port => _port;
    public string StreamId => _streamId;
    public string WindowTitle => _windowTitle;
    public float LastMeasuredFps => _lastMeasuredFps;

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
        RefreshStatusLabel("Waiting");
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
        RefreshStatusLabel("Waiting");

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

        RefreshStatusLabel("Stopped");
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

    private void Update()
    {
        if (_texture == null || _decoder == null || Application.platform != RuntimePlatform.Android)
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
                _textureUpdates++;
                if (!_isPlaying)
                {
                    _isPlaying = true;
                    RefreshStatusLabel("Playing");
                    CrashProbe.Breadcrumb(
                        "remote_video.playing",
                        $"stream={_streamId} port={_port} has_texture={HasBoundTexture()}");
                }
            }
            double elapsedMs =
                (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 /
                System.Diagnostics.Stopwatch.Frequency;
            _decoderPolls++;
            _decoderPollTotalMs += elapsedMs;
            _decoderPollMaxMs = System.Math.Max(_decoderPollMaxMs, elapsedMs);
        }

        // com.picovr.robotassistantlib.MediaDecoder's TCP ServerSocket is single-shot:
        // once a sender disconnects, its tcpThread exits and closes the ServerSocket.
        // Automatically restart the TCP listener so subsequent senders can reconnect.
        if (_listening && now >= _nextServerCheckRealtime)
        {
            _nextServerCheckRealtime = now + ServerLivenessCheckIntervalSeconds;
            if (!_decoder.IsServerThreadAlive())
            {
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
            bool playingNow = _textureUpdates > 0;
            _isPlaying = playingNow;
            double averagePollMs = _decoderPolls > 0
                ? _decoderPollTotalMs / _decoderPolls
                : 0.0;
            CrashProbe.Breadcrumb(
                "remote_video.health",
                $"stream={_streamId} port={_port} state={(playingNow ? "playing" : "waiting")} " +
                $"has_texture={HasBoundTexture()} configured={_resolutionWidth}x{_resolutionHeight}@{_videoFps} " +
                $"bitrate={_bitrate} texture_fps={_lastMeasuredFps:F1} " +
                $"polls={_decoderPolls} poll_avg_ms={averagePollMs:F3} " +
                $"poll_max_ms={_decoderPollMaxMs:F3} hitch_frames={_hitchFrames} " +
                $"frame_max_ms={_frameDeltaMaxMs:F1}");
            RefreshStatusLabel(
                playingNow
                    ? $"{_lastMeasuredFps:F1} fps"
                    : "Waiting");
            ResetPerformanceWindow();
        }
    }

    private bool HasBoundTexture()
    {
        return _texture != null && RemoteCameraImage != null && RemoteCameraImage.texture == _texture;
    }

    public static string FormatStatusText(string windowTitle, int port, string status)
    {
        string trimmedStatus = string.IsNullOrWhiteSpace(status) ? "Waiting" : status.Trim();
        bool isWaiting = string.Equals(trimmedStatus, "Waiting", StringComparison.OrdinalIgnoreCase);
        bool isStopped = string.Equals(trimmedStatus, "Stopped", StringComparison.OrdinalIgnoreCase);
        if (isWaiting || isStopped)
        {
            return port > 0 ? $"{trimmedStatus} :{port}" : trimmedStatus;
        }

        return trimmedStatus;
    }

    public void RefreshStatusLabel(string status)
    {
        string trimmedStatus = string.IsNullOrWhiteSpace(status) ? "Waiting" : status.Trim();
        bool isWaiting = string.Equals(trimmedStatus, "Waiting", StringComparison.OrdinalIgnoreCase);
        bool isStopped = string.Equals(trimmedStatus, "Stopped", StringComparison.OrdinalIgnoreCase);
        bool isPlayingStatus = !isWaiting && !isStopped;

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
