using System;
using UnityEngine;

/// <summary>
/// Multi-instance wrapper around com.picovr.robotassistantlib.MediaDecoderUDP.
/// Preserves legacy static methods via a default instance.
/// </summary>
public class MediaDecoderUDP : IDisposable
{
    private const string JavaClassName = "com.picovr.robotassistantlib.MediaDecoderUDP";

    private static MediaDecoderUDP _defaultInstance;

    private AndroidJavaObject _javaObj;
    private bool _initialized;
    private bool _serverStarted;
    private bool _disposed;

    public int Port { get; private set; }
    public bool IsInitialized => _initialized && !_disposed;

    private AndroidJavaObject GetOrCreateJavaObject()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(MediaDecoderUDP));
        }

        if (_javaObj == null && Application.platform == RuntimePlatform.Android)
        {
            _javaObj = new AndroidJavaObject(JavaClassName);
        }

        return _javaObj;
    }

    public void Initialize(int unityTextureId, int width, int height)
    {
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
        AndroidJavaObject javaObj = GetOrCreateJavaObject();
        if (javaObj != null)
        {
            javaObj.Call("startServer", port, record);
        }
        _serverStarted = true;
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

    public void Release()
    {
        if (_disposed)
        {
            return;
        }

        if (_javaObj != null && (_initialized || _serverStarted))
        {
            try
            {
                _javaObj.Call("release");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"MediaDecoderUDP.Release(port={Port}) failed: {ex.Message}");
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

    private static MediaDecoderUDP GetDefaultInstance()
    {
        if (_defaultInstance == null || _defaultInstance._disposed)
        {
            _defaultInstance = new MediaDecoderUDP();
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
        _defaultInstance?.Release();
    }

    #endregion
}
