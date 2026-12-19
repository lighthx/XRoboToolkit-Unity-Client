package com.xrobotoolkit.video;

/**
 * Immutable per-frame joint metadata carried by the pico-urdf-overlay protocol v1
 * H.264 user_data_unregistered SEI (see pico-urdf-overlay-protocol-v1.md section 1.2).
 *
 * Instances are immutable so that the object bound to a rendered texture can be
 * handed to Unity C# without any further synchronization.
 */
public final class SeiFrameMeta {
    public static final int FLAG_JOINTS_VALID = 0x01;
    public static final int FLAG_TIME_OFFSET_APPLIED = 0x02;
    public static final int FLAG_CALIB_AVAILABLE = 0x04;

    /** Number of entries returned by {@link #getHeader()}. */
    public static final int HEADER_LENGTH = 10;

    private static final float[] EMPTY_POSITIONS = new float[0];

    public final boolean hasSei;
    public final int version;
    public final int flags;
    public final int port;
    /** Unsigned uint32 calib_hash32 widened to long. */
    public final long calibHash32;
    /** Unsigned uint64 frame_seq (values >= 2^63 are not expected in practice). */
    public final long frameSeq;
    public final long tCamNs;
    public final int timeOffsetUs;
    public final int jointCount;
    private final float[] positions;
    /** MediaCodec presentationTimeUs used for this access unit. */
    public final long pts;

    public SeiFrameMeta(
            boolean hasSei,
            int version,
            int flags,
            int port,
            long calibHash32,
            long frameSeq,
            long tCamNs,
            int timeOffsetUs,
            float[] positions,
            long pts) {
        this.hasSei = hasSei;
        this.version = version;
        this.flags = flags;
        this.port = port;
        this.calibHash32 = calibHash32 & 0xFFFFFFFFL;
        this.frameSeq = frameSeq;
        this.tCamNs = tCamNs;
        this.timeOffsetUs = timeOffsetUs;
        this.positions = positions != null ? positions : EMPTY_POSITIONS;
        this.jointCount = this.positions.length;
        this.pts = pts;
    }

    /** Metadata placeholder for access units without a protocol SEI (legacy robot streams). */
    public static SeiFrameMeta noSei(long pts) {
        return new SeiFrameMeta(false, 0, 0, 0, 0L, 0L, 0L, 0, EMPTY_POSITIONS, pts);
    }

    /** Returns a copy of this metadata bound to the given MediaCodec PTS. */
    public SeiFrameMeta withPts(long newPts) {
        return new SeiFrameMeta(
                hasSei, version, flags, port, calibHash32, frameSeq, tCamNs, timeOffsetUs, positions, newPts);
    }

    public boolean isJointsValid() {
        return (flags & FLAG_JOINTS_VALID) != 0;
    }

    public boolean isCalibAvailable() {
        return (flags & FLAG_CALIB_AVAILABLE) != 0;
    }

    /**
     * Packed header for a single JNI round trip from Unity:
     * [hasSei, version, flags, port, calibHash32, frameSeq, tCamNs, timeOffsetUs, jointCount, pts].
     */
    public long[] getHeader() {
        return new long[] {
            hasSei ? 1L : 0L,
            version,
            flags,
            port,
            calibHash32,
            frameSeq,
            tCamNs,
            timeOffsetUs,
            jointCount,
            pts
        };
    }

    /** Defensive copy of joint positions (radians, same order as CALIB_BUNDLE.sei_joint_names). */
    public float[] getPositions() {
        return positions.length == 0 ? EMPTY_POSITIONS : positions.clone();
    }

    float[] positionsUnsafe() {
        return positions;
    }

    @Override
    public String toString() {
        return "SeiFrameMeta{hasSei=" + hasSei + ", seq=" + frameSeq + ", pts=" + pts
                + ", port=" + port + ", flags=0x" + Integer.toHexString(flags)
                + ", hash=0x" + Long.toHexString(calibHash32) + ", joints=" + jointCount + "}";
    }
}
