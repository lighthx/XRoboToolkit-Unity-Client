package com.xrobotoolkit.video;

/**
 * Bounded PTS-keyed ring table binding MediaCodec input access units to their SEI
 * metadata. Lookups are exact (slot key must equal the requested PTS), so a frame that
 * was dropped by the decoder or by the SurfaceTexture BufferQueue can never cause a
 * neighbouring frame's joints to be reported (zero drift).
 */
public final class FrameMetaRing {
    public static final int DEFAULT_CAPACITY = 64;

    private final long[] keys;
    private final SeiFrameMeta[] values;
    private final int capacity;

    public FrameMetaRing() {
        this(DEFAULT_CAPACITY);
    }

    public FrameMetaRing(int capacity) {
        this.capacity = Math.max(1, capacity);
        this.keys = new long[this.capacity];
        this.values = new SeiFrameMeta[this.capacity];
        clear();
    }

    public int capacity() {
        return capacity;
    }

    public synchronized void put(long pts, SeiFrameMeta meta) {
        if (pts < 0 || meta == null) {
            return;
        }
        int slot = (int) (pts % capacity);
        keys[slot] = pts;
        values[slot] = meta;
    }

    /** Returns the metadata whose key exactly equals {@code pts}, or null if evicted/unknown. */
    public synchronized SeiFrameMeta get(long pts) {
        if (pts < 0) {
            return null;
        }
        int slot = (int) (pts % capacity);
        return keys[slot] == pts ? values[slot] : null;
    }

    public synchronized void clear() {
        for (int i = 0; i < capacity; i++) {
            keys[i] = -1L;
            values[i] = null;
        }
    }
}
