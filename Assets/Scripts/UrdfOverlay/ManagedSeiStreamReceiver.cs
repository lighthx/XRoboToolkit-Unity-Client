using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace XRoboToolkit.UrdfOverlay
{
    /// <summary>
    /// Managed (non-Android) receiver for the [u32_be len][Annex-B AU] video stream used by the
    /// Unity Editor offline/bench mode: it accepts the same TCP connections as the headset,
    /// parses the protocol v1 SEI of every AU through <see cref="SeiFrameBinder"/> and exposes
    /// the latest frame's metadata + peer IP, so the skeleton overlay, CALIB_BUNDLE fetching
    /// and calib_hash32 hot-switching can be exercised against a replay pusher without a
    /// headset (no H.264 pixels are decoded in this mode).
    /// </summary>
    public sealed class ManagedSeiStreamReceiver : IDisposable
    {
        private const int MaxAuBytes = 32 * 1024 * 1024;

        private readonly object _lock = new object();
        private readonly SeiFrameBinder _binder = new SeiFrameBinder();
        private readonly CalibBundleSeiIngestor _calibIngestor = new CalibBundleSeiIngestor();
        private readonly ConcurrentQueue<CalibBundleUpdate> _calibUpdates = new ConcurrentQueue<CalibBundleUpdate>();
        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _running;
        private TcpClient _client;
        private FrameJointMeta _latest;
        private long _auCounter;
        private long _consumedCounter;
        private string _peer = string.Empty;
        private int _connectionSerial;

        public int Port { get; private set; }
        public bool IsRunning => _running && _acceptThread != null && _acceptThread.IsAlive;

        public string PeerAddress
        {
            get { lock (_lock) { return _peer; } }
        }

        public int ConnectionSerial
        {
            get { lock (_lock) { return _connectionSerial; } }
        }

        public long AccessUnitCount => Interlocked.Read(ref _auCounter);

        public struct CalibBundleUpdate
        {
            public uint Hash;
            public string Json;
        }

        /// <summary>Dequeues the next newly decoded SEI Type B CALIB_BUNDLE (deduplicated by calib_hash32).</summary>
        public bool TryDequeueCalibBundle(out uint hash, out string json)
        {
            if (_calibUpdates.TryDequeue(out CalibBundleUpdate update))
            {
                hash = update.Hash;
                json = update.Json;
                return true;
            }
            hash = 0;
            json = null;
            return false;
        }

        public void Start(int port)
        {
            Stop();
            Port = port;
            _running = true;
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Start();
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = $"ManagedSeiRx-{port}" };
            _acceptThread.Start();
        }

        public void Stop()
        {
            _running = false;
            try
            {
                _listener?.Stop();
            }
            catch (Exception)
            {
                // ignore
            }
            lock (_lock)
            {
                _client?.Close();
                _client = null;
            }
            _acceptThread?.Join(500);
            _acceptThread = null;
            _listener = null;
        }

        public void Dispose()
        {
            Stop();
        }

        /// <summary>True when an AU arrived since the last <see cref="TryConsumeLatest"/>.</summary>
        public bool HasNewFrame => Interlocked.Read(ref _auCounter) != Interlocked.Read(ref _consumedCounter);

        public bool TryConsumeLatest(out FrameJointMeta meta)
        {
            lock (_lock)
            {
                meta = _latest;
                _consumedCounter = _auCounter;
                return meta != null;
            }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (Exception)
                {
                    if (!_running)
                    {
                        return;
                    }
                    Thread.Sleep(200);
                    continue;
                }

                lock (_lock)
                {
                    _client?.Close();
                    _client = client;
                    _peer = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? string.Empty;
                    if (_peer.StartsWith("::ffff:", StringComparison.Ordinal))
                    {
                        _peer = _peer.Substring(7);
                    }
                    _connectionSerial++;
                    _binder.Reset();
                    _calibIngestor.Reset();
                }
                Thread reader = new Thread(() => ReadLoop(client)) { IsBackground = true, Name = $"ManagedSeiRxClient-{Port}" };
                reader.Start();
            }
        }

        private void ReadLoop(TcpClient client)
        {
            try
            {
                client.NoDelay = true;
                using (NetworkStream stream = client.GetStream())
                {
                    byte[] header = new byte[4];
                    byte[] buffer = new byte[1024 * 1024];
                    while (_running)
                    {
                        ReadExactly(stream, header, 4);
                        int len = (header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3];
                        if (len <= 0 || len > MaxAuBytes)
                        {
                            return;
                        }
                        if (buffer.Length < len)
                        {
                            buffer = new byte[Math.Max(len, buffer.Length * 2)];
                        }
                        ReadExactly(stream, buffer, len);
                        lock (_lock)
                        {
                            if (_client != client)
                            {
                                return;
                            }
                            H264SeiCodec.AccessUnitSei sei = H264SeiCodec.ParseAll(buffer, 0, len);
                            if (_calibIngestor.Ingest(sei, out uint hash, out string json))
                            {
                                _calibUpdates.Enqueue(new CalibBundleUpdate { Hash = hash, Json = json });
                            }
                            long pts = _binder.OnAccessUnit(buffer, 0, len);
                            _latest = _binder.OnFrameRendered(pts);
                            _auCounter++;
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Disconnect: the accept loop keeps listening for the next sender.
            }
            finally
            {
                lock (_lock)
                {
                    if (_client == client)
                    {
                        _client = null;
                    }
                }
                client.Close();
            }
        }

        private static void ReadExactly(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0)
                {
                    throw new EndOfStreamException();
                }
                offset += read;
            }
        }
    }
}
