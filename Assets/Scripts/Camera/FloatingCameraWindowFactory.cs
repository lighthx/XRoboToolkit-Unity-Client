using System;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.UI;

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

        GameObject root = new GameObject($"FloatingCameraWindow_{config.Port}");
        if (parent != null)
        {
            root.transform.SetParent(parent, false);
        }
        root.transform.position = worldPosition;
        root.transform.rotation = worldRotation;
        root.transform.localScale = Vector3.one;

        // Physics + XRGrabInteractable for 6DoF ray/hand grabbing.
        Rigidbody rb = root.AddComponent<Rigidbody>();
        rb.useGravity = false;
        rb.isKinematic = true;

        // Place the grab collider over the video display region so grabbing
        // anywhere on the video drags the window without blocking clicks on the
        // top header buttons.
        BoxCollider grabCollider = root.AddComponent<BoxCollider>();
        float videoWidthMeters = VideoWidthPx * CanvasScale;
        float videoHeightMeters = VideoHeightPx * CanvasScale;
        float headerMeters = HeaderHeightPx * CanvasScale;
        grabCollider.size = new Vector3(videoWidthMeters, videoHeightMeters, 0.02f);
        grabCollider.center = new Vector3(0f, -headerMeters * 0.5f, 0.005f);

        XRGrabInteractable grab = root.AddComponent<XRGrabInteractable>();
        grab.movementType = XRBaseInteractable.MovementType.Instantaneous;
        grab.trackPosition = true;
        grab.trackRotation = true;
        grab.throwOnDetach = false;
        grab.useDynamicAttach = true;
        grab.colliders.Clear();
        grab.colliders.Add(grabCollider);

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
        headerBg.raycastTarget = true;

        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        // Status / title label.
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
        statusText.raycastTarget = false;
        statusText.text = $"{config.Title}  [Listening :{config.Port}]";

        // Video RawImage area.
        GameObject videoObj = CreateUiObject("VideoImage", frameObj.transform);
        RectTransform videoRect = videoObj.GetComponent<RectTransform>();
        videoRect.anchorMin = new Vector2(0f, 0f);
        videoRect.anchorMax = new Vector2(1f, 1f);
        videoRect.offsetMin = new Vector2(WindowPaddingPx, WindowPaddingPx);
        videoRect.offsetMax = new Vector2(-WindowPaddingPx, -(HeaderHeightPx + WindowPaddingPx));
        RawImage rawImage = videoObj.AddComponent<RawImage>();
        rawImage.color = Color.white;
        rawImage.raycastTarget = false;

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

        return window;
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
