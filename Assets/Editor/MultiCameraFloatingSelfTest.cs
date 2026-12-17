using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.EventSystems;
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
            AssertFloatingWindowFactory();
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
    }

    private static void AssertStatusLabelFormatting()
    {
        string waitingHead = RemoteCameraWindow.FormatStatusText("HEAD", 12345, "Waiting");
        if (waitingHead != "HEAD :12345  [Waiting]")
        {
            throw new InvalidOperationException($"Unexpected waiting label: {waitingHead}");
        }

        string playingLeft = RemoteCameraWindow.FormatStatusText("LEFT", 12346, "29.5 fps");
        if (playingLeft != "LEFT :12346  [29.5 fps]")
        {
            throw new InvalidOperationException($"Unexpected playing label: {playingLeft}");
        }

        string playingRight = RemoteCameraWindow.FormatStatusText("RIGHT", 12347, "Playing");
        if (playingRight != "RIGHT :12347  [Playing]")
        {
            throw new InvalidOperationException($"Unexpected playing label: {playingRight}");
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
            if (window.StatusLabel == null || window.StatusLabel.text != "LEFT :12346  [Waiting]")
            {
                throw new InvalidOperationException(
                    $"Expected initial status label 'LEFT :12346  [Waiting]', got '{window.StatusLabel?.text}'");
            }
            window.RefreshStatusLabel("30.0 fps");
            if (window.StatusLabel.text != "LEFT :12346  [30.0 fps]")
            {
                throw new InvalidOperationException(
                    $"Expected playing status label 'LEFT :12346  [30.0 fps]', got '{window.StatusLabel.text}'");
            }
            window.RefreshStatusLabel("Waiting");
            if (window.StatusLabel.text != "LEFT :12346  [Waiting]")
            {
                throw new InvalidOperationException(
                    $"Expected restored waiting label 'LEFT :12346  [Waiting]', got '{window.StatusLabel.text}'");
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
            if (grab.interactionLayers.value == 0 || grab.colliders.Count < 1)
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
        }
        finally
        {
            if (window != null)
            {
                UnityEngine.Object.DestroyImmediate(window.gameObject);
            }
        }
    }
}
