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
            AssertPortParsing();
            AssertPortAllocation();
            AssertSpawnPoseArc();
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
        MultiCameraPortUtility.ComputeSpawnPose(
            0, 3, Vector3.zero, Quaternion.identity, out Vector3 leftPos, out _);
        MultiCameraPortUtility.ComputeSpawnPose(
            1, 3, Vector3.zero, Quaternion.identity, out Vector3 centerPos, out _);
        MultiCameraPortUtility.ComputeSpawnPose(
            2, 3, Vector3.zero, Quaternion.identity, out Vector3 rightPos, out _);

        if (!(leftPos.x < centerPos.x && centerPos.x < rightPos.x))
        {
            throw new InvalidOperationException(
                $"Expected left < center < right X placement, got {leftPos.x}, {centerPos.x}, {rightPos.x}");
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
        MultiCameraStreamConfig config = MultiCameraStreamConfig.CreateDefault(12346, "Test Cam");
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
