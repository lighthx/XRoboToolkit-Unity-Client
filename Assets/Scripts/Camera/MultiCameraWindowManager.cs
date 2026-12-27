using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using com.picoxr.tobframwork.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.UI;
using XRoboToolkit.CalibrationQa;

/// <summary>
/// Manages multiple independent, draggable 3D floating camera windows.
/// Each window owns its own MediaDecoder instance and TCP listening port
/// (e.g. 12345, 12346, 12347) using the standard [4-byte big-endian length +
/// H.264 payload] framing.
/// </summary>
public sealed class MultiCameraWindowManager : MonoBehaviour
{
    public const string AutoOpenIntentExtraKey = "multi_cam_ports";
    public const string AutoOpenConfigFileName = "multi_cam_ports.txt";
    public const string AutoOpenDefaultPreferenceKey = "MultiCamera.AutoOpenDefaultPorts";
    private const float LauncherCanvasScale = 0.0008f;
    private const float LauncherDistanceMeters = 1.28f;
    private const float LauncherVerticalOffsetMeters = -0.34f;
    private const float StartupPoseSettleSeconds = 0.6f;

    private readonly Dictionary<int, RemoteCameraWindow> _windowsByPort =
        new Dictionary<int, RemoteCameraWindow>();
    private readonly List<int> _windowOrder = new List<int>();
    private readonly List<RemoteCameraWindow> _openWindowsCache = new List<RemoteCameraWindow>();
    private CalibrationLiveQaManager _liveQaManager;

    private SetLERE _legacyStereoRenderer;
    private RemoteVideoProjectionRenderer _legacyProjectionRenderer;
    private GameObject _legacyWindowObject;
    private bool _suspendedLegacyStereo;

    private Transform _floatingRoot;
    private GameObject _launcherBarRoot;
    private Text _launcherStatusText;
    private bool _userMovedAnyWindow;
    private Coroutine _startupRecenterCoroutine;
    private Vector3 _referenceAnchorPosition;
    private Quaternion _referenceAnchorRotation = Quaternion.identity;
    private bool _hasReferenceAnchor;

    public int ActiveWindowCount => _windowsByPort.Count;
    public IReadOnlyCollection<int> ActivePorts => _windowsByPort.Keys;
    public GameObject LauncherBarRoot => _launcherBarRoot;
    public Transform FloatingRoot => EnsureFloatingRoot();
    public CalibrationLiveQaManager LiveQaManager => _liveQaManager;

    public bool TryGetWindow(int port, out RemoteCameraWindow window)
    {
        return _windowsByPort.TryGetValue(port, out window);
    }

    public IReadOnlyList<RemoteCameraWindow> GetOpenWindows()
    {
        _openWindowsCache.Clear();
        for (int i = 0; i < _windowOrder.Count; i++)
        {
            if (_windowsByPort.TryGetValue(_windowOrder[i], out RemoteCameraWindow w) && w != null)
            {
                _openWindowsCache.Add(w);
            }
        }
        return _openWindowsCache;
    }

    public event Action<int> OnActiveWindowCountChanged;

    public void BindLegacyComponents(
        SetLERE stereoRenderer,
        RemoteVideoProjectionRenderer projectionRenderer,
        GameObject legacyWindowObject)
    {
        _legacyStereoRenderer = stereoRenderer;
        _legacyProjectionRenderer = projectionRenderer;
        _legacyWindowObject = legacyWindowObject;
    }

    private void Start()
    {
        EnsureRayInteractorsCanGrab();
        EnsureFloatingRoot();
        CaptureReferenceAnchorFromCurrentViewer();
        EnsureLiveQaManager();
        EnsureLauncherBar();
        TryAutoOpenFromLaunchArgs();
        if (_startupRecenterCoroutine != null)
        {
            StopCoroutine(_startupRecenterCoroutine);
        }
        _startupRecenterCoroutine = StartCoroutine(RecenterAfterHeadsetPoseSettles());
    }

    private void EnsureLiveQaManager()
    {
        if (_liveQaManager == null)
        {
            _liveQaManager = GetComponent<CalibrationLiveQaManager>();
            if (_liveQaManager == null)
            {
                _liveQaManager = gameObject.AddComponent<CalibrationLiveQaManager>();
            }
        }
        _liveQaManager.Bind(this, GetComponent<UICameraCtrl>());
    }

    public void SetReferenceAnchor(Vector3 viewerPosition, Quaternion viewerRotation)
    {
        MultiCameraPortUtility.ComputeReferenceAnchor(
            viewerPosition,
            viewerRotation,
            out _referenceAnchorPosition,
            out _referenceAnchorRotation);
        _hasReferenceAnchor = true;
    }

    private void CaptureReferenceAnchorFromCurrentViewer()
    {
        GetViewerPose(out Vector3 viewerPos, out Quaternion viewerRot);
        SetReferenceAnchor(viewerPos, viewerRot);
    }

    private void EnsureReferenceAnchor()
    {
        if (!_hasReferenceAnchor)
        {
            CaptureReferenceAnchorFromCurrentViewer();
        }
    }

    public void SaveWindowLayout(RemoteCameraWindow window)
    {
        if (window == null || window.Port < MultiCameraPortUtility.MinPort)
        {
            return;
        }

        EnsureReferenceAnchor();
        MultiCameraPortUtility.WorldToAnchorLocal(
            window.transform.position,
            window.transform.rotation,
            _referenceAnchorPosition,
            _referenceAnchorRotation,
            out Vector3 localPos,
            out Quaternion localRot);
        MultiCameraLayoutStore.SaveLayout(
            window.Port,
            localPos,
            localRot,
            window.transform.localScale.x);
    }

    public bool TryApplySavedLayout(RemoteCameraWindow window)
    {
        if (window == null || !MultiCameraLayoutStore.LoadLayout(window.Port, out MultiCameraWindowLayout layout))
        {
            return false;
        }

        EnsureReferenceAnchor();
        MultiCameraPortUtility.AnchorLocalToWorld(
            layout.LocalPosition,
            layout.LocalRotation,
            _referenceAnchorPosition,
            _referenceAnchorRotation,
            out Vector3 worldPos,
            out Quaternion worldRot);
        window.transform.position = worldPos;
        window.transform.rotation = worldRot;
        window.transform.localScale = Vector3.one * layout.Scale;
        return true;
    }

    /// <summary>
    /// Ensures all scene XRRayInteractors (controllers & hands) can raycast the UI layer
    /// and have Select input bound so XRGrabInteractable works with Grip / Hand Pinch.
    /// In the shipped XR Origin prefab, controller/hand Ray Interactors only bound UI Press
    /// and left Select unbound (null InputActionReference).
    /// </summary>
    private static void EnsureRayInteractorsCanGrab()
    {
        int uiLayer = LayerMask.NameToLayer("UI");
        if (uiLayer < 0)
        {
            uiLayer = 5;
        }
        int uiBit = 1 << uiLayer;

        XRRayInteractor[] interactors = FindObjectsOfType<XRRayInteractor>(true);
        int boundCount = 0;
        for (int i = 0; i < interactors.Length; i++)
        {
            XRRayInteractor interactor = interactors[i];
            if (interactor == null)
            {
                continue;
            }

            if ((interactor.raycastMask.value & uiBit) == 0)
            {
                interactor.raycastMask = interactor.raycastMask.value | uiBit;
            }

            XRInputButtonReader selectInput = interactor.selectInput;
            if (selectInput == null ||
                selectInput.inputSourceMode != XRInputButtonReader.InputSourceMode.InputActionReference ||
                selectInput.inputActionReferencePerformed != null)
            {
                continue;
            }

            InputActionReference uiPressRef = interactor.uiPressInput?.inputActionReferencePerformed;
            InputActionMap actionMap = uiPressRef != null && uiPressRef.action != null
                ? uiPressRef.action.actionMap
                : null;
            if (actionMap == null)
            {
                continue;
            }

            InputAction selectAction = actionMap.FindAction("Select");
            InputAction selectValueAction = actionMap.FindAction("Select Value");
            if (selectAction != null)
            {
                EnsurePicoGripBinding(actionMap.name, selectAction, isValue: false);
                selectAction.Enable();
                selectInput.inputActionReferencePerformed = InputActionReference.Create(selectAction);
                if (selectValueAction != null)
                {
                    EnsurePicoGripBinding(actionMap.name, selectValueAction, isValue: true);
                    selectValueAction.Enable();
                    selectInput.inputActionReferenceValue = InputActionReference.Create(selectValueAction);
                }
                boundCount++;
            }
        }

        if (boundCount > 0)
        {
            CrashProbe.Breadcrumb(
                "multi_camera.interactor_select_bound",
                $"interactors={interactors.Length} bound={boundCount}");
        }
    }

    private static void EnsurePicoGripBinding(string actionMapName, InputAction action, bool isValue)
    {
        if (action == null || string.IsNullOrEmpty(actionMapName))
        {
            return;
        }

        string handTag;
        if (actionMapName.IndexOf("RightHand", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            handTag = "{RightHand}";
        }
        else if (actionMapName.IndexOf("LeftHand", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            handTag = "{LeftHand}";
        }
        else
        {
            return;
        }

        string expectedPath = isValue
            ? $"<PXR_Controller>{handTag}/grip"
            : $"<PXR_Controller>{handTag}/gripPressed";

        var bindings = action.bindings;
        for (int i = 0; i < bindings.Count; i++)
        {
            if (string.Equals(bindings[i].path, expectedPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        bool wasEnabled = action.enabled;
        if (wasEnabled)
        {
            action.Disable();
        }
        action.AddBinding(expectedPath);
        if (wasEnabled)
        {
            action.Enable();
        }
    }

    private Transform EnsureFloatingRoot()
    {
        if (_floatingRoot == null)
        {
            // Keep all floating windows and the launcher bar at world root with
            // unit scale so they never inherit UICameraCtrl/UIOperate's 0.003 UI scale.
            GameObject rootObj = new GameObject("MultiCameraFloatingRoot");
            rootObj.transform.SetParent(null, false);
            rootObj.transform.position = Vector3.zero;
            rootObj.transform.rotation = Quaternion.identity;
            rootObj.transform.localScale = Vector3.one;
            _floatingRoot = rootObj.transform;
        }
        return _floatingRoot;
    }

    public static bool IsAutoOpenDefaultEnabled()
    {
        return PlayerPrefs.GetInt(AutoOpenDefaultPreferenceKey, 1) != 0;
    }

    public static void SetAutoOpenDefaultEnabled(bool enabled)
    {
        PlayerPrefs.SetInt(AutoOpenDefaultPreferenceKey, enabled ? 1 : 0);
        PlayerPrefs.Save();
    }

    public RemoteCameraWindow OpenWindow(MultiCameraStreamConfig config)
    {
        if (config == null)
        {
            throw new ArgumentNullException(nameof(config));
        }

        if (config.Port < MultiCameraPortUtility.MinPort ||
            config.Port > MultiCameraPortUtility.MaxPort)
        {
            LogWindow.Warn($"Ignoring floating camera request with invalid port: {config.Port}");
            return null;
        }

        if (_windowsByPort.TryGetValue(config.Port, out RemoteCameraWindow existing) &&
            existing != null)
        {
            RecenterWindow(existing);
            LogWindow.Info($"Floating camera window on port {config.Port} is already open.");
            return existing;
        }

        if (_windowsByPort.Count >= MultiCameraPortUtility.MaxConcurrentWindows)
        {
            string msg =
                $"Maximum {MultiCameraPortUtility.MaxConcurrentWindows} concurrent camera windows reached.";
            LogWindow.Warn(msg);
            Toast.Show(msg);
            return null;
        }

        // If the legacy head-locked window is currently active on the same port
        // (typically 12345), deactivate it cleanly before binding the floating
        // window to avoid a port conflict.
        if (_legacyWindowObject != null && _legacyWindowObject.activeSelf)
        {
            RemoteCameraWindow legacyWindow = _legacyWindowObject.GetComponent<RemoteCameraWindow>();
            if (legacyWindow != null && legacyWindow.IsListening && legacyWindow.Port == config.Port)
            {
                legacyWindow.StopListen();
                _legacyWindowObject.SetActive(false);
            }
        }

        SuspendLegacyFullScreenRenderersIfNeeded();

        EnsureReferenceAnchor();
        int slotIndex = MultiCameraPortUtility.ResolveSlotIndex(config.Port, _windowOrder.Count);
        int totalSlots = Mathf.Max(slotIndex + 1, Mathf.Max(_windowOrder.Count + 1, 3));
        MultiCameraPortUtility.ComputeSpawnPose(
            slotIndex,
            totalSlots,
            _referenceAnchorPosition,
            _referenceAnchorRotation,
            out Vector3 spawnPos,
            out Quaternion spawnRot);

        float initialScale = 1f;
        if (MultiCameraLayoutStore.LoadLayout(config.Port, out MultiCameraWindowLayout savedLayout))
        {
            MultiCameraPortUtility.AnchorLocalToWorld(
                savedLayout.LocalPosition,
                savedLayout.LocalRotation,
                _referenceAnchorPosition,
                _referenceAnchorRotation,
                out spawnPos,
                out spawnRot);
            initialScale = savedLayout.Scale;
        }

        RemoteCameraWindow window = FloatingCameraWindowFactory.Create(
            config,
            spawnPos,
            spawnRot,
            RecenterWindow,
            EnsureFloatingRoot(),
            HandleWindowLayoutChanged);
        window.transform.localScale = Vector3.one * initialScale;
        window.OnWindowClosed += HandleWindowClosed;
        XRGrabInteractable grab = window.GetComponent<XRGrabInteractable>();
        if (grab != null)
        {
            grab.selectEntered.AddListener(args =>
            {
                HandleAnyWindowGrabbed(args);
                CrashProbe.Breadcrumb(
                    "floating_window.grab_enter",
                    $"stream={window.StreamId} port={window.Port} playing={window.IsPlaying}");
            });
            grab.selectExited.AddListener(_ =>
            {
                window.NotifyGrabEnded();
                SaveWindowLayout(window);
                CrashProbe.Breadcrumb(
                    "floating_window.grab_exit",
                    $"stream={window.StreamId} port={window.Port} playing={window.IsPlaying}");
            });
        }
        FloatingWindowPointerDragger[] draggers = window.GetComponentsInChildren<FloatingWindowPointerDragger>(true);
        for (int i = 0; i < draggers.Length; i++)
        {
            draggers[i].OnDragStarted += MarkUserMovedWindow;
            draggers[i].OnDragEnded += () => SaveWindowLayout(window);
        }

        _windowsByPort[config.Port] = window;
        _windowOrder.Add(config.Port);

        window.StartListen(
            config.Width,
            config.Height,
            config.Fps,
            config.Bitrate,
            config.Port);

        CrashProbe.Breadcrumb(
            "multi_camera.open",
            $"port={config.Port} size={config.Width}x{config.Height}@{config.Fps} active={_windowsByPort.Count}");
        LogWindow.Info(
            $"Opened draggable floating camera window on TCP :{config.Port} ({config.Width}x{config.Height}@{config.Fps}).");

        UpdateLauncherStatus();
        _liveQaManager?.NotifyWindowOpened(window);
        OnActiveWindowCountChanged?.Invoke(_windowsByPort.Count);
        return window;
    }

    public RemoteCameraWindow OpenWindowOnPort(int port, string title = null)
    {
        GetDefaultStreamParameters(out int width, out int height, out int fps, out int bitrate);
        MultiCameraStreamConfig config = MultiCameraStreamConfig.CreateDefault(
            port,
            title,
            width,
            height,
            fps,
            bitrate);
        return OpenWindow(config);
    }

    public RemoteCameraWindow OpenNextAvailablePort()
    {
        int nextPort = MultiCameraPortUtility.AllocateNextPort(_windowsByPort.Keys);
        return OpenWindowOnPort(nextPort);
    }

    public void OpenConfiguredPorts(string portsCsv = null)
    {
        List<int> ports = string.IsNullOrWhiteSpace(portsCsv)
            ? MultiCameraPortUtility.LoadSavedPorts()
            : MultiCameraPortUtility.ParsePorts(portsCsv);

        if (ports.Count == 0)
        {
            ports = MultiCameraPortUtility.ParsePorts(MultiCameraPortUtility.DefaultPortsCsv);
        }

        GetDefaultStreamParameters(out int width, out int height, out int fps, out int bitrate);
        EnsureReferenceAnchor();

        for (int i = 0; i < ports.Count; i++)
        {
            int port = ports[i];
            if (_windowsByPort.ContainsKey(port))
            {
                continue;
            }
            if (_windowsByPort.Count >= MultiCameraPortUtility.MaxConcurrentWindows)
            {
                break;
            }

            MultiCameraStreamConfig config = MultiCameraStreamConfig.CreateDefault(
                port,
                MultiCameraPortUtility.GetDefaultTitleForPort(port),
                width,
                height,
                fps,
                bitrate);
            RemoteCameraWindow window = OpenWindow(config);
            if (window != null && !MultiCameraLayoutStore.HasSavedLayout(port))
            {
                int slotIndex = MultiCameraPortUtility.ResolveSlotIndex(port, i);
                int totalSlots = Mathf.Max(slotIndex + 1, Mathf.Max(ports.Count, 3));
                MultiCameraPortUtility.ComputeSpawnPose(
                    slotIndex,
                    totalSlots,
                    _referenceAnchorPosition,
                    _referenceAnchorRotation,
                    out Vector3 pos,
                    out Quaternion rot);
                window.transform.position = pos;
                window.transform.rotation = rot;
            }
        }
    }

    public bool CloseWindow(int port)
    {
        if (!_windowsByPort.TryGetValue(port, out RemoteCameraWindow window))
        {
            return false;
        }

        _windowsByPort.Remove(port);
        _windowOrder.Remove(port);

        if (window != null)
        {
            window.OnWindowClosed -= HandleWindowClosed;
            window.StopListen();
            SafeDestroy(window.gameObject);
        }

        RestoreLegacyRenderersIfNoFloatingWindows();
        UpdateLauncherStatus();
        OnActiveWindowCountChanged?.Invoke(_windowsByPort.Count);
        CrashProbe.Breadcrumb("multi_camera.close", $"port={port} active={_windowsByPort.Count}");
        return true;
    }

    public void CloseAllWindows()
    {
        List<int> ports = new List<int>(_windowOrder);
        for (int i = 0; i < ports.Count; i++)
        {
            CloseWindow(ports[i]);
        }
    }

    public void RecenterWindow(RemoteCameraWindow window)
    {
        if (window == null)
        {
            return;
        }

        MultiCameraLayoutStore.ClearLayout(window.Port);
        window.SetSmoothFollow(false);

        int fallbackSlot = _windowOrder.IndexOf(window.Port);
        if (fallbackSlot < 0)
        {
            fallbackSlot = 0;
        }
        int slot = MultiCameraPortUtility.ResolveSlotIndex(window.Port, fallbackSlot);
        int totalSlots = Mathf.Max(slot + 1, Mathf.Max(_windowOrder.Count, 3));

        GetViewerPose(out Vector3 viewerPos, out Quaternion viewerRot);
        MultiCameraPortUtility.ComputeSpawnPose(
            slot,
            totalSlots,
            viewerPos,
            viewerRot,
            out Vector3 pos,
            out Quaternion rot);
        window.transform.position = pos;
        window.transform.rotation = rot;
        window.transform.localScale = Vector3.one;
    }

    public void ResetAllWindows()
    {
        List<int> portsToClear = new List<int>(_windowOrder);
        portsToClear.Add(MultiCameraPortUtility.LeftCameraPort);
        portsToClear.Add(MultiCameraPortUtility.HeadCameraPort);
        portsToClear.Add(MultiCameraPortUtility.RightCameraPort);
        MultiCameraLayoutStore.ClearLayouts(portsToClear);

        CaptureReferenceAnchorFromCurrentViewer();
        for (int i = 0; i < _windowOrder.Count; i++)
        {
            int port = _windowOrder[i];
            if (_windowsByPort.TryGetValue(port, out RemoteCameraWindow window) && window != null)
            {
                window.SetSmoothFollow(false);
            }
        }

        RecenterAllWindows();
        CrashProbe.Breadcrumb("multi_camera.reset_all", $"active={_windowsByPort.Count}");
    }

    public void RecenterAllWindows()
    {
        GetViewerPose(out Vector3 viewerPos, out Quaternion viewerRot);
        SetReferenceAnchor(viewerPos, viewerRot);
        int maxSlot = 0;
        for (int i = 0; i < _windowOrder.Count; i++)
        {
            int slot = MultiCameraPortUtility.ResolveSlotIndex(_windowOrder[i], i);
            if (slot > maxSlot)
            {
                maxSlot = slot;
            }
        }
        int count = Mathf.Max(maxSlot + 1, Mathf.Max(_windowOrder.Count, 3));
        for (int i = 0; i < _windowOrder.Count; i++)
        {
            int port = _windowOrder[i];
            if (_windowsByPort.TryGetValue(port, out RemoteCameraWindow window) && window != null)
            {
                int slot = MultiCameraPortUtility.ResolveSlotIndex(port, i);
                MultiCameraPortUtility.ComputeSpawnPose(
                    slot,
                    count,
                    _referenceAnchorPosition,
                    _referenceAnchorRotation,
                    out Vector3 pos,
                    out Quaternion rot);
                window.transform.position = pos;
                window.transform.rotation = rot;
                window.transform.localScale = Vector3.one;
            }
        }

        PositionLauncherBar(_referenceAnchorPosition, _referenceAnchorRotation);
        _liveQaManager?.RecenterOverviewPanel(_referenceAnchorPosition, _referenceAnchorRotation);
    }

    private void ReapplyInitialLayoutAfterSettle()
    {
        CaptureReferenceAnchorFromCurrentViewer();
        int maxSlot = 0;
        for (int i = 0; i < _windowOrder.Count; i++)
        {
            int slot = MultiCameraPortUtility.ResolveSlotIndex(_windowOrder[i], i);
            if (slot > maxSlot)
            {
                maxSlot = slot;
            }
        }
        int count = Mathf.Max(maxSlot + 1, Mathf.Max(_windowOrder.Count, 3));
        for (int i = 0; i < _windowOrder.Count; i++)
        {
            int port = _windowOrder[i];
            if (_windowsByPort.TryGetValue(port, out RemoteCameraWindow window) && window != null)
            {
                if (TryApplySavedLayout(window))
                {
                    continue;
                }

                int slot = MultiCameraPortUtility.ResolveSlotIndex(port, i);
                MultiCameraPortUtility.ComputeSpawnPose(
                    slot,
                    count,
                    _referenceAnchorPosition,
                    _referenceAnchorRotation,
                    out Vector3 pos,
                    out Quaternion rot);
                window.transform.position = pos;
                window.transform.rotation = rot;
                window.transform.localScale = Vector3.one;
            }
        }

        PositionLauncherBar(_referenceAnchorPosition, _referenceAnchorRotation);
        _liveQaManager?.RecenterOverviewPanel(_referenceAnchorPosition, _referenceAnchorRotation);
    }

    private void PositionLauncherBar(Vector3 viewerPos, Quaternion viewerRot)
    {
        if (_launcherBarRoot == null)
        {
            return;
        }

        MultiCameraPortUtility.ComputeSpawnPose(
            0,
            1,
            viewerPos,
            viewerRot,
            out Vector3 barPos,
            out Quaternion barRot,
            distanceMeters: LauncherDistanceMeters,
            arcStepDegrees: 0f,
            verticalOffsetMeters: LauncherVerticalOffsetMeters);
        _launcherBarRoot.transform.position = barPos;
        _launcherBarRoot.transform.rotation = barRot;
        _launcherBarRoot.transform.localScale = Vector3.one;
    }

    private IEnumerator RecenterAfterHeadsetPoseSettles()
    {
        yield return new WaitForSecondsRealtime(StartupPoseSettleSeconds);
        _startupRecenterCoroutine = null;
        if (!_userMovedAnyWindow)
        {
            ReapplyInitialLayoutAfterSettle();
        }
    }

    private void HandleWindowLayoutChanged(RemoteCameraWindow window)
    {
        _userMovedAnyWindow = true;
        SaveWindowLayout(window);
    }

    private void HandleAnyWindowGrabbed(SelectEnterEventArgs _)
    {
        _userMovedAnyWindow = true;
    }

    private void MarkUserMovedWindow()
    {
        _userMovedAnyWindow = true;
    }

    private void HandleWindowClosed(RemoteCameraWindow window)
    {
        if (window == null)
        {
            return;
        }

        window.OnWindowClosed -= HandleWindowClosed;
        _windowsByPort.Remove(window.Port);
        _windowOrder.Remove(window.Port);
        RestoreLegacyRenderersIfNoFloatingWindows();
        UpdateLauncherStatus();
        OnActiveWindowCountChanged?.Invoke(_windowsByPort.Count);
        CrashProbe.Breadcrumb("multi_camera.closed", $"port={window.Port} active={_windowsByPort.Count}");
    }

    private void SuspendLegacyFullScreenRenderersIfNeeded()
    {
        if (_legacyProjectionRenderer != null)
        {
            _legacyProjectionRenderer.RestoreFlatScreen();
        }
        if (_legacyStereoRenderer != null && !_suspendedLegacyStereo)
        {
            _legacyStereoRenderer.SetProjectionSuspended(true);
            _suspendedLegacyStereo = true;
        }
    }

    private void RestoreLegacyRenderersIfNoFloatingWindows()
    {
        if (_windowsByPort.Count > 0)
        {
            return;
        }

        if (_legacyStereoRenderer != null && _suspendedLegacyStereo)
        {
            _legacyStereoRenderer.SetProjectionSuspended(false);
            _suspendedLegacyStereo = false;
        }
    }

    private static void GetDefaultStreamParameters(
        out int width,
        out int height,
        out int fps,
        out int bitrate)
    {
        if (VideoSourceConfigManager.Instance != null &&
            VideoSourceConfigManager.Instance.CurrentVideoSource != null)
        {
            CameraParameters p = VideoSourceConfigManager.Instance.CameraParameters;
            width = p.width > 0 ? p.width : MultiCameraStreamConfig.DefaultWidth;
            height = p.height > 0 ? p.height : MultiCameraStreamConfig.DefaultHeight;
            fps = p.fps > 0 ? p.fps : MultiCameraStreamConfig.DefaultFps;
            bitrate = p.bitrate > 0 ? p.bitrate : MultiCameraStreamConfig.DefaultBitrate;
            return;
        }

        width = MultiCameraStreamConfig.DefaultWidth;
        height = MultiCameraStreamConfig.DefaultHeight;
        fps = MultiCameraStreamConfig.DefaultFps;
        bitrate = MultiCameraStreamConfig.DefaultBitrate;
    }

    private static void GetViewerPose(out Vector3 position, out Quaternion rotation)
    {
        if (Camera.main != null)
        {
            position = Camera.main.transform.position;
            rotation = Camera.main.transform.rotation;
            return;
        }

        position = new Vector3(0f, 1.4f, 0f);
        rotation = Quaternion.identity;
    }

    private void TryAutoOpenFromLaunchArgs()
    {
        string rawPorts = ReadAndroidIntentStringExtra(AutoOpenIntentExtraKey);
        if (string.IsNullOrWhiteSpace(rawPorts))
        {
            string filePath = Path.Combine(Application.persistentDataPath, AutoOpenConfigFileName);
            if (File.Exists(filePath))
            {
                try
                {
                    rawPorts = File.ReadAllText(filePath).Trim();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"Failed to read {filePath}: {ex.Message}");
                }
            }
        }

        if (string.IsNullOrWhiteSpace(rawPorts))
        {
            if (!IsAutoOpenDefaultEnabled())
            {
                return;
            }

            rawPorts = MultiCameraPortUtility.DefaultPortsCsv;
            LogWindow.Info($"Auto-opening default 3 floating camera windows ({rawPorts}).");
            OpenConfiguredPorts(rawPorts);
            return;
        }

        List<int> ports = MultiCameraPortUtility.ParsePorts(rawPorts);
        if (ports.Count > 0)
        {
            LogWindow.Info($"Auto-opening multi-camera floating windows for ports: {string.Join(",", ports)}");
            OpenConfiguredPorts(rawPorts);
        }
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

    /// <summary>
    /// Creates a compact, draggable WorldSpace control bar so operators in VR
    /// can open/close multi-port floating camera windows (12345/12346/12347/+)
    /// without altering the legacy Main.unity hierarchy.
    /// </summary>
    private void EnsureLauncherBar()
    {
        if (_launcherBarRoot != null)
        {
            return;
        }

        GetViewerPose(out Vector3 viewerPos, out Quaternion viewerRot);

        int uiLayer = LayerMask.NameToLayer("UI");
        if (uiLayer < 0)
        {
            uiLayer = 5;
        }

        _launcherBarRoot = new GameObject("MultiCameraLauncherBar");
        _launcherBarRoot.layer = uiLayer;
        _launcherBarRoot.transform.SetParent(EnsureFloatingRoot(), false);
        PositionLauncherBar(viewerPos, viewerRot);

        Rigidbody rb = _launcherBarRoot.AddComponent<Rigidbody>();
        rb.useGravity = false;
        rb.isKinematic = true;

        BoxCollider dragCollider = _launcherBarRoot.AddComponent<BoxCollider>();
        dragCollider.size = new Vector3(870f * LauncherCanvasScale, 45f * LauncherCanvasScale, 0.03f);
        dragCollider.center = new Vector3(0f, 50f * LauncherCanvasScale, -0.01f);

        XRGrabInteractable grab = _launcherBarRoot.AddComponent<XRGrabInteractable>();
        grab.interactionLayers = InteractionLayerMask.GetMask("Default");
        grab.movementType = XRBaseInteractable.MovementType.Instantaneous;
        grab.trackPosition = true;
        grab.trackRotation = true;
        grab.throwOnDetach = false;
        grab.useDynamicAttach = true;
        grab.colliders.Clear();
        grab.colliders.Add(dragCollider);
        grab.selectEntered.AddListener(HandleAnyWindowGrabbed);

        GameObject canvasObj = new GameObject(
            "Canvas",
            typeof(RectTransform),
            typeof(Canvas),
            typeof(CanvasScaler),
            typeof(TrackedDeviceGraphicRaycasterEventCamera));
        canvasObj.transform.SetParent(_launcherBarRoot.transform, false);
        canvasObj.transform.localScale = Vector3.one * LauncherCanvasScale;

        TrackedDeviceGraphicRaycaster barRaycaster = canvasObj.GetComponent<TrackedDeviceGraphicRaycaster>();
        if (barRaycaster != null)
        {
            barRaycaster.checkFor3DOcclusion = false;
            barRaycaster.ignoreReversedGraphics = false;
        }

        Canvas canvas = canvasObj.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = Camera.main;

        RectTransform canvasRect = canvasObj.GetComponent<RectTransform>();
        canvasRect.sizeDelta = new Vector2(930f, 140f);

        Sprite roundedSprite = SpatialUiStyle.GetRoundedRectSprite();
        Sprite borderSprite = SpatialUiStyle.GetRoundedBorderSprite();
        Sprite pillSprite = SpatialUiStyle.GetPillSprite();

        Image bg = canvasObj.AddComponent<Image>();
        bg.sprite = roundedSprite;
        bg.type = Image.Type.Sliced;
        bg.color = SpatialUiStyle.LauncherBackgroundColor;
        bg.raycastTarget = false;

        GameObject barBorderObj = new GameObject("BorderOverlay", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        barBorderObj.transform.SetParent(canvasObj.transform, false);
        RectTransform barBorderRect = barBorderObj.GetComponent<RectTransform>();
        barBorderRect.anchorMin = Vector2.zero;
        barBorderRect.anchorMax = Vector2.one;
        barBorderRect.offsetMin = Vector2.zero;
        barBorderRect.offsetMax = Vector2.zero;
        Image barBorderImg = barBorderObj.GetComponent<Image>();
        barBorderImg.sprite = borderSprite;
        barBorderImg.type = Image.Type.Sliced;
        barBorderImg.color = SpatialUiStyle.BorderIdleColor;
        barBorderImg.raycastTarget = false;

        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        GameObject statusObj = new GameObject("Status", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        statusObj.transform.SetParent(canvasObj.transform, false);
        RectTransform statusRect = statusObj.GetComponent<RectTransform>();
        statusRect.anchorMin = new Vector2(0f, 1f);
        statusRect.anchorMax = new Vector2(1f, 1f);
        statusRect.pivot = new Vector2(0.5f, 1f);
        statusRect.anchoredPosition = new Vector2(0f, -8f);
        statusRect.sizeDelta = new Vector2(-28f, 40f);
        _launcherStatusText = statusObj.GetComponent<Text>();
        _launcherStatusText.font = font;
        _launcherStatusText.fontSize = 22;
        _launcherStatusText.color = SpatialUiStyle.StatusPlayingTextColor;
        _launcherStatusText.alignment = TextAnchor.MiddleLeft;
        _launcherStatusText.raycastTarget = true;
        FloatingWindowPointerDragger barDragger = statusObj.AddComponent<FloatingWindowPointerDragger>();
        barDragger.TargetRoot = _launcherBarRoot.transform;
        barDragger.GrabInteractable = grab;
        barDragger.OnDragStarted += MarkUserMovedWindow;

        CreateBarButton(canvasObj.transform, font, roundedSprite, "+ LEFT", new Vector2(-384f, -26f), new Vector2(114f, 50f),
            SpatialUiStyle.WithAlpha(SpatialUiStyle.LeftCameraColor, 0.30f), () => OpenWindowOnPort(MultiCameraPortUtility.LeftCameraPort));
        CreateBarButton(canvasObj.transform, font, roundedSprite, "+ HEAD", new Vector2(-262f, -26f), new Vector2(114f, 50f),
            SpatialUiStyle.WithAlpha(SpatialUiStyle.HeadCameraColor, 0.30f), () => OpenWindowOnPort(MultiCameraPortUtility.HeadCameraPort));
        CreateBarButton(canvasObj.transform, font, roundedSprite, "+ RIGHT", new Vector2(-140f, -26f), new Vector2(114f, 50f),
            SpatialUiStyle.WithAlpha(SpatialUiStyle.RightCameraColor, 0.30f), () => OpenWindowOnPort(MultiCameraPortUtility.RightCameraPort));
        CreateBarButton(canvasObj.transform, font, roundedSprite, "Open 3", new Vector2(-21f, -26f), new Vector2(108f, 50f),
            SpatialUiStyle.ButtonSuccessColor, () => OpenConfiguredPorts());
        CreateBarButton(canvasObj.transform, font, roundedSprite, "Reset All", new Vector2(101f, -26f), new Vector2(120f, 50f),
            SpatialUiStyle.ButtonAccentColor, ResetAllWindows);
        CreateBarButton(canvasObj.transform, font, roundedSprite, "Close All", new Vector2(227f, -26f), new Vector2(116f, 50f),
            SpatialUiStyle.ButtonDangerColor, CloseAllWindows);
        GameObject qaBarBtnObj = CreateBarButton(canvasObj.transform, font, roundedSprite, "QA ON", new Vector2(359f, -26f), new Vector2(132f, 50f),
            SpatialUiStyle.ButtonSuccessColor, CalibrationLiveQaManager.ToggleQaOverlay, "Btn_QaToggle");
        CalibrationQaToggleButtonView qaBarToggleView = qaBarBtnObj.AddComponent<CalibrationQaToggleButtonView>();
        qaBarToggleView.ButtonImage = qaBarBtnObj.GetComponent<Image>();
        qaBarToggleView.ButtonLabel = qaBarBtnObj.GetComponentInChildren<Text>(true);
        qaBarToggleView.Initialize();

        // Subtle grab handle pill under the launcher bar.
        GameObject barHandleObj = new GameObject("LauncherGrabHandlePill", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        barHandleObj.transform.SetParent(canvasObj.transform, false);
        RectTransform barHandleRect = barHandleObj.GetComponent<RectTransform>();
        barHandleRect.anchorMin = new Vector2(0.5f, 0f);
        barHandleRect.anchorMax = new Vector2(0.5f, 0f);
        barHandleRect.pivot = new Vector2(0.5f, 0.5f);
        barHandleRect.anchoredPosition = new Vector2(0f, -18f);
        barHandleRect.sizeDelta = new Vector2(140f, 10f);
        Image barHandleImg = barHandleObj.GetComponent<Image>();
        barHandleImg.sprite = pillSprite;
        barHandleImg.type = Image.Type.Sliced;
        barHandleImg.color = SpatialUiStyle.HandleIdleColor;
        barHandleImg.raycastTarget = false;

        FloatingCameraWindowFactory.SetLayerRecursively(_launcherBarRoot, uiLayer);
        UpdateLauncherStatus();
    }

    private static GameObject CreateBarButton(
        Transform parent,
        Font font,
        Sprite backgroundSprite,
        string label,
        Vector2 anchoredPos,
        Vector2 size,
        Color bgColor,
        Action onClick,
        string objectName = null)
    {
        GameObject obj = new GameObject(
            string.IsNullOrEmpty(objectName) ? $"Btn_{label}" : objectName,
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image),
            typeof(Button));
        obj.transform.SetParent(parent, false);
        RectTransform rect = obj.GetComponent<RectTransform>();
        rect.anchoredPosition = anchoredPos;
        rect.sizeDelta = size;

        Image img = obj.GetComponent<Image>();
        img.sprite = backgroundSprite;
        img.type = Image.Type.Sliced;
        img.color = bgColor;

        Button btn = obj.GetComponent<Button>();
        btn.targetGraphic = img;
        btn.onClick.AddListener(() => onClick?.Invoke());

        GameObject txtObj = new GameObject("Label", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        txtObj.transform.SetParent(obj.transform, false);
        RectTransform txtRect = txtObj.GetComponent<RectTransform>();
        txtRect.anchorMin = Vector2.zero;
        txtRect.anchorMax = Vector2.one;
        txtRect.offsetMin = Vector2.zero;
        txtRect.offsetMax = Vector2.zero;
        Text txt = txtObj.GetComponent<Text>();
        txt.font = font;
        txt.fontSize = 20;
        txt.fontStyle = FontStyle.Bold;
        txt.color = Color.white;
        txt.alignment = TextAnchor.MiddleCenter;
        txt.text = label;
        txt.raycastTarget = false;
        return obj;
    }

    private void UpdateLauncherStatus()
    {
        if (_launcherStatusText == null)
        {
            return;
        }

        string portsSummary = _windowOrder.Count > 0
            ? string.Join(", ", _windowOrder.ConvertAll(p => $"{MultiCameraPortUtility.GetDefaultTitleForPort(p)}:{p}"))
            : "none";
        _launcherStatusText.text =
            $"Multi-Camera ({_windowsByPort.Count}/{MultiCameraPortUtility.MaxConcurrentWindows})  {portsSummary}";
    }

    private void OnDestroy()
    {
        if (_startupRecenterCoroutine != null)
        {
            StopCoroutine(_startupRecenterCoroutine);
            _startupRecenterCoroutine = null;
        }
        CloseAllWindows();
        if (_floatingRoot != null)
        {
            SafeDestroy(_floatingRoot.gameObject);
            _floatingRoot = null;
            _launcherBarRoot = null;
        }
    }

    private static void SafeDestroy(GameObject obj)
    {
        if (obj == null)
        {
            return;
        }
        if (Application.isPlaying)
        {
            Destroy(obj);
        }
        else
        {
            DestroyImmediate(obj);
        }
    }
}
