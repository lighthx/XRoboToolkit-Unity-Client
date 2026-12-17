using System;
using com.picoxr.tobframwork.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>
/// Allows dragging a WorldSpace floating window with XR UI Press (Trigger / pinch)
/// via TrackedDeviceGraphicRaycaster in addition to XRGrabInteractable (Grip / Select).
/// Uses IPointerDownHandler + Update() polling of XRUIInputModule.GetTrackedDeviceModel
/// (matching UISurroundDrag) so dragging starts immediately without hitting screen-space
/// pixelDragThreshold issues and never drops if the ray moves off the Canvas or while
/// video frames / status text update.
/// </summary>
public sealed class FloatingWindowPointerDragger
    : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IBeginDragHandler, IDragHandler, IEndDragHandler
{
    private const float MinDragDistanceMeters = 0.35f;
    private const float MaxDragDistanceMeters = 4.5f;

    public Transform TargetRoot;
    public XRGrabInteractable GrabInteractable;
    public RemoteCameraWindow Window;
    public Action OnDragStarted;

    private bool _dragging;
    private float _dragDistance;
    private Vector3 _positionOffset;
    private Vector3 _dragStartPosition;
    private IUIInteractor _pressedInteractor;
    private XRUIInputModule _pressedInputModule;

    public void OnPointerDown(PointerEventData eventData)
    {
        BeginPointerDrag(eventData, "pointer_down");
    }

    public void OnBeginDrag(PointerEventData eventData)
    {
        if (!_dragging)
        {
            BeginPointerDrag(eventData, "begin_drag");
        }
    }

    public void OnDrag(PointerEventData eventData)
    {
        if (!_dragging || TargetRoot == null)
        {
            return;
        }

        if (GrabInteractable != null && GrabInteractable.isSelected)
        {
            EndDrag("grab_takeover");
            return;
        }

        // When XRUIInputModule polling is active, Update() drives movement every frame
        // even if the ray leaves the Canvas rect. Keep eventData fallback for non-XR callers.
        if (_pressedInputModule != null && _pressedInteractor != null)
        {
            return;
        }

        if (TryGetPointerRay(eventData, out Vector3 origin, out Vector3 direction))
        {
            ApplyDragPose(origin, direction);
        }
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        EndDrag("pointer_up");
    }

    public void OnEndDrag(PointerEventData eventData)
    {
        EndDrag("end_drag");
    }

    private void OnDisable()
    {
        EndDrag("disable");
    }

    private void Update()
    {
        if (!_dragging || TargetRoot == null)
        {
            return;
        }

        if (GrabInteractable != null && GrabInteractable.isSelected)
        {
            EndDrag("grab_takeover");
            return;
        }

        if (_pressedInputModule == null || _pressedInteractor == null)
        {
            return;
        }

        if (!_pressedInputModule.GetTrackedDeviceModel(_pressedInteractor, out TrackedDeviceModel deviceModel))
        {
            EndDrag("model_missing");
            return;
        }

        if (!deviceModel.select)
        {
            EndDrag("select_released");
            return;
        }

        if (TryGetDeviceModelRay(in deviceModel, out Vector3 origin, out Vector3 direction))
        {
            ApplyDragPose(origin, direction);
        }
    }

    private void BeginPointerDrag(PointerEventData eventData, string source)
    {
        if (TargetRoot == null || (GrabInteractable != null && GrabInteractable.isSelected))
        {
            return;
        }

        _pressedInputModule = eventData.currentInputModule as XRUIInputModule;
        TrackedDeviceEventData tracked = eventData as TrackedDeviceEventData;
        _pressedInteractor = tracked != null ? tracked.interactor : null;

        Vector3 origin;
        Vector3 direction;
        bool hasRay = TryGetPointerRay(eventData, out origin, out direction);
        if (!hasRay &&
            _pressedInputModule != null &&
            _pressedInteractor != null &&
            _pressedInputModule.GetTrackedDeviceModel(_pressedInteractor, out TrackedDeviceModel deviceModel))
        {
            hasRay = TryGetDeviceModelRay(in deviceModel, out origin, out direction);
        }

        if (!hasRay)
        {
            _pressedInputModule = null;
            _pressedInteractor = null;
            return;
        }

        Vector3 hitPoint = eventData.pointerCurrentRaycast.worldPosition;
        if (hitPoint == Vector3.zero)
        {
            hitPoint = TargetRoot.position;
        }

        _dragDistance = Mathf.Clamp(
            Vector3.Distance(origin, hitPoint),
            MinDragDistanceMeters,
            MaxDragDistanceMeters);
        Vector3 rayTarget = origin + direction * _dragDistance;
        _positionOffset = TargetRoot.position - rayTarget;
        _dragStartPosition = TargetRoot.position;
        _dragging = true;
        OnDragStarted?.Invoke();

        string label = Window != null ? $"{Window.StreamId}(:{Window.Port},playing={Window.IsPlaying})" : TargetRoot.name;
        CrashProbe.Breadcrumb("floating_window.pointer_drag_start", $"target={label} source={source} dist={_dragDistance:F2}");
    }

    private void ApplyDragPose(Vector3 origin, Vector3 direction)
    {
        Vector3 targetPos = origin + direction * _dragDistance + _positionOffset;
        TargetRoot.position = targetPos;

        if (Camera.main != null)
        {
            Vector3 awayFromViewer = targetPos - Camera.main.transform.position;
            awayFromViewer.y = 0f;
            if (awayFromViewer.sqrMagnitude > 0.001f)
            {
                TargetRoot.rotation = Quaternion.LookRotation(awayFromViewer.normalized, Vector3.up);
            }
        }
    }

    private void EndDrag(string reason)
    {
        if (!_dragging)
        {
            _pressedInteractor = null;
            _pressedInputModule = null;
            return;
        }

        float moved = TargetRoot != null ? Vector3.Distance(_dragStartPosition, TargetRoot.position) : 0f;
        string label = Window != null ? $"{Window.StreamId}(:{Window.Port},playing={Window.IsPlaying})" : (TargetRoot != null ? TargetRoot.name : "null");
        CrashProbe.Breadcrumb("floating_window.pointer_drag_end", $"target={label} reason={reason} moved={moved:F3}");

        _dragging = false;
        _pressedInteractor = null;
        _pressedInputModule = null;
    }

    private static bool TryGetDeviceModelRay(
        in TrackedDeviceModel deviceModel,
        out Vector3 origin,
        out Vector3 direction)
    {
        if (deviceModel.raycastPoints != null && deviceModel.raycastPoints.Count >= 2)
        {
            origin = deviceModel.raycastPoints[0];
            Vector3 delta = deviceModel.raycastPoints[1] - origin;
            if (delta.sqrMagnitude < 1e-6f)
            {
                delta = deviceModel.raycastPoints[deviceModel.raycastPoints.Count - 1] - origin;
            }
            if (delta.sqrMagnitude > 1e-6f)
            {
                direction = delta.normalized;
                return true;
            }
        }

        origin = deviceModel.position;
        Vector3 forward = deviceModel.orientation * Vector3.forward;
        if (forward.sqrMagnitude > 1e-6f)
        {
            direction = forward.normalized;
            return true;
        }

        direction = Vector3.forward;
        return false;
    }

    private static bool TryGetPointerRay(
        PointerEventData eventData,
        out Vector3 origin,
        out Vector3 direction)
    {
        if (eventData is TrackedDeviceEventData tracked &&
            tracked.rayPoints != null &&
            tracked.rayPoints.Count >= 2)
        {
            origin = tracked.rayPoints[0];
            Vector3 delta = tracked.rayPoints[1] - origin;
            if (delta.sqrMagnitude < 1e-6f)
            {
                delta = tracked.rayPoints[tracked.rayPoints.Count - 1] - origin;
            }
            if (delta.sqrMagnitude > 1e-6f)
            {
                direction = delta.normalized;
                return true;
            }
        }

        origin = Vector3.zero;
        direction = Vector3.forward;
        return false;
    }
}

/// <summary>
/// Builds a self-contained, draggable 3D WorldSpace floating camera window
/// backed by XRGrabInteractable + TrackedDeviceGraphicRaycaster.
/// </summary>
public static class FloatingCameraWindowFactory
{
    public const float CanvasScale = 0.00075f;
    public const float WindowWidthPx = 820f;
    public const float HeaderHeightPx = 64f;
    public const float VideoWidthPx = 800f;
    public const float VideoHeightPx = 450f;
    public const float WindowPaddingPx = 10f;
    public const float WindowHeightPx = HeaderHeightPx + VideoHeightPx + WindowPaddingPx * 2f;

    private const float MinScaleMultiplier = 0.45f;
    private const float MaxScaleMultiplier = 2.2f;
    private const float ScaleStep = 0.2f;

    public static RemoteCameraWindow Create(
        MultiCameraStreamConfig config,
        Vector3 worldPosition,
        Quaternion worldRotation,
        Action<RemoteCameraWindow> onRecenterRequested,
        Transform parent = null)
    {
        if (config == null)
        {
            throw new ArgumentNullException(nameof(config));
        }

        int uiLayer = LayerMask.NameToLayer("UI");
        if (uiLayer < 0)
        {
            uiLayer = 5;
        }

        GameObject root = new GameObject($"FloatingCameraWindow_{config.Port}");
        root.layer = uiLayer;
        if (parent != null)
        {
            root.transform.SetParent(parent, false);
        }
        root.transform.position = worldPosition;
        root.transform.rotation = worldRotation;
        root.transform.localScale = Vector3.one;

        // Physics + XRGrabInteractable for 6DoF ray/hand grabbing.
        // Place on Layer 5 (UI) because the scene's controller and hand XRRayInteractors
        // restrict m_RaycastMask to the UI layer.
        Rigidbody rb = root.AddComponent<Rigidbody>();
        rb.useGravity = false;
        rb.isKinematic = true;

        // Place grab colliders over both the video display region and the left
        // title bar region (leaving the top-right action buttons unobstructed).
        // Position the collider front face 2.5cm in front of the Canvas plane (z = 0)
        // so XRRayInteractor's 3D physics raycast always hits the XRGrabInteractable
        // before the UI Canvas (avoiding XRRayInteractor.GetValidTargets UI occlusion),
        // while TrackedDeviceGraphicRaycaster (checkFor3DOcclusion = false) still
        // receives all button clicks and Trigger pointer drags cleanly.
        BoxCollider grabCollider = root.AddComponent<BoxCollider>();
        float videoWidthMeters = VideoWidthPx * CanvasScale;
        float videoHeightMeters = VideoHeightPx * CanvasScale;
        float headerMeters = HeaderHeightPx * CanvasScale;
        float windowWidthMeters = WindowWidthPx * CanvasScale;
        float windowHeightMeters = WindowHeightPx * CanvasScale;
        grabCollider.size = new Vector3(videoWidthMeters, videoHeightMeters, 0.03f);
        grabCollider.center = new Vector3(0f, -headerMeters * 0.5f, -0.01f);

        BoxCollider titleGrabCollider = root.AddComponent<BoxCollider>();
        float buttonsZoneMeters = 260f * CanvasScale;
        float titleWidthMeters = Mathf.Max(0.1f, windowWidthMeters - buttonsZoneMeters);
        titleGrabCollider.size = new Vector3(titleWidthMeters, headerMeters, 0.03f);
        titleGrabCollider.center = new Vector3(
            -buttonsZoneMeters * 0.5f,
            (windowHeightMeters - headerMeters) * 0.5f,
            -0.01f);

        XRGrabInteractable grab = root.AddComponent<XRGrabInteractable>();
        grab.interactionLayers = InteractionLayerMask.GetMask("Default");
        grab.movementType = XRBaseInteractable.MovementType.Instantaneous;
        grab.trackPosition = true;
        grab.trackRotation = true;
        grab.throwOnDetach = false;
        grab.useDynamicAttach = true;
        grab.colliders.Clear();
        grab.colliders.Add(grabCollider);
        grab.colliders.Add(titleGrabCollider);

        // WorldSpace Canvas child for video + header controls.
        GameObject canvasObj = new GameObject(
            "Canvas",
            typeof(RectTransform),
            typeof(Canvas),
            typeof(CanvasScaler),
            typeof(TrackedDeviceGraphicRaycasterEventCamera));
        canvasObj.transform.SetParent(root.transform, false);
        canvasObj.transform.localPosition = Vector3.zero;
        canvasObj.transform.localRotation = Quaternion.identity;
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
        canvasRect.sizeDelta = new Vector2(WindowWidthPx, WindowHeightPx);
        canvasRect.pivot = new Vector2(0.5f, 0.5f);

        CanvasScaler scaler = canvasObj.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        scaler.dynamicPixelsPerUnit = 10f;

        // Outer frame background (draggable with Trigger via FloatingWindowPointerDragger).
        GameObject frameObj = CreateUiObject("Frame", canvasObj.transform);
        StretchFill(frameObj.GetComponent<RectTransform>());
        Image frameBg = frameObj.AddComponent<Image>();
        frameBg.color = new Color(0.08f, 0.10f, 0.14f, 0.92f);
        frameBg.raycastTarget = true;
        FloatingWindowPointerDragger frameDragger = frameObj.AddComponent<FloatingWindowPointerDragger>();
        frameDragger.TargetRoot = root.transform;
        frameDragger.GrabInteractable = grab;

        // Top header bar (draggable with Trigger anywhere outside the action buttons).
        GameObject headerObj = CreateUiObject("Header", frameObj.transform);
        RectTransform headerRect = headerObj.GetComponent<RectTransform>();
        headerRect.anchorMin = new Vector2(0f, 1f);
        headerRect.anchorMax = new Vector2(1f, 1f);
        headerRect.pivot = new Vector2(0.5f, 1f);
        headerRect.anchoredPosition = Vector2.zero;
        headerRect.sizeDelta = new Vector2(0f, HeaderHeightPx);
        Image headerBg = headerObj.AddComponent<Image>();
        headerBg.color = new Color(0.13f, 0.17f, 0.24f, 0.96f);
        headerBg.raycastTarget = true;
        FloatingWindowPointerDragger headerDragger = headerObj.AddComponent<FloatingWindowPointerDragger>();
        headerDragger.TargetRoot = root.transform;
        headerDragger.GrabInteractable = grab;

        // Unity Android's built-in LegacyRuntime.ttf does not include CJK glyphs,
        // so camera titles use ASCII position tags (LEFT / HEAD / RIGHT) + port.
        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        // Status / title label (non-raycastable so status text rebuilds during playback
        // never disturb raycasts; pointer events hit Header's FloatingWindowPointerDragger).
        GameObject titleObj = CreateUiObject("TitleText", headerObj.transform);
        RectTransform titleRect = titleObj.GetComponent<RectTransform>();
        titleRect.anchorMin = new Vector2(0f, 0f);
        titleRect.anchorMax = new Vector2(1f, 1f);
        titleRect.offsetMin = new Vector2(18f, 4f);
        titleRect.offsetMax = new Vector2(-260f, -4f);
        Text statusText = titleObj.AddComponent<Text>();
        statusText.font = font;
        statusText.fontSize = 26;
        statusText.fontStyle = FontStyle.Bold;
        statusText.color = Color.white;
        statusText.alignment = TextAnchor.MiddleLeft;
        statusText.horizontalOverflow = HorizontalWrapMode.Overflow;
        statusText.verticalOverflow = VerticalWrapMode.Truncate;
        statusText.raycastTarget = false;
        statusText.text = RemoteCameraWindow.FormatStatusText(config.Title, config.Port, "Waiting");

        // Video RawImage area (draggable with Trigger via FloatingWindowPointerDragger
        // and with Grip/Select via XRGrabInteractable).
        GameObject videoObj = CreateUiObject("VideoImage", frameObj.transform);
        RectTransform videoRect = videoObj.GetComponent<RectTransform>();
        videoRect.anchorMin = new Vector2(0f, 0f);
        videoRect.anchorMax = new Vector2(1f, 1f);
        videoRect.offsetMin = new Vector2(WindowPaddingPx, WindowPaddingPx);
        videoRect.offsetMax = new Vector2(-WindowPaddingPx, -(HeaderHeightPx + WindowPaddingPx));
        RawImage rawImage = videoObj.AddComponent<RawImage>();
        rawImage.color = Color.white;
        rawImage.raycastTarget = true;
        FloatingWindowPointerDragger videoDragger = videoObj.AddComponent<FloatingWindowPointerDragger>();
        videoDragger.TargetRoot = root.transform;
        videoDragger.GrabInteractable = grab;

        // Wire RemoteCameraWindow component. Disable FollowHead immediately and
        // re-apply the requested world pose because RemoteCameraWindow.Awake()
        // snaps FollowHead windows to Camera.main on AddComponent.
        RemoteCameraWindow window = root.AddComponent<RemoteCameraWindow>();
        window.RemoteCameraImage = rawImage;
        window.StatusLabel = statusText;
        window.ConfigureFloating(config.StreamId, config.Title, config.Port);
        window.NotifyLegacyPcCamera = config.NotifyLegacyPcCamera;
        frameDragger.Window = window;
        headerDragger.Window = window;
        videoDragger.Window = window;
        root.transform.position = worldPosition;
        root.transform.rotation = worldRotation;
        root.transform.localScale = Vector3.one;

        // Header action buttons: [-], [+], [Reset], [X].
        CreateHeaderButton(
            "ScaleDownBtn",
            headerObj.transform,
            font,
            "-",
            new Vector2(-204f, 0f),
            new Vector2(52f, 44f),
            new Color(0.24f, 0.29f, 0.38f, 1f),
            () => AdjustWindowScale(root.transform, -ScaleStep));

        CreateHeaderButton(
            "ScaleUpBtn",
            headerObj.transform,
            font,
            "+",
            new Vector2(-146f, 0f),
            new Vector2(52f, 44f),
            new Color(0.24f, 0.29f, 0.38f, 1f),
            () => AdjustWindowScale(root.transform, ScaleStep));

        CreateHeaderButton(
            "ResetPoseBtn",
            headerObj.transform,
            font,
            "Reset",
            new Vector2(-82f, 0f),
            new Vector2(68f, 44f),
            new Color(0.22f, 0.38f, 0.56f, 1f),
            () => onRecenterRequested?.Invoke(window));

        CreateHeaderButton(
            "CloseBtn",
            headerObj.transform,
            font,
            "X",
            new Vector2(-16f, 0f),
            new Vector2(52f, 44f),
            new Color(0.75f, 0.20f, 0.20f, 1f),
            () => window.OnCloseBtn());

        SetLayerRecursively(root, uiLayer);
        return window;
    }

    public static void SetLayerRecursively(GameObject root, int layer)
    {
        if (root == null)
        {
            return;
        }

        root.layer = layer;
        Transform t = root.transform;
        for (int i = 0; i < t.childCount; i++)
        {
            SetLayerRecursively(t.GetChild(i).gameObject, layer);
        }
    }

    private static void AdjustWindowScale(Transform root, float delta)
    {
        if (root == null)
        {
            return;
        }

        float next = Mathf.Clamp(root.localScale.x + delta, MinScaleMultiplier, MaxScaleMultiplier);
        root.localScale = Vector3.one * next;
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

    private static Button CreateHeaderButton(
        string name,
        Transform parent,
        Font font,
        string label,
        Vector2 anchoredPosition,
        Vector2 size,
        Color color,
        Action onClick)
    {
        GameObject btnObj = CreateUiObject(name, parent);
        RectTransform rect = btnObj.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(1f, 0.5f);
        rect.anchorMax = new Vector2(1f, 0.5f);
        rect.pivot = new Vector2(1f, 0.5f);
        rect.anchoredPosition = anchoredPosition;
        rect.sizeDelta = size;

        Image image = btnObj.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = true;

        Button button = btnObj.AddComponent<Button>();
        button.targetGraphic = image;
        if (onClick != null)
        {
            button.onClick.AddListener(() => onClick.Invoke());
        }

        GameObject textObj = CreateUiObject("Label", btnObj.transform);
        StretchFill(textObj.GetComponent<RectTransform>());
        Text text = textObj.AddComponent<Text>();
        text.font = font;
        text.fontSize = 22;
        text.color = Color.white;
        text.alignment = TextAnchor.MiddleCenter;
        text.text = label;
        text.raycastTarget = false;

        return button;
    }
}
