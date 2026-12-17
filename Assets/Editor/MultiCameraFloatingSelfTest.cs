using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.UI;

public static class MultiCameraFloatingSelfTest
{
    [MenuItem("Tools/Validation/Multi-Camera Floating Self-Test")]
    public static void Run()
    {
        try
        {
            AssertDefaultPortsAndLabels();
            AssertPortParsing();
            AssertPortAllocation();
            AssertSpawnPoseArc();
            AssertStatusLabelFormatting();
            AssertMultiInstanceDecoderLifecycle();
            AssertLayoutPersistence();
            AssertFloatingWindowFactory();
            AssertZeroOverlapExternalChrome();
            AssertDynamicAspectRatioFit();
            AssertOpaqueRawVideoAndSignalLossClearsStaleFrame();
            AssertLockDisablesGrabAndDrag();
            AssertFollowPinMode();
            AssertResetAllClearsOffsetsAndRestoresFan();
            Debug.Log("MULTI_CAMERA_FLOATING_SELF_TEST=PASS");
        }
        catch (Exception exception)
        {
            throw new BuildFailedException(
                $"Multi-camera floating self-test failed: {exception}");
        }
    }

    private static void AssertDefaultPortsAndLabels()
    {
        List<int> defaults = MultiCameraPortUtility.ParsePorts(MultiCameraPortUtility.DefaultPortsCsv);
        if (defaults.Count != 3 ||
            defaults[0] != MultiCameraPortUtility.LeftCameraPort ||
            defaults[1] != MultiCameraPortUtility.HeadCameraPort ||
            defaults[2] != MultiCameraPortUtility.RightCameraPort)
        {
            throw new InvalidOperationException(
                $"Expected default ports [12346,12345,12347] (LEFT,HEAD,RIGHT), got [{string.Join(",", defaults)}]");
        }

        string leftTitle = MultiCameraPortUtility.GetDefaultTitleForPort(12346);
        string headTitle = MultiCameraPortUtility.GetDefaultTitleForPort(12345);
        string rightTitle = MultiCameraPortUtility.GetDefaultTitleForPort(12347);
        if (leftTitle != "LEFT" || headTitle != "HEAD" || rightTitle != "RIGHT")
        {
            throw new InvalidOperationException(
                $"Unexpected default titles: 12346={leftTitle}, 12345={headTitle}, 12347={rightTitle}");
        }

        if (MultiCameraPortUtility.ResolveSlotIndex(12346, 99) != 0 ||
            MultiCameraPortUtility.ResolveSlotIndex(12345, 99) != 1 ||
            MultiCameraPortUtility.ResolveSlotIndex(12347, 99) != 2)
        {
            throw new InvalidOperationException("Canonical Left/Center/Right slot indices are wrong");
        }

        if (!ColorsApproxEqual(SpatialUiStyle.GetCameraAccentColor(12346), SpatialUiStyle.LeftCameraColor) ||
            !ColorsApproxEqual(SpatialUiStyle.GetCameraAccentColor(12345), SpatialUiStyle.HeadCameraColor) ||
            !ColorsApproxEqual(SpatialUiStyle.GetCameraAccentColor(12347), SpatialUiStyle.RightCameraColor))
        {
            throw new InvalidOperationException("Camera identity accent colors do not match LEFT/HEAD/RIGHT mapping");
        }
    }

    private static void AssertStatusLabelFormatting()
    {
        string waitingHead = RemoteCameraWindow.FormatStatusText("HEAD", 12345, "Waiting");
        if (waitingHead != "Waiting :12345")
        {
            throw new InvalidOperationException($"Unexpected waiting label: {waitingHead}");
        }

        string playingLeft = RemoteCameraWindow.FormatStatusText("LEFT", 12346, "14.0 fps");
        if (playingLeft != "14.0 fps")
        {
            throw new InvalidOperationException($"Unexpected playing label: {playingLeft}");
        }

        string playingRight = RemoteCameraWindow.FormatStatusText("RIGHT", 12347, "Playing");
        if (playingRight != "Playing")
        {
            throw new InvalidOperationException($"Unexpected playing label: {playingRight}");
        }

        string stoppedRight = RemoteCameraWindow.FormatStatusText("RIGHT", 12347, "Stopped");
        if (stoppedRight != "Stopped :12347")
        {
            throw new InvalidOperationException($"Unexpected stopped label: {stoppedRight}");
        }

        string noSignalLeft = RemoteCameraWindow.FormatStatusText("LEFT", 12346, "No Signal");
        if (noSignalLeft != "No Signal :12346")
        {
            throw new InvalidOperationException($"Unexpected no-signal label: {noSignalLeft}");
        }
    }

    private static void AssertPortParsing()
    {
        List<int> ports = MultiCameraPortUtility.ParsePorts("12345, 12346;12347 12346 80 70000 abc");
        if (ports.Count != 3 || ports[0] != 12345 || ports[1] != 12346 || ports[2] != 12347)
        {
            throw new InvalidOperationException(
                $"Unexpected parsed ports: [{string.Join(",", ports)}]");
        }

        List<int> capped = MultiCameraPortUtility.ParsePorts("12345,12346,12347,12348,12349");
        if (capped.Count != MultiCameraPortUtility.MaxConcurrentWindows)
        {
            throw new InvalidOperationException(
                $"Expected max {MultiCameraPortUtility.MaxConcurrentWindows} ports, got {capped.Count}");
        }
    }

    private static void AssertPortAllocation()
    {
        int next = MultiCameraPortUtility.AllocateNextPort(new[] { 12345, 12346 });
        if (next != 12347)
        {
            throw new InvalidOperationException($"Expected next port 12347, got {next}");
        }
    }

    private static void AssertSpawnPoseArc()
    {
        int leftSlot = MultiCameraPortUtility.ResolveSlotIndex(12346, 0);
        int centerSlot = MultiCameraPortUtility.ResolveSlotIndex(12345, 1);
        int rightSlot = MultiCameraPortUtility.ResolveSlotIndex(12347, 2);

        MultiCameraPortUtility.ComputeSpawnPose(
            leftSlot, 3, Vector3.zero, Quaternion.identity, out Vector3 leftPos, out _);
        MultiCameraPortUtility.ComputeSpawnPose(
            centerSlot, 3, Vector3.zero, Quaternion.identity, out Vector3 centerPos, out _);
        MultiCameraPortUtility.ComputeSpawnPose(
            rightSlot, 3, Vector3.zero, Quaternion.identity, out Vector3 rightPos, out _);

        if (!(leftPos.x < centerPos.x && centerPos.x < rightPos.x))
        {
            throw new InvalidOperationException(
                $"Expected LEFT(12346) < HEAD(12345) < RIGHT(12347) X placement, got {leftPos.x}, {centerPos.x}, {rightPos.x}");
        }
        if (centerPos.z <= 1.0f)
        {
            throw new InvalidOperationException(
                $"Expected positive forward distance, got z={centerPos.z}");
        }
    }

    private static void AssertMultiInstanceDecoderLifecycle()
    {
        using (MediaDecoder d1 = new MediaDecoder())
        using (MediaDecoder d2 = new MediaDecoder())
        {
            d1.Initialize(101, 1280, 720);
            d1.StartServer(12345, false);
            d2.Initialize(102, 1280, 720);
            d2.StartServer(12346, false);

            if (d1.Port != 12345 || d2.Port != 12346 || !d1.IsInitialized || !d2.IsInitialized)
            {
                throw new InvalidOperationException(
                    $"Decoder instances interfered: d1.Port={d1.Port}, d2.Port={d2.Port}");
            }

            d1.Release();
            if (d1.IsInitialized || !d2.IsInitialized)
            {
                throw new InvalidOperationException(
                    "Releasing decoder 1 must not affect decoder 2");
            }
        }
    }

    private static void AssertLayoutPersistence()
    {
        const int testPort = 12991;
        MultiCameraLayoutStore.ClearLayout(testPort);
        try
        {
            if (MultiCameraLayoutStore.HasSavedLayout(testPort))
            {
                throw new InvalidOperationException("Cleared test layout should not exist");
            }

            Vector3 viewerPos = new Vector3(1.2f, 1.6f, -0.5f);
            Quaternion viewerRot = Quaternion.Euler(15f, 45f, -5f);
            MultiCameraPortUtility.ComputeReferenceAnchor(
                viewerPos,
                viewerRot,
                out Vector3 anchorPos,
                out Quaternion anchorRot);

            Vector3 expectedWorldPos = anchorPos + anchorRot * new Vector3(-0.45f, 0.18f, 1.42f);
            Quaternion expectedWorldRot = anchorRot * Quaternion.Euler(4f, -22f, 0f);
            const float expectedScale = 1.4f;

            MultiCameraPortUtility.WorldToAnchorLocal(
                expectedWorldPos,
                expectedWorldRot,
                anchorPos,
                anchorRot,
                out Vector3 localPos,
                out Quaternion localRot);

            MultiCameraLayoutStore.SaveLayout(testPort, localPos, localRot, expectedScale);

            if (!MultiCameraLayoutStore.HasSavedLayout(testPort))
            {
                throw new InvalidOperationException("Saved layout was not recorded in PlayerPrefs");
            }

            if (!MultiCameraLayoutStore.LoadLayout(testPort, out MultiCameraWindowLayout loaded))
            {
                throw new InvalidOperationException("Failed to load saved layout from PlayerPrefs");
            }

            MultiCameraPortUtility.AnchorLocalToWorld(
                loaded.LocalPosition,
                loaded.LocalRotation,
                anchorPos,
                anchorRot,
                out Vector3 restoredWorldPos,
                out Quaternion restoredWorldRot);

            if (Vector3.Distance(expectedWorldPos, restoredWorldPos) > 0.001f)
            {
                throw new InvalidOperationException(
                    $"Restored position mismatch: expected {expectedWorldPos}, got {restoredWorldPos}");
            }
            if (Quaternion.Angle(expectedWorldRot, restoredWorldRot) > 0.1f)
            {
                throw new InvalidOperationException(
                    $"Restored rotation mismatch: angle diff={Quaternion.Angle(expectedWorldRot, restoredWorldRot)}");
            }
            if (Mathf.Abs(loaded.Scale - expectedScale) > 0.001f)
            {
                throw new InvalidOperationException(
                    $"Restored scale mismatch: expected {expectedScale}, got {loaded.Scale}");
            }
        }
        finally
        {
            MultiCameraLayoutStore.ClearLayout(testPort);
        }
    }

    private static void AssertFloatingWindowFactory()
    {
        MultiCameraStreamConfig config = MultiCameraStreamConfig.CreateDefault(12346);
        Vector3 expectedPos = new Vector3(0.4f, 1.5f, 1.35f);
        RemoteCameraWindow window = FloatingCameraWindowFactory.Create(
            config,
            expectedPos,
            Quaternion.identity,
            null);
        try
        {
            if (window == null || !window.IsFloatingWindow || window.FollowHead)
            {
                throw new InvalidOperationException("Floating window flags not configured");
            }
            if (window.StatusLabel == null || window.StatusLabel.text != "Waiting :12346")
            {
                throw new InvalidOperationException(
                    $"Expected initial status label 'Waiting :12346', got '{window.StatusLabel?.text}'");
            }
            if (window.StatusDotImage == null)
            {
                throw new InvalidOperationException("Floating window StatusDotImage missing");
            }

            window.RefreshStatusLabel("14.0 fps");
            if (window.StatusLabel.text != "14.0 fps")
            {
                throw new InvalidOperationException(
                    $"Expected playing status label '14.0 fps', got '{window.StatusLabel.text}'");
            }
            if (!ColorsApproxEqual(window.StatusDotImage.color, SpatialUiStyle.StatusPlayingDotColor))
            {
                throw new InvalidOperationException("Status dot did not switch to emerald green while playing");
            }

            window.RefreshStatusLabel("Waiting");
            if (window.StatusLabel.text != "Waiting :12346")
            {
                throw new InvalidOperationException(
                    $"Expected restored waiting label 'Waiting :12346', got '{window.StatusLabel.text}'");
            }
            if (Vector3.Distance(window.transform.position, expectedPos) > 0.001f)
            {
                throw new InvalidOperationException(
                    $"Floating window spawn position was overwritten: expected {expectedPos}, got {window.transform.position}");
            }
            if (window.RemoteCameraImage == null)
            {
                throw new InvalidOperationException("Floating window RawImage missing");
            }
            XRGrabInteractable grab = window.GetComponent<XRGrabInteractable>();
            if (grab == null)
            {
                throw new InvalidOperationException("Floating window XRGrabInteractable missing");
            }
            if (window.GetComponent<BoxCollider>() == null || window.GetComponent<Rigidbody>() == null)
            {
                throw new InvalidOperationException("Floating window collider/rigidbody missing");
            }
            int uiLayer = LayerMask.NameToLayer("UI");
            if (uiLayer >= 0 && window.gameObject.layer != uiLayer)
            {
                throw new InvalidOperationException(
                    $"Floating window must be on UI layer ({uiLayer}) to match XRRayInteractor RaycastMask, got {window.gameObject.layer}");
            }
            if (grab.interactionLayers.value == 0 || grab.colliders.Count < 3)
            {
                throw new InvalidOperationException(
                    $"Floating window XRGrabInteractable misconfigured: layers={grab.interactionLayers.value}, colliders={grab.colliders.Count}");
            }
            if (window.RemoteCameraImage.GetComponent<FloatingWindowPointerDragger>() == null)
            {
                throw new InvalidOperationException("Floating window Trigger pointer dragger missing");
            }
            if (!(window.RemoteCameraImage.GetComponent<FloatingWindowPointerDragger>() is IPointerDownHandler))
            {
                throw new InvalidOperationException("FloatingWindowPointerDragger must implement IPointerDownHandler");
            }
            if (window.StatusLabel != null && window.StatusLabel.raycastTarget)
            {
                throw new InvalidOperationException("StatusLabel must not intercept raycasts during playback text updates");
            }
            TrackedDeviceGraphicRaycaster raycaster = window.GetComponentInChildren<TrackedDeviceGraphicRaycaster>(true);
            if (raycaster == null || raycaster.checkFor3DOcclusion)
            {
                throw new InvalidOperationException("Floating window Canvas must have TrackedDeviceGraphicRaycaster with checkFor3DOcclusion=false");
            }
            BoxCollider[] colliders = window.GetComponents<BoxCollider>();
            for (int i = 0; i < colliders.Length; i++)
            {
                float frontZ = colliders[i].center.z - colliders[i].size.z * 0.5f;
                if (frontZ >= -0.01f)
                {
                    throw new InvalidOperationException(
                        $"Grab collider {i} front face ({frontZ:F4}) must sit clearly in front of Canvas (z=0) so UI does not occlude XRGrabInteractable");
                }
            }

            // Strict 0-rounding, 0-mask, outward-border, external-chrome checks.
            Transform frame = window.transform.Find("Canvas/Frame");
            Image frameImg = frame != null ? frame.GetComponent<Image>() : null;
            if (frameImg == null || frameImg.sprite != null || frameImg.type != Image.Type.Simple)
            {
                throw new InvalidOperationException("Card Frame must be a sharp 90-degree rectangle (sprite=null, Image.Type.Simple)");
            }

            Transform header = window.transform.Find("Canvas/Frame/Header");
            Image headerImg = header != null ? header.GetComponent<Image>() : null;
            if (headerImg == null || headerImg.sprite != null || headerImg.type != Image.Type.Simple)
            {
                throw new InvalidOperationException("Header must be a sharp 90-degree rectangle (sprite=null, Image.Type.Simple)");
            }

            Transform videoViewport = window.transform.Find("Canvas/Frame/VideoViewport");
            Image viewportImg = videoViewport != null ? videoViewport.GetComponent<Image>() : null;
            if (viewportImg == null || viewportImg.sprite != null || viewportImg.type != Image.Type.Simple || viewportImg.color.a < 0.999f)
            {
                throw new InvalidOperationException("VideoViewport must be an opaque sharp rectangle with 0 rounding");
            }

            if (window.GetComponentInChildren<Mask>(true) != null ||
                window.GetComponentInChildren<RectMask2D>(true) != null)
            {
                throw new InvalidOperationException("Floating camera window must have ZERO Mask/RectMask2D clipping");
            }

            Transform border = window.transform.Find("Canvas/BorderOverlay");
            Image borderImg = border != null ? border.GetComponent<Image>() : null;
            if (borderImg == null || borderImg.sprite == null || borderImg.fillCenter || borderImg.raycastTarget)
            {
                throw new InvalidOperationException("BorderOverlay must exist with sharp hollow sprite (fillCenter=false) and raycastTarget=false");
            }

            Texture2D borderTex = borderImg.sprite.texture;
            Color32[] borderPixels = borderTex.GetPixels32();
            Color32 cornerPx = borderPixels[0];
            Color32 centerPx = borderPixels[(borderTex.height / 2) * borderTex.width + (borderTex.width / 2)];
            if (cornerPx.a != 255 || centerPx.a != 0)
            {
                throw new InvalidOperationException(
                    $"Sharp border texture must have opaque 90-degree corner (a={cornerPx.a}) and transparent center (a={centerPx.a})");
            }

            Transform badgePill = window.transform.Find("Canvas/Frame/Header/CameraBadgePill");
            Transform badgeDot = window.transform.Find("Canvas/Frame/Header/CameraBadgePill/BadgeDot");
            Transform badgeLabel = window.transform.Find("Canvas/Frame/Header/CameraBadgePill/BadgeLabel");
            if (badgePill == null || badgeDot == null || badgeLabel == null)
            {
                throw new InvalidOperationException("CameraBadgePill / BadgeDot / BadgeLabel hierarchy missing");
            }
            if (!ColorsApproxEqual(badgeDot.GetComponent<Image>().color, SpatialUiStyle.LeftCameraColor))
            {
                throw new InvalidOperationException("LEFT camera badge dot must use cyan-blue #38BDF8");
            }
            if (badgeLabel.GetComponent<Text>().text != "LEFT :12346")
            {
                throw new InvalidOperationException($"Expected 'LEFT :12346' badge label, got '{badgeLabel.GetComponent<Text>().text}'");
            }

            Transform grabHandleBar = window.transform.Find("Canvas/GrabHandleBar");
            Transform grabHandlePill = window.transform.Find("Canvas/GrabHandleBar/GrabHandlePill");
            if (grabHandleBar == null || grabHandlePill == null ||
                grabHandleBar.GetComponent<FloatingWindowPointerDragger>() == null)
            {
                throw new InvalidOperationException("Bottom GrabHandleBar / GrabHandlePill or its dragger is missing");
            }

            string[] requiredButtons = { "LockBtn", "FollowBtn", "ScaleDownBtn", "ScaleUpBtn", "ResetPoseBtn", "CloseBtn" };
            for (int i = 0; i < requiredButtons.Length; i++)
            {
                if (window.transform.Find($"Canvas/Frame/Header/{requiredButtons[i]}") == null)
                {
                    throw new InvalidOperationException($"Header button '{requiredButtons[i]}' missing");
                }
            }

            FloatingWindowVisualState visualState = window.GetComponent<FloatingWindowVisualState>();
            if (visualState == null)
            {
                throw new InvalidOperationException("FloatingWindowVisualState component missing");
            }

            visualState.SetPointerHovered(true);
            if (!ColorsApproxEqual(borderImg.color, SpatialUiStyle.BorderHoverColor))
            {
                throw new InvalidOperationException("BorderOverlay must highlight cyan (#38BDF8) on hover");
            }
            if (!ColorsApproxEqual(grabHandlePill.GetComponent<Image>().color, SpatialUiStyle.HandleActiveColor))
            {
                throw new InvalidOperationException("GrabHandlePill must highlight cyan (#38BDF8) on hover");
            }
            visualState.SetPointerHovered(false);
            if (!ColorsApproxEqual(borderImg.color, SpatialUiStyle.BorderIdleColor))
            {
                throw new InvalidOperationException("BorderOverlay must return to idle color when hover ends");
            }
        }
        finally
        {
            if (window != null)
            {
                UnityEngine.Object.DestroyImmediate(window.gameObject);
            }
        }
    }

    private static void AssertZeroOverlapExternalChrome()
    {
        MultiCameraStreamConfig config = MultiCameraStreamConfig.CreateDefault(12345);
        RemoteCameraWindow window = FloatingCameraWindowFactory.Create(
            config,
            new Vector3(0f, 1.5f, 1.35f),
            Quaternion.identity,
            null);
        try
        {
            Canvas.ForceUpdateCanvases();
            RectTransform canvasRect = window.transform.Find("Canvas").GetComponent<RectTransform>();
            RectTransform frameRect = window.transform.Find("Canvas/Frame").GetComponent<RectTransform>();
            RectTransform headerRect = window.transform.Find("Canvas/Frame/Header").GetComponent<RectTransform>();
            RectTransform viewportRect = window.transform.Find("Canvas/Frame/VideoViewport").GetComponent<RectTransform>();
            RectTransform handleRect = window.transform.Find("Canvas/GrabHandleBar").GetComponent<RectTransform>();
            RectTransform borderRect = window.transform.Find("Canvas/BorderOverlay").GetComponent<RectTransform>();

            Rect frameBounds = GetRectInTargetSpace(frameRect, canvasRect);
            Rect headerBounds = GetRectInTargetSpace(headerRect, canvasRect);
            Rect viewportBounds = GetRectInTargetSpace(viewportRect, canvasRect);
            Rect handleBounds = GetRectInTargetSpace(handleRect, canvasRect);
            Rect borderBounds = GetRectInTargetSpace(borderRect, canvasRect);

            // Header must sit strictly above VideoViewport with zero overlap.
            if (headerBounds.yMin < viewportBounds.yMax - 0.01f)
            {
                throw new InvalidOperationException(
                    $"Header overlaps VideoViewport: header.yMin={headerBounds.yMin:F2}, viewport.yMax={viewportBounds.yMax:F2}");
            }

            // Bottom grab handle must sit strictly below Frame and VideoViewport.
            if (handleBounds.yMax > frameBounds.yMin + 0.01f || handleBounds.yMax > viewportBounds.yMin + 0.01f)
            {
                throw new InvalidOperationException(
                    $"GrabHandleBar overlaps Frame/VideoViewport: handle.yMax={handleBounds.yMax:F2}, frame.yMin={frameBounds.yMin:F2}");
            }

            // All header buttons must stay strictly outside VideoViewport.
            string[] buttonNames = { "LockBtn", "FollowBtn", "ScaleDownBtn", "ScaleUpBtn", "ResetPoseBtn", "CloseBtn" };
            for (int i = 0; i < buttonNames.Length; i++)
            {
                RectTransform btnRect = headerRect.Find(buttonNames[i]).GetComponent<RectTransform>();
                Rect btnBounds = GetRectInTargetSpace(btnRect, canvasRect);
                if (btnBounds.Overlaps(viewportBounds))
                {
                    throw new InvalidOperationException(
                        $"Header button '{buttonNames[i]}' overlaps VideoViewport: btn={btnBounds}, viewport={viewportBounds}");
                }
            }

            // Outward border must expand outside Frame by OuterBorderThicknessPx on all 4 sides,
            // so its inner edge never encroaches into Frame or VideoViewport.
            float t = FloatingCameraWindowFactory.OuterBorderThicknessPx;
            if (Mathf.Abs((frameBounds.xMin - borderBounds.xMin) - t) > 0.1f ||
                Mathf.Abs((borderBounds.xMax - frameBounds.xMax) - t) > 0.1f ||
                Mathf.Abs((frameBounds.yMin - borderBounds.yMin) - t) > 0.1f ||
                Mathf.Abs((borderBounds.yMax - frameBounds.yMax) - t) > 0.1f)
            {
                throw new InvalidOperationException(
                    $"BorderOverlay must expand strictly outward by {t}px: frame={frameBounds}, border={borderBounds}");
            }
        }
        finally
        {
            if (window != null)
            {
                UnityEngine.Object.DestroyImmediate(window.gameObject);
            }
        }
    }

    private static void AssertDynamicAspectRatioFit()
    {
        MultiCameraStreamConfig config = MultiCameraStreamConfig.CreateDefault(12346);
        RemoteCameraWindow window = FloatingCameraWindowFactory.Create(
            config,
            new Vector3(0f, 1.5f, 1.35f),
            Quaternion.identity,
            null);
        try
        {
            Canvas.ForceUpdateCanvases();
            RectTransform viewportRect = window.VideoViewportRect;
            RectTransform videoRect = window.RemoteCameraImage.rectTransform;

            (int w, int h, string label)[] cases =
            {
                (1280, 720, "16:9"),
                (640, 480, "4:3"),
                (2560, 720, "32:9 SBS"),
            };

            for (int i = 0; i < cases.Length; i++)
            {
                int w = cases[i].w;
                int h = cases[i].h;
                string label = cases[i].label;
                float expectedAspect = (float)w / h;

                window.ApplyVideoAspectRatio(w, h);
                Canvas.ForceUpdateCanvases();

                Rect vpBounds = viewportRect.rect;
                Rect vidBounds = videoRect.rect;
                if (vidBounds.width <= 0f || vidBounds.height <= 0f)
                {
                    throw new InvalidOperationException($"VideoImage rect collapsed for {label} ({w}x{h})");
                }

                float actualAspect = vidBounds.width / vidBounds.height;
                if (Mathf.Abs(actualAspect - expectedAspect) > 0.02f)
                {
                    throw new InvalidOperationException(
                        $"Aspect mismatch for {label} ({w}x{h}): expected {expectedAspect:F3}, got {actualAspect:F3} (rect={vidBounds.width:F1}x{vidBounds.height:F1})");
                }

                // Must fit strictly inside VideoViewport (0 crop, 0 overflow).
                if (vidBounds.width > vpBounds.width + 0.5f || vidBounds.height > vpBounds.height + 0.5f)
                {
                    throw new InvalidOperationException(
                        $"VideoImage overflows VideoViewport for {label}: vid={vidBounds.width:F1}x{vidBounds.height:F1}, vp={vpBounds.width:F1}x{vpBounds.height:F1}");
                }

                // UV rect must remain full [0,0,1,1] (never center-cropped).
                if (window.RemoteCameraImage.uvRect != new Rect(0f, 0f, 1f, 1f))
                {
                    throw new InvalidOperationException(
                        $"VideoImage uvRect was cropped for {label}: {window.RemoteCameraImage.uvRect}");
                }
            }
        }
        finally
        {
            if (window != null)
            {
                UnityEngine.Object.DestroyImmediate(window.gameObject);
            }
        }
    }

    private static void AssertOpaqueRawVideoAndSignalLossClearsStaleFrame()
    {
        MultiCameraStreamConfig config = MultiCameraStreamConfig.CreateDefault(12346);
        RemoteCameraWindow window = FloatingCameraWindowFactory.Create(
            config,
            new Vector3(0f, 1.5f, 1.35f),
            Quaternion.identity,
            null);
        try
        {
            // Initial state: Waiting / No Signal, RawImage hidden so no stale/blank frame misleads operator.
            if (window.HasActiveSignal || window.IsPlaying)
            {
                throw new InvalidOperationException("New floating window must start without active signal");
            }
            if (window.RemoteCameraImage.enabled)
            {
                throw new InvalidOperationException("Video RawImage must be hidden while waiting for first frame");
            }
            if (window.NoSignalOverlay == null || !window.NoSignalOverlay.activeSelf)
            {
                throw new InvalidOperationException("NoSignalOverlay must be visible while waiting for signal");
            }
            if (window.NoSignalLabel == null || window.NoSignalLabel.text != "NO SIGNAL\nWAITING :12346")
            {
                throw new InvalidOperationException(
                    $"Unexpected initial NoSignalLabel text: '{window.NoSignalLabel?.text}'");
            }

            // Simulate receiving a 4:3 frame.
            window.NotifyFrameReceived(10.0f, 640, 480);
            if (!window.HasActiveSignal || !window.IsPlaying)
            {
                throw new InvalidOperationException("NotifyFrameReceived must mark signal active and playing");
            }
            if (!window.RemoteCameraImage.enabled)
            {
                throw new InvalidOperationException("Video RawImage must be enabled when signal is active");
            }
            if (!ColorsApproxEqual(window.RemoteCameraImage.color, Color.white, 0.001f))
            {
                throw new InvalidOperationException(
                    $"Video RawImage must render at 100% opaque Color.white, got {window.RemoteCameraImage.color}");
            }
            if (window.NoSignalOverlay.activeSelf)
            {
                throw new InvalidOperationException("NoSignalOverlay must be hidden while live signal is active");
            }
            if (window.CurrentVideoWidth != 640 || window.CurrentVideoHeight != 480)
            {
                throw new InvalidOperationException(
                    $"Expected decoded dimensions 640x480, got {window.CurrentVideoWidth}x{window.CurrentVideoHeight}");
            }

            // Before timeout threshold (2.0s < 2.5s): still active.
            if (window.EvaluateSignalTimeout(12.0f) || !window.HasActiveSignal || !window.RemoteCameraImage.enabled)
            {
                throw new InvalidOperationException("Signal must remain active before SignalLossTimeoutSeconds");
            }

            // After timeout threshold (2.6s >= 2.5s): must clear stale frame and show No Signal.
            if (!window.EvaluateSignalTimeout(12.6f))
            {
                throw new InvalidOperationException("EvaluateSignalTimeout must trigger after SignalLossTimeoutSeconds");
            }
            if (window.HasActiveSignal || window.IsPlaying)
            {
                throw new InvalidOperationException("Window must clear active/playing flags on signal timeout");
            }
            if (window.RemoteCameraImage.enabled)
            {
                throw new InvalidOperationException("Stale video RawImage must be hidden on signal loss");
            }
            if (!window.NoSignalOverlay.activeSelf || window.NoSignalLabel.text != "NO SIGNAL\nWAITING :12346")
            {
                throw new InvalidOperationException("NoSignalOverlay must be shown with WAITING :12346 on signal loss");
            }
            if (window.StatusLabel.text != "No Signal :12346")
            {
                throw new InvalidOperationException($"Expected header status 'No Signal :12346', got '{window.StatusLabel.text}'");
            }
            if (!ColorsApproxEqual(window.StatusDotImage.color, SpatialUiStyle.StatusNoSignalDotColor))
            {
                throw new InvalidOperationException("Status dot must switch to no-signal indicator color on timeout");
            }

            // Simulate stream recovery with SBS resolution.
            window.NotifyFrameReceived(15.0f, 2560, 720);
            if (!window.HasActiveSignal || !window.RemoteCameraImage.enabled || window.NoSignalOverlay.activeSelf)
            {
                throw new InvalidOperationException("Stream recovery must restore live RawImage and hide NoSignalOverlay");
            }
            if (window.CurrentVideoWidth != 2560 || window.CurrentVideoHeight != 720)
            {
                throw new InvalidOperationException(
                    $"Expected recovered decoded dimensions 2560x720, got {window.CurrentVideoWidth}x{window.CurrentVideoHeight}");
            }
        }
        finally
        {
            if (window != null)
            {
                UnityEngine.Object.DestroyImmediate(window.gameObject);
            }
        }
    }

    private static Rect GetRectInTargetSpace(RectTransform source, RectTransform target)
    {
        Vector3[] corners = new Vector3[4];
        source.GetWorldCorners(corners);
        Vector2 min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        Vector2 max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        for (int i = 0; i < 4; i++)
        {
            Vector3 local = target.InverseTransformPoint(corners[i]);
            min.x = Mathf.Min(min.x, local.x);
            min.y = Mathf.Min(min.y, local.y);
            max.x = Mathf.Max(max.x, local.x);
            max.y = Mathf.Max(max.y, local.y);
        }
        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }

    private static void AssertLockDisablesGrabAndDrag()
    {
        MultiCameraStreamConfig config = MultiCameraStreamConfig.CreateDefault(12345);
        RemoteCameraWindow window = FloatingCameraWindowFactory.Create(
            config,
            new Vector3(0f, 1.5f, 1.35f),
            Quaternion.identity,
            null);
        try
        {
            XRGrabInteractable grab = window.GetComponent<XRGrabInteractable>();
            FloatingWindowPointerDragger dragger = window.RemoteCameraImage.GetComponent<FloatingWindowPointerDragger>();
            FloatingWindowVisualState visualState = window.GetComponent<FloatingWindowVisualState>();

            if (window.IsLocked || !grab.enabled || !dragger.CanStartDrag())
            {
                throw new InvalidOperationException("New floating window should start unlocked and draggable");
            }
            if (visualState.LockButtonLabel.text != "Lock")
            {
                throw new InvalidOperationException($"Expected 'Lock' label when unlocked, got '{visualState.LockButtonLabel.text}'");
            }

            window.ToggleLock();
            if (!window.IsLocked || grab.enabled || dragger.CanStartDrag())
            {
                throw new InvalidOperationException("Locking window must disable XRGrabInteractable and pointer dragging");
            }
            if (!ColorsApproxEqual(visualState.BorderImage.color, SpatialUiStyle.BorderLockedColor))
            {
                throw new InvalidOperationException("Locked window border must highlight amber (#F59E0B)");
            }
            if (visualState.LockButtonLabel.text != "Unlock")
            {
                throw new InvalidOperationException($"Expected 'Unlock' label when locked, got '{visualState.LockButtonLabel.text}'");
            }

            window.ToggleLock();
            if (window.IsLocked || !grab.enabled || !dragger.CanStartDrag())
            {
                throw new InvalidOperationException("Unlocking window must re-enable XRGrabInteractable and pointer dragging");
            }
            if (visualState.LockButtonLabel.text != "Lock")
            {
                throw new InvalidOperationException($"Expected 'Lock' label after unlock, got '{visualState.LockButtonLabel.text}'");
            }
        }
        finally
        {
            if (window != null)
            {
                UnityEngine.Object.DestroyImmediate(window.gameObject);
            }
        }
    }

    private static void AssertFollowPinMode()
    {
        MultiCameraStreamConfig config = MultiCameraStreamConfig.CreateDefault(12347);
        Vector3 startPos = new Vector3(0.5f, 1.5f, 1.35f);
        RemoteCameraWindow window = FloatingCameraWindowFactory.Create(
            config,
            startPos,
            Quaternion.identity,
            null);
        try
        {
            FloatingWindowVisualState visualState = window.GetComponent<FloatingWindowVisualState>();
            if (window.SmoothFollowHead || visualState.FollowButtonLabel.text != "Pin")
            {
                throw new InvalidOperationException("Floating window should default to Pin mode");
            }

            window.ToggleSmoothFollow();
            if (!window.SmoothFollowHead || visualState.FollowButtonLabel.text != "Follow")
            {
                throw new InvalidOperationException("Toggling follow must enter Follow mode and update button label");
            }

            Vector3 viewerA = new Vector3(0f, 1.5f, 0f);
            Quaternion rotA = Quaternion.identity;
            window.CaptureFollowOffset(viewerA, rotA);

            Vector3 viewerB = new Vector3(1.0f, 1.5f, 0.5f);
            Quaternion rotB = Quaternion.Euler(0f, 45f, 0f);
            MultiCameraPortUtility.ComputeReferenceAnchor(viewerB, rotB, out Vector3 anchorBPos, out Quaternion anchorBRot);
            MultiCameraPortUtility.AnchorLocalToWorld(
                startPos - viewerA,
                Quaternion.identity,
                anchorBPos,
                anchorBRot,
                out Vector3 expectedTargetPos,
                out Quaternion expectedTargetRot);

            window.StepSmoothFollow(viewerB, rotB, 0.05f);
            float distAfterOneStep = Vector3.Distance(window.transform.position, expectedTargetPos);
            float initialDist = Vector3.Distance(startPos, expectedTargetPos);
            if (!(distAfterOneStep > 0.05f && distAfterOneStep < initialDist - 0.05f))
            {
                throw new InvalidOperationException(
                    $"Expected smooth interpolation on first step (initialDist={initialDist:F3}, afterStep={distAfterOneStep:F3})");
            }

            for (int i = 0; i < 40; i++)
            {
                window.StepSmoothFollow(viewerB, rotB, 0.05f);
            }

            if (Vector3.Distance(window.transform.position, expectedTargetPos) > 0.01f ||
                Quaternion.Angle(window.transform.rotation, expectedTargetRot) > 0.5f)
            {
                throw new InvalidOperationException(
                    $"Smooth follow failed to converge: posErr={Vector3.Distance(window.transform.position, expectedTargetPos):F3}, rotErr={Quaternion.Angle(window.transform.rotation, expectedTargetRot):F2}");
            }

            window.SetSmoothFollow(false);
            if (window.SmoothFollowHead || visualState.FollowButtonLabel.text != "Pin")
            {
                throw new InvalidOperationException("Switching back to Pin must disable smooth follow");
            }
        }
        finally
        {
            if (window != null)
            {
                UnityEngine.Object.DestroyImmediate(window.gameObject);
            }
        }
    }

    private static void AssertResetAllClearsOffsetsAndRestoresFan()
    {
        int[] ports =
        {
            MultiCameraPortUtility.LeftCameraPort,
            MultiCameraPortUtility.HeadCameraPort,
            MultiCameraPortUtility.RightCameraPort,
        };
        MultiCameraLayoutStore.ClearLayouts(ports);

        GameObject managerObj = new GameObject("SelfTestMultiCameraManager");
        MultiCameraWindowManager manager = managerObj.AddComponent<MultiCameraWindowManager>();
        try
        {
            manager.SetReferenceAnchor(new Vector3(0f, 1.4f, 0f), Quaternion.identity);
            RemoteCameraWindow left = manager.OpenWindowOnPort(MultiCameraPortUtility.LeftCameraPort);
            RemoteCameraWindow head = manager.OpenWindowOnPort(MultiCameraPortUtility.HeadCameraPort);
            RemoteCameraWindow right = manager.OpenWindowOnPort(MultiCameraPortUtility.RightCameraPort);

            // Simulate user dragging, scaling, and toggling follow.
            left.transform.position = new Vector3(2.5f, 2.2f, 2.0f);
            left.transform.localScale = Vector3.one * 1.6f;
            left.SetSmoothFollow(true);
            manager.SaveWindowLayout(left);

            head.transform.position = new Vector3(-1.5f, 1.0f, 2.4f);
            head.transform.localScale = Vector3.one * 0.7f;
            manager.SaveWindowLayout(head);

            if (!MultiCameraLayoutStore.HasSavedLayout(MultiCameraPortUtility.LeftCameraPort) ||
                !MultiCameraLayoutStore.HasSavedLayout(MultiCameraPortUtility.HeadCameraPort))
            {
                throw new InvalidOperationException("Expected saved layouts before ResetAllWindows");
            }

            manager.ResetAllWindows();

            for (int i = 0; i < ports.Length; i++)
            {
                if (MultiCameraLayoutStore.HasSavedLayout(ports[i]))
                {
                    throw new InvalidOperationException($"ResetAllWindows must clear saved layout for port {ports[i]}");
                }
            }

            if (left.SmoothFollowHead)
            {
                throw new InvalidOperationException("ResetAllWindows must return windows to Pin mode");
            }
            if (Mathf.Abs(left.transform.localScale.x - 1f) > 0.001f ||
                Mathf.Abs(head.transform.localScale.x - 1f) > 0.001f ||
                Mathf.Abs(right.transform.localScale.x - 1f) > 0.001f)
            {
                throw new InvalidOperationException("ResetAllWindows must restore unit scale on all active windows");
            }
            if (!(left.transform.position.x < head.transform.position.x &&
                  head.transform.position.x < right.transform.position.x))
            {
                throw new InvalidOperationException(
                    $"ResetAllWindows must restore LEFT < HEAD < RIGHT fan layout, got x=({left.transform.position.x:F2}, {head.transform.position.x:F2}, {right.transform.position.x:F2})");
            }
        }
        finally
        {
            manager.CloseAllWindows();
            UnityEngine.Object.DestroyImmediate(managerObj);
            MultiCameraLayoutStore.ClearLayouts(ports);
        }
    }

    private static bool ColorsApproxEqual(Color a, Color b, float tolerance = 0.02f)
    {
        return Mathf.Abs(a.r - b.r) <= tolerance &&
               Mathf.Abs(a.g - b.g) <= tolerance &&
               Mathf.Abs(a.b - b.b) <= tolerance &&
               Mathf.Abs(a.a - b.a) <= tolerance;
    }
}
