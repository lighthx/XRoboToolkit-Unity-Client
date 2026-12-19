import com.xrobotoolkit.video.CalibBundleDeduper;
import com.xrobotoolkit.video.CalibBundleSei;
import com.xrobotoolkit.video.FrameMetaRing;
import com.xrobotoolkit.video.H264SeiParser;
import com.xrobotoolkit.video.SeiFrameMeta;

/**
 * Desktop (JVM) unit test for the Android SEI parser sources in
 * Assets/Plugins/Android/XRoboVideo. Golden vectors come from
 * Assets/Editor/UrdfOverlay/TestData/sei_golden_vectors.txt (scripts/pico/sei_golden_vectors.py).
 *
 * Run: scripts/pico/run_java_sei_tests.sh
 */
public final class SeiParserJavaTest {
    static final java.util.Map<String, String> VEC = new java.util.HashMap<String, String>();
    static String V1, V2, V3, V4, V5;

    private static int passed;

    public static void main(String[] args) throws Exception {
        java.util.List<String> lines = java.nio.file.Files.readAllLines(java.nio.file.Paths.get(args[0]));
        for (String line : lines) {
            int eq = line.indexOf('=');
            if (!line.startsWith("#") && eq > 0) {
                VEC.put(line.substring(0, eq), line.substring(eq + 1).trim());
            }
        }
        V1 = VEC.get("V1_ESCAPED_IDR_AU");
        V2 = VEC.get("V2_LARGE_3B_AU");
        V3 = VEC.get("V3_MULTI_SEI_AU");
        V4 = VEC.get("V4_FOREIGN_ONLY_AU");
        V5 = VEC.get("V5_NO_SEI_AU");
        String expectedJson = new String(java.nio.file.Files.readAllBytes(java.nio.file.Paths.get(args[1])), "UTF-8");

        SeiFrameMeta m1 = parse(V1);
        check(m1 != null && m1.hasSei, "V1 parsed");
        check(m1.version == 1 && m1.flags == 7 && m1.port == 12345, "V1 header");
        check(m1.calibHash32 == 1L && m1.frameSeq == 1L && m1.pts == 1L, "V1 hash/seq");
        check(m1.tCamNs == 0x0300000200000100L, "V1 t_cam_ns after RBSP unescape");
        check(m1.timeOffsetUs == -2500, "V1 time_offset_us signed");
        float[] p1 = m1.getPositions();
        check(p1.length == 3 && p1[0] == 0f && p1[1] == 1.5f && p1[2] == -0.25f, "V1 positions");
        check(H264SeiParser.containsKeyframe(bytes(V1), 0, bytes(V1).length), "V1 keyframe");

        SeiFrameMeta m2 = parse(V2);
        check(m2 != null && m2.jointCount == 60 && m2.port == 12346, "V2 payloadSize>=255 (0xFF ext)");
        check(m2.calibHash32 == 0x12345678L && m2.frameSeq == 4242L, "V2 hash/seq");
        check(m2.tCamNs == 1766106000123456789L && m2.timeOffsetUs == 1000, "V2 time");
        float[] p2 = m2.getPositions();
        check(Math.abs(p2[0] + 0.3f) < 1e-6 && Math.abs(p2[59] - 0.29f) < 1e-6 && p2[30] == 0f, "V2 positions");
        check(!H264SeiParser.containsKeyframe(bytes(V2), 0, bytes(V2).length), "V2 not keyframe");

        SeiFrameMeta m3 = parse(V3);
        check(m3 != null && m3.port == 12347 && m3.calibHash32 == 0xDEADBEEFL && m3.frameSeq == 77L, "V3 multi-SEI picks protocol UUID");
        check(m3.jointCount == 1 && m3.getPositions()[0] == 0.5f, "V3 positions");

        check(parse(V4) == null, "V4 foreign UUID ignored");
        check(parse(V5) == null, "V5 legacy AU without SEI");

        // RBSP unescape exhaustive patterns.
        byte[] esc = bytes("000003001100000301110000030211000003031180");
        byte[] out = new byte[esc.length];
        int n = H264SeiParser.unescapeRbsp(esc, 0, esc.length, out);
        check(hex(out, n).equals("00000011000001110000021100000311" + "80"), "unescape 00 00 03 xx");

        // Truncated SEI must not throw.
        byte[] v1 = bytes(V1);
        for (int cut = 1; cut < v1.length; cut += 7) {
            H264SeiParser.parseAccessUnit(v1, 0, cut);
        }
        check(true, "truncated AUs do not throw");

        // Ring table: exact matching, eviction, no drift on dropped frames.
        FrameMetaRing ring = new FrameMetaRing(64);
        for (long seq = 1; seq <= 200; seq++) {
            if (seq % 5 == 0) {
                continue; // dropped at the sender/decoder
            }
            ring.put(seq, new SeiFrameMeta(true, 1, 1, 12345, 9, seq, seq * 10, 0, new float[] {seq}, seq));
        }
        check(ring.get(195) == null, "ring dropped frame has no meta (no neighbour drift)");
        check(ring.get(199) != null && ring.get(199).frameSeq == 199 && ring.get(199).getPositions()[0] == 199f, "ring exact hit");
        check(ring.get(130) == null, "ring evicted beyond capacity");
        check(ring.get(137) != null && ring.get(137).frameSeq == 137, "ring within capacity");

        // ---------------- Type B (CALIB_BUNDLE) ----------------
        H264SeiParser.Result b1 = H264SeiParser.parseAll(bytes(VEC.get("B1_GZIP_IDR_AU")), 0, bytes(VEC.get("B1_GZIP_IDR_AU")).length);
        check(b1.frameMeta != null && b1.frameMeta.frameSeq == 1001 && b1.frameMeta.calibHash32 == 0x12345678L, "B1 Type A alongside Type B");
        check(b1.calibBundle != null && b1.calibBundle.encoding == 1 && b1.calibBundle.calibHash32 == 0x12345678L, "B1 Type B header");
        check(b1.calibBundle.uncompressedLen == Long.parseLong(VEC.get("B_JSON_LEN")), "B1 uncompressed_len");
        String json1 = b1.calibBundle.decodeJson();
        check(json1.equals(expectedJson), "B1 gzip decode == sample_calib_bundle.json");

        H264SeiParser.Result b2 = H264SeiParser.parseAll(bytes(VEC.get("B2_RAW_SAME_NAL_AU")), 0, bytes(VEC.get("B2_RAW_SAME_NAL_AU")).length);
        check(b2.calibBundle != null && b2.calibBundle.encoding == 0 && b2.calibBundle.calibHash32 == 0x03000000L, "B2 raw Type B (escaped header)");
        check(b2.frameMeta != null && b2.frameMeta.frameSeq == 2002 && b2.frameMeta.jointCount == 0, "B2 Type A in same NAL");
        String json2 = b2.calibBundle.decodeJson();
        check(json2.length() == Integer.parseInt(VEC.get("B_SMALL_JSON_LEN")) && json2.contains("\"available\":false"), "B2 raw decode");

        H264SeiParser.Result b3 = H264SeiParser.parseAll(bytes(VEC.get("B3_OVERSIZE_AU")), 0, bytes(VEC.get("B3_OVERSIZE_AU")).length);
        check(b3.calibBundle != null && !b3.calibBundle.isHeaderValid(), "B3 oversize header invalid");
        boolean threw = false;
        try {
            b3.calibBundle.decodeJson();
        } catch (java.io.IOException e) {
            threw = true;
        }
        check(threw, "B3 uncompressed_len > 512 KiB rejected");

        // gzip whose inflated size disagrees with uncompressed_len must be rejected.
        CalibBundleSei lying = new CalibBundleSei(1, 1, 7, 10, java.util.Arrays.copyOf(new byte[0], 0));
        threw = false;
        try {
            lying.decodeJson();
        } catch (java.io.IOException e) {
            threw = true;
        }
        check(threw, "corrupt gzip rejected");

        SeiFrameMeta b4 = parse(VEC.get("B4_CLEAR_AU"));
        check(b4 != null && !b4.isCalibAvailable() && b4.calibHash32 == 0L, "B4 clear signal");

        CalibBundleDeduper dedup = new CalibBundleDeduper(4);
        check(!dedup.contains(0x12345678L), "dedup empty");
        dedup.add(0x12345678L);
        check(dedup.contains(0x12345678L), "dedup O(1) hit");
        for (long h = 1; h <= 4; h++) {
            dedup.add(h);
        }
        check(!dedup.contains(0x12345678L), "dedup bounded eviction");
        dedup.clear();
        check(!dedup.contains(1L), "dedup clear");

        System.out.println("JAVA_SEI_PARSER_TEST=PASS (" + passed + " checks)");
    }

    static SeiFrameMeta parse(String hex) {
        byte[] b = bytes(hex);
        return H264SeiParser.parseAccessUnit(b, 0, b.length);
    }

    static void check(boolean cond, String what) {
        if (!cond) {
            System.out.println("JAVA_SEI_PARSER_TEST=FAIL: " + what);
            System.exit(1);
        }
        passed++;
    }

    static byte[] bytes(String hex) {
        byte[] b = new byte[hex.length() / 2];
        for (int i = 0; i < b.length; i++) {
            b[i] = (byte) Integer.parseInt(hex.substring(2 * i, 2 * i + 2), 16);
        }
        return b;
    }

    static String hex(byte[] b, int n) {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < n; i++) {
            sb.append(String.format("%02x", b[i] & 0xFF));
        }
        return sb.toString();
    }
}
