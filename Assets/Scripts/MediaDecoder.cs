using System;
using UnityEngine;
using XRoboToolkit.UrdfOverlay;

/// <summary>
/// Multi-instance wrapper around the self-built Android decoder
/// com.xrobotoolkit.video.SeiMediaDecoder (Assets/Plugins/Android/XRoboVideo), which
/// replaces the vendor com.picovr.robotassistantlib.MediaDecoder with a MediaCodec +
/// SurfaceTexture + FBO pipeline that binds pico-urdf-overlay protocol v1 SEI joint
/// metadata to every rendered frame (PTS = frame_seq). Each instance owns an independent
/// MediaCodec, GL blitter and persistent TCP listener, so 12345/12346/12347 decode
/// concurrently onto separate Unity Texture2D targets. Streams without SEI (legacy robots)
/// decode exactly as before.
/// If the self-built class cannot be loaded the vendor decoder is used as a fallback
/// (no SEI metadata). In the Editor / desktop players a managed SEI-only receiver is used
/// so the calibration overlay can be validated against a replay pusher without a headset.
/// Static methods are preserved as a backwards-compatible facade for legacy
/// single-window callers.
/// </summary>
public class MediaDecoder : IDisposable
{
    public const string JavaClassName = "com.xrobotoolkit.video.SeiMediaDecoder";
    public const string LegacyJavaClassName = "com.picovr.robotassistantlib.MediaDecoder";

    /// <summary>Enables the managed SEI receiver when playing off-Android (Editor Play Mode bench).</summary>
    public static bool EnableManagedReceiverOffAndroid = true;

    private static readonly float[] EmptyPositions = new float[0];
    private static MediaDecoder _defaultInstance;

    private AndroidJavaObject _javaObj;
    private ManagedSeiStreamReceiver _managedReceiver;
    private bool _usesSeiDecoder;
    private bool _initialized;
    private bool _serverStarted;
    private bool _disposed;
    private FrameJointMeta _currentFrameMeta;
    private string _peerAddress = string.Empty;
    private int _connectionSerial;
    private long _frameMetaUpdates;
    public int Port { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int DecodedWidth { get; private set; }
    public int DecodedHeight { get; private set; }
    public bool IsInitialized => _initialized && !_disposed;
    public bool IsServerStarted => _serverStarted && !_disposed;

    /// <summary>True when rendered frames carry SEI metadata (self-built decoder or managed receiver).</summary>
    public bool SupportsFrameMetadata => _usesSeiDecoder || _managedReceiver != null;

    /// <summary>True when Update() polling is meaningful (Android decoder or managed receiver).</summary>
    public bool CanPoll => !_disposed && (_javaObj != null || _managedReceiver != null);

    public bool UsesManagedReceiver => _managedReceiver != null;

    /// <summary>SEI metadata bound to the texture produced by the latest UpdateTexture().</summary>
    public FrameJointMeta CurrentFrameMeta => _currentFrameMeta;

    /// <summary>Remote IP of the current/last TCP video sender (robot or replay machine).</summary>
    public string PeerAddress => _peerAddress;

    /// <summary>Incremented by the decoder on every accepted TCP video connection.</summary>
    public int ConnectionSerial => _connectionSerial;

    public long FrameMetaUpdates => _frameMetaUpdates;

    public MediaDecoder()
    {
    }

    private AndroidJavaObject GetOrCreateJavaObject()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(MediaDecoder));
        }

        if (_javaObj == null && Application.platform == RuntimePlatform.Android)
        {
            try
            {
                _javaObj = new AndroidJavaObject(JavaClassName);
                _usesSeiDecoder = true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"MediaDecoder: {JavaClassName} unavailable ({ex.Message}); falling back to {LegacyJavaClassName} without SEI metadata.");
                _javaObj = new AndroidJavaObject(LegacyJavaClassName);
                _usesSeiDecoder = false;
            }
        }

        return _javaObj;
    }

    public void Initialize(int unityTextureId, int width, int height)
    {
        Width = width;
        Height = height;
        DecodedWidth = width;
        DecodedHeight = height;
        LogWindow.Info(
            $"Initializing MediaDecoder instance with texture ID: {unityTextureId}, size: {width}x{height}");

        AndroidJavaObject javaObj = GetOrCreateJavaObject();
        if (javaObj != null)
        {
            javaObj.Call("initialize", unityTextureId, width, height);
        }
        _initialized = true;
    }

    public void StartServer(int port, bool record = false)
    {
        Port = port;
        LogWindow.Info($"Starting MediaDecoder server on port {port}, recording: {record}");

        AndroidJavaObject javaObj = GetOrCreateJavaObject();
        if (javaObj != null)
        {
            javaObj.Call("startServer", port, record);
        }
        else if (EnableManagedReceiverOffAndroid && Application.isPlaying && Application.platform != RuntimePlatform.Android)
        {
            try
            {
                if (_managedReceiver == null)
                {
                    _managedReceiver = new ManagedSeiStreamReceiver();
                }
                _managedReceiver.Start(port);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"MediaDecoder: managed SEI receiver could not listen on :{port}: {ex.Message}");
                _managedReceiver?.Dispose();
                _managedReceiver = null;
            }
        }
        _serverStarted = true;
    }

    public bool IsServerThreadAlive()
    {
        if (_disposed || !_serverStarted)
        {
            return false;
        }

        if (_managedReceiver != null)
        {
            return _managedReceiver.IsRunning;
        }

        if (_javaObj == null)
        {
            return false;
        }

        try
        {
            if (_usesSeiDecoder)
            {
                return _javaObj.Call<bool>("isServerAlive");
            }

            using (AndroidJavaObject thread = _javaObj.Get<AndroidJavaObject>("tcpThread"))
            {
                return thread != null && thread.Call<bool>("isAlive");
            }
        }
        catch (Exception)
        {
            return true;
        }
    }

    public bool IsUpdateFrame()
    {
        if (_disposed || !_initialized)
        {
            return false;
        }

        if (_managedReceiver != null)
        {
            return _managedReceiver.HasNewFrame;
        }

        if (_javaObj == null)
        {
            return false;
        }

        return _javaObj.Call<bool>("isUpdateFrame");
    }

    /// <summary>
    /// Latches the newest decoded frame into the Unity texture and atomically captures the
    /// SEI metadata bound to that exact frame (see <see cref="CurrentFrameMeta"/>).
    /// </summary>
    public void UpdateTexture()
    {
        if (_disposed || !_initialized)
        {
            return;
        }

        if (_managedReceiver != null)
        {
            if (_managedReceiver.TryConsumeLatest(out FrameJointMeta managedMeta))
            {
                _currentFrameMeta = managedMeta;
                _frameMetaUpdates++;
            }
            RefreshConnectionInfo();
            return;
        }

        if (_javaObj == null)
        {
            return;
        }

        _javaObj.Call("updateTexture");
        if (_usesSeiDecoder)
        {
            CaptureCurrentFrameMeta();
        }
    }

    private void CaptureCurrentFrameMeta()
    {
        try
        {
            using (AndroidJavaObject meta = _javaObj.Call<AndroidJavaObject>("getCurrentFrameMeta"))
            {
                if (meta == null)
                {
                    return;
                }

                long[] header = meta.Call<long[]>("getHeader");
                float[] positions = header != null && header.Length >= 10 && header[8] > 0
                    ? meta.Call<float[]>("getPositions")
                    : EmptyPositions;
                FrameJointMeta parsed = FrameJointMeta.FromJavaHeader(header, positions);
                if (parsed != null)
                {
                    _currentFrameMeta = parsed;
                    _frameMetaUpdates++;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"MediaDecoder(port={Port}) failed to read frame metadata: {ex.Message}");
        }
    }

    /// <summary>
    /// Refreshes <see cref="PeerAddress"/> / <see cref="ConnectionSerial"/>. Returns true when a
    /// new TCP video connection was accepted since the previous call.
    /// </summary>
    public bool RefreshConnectionInfo()
    {
        if (_disposed)
        {
            return false;
        }

        int serial = _connectionSerial;
        string peer = _peerAddress;
        if (_managedReceiver != null)
        {
            serial = _managedReceiver.ConnectionSerial;
            if (serial != _connectionSerial)
            {
                peer = _managedReceiver.PeerAddress;
            }
        }
        else if (_javaObj != null && _usesSeiDecoder)
        {
            try
            {
                serial = _javaObj.Call<int>("getConnectionSerial");
                if (serial != _connectionSerial)
                {
                    peer = _javaObj.Call<string>("getPeerAddress") ?? string.Empty;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        if (serial == _connectionSerial)
        {
            return false;
        }

        _connectionSerial = serial;
        _peerAddress = peer ?? string.Empty;
        return true;
    }

    /// <summary>
    /// Dequeues the next newly decoded SEI Type B CALIB_BUNDLE (already de-duplicated by
    /// calib_hash32, size-guarded and inflated by the decoder). Returns false when none is pending.
    /// </summary>
    public bool TryDequeueCalibBundle(out uint calibHash32, out string json)
    {
        calibHash32 = 0;
        json = null;
        if (_disposed)
        {
            return false;
        }

        if (_managedReceiver != null)
        {
            return _managedReceiver.TryDequeueCalibBundle(out calibHash32, out json);
        }

        if (_javaObj == null || !_usesSeiDecoder)
        {
            return false;
        }

        try
        {
            using (AndroidJavaObject update = _javaObj.Call<AndroidJavaObject>("pollCalibBundle"))
            {
                if (update == null)
                {
                    return false;
                }
                calibHash32 = unchecked((uint)update.Call<long>("getCalibHash32"));
                json = update.Call<string>("getJson");
                return !string.IsNullOrEmpty(json);
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"MediaDecoder(port={Port}) failed to poll CALIB_BUNDLE: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// [seiFrames, noSeiFrames, droppedBeforeKeyframe, metaLookupMisses, codecResets, connections,
    /// calibDecoded, calibDeduped, calibRejected, calibClears] or null.
    /// </summary>
    public long[] GetDecoderStats()
    {
        if (_disposed || _javaObj == null || !_usesSeiDecoder)
        {
            return null;
        }

        try
        {
            return _javaObj.Call<long[]>("getStats");
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Queries the actual decoded video dimensions from Android MediaCodec.getOutputFormat()
    /// (accounting for H.264 crop rectangles when present) so the UI can preserve exact
    /// source aspect ratio even when the incoming stream differs from the initial texture size.
    /// </summary>
    public bool TryGetDecodedFrameSize(out int decodedWidth, out int decodedHeight)
    {
        if (!_disposed && _initialized && _javaObj != null && _usesSeiDecoder)
        {
            try
            {
                int w = _javaObj.Call<int>("getDecodedWidth");
                int h = _javaObj.Call<int>("getDecodedHeight");
                if (w > 0 && h > 0)
                {
                    DecodedWidth = w;
                    DecodedHeight = h;
                }
            }
            catch (Exception)
            {
                // Fall back to cached dimensions below.
            }
        }
        else if (!_disposed && _initialized && _javaObj != null)
        {
            try
            {
                using (AndroidJavaObject codec = _javaObj.Get<AndroidJavaObject>("mediaCodec"))
                {
                    if (codec != null)
                    {
                        using (AndroidJavaObject format = codec.Call<AndroidJavaObject>("getOutputFormat"))
                        {
                            if (format != null)
                            {
                                int w = 0;
                                int h = 0;
                                bool hasCrop =
                                    format.Call<bool>("containsKey", "crop-left") &&
                                    format.Call<bool>("containsKey", "crop-right") &&
                                    format.Call<bool>("containsKey", "crop-top") &&
                                    format.Call<bool>("containsKey", "crop-bottom");
                                if (hasCrop)
                                {
                                    int left = format.Call<int>("getInteger", "crop-left");
                                    int right = format.Call<int>("getInteger", "crop-right");
                                    int top = format.Call<int>("getInteger", "crop-top");
                                    int bottom = format.Call<int>("getInteger", "crop-bottom");
                                    w = right - left + 1;
                                    h = bottom - top + 1;
                                }
                                else if (format.Call<bool>("containsKey", "width") &&
                                         format.Call<bool>("containsKey", "height"))
                                {
                                    w = format.Call<int>("getInteger", "width");
                                    h = format.Call<int>("getInteger", "height");
                                }

                                if (w > 0 && h > 0)
                                {
                                    DecodedWidth = w;
                                    DecodedHeight = h;
                                    decodedWidth = w;
                                    decodedHeight = h;
                                    return true;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
                // MediaCodec.getOutputFormat() may throw IllegalStateException before
                // the first output buffer is produced; fall back to cached dimensions.
            }
        }

        if (DecodedWidth > 0 && DecodedHeight > 0)
        {
            decodedWidth = DecodedWidth;
            decodedHeight = DecodedHeight;
            return true;
        }

        if (Width > 0 && Height > 0)
        {
            decodedWidth = Width;
            decodedHeight = Height;
            return true;
        }

        decodedWidth = 0;
        decodedHeight = 0;
        return false;
    }

    public void StopServer()
    {
        if (_disposed || !_serverStarted)
        {
            return;
        }

        if (_managedReceiver != null)
        {
            _managedReceiver.Stop();
            _serverStarted = false;
            return;
        }

        if (_javaObj == null)
        {
            return;
        }

        try
        {
            _javaObj.Call("stopServer");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"MediaDecoder.StopServer(port={Port}) failed: {ex.Message}");
        }
        finally
        {
            _serverStarted = false;
        }
    }

    public void Release()
    {
        if (_disposed)
        {
            return;
        }

        if (_javaObj != null && (_initialized || _serverStarted))
        {
            LogWindow.Info($"Releasing MediaDecoder resources (port={Port})");
            try
            {
                _javaObj.Call("release");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"MediaDecoder.Release(port={Port}) failed: {ex.Message}");
            }
        }

        if (_managedReceiver != null)
        {
            _managedReceiver.Dispose();
            _managedReceiver = null;
        }

        _initialized = false;
        _serverStarted = false;
        _currentFrameMeta = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Release();
        if (_javaObj != null)
        {
            _javaObj.Dispose();
            _javaObj = null;
        }
        _disposed = true;
    }

    #region Legacy Static Facade

    private static MediaDecoder GetDefaultInstance()
    {
        if (_defaultInstance == null || _defaultInstance._disposed)
        {
            _defaultInstance = new MediaDecoder();
        }

        return _defaultInstance;
    }

    public static void initialize(int unityTextureId, int width, int height)
    {
        GetDefaultInstance().Initialize(unityTextureId, width, height);
    }

    public static void startServer(int port, bool record)
    {
        GetDefaultInstance().StartServer(port, record);
    }

    public static bool isUpdateFrame()
    {
        return _defaultInstance != null && _defaultInstance.IsUpdateFrame();
    }

    public static void updateTexture()
    {
        _defaultInstance?.UpdateTexture();
    }

    public static void release()
    {
        if (_defaultInstance != null)
        {
            _defaultInstance.Release();
        }
    }

    #endregion
}
