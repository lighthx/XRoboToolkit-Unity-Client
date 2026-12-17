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
