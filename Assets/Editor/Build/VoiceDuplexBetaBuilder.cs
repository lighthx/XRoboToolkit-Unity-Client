using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class VoiceDuplexBetaBuilder
{
    private const string DefaultApplicationIdentifier = "com.xrobotoolkit.client.multicam";
    private const string DefaultProductName = "XRoboToolkitMultiCam";
    private const string DefaultVersionName = "1.2.0-qa.1";
    private const int DefaultVersionCode = 17;
    private const int TargetSdkApiLevel = 31;

    [MenuItem("Build/Voice Duplex Beta APK")]
    public static void BuildFromMenu()
    {
        if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
        {
            bool switched = EditorUserBuildSettings.SwitchActiveBuildTarget(
                BuildTargetGroup.Android,
                BuildTarget.Android
            );
            if (!switched)
            {
                throw new BuildFailedException("Failed to switch the active build target to Android.");
            }
        }

        BuildBatch();
    }

    public static void BuildBatch()
    {
        if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
        {
            throw new BuildFailedException(
                "Android is not the active build target. Start Unity with -buildTarget Android."
            );
        }

        RemoteVisionAddressStoreSelfTest.Run();
        PicoStreamPerformanceSelfTest.Run();
        RemoteRecordStatusSelfTest.Run();
        MultiCameraFloatingSelfTest.Run();
        UrdfOverlaySelfTest.Run();
        UrdfOverlayMeshSelfTest.Run();
        UrdfOverlayOfflineValidator.Run();
        CalibrationLiveQaSelfTest.Run();

        string applicationIdentifier = GetEnvironmentOrDefault(
            "XRBT_BETA_APP_ID",
            DefaultApplicationIdentifier
        );
        string productName = GetEnvironmentOrDefault(
            "XRBT_BETA_PRODUCT_NAME",
            DefaultProductName
        );
        string versionName = GetEnvironmentOrDefault(
            "XRBT_BETA_VERSION_NAME",
            DefaultVersionName
        );
        int versionCode = GetPositiveIntEnvironmentOrDefault(
            "XRBT_BETA_VERSION_CODE",
            DefaultVersionCode
        );
        bool developmentBuild = GetBooleanEnvironmentOrDefault(
            "XRBT_BETA_DEVELOPMENT_BUILD",
            false
        );
        string projectRoot = Directory.GetParent(Application.dataPath).FullName;
        string outputPath = GetOutputPath(versionName);
        string[] scenes = EditorBuildSettings.scenes
            .Where(scene => scene.enabled && File.Exists(Path.Combine(projectRoot, scene.path)))
            .Select(scene => scene.path)
            .ToArray();

        if (scenes.Length == 0)
        {
            throw new BuildFailedException("No enabled build scenes were found.");
        }

        string originalApplicationIdentifier = PlayerSettings.GetApplicationIdentifier(
            BuildTargetGroup.Android
        );
        string originalProductName = PlayerSettings.productName;
        string originalVersionName = PlayerSettings.bundleVersion;
        int originalVersionCode = PlayerSettings.Android.bundleVersionCode;
        AndroidArchitecture originalArchitectures = PlayerSettings.Android.targetArchitectures;
        AndroidSdkVersions originalMinSdk = PlayerSettings.Android.minSdkVersion;
        AndroidSdkVersions originalTargetSdk = PlayerSettings.Android.targetSdkVersion;
        ScriptingImplementation originalBackend = PlayerSettings.GetScriptingBackend(
            BuildTargetGroup.Android
        );
        bool originalUseCustomKeystore = PlayerSettings.Android.useCustomKeystore;
        string originalKeystoreName = PlayerSettings.Android.keystoreName;
        string originalKeystorePass = PlayerSettings.Android.keystorePass;
        string originalKeyaliasName = PlayerSettings.Android.keyaliasName;
        string originalKeyaliasPass = PlayerSettings.Android.keyaliasPass;
        string keystorePath = GetEnvironmentOrDefault("XRBT_KEYSTORE_PATH", string.Empty);
        string keystorePass = ReadSecret("XRBT_KEYSTORE_PASS", "XRBT_KEYSTORE_PASS_FILE");
        string keyAlias = GetEnvironmentOrDefault("XRBT_KEY_ALIAS", string.Empty);
        bool useReleaseKeystore = !string.IsNullOrEmpty(keystorePath);
        if (useReleaseKeystore && (!File.Exists(keystorePath) || string.IsNullOrEmpty(keystorePass) || string.IsNullOrEmpty(keyAlias)))
        {
            throw new BuildFailedException(
                "XRBT_KEYSTORE_PATH requires an existing keystore plus XRBT_KEYSTORE_PASS(_FILE) and XRBT_KEY_ALIAS.");
        }
        bool originalBuildAppBundle = EditorUserBuildSettings.buildAppBundle;

        try
        {
            PlayerSettings.SetApplicationIdentifier(
                BuildTargetGroup.Android,
                applicationIdentifier
            );
            PlayerSettings.productName = productName;
            PlayerSettings.bundleVersion = versionName;
            PlayerSettings.Android.bundleVersionCode = versionCode;
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel30;
            PlayerSettings.Android.targetSdkVersion = (AndroidSdkVersions)TargetSdkApiLevel;
            PlayerSettings.SetScriptingBackend(
                BuildTargetGroup.Android,
                ScriptingImplementation.IL2CPP
            );
            PlayerSettings.Android.useCustomKeystore = useReleaseKeystore;
            if (useReleaseKeystore)
            {
                PlayerSettings.Android.keystoreName = keystorePath;
                PlayerSettings.Android.keystorePass = keystorePass;
                PlayerSettings.Android.keyaliasName = keyAlias;
                PlayerSettings.Android.keyaliasPass = keystorePass;
            }
            EditorUserBuildSettings.buildAppBundle = false;

            Directory.CreateDirectory(Path.GetDirectoryName(outputPath));
            BuildReport report = BuildPipeline.BuildPlayer(
                new BuildPlayerOptions
                {
                    scenes = scenes,
                    locationPathName = outputPath,
                    target = BuildTarget.Android,
                    options = developmentBuild ? BuildOptions.Development : BuildOptions.None,
                }
            );

            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new BuildFailedException(
                    $"Voice duplex beta APK build failed: {report.summary.result}"
                );
            }

            Debug.Log(
                $"VOICE_DUPLEX_BETA_APK={outputPath} development_build={developmentBuild} release_keystore={useReleaseKeystore}"
            );
        }
        finally
        {
            PlayerSettings.SetApplicationIdentifier(
                BuildTargetGroup.Android,
                originalApplicationIdentifier
            );
            PlayerSettings.productName = originalProductName;
            PlayerSettings.bundleVersion = originalVersionName;
            PlayerSettings.Android.bundleVersionCode = originalVersionCode;
            PlayerSettings.Android.targetArchitectures = originalArchitectures;
            PlayerSettings.Android.minSdkVersion = originalMinSdk;
            PlayerSettings.Android.targetSdkVersion = originalTargetSdk;
            PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android, originalBackend);
            PlayerSettings.Android.useCustomKeystore = originalUseCustomKeystore;
            PlayerSettings.Android.keystoreName = originalKeystoreName;
            PlayerSettings.Android.keystorePass = originalKeystorePass;
            PlayerSettings.Android.keyaliasName = originalKeyaliasName;
            PlayerSettings.Android.keyaliasPass = originalKeyaliasPass;
            EditorUserBuildSettings.buildAppBundle = originalBuildAppBundle;
            AssetDatabase.SaveAssets();
        }
    }

    private static string GetOutputPath(string versionName)
    {
        string configuredPath = Environment.GetEnvironmentVariable("XRBT_BETA_APK_PATH");
        string path = string.IsNullOrWhiteSpace(configuredPath)
            ? Path.Combine(
                Directory.GetParent(Application.dataPath).FullName,
                "Builds",
                "Android",
                $"XRoboToolkit_VoiceBeta_{versionName}.apk"
            )
            : configuredPath;
        return Path.GetFullPath(path);
    }

    private static string ReadSecret(string valueVariable, string fileVariable)
    {
        string value = Environment.GetEnvironmentVariable(valueVariable);
        if (!string.IsNullOrEmpty(value))
        {
            return value.Trim();
        }

        string file = Environment.GetEnvironmentVariable(fileVariable);
        return !string.IsNullOrWhiteSpace(file) && File.Exists(file.Trim())
            ? File.ReadAllText(file.Trim()).Trim()
            : string.Empty;
    }

    private static string GetEnvironmentOrDefault(string name, string fallback)
    {
        string value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    private static int GetPositiveIntEnvironmentOrDefault(string name, int fallback)
    {
        string value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        if (!int.TryParse(value, out int parsed) || parsed <= 0)
        {
            throw new BuildFailedException($"{name} must be a positive integer.");
        }

        return parsed;
    }

    private static bool GetBooleanEnvironmentOrDefault(string name, bool fallback)
    {
        string value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        switch (value.Trim().ToLowerInvariant())
        {
            case "1":
            case "true":
            case "yes":
            case "on":
                return true;
            case "0":
            case "false":
            case "no":
            case "off":
                return false;
            default:
                throw new BuildFailedException(
                    $"{name} must be one of: 1, 0, true, false, yes, no, on, off."
                );
        }
    }
}
