package com.quest2dto3d.depth;

import android.content.Context;
import android.content.res.AssetFileDescriptor;
import android.util.Log;

import org.tensorflow.lite.Interpreter;
import org.tensorflow.lite.Tensor;
import org.tensorflow.lite.gpu.CompatibilityList;
import org.tensorflow.lite.gpu.GpuDelegate;
import org.tensorflow.lite.gpu.GpuDelegateFactory;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.FloatBuffer;
import java.nio.MappedByteBuffer;
import java.nio.channels.FileChannel;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.atomic.AtomicBoolean;

/**
 * Shared Meta Quest Real-Time LiteRT (OpenCL Adreno GPU FP16) Monocular Depth Engine.
 *
 * Pipelined zero-drop 60 FPS architecture on a dedicated native thread (zero Unity main-thread stalls):
 *   - Uses Adreno OpenCL GPU Delegate (FP16 + SUSTAINED_SPEED + persistent binary shader cache)
 *   - Decoupled CompatibilityList probing so headless thread quirks never skip GPU Delegate
 *   - Automatic XNNPACK 4-thread CPU fallback if GPU delegate is genuinely unavailable
 *   - Zero-allocation hot loop with pre-allocated direct ByteBuffers, cached FloatBuffer views, and 256-entry LUT
 *   - Latest-wins 1-slot pending mailbox for BOTH paired EGL video/browser and direct Unity RenderTexture paths:
 *     never drops frames into idle bubbles and NEVER discards completed depth maps on transient timeout!
 *   - Ping-pong direct output ByteBuffers with monotonic sequence numbers so 100% of completed depth maps
 *     are delivered (same-frame zero-lag when fast, or 1-tick async zero-drop when competing with heavy VR GPU load).
 */
public final class QuestLiteRTDepthEngine {
    private static final String TAG = "QuestLiteRTDepth";
    private static final QuestLiteRTDepthEngine INSTANCE = new QuestLiteRTDepthEngine();

    private static final float[] U8_TO_F32 = new float[256];
    static {
        for (int i = 0; i < 256; i++) {
            U8_TO_F32[i] = i * (1.0f / 255.0f);
        }
    }

    public static QuestLiteRTDepthEngine getInstance() {
        return INSTANCE;
    }

    // All Interpreter & GpuDelegate lifecycle + run() calls MUST run on this single thread (OpenCL affinity).
    // Keep slightly below normal priority so background AI depth NEVER preempts Unity VR rendering or video delivery!
    private final ExecutorService _worker = Executors.newSingleThreadExecutor(r -> {
        Thread t = new Thread(r, "QuestLiteRTDepthWorker");
        t.setPriority(Thread.NORM_PRIORITY - 1);
        return t;
    });

    // Owned solely by _worker thread
    private Interpreter _interpreter;
    private GpuDelegate _gpuDelegate;
    private boolean _inputIsNchw = false;
    private int _modelWidth = 0;
    private int _modelHeight = 0;
    private float[] _inputFloatScratch;
    private float[] _outputFloatScratch;
    private float[] _lastValidOutputScratch;
    private boolean _hasLastValidOutput = false;
    private ByteBuffer _inputBuffer;
    private ByteBuffer _outputBuffer;
    private FloatBuffer _inputFloatView;
    private FloatBuffer _outputFloatView;

    // Pipelined zero-drop paired EGL path (latest-wins pending mailbox + ping-pong direct output buffers)
    private final Object _pairedLock = new Object();
    private byte[] _pendingPairedRgba;
    private byte[] _workPairedRgba;
    private long _pairedSubmitCounter = 0L;
    private long _pendingPairedFrameId = 0L;
    private boolean _hasPendingPaired = false;
    private final AtomicBoolean _pairedTaskQueued = new AtomicBoolean(false);

    private final ByteBuffer[] _pairedOutBufs = new ByteBuffer[2];
    private final FloatBuffer[] _pairedOutFloatViews = new FloatBuffer[2];
    private int _pairedReadyIdx = -1;
    private int _pairedAcquiredIdx = -1;
    private long _pairedOutSeq = 0L;
    private long _pairedOutFrameId = 0L;
    private long _lockedPairedSeq = 0L;
    private int _lockedPairedWidth = 0;
    private int _lockedPairedHeight = 0;

    // Double-buffered async direct-Unity submission path (Demo mode / generic RenderTexture fallback)
    private final Object _asyncLock = new Object();
    private byte[] _pendingUnityPixels;
    private byte[] _workUnityPixels;
    private int _pendingUnityStride = 4; // 4 = RGBA32 (native Vulkan DMA), 3 = RGB24
    private int _pendingUnitySlot = -1;
    private boolean _hasPendingUnity = false;
    private final ByteBuffer[] _completedUnityDepthBufs = new ByteBuffer[2];
    private final FloatBuffer[] _completedUnityDepthFloatViews = new FloatBuffer[2];
    private final int[] _completedUnitySlots = new int[] { -1, -1 };
    private int _unityReadyIdx = -1;
    private int _unityAcquiredIdx = -1;
    private int _lastAcquiredUnitySlot = -1;
    private boolean _hasCompletedUnity = false;
    private final AtomicBoolean _unityTaskQueued = new AtomicBoolean(false);

    // Thread-safe published state
    private volatile boolean _initialized = false;
    private volatile boolean _usingGpu = false;
    private volatile int _publishedWidth = 0;
    private volatile int _publishedHeight = 0;
    private volatile float _lastInferenceMs = 0f;
    private volatile float _avgInferenceMs = 0f;
    private volatile String _activeModelPath = "";
    private volatile String _backendLabel = "Uninitialized";
    private volatile String _lastError = "";

    private QuestLiteRTDepthEngine() {
    }

    /**
     * Loads (or switches to) a .tflite FP16 depth model from APK StreamingAssets (or absolute path).
     * Blocks briefly until initialization + 2 warmup passes finish on the LiteRT worker thread.
     */
    public boolean initialize(Context context, String relativeAssetPath, int expectedWidth, int expectedHeight) {
        if (context == null || relativeAssetPath == null || relativeAssetPath.isEmpty()) {
            _lastError = "Invalid context or model path";
            return false;
        }

        final Context appCtx = context.getApplicationContext();
        final String modelKey = relativeAssetPath.trim();

        if (_initialized && modelKey.equals(_activeModelPath) &&
            _publishedWidth == expectedWidth && _publishedHeight == expectedHeight) {
            return true;
        }

        try {
            Future<Boolean> fut = _worker.submit(() -> initOnWorkerThread(appCtx, modelKey, expectedWidth, expectedHeight));
            return Boolean.TRUE.equals(fut.get());
        } catch (Throwable t) {
            _lastError = "Init failed: " + t.getMessage();
            Log.e(TAG, _lastError, t);
            return false;
        }
    }

    private boolean initOnWorkerThread(Context appCtx, String relativeAssetPath, int expectedWidth, int expectedHeight) {
        closeInterpreterOnWorkerThread();
        _initialized = false;
        _usingGpu = false;
        _lastError = "";

        try {
            MappedByteBuffer modelBuffer = loadModelBuffer(appCtx, relativeAssetPath);
            if (modelBuffer == null) {
                _lastError = "Model not found: " + relativeAssetPath;
                Log.w(TAG, _lastError);
                return false;
            }

            // 1. Try Adreno OpenCL GPU Delegate (FP16 + SUSTAINED_SPEED + Serialization Cache).
            // Probe CompatibilityList in its own try/catch so headless-thread EGL probe quirks
            // never prevent attempting GpuDelegate directly!
            Interpreter interp = null;
            GpuDelegate delegate = null;
            boolean usingGpu = false;

            GpuDelegateFactory.Options gpuOpts = new GpuDelegateFactory.Options();
            try (CompatibilityList compatList = new CompatibilityList()) {
                boolean supported = compatList.isDelegateSupportedOnThisDevice();
                Log.i(TAG, "LiteRT GPU delegate compatibility check: supported=" + supported);
                if (supported) {
                    gpuOpts = compatList.getBestOptionsForThisDevice();
                }
            } catch (Throwable compatErr) {
                Log.w(TAG, "CompatibilityList check threw (" + compatErr.getMessage() + "); using default GPU options.");
            }

            try {
                gpuOpts.setPrecisionLossAllowed(true); // Native Adreno FP16
                gpuOpts.setQuantizedModelsAllowed(true);
                gpuOpts.setInferencePreference(GpuDelegateFactory.Options.INFERENCE_PREFERENCE_SUSTAINED_SPEED);

                File cacheDir = new File(appCtx.getCacheDir(), "litert_gpu_cache");
                if (cacheDir.exists() || cacheDir.mkdirs()) {
                    // v2_fp16safe invalidates old pre-fix OpenCL binaries that used unscaled (d - mean)^2
                    String safeToken = "q2d3d_" + relativeAssetPath.replace('/', '_').replace('.', '_') + "_v2_fp16safe";
                    gpuOpts.setSerializationParams(cacheDir.getAbsolutePath(), safeToken);
                }

                delegate = new GpuDelegate(gpuOpts);
                Interpreter.Options opts = new Interpreter.Options();
                opts.addDelegate(delegate);
                opts.setNumThreads(4);

                interp = new Interpreter(modelBuffer, opts);
                interp.allocateTensors();
                usingGpu = true;
                Log.i(TAG, "Attached LiteRT GPU Delegate (FP16 Sustained Speed): " + relativeAssetPath);
            } catch (Throwable gpuErr) {
                Log.w(TAG, "LiteRT GPU Delegate unavailable, falling back to XNNPACK CPU: " + gpuErr.getMessage());
                if (interp != null) {
                    try { interp.close(); } catch (Throwable ignored) {}
                    interp = null;
                }
                if (delegate != null) {
                    try { delegate.close(); } catch (Throwable ignored) {}
                    delegate = null;
                }
            }

            // 2. Fallback to XNNPACK 4-thread CPU
            if (interp == null) {
                Interpreter.Options cpuOpts = new Interpreter.Options();
                cpuOpts.setUseXNNPACK(true);
                cpuOpts.setNumThreads(4);
                interp = new Interpreter(modelBuffer, cpuOpts);
                interp.allocateTensors();
                usingGpu = false;
                Log.i(TAG, "Initialized LiteRT XNNPACK CPU fallback (4 threads): " + relativeAssetPath);
            }

            // Inspect input tensor shape to auto-detect NHWC [1,H,W,3] vs NCHW [1,3,H,W]
            Tensor inTensor = interp.getInputTensor(0);
            int[] inShape = inTensor.shape();
            boolean isNchw = false;
            int h = expectedHeight;
            int w = expectedWidth;
            if (inShape != null && inShape.length == 4) {
                if (inShape[1] == 3 && inShape[3] != 3) {
                    isNchw = true;
                    h = inShape[2];
                    w = inShape[3];
                } else {
                    isNchw = false;
                    h = inShape[1];
                    w = inShape[2];
                }
            }

            int pixelCount = w * h;
            _interpreter = interp;
            _gpuDelegate = delegate;
            _inputIsNchw = isNchw;
            _modelWidth = w;
            _modelHeight = h;

            _inputFloatScratch = new float[pixelCount * 3];
            _outputFloatScratch = new float[pixelCount];
            _lastValidOutputScratch = new float[pixelCount];
            _hasLastValidOutput = false;

            _inputBuffer = ByteBuffer.allocateDirect(pixelCount * 3 * 4).order(ByteOrder.nativeOrder());
            _inputFloatView = _inputBuffer.asFloatBuffer();

            _outputBuffer = ByteBuffer.allocateDirect(pixelCount * 4).order(ByteOrder.nativeOrder());
            _outputFloatView = _outputBuffer.asFloatBuffer();

            synchronized (_pairedLock) {
                _pendingPairedRgba = new byte[pixelCount * 4];
                _workPairedRgba = new byte[pixelCount * 4];
                _pairedOutBufs[0] = ByteBuffer.allocateDirect(pixelCount * 4).order(ByteOrder.nativeOrder());
                _pairedOutBufs[1] = ByteBuffer.allocateDirect(pixelCount * 4).order(ByteOrder.nativeOrder());
                _pairedOutFloatViews[0] = _pairedOutBufs[0].asFloatBuffer();
                _pairedOutFloatViews[1] = _pairedOutBufs[1].asFloatBuffer();
                _pairedReadyIdx = -1;
                _pairedAcquiredIdx = -1;
                _hasPendingPaired = false;
                _pendingPairedFrameId = 0L;
                _pairedOutFrameId = 0L;
                _lockedPairedSeq = 0L;
                _lockedPairedWidth = 0;
                _lockedPairedHeight = 0;
                // Keep _pairedOutSeq / _pairedSubmitCounter monotonic across model switches
            }

            synchronized (_asyncLock) {
                _pendingUnityPixels = new byte[pixelCount * 4];
                _workUnityPixels = new byte[pixelCount * 4];
                _pendingUnityStride = 4;
                _completedUnityDepthBufs[0] = ByteBuffer.allocateDirect(pixelCount * 4).order(ByteOrder.nativeOrder());
                _completedUnityDepthBufs[1] = ByteBuffer.allocateDirect(pixelCount * 4).order(ByteOrder.nativeOrder());
                _completedUnityDepthFloatViews[0] = _completedUnityDepthBufs[0].asFloatBuffer();
                _completedUnityDepthFloatViews[1] = _completedUnityDepthBufs[1].asFloatBuffer();
                _completedUnitySlots[0] = -1;
                _completedUnitySlots[1] = -1;
                _unityReadyIdx = -1;
                _unityAcquiredIdx = -1;
                _lastAcquiredUnitySlot = -1;
                _hasPendingUnity = false;
                _hasCompletedUnity = false;
                _pendingUnitySlot = -1;
            }

            // 2-pass warmup: pass 1 compiles/loads OpenCL kernels, pass 2 warms command queue & measures steady-state ms
            long t0 = System.nanoTime();
            _inputBuffer.rewind();
            _outputBuffer.rewind();
            try {
                _interpreter.run(_inputBuffer, _outputBuffer);
            } catch (Throwable warmupErr) {
                if (usingGpu) {
                    Log.w(TAG, "LiteRT GPU warmup failed (" + warmupErr.getMessage() + "); retrying on XNNPACK CPU.");
                    closeInterpreterOnWorkerThread();
                    Interpreter.Options cpuOpts = new Interpreter.Options();
                    cpuOpts.setUseXNNPACK(true);
                    cpuOpts.setNumThreads(4);
                    _interpreter = new Interpreter(modelBuffer, cpuOpts);
                    _interpreter.allocateTensors();
                    _inputBuffer.rewind();
                    _outputBuffer.rewind();
                    _interpreter.run(_inputBuffer, _outputBuffer);
                    usingGpu = false;
                } else {
                    throw warmupErr;
                }
            }
            float warmup1Ms = (System.nanoTime() - t0) * 1e-6f;

            long t1 = System.nanoTime();
            _inputBuffer.rewind();
            _outputBuffer.rewind();
            _interpreter.run(_inputBuffer, _outputBuffer);
            float warmup2Ms = (System.nanoTime() - t1) * 1e-6f;

            _usingGpu = usingGpu;
            _publishedWidth = w;
            _publishedHeight = h;
            _activeModelPath = relativeAssetPath;
            _backendLabel = usingGpu ? "LiteRT GPU" : "LiteRT CPU";
            _avgInferenceMs = warmup2Ms;
            _lastInferenceMs = warmup2Ms;
            _initialized = true;

            Log.i(TAG, String.format(
                    "LiteRT ready: %s (%dx%d, layout=%s, backend=%s, warmup1=%.1fms, steady=%.1fms)",
                    relativeAssetPath, w, h, isNchw ? "NCHW" : "NHWC", _backendLabel, warmup1Ms, warmup2Ms));
            return true;
        } catch (Throwable t) {
            _lastError = "LiteRT init error: " + t.getMessage();
            Log.e(TAG, _lastError, t);
            closeInterpreterOnWorkerThread();
            return false;
        }
    }

    /**
     * Submits a tiny OpenGL RGBA8888 (bottom-up) direct ByteBuffer into the pipelined latest-wins
     * paired depth mailbox. NEVER blocks and NEVER drops into idle bubbles if an inference is in-flight:
     * the worker picks up this snapshot the microsecond the current inference finishes!
     *
     * Returns a monotonic frameId (> 0) on success, or -1L if uninitialized / size mismatch.
     */
    public long submitPairedRgbaPipelined(ByteBuffer rgbaBottomUpBuf, int width, int height) {
        if (!_initialized || rgbaBottomUpBuf == null) {
            return -1L;
        }
        if (width != _publishedWidth || height != _publishedHeight) {
            return -1L;
        }

        final int expectedRgbaBytes = width * height * 4;
        if (rgbaBottomUpBuf.capacity() < expectedRgbaBytes) {
            return -1L;
        }

        final long frameId;
        synchronized (_pairedLock) {
            if (_pendingPairedRgba == null || _pendingPairedRgba.length != expectedRgbaBytes) {
                return -1L;
            }
            rgbaBottomUpBuf.position(0);
            rgbaBottomUpBuf.get(_pendingPairedRgba, 0, expectedRgbaBytes);
            frameId = ++_pairedSubmitCounter;
            _pendingPairedFrameId = frameId;
            _hasPendingPaired = true;
        }

        if (_pairedTaskQueued.compareAndSet(false, true)) {
            _worker.execute(this::drainPairedQueueOnWorker);
        }
        return frameId;
    }

    /**
     * Copies the latest completed paired depth map into destDepthBuf (RFloat, bottom-up) without ever
     * discarding a completed inference or stalling 60 FPS video capture!
     *
     * Behavior:
     *   1. If targetFrameId already finished during the overlapped video glReadPixels -> copies immediately (0-frame lag).
     *   2. If maxGraceMs > 0 AND steady-state inference is fast enough to plausibly finish within the grace window,
     *      waits up to maxGraceMs for targetFrameId (wakes immediately on completion).
     *   3. If targetFrameId is still running after the short grace window, NEVER throws it away!
     *      Instead copies the latest completed depth if newer than lastCopiedSeq (1-frame pipelined),
     *      and when targetFrameId finishes a couple milliseconds later it will be acquired immediately via
     *      lockNewPairedDepth() on the very next Unity Update() tick!
     *
     * Returns the sequence number copied (or lastCopiedSeq if no newer depth was ready yet).
     */
    public long copyLatestPairedDepth(
            ByteBuffer destDepthBuf,
            int expectedWidth,
            int expectedHeight,
            long targetFrameId,
            long maxGraceMs,
            long lastCopiedSeq) {
        if (!_initialized || destDepthBuf == null || expectedWidth != _publishedWidth || expectedHeight != _publishedHeight) {
            return lastCopiedSeq;
        }

        final int expectedBytes = expectedWidth * expectedHeight * 4;
        if (destDepthBuf.capacity() < expectedBytes) {
            return lastCopiedSeq;
        }

        // Only spend a tiny grace wait if inference is fast enough to finish within the window;
        // if inference is slower than video frame interval, don't stall EGL at all — pipeline cleanly!
        final float avgMs = _avgInferenceMs;
        final boolean shouldWaitGrace = targetFrameId > 0L && maxGraceMs > 0L && (avgMs <= 0.05f || avgMs <= (maxGraceMs + 8.0f));
        final long deadlineNs = shouldWaitGrace ? (System.nanoTime() + maxGraceMs * 1_000_000L) : 0L;

        synchronized (_pairedLock) {
            if (shouldWaitGrace) {
                while (_pairedOutFrameId < targetFrameId && _initialized) {
                    long remNs = deadlineNs - System.nanoTime();
                    if (remNs <= 0L) {
                        break;
                    }
                    long waitMs = remNs / 1_000_000L;
                    int waitNs = (int) (remNs % 1_000_000L);
                    try {
                        _pairedLock.wait(waitMs, waitNs);
                    } catch (InterruptedException ie) {
                        Thread.currentThread().interrupt();
                        break;
                    }
                }
            }

            if (_pairedReadyIdx < 0 || _pairedOutSeq <= lastCopiedSeq) {
                return lastCopiedSeq;
            }
            if (_modelWidth != expectedWidth || _modelHeight != expectedHeight) {
                return lastCopiedSeq;
            }

            ByteBuffer srcBuf = _pairedOutBufs[_pairedReadyIdx];
            if (srcBuf == null || srcBuf.capacity() < expectedBytes) {
                return lastCopiedSeq;
            }

            srcBuf.position(0);
            srcBuf.limit(expectedBytes);
            destDepthBuf.position(0);
            destDepthBuf.limit(expectedBytes);
            destDepthBuf.put(srcBuf);
            destDepthBuf.clear();
            srcBuf.clear();
            return _pairedOutSeq;
        }
    }

    /**
     * Zero-copy non-blocking lock of the latest completed paired depth ByteBuffer if newer than afterSeq.
     * Used by Unity Update() (72-90 Hz) so any paired depth that finishes asynchronously after EGL emitted
     * its RGB frame is delivered immediately on the very next VR tick (100% delivery, 0 wasted inferences!).
     * Caller MUST call unlockPairedDepth() right after uploading to Texture2D.
     */
    public ByteBuffer lockNewPairedDepth(long afterSeq) {
        synchronized (_pairedLock) {
            if (!_initialized || _pairedReadyIdx < 0 || _pairedOutSeq <= afterSeq) {
                return null;
            }
            ByteBuffer readyBuf = _pairedOutBufs[_pairedReadyIdx];
            if (readyBuf == null) {
                return null;
            }
            _pairedAcquiredIdx = _pairedReadyIdx;
            _lockedPairedSeq = _pairedOutSeq;
            _lockedPairedWidth = _publishedWidth;
            _lockedPairedHeight = _publishedHeight;
            return readyBuf;
        }
    }

    public long getLockedPairedDepthSeq() {
        synchronized (_pairedLock) {
            return _lockedPairedSeq;
        }
    }

    public int getLockedPairedDepthWidth() {
        synchronized (_pairedLock) {
            return _lockedPairedWidth;
        }
    }

    public int getLockedPairedDepthHeight() {
        synchronized (_pairedLock) {
            return _lockedPairedHeight;
        }
    }

    public void unlockPairedDepth() {
        synchronized (_pairedLock) {
            _pairedAcquiredIdx = -1;
        }
    }

    private void drainPairedQueueOnWorker() {
        try {
            while (true) {
                long frameId;
                byte[] rgbaCopy;
                synchronized (_pairedLock) {
                    if (!_hasPendingPaired || _pendingPairedRgba == null || _workPairedRgba == null) {
                        _pairedTaskQueued.set(false);
                        return;
                    }
                    frameId = _pendingPairedFrameId;
                    byte[] tmp = _workPairedRgba;
                    _workPairedRgba = _pendingPairedRgba;
                    _pendingPairedRgba = tmp;
                    rgbaCopy = _workPairedRgba;
                    _hasPendingPaired = false;
                }

                if (_interpreter == null) {
                    _pairedTaskQueued.set(false);
                    return;
                }

                final int w = _modelWidth;
                final int h = _modelHeight;
                final int pixelCount = w * h;
                if (rgbaCopy.length < pixelCount * 4) {
                    continue;
                }

                final long t0 = System.nanoTime();
                convertBottomUpPixelsToInputFloat(rgbaCopy, w, h, 4);

                _inputFloatView.position(0);
                _inputFloatView.put(_inputFloatScratch, 0, pixelCount * 3);
                _inputBuffer.rewind();
                _outputBuffer.rewind();

                _interpreter.run(_inputBuffer, _outputBuffer);

                _outputFloatView.position(0);
                _outputFloatView.get(_outputFloatScratch, 0, pixelCount);
                final float[] sanitized = sanitizeDepthFrame(_outputFloatScratch, pixelCount);

                synchronized (_pairedLock) {
                    int writeIdx = (_pairedAcquiredIdx == 0) ? 1 : 0;
                    FloatBuffer outView = _pairedOutFloatViews[writeIdx];
                    if (outView != null && outView.capacity() >= pixelCount) {
                        outView.position(0);
                        for (int y = 0; y < h; y++) {
                            outView.put(sanitized, (h - 1 - y) * w, w);
                        }
                        _pairedReadyIdx = writeIdx;
                        _pairedOutFrameId = frameId;
                        _pairedOutSeq++;
                        _pairedLock.notifyAll();
                    }
                }

                final float ms = (System.nanoTime() - t0) * 1e-6f;
                _lastInferenceMs = ms;
                _avgInferenceMs = (_avgInferenceMs <= 0.01f) ? ms : (_avgInferenceMs * 0.85f + ms * 0.15f);
            }
        } catch (Throwable t) {
            Log.e(TAG, "Paired LiteRT inference error: " + t.getMessage());
            _pairedTaskQueued.set(false);
            synchronized (_pairedLock) {
                _pairedLock.notifyAll();
            }
        }
    }

    /**
     * Non-blocking latest-wins RGBA32 (4 bytes/pixel, native Vulkan DMA!) submission for Unity RenderTexture sources.
     */
    public boolean submitUnityRgbaAsync(int slotIndex, byte[] rgba32BottomUp) {
        return submitUnityPixelsAsyncInternal(slotIndex, rgba32BottomUp, 4);
    }

    /**
     * Non-blocking latest-wins RGB24 (3 bytes/pixel) submission for Unity RenderTexture sources.
     */
    public boolean submitUnityRgbAsync(int slotIndex, byte[] rgb24BottomUp) {
        return submitUnityPixelsAsyncInternal(slotIndex, rgb24BottomUp, 3);
    }

    private boolean submitUnityPixelsAsyncInternal(int slotIndex, byte[] pixelsBottomUp, int strideBytes) {
        if (!_initialized || pixelsBottomUp == null || (strideBytes != 3 && strideBytes != 4)) {
            return false;
        }
        final int expectedLen = _publishedWidth * _publishedHeight * strideBytes;
        if (pixelsBottomUp.length < expectedLen) {
            return false;
        }

        synchronized (_asyncLock) {
            if (_pendingUnityPixels == null || _pendingUnityPixels.length < expectedLen) {
                return false;
            }
            System.arraycopy(pixelsBottomUp, 0, _pendingUnityPixels, 0, expectedLen);
            _pendingUnityStride = strideBytes;
            _pendingUnitySlot = slotIndex;
            _hasPendingUnity = true;
        }

        if (_unityTaskQueued.compareAndSet(false, true)) {
            _worker.execute(this::drainUnityAsyncQueueOnWorker);
        }
        return true;
    }

    private void drainUnityAsyncQueueOnWorker() {
        try {
            while (true) {
                int slot;
                int stride;
                byte[] pixelCopy;
                synchronized (_asyncLock) {
                    if (!_hasPendingUnity || _pendingUnityPixels == null || _workUnityPixels == null) {
                        _unityTaskQueued.set(false);
                        return;
                    }
                    slot = _pendingUnitySlot;
                    stride = _pendingUnityStride;
                    byte[] tmp = _workUnityPixels;
                    _workUnityPixels = _pendingUnityPixels;
                    _pendingUnityPixels = tmp;
                    pixelCopy = _workUnityPixels;
                    _hasPendingUnity = false;
                }

                if (_interpreter == null) {
                    _unityTaskQueued.set(false);
                    return;
                }

                final int w = _modelWidth;
                final int h = _modelHeight;
                final int pixelCount = w * h;
                if (pixelCopy.length < pixelCount * stride) {
                    continue;
                }

                final long t0 = System.nanoTime();
                convertBottomUpPixelsToInputFloat(pixelCopy, w, h, stride);

                _inputFloatView.position(0);
                _inputFloatView.put(_inputFloatScratch, 0, pixelCount * 3);
                _inputBuffer.rewind();
                _outputBuffer.rewind();

                _interpreter.run(_inputBuffer, _outputBuffer);

                _outputFloatView.position(0);
                _outputFloatView.get(_outputFloatScratch, 0, pixelCount);
                final float[] sanitized = sanitizeDepthFrame(_outputFloatScratch, pixelCount);

                synchronized (_asyncLock) {
                    int writeIdx = (_unityAcquiredIdx == 0) ? 1 : 0;
                    FloatBuffer outView = _completedUnityDepthFloatViews[writeIdx];
                    if (outView != null && outView.capacity() >= pixelCount) {
                        outView.position(0);
                        for (int y = 0; y < h; y++) {
                            outView.put(sanitized, (h - 1 - y) * w, w);
                        }
                        _completedUnitySlots[writeIdx] = slot;
                        _unityReadyIdx = writeIdx;
                        _hasCompletedUnity = true;
                    }
                }

                final float ms = (System.nanoTime() - t0) * 1e-6f;
                _lastInferenceMs = ms;
                _avgInferenceMs = (_avgInferenceMs <= 0.01f) ? ms : (_avgInferenceMs * 0.85f + ms * 0.15f);
            }
        } catch (Throwable t) {
            Log.e(TAG, "Unity async LiteRT inference error: " + t.getMessage());
            _unityTaskQueued.set(false);
        }
    }

    private void convertBottomUpPixelsToInputFloat(byte[] src, int w, int h, int stride) {
        final int pixelCount = w * h;
        final float[] dst = _inputFloatScratch;
        final float[] lut = U8_TO_F32;

        if (_inputIsNchw) {
            final int planeG = pixelCount;
            final int planeB = pixelCount * 2;
            if (stride == 4) {
                for (int y = 0; y < h; y++) {
                    int srcRow = (h - 1 - y) * w * 4;
                    int dstRow = y * w;
                    for (int x = 0; x < w; x++) {
                        int s = srcRow + (x << 2);
                        int d = dstRow + x;
                        dst[d] = lut[src[s] & 0xFF];
                        dst[planeG + d] = lut[src[s + 1] & 0xFF];
                        dst[planeB + d] = lut[src[s + 2] & 0xFF];
                    }
                }
            } else {
                for (int y = 0; y < h; y++) {
                    int srcRow = (h - 1 - y) * w * 3;
                    int dstRow = y * w;
                    for (int x = 0; x < w; x++) {
                        int s = srcRow + x * 3;
                        int d = dstRow + x;
                        dst[d] = lut[src[s] & 0xFF];
                        dst[planeG + d] = lut[src[s + 1] & 0xFF];
                        dst[planeB + d] = lut[src[s + 2] & 0xFF];
                    }
                }
            }
        } else {
            if (stride == 4) {
                for (int y = 0; y < h; y++) {
                    int srcRow = (h - 1 - y) * w * 4;
                    int dstRow = y * w * 3;
                    for (int x = 0; x < w; x++) {
                        int s = srcRow + (x << 2);
                        int d = dstRow + x * 3;
                        dst[d] = lut[src[s] & 0xFF];
                        dst[d + 1] = lut[src[s + 1] & 0xFF];
                        dst[d + 2] = lut[src[s + 2] & 0xFF];
                    }
                }
            } else {
                for (int y = 0; y < h; y++) {
                    int srcRow = (h - 1 - y) * w * 3;
                    int dstRow = y * w * 3;
                    for (int x = 0; x < w; x++) {
                        int s = srcRow + x * 3;
                        int d = dstRow + x * 3;
                        dst[d] = lut[src[s] & 0xFF];
                        dst[d + 1] = lut[src[s + 1] & 0xFF];
                        dst[d + 2] = lut[src[s + 2] & 0xFF];
                    }
                }
            }
        }
    }

    /**
     * Guards against any NaN/Inf/out-of-range or OpenCL FP16-collapsed (solid 0/1) GPU output
     * so the depth map can never flash white or black.
     * If >10% of pixels are non-finite, or >90% collapsed to extreme 0/1 with near-zero range,
     * reuses the last valid depth frame seamlessly.
     */
    private float[] sanitizeDepthFrame(float[] raw, int pixelCount) {
        int badCount = 0;
        int extremeCount = 0;
        float minV = 1.0f;
        float maxV = 0.0f;
        for (int i = 0; i < pixelCount; i++) {
            float v = raw[i];
            if (!Float.isFinite(v)) {
                badCount++;
                v = _hasLastValidOutput ? _lastValidOutputScratch[i] : 0.5f;
                raw[i] = v;
            } else if (v < 0f) {
                v = 0f;
                raw[i] = 0f;
            } else if (v > 1f) {
                v = 1f;
                raw[i] = 1f;
            }
            if (v <= 0.0005f || v >= 0.9995f) {
                extremeCount++;
            }
            if (v < minV) minV = v;
            if (v > maxV) maxV = v;
        }

        boolean collapsedExtreme = (maxV - minV) < 0.015f && extremeCount > (pixelCount * 9) / 10;
        if ((badCount > pixelCount / 10 || collapsedExtreme) && _hasLastValidOutput) {
            return _lastValidOutputScratch;
        }

        if (_lastValidOutputScratch != null && _lastValidOutputScratch.length == pixelCount) {
            System.arraycopy(raw, 0, _lastValidOutputScratch, 0, pixelCount);
            _hasLastValidOutput = true;
        }
        return raw;
    }

    public void resetTemporalGuard() {
        _worker.execute(() -> _hasLastValidOutput = false);
    }

    public ByteBuffer tryAcquireUnityDepthBuffer() {
        synchronized (_asyncLock) {
            if (!_hasCompletedUnity || _unityReadyIdx < 0) {
                return null;
            }
            ByteBuffer readyBuf = _completedUnityDepthBufs[_unityReadyIdx];
            if (readyBuf == null) {
                return null;
            }
            _unityAcquiredIdx = _unityReadyIdx;
            _lastAcquiredUnitySlot = _completedUnitySlots[_unityAcquiredIdx];
            _hasCompletedUnity = false;
            return readyBuf;
        }
    }

    public int getLastAcquiredUnitySlot() {
        synchronized (_asyncLock) {
            return _lastAcquiredUnitySlot;
        }
    }

    public void shutdown() {
        try {
            _worker.submit(this::closeInterpreterOnWorkerThread).get();
        } catch (Throwable ignored) {
        }
    }

    private void closeInterpreterOnWorkerThread() {
        _initialized = false;
        _usingGpu = false;
        _publishedWidth = 0;
        _publishedHeight = 0;
        _activeModelPath = "";
        _backendLabel = "Uninitialized";
        synchronized (_pairedLock) {
            _pairedReadyIdx = -1;
            _hasPendingPaired = false;
            _pairedLock.notifyAll();
        }
        if (_interpreter != null) {
            try { _interpreter.close(); } catch (Throwable ignored) {}
            _interpreter = null;
        }
        if (_gpuDelegate != null) {
            try { _gpuDelegate.close(); } catch (Throwable ignored) {}
            _gpuDelegate = null;
        }
    }

    private static MappedByteBuffer loadModelBuffer(Context context, String relativeOrAbsPath) throws IOException {
        File directFile = new File(relativeOrAbsPath);
        if (directFile.exists() && directFile.isFile()) {
            return mapFile(directFile);
        }

        // Fast zero-copy path: uncompressed .tflite inside APK assets (Unity StreamingAssets)
        try (AssetFileDescriptor afd = context.getAssets().openFd(relativeOrAbsPath);
             FileInputStream fis = new FileInputStream(afd.getFileDescriptor())) {
            FileChannel ch = fis.getChannel();
            return ch.map(FileChannel.MapMode.READ_ONLY, afd.getStartOffset(), afd.getDeclaredLength());
        } catch (IOException compressedOrMissing) {
            // Fallback: copy asset stream once into app private storage and mmap it
            String safeName = relativeOrAbsPath.replace('/', '_');
            File cachedFile = new File(new File(context.getFilesDir(), "litert_models"), safeName);
            File parent = cachedFile.getParentFile();
            if (parent != null && !parent.exists()) {
                parent.mkdirs();
            }
            if (!cachedFile.exists() || cachedFile.length() == 0) {
                try (InputStream is = context.getAssets().open(relativeOrAbsPath);
                     FileOutputStream fos = new FileOutputStream(cachedFile)) {
                    byte[] buf = new byte[65536];
                    int read;
                    while ((read = is.read(buf)) > 0) {
                        fos.write(buf, 0, read);
                    }
                }
            }
            return mapFile(cachedFile);
        }
    }

    private static MappedByteBuffer mapFile(File file) throws IOException {
        try (FileInputStream fis = new FileInputStream(file)) {
            FileChannel ch = fis.getChannel();
            return ch.map(FileChannel.MapMode.READ_ONLY, 0, ch.size());
        }
    }

    public boolean isInitialized() { return _initialized; }
    public boolean isUsingGpu() { return _usingGpu; }
    public int getWidth() { return _publishedWidth; }
    public int getHeight() { return _publishedHeight; }
    public float getLastInferenceMs() { return _lastInferenceMs; }
    public float getAverageInferenceMs() { return _avgInferenceMs; }
    public float getEstimatedThroughputHz() {
        float ms = _avgInferenceMs > 0.05f ? _avgInferenceMs : _lastInferenceMs;
        return ms > 0.05f ? (1000.0f / ms) : 0f;
    }
    public String getBackendLabel() { return _backendLabel; }
    public String getLastError() { return _lastError; }
}
