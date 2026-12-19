package com.xrobotoolkit.video;

import java.io.ByteArrayInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.Charset;
import java.util.zip.GZIPInputStream;

/**
 * SEI Type B (UUID c05ce0e1-3d01-4ca1-b001-5e1f7a3e0002): static CALIB_BUNDLE carried on IDR
 * access units (pico-urdf-overlay-protocol-v1.md v1.1 section 4).
 *
 * Body (little-endian): version u8 = 1, encoding u8 (0 = UTF-8 JSON, 1 = gzip RFC 1952),
 * reserved u16, calib_hash32 u32, uncompressed_len u32, payload[].
 */
public final class CalibBundleSei {
    public static final int HEADER_SIZE = 12;
    public static final int ENCODING_RAW_JSON = 0;
    public static final int ENCODING_GZIP_JSON = 1;
    /** Decompression bomb guard: uncompressed_len must be in (0, 512 KiB]. */
    public static final int MAX_UNCOMPRESSED_LEN = 524288;

    private static final Charset UTF8 = Charset.forName("UTF-8");

    public final int version;
    public final int encoding;
    /** Unsigned uint32 widened to long. */
    public final long calibHash32;
    public final long uncompressedLen;
    private final byte[] payload;

    public CalibBundleSei(int version, int encoding, long calibHash32, long uncompressedLen, byte[] payload) {
        this.version = version;
        this.encoding = encoding;
        this.calibHash32 = calibHash32 & 0xFFFFFFFFL;
        this.uncompressedLen = uncompressedLen & 0xFFFFFFFFL;
        this.payload = payload != null ? payload : new byte[0];
    }

    public int payloadLength() {
        return payload.length;
    }

    /** True when the header passes the protocol checks (version, encoding, size guard). */
    public boolean isHeaderValid() {
        return version == 1
                && (encoding == ENCODING_RAW_JSON || encoding == ENCODING_GZIP_JSON)
                && uncompressedLen > 0
                && uncompressedLen <= MAX_UNCOMPRESSED_LEN;
    }

    /**
     * Decodes the payload to the CALIB_BUNDLE JSON text.
     *
     * @throws IOException when the header is invalid, the payload is corrupt, or the decoded
     *     size does not match uncompressed_len (never inflates more than uncompressed_len + 1 bytes).
     */
    public String decodeJson() throws IOException {
        if (!isHeaderValid()) {
            throw new IOException("invalid CALIB_BUNDLE SEI header: version=" + version
                    + " encoding=" + encoding + " uncompressed_len=" + uncompressedLen);
        }
        int expected = (int) uncompressedLen;
        byte[] out;
        if (encoding == ENCODING_RAW_JSON) {
            if (payload.length != expected) {
                throw new IOException("raw payload length " + payload.length + " != uncompressed_len " + expected);
            }
            out = payload;
        } else {
            out = new byte[expected];
            InputStream in = new GZIPInputStream(new ByteArrayInputStream(payload), 8192);
            try {
                int total = 0;
                while (total < expected) {
                    int n = in.read(out, total, expected - total);
                    if (n < 0) {
                        break;
                    }
                    total += n;
                }
                if (total != expected) {
                    throw new IOException("gzip inflated " + total + " bytes, expected " + expected);
                }
                if (in.read() >= 0) {
                    throw new IOException("gzip payload exceeds uncompressed_len " + expected);
                }
            } finally {
                in.close();
            }
        }
        return new String(out, UTF8);
    }

    /** Decoded bundle ready for Unity (hash + JSON text). */
    public static final class Update {
        public final long calibHash32;
        public final String json;

        public Update(long calibHash32, String json) {
            this.calibHash32 = calibHash32 & 0xFFFFFFFFL;
            this.json = json;
        }

        public long getCalibHash32() {
            return calibHash32;
        }

        public String getJson() {
            return json;
        }
    }
}
