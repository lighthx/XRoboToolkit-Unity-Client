using System;
using com.picoxr.tobframwork.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.UI;
using XRoboToolkit.CalibrationQa;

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
    public Action OnDragEnded;

    private bool _dragging;
    private float _dragDistance;
    private Vector3 _positionOffset;
    private Vector3 _dragStartPosition;
    private IUIInteractor _pressedInteractor;
    private XRUIInputModule _pressedInputModule;

    public bool IsDragging => _dragging;

    public bool CanStartDrag()
    {
        if (TargetRoot == null)
        {
            return false;
        }
        if (Window != null && Window.IsLocked)
        {
            return false;
        }
        if (GrabInteractable != null && GrabInteractable.isSelected)
        {
            return false;
        }
        return true;
    }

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

        if (Window != null && Window.IsLocked)
        {
            EndDrag("locked");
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

        if (Window != null && Window.IsLocked)
        {
            EndDrag("locked");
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
        if (!CanStartDrag())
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
        Window?.NotifyPointerDragState(true);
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
        Window?.NotifyPointerDragState(false);
        OnDragEnded?.Invoke();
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
/// Coordinates dynamic spatial visual feedback (border highlight, grab handle pill,
/// Lock/Unlock and Pin/Follow button styling) for a floating camera window.
/// </summary>
public sealed class FloatingWindowVisualState : MonoBehaviour
{
    public RemoteCameraWindow Window;
    public Image BorderImage;
    public Image GrabHandlePillImage;
    public Image LockButtonImage;
    public Text LockButtonLabel;
    public Image FollowButtonImage;
    public Text FollowButtonLabel;

    private int _pointerHoverCount;
    private int _grabHoverCount;
    private bool _isGrabbed;
    private bool _isPointerDragging;

    public bool IsHovered => _pointerHoverCount > 0 || _grabHoverCount > 0;
    public bool IsActiveInteraction => IsHovered || _isGrabbed || _isPointerDragging;

    public void Bind(RemoteCameraWindow window, XRGrabInteractable grab)
    {
        Window = window;
        if (window != null)
        {
            window.OnLockStateChanged += HandleLockChanged;
            window.OnFollowModeChanged += HandleFollowChanged;
        }

        if (grab != null)
        {
            grab.hoverEntered.AddListener(_ => SetGrabHovered(true));
            grab.hoverExited.AddListener(_ => SetGrabHovered(false));
            grab.selectEntered.AddListener(_ => SetGrabbed(true));
            grab.selectExited.AddListener(_ => SetGrabbed(false));
        }

        RefreshVisuals();
    }

    public void SetPointerHovered(bool hovered)
    {
        _pointerHoverCount = Mathf.Max(0, _pointerHoverCount + (hovered ? 1 : -1));
        RefreshVisuals();
    }

    public void SetGrabHovered(bool hovered)
    {
        _grabHoverCount = Mathf.Max(0, _grabHoverCount + (hovered ? 1 : -1));
        RefreshVisuals();
    }

    public void SetGrabbed(bool grabbed)
    {
        _isGrabbed = grabbed;
        RefreshVisuals();
    }

    public void SetPointerDragging(bool dragging)
    {
        _isPointerDragging = dragging;
        RefreshVisuals();
    }

    public void RefreshVisuals()
    {
        bool locked = Window != null && Window.IsLocked;
        bool following = Window != null && Window.SmoothFollowHead;

        if (BorderImage != null)
        {
            if (locked)
            {
                BorderImage.color = SpatialUiStyle.BorderLockedColor;
            }
            else if (IsActiveInteraction)
            {
                BorderImage.color = SpatialUiStyle.BorderHoverColor;
            }
            else
            {
                BorderImage.color = SpatialUiStyle.BorderIdleColor;
            }
        }

        if (GrabHandlePillImage != null)
        {
            if (locked)
            {
                GrabHandlePillImage.color = SpatialUiStyle.HandleLockedColor;
            }
            else if (IsActiveInteraction)
            {
                GrabHandlePillImage.color = SpatialUiStyle.HandleActiveColor;
            }
            else
            {
                GrabHandlePillImage.color = SpatialUiStyle.HandleIdleColor;
            }
        }

        if (LockButtonImage != null)
        {
            LockButtonImage.color = locked
                ? SpatialUiStyle.ButtonLockActiveColor
                : SpatialUiStyle.ButtonNeutralColor;
        }

        if (LockButtonLabel != null)
        {
            LockButtonLabel.text = locked ? "Unlock" : "Lock";
        }

        if (FollowButtonImage != null)
        {
            FollowButtonImage.color = following
                ? SpatialUiStyle.ButtonFollowActiveColor
                : SpatialUiStyle.ButtonNeutralColor;
        }

        if (FollowButtonLabel != null)
        {
            FollowButtonLabel.text = following ? "Follow" : "Pin";
        }
    }

    private void HandleLockChanged(RemoteCameraWindow _, bool __)
    {
        RefreshVisuals();
    }

    private void HandleFollowChanged(RemoteCameraWindow _, bool __)
    {
        RefreshVisuals();
    }

    private void OnDestroy()
    {
        if (Window != null)
        {
            Window.OnLockStateChanged -= HandleLockChanged;
            Window.OnFollowModeChanged -= HandleFollowChanged;
        }
    }
}

/// <summary>
/// Forwards XR UI pointer enter/exit events from draggable surfaces to FloatingWindowVisualState.
/// </summary>
public sealed class FloatingWindowHoverRelay : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    public FloatingWindowVisualState VisualState;
    private bool _isHovered;

    public void OnPointerEnter(PointerEventData eventData)
    {
        if (_isHovered)
        {
            return;
        }
        _isHovered = true;
        VisualState?.SetPointerHovered(true);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        if (!_isHovered)
        {
            return;
        }
        _isHovered = false;
        VisualState?.SetPointerHovered(false);
    }

    private void OnDisable()
    {
        if (_isHovered)
        {
            _isHovered = false;
            VisualState?.SetPointerHovered(false);
        }
    }
}

/// <summary>
/// Builds a self-contained, draggable 3D WorldSpace floating camera window
/// backed by XRGrabInteractable + TrackedDeviceGraphicRaycaster with Modern Spatial UI styling.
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

    public const float GrabHandleHitWidthPx = 220f;
    public const float GrabHandleHitHeightPx = 36f;
    public const float GrabHandlePillWidthPx = 168f;
    public const float GrabHandlePillHeightPx = 12f;
    public const float GrabHandleOffsetBelowCardPx = 28f;
    public const float OuterBorderThicknessPx = SpatialUiStyle.SharpBorderThicknessPx;

    public const float CalibBarWidthPx = 292f;
    public const float CalibBarHeightPx = 40f;
    public const float CalibBarGapBelowCardPx = 8f;

    private const float HeaderButtonsZoneWidthPx = 384f;
    private const float ScaleStep = 0.2f;

    public static RemoteCameraWindow Create(
        MultiCameraStreamConfig config,
        Vector3 worldPosition,
        Quaternion worldRotation,
        Action<RemoteCameraWindow> onRecenterRequested,
        Transform parent = null,
        Action<RemoteCameraWindow> onLayoutChanged = null)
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

        // Place grab colliders over the video region, the left title bar region
        // (leaving top-right action buttons unobstructed), and the bottom grab handle bar.
        // Front face sits 2.5cm in front of the Canvas plane (z = 0) so XRRayInteractor's
        // 3D physics raycast hits XRGrabInteractable cleanly while TrackedDeviceGraphicRaycaster
        // (checkFor3DOcclusion = false) still receives all UI clicks and Trigger drags.
        float videoWidthMeters = VideoWidthPx * CanvasScale;
        float videoHeightMeters = VideoHeightPx * CanvasScale;
        float headerMeters = HeaderHeightPx * CanvasScale;
        float windowWidthMeters = WindowWidthPx * CanvasScale;
        float windowHeightMeters = WindowHeightPx * CanvasScale;

        BoxCollider grabCollider = root.AddComponent<BoxCollider>();
        grabCollider.size = new Vector3(videoWidthMeters, videoHeightMeters, 0.03f);
        grabCollider.center = new Vector3(0f, -headerMeters * 0.5f, -0.01f);

        BoxCollider titleGrabCollider = root.AddComponent<BoxCollider>();
        float buttonsZoneMeters = HeaderButtonsZoneWidthPx * CanvasScale;
        float titleWidthMeters = Mathf.Max(0.1f, windowWidthMeters - buttonsZoneMeters);
        titleGrabCollider.size = new Vector3(titleWidthMeters, headerMeters, 0.03f);
        titleGrabCollider.center = new Vector3(
            -buttonsZoneMeters * 0.5f,
            (windowHeightMeters - headerMeters) * 0.5f,
            -0.01f);

        BoxCollider handleGrabCollider = root.AddComponent<BoxCollider>();
        handleGrabCollider.size = new Vector3(
            GrabHandleHitWidthPx * CanvasScale,
            GrabHandleHitHeightPx * CanvasScale,
            0.03f);
        handleGrabCollider.center = new Vector3(
            0f,
            -(windowHeightMeters * 0.5f + GrabHandleOffsetBelowCardPx * CanvasScale),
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
        grab.colliders.Add(handleGrabCollider);

        FloatingWindowVisualState visualState = root.AddComponent<FloatingWindowVisualState>();

        // WorldSpace Canvas child for video + header controls + spatial frame.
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

        Sprite roundedSprite = SpatialUiStyle.GetRoundedRectSprite();
        Sprite sharpBorderSprite = SpatialUiStyle.GetSharpBorderSprite();
        Sprite pillSprite = SpatialUiStyle.GetPillSprite();
        Sprite circleSprite = SpatialUiStyle.GetCircleSprite();

        // Outer sharp-cornered (0 radius, 0 mask, 0 crop) charcoal card frame.
        GameObject frameObj = CreateUiObject("Frame", canvasObj.transform);
        StretchFill(frameObj.GetComponent<RectTransform>());
        Image frameBg = frameObj.AddComponent<Image>();
        frameBg.sprite = null;
        frameBg.type = Image.Type.Simple;
        frameBg.color = SpatialUiStyle.CardBackgroundColor;
        frameBg.raycastTarget = true;
        FloatingWindowPointerDragger frameDragger = AttachDragger(frameObj, root.transform, grab, visualState);
        AttachHoverRelay(frameObj, visualState);

        // Top header bar strictly outside the video rectangle (0 overlap, sharp corners).
        GameObject headerObj = CreateUiObject("Header", frameObj.transform);
        RectTransform headerRect = headerObj.GetComponent<RectTransform>();
        headerRect.anchorMin = new Vector2(0f, 1f);
        headerRect.anchorMax = new Vector2(1f, 1f);
        headerRect.pivot = new Vector2(0.5f, 1f);
        headerRect.anchoredPosition = Vector2.zero;
        headerRect.sizeDelta = new Vector2(0f, HeaderHeightPx);
        Image headerBg = headerObj.AddComponent<Image>();
        headerBg.sprite = null;
        headerBg.type = Image.Type.Simple;
        headerBg.color = SpatialUiStyle.HeaderBackgroundColor;
        headerBg.raycastTarget = true;
        FloatingWindowPointerDragger headerDragger = AttachDragger(headerObj, root.transform, grab, visualState);
        AttachHoverRelay(headerObj, visualState);

        // Unity Android's built-in LegacyRuntime.ttf does not include CJK glyphs,
        // so all UI badges and status labels remain crisp ASCII.
        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        Color accentColor = SpatialUiStyle.GetCameraAccentColor(config.Port);
        string badgeTitle = string.IsNullOrWhiteSpace(config.Title)
            ? MultiCameraPortUtility.GetDefaultTitleForPort(config.Port)
            : config.Title.Trim();

        // Camera identity color-coded pill badge (LEFT :12346 / HEAD :12345 / RIGHT :12347).
        GameObject badgeObj = CreateUiObject("CameraBadgePill", headerObj.transform);
        RectTransform badgeRect = badgeObj.GetComponent<RectTransform>();
        badgeRect.anchorMin = new Vector2(0f, 0.5f);
        badgeRect.anchorMax = new Vector2(0f, 0.5f);
        badgeRect.pivot = new Vector2(0f, 0.5f);
        badgeRect.anchoredPosition = new Vector2(12f, 0f);
        badgeRect.sizeDelta = new Vector2(158f, 36f);
        Image badgeBg = badgeObj.AddComponent<Image>();
        badgeBg.sprite = pillSprite;
        badgeBg.type = Image.Type.Sliced;
        badgeBg.color = SpatialUiStyle.WithAlpha(accentColor, 0.22f);
        badgeBg.raycastTarget = false;

        GameObject badgeDotObj = CreateUiObject("BadgeDot", badgeObj.transform);
        RectTransform badgeDotRect = badgeDotObj.GetComponent<RectTransform>();
        badgeDotRect.anchorMin = new Vector2(0f, 0.5f);
        badgeDotRect.anchorMax = new Vector2(0f, 0.5f);
        badgeDotRect.pivot = new Vector2(0f, 0.5f);
        badgeDotRect.anchoredPosition = new Vector2(12f, 0f);
        badgeDotRect.sizeDelta = new Vector2(12f, 12f);
        Image badgeDot = badgeDotObj.AddComponent<Image>();
        badgeDot.sprite = circleSprite;
        badgeDot.color = accentColor;
        badgeDot.raycastTarget = false;

        GameObject badgeTextObj = CreateUiObject("BadgeLabel", badgeObj.transform);
        RectTransform badgeTextRect = badgeTextObj.GetComponent<RectTransform>();
        badgeTextRect.anchorMin = new Vector2(0f, 0f);
        badgeTextRect.anchorMax = new Vector2(1f, 1f);
        badgeTextRect.offsetMin = new Vector2(30f, 0f);
        badgeTextRect.offsetMax = new Vector2(-8f, 0f);
        Text badgeText = badgeTextObj.AddComponent<Text>();
        badgeText.font = font;
        badgeText.fontSize = 18;
        badgeText.fontStyle = FontStyle.Bold;
        badgeText.color = Color.Lerp(accentColor, Color.white, 0.35f);
        badgeText.alignment = TextAnchor.MiddleLeft;
        badgeText.horizontalOverflow = HorizontalWrapMode.Overflow;
        badgeText.raycastTarget = false;
        badgeText.text = $"{badgeTitle} :{config.Port}";

        // Compact status indicator dot (green when playing, muted when waiting, red on no signal).
        GameObject statusDotObj = CreateUiObject("StatusDot", headerObj.transform);
        RectTransform statusDotRect = statusDotObj.GetComponent<RectTransform>();
        statusDotRect.anchorMin = new Vector2(0f, 0.5f);
        statusDotRect.anchorMax = new Vector2(0f, 0.5f);
        statusDotRect.pivot = new Vector2(0f, 0.5f);
        statusDotRect.anchoredPosition = new Vector2(180f, 0f);
        statusDotRect.sizeDelta = new Vector2(10f, 10f);
        Image statusDot = statusDotObj.AddComponent<Image>();
        statusDot.sprite = circleSprite;
        statusDot.color = SpatialUiStyle.StatusWaitingDotColor;
        statusDot.raycastTarget = false;

        // Concise status label (non-raycastable so updates during playback never disturb raycasts).
        GameObject titleObj = CreateUiObject("TitleText", headerObj.transform);
        RectTransform titleRect = titleObj.GetComponent<RectTransform>();
        titleRect.anchorMin = new Vector2(0f, 0f);
        titleRect.anchorMax = new Vector2(1f, 1f);
        titleRect.offsetMin = new Vector2(198f, 4f);
        titleRect.offsetMax = new Vector2(-HeaderButtonsZoneWidthPx, -4f);
        Text statusText = titleObj.AddComponent<Text>();
        statusText.font = font;
        statusText.fontSize = 20;
        statusText.fontStyle = FontStyle.Normal;
        statusText.color = SpatialUiStyle.StatusWaitingTextColor;
        statusText.alignment = TextAnchor.MiddleLeft;
        statusText.horizontalOverflow = HorizontalWrapMode.Overflow;
        statusText.verticalOverflow = VerticalWrapMode.Truncate;
        statusText.raycastTarget = false;
        statusText.text = RemoteCameraWindow.FormatStatusText(config.Title, config.Port, "Waiting");

        // Opaque sharp-cornered video viewport strictly below Header (0 overlap, 0 mask, 0 crop).
        GameObject videoViewportObj = CreateUiObject("VideoViewport", frameObj.transform);
        RectTransform videoViewportRect = videoViewportObj.GetComponent<RectTransform>();
        videoViewportRect.anchorMin = new Vector2(0f, 0f);
        videoViewportRect.anchorMax = new Vector2(1f, 1f);
        videoViewportRect.offsetMin = new Vector2(WindowPaddingPx, WindowPaddingPx);
        videoViewportRect.offsetMax = new Vector2(-WindowPaddingPx, -(HeaderHeightPx + WindowPaddingPx));
        Image videoViewportBg = videoViewportObj.AddComponent<Image>();
        videoViewportBg.sprite = null;
        videoViewportBg.type = Image.Type.Simple;
        videoViewportBg.color = SpatialUiStyle.VideoViewportBackgroundColor;
        videoViewportBg.raycastTarget = true;
        FloatingWindowPointerDragger viewportDragger = AttachDragger(videoViewportObj, root.transform, grab, visualState);
        AttachHoverRelay(videoViewportObj, visualState);

        // 100% opaque, unobstructed, aspect-fit RawImage inside VideoViewport.
        GameObject videoObj = CreateUiObject("VideoImage", videoViewportObj.transform);
        StretchFill(videoObj.GetComponent<RectTransform>());
        RawImage rawImage = videoObj.AddComponent<RawImage>();
        rawImage.color = Color.white;
        rawImage.material = null;
        rawImage.uvRect = new Rect(0f, 0f, 1f, 1f);
        rawImage.raycastTarget = true;
        rawImage.enabled = false;
        AspectRatioFitter aspectRatioFitter = videoObj.AddComponent<AspectRatioFitter>();
        aspectRatioFitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
        aspectRatioFitter.aspectRatio = config.Width > 0 && config.Height > 0
            ? (float)config.Width / config.Height
            : VideoWidthPx / VideoHeightPx;
        FloatingWindowPointerDragger videoDragger = AttachDragger(videoObj, root.transform, grab, visualState);
        AttachHoverRelay(videoObj, visualState);

        // Non-interactive URDF calibration overlay: sibling of VideoImage that mirrors its
        // aspect-fit rect exactly (0 crop, 0 offset) and never intercepts raycasts.
        GameObject overlayObj = CreateUiObject("CalibrationOverlay", videoViewportObj.transform);
        StretchFill(overlayObj.GetComponent<RectTransform>());
        CalibrationOverlayGraphic overlayGraphic = overlayObj.AddComponent<CalibrationOverlayGraphic>();
        overlayGraphic.raycastTarget = false;
        overlayGraphic.TrackedVideoRect = videoObj.GetComponent<RectTransform>();
        overlayGraphic.SyncToTrackedRect();

        // URDF silhouette overlay (unified outline + light tint RenderTexture from UrdfMeshOverlayRenderer). Child
        // of the overlay graphic -> identical aspect-fit rect as VideoImage; never a raycast target.
        GameObject meshOverlayObj = CreateUiObject("UrdfMeshOverlay", overlayObj.transform);
        StretchFill(meshOverlayObj.GetComponent<RectTransform>());
        RawImage meshOverlayImage = meshOverlayObj.AddComponent<RawImage>();
        meshOverlayImage.color = Color.white;
        meshOverlayImage.material = null;
        meshOverlayImage.uvRect = new Rect(0f, 0f, 1f, 1f);
        meshOverlayImage.raycastTarget = false;
        meshOverlayImage.texture = null;
        meshOverlayImage.enabled = false;

        // Arm centerlines + active joint markers: last child of the overlay -> drawn above the silhouette; never a
        // raycast target (dragging the window through the video keeps working).
        GameObject jointMarkerObj = CreateUiObject("UrdfJointMarkers", overlayObj.transform);
        StretchFill(jointMarkerObj.GetComponent<RectTransform>());
        UrdfJointMarkerGraphic jointMarkerGraphic = jointMarkerObj.AddComponent<UrdfJointMarkerGraphic>();
        jointMarkerGraphic.raycastTarget = false;

        // Non-interactive 5x5 calibration QA heatmap overlay: sibling after CalibrationOverlay
        // and below NoSignalOverlay, 1:1 mirrored to VideoImage, disabled (0 draw cost) when idle.
        GameObject heatmapObj = CreateUiObject("CalibrationHeatmap", videoViewportObj.transform);
        StretchFill(heatmapObj.GetComponent<RectTransform>());
        CalibrationHeatmapGraphic heatmapGraphic = heatmapObj.AddComponent<CalibrationHeatmapGraphic>();
        heatmapGraphic.raycastTarget = false;
        heatmapGraphic.TrackedVideoRect = videoObj.GetComponent<RectTransform>();
        heatmapGraphic.SyncToTrackedRect();
        heatmapGraphic.enabled = false;

        // Opaque No-Signal placeholder shown when waiting or after stream timeout/disconnect
        // so operators are never misled by a frozen stale frame.
        GameObject noSignalObj = CreateUiObject("NoSignalOverlay", videoViewportObj.transform);
        StretchFill(noSignalObj.GetComponent<RectTransform>());
        Image noSignalBg = noSignalObj.AddComponent<Image>();
        noSignalBg.sprite = null;
        noSignalBg.type = Image.Type.Simple;
        noSignalBg.color = SpatialUiStyle.NoSignalBackgroundColor;
        noSignalBg.raycastTarget = false;

        GameObject noSignalTextObj = CreateUiObject("NoSignalText", noSignalObj.transform);
        StretchFill(noSignalTextObj.GetComponent<RectTransform>());
        Text noSignalText = noSignalTextObj.AddComponent<Text>();
        noSignalText.font = font;
        noSignalText.fontSize = 28;
        noSignalText.fontStyle = FontStyle.Bold;
        noSignalText.color = SpatialUiStyle.NoSignalTextColor;
        noSignalText.alignment = TextAnchor.MiddleCenter;
        noSignalText.raycastTarget = false;
        noSignalText.text = RemoteCameraWindow.FormatNoSignalOverlayText(config.Port, "WAITING");

        // Strictly outward-only sharp rectangular highlight border (never encroaches inward on video pixels).
        GameObject borderObj = CreateUiObject("BorderOverlay", canvasObj.transform);
        RectTransform borderRect = borderObj.GetComponent<RectTransform>();
        borderRect.anchorMin = Vector2.zero;
        borderRect.anchorMax = Vector2.one;
        borderRect.offsetMin = new Vector2(-OuterBorderThicknessPx, -OuterBorderThicknessPx);
        borderRect.offsetMax = new Vector2(OuterBorderThicknessPx, OuterBorderThicknessPx);
        Image borderImg = borderObj.AddComponent<Image>();
        borderImg.sprite = sharpBorderSprite;
        borderImg.type = Image.Type.Sliced;
        borderImg.fillCenter = false;
        borderImg.color = SpatialUiStyle.BorderIdleColor;
        borderImg.raycastTarget = false;
        visualState.BorderImage = borderImg;

        // Modern XR bottom grab handle pill (visionOS / PICO OS style) below the card.
        GameObject handleBarObj = CreateUiObject("GrabHandleBar", canvasObj.transform);
        RectTransform handleBarRect = handleBarObj.GetComponent<RectTransform>();
        handleBarRect.anchorMin = new Vector2(0.5f, 0f);
        handleBarRect.anchorMax = new Vector2(0.5f, 0f);
        handleBarRect.pivot = new Vector2(0.5f, 0.5f);
        handleBarRect.anchoredPosition = new Vector2(0f, -GrabHandleOffsetBelowCardPx);
        handleBarRect.sizeDelta = new Vector2(GrabHandleHitWidthPx, GrabHandleHitHeightPx);
        Image handleHitArea = handleBarObj.AddComponent<Image>();
        handleHitArea.color = new Color(0f, 0f, 0f, 0.001f);
        handleHitArea.raycastTarget = true;
        FloatingWindowPointerDragger handleDragger = AttachDragger(handleBarObj, root.transform, grab, visualState);
        AttachHoverRelay(handleBarObj, visualState);

        GameObject handlePillObj = CreateUiObject("GrabHandlePill", handleBarObj.transform);
        RectTransform handlePillRect = handlePillObj.GetComponent<RectTransform>();
        handlePillRect.anchorMin = new Vector2(0.5f, 0.5f);
        handlePillRect.anchorMax = new Vector2(0.5f, 0.5f);
        handlePillRect.pivot = new Vector2(0.5f, 0.5f);
        handlePillRect.anchoredPosition = Vector2.zero;
        handlePillRect.sizeDelta = new Vector2(GrabHandlePillWidthPx, GrabHandlePillHeightPx);
        Image handlePillImg = handlePillObj.AddComponent<Image>();
        handlePillImg.sprite = pillSprite;
        handlePillImg.type = Image.Type.Sliced;
        handlePillImg.color = SpatialUiStyle.HandleIdleColor;
        handlePillImg.raycastTarget = false;
        visualState.GrabHandlePillImage = handlePillImg;

        // External calibration bar strictly below the card (outside Frame/VideoViewport, left of the
        // grab handle): [URDF ON/OFF] toggle + calibration version / verify badge.
        GameObject calibBarObj = CreateUiObject("CalibBar", canvasObj.transform);
        RectTransform calibBarRect = calibBarObj.GetComponent<RectTransform>();
        calibBarRect.anchorMin = new Vector2(0f, 0f);
        calibBarRect.anchorMax = new Vector2(0f, 0f);
        calibBarRect.pivot = new Vector2(0f, 1f);
        calibBarRect.anchoredPosition = new Vector2(0f, -CalibBarGapBelowCardPx);
        calibBarRect.sizeDelta = new Vector2(CalibBarWidthPx, CalibBarHeightPx);

        GameObject calibBadgeObj = CreateUiObject("CalibBadge", calibBarObj.transform);
        RectTransform calibBadgeRect = calibBadgeObj.GetComponent<RectTransform>();
        calibBadgeRect.anchorMin = new Vector2(0f, 0f);
        calibBadgeRect.anchorMax = new Vector2(1f, 1f);
        calibBadgeRect.offsetMin = new Vector2(180f, 0f);
        calibBadgeRect.offsetMax = new Vector2(0f, 0f);
        Text calibBadgeText = calibBadgeObj.AddComponent<Text>();
        calibBadgeText.font = font;
        calibBadgeText.fontSize = 16;
        calibBadgeText.fontStyle = FontStyle.Bold;
        calibBadgeText.color = SpatialUiStyle.StatusWaitingTextColor;
        calibBadgeText.alignment = TextAnchor.MiddleLeft;
        calibBadgeText.horizontalOverflow = HorizontalWrapMode.Wrap;
        calibBadgeText.verticalOverflow = VerticalWrapMode.Truncate;
        calibBadgeText.resizeTextForBestFit = true;
        calibBadgeText.resizeTextMinSize = 10;
        calibBadgeText.resizeTextMaxSize = 16;
        calibBadgeText.raycastTarget = false;
        calibBadgeText.text = CalibrationOverlayController.BadgeNotAvailable;

        // Wire RemoteCameraWindow component. Disable FollowHead immediately and
        // re-apply the requested world pose because RemoteCameraWindow.Awake()
        // snaps FollowHead windows to Camera.main on AddComponent.
        RemoteCameraWindow window = root.AddComponent<RemoteCameraWindow>();
        window.RemoteCameraImage = rawImage;
        window.VideoAspectRatioFitter = aspectRatioFitter;
        window.VideoViewportRect = videoViewportRect;
        window.NoSignalOverlay = noSignalObj;
        window.NoSignalLabel = noSignalText;
        window.CalibrationHeatmap = heatmapGraphic;
        window.StatusLabel = statusText;
        window.StatusDotImage = statusDot;
        window.ConfigureFloating(config.StreamId, config.Title, config.Port);
        window.ApplyVideoAspectRatio(config.Width, config.Height);
        window.NotifyLegacyPcCamera = config.NotifyLegacyPcCamera;

        frameDragger.Window = window;
        headerDragger.Window = window;
        viewportDragger.Window = window;
        videoDragger.Window = window;
        handleDragger.Window = window;

        root.transform.position = worldPosition;
        root.transform.rotation = worldRotation;
        root.transform.localScale = Vector3.one;

        // Header action buttons: [Lock], [Pin], [-], [+], [Reset], [X].
        Button lockBtn = CreateHeaderButton(
            "LockBtn",
            headerObj.transform,
            font,
            roundedSprite,
            "Lock",
            new Vector2(-302f, 0f),
            new Vector2(74f, 40f),
            SpatialUiStyle.ButtonNeutralColor,
            () => window.ToggleLock(),
            out Image lockBtnImg,
            out Text lockBtnTxt);
        visualState.LockButtonImage = lockBtnImg;
        visualState.LockButtonLabel = lockBtnTxt;

        Button followBtn = CreateHeaderButton(
            "FollowBtn",
            headerObj.transform,
            font,
            roundedSprite,
            "Pin",
            new Vector2(-222f, 0f),
            new Vector2(74f, 40f),
            SpatialUiStyle.ButtonNeutralColor,
            () => window.ToggleSmoothFollow(),
            out Image followBtnImg,
            out Text followBtnTxt);
        visualState.FollowButtonImage = followBtnImg;
        visualState.FollowButtonLabel = followBtnTxt;

        CreateHeaderButton(
            "ScaleDownBtn",
            headerObj.transform,
            font,
            roundedSprite,
            "-",
            new Vector2(-176f, 0f),
            new Vector2(40f, 40f),
            SpatialUiStyle.ButtonNeutralColor,
            () =>
            {
                AdjustWindowScale(root.transform, -ScaleStep);
                onLayoutChanged?.Invoke(window);
            },
            out _,
            out _);

        CreateHeaderButton(
            "ScaleUpBtn",
            headerObj.transform,
            font,
            roundedSprite,
            "+",
            new Vector2(-130f, 0f),
            new Vector2(40f, 40f),
            SpatialUiStyle.ButtonNeutralColor,
            () =>
            {
                AdjustWindowScale(root.transform, ScaleStep);
                onLayoutChanged?.Invoke(window);
            },
            out _,
            out _);

        CreateHeaderButton(
            "ResetPoseBtn",
            headerObj.transform,
            font,
            roundedSprite,
            "Reset",
            new Vector2(-62f, 0f),
            new Vector2(62f, 40f),
            SpatialUiStyle.ButtonAccentColor,
            () => onRecenterRequested?.Invoke(window),
            out _,
            out _);

        CreateHeaderButton(
            "CloseBtn",
            headerObj.transform,
            font,
            roundedSprite,
            "X",
            new Vector2(-12f, 0f),
            new Vector2(44f, 40f),
            SpatialUiStyle.ButtonDangerColor,
            () => window.OnCloseBtn(),
            out _,
            out _);

        Button skeletonBtn = CreateHeaderButton(
            "SkeletonToggleBtn",
            calibBarObj.transform,
            font,
            roundedSprite,
            "URDF ON",
            Vector2.zero,
            new Vector2(96f, 36f),
            SpatialUiStyle.ButtonAccentColor,
            CalibrationOverlayController.ToggleSkeleton,
            out Image skeletonBtnImg,
            out Text skeletonBtnTxt);
        RectTransform skeletonBtnRect = skeletonBtn.GetComponent<RectTransform>();
        skeletonBtnRect.anchorMin = new Vector2(0f, 0.5f);
        skeletonBtnRect.anchorMax = new Vector2(0f, 0.5f);
        skeletonBtnRect.pivot = new Vector2(0f, 0.5f);
        skeletonBtnRect.anchoredPosition = Vector2.zero;
        skeletonBtnTxt.fontSize = 16;

        Button qaToggleBtn = CreateHeaderButton(
            "QaToggleBtn",
            calibBarObj.transform,
            font,
            roundedSprite,
            "QA ON",
            Vector2.zero,
            new Vector2(74f, 36f),
            SpatialUiStyle.ButtonSuccessColor,
            CalibrationLiveQaManager.ToggleQaOverlay,
            out Image qaBtnImg,
            out Text qaBtnTxt);
        RectTransform qaBtnRect = qaToggleBtn.GetComponent<RectTransform>();
        qaBtnRect.anchorMin = new Vector2(0f, 0.5f);
        qaBtnRect.anchorMax = new Vector2(0f, 0.5f);
        qaBtnRect.pivot = new Vector2(0f, 0.5f);
        qaBtnRect.anchoredPosition = new Vector2(100f, 0f);
        qaBtnTxt.fontSize = 16;
        CalibrationQaToggleButtonView qaToggleView = qaToggleBtn.gameObject.AddComponent<CalibrationQaToggleButtonView>();
        qaToggleView.ButtonImage = qaBtnImg;
        qaToggleView.ButtonLabel = qaBtnTxt;
        qaToggleView.Initialize();

        CalibrationOverlayController overlayController = root.AddComponent<CalibrationOverlayController>();
        overlayController.Window = window;
        overlayController.Overlay = overlayGraphic;
        overlayController.MeshImage = meshOverlayImage;
        overlayController.JointMarkers = jointMarkerGraphic;
        overlayController.BadgeLabel = calibBadgeText;
        overlayController.ToggleLabel = skeletonBtnTxt;
        overlayController.ToggleImage = skeletonBtnImg;
        overlayController.Initialize();

        visualState.Bind(window, grab);
        SetLayerRecursively(root, uiLayer);
        return window;
    }

    private static FloatingWindowPointerDragger AttachDragger(
        GameObject target,
        Transform rootTransform,
        XRGrabInteractable grab,
        FloatingWindowVisualState visualState)
    {
        FloatingWindowPointerDragger dragger = target.AddComponent<FloatingWindowPointerDragger>();
        dragger.TargetRoot = rootTransform;
        dragger.GrabInteractable = grab;
        if (visualState != null)
        {
            dragger.OnDragStarted += () => visualState.SetPointerDragging(true);
            dragger.OnDragEnded += () => visualState.SetPointerDragging(false);
        }
        return dragger;
    }

    private static void AttachHoverRelay(GameObject target, FloatingWindowVisualState visualState)
    {
        FloatingWindowHoverRelay relay = target.AddComponent<FloatingWindowHoverRelay>();
        relay.VisualState = visualState;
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

        float next = Mathf.Clamp(
            root.localScale.x + delta,
            MultiCameraLayoutStore.MinScaleMultiplier,
            MultiCameraLayoutStore.MaxScaleMultiplier);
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
        Sprite backgroundSprite,
        string label,
        Vector2 anchoredPosition,
        Vector2 size,
        Color color,
        Action onClick,
        out Image buttonImage,
        out Text buttonText)
    {
        GameObject btnObj = CreateUiObject(name, parent);
        RectTransform rect = btnObj.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(1f, 0.5f);
        rect.anchorMax = new Vector2(1f, 0.5f);
        rect.pivot = new Vector2(1f, 0.5f);
        rect.anchoredPosition = anchoredPosition;
        rect.sizeDelta = size;

        buttonImage = btnObj.AddComponent<Image>();
        buttonImage.sprite = backgroundSprite;
        buttonImage.type = Image.Type.Sliced;
        buttonImage.color = color;
        buttonImage.raycastTarget = true;

        Button button = btnObj.AddComponent<Button>();
        button.targetGraphic = buttonImage;
        if (onClick != null)
        {
            button.onClick.AddListener(() => onClick.Invoke());
        }

        GameObject textObj = CreateUiObject("Label", btnObj.transform);
        StretchFill(textObj.GetComponent<RectTransform>());
        buttonText = textObj.AddComponent<Text>();
        buttonText.font = font;
        buttonText.fontSize = 19;
        buttonText.fontStyle = FontStyle.Bold;
        buttonText.color = Color.white;
        buttonText.alignment = TextAnchor.MiddleCenter;
        buttonText.text = label;
        buttonText.raycastTarget = false;

        return button;
    }
}
