using System;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Single batch entry point running every Editor self-test (existing regression suites + URDF overlay).
/// Unity -batchmode -nographics -projectPath . -executeMethod UrdfOverlayTestRunner.RunAll -quit -logFile -
/// </summary>
public static class UrdfOverlayTestRunner
{
    [MenuItem("Tools/Validation/Run All Self-Tests")]
    public static void RunAll()
    {
        RemoteVisionAddressStoreSelfTest.Run();
        PicoStreamPerformanceSelfTest.Run();
        RemoteRecordStatusSelfTest.Run();
        MultiCameraFloatingSelfTest.Run();
        UrdfOverlaySelfTest.Run();
        UrdfOverlayMeshSelfTest.Run();
        UrdfOverlayOfflineValidator.Run();
        CalibrationLiveQaSelfTest.Run();
        Debug.Log("ALL_SELF_TESTS=PASS");
    }
}
