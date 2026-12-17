using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>
/// Allows dragging a WorldSpace floating window with XR UI Press (Trigger / pinch)
/// via TrackedDeviceGraphicRaycaster in addition to XRGrabInteractable (Grip / Select).
/// </summary>
public sealed class FloatingWindowPointerDragger
    : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
{
    private const float MinDragDistanceMeters = 0.35f;
    private const float MaxDragDistanceMeters = 4.5f;

    public Transform TargetRoot;
    public XRGrabInteractable GrabInteractable;
    public Action OnDragStarted;

    private bool _dragging;
    private float _dragDistance;
    private Vector3 _positionOffset;

    public void OnBeginDrag(PointerEventData eventData)
    {
        if (TargetRoot == null || (GrabInteractable != null && GrabInteractable.isSelected))
        {
            return;
        }

        if (!TryGetPointerRay(eventData, out Vector3 origin, out Vector3 direction))
        {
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
        _dragging = true;
        OnDragStarted?.Invoke();
    }

    public void OnDrag(PointerEventData eventData)
    {
        if (!_dragging || TargetRoot == null)
        {
            return;
        }

        if (GrabInteractable != null && GrabInteractable.isSelected)
        {
            _dragging = false;
            return;
        }

        if (!TryGetPointerRay(eventData, out Vector3 origin, out Vector3 direction))
        {
            return;
        }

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

    public void OnEndDrag(PointerEventData eventData)
    {
        _dragging = false;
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
        BoxCollider grabCollider = root.AddComponent<BoxCollider>();
        float videoWidthMeters = VideoWidthPx * CanvasScale;
        float videoHeightMeters = VideoHeightPx * CanvasScale;
        float headerMeters = HeaderHeightPx * CanvasScale;
        float windowWidthMeters = WindowWidthPx * CanvasScale;
        float windowHeightMeters = WindowHeightPx * CanvasScale;
        grabCollider.size = new Vector3(videoWidthMeters, videoHeightMeters, 0.02f);
        grabCollider.center = new Vector3(0f, -headerMeters * 0.5f, 0.005f);

        BoxCollider titleGrabCollider = root.AddComponent<BoxCollider>();
        float buttonsZoneMeters = 260f * CanvasScale;
        float titleWidthMeters = Mathf.Max(0.1f, windowWidthMeters - buttonsZoneMeters);
        titleGrabCollider.size = new Vector3(titleWidthMeters, headerMeters, 0.02f);
        titleGrabCollider.center = new Vector3(
            -buttonsZoneMeters * 0.5f,
            (windowHeightMeters - headerMeters) * 0.5f,
            0.005f);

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
            typeof(TrackedDeviceGraphicRaycaster));
        canvasObj.transform.SetParent(root.transform, false);
        canvasObj.transform.localPosition = Vector3.zero;
        canvasObj.transform.localRotation = Quaternion.identity;
        canvasObj.transform.localScale = Vector3.one * CanvasScale;

        Canvas canvas = canvasObj.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = Camera.main;

        RectTransform canvasRect = canvasObj.GetComponent<RectTransform>();
        canvasRect.sizeDelta = new Vector2(WindowWidthPx, WindowHeightPx);
        canvasRect.pivot = new Vector2(0.5f, 0.5f);

        CanvasScaler scaler = canvasObj.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        scaler.dynamicPixelsPerUnit = 10f;

        // Outer frame background.
        GameObject frameObj = CreateUiObject("Frame", canvasObj.transform);
        StretchFill(frameObj.GetComponent<RectTransform>());
        Image frameBg = frameObj.AddComponent<Image>();
        frameBg.color = new Color(0.08f, 0.10f, 0.14f, 0.92f);
        frameBg.raycastTarget = false;

        // Top header bar (non-grab zone with title + action buttons).
        GameObject headerObj = CreateUiObject("Header", frameObj.transform);
        RectTransform headerRect = headerObj.GetComponent<RectTransform>();
        headerRect.anchorMin = new Vector2(0f, 1f);
        headerRect.anchorMax = new Vector2(1f, 1f);
        headerRect.pivot = new Vector2(0.5f, 1f);
        headerRect.anchoredPosition = Vector2.zero;
        headerRect.sizeDelta = new Vector2(0f, HeaderHeightPx);
        Image headerBg = headerObj.AddComponent<Image>();
        headerBg.color = new Color(0.13f, 0.17f, 0.24f, 0.96f);
        headerBg.raycastTarget = false;

        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        // Status / title label (draggable with Trigger via FloatingWindowPointerDragger).
        GameObject titleObj = CreateUiObject("TitleText", headerObj.transform);
        RectTransform titleRect = titleObj.GetComponent<RectTransform>();
        titleRect.anchorMin = new Vector2(0f, 0f);
        titleRect.anchorMax = new Vector2(1f, 1f);
        titleRect.offsetMin = new Vector2(18f, 4f);
        titleRect.offsetMax = new Vector2(-260f, -4f);
        Text statusText = titleObj.AddComponent<Text>();
        statusText.font = font;
        statusText.fontSize = 26;
        statusText.color = Color.white;
        statusText.alignment = TextAnchor.MiddleLeft;
        statusText.horizontalOverflow = HorizontalWrapMode.Overflow;
        statusText.verticalOverflow = VerticalWrapMode.Truncate;
        statusText.raycastTarget = true;
        statusText.text = $"{config.Title}  [Listening :{config.Port}]";
        FloatingWindowPointerDragger titleDragger = titleObj.AddComponent<FloatingWindowPointerDragger>();
        titleDragger.TargetRoot = root.transform;
        titleDragger.GrabInteractable = grab;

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
        window.ConfigureFloating(config.StreamId, config.Title);
        window.NotifyLegacyPcCamera = config.NotifyLegacyPcCamera;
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
