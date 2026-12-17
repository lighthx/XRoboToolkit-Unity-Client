using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Configuration and layout utilities for multi-port floating camera windows.
/// Each floating window listens on its own TCP port using the existing
/// [4-byte big-endian length + H.264 payload] framing supported by MediaDecoder.
/// </summary>
[Serializable]
public sealed class MultiCameraStreamConfig
{
    public const int DefaultBasePort = 12345;
    public const int DefaultWidth = 1280;
    public const int DefaultHeight = 720;
    public const int DefaultFps = 30;
    public const int DefaultBitrate = 4 * 1024 * 1024;

    public string StreamId;
    public string Title;
    public int Port;
    public int Width;
    public int Height;
    public int Fps;
    public int Bitrate;
    public bool NotifyLegacyPcCamera;

    public static MultiCameraStreamConfig CreateDefault(
        int port,
        string title = null,
        int width = DefaultWidth,
        int height = DefaultHeight,
        int fps = DefaultFps,
        int bitrate = DefaultBitrate)
    {
        return new MultiCameraStreamConfig
        {
            StreamId = $"cam_{port}",
            Title = string.IsNullOrWhiteSpace(title)
                ? MultiCameraPortUtility.GetDefaultTitleForPort(port)
                : title.Trim(),
            Port = port,
            Width = width > 0 ? width : DefaultWidth,
            Height = height > 0 ? height : DefaultHeight,
            Fps = fps > 0 ? fps : DefaultFps,
            Bitrate = bitrate > 0 ? bitrate : DefaultBitrate,
            NotifyLegacyPcCamera = false,
        };
    }
}

public static class MultiCameraPortUtility
{
    public const string PortsPreferenceKey = "MultiCamera.ConfiguredPorts";
    public const int LeftCameraPort = 12346;
    public const int HeadCameraPort = 12345;
    public const int RightCameraPort = 12347;
    // Left-to-right spatial order aligned with coscene-io/eva-00#20:
    // 12346 = left wrist (LEFT), 12345 = head main view (HEAD), 12347 = right wrist (RIGHT).
    public const string DefaultPortsCsv = "12346,12345,12347";
    public const int MinPort = 1024;
    public const int MaxPort = 65535;
    public const int MaxConcurrentWindows = 4;

    /// <summary>
    /// Returns an ASCII-safe camera position label for the given port so Unity's
    /// built-in LegacyRuntime.ttf renders crisply in Android/PICO headsets without
    /// missing CJK glyphs.
    /// </summary>
    public static string GetDefaultTitleForPort(int port)
    {
        switch (port)
        {
            case LeftCameraPort:
                return "LEFT";
            case HeadCameraPort:
                return "HEAD";
            case RightCameraPort:
                return "RIGHT";
            default:
                return "CAM";
        }
    }

    public static bool TryGetCanonicalSlotIndex(int port, out int slotIndex)
    {
        switch (port)
        {
            case LeftCameraPort:
                slotIndex = 0;
                return true;
            case HeadCameraPort:
                slotIndex = 1;
                return true;
            case RightCameraPort:
                slotIndex = 2;
                return true;
            default:
                slotIndex = -1;
                return false;
        }
    }

    public static int ResolveSlotIndex(int port, int fallbackSlot)
    {
        return TryGetCanonicalSlotIndex(port, out int canonicalSlot)
            ? canonicalSlot
            : Mathf.Max(0, fallbackSlot);
    }

    private static readonly char[] Separators = { ',', ';', ' ', '\t', '\r', '\n' };

    public static List<int> ParsePorts(string raw, int maxCount = MaxConcurrentWindows)
    {
        List<int> result = new List<int>();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return result;
        }

        int limit = maxCount > 0 ? maxCount : MaxConcurrentWindows;
        string[] tokens = raw.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length && result.Count < limit; i++)
        {
            if (int.TryParse(tokens[i].Trim(), out int port) &&
                port >= MinPort &&
                port <= MaxPort &&
                !result.Contains(port))
            {
                result.Add(port);
            }
        }

        return result;
    }

    public static List<int> LoadSavedPorts()
    {
        string raw = PlayerPrefs.GetString(PortsPreferenceKey, DefaultPortsCsv);
        List<int> parsed = ParsePorts(raw);
        if (parsed.Count == 0)
        {
            parsed = ParsePorts(DefaultPortsCsv);
        }
        return parsed;
    }

    public static string SavePorts(IEnumerable<int> ports)
    {
        List<int> valid = new List<int>();
        if (ports != null)
        {
            foreach (int port in ports)
            {
                if (port >= MinPort && port <= MaxPort && !valid.Contains(port))
                {
                    valid.Add(port);
                    if (valid.Count >= MaxConcurrentWindows)
                    {
                        break;
                    }
                }
            }
        }

        if (valid.Count == 0)
        {
            valid = ParsePorts(DefaultPortsCsv);
        }

        string csv = string.Join(",", valid);
        PlayerPrefs.SetString(PortsPreferenceKey, csv);
        PlayerPrefs.Save();
        return csv;
    }

    public static int AllocateNextPort(IEnumerable<int> inUsePorts, int preferredStart = MultiCameraStreamConfig.DefaultBasePort)
    {
        HashSet<int> used = new HashSet<int>();
        if (inUsePorts != null)
        {
            foreach (int p in inUsePorts)
            {
                used.Add(p);
            }
        }

        int candidate = Mathf.Clamp(preferredStart, MinPort, MaxPort);
        while (candidate <= MaxPort && used.Contains(candidate))
        {
            candidate++;
        }

        if (candidate <= MaxPort)
        {
            return candidate;
        }

        return Robot.Utils.GetAvailablePort();
    }

    /// <summary>
    /// Computes an ergonomic curved-arc spawn pose in front of the viewer so
    /// multiple floating camera windows do not overlap on creation.
    /// </summary>
    public static void ComputeSpawnPose(
        int slotIndex,
        int totalSlots,
        Vector3 viewerPosition,
        Quaternion viewerRotation,
        out Vector3 position,
        out Quaternion rotation,
        float distanceMeters = 1.35f,
        float arcStepDegrees = 30f,
        float verticalOffsetMeters = 0f)
    {
        int count = Mathf.Max(1, totalSlots);
        int clampedSlot = Mathf.Clamp(slotIndex, 0, count - 1);
        float centeredIndex = clampedSlot - (count - 1) * 0.5f;
        float yawDegrees = centeredIndex * arcStepDegrees;

        Vector3 forward = viewerRotation * Vector3.forward;
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.0001f)
        {
            forward = Vector3.forward;
        }
        forward.Normalize();

        Quaternion flatYaw = Quaternion.LookRotation(forward, Vector3.up);
        Quaternion arcRotation = flatYaw * Quaternion.Euler(0f, yawDegrees, 0f);
        Vector3 offset = arcRotation * (Vector3.forward * distanceMeters);
        offset.y += verticalOffsetMeters;

        position = viewerPosition + offset;
        // Face the viewer cleanly around the Y axis.
        Vector3 lookDir = position - viewerPosition;
        lookDir.y = 0f;
        if (lookDir.sqrMagnitude < 0.0001f)
        {
            lookDir = forward;
        }
        rotation = Quaternion.LookRotation(lookDir.normalized, Vector3.up);
    }

    /// <summary>
    /// Extracts a horizontal yaw-only reference frame from the viewer's head pose.
    /// Used as the stable spatial anchor for persisting and restoring floating window
    /// poses across sessions regardless of initial head pitch/roll.
    /// </summary>
    public static void ComputeReferenceAnchor(
        Vector3 viewerPosition,
        Quaternion viewerRotation,
        out Vector3 anchorPosition,
        out Quaternion anchorRotation)
    {
        anchorPosition = viewerPosition;
        Vector3 forward = viewerRotation * Vector3.forward;
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.0001f)
        {
            forward = Vector3.forward;
        }
        anchorRotation = Quaternion.LookRotation(forward.normalized, Vector3.up);
    }

    public static void WorldToAnchorLocal(
        Vector3 worldPosition,
        Quaternion worldRotation,
        Vector3 anchorPosition,
        Quaternion anchorRotation,
        out Vector3 localPosition,
        out Quaternion localRotation)
    {
        Quaternion invAnchor = Quaternion.Inverse(anchorRotation);
        localPosition = invAnchor * (worldPosition - anchorPosition);
        localRotation = invAnchor * worldRotation;
    }

    public static void AnchorLocalToWorld(
        Vector3 localPosition,
        Quaternion localRotation,
        Vector3 anchorPosition,
        Quaternion anchorRotation,
        out Vector3 worldPosition,
        out Quaternion worldRotation)
    {
        worldPosition = anchorPosition + anchorRotation * localPosition;
        worldRotation = anchorRotation * localRotation;
    }
}

/// <summary>
/// Serializable per-port floating window layout stored relative to the player's
/// initial forward reference anchor.
/// </summary>
[Serializable]
public struct MultiCameraWindowLayout
{
    public Vector3 LocalPosition;
    public Quaternion LocalRotation;
    public float Scale;
}

/// <summary>
/// Persists and restores per-port floating window position, rotation, and scale
/// in PlayerPrefs so operators keep their preferred workspace layout across launches.
/// </summary>
public static class MultiCameraLayoutStore
{
    public const string LayoutPreferenceKeyPrefix = "MultiCamera.WindowLayout.";
    public const float MinScaleMultiplier = 0.45f;
    public const float MaxScaleMultiplier = 2.2f;

    public static string GetPreferenceKey(int port)
    {
        return $"{LayoutPreferenceKeyPrefix}{port}";
    }

    public static bool HasSavedLayout(int port)
    {
        if (port < MultiCameraPortUtility.MinPort || port > MultiCameraPortUtility.MaxPort)
        {
            return false;
        }
        return PlayerPrefs.HasKey(GetPreferenceKey(port));
    }

    public static void SaveLayout(int port, Vector3 localPosition, Quaternion localRotation, float scale)
    {
        if (port < MultiCameraPortUtility.MinPort || port > MultiCameraPortUtility.MaxPort)
        {
            return;
        }

        float clampedScale = Mathf.Clamp(
            float.IsNaN(scale) || float.IsInfinity(scale) || scale <= 0f ? 1f : scale,
            MinScaleMultiplier,
            MaxScaleMultiplier);

        Quaternion safeRot = IsValidQuaternion(localRotation) ? localRotation.normalized : Quaternion.identity;
        MultiCameraWindowLayout layout = new MultiCameraWindowLayout
        {
            LocalPosition = IsValidVector3(localPosition) ? localPosition : new Vector3(0f, 0f, 1.35f),
            LocalRotation = safeRot,
            Scale = clampedScale,
        };

        PlayerPrefs.SetString(GetPreferenceKey(port), JsonUtility.ToJson(layout));
        PlayerPrefs.Save();
    }

    public static bool LoadLayout(int port, out MultiCameraWindowLayout layout)
    {
        layout = default;
        if (port < MultiCameraPortUtility.MinPort || port > MultiCameraPortUtility.MaxPort)
        {
            return false;
        }

        string key = GetPreferenceKey(port);
        if (!PlayerPrefs.HasKey(key))
        {
            return false;
        }

        string json = PlayerPrefs.GetString(key, string.Empty);
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            MultiCameraWindowLayout parsed = JsonUtility.FromJson<MultiCameraWindowLayout>(json);
            if (!IsValidVector3(parsed.LocalPosition) || !IsValidQuaternion(parsed.LocalRotation))
            {
                return false;
            }

            parsed.LocalRotation = parsed.LocalRotation.normalized;
            parsed.Scale = Mathf.Clamp(
                float.IsNaN(parsed.Scale) || float.IsInfinity(parsed.Scale) || parsed.Scale <= 0f ? 1f : parsed.Scale,
                MinScaleMultiplier,
                MaxScaleMultiplier);
            layout = parsed;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static void ClearLayout(int port)
    {
        if (port < MultiCameraPortUtility.MinPort || port > MultiCameraPortUtility.MaxPort)
        {
            return;
        }

        string key = GetPreferenceKey(port);
        if (PlayerPrefs.HasKey(key))
        {
            PlayerPrefs.DeleteKey(key);
            PlayerPrefs.Save();
        }
    }

    public static void ClearLayouts(IEnumerable<int> ports)
    {
        bool changed = false;
        if (ports != null)
        {
            foreach (int port in ports)
            {
                if (port < MultiCameraPortUtility.MinPort || port > MultiCameraPortUtility.MaxPort)
                {
                    continue;
                }

                string key = GetPreferenceKey(port);
                if (PlayerPrefs.HasKey(key))
                {
                    PlayerPrefs.DeleteKey(key);
                    changed = true;
                }
            }
        }

        if (changed)
        {
            PlayerPrefs.Save();
        }
    }

    private static bool IsValidVector3(Vector3 v)
    {
        return !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) ||
                 float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));
    }

    private static bool IsValidQuaternion(Quaternion q)
    {
        if (float.IsNaN(q.x) || float.IsNaN(q.y) || float.IsNaN(q.z) || float.IsNaN(q.w) ||
            float.IsInfinity(q.x) || float.IsInfinity(q.y) || float.IsInfinity(q.z) || float.IsInfinity(q.w))
        {
            return false;
        }
        float sqrMag = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
        return sqrMag > 0.0001f;
    }
}
