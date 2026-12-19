using System;
using UnityEngine;
using UnityEngine.UI;
using XRoboToolkit.UrdfOverlay;

/// <summary>
/// Per-window glue: binds the displayed frame's SEI Type A metadata to the CALIB_BUNDLE whose
/// calib_hash32 it references (SEI Type B, cached by hash), runs FK + projection and pushes the
/// result to the CalibrationOverlayGraphic. Also drives the external URDF toggle button and the
/// calibration version / verify badge (both outside the video rect).
/// </summary>
public sealed class CalibrationOverlayController : MonoBehaviour
{
    public const string SkeletonEnabledPrefKey = "UrdfOverlay.SkeletonEnabled";
    public const string BadgeNotAvailable = "Calib: N/A";
    public const string BadgeWaitingBundle = "Calib: waiting IDR";

    public RemoteCameraWindow Window;
    public CalibrationOverlayGraphic Overlay;
    public Text BadgeLabel;
    public Text ToggleLabel;
    public Image ToggleImage;

    private static bool? _skeletonEnabled;
    public static event Action<bool> SkeletonEnabledChanged;

    private readonly CalibrationOverlayBuilder _builder = new CalibrationOverlayBuilder();
    private readonly OverlayFrame _frame = new OverlayFrame();
    private int _lastMetaVersion = -1;
    private int _lastCacheGeneration = -1;
    private bool _lastEnabled;
    private bool _lastVideoVisible;
    private bool _dirty = true;

    public OverlayBuildResult LastResult { get; private set; } = OverlayBuildResult.NoSei;
    public string LastBadge { get; private set; } = BadgeNotAvailable;
    public OverlayFrame LastFrame => _frame;

    public static bool SkeletonEnabled
    {
        get
        {
            if (!_skeletonEnabled.HasValue)
            {
                _skeletonEnabled = PlayerPrefs.GetInt(SkeletonEnabledPrefKey, 1) != 0;
            }
            return _skeletonEnabled.Value;
        }
        set
        {
            if (_skeletonEnabled.HasValue && _skeletonEnabled.Value == value)
            {
                return;
            }
            _skeletonEnabled = value;
            PlayerPrefs.SetInt(SkeletonEnabledPrefKey, value ? 1 : 0);
            PlayerPrefs.Save();
            SkeletonEnabledChanged?.Invoke(value);
        }
    }

    /// <summary>Forces re-reading the persisted preference (tests).</summary>
    public static void ReloadSkeletonPreference()
    {
        _skeletonEnabled = null;
    }

    public static void ToggleSkeleton()
    {
        SkeletonEnabled = !SkeletonEnabled;
    }

    private bool _subscribed;

    /// <summary>Subscribes to the shared skeleton toggle (idempotent; also works in edit mode).</summary>
    public void Initialize()
    {
        if (!_subscribed)
        {
            SkeletonEnabledChanged += HandleSkeletonEnabledChanged;
            _subscribed = true;
        }
        _dirty = true;
        RefreshToggleVisual();
    }

    private void OnEnable()
    {
        Initialize();
    }

    private void OnDestroy()
    {
        if (_subscribed)
        {
            SkeletonEnabledChanged -= HandleSkeletonEnabledChanged;
            _subscribed = false;
        }
    }

    private void HandleSkeletonEnabledChanged(bool _)
    {
        if (this == null)
        {
            // Destroyed without OnDestroy (edit-mode objects): drop the stale subscription.
            SkeletonEnabledChanged -= HandleSkeletonEnabledChanged;
            return;
        }
        _dirty = true;
        RefreshToggleVisual();
    }

    public void RefreshToggleVisual()
    {
        bool on = SkeletonEnabled;
        if (ToggleLabel != null)
        {
            ToggleLabel.text = on ? "URDF ON" : "URDF OFF";
        }
        if (ToggleImage != null)
        {
            ToggleImage.color = on ? SpatialUiStyle.ButtonAccentColor : SpatialUiStyle.ButtonNeutralColor;
        }
    }

    private void LateUpdate()
    {
        if (Window == null)
        {
            return;
        }

        bool enabledNow = SkeletonEnabled;
        bool videoVisible = Window.HasActiveSignal &&
                            Window.RemoteCameraImage != null &&
                            Window.RemoteCameraImage.enabled;
        int cacheGeneration = Window.CalibBundles.Generation;
        if (!_dirty &&
            _lastMetaVersion == Window.FrameMetaVersion &&
            _lastCacheGeneration == cacheGeneration &&
            _lastEnabled == enabledNow &&
            _lastVideoVisible == videoVisible)
        {
            return;
        }

        _dirty = false;
        _lastMetaVersion = Window.FrameMetaVersion;
        _lastCacheGeneration = cacheGeneration;
        _lastEnabled = enabledNow;
        _lastVideoVisible = videoVisible;
        Refresh(Window.CurrentFrameMeta, Window.CalibBundles, Window.Port, enabledNow && videoVisible);
    }

    /// <summary>Evaluates overlay + badge for a frame (also used by Editor tests).</summary>
    public void Refresh(FrameJointMeta meta, CalibrationBundleCache cache, int port, bool drawOverlay)
    {
        LastResult = Evaluate(meta, cache, port, _builder, _frame, out string badge);
        LastBadge = badge;
        if (BadgeLabel != null)
        {
            BadgeLabel.text = badge;
            BadgeLabel.color = badge.EndsWith("PASS", StringComparison.Ordinal)
                ? SpatialUiStyle.StatusPlayingDotColor
                : SpatialUiStyle.StatusWaitingTextColor;
        }
        if (Overlay != null)
        {
            if (drawOverlay && LastResult == OverlayBuildResult.Ok)
            {
                Overlay.SetFrame(_frame);
            }
            else
            {
                Overlay.ClearFrame();
            }
        }
    }

    /// <summary>
    /// Pure evaluation: selects the bundle by the frame's calib_hash32, builds the overlay and
    /// returns the badge text ("run-3aeb9ca7 · PASS", "Calib: N/A", "Calib: waiting IDR", ...).
    /// </summary>
    public static OverlayBuildResult Evaluate(
        FrameJointMeta meta,
        CalibrationBundleCache cache,
        int port,
        CalibrationOverlayBuilder builder,
        OverlayFrame frame,
        out string badge)
    {
        frame.Clear();
        if (meta == null || !meta.HasSei)
        {
            badge = BadgeNotAvailable;
            return OverlayBuildResult.NoSei;
        }

        if (meta.CalibHash32 == 0)
        {
            // calib_available = 0 and calib_hash32 = 0: robot has no active calibration.
            builder.SetBundle(null);
            badge = BadgeNotAvailable;
            return OverlayBuildResult.BundleUnavailable;
        }

        if (cache == null || !cache.TryGet(meta.CalibHash32, out CalibrationBundle bundle))
        {
            badge = BadgeWaitingBundle;
            return OverlayBuildResult.NoBundle;
        }

        builder.SetBundle(bundle);
        if (!bundle.Available)
        {
            badge = BadgeNotAvailable;
            return OverlayBuildResult.BundleUnavailable;
        }

        OverlayBuildResult result = builder.Build(port, meta, frame);
        string baseBadge = bundle.FormatBadge();
        switch (result)
        {
            case OverlayBuildResult.JointCountMismatch:
                badge = baseBadge + " · SEI!=URDF";
                break;
            case OverlayBuildResult.JointsInvalid:
                badge = baseBadge + " · NO JOINTS";
                break;
            case OverlayBuildResult.NoCameraForPort:
            case OverlayBuildResult.NoValidView:
                badge = baseBadge + " · NO VIEW";
                break;
            default:
                badge = baseBadge;
                break;
        }
        return result;
    }
}
