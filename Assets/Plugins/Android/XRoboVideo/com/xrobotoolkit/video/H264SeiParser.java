package com.xrobotoolkit.video;

/**
 * Pure-Java (no Android dependency) parser for the pico-urdf-overlay protocol v1
 * H.264 SEI embedded in Annex-B access units.
 *
 * Steps (protocol v1.1 sections 2-5):
 *  1. scan Annex-B NAL units (3-byte 00 00 01 and 4-byte 00 00 00 01 start codes);
 *  2. for nal_unit_type == 6, remove emulation prevention bytes (00 00 03 xx -> 00 00 xx);
 *  3. iterate SEI messages (0xFF-extended payloadType / payloadSize), possibly several per
 *     NAL and several SEI NALs per AU;
 *  4. match payloadType == 5 and the 16-byte UUID: ...00 01 = Type A (per-frame joints),
 *     ...00 02 = Type B (CALIB_BUNDLE on IDR);
 *  5. decode the little-endian bodies.
 *
 * Mirrors Assets/Scripts/UrdfOverlay/H264SeiCodec.cs byte-for-byte (shared golden vectors).
 */
public final class H264SeiParser {
    public static final int NAL_TYPE_SLICE_IDR = 5;
    public static final int NAL_TYPE_SEI = 6;
    public static final int NAL_TYPE_SPS = 7;
    public static final int SEI_PAYLOAD_USER_DATA_UNREGISTERED = 5;
    public static final int BODY_HEADER_SIZE = 32;
    public static final int SUPPORTED_VERSION = 1;

    /** Type A (per-frame FrameJointMeta) UUID. */
    public static final byte[] PROTOCOL_UUID = new byte[] {
        (byte) 0xc0, (byte) 0x5c, (byte) 0xe0, (byte) 0xe1,
        (byte) 0x3d, (byte) 0x01, (byte) 0x4c, (byte) 0xa1,
        (byte) 0xb0, (byte) 0x01, (byte) 0x5e, (byte) 0x1f,
        (byte) 0x7a, (byte) 0x3e, (byte) 0x00, (byte) 0x01
    };

    /** Type B (CALIB_BUNDLE) UUID. */
    public static final byte[] CALIB_BUNDLE_UUID = new byte[] {
        (byte) 0xc0, (byte) 0x5c, (byte) 0xe0, (byte) 0xe1,
        (byte) 0x3d, (byte) 0x01, (byte) 0x4c, (byte) 0xa1,
        (byte) 0xb0, (byte) 0x01, (byte) 0x5e, (byte) 0x1f,
        (byte) 0x7a, (byte) 0x3e, (byte) 0x00, (byte) 0x02
    };

    /** Both SEI messages found in one access unit (either may be null). */
    public static final class Result {
        public SeiFrameMeta frameMeta;
        public CalibBundleSei calibBundle;
    }

    private H264SeiParser() {
    }

    /**
     * Parses the first Type A SEI found in an Annex-B access unit.
     *
     * @return parsed metadata (pts == frameSeq), or null when the AU carries no matching SEI.
     */
    public static SeiFrameMeta parseAccessUnit(byte[] au, int offset, int length) {
        return parseAll(au, offset, length).frameMeta;
    }

    /** Parses the first Type A and the first Type B SEI messages of an access unit. */
    public static Result parseAll(byte[] au, int offset, int length) {
        Result result = new Result();
        if (au == null || length <= 0 || offset < 0 || offset + length > au.length) {
            return result;
        }
        int end = offset + length;
        int pos = findStartCode(au, offset, end);
        while (pos >= 0) {
            int nalStart = pos + startCodeLength(au, pos);
            int next = findStartCode(au, nalStart, end);
            int nalEnd = next >= 0 ? next : end;
            // Trailing zero bytes belong to the next start code (trailing_zero_8bits).
            while (nalEnd > nalStart && au[nalEnd - 1] == 0) {
                nalEnd--;
            }
            if (nalEnd > nalStart && (au[nalStart] & 0x1F) == NAL_TYPE_SEI) {
                parseSeiNal(au, nalStart + 1, nalEnd - nalStart - 1, result);
                if (result.frameMeta != null && result.calibBundle != null) {
                    break;
                }
            }
            pos = next;
        }
        return result;
    }

    /** True when the access unit contains an IDR slice or an SPS (decoder can (re)start here). */
    public static boolean containsKeyframe(byte[] au, int offset, int length) {
        if (au == null || length <= 0) {
            return false;
        }
        int end = offset + length;
        int pos = findStartCode(au, offset, end);
        while (pos >= 0) {
            int nalStart = pos + startCodeLength(au, pos);
            if (nalStart < end) {
                int type = au[nalStart] & 0x1F;
                if (type == NAL_TYPE_SLICE_IDR || type == NAL_TYPE_SPS) {
                    return true;
                }
            }
            pos = findStartCode(au, nalStart, end);
        }
        return false;
    }

    /** Returns the index of the first byte of the next 3-byte 00 00 01 pattern at or after {@code from}. */
    static int findStartCode(byte[] data, int from, int end) {
        for (int i = from; i + 2 < end; i++) {
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1) {
                // Prefer the 4-byte form when a leading zero precedes the 3-byte pattern.
                if (i > from && data[i - 1] == 0) {
                    return i - 1;
                }
                return i;
            }
        }
        return -1;
    }

    static int startCodeLength(byte[] data, int pos) {
        return data[pos + 2] == 1 ? 3 : 4;
    }

    /**
     * Removes H.264 emulation prevention bytes: any 0x03 that follows two consecutive zero
     * bytes is dropped (00 00 03 00/01/02/03 -> 00 00 00/01/02/03).
     *
     * @return number of bytes written into {@code dst} (dst must hold at least {@code length} bytes).
     */
    public static int unescapeRbsp(byte[] src, int offset, int length, byte[] dst) {
        int zeros = 0;
        int out = 0;
        int end = offset + length;
        for (int i = offset; i < end; i++) {
            int b = src[i] & 0xFF;
            if (zeros >= 2 && b == 0x03) {
                zeros = 0;
                continue;
            }
            dst[out++] = (byte) b;
            zeros = b == 0 ? zeros + 1 : 0;
        }
        return out;
    }

    /** Parses one SEI NAL payload (bytes after the 1-byte NAL header, still escaped). */
    public static void parseSeiNal(byte[] data, int offset, int length, Result result) {
        if (length <= 0) {
            return;
        }
        byte[] rbsp = new byte[length];
        int rbspLen = unescapeRbsp(data, offset, length, rbsp);
        parseSeiRbsp(rbsp, rbspLen, result);
    }

    /** Iterates sei_message()s inside an unescaped SEI RBSP, filling the first Type A / Type B. */
    public static void parseSeiRbsp(byte[] rbsp, int rbspLen, Result result) {
        int pos = 0;
        while (pos < rbspLen) {
            // rbsp_trailing_bits: stop bit 0x80 as the final byte.
            if (pos == rbspLen - 1 && (rbsp[pos] & 0xFF) == 0x80) {
                break;
            }
            int payloadType = 0;
            while (pos < rbspLen && (rbsp[pos] & 0xFF) == 0xFF) {
                payloadType += 255;
                pos++;
            }
            if (pos >= rbspLen) {
                return;
            }
            payloadType += rbsp[pos++] & 0xFF;

            int payloadSize = 0;
            while (pos < rbspLen && (rbsp[pos] & 0xFF) == 0xFF) {
                payloadSize += 255;
                pos++;
            }
            if (pos >= rbspLen) {
                return;
            }
            payloadSize += rbsp[pos++] & 0xFF;

            if (payloadSize < 0 || pos + payloadSize > rbspLen) {
                return; // truncated / malformed
            }
            if (payloadType == SEI_PAYLOAD_USER_DATA_UNREGISTERED && payloadSize >= PROTOCOL_UUID.length) {
                int bodyOffset = pos + PROTOCOL_UUID.length;
                int bodyLength = payloadSize - PROTOCOL_UUID.length;
                if (result.frameMeta == null && uuidMatches(rbsp, pos, PROTOCOL_UUID)) {
                    result.frameMeta = parseBody(rbsp, bodyOffset, bodyLength);
                } else if (result.calibBundle == null && uuidMatches(rbsp, pos, CALIB_BUNDLE_UUID)) {
                    result.calibBundle = parseCalibBundleBody(rbsp, bodyOffset, bodyLength);
                }
            }
            pos += payloadSize;
        }
    }

    static boolean uuidMatches(byte[] data, int offset, byte[] uuid) {
        for (int i = 0; i < uuid.length; i++) {
            if (data[offset + i] != uuid[i]) {
                return false;
            }
        }
        return true;
    }

    /** Decodes the Type B body header (12 bytes) and copies the payload. Returns null when malformed. */
    public static CalibBundleSei parseCalibBundleBody(byte[] b, int offset, int length) {
        if (length < CalibBundleSei.HEADER_SIZE) {
            return null;
        }
        int version = b[offset] & 0xFF;
        int encoding = b[offset + 1] & 0xFF;
        long hash = readU32(b, offset + 4);
        long uncompressedLen = readU32(b, offset + 8);
        int payloadLen = length - CalibBundleSei.HEADER_SIZE;
        byte[] payload = new byte[payloadLen];
        System.arraycopy(b, offset + CalibBundleSei.HEADER_SIZE, payload, 0, payloadLen);
        return new CalibBundleSei(version, encoding, hash, uncompressedLen, payload);
    }

    /** Decodes the little-endian body that follows the 16-byte UUID. */
    public static SeiFrameMeta parseBody(byte[] b, int offset, int length) {
        if (length < BODY_HEADER_SIZE) {
            return null;
        }
        int version = b[offset] & 0xFF;
        if (version != SUPPORTED_VERSION) {
            return null;
        }
        int flags = b[offset + 1] & 0xFF;
        int port = readU16(b, offset + 2);
        long calibHash32 = readU32(b, offset + 4);
        long frameSeq = readI64(b, offset + 8);
        long tCamNs = readI64(b, offset + 16);
        int timeOffsetUs = (int) readU32(b, offset + 24);
        int jointCount = readU16(b, offset + 28);
        if (BODY_HEADER_SIZE + 4L * jointCount > length) {
            return null;
        }
        float[] positions = new float[jointCount];
        int p = offset + BODY_HEADER_SIZE;
        for (int i = 0; i < jointCount; i++) {
            positions[i] = Float.intBitsToFloat((int) readU32(b, p));
            p += 4;
        }
        return new SeiFrameMeta(
                true, version, flags, port, calibHash32, frameSeq, tCamNs, timeOffsetUs, positions, frameSeq);
    }

    static int readU16(byte[] b, int o) {
        return (b[o] & 0xFF) | ((b[o + 1] & 0xFF) << 8);
    }

    static long readU32(byte[] b, int o) {
        return ((long) (b[o] & 0xFF))
                | ((long) (b[o + 1] & 0xFF) << 8)
                | ((long) (b[o + 2] & 0xFF) << 16)
                | ((long) (b[o + 3] & 0xFF) << 24);
    }

    static long readI64(byte[] b, int o) {
        return readU32(b, o) | (readU32(b, o + 4) << 32);
    }
}
