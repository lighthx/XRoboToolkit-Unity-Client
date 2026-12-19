using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace XRoboToolkit.UrdfOverlay
{
    /// <summary>
    /// Per-frame joint metadata from the pico-urdf-overlay protocol v1 SEI
    /// (pico-urdf-overlay-protocol-v1.md section 1.2). Immutable once created.
    /// </summary>
    public sealed class FrameJointMeta
    {
        public const byte FlagJointsValid = 0x01;
        public const byte FlagTimeOffsetApplied = 0x02;
        public const byte FlagCalibAvailable = 0x04;

        private static readonly float[] EmptyPositions = new float[0];

        public bool HasSei { get; }
        public byte Version { get; }
        public byte Flags { get; }
        public ushort Port { get; }
        public uint CalibHash32 { get; }
        public ulong FrameSeq { get; }
        public long TCamNs { get; }
        public int TimeOffsetUs { get; }
        public float[] Positions { get; }
        /// <summary>MediaCodec presentationTimeUs used for this access unit.</summary>
        public long Pts { get; }

        public int JointCount => Positions.Length;
        public bool JointsValid => (Flags & FlagJointsValid) != 0;
        public bool TimeOffsetApplied => (Flags & FlagTimeOffsetApplied) != 0;
        public bool CalibAvailable => (Flags & FlagCalibAvailable) != 0;

        public FrameJointMeta(
            bool hasSei,
            byte version,
            byte flags,
            ushort port,
            uint calibHash32,
            ulong frameSeq,
            long tCamNs,
            int timeOffsetUs,
            float[] positions,
            long pts)
        {
            HasSei = hasSei;
            Version = version;
            Flags = flags;
            Port = port;
            CalibHash32 = calibHash32;
            FrameSeq = frameSeq;
            TCamNs = tCamNs;
            TimeOffsetUs = timeOffsetUs;
            Positions = positions ?? EmptyPositions;
            Pts = pts;
        }

        public static FrameJointMeta NoSei(long pts)
        {
            return new FrameJointMeta(false, 0, 0, 0, 0u, 0ul, 0L, 0, EmptyPositions, pts);
        }

        public FrameJointMeta WithPts(long pts)
        {
            return new FrameJointMeta(HasSei, Version, Flags, Port, CalibHash32, FrameSeq, TCamNs, TimeOffsetUs, Positions, pts);
        }

        /// <summary>
        /// Rebuilds metadata from the packed header returned by the Java decoder
        /// (com.xrobotoolkit.video.SeiFrameMeta.getHeader()).
        /// </summary>
        public static FrameJointMeta FromJavaHeader(long[] header, float[] positions)
        {
            if (header == null || header.Length < 10)
            {
                return null;
            }

            return new FrameJointMeta(
                header[0] != 0,
                (byte)header[1],
                (byte)header[2],
                (ushort)header[3],
                (uint)header[4],
                unchecked((ulong)header[5]),
                header[6],
                (int)header[7],
                positions,
                header[9]);
        }

        public override string ToString()
        {
            return HasSei
                ? $"SEI(seq={FrameSeq}, port={Port}, flags=0x{Flags:X2}, hash=0x{CalibHash32:X8}, joints={JointCount})"
                : $"NoSEI(pts={Pts})";
        }
    }

    /// <summary>
    /// H.264 Annex-B SEI codec for the pico-urdf-overlay protocol v1. The parser mirrors
    /// com.xrobotoolkit.video.H264SeiParser (Java) byte-for-byte; the encoder is used by
    /// unit tests and the Editor offline simulation.
    /// </summary>
    public static class H264SeiCodec
    {
        public const int NalTypeIdr = 5;
        public const int NalTypeSei = 6;
        public const int NalTypeSps = 7;
        public const int PayloadTypeUserDataUnregistered = 5;
        public const int BodyHeaderSize = 32;
        public const byte SupportedVersion = 1;

        /// <summary>Type A (per-frame FrameJointMeta) UUID.</summary>
        public static readonly byte[] ProtocolUuid =
        {
            0xc0, 0x5c, 0xe0, 0xe1, 0x3d, 0x01, 0x4c, 0xa1,
            0xb0, 0x01, 0x5e, 0x1f, 0x7a, 0x3e, 0x00, 0x01,
        };

        /// <summary>Type B (CALIB_BUNDLE on IDR) UUID.</summary>
        public static readonly byte[] CalibBundleUuid =
        {
            0xc0, 0x5c, 0xe0, 0xe1, 0x3d, 0x01, 0x4c, 0xa1,
            0xb0, 0x01, 0x5e, 0x1f, 0x7a, 0x3e, 0x00, 0x02,
        };

        /// <summary>Type A and Type B messages found in one access unit (either may be null).</summary>
        public struct AccessUnitSei
        {
            public FrameJointMeta FrameMeta;
            public CalibBundleSei CalibBundle;
        }

        // ----------------------------------------------------------------- parsing

        public static bool TryParseAccessUnit(byte[] au, out FrameJointMeta meta)
        {
            return TryParseAccessUnit(au, 0, au != null ? au.Length : 0, out meta);
        }

        public static bool TryParseAccessUnit(byte[] au, int offset, int length, out FrameJointMeta meta)
        {
            meta = ParseAll(au, offset, length).FrameMeta;
            return meta != null;
        }

        /// <summary>Parses the first Type A and first Type B SEI messages of an Annex-B access unit.</summary>
        public static AccessUnitSei ParseAll(byte[] au, int offset, int length)
        {
            AccessUnitSei result = new AccessUnitSei();
            if (au == null || length <= 0 || offset < 0 || offset + length > au.Length)
            {
                return result;
            }

            int end = offset + length;
            int pos = FindStartCode(au, offset, end);
            while (pos >= 0)
            {
                int nalStart = pos + StartCodeLength(au, pos);
                int next = FindStartCode(au, nalStart, end);
                int nalEnd = next >= 0 ? next : end;
                while (nalEnd > nalStart && au[nalEnd - 1] == 0)
                {
                    nalEnd--;
                }

                if (nalEnd > nalStart && (au[nalStart] & 0x1F) == NalTypeSei)
                {
                    ParseSeiNal(au, nalStart + 1, nalEnd - nalStart - 1, ref result);
                    if (result.FrameMeta != null && result.CalibBundle != null)
                    {
                        break;
                    }
                }

                pos = next;
            }
            return result;
        }

        public static bool ContainsKeyframe(byte[] au, int offset, int length)
        {
            if (au == null || length <= 0)
            {
                return false;
            }

            int end = offset + length;
            int pos = FindStartCode(au, offset, end);
            while (pos >= 0)
            {
                int nalStart = pos + StartCodeLength(au, pos);
                if (nalStart < end)
                {
                    int type = au[nalStart] & 0x1F;
                    if (type == NalTypeIdr || type == NalTypeSps)
                    {
                        return true;
                    }
                }
                pos = FindStartCode(au, nalStart, end);
            }
            return false;
        }

        /// <summary>Lists NAL unit types in an Annex-B buffer (diagnostics and tests).</summary>
        public static List<int> ListNalTypes(byte[] au)
        {
            List<int> types = new List<int>();
            if (au == null)
            {
                return types;
            }

            int end = au.Length;
            int pos = FindStartCode(au, 0, end);
            while (pos >= 0)
            {
                int nalStart = pos + StartCodeLength(au, pos);
                if (nalStart < end)
                {
                    types.Add(au[nalStart] & 0x1F);
                }
                pos = FindStartCode(au, nalStart, end);
            }
            return types;
        }

        public static int FindStartCode(byte[] data, int from, int end)
        {
            for (int i = from; i + 2 < end; i++)
            {
                if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
                {
                    return i > from && data[i - 1] == 0 ? i - 1 : i;
                }
            }
            return -1;
        }

        public static int StartCodeLength(byte[] data, int pos)
        {
            return data[pos + 2] == 1 ? 3 : 4;
        }

        /// <summary>
        /// Removes emulation prevention bytes (00 00 03 xx -> 00 00 xx). Returns the number of
        /// bytes written to <paramref name="dst"/> (must hold at least <paramref name="length"/>).
        /// </summary>
        public static int UnescapeRbsp(byte[] src, int offset, int length, byte[] dst)
        {
            int zeros = 0;
            int written = 0;
            int end = offset + length;
            for (int i = offset; i < end; i++)
            {
                byte b = src[i];
                if (zeros >= 2 && b == 0x03)
                {
                    zeros = 0;
                    continue;
                }
                dst[written++] = b;
                zeros = b == 0 ? zeros + 1 : 0;
            }
            return written;
        }

        public static byte[] UnescapeRbsp(byte[] src)
        {
            byte[] tmp = new byte[src.Length];
            int n = UnescapeRbsp(src, 0, src.Length, tmp);
            Array.Resize(ref tmp, n);
            return tmp;
        }

        public static bool TryParseSeiNal(byte[] data, int offset, int length, out FrameJointMeta meta)
        {
            AccessUnitSei result = new AccessUnitSei();
            ParseSeiNal(data, offset, length, ref result);
            meta = result.FrameMeta;
            return meta != null;
        }

        public static void ParseSeiNal(byte[] data, int offset, int length, ref AccessUnitSei result)
        {
            if (length <= 0)
            {
                return;
            }
            byte[] rbsp = new byte[length];
            int rbspLength = UnescapeRbsp(data, offset, length, rbsp);
            ParseSeiRbsp(rbsp, rbspLength, ref result);
        }

        public static void ParseSeiRbsp(byte[] rbsp, int rbspLength, ref AccessUnitSei result)
        {
            int pos = 0;
            while (pos < rbspLength)
            {
                if (pos == rbspLength - 1 && rbsp[pos] == 0x80)
                {
                    break;
                }

                int payloadType = 0;
                while (pos < rbspLength && rbsp[pos] == 0xFF)
                {
                    payloadType += 255;
                    pos++;
                }
                if (pos >= rbspLength)
                {
                    return;
                }
                payloadType += rbsp[pos++];

                int payloadSize = 0;
                while (pos < rbspLength && rbsp[pos] == 0xFF)
                {
                    payloadSize += 255;
                    pos++;
                }
                if (pos >= rbspLength)
                {
                    return;
                }
                payloadSize += rbsp[pos++];

                if (pos + payloadSize > rbspLength)
                {
                    return;
                }

                if (payloadType == PayloadTypeUserDataUnregistered && payloadSize >= ProtocolUuid.Length)
                {
                    int bodyOffset = pos + ProtocolUuid.Length;
                    int bodyLength = payloadSize - ProtocolUuid.Length;
                    if (result.FrameMeta == null && UuidMatches(rbsp, pos, ProtocolUuid))
                    {
                        TryParseBody(rbsp, bodyOffset, bodyLength, out result.FrameMeta);
                    }
                    else if (result.CalibBundle == null && UuidMatches(rbsp, pos, CalibBundleUuid))
                    {
                        result.CalibBundle = CalibBundleSei.ParseBody(rbsp, bodyOffset, bodyLength);
                    }
                }

                pos += payloadSize;
            }
        }

        private static bool UuidMatches(byte[] data, int offset, byte[] uuid)
        {
            for (int i = 0; i < uuid.Length; i++)
            {
                if (data[offset + i] != uuid[i])
                {
                    return false;
                }
            }
            return true;
        }

        public static bool TryParseBody(byte[] b, int offset, int length, out FrameJointMeta meta)
        {
            meta = null;
            if (length < BodyHeaderSize || b[offset] != SupportedVersion)
            {
                return false;
            }

            byte flags = b[offset + 1];
            ushort port = ReadU16(b, offset + 2);
            uint hash = ReadU32(b, offset + 4);
            ulong seq = ReadU64(b, offset + 8);
            long tCam = unchecked((long)ReadU64(b, offset + 16));
            int offsetUs = unchecked((int)ReadU32(b, offset + 24));
            int jointCount = ReadU16(b, offset + 28);
            if (BodyHeaderSize + 4L * jointCount > length)
            {
                return false;
            }

            float[] positions = new float[jointCount];
            int p = offset + BodyHeaderSize;
            for (int i = 0; i < jointCount; i++)
            {
                positions[i] = ReadF32(b, p);
                p += 4;
            }

            meta = new FrameJointMeta(
                true,
                b[offset],
                flags,
                port,
                hash,
                seq,
                tCam,
                offsetUs,
                positions,
                unchecked((long)seq));
            return true;
        }

        internal static ushort ReadU16(byte[] b, int o)
        {
            return (ushort)(b[o] | (b[o + 1] << 8));
        }

        internal static uint ReadU32(byte[] b, int o)
        {
            return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        }

        private static ulong ReadU64(byte[] b, int o)
        {
            return ReadU32(b, o) | ((ulong)ReadU32(b, o + 4) << 32);
        }

        private static float ReadF32(byte[] b, int o)
        {
            if (BitConverter.IsLittleEndian)
            {
                return BitConverter.ToSingle(b, o);
            }
            byte[] tmp = { b[o + 3], b[o + 2], b[o + 1], b[o] };
            return BitConverter.ToSingle(tmp, 0);
        }

        private static void WriteF32(byte[] b, int o, float v)
        {
            byte[] tmp = BitConverter.GetBytes(v);
            if (!BitConverter.IsLittleEndian)
            {
                Array.Reverse(tmp);
            }
            Buffer.BlockCopy(tmp, 0, b, o, 4);
        }

        // ----------------------------------------------------------------- encoding (tests / offline)

        public static byte[] BuildBody(
            byte flags,
            ushort port,
            uint calibHash32,
            ulong frameSeq,
            long tCamNs,
            int timeOffsetUs,
            IList<float> positions)
        {
            int n = positions != null ? positions.Count : 0;
            byte[] body = new byte[BodyHeaderSize + 4 * n];
            body[0] = SupportedVersion;
            body[1] = flags;
            WriteU16(body, 2, port);
            WriteU32(body, 4, calibHash32);
            WriteU64(body, 8, frameSeq);
            WriteU64(body, 16, unchecked((ulong)tCamNs));
            WriteU32(body, 24, unchecked((uint)timeOffsetUs));
            WriteU16(body, 28, (ushort)n);
            WriteU16(body, 30, 0);
            for (int i = 0; i < n; i++)
            {
                WriteF32(body, BodyHeaderSize + 4 * i, positions[i]);
            }
            return body;
        }

        /// <summary>Builds a complete escaped SEI NAL unit (4-byte start code) carrying one sei_message.</summary>
        public static byte[] BuildSeiNal(int payloadType, byte[] payload, bool fourByteStartCode = true)
        {
            List<byte> rbsp = new List<byte>(payload.Length + 8);
            AppendFfCoded(rbsp, payloadType);
            AppendFfCoded(rbsp, payload.Length);
            rbsp.AddRange(payload);
            rbsp.Add(0x80);

            List<byte> nal = new List<byte>(rbsp.Count + 16);
            if (fourByteStartCode)
            {
                nal.Add(0);
            }
            nal.Add(0);
            nal.Add(0);
            nal.Add(1);
            nal.Add(0x06);
            nal.AddRange(EscapeRbsp(rbsp));
            return nal.ToArray();
        }

        public static byte[] BuildProtocolSeiNal(byte[] body, bool fourByteStartCode = true)
        {
            return BuildSeiNal(PayloadTypeUserDataUnregistered, WithUuid(ProtocolUuid, body), fourByteStartCode);
        }

        public static byte[] BuildCalibBundleSeiNal(byte[] body, bool fourByteStartCode = true)
        {
            return BuildSeiNal(PayloadTypeUserDataUnregistered, WithUuid(CalibBundleUuid, body), fourByteStartCode);
        }

        public static byte[] WithUuid(byte[] uuid, byte[] body)
        {
            byte[] payload = new byte[uuid.Length + body.Length];
            Buffer.BlockCopy(uuid, 0, payload, 0, uuid.Length);
            Buffer.BlockCopy(body, 0, payload, uuid.Length, body.Length);
            return payload;
        }

        public static byte[] EscapeRbsp(IList<byte> rbsp)
        {
            List<byte> output = new List<byte>(rbsp.Count + rbsp.Count / 64 + 4);
            int zeros = 0;
            for (int i = 0; i < rbsp.Count; i++)
            {
                byte b = rbsp[i];
                if (zeros >= 2 && b <= 3)
                {
                    output.Add(0x03);
                    zeros = 0;
                }
                output.Add(b);
                zeros = b == 0 ? zeros + 1 : 0;
            }
            return output.ToArray();
        }

        private static void AppendFfCoded(List<byte> output, int value)
        {
            while (value >= 255)
            {
                output.Add(0xFF);
                value -= 255;
            }
            output.Add((byte)value);
        }

        internal static void WriteU16(byte[] b, int o, ushort v)
        {
            b[o] = (byte)v;
            b[o + 1] = (byte)(v >> 8);
        }

        internal static void WriteU32(byte[] b, int o, uint v)
        {
            b[o] = (byte)v;
            b[o + 1] = (byte)(v >> 8);
            b[o + 2] = (byte)(v >> 16);
            b[o + 3] = (byte)(v >> 24);
        }

        private static void WriteU64(byte[] b, int o, ulong v)
        {
            WriteU32(b, o, (uint)v);
            WriteU32(b, o + 4, (uint)(v >> 32));
        }

        public static byte[] FromHex(string hex)
        {
            byte[] b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++)
            {
                b[i] = Convert.ToByte(hex.Substring(2 * i, 2), 16);
            }
            return b;
        }

        public static string ToHex(byte[] data)
        {
            return data == null ? string.Empty : BitConverter.ToString(data).Replace("-", string.Empty).ToLowerInvariant();
        }
    }

    /// <summary>
    /// Bounded PTS-keyed ring table (mirror of com.xrobotoolkit.video.FrameMetaRing).
    /// Lookups require an exact key match so dropped frames never drift onto neighbours.
    /// </summary>
    public sealed class FrameMetaRing
    {
        public const int DefaultCapacity = 64;

        private readonly long[] _keys;
        private readonly FrameJointMeta[] _values;
        private readonly object _lock = new object();

        public int Capacity { get; }

        public FrameMetaRing(int capacity = DefaultCapacity)
        {
            Capacity = Math.Max(1, capacity);
            _keys = new long[Capacity];
            _values = new FrameJointMeta[Capacity];
            Clear();
        }

        public void Put(long pts, FrameJointMeta meta)
        {
            if (pts < 0 || meta == null)
            {
                return;
            }
            lock (_lock)
            {
                int slot = (int)(pts % Capacity);
                _keys[slot] = pts;
                _values[slot] = meta;
            }
        }

        public bool TryGet(long pts, out FrameJointMeta meta)
        {
            lock (_lock)
            {
                if (pts >= 0)
                {
                    int slot = (int)(pts % Capacity);
                    if (_keys[slot] == pts)
                    {
                        meta = _values[slot];
                        return meta != null;
                    }
                }
            }
            meta = null;
            return false;
        }

        public void Clear()
        {
            lock (_lock)
            {
                for (int i = 0; i < Capacity; i++)
                {
                    _keys[i] = -1;
                    _values[i] = null;
                }
            }
        }
    }

    /// <summary>
    /// Managed model of the Java decoder's AU -> PTS -> render binding logic, used by the
    /// Editor offline receiver and by unit tests to prove the binding is drift-free.
    /// </summary>
    public sealed class SeiFrameBinder
    {
        private readonly FrameMetaRing _ring;
        private long _lastQueuedPts;

        public long SeiFrames { get; private set; }
        public long NoSeiFrames { get; private set; }

        public SeiFrameBinder(int capacity = FrameMetaRing.DefaultCapacity)
        {
            _ring = new FrameMetaRing(capacity);
        }

        public void Reset()
        {
            _ring.Clear();
            _lastQueuedPts = 0;
        }

        /// <summary>Returns the PTS that would be passed to MediaCodec.queueInputBuffer.</summary>
        public long OnAccessUnit(byte[] au, int offset, int length)
        {
            return OnAccessUnit(au, offset, length, out _);
        }

        /// <summary>Same as <see cref="OnAccessUnit(byte[],int,int)"/> and also returns any Type B CALIB_BUNDLE SEI.</summary>
        public long OnAccessUnit(byte[] au, int offset, int length, out CalibBundleSei calibBundle)
        {
            long pts;
            H264SeiCodec.AccessUnitSei parsed = H264SeiCodec.ParseAll(au, offset, length);
            calibBundle = parsed.CalibBundle;
            FrameJointMeta meta = parsed.FrameMeta;
            if (meta != null && meta.FrameSeq > 0)
            {
                pts = unchecked((long)meta.FrameSeq);
                if (pts <= _lastQueuedPts)
                {
                    _ring.Clear();
                }
                SeiFrames++;
            }
            else
            {
                pts = _lastQueuedPts + 1;
                meta = FrameJointMeta.NoSei(pts);
                NoSeiFrames++;
            }
            _ring.Put(pts, meta);
            _lastQueuedPts = pts;
            return pts;
        }

        /// <summary>Resolves metadata for a rendered output frame by its presentationTimeUs.</summary>
        public FrameJointMeta OnFrameRendered(long presentationTimeUs)
        {
            return _ring.TryGet(presentationTimeUs, out FrameJointMeta meta)
                ? meta
                : FrameJointMeta.NoSei(presentationTimeUs);
        }
    }
}

namespace XRoboToolkit.UrdfOverlay
{
    /// <summary>
    /// SEI Type B: static CALIB_BUNDLE carried on IDR access units (protocol v1.1 section 4).
    /// Mirror of com.xrobotoolkit.video.CalibBundleSei.
    /// </summary>
    public sealed class CalibBundleSei
    {
        public const int HeaderSize = 12;
        public const byte EncodingRawJson = 0;
        public const byte EncodingGzipJson = 1;
        /// <summary>Decompression bomb guard: uncompressed_len must be in (0, 512 KiB].</summary>
        public const uint MaxUncompressedLen = 524288;

        public byte Version { get; }
        public byte Encoding { get; }
        public uint CalibHash32 { get; }
        public uint UncompressedLen { get; }
        public byte[] Payload { get; }

        public CalibBundleSei(byte version, byte encoding, uint calibHash32, uint uncompressedLen, byte[] payload)
        {
            Version = version;
            Encoding = encoding;
            CalibHash32 = calibHash32;
            UncompressedLen = uncompressedLen;
            Payload = payload ?? new byte[0];
        }

        public bool IsHeaderValid =>
            Version == 1 &&
            (Encoding == EncodingRawJson || Encoding == EncodingGzipJson) &&
            UncompressedLen > 0 &&
            UncompressedLen <= MaxUncompressedLen;

        public static CalibBundleSei ParseBody(byte[] b, int offset, int length)
        {
            if (length < HeaderSize)
            {
                return null;
            }
            byte[] payload = new byte[length - HeaderSize];
            Buffer.BlockCopy(b, offset + HeaderSize, payload, 0, payload.Length);
            return new CalibBundleSei(
                b[offset],
                b[offset + 1],
                H264SeiCodec.ReadU32(b, offset + 4),
                H264SeiCodec.ReadU32(b, offset + 8),
                payload);
        }

        /// <summary>Builds a Type B body (header + raw or gzip payload) for tests / offline simulation.</summary>
        public static byte[] BuildBody(byte encoding, uint calibHash32, string json, uint? uncompressedLenOverride = null)
        {
            byte[] raw = System.Text.Encoding.UTF8.GetBytes(json ?? string.Empty);
            byte[] payload = raw;
            if (encoding == EncodingGzipJson)
            {
                using (MemoryStream ms = new MemoryStream())
                {
                    using (GZipStream gz = new GZipStream(ms, CompressionLevel.Optimal, true))
                    {
                        gz.Write(raw, 0, raw.Length);
                    }
                    payload = ms.ToArray();
                }
            }
            byte[] body = new byte[HeaderSize + payload.Length];
            body[0] = 1;
            body[1] = encoding;
            H264SeiCodec.WriteU16(body, 2, 0);
            H264SeiCodec.WriteU32(body, 4, calibHash32);
            H264SeiCodec.WriteU32(body, 8, uncompressedLenOverride ?? (uint)raw.Length);
            Buffer.BlockCopy(payload, 0, body, HeaderSize, payload.Length);
            return body;
        }

        /// <summary>
        /// Decodes the payload to JSON text, enforcing the 512 KiB guard and an exact
        /// uncompressed_len match (never inflates more than uncompressed_len + 1 bytes).
        /// </summary>
        public bool TryDecodeJson(out string json, out string error)
        {
            json = null;
            error = null;
            if (!IsHeaderValid)
            {
                error = $"invalid CALIB_BUNDLE SEI header: version={Version} encoding={Encoding} uncompressed_len={UncompressedLen}";
                return false;
            }
            int expected = (int)UncompressedLen;
            try
            {
                byte[] output;
                if (Encoding == EncodingRawJson)
                {
                    if (Payload.Length != expected)
                    {
                        error = $"raw payload length {Payload.Length} != uncompressed_len {expected}";
                        return false;
                    }
                    output = Payload;
                }
                else
                {
                    output = new byte[expected];
                    using (MemoryStream ms = new MemoryStream(Payload))
                    using (GZipStream gz = new GZipStream(ms, CompressionMode.Decompress))
                    {
                        int total = 0;
                        while (total < expected)
                        {
                            int n = gz.Read(output, total, expected - total);
                            if (n <= 0)
                            {
                                break;
                            }
                            total += n;
                        }
                        if (total != expected)
                        {
                            error = $"gzip inflated {total} bytes, expected {expected}";
                            return false;
                        }
                        byte[] probe = new byte[1];
                        if (gz.Read(probe, 0, 1) > 0)
                        {
                            error = $"gzip payload exceeds uncompressed_len {expected}";
                            return false;
                        }
                    }
                }
                json = System.Text.Encoding.UTF8.GetString(output);
                return true;
            }
            catch (Exception ex)
            {
                error = $"{ex.GetType().Name}: {ex.Message}";
                return false;
            }
        }
    }

    /// <summary>
    /// O(1) calib_hash32 de-duplication for Type B (mirror of com.xrobotoolkit.video.CalibBundleDeduper).
    /// </summary>
    public sealed class CalibBundleDeduper
    {
        public const int DefaultCapacity = 4;

        private readonly uint[] _hashes;
        private int _next;
        private int _count;

        public CalibBundleDeduper(int capacity = DefaultCapacity)
        {
            _hashes = new uint[Math.Max(1, capacity)];
        }

        public bool Contains(uint hash)
        {
            for (int i = 0; i < _count; i++)
            {
                if (_hashes[i] == hash)
                {
                    return true;
                }
            }
            return false;
        }

        public void Add(uint hash)
        {
            if (Contains(hash))
            {
                return;
            }
            _hashes[_next] = hash;
            _next = (_next + 1) % _hashes.Length;
            if (_count < _hashes.Length)
            {
                _count++;
            }
        }

        public void Clear()
        {
            _next = 0;
            _count = 0;
        }
    }

    /// <summary>
    /// Stream-side CALIB_BUNDLE ingestion matching the Java decoder: Type B bundles are skipped
    /// in O(1) when their calib_hash32 was decoded recently, otherwise size-guarded, inflated and
    /// emitted; a Type A clear (calib_available=0, calib_hash32=0) resets de-duplication.
    /// </summary>
    public sealed class CalibBundleSeiIngestor
    {
        private readonly CalibBundleDeduper _deduper = new CalibBundleDeduper();
        private bool _cleared;

        public int Decoded { get; private set; }
        public int Deduped { get; private set; }
        public int Rejected { get; private set; }
        public int Clears { get; private set; }
        public string LastError { get; private set; } = string.Empty;

        public void Reset()
        {
            _deduper.Clear();
            _cleared = false;
        }

        /// <summary>Returns true and the decoded JSON when a new bundle must be delivered to Unity.</summary>
        public bool Ingest(H264SeiCodec.AccessUnitSei sei, out uint hash, out string json)
        {
            hash = 0;
            json = null;
            if (sei.FrameMeta != null)
            {
                bool cleared = !sei.FrameMeta.CalibAvailable && sei.FrameMeta.CalibHash32 == 0;
                if (cleared && !_cleared)
                {
                    Clears++;
                    _deduper.Clear();
                }
                _cleared = cleared;
            }

            CalibBundleSei calib = sei.CalibBundle;
            if (calib == null)
            {
                return false;
            }
            if (_deduper.Contains(calib.CalibHash32))
            {
                Deduped++;
                return false;
            }
            if (!calib.TryDecodeJson(out json, out string error))
            {
                Rejected++;
                LastError = error;
                json = null;
                return false;
            }
            _deduper.Add(calib.CalibHash32);
            Decoded++;
            hash = calib.CalibHash32;
            return true;
        }
    }

    /// <summary>
    /// Unity-side cache of parsed CALIB_BUNDLEs keyed by calib_hash32 (LRU, capacity larger than the
    /// decoder de-dup window). The rendered frame's Type A calib_hash32 selects the bundle, so the
    /// overlay always uses exactly the calibration the robot used for that frame.
    /// </summary>
    public sealed class CalibrationBundleCache
    {
        public const int DefaultCapacity = 8;

        private readonly int _capacity;
        private readonly LinkedList<KeyValuePair<uint, CalibrationBundle>> _lru = new LinkedList<KeyValuePair<uint, CalibrationBundle>>();

        public int Count => _lru.Count;
        public int Generation { get; private set; }
        public string LastError { get; private set; } = string.Empty;

        public CalibrationBundleCache(int capacity = DefaultCapacity)
        {
            _capacity = Math.Max(1, capacity);
        }

        /// <summary>Parses and installs a bundle JSON under <paramref name="hash"/>. Returns false on parse errors.</summary>
        public bool Install(uint hash, string json)
        {
            if (!CalibrationBundleParser.TryParse(json, out CalibrationBundle bundle, out string error))
            {
                LastError = $"0x{hash:x8}: {error}";
                return false;
            }
            if (bundle.CalibHash32 != 0 && bundle.CalibHash32 != hash)
            {
                // The SEI header hash is authoritative for frame binding; keep the JSON value for display.
                LastError = $"0x{hash:x8}: JSON calib_hash32 0x{bundle.CalibHash32:x8} differs from SEI header";
            }
            Remove(hash);
            _lru.AddFirst(new KeyValuePair<uint, CalibrationBundle>(hash, bundle));
            while (_lru.Count > _capacity)
            {
                _lru.RemoveLast();
            }
            Generation++;
            return true;
        }

        public bool TryGet(uint hash, out CalibrationBundle bundle)
        {
            for (LinkedListNode<KeyValuePair<uint, CalibrationBundle>> n = _lru.First; n != null; n = n.Next)
            {
                if (n.Value.Key == hash)
                {
                    bundle = n.Value.Value;
                    if (n != _lru.First)
                    {
                        _lru.Remove(n);
                        _lru.AddFirst(n);
                    }
                    return true;
                }
            }
            bundle = null;
            return false;
        }

        public void Clear()
        {
            _lru.Clear();
            Generation++;
        }

        private void Remove(uint hash)
        {
            for (LinkedListNode<KeyValuePair<uint, CalibrationBundle>> n = _lru.First; n != null; n = n.Next)
            {
                if (n.Value.Key == hash)
                {
                    _lru.Remove(n);
                    return;
                }
            }
        }
    }
}
