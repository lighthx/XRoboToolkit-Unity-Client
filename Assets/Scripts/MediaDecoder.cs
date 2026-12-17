using System;
using UnityEngine;

/// <summary>
/// Multi-instance wrapper around com.picovr.robotassistantlib.MediaDecoder.
/// Each instance owns an independent Android MediaCodec, FBOPlugin, and TCP
/// ServerSocket so multiple camera streams can decode concurrently onto
/// separate Unity Texture2D targets.
/// Static methods are preserved as a backwards-compatible facade for legacy
/// single-window callers.
/// </summary>
public class MediaDecoder : IDisposable
{
    private const string JavaClassName = "com.picovr.robotassistantlib.MediaDecoder";

    private static MediaDecoder _defaultInstance;

    private AndroidJavaObject _javaObj;
    private bool _initialized;
    private bool _serverStarted;
    private bool _disposed;

    public int Port { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int DecodedWidth { get; private set; }
    public int DecodedHeight { get; private set; }
    public bool IsInitialized => _initialized && !_disposed;
    public bool IsServerStarted => _serverStarted && !_disposed;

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
            _javaObj = new AndroidJavaObject(JavaClassName);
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
        _serverStarted = true;
    }

    public bool IsServerThreadAlive()
    {
        if (_disposed || !_serverStarted || _javaObj == null)
        {
            return false;
        }

        try
        {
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
        if (_disposed || !_initialized || _javaObj == null)
        {
            return false;
        }

        return _javaObj.Call<bool>("isUpdateFrame");
    }

    public void UpdateTexture()
    {
        if (_disposed || !_initialized || _javaObj == null)
        {
            return;
        }

        _javaObj.Call("updateTexture");
    }

    /// <summary>
    /// Queries the actual decoded video dimensions from Android MediaCodec.getOutputFormat()
    /// (accounting for H.264 crop rectangles when present) so the UI can preserve exact
    /// source aspect ratio even when the incoming stream differs from the initial texture size.
    /// </summary>
    public bool TryGetDecodedFrameSize(out int decodedWidth, out int decodedHeight)
    {
        if (!_disposed && _initialized && _javaObj != null)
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
        if (_disposed || !_serverStarted || _javaObj == null)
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

        _initialized = false;
        _serverStarted = false;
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
