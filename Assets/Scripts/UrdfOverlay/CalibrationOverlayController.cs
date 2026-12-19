using System;
using UnityEngine;
using UnityEngine.UI;
using XRoboToolkit.UrdfOverlay;

/// <summary>
/// Per-window glue: binds the displayed frame's SEI Type A metadata to the CALIB_BUNDLE whose
/// calib_hash32 it references (SEI Type B, cached by hash), runs FK and draws the overlay:
/// primarily the 3D URDF silhouette overlay (UrdfMeshOverlayRenderer: per-side arm mask -> unified outline
/// + light tint RenderTexture shown by the non-raycast MeshImage that mirrors the VideoImage rect) plus the
/// centerline / joint marker layer, with the 2D skeleton graphic as the fallback when the mesh pack / shader
/// is unavailable. Also drives the external URDF toggle button
/// and the calibration version / verify badge (both outside the video rect).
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
    /// <summary>Non-raycast RawImage (child of the overlay graphic, same rect as VideoImage) showing the 3D overlay RT.</summary>
    public RawImage MeshImage;
    /// <summary>
    /// Non-raycast active-joint marker layer (last child of the overlay graphic, drawn above MeshImage). Shown only
    /// together with the 3D mesh overlay and only for left/right arm + gripper joints (never torso / head).
    /// </summary>
    public UrdfJointMarkerGraphic JointMarkers;
    /// <summary>Draw the 3D mesh overlay when available (skeleton lines are the fallback).</summary>
    public bool PreferMeshOverlay = true;

    private static bool? _skeletonEnabled;
    public static event Action<bool> SkeletonEnabledChanged;

    private readonly CalibrationOverlayBuilder _builder = new CalibrationOverlayBuilder();
    private readonly OverlayFrame _frame = new OverlayFrame();
    private readonly UrdfJointMarkerSet _markerSet = new UrdfJointMarkerSet();
    private System.Collections.Generic.Dictionary<string, string> _markerLinkGroups;
    private int _lastMetaVersion = -1;
    private int _lastCacheGeneration = -1;
    private bool _lastEnabled;
    private bool _lastVideoVisible;
    private bool _dirty = true;

    public OverlayBuildResult LastResult { get; private set; } = OverlayBuildResult.NoSei;
    public string LastBadge { get; private set; } = BadgeNotAvailable;
    public OverlayFrame LastFrame => _frame;
    public UrdfMeshOverlayRenderer MeshRenderer => _meshRenderer;
    /// <summary>True when the last refresh drew the 3D mesh overlay (false: skeleton fallback or nothing).</summary>
    public bool LastDrewMesh { get; private set; }
    /// <summary>Active joint markers drawn by the last refresh (0 when the 3D overlay is not shown).</summary>
    public int LastMarkerCount { get; private set; }
    public UrdfJointMarkerSet MarkerSet => _markerSet;

    private UrdfMeshOverlayRenderer _meshRenderer;
    private bool _meshInitFailed;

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

    private void OnDisable()
    {
        HideMesh();
    }

    private void OnDestroy()
    {
        _meshRenderer?.Dispose();
        _meshRenderer = null;
        _markerLinkGroups = null;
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
        bool meshMode = drawOverlay && PreferMeshOverlay && MeshImage != null && EnsureMeshRenderer();
        // Mesh mode only needs FK + view validation from the builder; skeleton primitives are the fallback.
        _builder.EmitSkeleton = !meshMode;
        LastResult = Evaluate(meta, cache, port, _builder, _frame, out string badge);
        LastBadge = badge;
        LastDrewMesh = false;
        LastMarkerCount = 0;
        if (BadgeLabel != null)
        {
            BadgeLabel.text = badge;
            BadgeLabel.color = badge.EndsWith("PASS", StringComparison.Ordinal)
                ? SpatialUiStyle.StatusPlayingDotColor
                : SpatialUiStyle.StatusWaitingTextColor;
        }

        bool ok = drawOverlay && LastResult == OverlayBuildResult.Ok;
        if (ok && meshMode)
        {
            if (_meshRenderer.Render(_builder, port))
            {
                MeshImage.texture = _meshRenderer.Target;
                MeshImage.enabled = true;
                LastDrewMesh = true;
                Overlay?.ClearFrame();
                UpdateJointMarkers(port);
                return;
            }
            // No renderable view for the mesh path: rebuild the skeleton fallback for this frame.
            _builder.EmitSkeleton = true;
            LastResult = Evaluate(meta, cache, port, _builder, _frame, out _);
            ok = LastResult == OverlayBuildResult.Ok;
        }

        HideMesh();
        if (Overlay != null)
        {
            if (ok)
            {
                Overlay.SetFrame(_frame);
            }
            else
            {
                Overlay.ClearFrame();
            }
        }
    }

    /// <summary>Projects the active arm / gripper joints and centerlines (same FK + OpenCV model + clipping as the silhouette) into the marker layer.</summary>
    private void UpdateJointMarkers(int port)
    {
        if (JointMarkers == null)
        {
            return;
        }
        if (_markerLinkGroups == null)
        {
            _markerLinkGroups = UrdfJointMarkerSet.LinkGroupsFrom(_meshRenderer.Library);
        }
        _markerSet.Bind(_builder.Bundle, _markerLinkGroups);
        LastMarkerCount = _markerSet.Build(_builder, _builder.Bundle?.FindCamera(port));
        JointMarkers.SetMarkers(_markerSet.Markers, _markerSet.Segments);
    }

    private bool EnsureMeshRenderer()
    {
        if (_meshRenderer != null)
        {
            return true;
        }
        if (_meshInitFailed)
        {
            return false;
        }
        if (!UrdfMeshOverlayRenderer.TryCreate(out _meshRenderer, out string error))
        {
            _meshInitFailed = true;
            Debug.LogWarning($"[UrdfOverlay] 3D mesh overlay disabled, using skeleton fallback: {error}");
            return false;
        }
        return true;
    }

    /// <summary>Hides the 3D overlay and frees its RT (toggle off / no video -> zero GPU cost).</summary>
    private void HideMesh()
    {
        JointMarkers?.ClearMarkers();
        if (MeshImage != null && (MeshImage.enabled || MeshImage.texture != null))
        {
            MeshImage.enabled = false;
            MeshImage.texture = null;
        }
        _meshRenderer?.ReleaseTarget();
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
