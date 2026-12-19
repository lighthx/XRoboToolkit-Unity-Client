package com.xrobotoolkit.video;

import android.graphics.SurfaceTexture;
import android.media.MediaCodec;
import android.media.MediaFormat;
import android.util.Log;
import android.view.Surface;

import java.io.BufferedInputStream;
import java.io.DataInputStream;
import java.io.EOFException;
import java.io.IOException;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.ByteBuffer;
import java.util.concurrent.ConcurrentLinkedQueue;
import java.util.concurrent.atomic.AtomicInteger;

/**
 * Self-built replacement for com.picovr.robotassistantlib.MediaDecoder with frame-accurate
 * pico-urdf-overlay protocol v1 SEI binding.
 *
 * Pipeline per instance (one per TCP port, instances are fully independent):
 * <pre>
 *   TCP [u32_be len][Annex-B AU]  --(client thread)-->  SEI parse  --> FrameMetaRing[pts]
 *                                                     \-> MediaCodec.queueInputBuffer(pts = frame_seq)
 *   MediaCodec output (drain thread) --> releaseOutputBuffer(render) --> SurfaceTexture
 *   Unity GL thread: updateTexture() -> updateTexImage() -> getTimestamp()/1000 == pts
 *                    -> FrameMetaRing.get(pts) bound atomically to the blitted texture.
 * </pre>
 * Access units without the protocol SEI (legacy robots) receive a strictly increasing
 * internal PTS and decode exactly as before with hasSei == false.
 *
 * Threading: initialize(), updateTexture(), isUpdateFrame(), getCurrentFrameMeta() and
 * release() must be called from the Unity thread that owns the GL context (the main
 * thread, mobileMTRendering is disabled for this project). Networking and codec I/O run
 * on private daemon threads.
 */
public class SeiMediaDecoder implements SurfaceTexture.OnFrameAvailableListener {
    private static final String TAG = "XRoboSeiDecoder";
    private static final String MIME = "video/avc";
    private static final int MAX_AU_BYTES = 32 * 1024 * 1024;
    private static final int INPUT_RETRY_LIMIT = 60;
    private static final long INPUT_RETRY_SLEEP_MS = 2;
    private static final long OUTPUT_IDLE_SLEEP_MS = 2;
    private static final int RENDERED_PTS_QUEUE_LIMIT = 256;
    /** Give up waiting for IDR/SPS after this many AUs (intra-refresh streams without IDR). */
    private static final int MAX_AUS_WAITING_FOR_KEYFRAME = 120;

    private final Object codecLock = new Object();
    private final FrameMetaRing metaRing = new FrameMetaRing(FrameMetaRing.DEFAULT_CAPACITY);
    private final ConcurrentLinkedQueue<Long> renderedPts = new ConcurrentLinkedQueue<Long>();
    private final AtomicInteger pendingFrames = new AtomicInteger();
    private final CalibBundleDeduper calibDeduper = new CalibBundleDeduper(CalibBundleDeduper.DEFAULT_CAPACITY);
    private final ConcurrentLinkedQueue<CalibBundleSei.Update> calibUpdates =
            new ConcurrentLinkedQueue<CalibBundleSei.Update>();
    private static final int CALIB_UPDATE_QUEUE_LIMIT = 4;

    // GL-thread state.
    private OesFboBlitter blitter;
    private SurfaceTexture surfaceTexture;
    private Surface surface;
    private int unityTextureId;
    private int textureWidth;
    private int textureHeight;
    private volatile SeiFrameMeta currentMeta;
    private long renderedFrameCounter;

    // Codec state (guarded by codecLock).
    private MediaCodec mediaCodec;
    private volatile boolean codecRunning;
    private volatile int decodedWidth;
    private volatile int decodedHeight;

    // Network state.
    private volatile boolean running;
    private volatile int port;
    private Thread tcpThread;
    private Thread outputThread;
    private volatile ServerSocket serverSocket;
    private volatile Socket clientSocket;
    private volatile Thread clientThread;
    private volatile String peerAddress = "";
    private final AtomicInteger connectionSerial = new AtomicInteger();
    private volatile boolean connected;

    // Stream state (client thread only, except counters).
    private long lastQueuedPts;
    private boolean waitingForKeyframe = true;
    private int ausWaitingForKeyframe;
    private volatile long seiFrames;
    private volatile long noSeiFrames;
    private volatile long droppedBeforeKeyframe;
    private volatile long metaLookupMisses;
    private volatile long codecResets;
    private volatile long calibBundlesDecoded;
    private volatile long calibBundlesDeduped;
    private volatile long calibBundlesRejected;
    private volatile long calibClears;
    private volatile String lastCalibError = "";
    private boolean calibCleared;

    public SeiMediaDecoder() {
    }

    // ------------------------------------------------------------------ lifecycle

    /** GL thread. Creates the OES texture/SurfaceTexture/FBO blitter and starts MediaCodec. */
    public synchronized void initialize(int unityTextureId, int width, int height) throws Exception {
        Log.i(TAG, "initialize texture=" + unityTextureId + " size=" + width + "x" + height);
        if (blitter != null) {
            releaseGraphicsAndCodec();
        }
        this.unityTextureId = unityTextureId;
        this.textureWidth = width;
        this.textureHeight = height;
        this.decodedWidth = width;
        this.decodedHeight = height;

        blitter = new OesFboBlitter();
        blitter.init();
        surfaceTexture = new SurfaceTexture(blitter.getOesTextureId());
        surfaceTexture.setDefaultBufferSize(width, height);
        surfaceTexture.setOnFrameAvailableListener(this);
        surface = new Surface(surfaceTexture);
        pendingFrames.set(0);
        renderedPts.clear();
        currentMeta = null;

        synchronized (codecLock) {
            createCodecLocked();
        }
        startOutputThread();
    }

    private void createCodecLocked() throws IOException {
        MediaFormat format = MediaFormat.createVideoFormat(MIME, textureWidth, textureHeight);
        format.setInteger(MediaFormat.KEY_PRIORITY, 0);
        format.setInteger(MediaFormat.KEY_LOW_LATENCY, 1);
        MediaCodec codec = MediaCodec.createDecoderByType(MIME);
        try {
            codec.configure(format, surface, null, 0);
            codec.start();
        } catch (RuntimeException e) {
            codec.release();
            throw e;
        }
        mediaCodec = codec;
        codecRunning = true;
        waitingForKeyframe = true;
        lastQueuedPts = 0;
        Log.i(TAG, "MediaCodec started (low-latency, surface output)");
    }

    private void releaseCodecLocked() {
        codecRunning = false;
        if (mediaCodec != null) {
            try {
                mediaCodec.stop();
            } catch (RuntimeException e) {
                Log.w(TAG, "MediaCodec.stop failed", e);
            }
            try {
                mediaCodec.release();
            } catch (RuntimeException e) {
                Log.w(TAG, "MediaCodec.release failed", e);
            }
            mediaCodec = null;
        }
    }

    /** Starts (or restarts) the persistent TCP listener on {@code port}. */
    public synchronized void startServer(final int port, boolean record) {
        if (record) {
            Log.w(TAG, "Raw stream recording is not supported by SeiMediaDecoder; ignoring record=true");
        }
        if (running && this.port == port && tcpThread != null && tcpThread.isAlive()) {
            return;
        }
        stopServer();
        this.port = port;
        running = true;
        tcpThread = new Thread(new Runnable() {
            @Override
            public void run() {
                acceptLoop(port);
            }
        }, "XRoboSeiTcp-" + port);
        tcpThread.setDaemon(true);
        tcpThread.start();
        startOutputThread();
    }

    public synchronized void stopServer() {
        running = false;
        closeQuietly(serverSocket);
        closeQuietly(clientSocket);
        joinQuietly(tcpThread, 500);
        joinQuietly(clientThread, 500);
        tcpThread = null;
        clientThread = null;
        serverSocket = null;
        clientSocket = null;
        connected = false;
        joinQuietly(outputThread, 500);
        outputThread = null;
    }

    /** GL thread. Stops networking and releases codec and GL resources. */
    public synchronized void release() {
        Log.i(TAG, "release port=" + port);
        stopServer();
        releaseGraphicsAndCodec();
    }

    private void releaseGraphicsAndCodec() {
        synchronized (codecLock) {
            releaseCodecLocked();
        }
        joinQuietly(outputThread, 500);
        outputThread = null;
        if (surface != null) {
            surface.release();
            surface = null;
        }
        if (surfaceTexture != null) {
            surfaceTexture.setOnFrameAvailableListener(null);
            surfaceTexture.release();
            surfaceTexture = null;
        }
        if (blitter != null) {
            blitter.release();
            blitter = null;
        }
        metaRing.clear();
        renderedPts.clear();
        pendingFrames.set(0);
        currentMeta = null;
    }

    // ------------------------------------------------------------------ Unity GL thread API

    @Override
    public void onFrameAvailable(SurfaceTexture st) {
        pendingFrames.incrementAndGet();
    }

    public boolean isUpdateFrame() {
        return pendingFrames.get() > 0;
    }

    /**
     * GL thread. Latches every pending decoded frame, blits the newest one into Unity's
     * texture and binds the exact SEI metadata of that frame (looked up by its PTS).
     */
    public synchronized void updateTexture() {
        if (surfaceTexture == null || blitter == null) {
            return;
        }
        int pending = pendingFrames.getAndSet(0);
        if (pending <= 0) {
            return;
        }
        Long fallbackPts = null;
        for (int i = 0; i < pending; i++) {
            try {
                surfaceTexture.updateTexImage();
            } catch (RuntimeException e) {
                Log.w(TAG, "updateTexImage failed", e);
                return;
            }
            Long p = renderedPts.poll();
            if (p != null) {
                fallbackPts = p;
            }
        }
        blitter.blit(unityTextureId, textureWidth, textureHeight);
        renderedFrameCounter++;

        // MediaCodec renders with surface timestamp = presentationTimeUs * 1000.
        long timestampNs = surfaceTexture.getTimestamp();
        long pts = timestampNs / 1000L;
        SeiFrameMeta meta = metaRing.get(pts);
        if (meta == null && fallbackPts != null) {
            meta = metaRing.get(fallbackPts.longValue());
        }
        if (meta == null) {
            metaLookupMisses++;
            meta = SeiFrameMeta.noSei(pts);
        }
        currentMeta = meta;
    }

    /** GL thread. Metadata bound to the texture produced by the latest updateTexture(). */
    public SeiFrameMeta getCurrentFrameMeta() {
        return currentMeta;
    }

    public long getRenderedFrameCounter() {
        return renderedFrameCounter;
    }

    // ------------------------------------------------------------------ status getters (any thread)

    public boolean isServerAlive() {
        Thread t = tcpThread;
        return running && t != null && t.isAlive();
    }

    public boolean isConnected() {
        return connected;
    }

    public String getPeerAddress() {
        return peerAddress;
    }

    public int getConnectionSerial() {
        return connectionSerial.get();
    }

    public int getDecodedWidth() {
        return decodedWidth;
    }

    public int getDecodedHeight() {
        return decodedHeight;
    }

    public int getPort() {
        return port;
    }

    /**
     * [seiFrames, noSeiFrames, droppedBeforeKeyframe, metaLookupMisses, codecResets, connectionSerial,
     *  calibBundlesDecoded, calibBundlesDeduped, calibBundlesRejected, calibClears].
     */
    public long[] getStats() {
        return new long[] {
            seiFrames, noSeiFrames, droppedBeforeKeyframe, metaLookupMisses, codecResets, connectionSerial.get(),
            calibBundlesDecoded, calibBundlesDeduped, calibBundlesRejected, calibClears
        };
    }

    /**
     * Returns the next newly decoded CALIB_BUNDLE (SEI Type B) or null. Bundles are only
     * delivered when their calib_hash32 was not decoded recently (O(1) de-duplication).
     */
    public CalibBundleSei.Update pollCalibBundle() {
        return calibUpdates.poll();
    }

    public String getLastCalibError() {
        return lastCalibError;
    }

    // ------------------------------------------------------------------ networking

    private void acceptLoop(int listenPort) {
        while (running) {
            ServerSocket ss = null;
            try {
                ss = new ServerSocket();
                ss.setReuseAddress(true);
                ss.bind(new InetSocketAddress(listenPort));
                serverSocket = ss;
                Log.i(TAG, "listening on :" + listenPort);
                while (running) {
                    final Socket s = ss.accept();
                    // A new sender replaces the previous one immediately (e.g. replay restart).
                    Socket previous = clientSocket;
                    closeQuietly(previous);
                    joinQuietly(clientThread, 1000);
                    clientSocket = s;
                    Thread t = new Thread(new Runnable() {
                        @Override
                        public void run() {
                            handleClient(s);
                        }
                    }, "XRoboSeiClient-" + listenPort);
                    t.setDaemon(true);
                    clientThread = t;
                    t.start();
                }
            } catch (IOException e) {
                if (running) {
                    Log.w(TAG, "server socket error on :" + listenPort + ", retrying", e);
                    sleepQuietly(500);
                }
            } finally {
                closeQuietly(ss);
            }
        }
        Log.i(TAG, "accept loop finished on :" + listenPort);
    }

    private void handleClient(Socket s) {
        DataInputStream in = null;
        try {
            s.setTcpNoDelay(true);
            try {
                s.setReceiveBufferSize(4 * 1024 * 1024);
            } catch (IOException ignored) {
                // best effort
            }
            InetAddress remote = s.getInetAddress();
            String host = remote != null ? remote.getHostAddress() : "";
            if (host.startsWith("::ffff:")) {
                host = host.substring(7);
            }
            peerAddress = host;
            connected = true;
            connectionSerial.incrementAndGet();
            Log.i(TAG, "client connected :" + port + " from " + host);
            resetStreamForNewConnection();

            in = new DataInputStream(new BufferedInputStream(s.getInputStream(), 256 * 1024));
            byte[] buffer = new byte[1024 * 1024];
            while (running && !Thread.currentThread().isInterrupted()) {
                int len = in.readInt();
                if (len <= 0 || len > MAX_AU_BYTES) {
                    Log.w(TAG, "invalid AU length " + len + " on :" + port + ", dropping connection");
                    break;
                }
                if (buffer.length < len) {
                    buffer = new byte[Math.max(len, buffer.length * 2)];
                }
                in.readFully(buffer, 0, len);
                onAccessUnit(buffer, len);
            }
        } catch (EOFException e) {
            Log.i(TAG, "client closed stream on :" + port);
        } catch (IOException e) {
            if (running) {
                Log.i(TAG, "client socket ended on :" + port + ": " + e.getMessage());
            }
        } catch (RuntimeException e) {
            Log.e(TAG, "client handler error on :" + port, e);
        } finally {
            closeQuietly(in);
            closeQuietly(s);
            if (clientSocket == s) {
                clientSocket = null;
                connected = false;
            }
        }
    }

    private void resetStreamForNewConnection() {
        synchronized (codecLock) {
            if (mediaCodec != null && codecRunning) {
                try {
                    mediaCodec.flush();
                } catch (RuntimeException e) {
                    Log.w(TAG, "flush failed, recreating codec", e);
                    recreateCodecLocked();
                }
            }
            waitingForKeyframe = true;
            ausWaitingForKeyframe = 0;
            lastQueuedPts = 0;
        }
        metaRing.clear();
        renderedPts.clear();
        calibDeduper.clear();
    }

    private void recreateCodecLocked() {
        codecResets++;
        releaseCodecLocked();
        if (surface == null) {
            return;
        }
        try {
            createCodecLocked();
        } catch (Exception e) {
            Log.e(TAG, "recreate codec failed", e);
        }
    }

    // ------------------------------------------------------------------ decoding

    /** Client thread: binds SEI metadata to a PTS and feeds the AU to MediaCodec. */
    void onAccessUnit(byte[] au, int len) {
        H264SeiParser.Result parsed = H264SeiParser.parseAll(au, 0, len);
        SeiFrameMeta meta = parsed.frameMeta;
        if (parsed.calibBundle != null) {
            onCalibBundleSei(parsed.calibBundle);
        }
        if (meta != null) {
            boolean cleared = !meta.isCalibAvailable() && meta.calibHash32 == 0L;
            if (cleared && !calibCleared) {
                // Robot reports no active calibration: forget decoded hashes so a later re-activation
                // of the same calibration is decoded and delivered again (Unity hides per frame).
                calibClears++;
                calibDeduper.clear();
            }
            calibCleared = cleared;
        }
        if (waitingForKeyframe) {
            if (!H264SeiParser.containsKeyframe(au, 0, len)
                    && ausWaitingForKeyframe < MAX_AUS_WAITING_FOR_KEYFRAME) {
                ausWaitingForKeyframe++;
                droppedBeforeKeyframe++;
                return;
            }
            waitingForKeyframe = false;
            ausWaitingForKeyframe = 0;
        }

        long pts;
        if (meta != null && meta.frameSeq > 0) {
            pts = meta.frameSeq;
            if (pts <= lastQueuedPts) {
                // Sender restarted its frame counter without reconnecting: drop stale bindings.
                metaRing.clear();
            }
            seiFrames++;
        } else {
            pts = lastQueuedPts + 1;
            meta = SeiFrameMeta.noSei(pts);
            noSeiFrames++;
        }
        metaRing.put(pts, meta);
        lastQueuedPts = pts;
        queueInput(au, len, pts);
    }

    /** Client thread: de-duplicates by calib_hash32, guards size, inflates and queues for Unity. */
    private void onCalibBundleSei(CalibBundleSei sei) {
        if (calibDeduper.contains(sei.calibHash32)) {
            calibBundlesDeduped++;
            return;
        }
        try {
            String json = sei.decodeJson();
            calibDeduper.add(sei.calibHash32);
            calibUpdates.offer(new CalibBundleSei.Update(sei.calibHash32, json));
            while (calibUpdates.size() > CALIB_UPDATE_QUEUE_LIMIT) {
                calibUpdates.poll();
            }
            calibBundlesDecoded++;
            Log.i(TAG, "CALIB_BUNDLE :" + port + " hash=0x" + Long.toHexString(sei.calibHash32)
                    + " encoding=" + sei.encoding + " bytes=" + sei.payloadLength() + "->" + sei.uncompressedLen);
        } catch (IOException e) {
            calibBundlesRejected++;
            lastCalibError = e.getMessage() != null ? e.getMessage() : e.toString();
            Log.w(TAG, "rejected CALIB_BUNDLE SEI on :" + port + ": " + lastCalibError);
        }
    }

    private void queueInput(byte[] au, int len, long pts) {
        for (int attempt = 0; attempt < INPUT_RETRY_LIMIT && running; attempt++) {
            synchronized (codecLock) {
                MediaCodec codec = mediaCodec;
                if (codec == null || !codecRunning) {
                    return;
                }
                try {
                    int index = codec.dequeueInputBuffer(0);
                    if (index >= 0) {
                        ByteBuffer input = codec.getInputBuffer(index);
                        if (input == null || input.capacity() < len) {
                            Log.w(TAG, "input buffer too small for AU of " + len + " bytes");
                            codec.queueInputBuffer(index, 0, 0, pts, 0);
                            return;
                        }
                        input.clear();
                        input.put(au, 0, len);
                        codec.queueInputBuffer(index, 0, len, pts, 0);
                        return;
                    }
                } catch (MediaCodec.CodecException e) {
                    Log.w(TAG, "codec exception on input, recreating", e);
                    recreateCodecLocked();
                    return;
                } catch (IllegalStateException e) {
                    Log.w(TAG, "codec illegal state on input, recreating", e);
                    recreateCodecLocked();
                    return;
                }
            }
            sleepQuietly(INPUT_RETRY_SLEEP_MS);
        }
    }

    private synchronized void startOutputThread() {
        if (outputThread != null && outputThread.isAlive()) {
            return;
        }
        if (!running || mediaCodec == null) {
            return;
        }
        Thread t = new Thread(new Runnable() {
            @Override
            public void run() {
                drainLoop();
            }
        }, "XRoboSeiOutput-" + port);
        t.setDaemon(true);
        outputThread = t;
        t.start();
    }

    private void drainLoop() {
        MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
        while (running) {
            boolean produced = false;
            synchronized (codecLock) {
                MediaCodec codec = mediaCodec;
                if (codec != null && codecRunning) {
                    try {
                        int index = codec.dequeueOutputBuffer(info, 0);
                        if (index >= 0) {
                            boolean render = info.size > 0
                                    || (info.flags & MediaCodec.BUFFER_FLAG_END_OF_STREAM) == 0;
                            codec.releaseOutputBuffer(index, render);
                            if (render) {
                                renderedPts.offer(info.presentationTimeUs);
                                while (renderedPts.size() > RENDERED_PTS_QUEUE_LIMIT) {
                                    renderedPts.poll();
                                }
                            }
                            produced = true;
                        } else if (index == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                            updateDecodedSize(codec.getOutputFormat());
                            produced = true;
                        }
                    } catch (MediaCodec.CodecException e) {
                        Log.w(TAG, "codec exception on output", e);
                    } catch (IllegalStateException e) {
                        // Codec flushed/recreated concurrently; retry on next iteration.
                    }
                }
            }
            if (!produced) {
                sleepQuietly(OUTPUT_IDLE_SLEEP_MS);
            }
        }
    }

    private void updateDecodedSize(MediaFormat format) {
        if (format == null) {
            return;
        }
        int w = 0;
        int h = 0;
        if (format.containsKey("crop-left") && format.containsKey("crop-right")
                && format.containsKey("crop-top") && format.containsKey("crop-bottom")) {
            w = format.getInteger("crop-right") - format.getInteger("crop-left") + 1;
            h = format.getInteger("crop-bottom") - format.getInteger("crop-top") + 1;
        } else if (format.containsKey(MediaFormat.KEY_WIDTH) && format.containsKey(MediaFormat.KEY_HEIGHT)) {
            w = format.getInteger(MediaFormat.KEY_WIDTH);
            h = format.getInteger(MediaFormat.KEY_HEIGHT);
        }
        if (w > 0 && h > 0) {
            decodedWidth = w;
            decodedHeight = h;
            Log.i(TAG, "decoded size :" + port + " = " + w + "x" + h);
        }
    }

    // ------------------------------------------------------------------ helpers

    private static void closeQuietly(java.io.Closeable c) {
        if (c == null) {
            return;
        }
        try {
            c.close();
        } catch (IOException ignored) {
            // ignore
        }
    }

    private static void joinQuietly(Thread t, long millis) {
        if (t == null || t == Thread.currentThread()) {
            return;
        }
        try {
            t.join(millis);
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
        }
    }

    private static void sleepQuietly(long millis) {
        try {
            Thread.sleep(millis);
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
        }
    }
}
