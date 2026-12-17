using System;
using Unity.XR.PICO.TOBSupport;
using Unity.XR.PXR;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;

public class Main : MonoBehaviour
{
    private static bool s_enterpriseVstNativeAvailable = true;
    private static bool s_enterpriseVstUnavailableLogged = false;

    private void Awake()
    {
        CrashProbe.Initialize();
        CrashProbe.Breadcrumb("main.awake");
        DebugManager.instance.enableRuntimeUI = false;
        Application.logMessageReceived += OnLogMessageReceived;
        XRSettings.eyeTextureResolutionScale = 1.5f;
        EnableStandardVideoSeeThrough();
        //Closing the security fence is only effective on B-end devices.
        TrySetSecurityZone(SwitchEnum.S_OFF);
    }

    private void OnLogMessageReceived(string condition, string stackTrace, LogType type)
    {
        LogView.Push(condition, stackTrace, type);
        if (type == LogType.Error || type == LogType.Exception)
        {
            Toast.Show(condition);
        }
    }

    private void Update()
    {
        CrashProbe.Tick();
    }

    private void OnEnable()
    {
        CrashProbe.Lifecycle("enable");
        if (Application.platform == RuntimePlatform.Android)
        {
            Debug.Log("OnEnable");
            TryOpenEnterpriseVstCamera();
        }
    }

    private void OnDisable()
    {
        CrashProbe.Lifecycle("disable");
        if (Application.platform == RuntimePlatform.Android)
        {
            Debug.Log("OnDisable");
            TryCloseEnterpriseVstCamera();
        }
    }

    private void OnApplicationPause(bool pauseStatus)
    {
        CrashProbe.Lifecycle(pauseStatus ? "pause" : "resume");
        Debug.Log("OnApplicationPause " + pauseStatus);
        if (pauseStatus)
        {
            TryCloseEnterpriseVstCamera();
            TrySetSecurityZone(SwitchEnum.S_ON);
        }
        else
        {
            EnableStandardVideoSeeThrough();
            //Closing the security fence is only effective on B-end devices.
            TrySetSecurityZone(SwitchEnum.S_OFF);
            bool openVstRes = TryOpenEnterpriseVstCamera();

            Debug.Log("openVstRes:" + openVstRes);
        }
    }

    private void OnApplicationQuit()
    {
        CrashProbe.MarkCleanExit("Main.OnApplicationQuit");
    }

    private static void EnableStandardVideoSeeThrough()
    {
        try
        {
            PXR_Manager.EnableVideoSeeThrough = true;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"PXR_Manager.EnableVideoSeeThrough failed: {ex.Message}");
        }
    }

    private static bool TryOpenEnterpriseVstCamera()
    {
        if (!s_enterpriseVstNativeAvailable)
        {
            EnableStandardVideoSeeThrough();
            return false;
        }

        try
        {
            return PXR_Enterprise.OpenVSTCamera();
        }
        catch (DllNotFoundException ex)
        {
            MarkEnterpriseVstUnavailable("DllNotFoundException", ex.Message);
            EnableStandardVideoSeeThrough();
            return false;
        }
        catch (EntryPointNotFoundException ex)
        {
            MarkEnterpriseVstUnavailable("EntryPointNotFoundException", ex.Message);
            EnableStandardVideoSeeThrough();
            return false;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"PXR_Enterprise.OpenVSTCamera failed; continuing with PXR_Manager VST: {ex.Message}");
            EnableStandardVideoSeeThrough();
            return false;
        }
    }

    private static void TryCloseEnterpriseVstCamera()
    {
        if (!s_enterpriseVstNativeAvailable)
        {
            return;
        }

        try
        {
            PXR_Enterprise.CloseVSTCamera();
        }
        catch (DllNotFoundException ex)
        {
            MarkEnterpriseVstUnavailable("DllNotFoundException", ex.Message);
        }
        catch (EntryPointNotFoundException ex)
        {
            MarkEnterpriseVstUnavailable("EntryPointNotFoundException", ex.Message);
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"PXR_Enterprise.CloseVSTCamera failed: {ex.Message}");
        }
    }

    private static void TrySetSecurityZone(SwitchEnum state)
    {
        try
        {
            PXR_Enterprise.SwitchSystemFunction(
                SystemFunctionSwitchEnum.SFS_SECURITY_ZONE_PERMANENTLY,
                state);
        }
        catch (DllNotFoundException ex)
        {
            Debug.Log($"PXR_Enterprise.SwitchSystemFunction unavailable on consumer device: {ex.Message}");
        }
        catch (Exception ex)
        {
            Debug.Log($"PXR_Enterprise.SwitchSystemFunction skipped: {ex.Message}");
        }
    }

    private static void MarkEnterpriseVstUnavailable(string reason, string detail)
    {
        s_enterpriseVstNativeAvailable = false;
        if (s_enterpriseVstUnavailableLogged)
        {
            return;
        }

        s_enterpriseVstUnavailableLogged = true;
        CrashProbe.Breadcrumb("vst.enterprise_native_unavailable", $"{reason}: {detail}");
        Debug.Log(
            $"Enterprise VST native library unavailable ({reason}); falling back to standard PXR_Manager.EnableVideoSeeThrough.");
    }
}
