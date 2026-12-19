package com.xrobotoolkit.video;

/**
 * O(1) calib_hash32 de-duplication for SEI Type B: a bundle whose hash was decoded recently
 * is skipped without inflating or parsing. Capacity is intentionally smaller than the Unity
 * side bundle cache so every skipped hash is guaranteed to still be cached in Unity.
 */
public final class CalibBundleDeduper {
    public static final int DEFAULT_CAPACITY = 4;

    private final long[] hashes;
    private int next;
    private int count;

    public CalibBundleDeduper() {
        this(DEFAULT_CAPACITY);
    }

    public CalibBundleDeduper(int capacity) {
        hashes = new long[Math.max(1, capacity)];
    }

    public synchronized boolean contains(long hash) {
        for (int i = 0; i < count; i++) {
            if (hashes[i] == hash) {
                return true;
            }
        }
        return false;
    }

    public synchronized void add(long hash) {
        if (contains(hash)) {
            return;
        }
        hashes[next] = hash;
        next = (next + 1) % hashes.length;
        if (count < hashes.length) {
            count++;
        }
    }

    public synchronized void clear() {
        next = 0;
        count = 0;
    }
}
