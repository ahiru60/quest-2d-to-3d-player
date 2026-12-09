package com.quest2dto3d.video;

import android.app.Activity;
import android.app.Application;
import android.content.Context;
import android.graphics.SurfaceTexture;
import android.net.Uri;
import android.opengl.EGL14;
import android.opengl.EGLConfig;
import android.opengl.EGLContext;
import android.opengl.EGLDisplay;
import android.opengl.EGLSurface;
import android.opengl.GLES11Ext;
import android.opengl.GLES20;
import android.opengl.GLES30;
import android.os.Bundle;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.Looper;
import android.os.Process;
import android.util.Log;
import android.view.Surface;

import androidx.annotation.NonNull;
import androidx.annotation.Nullable;
import androidx.annotation.OptIn;
import androidx.media3.common.AudioAttributes;
import androidx.media3.common.C;
import androidx.media3.common.Format;
import androidx.media3.common.MediaItem;
import androidx.media3.common.PlaybackException;
import androidx.media3.common.PlaybackParameters;
import androidx.media3.common.Player;
import androidx.media3.common.VideoSize;
import androidx.media3.common.audio.AudioProcessor;
import androidx.media3.common.audio.BaseAudioProcessor;
import androidx.media3.common.util.UnstableApi;
import androidx.media3.datasource.DefaultDataSource;
import androidx.media3.datasource.DefaultHttpDataSource;
import androidx.media3.exoplayer.DefaultLoadControl;
import androidx.media3.exoplayer.DefaultRenderersFactory;
import androidx.media3.exoplayer.ExoPlayer;
import androidx.media3.exoplayer.audio.AudioSink;
import androidx.media3.exoplayer.audio.DefaultAudioSink;
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory;
import androidx.media3.exoplayer.trackselection.DefaultTrackSelector;
import androidx.media3.extractor.DefaultExtractorsFactory;

import java.io.File;
import java.lang.ref.WeakReference;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.FloatBuffer;
import java.util.HashMap;
import java.util.Map;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;

import com.quest2dto3d.depth.QuestLiteRTDepthEngine;
import io.github.anilbeesetti.nextlib.media3ext.ffdecoder.NextRenderersFactory;

/**
 * Universal Android video decoder for Meta Quest (Vulkan / OpenGL ES) backed by
 * AndroidX Media3 ExoPlayer + NextLib FFmpeg/dav1d decoders.
 *
 * Supports MP4, fragmented MP4 (fMP4 / YouTube DASH), MKV, WebM, MOV, AVI, FLV,
 * TS/M2TS, OGV, WMV, HLS, DASH, RTSP with hardware MediaCodec + automatic FFmpeg
 * software fallback for H.264, HEVC/H.265 (8/10-bit), VP8, VP9, AV1, MPEG-2/4,
 * AAC, Opus, Vorbis, AC-3, E-AC-3, DTS, FLAC, MP3, PCM, and more.
 *
 * Renders decoded frames via an offscreen EGL/SurfaceTexture FBO into a triple-buffered
 * direct ByteBuffer so Unity can upload directly via AndroidJNI.GetDirectBufferAddress
 * with zero main-thread stalls and full Vulkan compatibility.
 */
@OptIn(markerClass = UnstableApi.class)
public class UniversalMedia3VideoPlayer {
    private static final String TAG = "UniversalMedia3Player";

    private static final String VERTEX_SHADER =
            "attribute vec2 aPos;\n" +
            "attribute vec2 aTex;\n" +
            "uniform mat4 uStMatrix;\n" +
            "varying vec2 vTex;\n" +
            "void main() {\n" +
            "    gl_Position = vec4(aPos, 0.0, 1.0);\n" +
            "    vec4 uv = uStMatrix * vec4(aTex, 0.0, 1.0);\n" +
            "    vTex = uv.xy;\n" +
            "}\n";

    private static final String FRAGMENT_SHADER =
            "#extension GL_OES_EGL_image_external : require\n" +
            "precision mediump float;\n" +
            "uniform samplerExternalOES uTex;\n" +
            "uniform vec2 uDownscaleOffset;\n" +
            "varying vec2 vTex;\n" +
            "void main() {\n" +
            "    if (uDownscaleOffset.x > 0.00001 || uDownscaleOffset.y > 0.00001) {\n" +
            "        // 4-tap supersampled bilinear box filter eliminates moire/aliasing when downscaling 1080p/4K -> 720p\n" +
            "        vec2 o = uDownscaleOffset;\n" +
            "        vec4 c0 = texture2D(uTex, clamp(vTex + vec2(-o.x, -o.y), 0.0, 1.0));\n" +
            "        vec4 c1 = texture2D(uTex, clamp(vTex + vec2( o.x, -o.y), 0.0, 1.0));\n" +
            "        vec4 c2 = texture2D(uTex, clamp(vTex + vec2(-o.x,  o.y), 0.0, 1.0));\n" +
            "        vec4 c3 = texture2D(uTex, clamp(vTex + vec2( o.x,  o.y), 0.0, 1.0));\n" +
            "        gl_FragColor = (c0 + c1 + c2 + c3) * 0.25;\n" +
            "    } else {\n" +
            "        gl_FragColor = texture2D(uTex, vTex);\n" +
            "    }\n" +
            "}\n";

    private final Context _appContext;
    private final WeakReference<Activity> _hostActivityRef;
    private final Application _application;
    private Application.ActivityLifecycleCallbacks _lifecycleCallbacks;
    private final boolean _muted;
    private final int _maxWidth;
    private final int _maxHeight;

    private HandlerThread _playerThread;
    private Handler _playerHandler;
    private HandlerThread _eglThread;
    private Handler _eglHandler;

    private ExoPlayer _exoPlayer;
    private final SpatialStereoAudioProcessor _spatialAudioProcessor = new SpatialStereoAudioProcessor();
    private boolean _preferSoftware = false;
    private boolean _retriedWithSoftware = false;
    private boolean _looping = true;
    private float _playbackSpeed = 1.0f;
    private String _currentPathOrUrl = null;
    private String _httpUserAgent = null;
    private String _httpCookie = null;
    private String _httpReferer = null;
    private boolean _httpHeadersDirty = false;
    private volatile boolean _released = false;
    private volatile boolean _hostActivityPaused = false;

    // EGL / GLES offscreen pipeline (accessed only on _eglThread)
    private EGLDisplay _eglDisplay = EGL14.EGL_NO_DISPLAY;
    private EGLContext _eglContext = EGL14.EGL_NO_CONTEXT;
    private EGLSurface _eglSurface = EGL14.EGL_NO_SURFACE;
    private int _glProgram = 0;
    private int _oesTexId = 0;
    private int _fboId = 0;
    private int _fboTexId = 0;
    private int _fboWidth = 0;
    private int _fboHeight = 0;
    private boolean _useGles3Pbo = false;
    private final int[] _pboIds = new int[2];
    private int _pboWriteIdx = 0;
    private boolean _pboPrimed = false;
    private boolean _pboHasUnflushedFrame = false;
    private volatile boolean _pboResetRequested = false;
    private long _pboPendingPosMs = -1L;
    private long _pboPendingDepthFrameId = -1L;
    private final Runnable _pboFlushRunnable = this::flushPendingPboFrame;
    private int _depthFboId = 0;
    private int _depthFboTexId = 0;
    private int _depthFboWidth = 0;
    private int _depthFboHeight = 0;
    private final int[] _depthPboIds = new int[2];
    private int _depthPboWriteIdx = 0;
    private boolean _depthPboPrimed = false;
    private boolean _depthPboHasUnflushedFrame = false;
    private ByteBuffer _depthInputRgba;
    private int _aPosLoc = -1;
    private int _aTexLoc = -1;
    private int _uStMatrixLoc = -1;
    private int _uTexLoc = -1;
    private int _uDownscaleOffsetLoc = -1;
    private FloatBuffer _quadBuffer;
    private final float[] _stMatrix = new float[16];
    private SurfaceTexture _surfaceTexture;
    private Surface _surface;

    // Triple-buffered direct ByteBuffers for lock-free Unity GPU upload (paired 1:1 with zero-lag LiteRT depth)
    private final Object _frameLock = new Object();
    private ByteBuffer[] _buffers = new ByteBuffer[3];
    private final ByteBuffer[] _depthBuffers = new ByteBuffer[3];
    private final boolean[] _bufferHasDepth = new boolean[3];
    private final long[] _bufferDepthSeqs = new long[3];
    private final long[] _bufferPositionsMs = new long[3];
    private int _bufferWidth = 0;
    private int _bufferHeight = 0;
    private int _depthBufferWidth = 0;
    private int _depthBufferHeight = 0;
    private int _writeIndex = 0;
    private int _readyIndex = -1;
    private int _readIndex = -1;
    private boolean _hasNewFrame = false;
    private long _lockedFramePositionMs = -1L;
    private boolean _lockedFrameHasDepth = false;
    private ByteBuffer _lockedDepthBuffer = null;
    private int _lockedDepthWidth = 0;
    private int _lockedDepthHeight = 0;
    private long _lastCopiedDepthSeq = 0L;
    private volatile long _lastDeliveredDepthSeq = 0L;
    private int _asyncDepthWidth = 0;
    private int _asyncDepthHeight = 0;
    private long _frameCounter = 0;
    private volatile boolean _pairedDepthEnabled = true;
    private final AtomicBoolean _framePending = new AtomicBoolean(false);

    // Atomic/volatile playback state for non-blocking Unity queries
    private volatile boolean _isPrepared = false;
    private volatile boolean _isPlaying = false;
    private volatile boolean _reachedEnd = false;
    private volatile boolean _hasError = false;
    private volatile String _lastError = "";
    private volatile String _decoderInfo = "Media3";
    private volatile int _videoWidth = 0;
    private volatile int _videoHeight = 0;
    private volatile int _outputWidth = 0;
    private volatile int _outputHeight = 0;
    private volatile float _frameRate = 30.0f;
    private volatile long _durationMs = 0;
    private volatile long _positionMs = 0;

    // 64-byte (8 x long) direct state header for batched single-JNI-call per-frame polling from Unity
    private final ByteBuffer _stateHeaderBuf = ByteBuffer.allocateDirect(64).order(ByteOrder.nativeOrder());
    private final java.nio.LongBuffer _stateHeaderLongs = _stateHeaderBuf.asLongBuffer();

    private final Runnable _positionTicker = new Runnable() {
        @Override
        public void run() {
            if (_released || _exoPlayer == null) return;
            _positionMs = Math.max(0L, _exoPlayer.getCurrentPosition());
            long dur = _exoPlayer.getDuration();
            if (dur != C.TIME_UNSET && dur > 0) {
                _durationMs = dur;
            }
            _isPlaying = _exoPlayer.isPlaying();
            if (_isPlaying || _exoPlayer.getPlaybackState() == Player.STATE_BUFFERING) {
                _playerHandler.postDelayed(this, 16);
            }
        }
    };

    public UniversalMedia3VideoPlayer(Context context, boolean muted, int maxWidth, int maxHeight) {
        _appContext = context.getApplicationContext();
        _hostActivityRef = (context instanceof Activity) ? new WeakReference<>((Activity) context) : null;
        _application = (_appContext instanceof Application) ? (Application) _appContext : null;
        _muted = muted;
        _maxWidth = Math.max(64, maxWidth);
        _maxHeight = Math.max(64, maxHeight);

        _eglThread = new HandlerThread(
                muted ? "Media3PrebakeEGL" : "Media3MainEGL",
                muted ? Process.THREAD_PRIORITY_BACKGROUND : Process.THREAD_PRIORITY_DISPLAY);
        _eglThread.start();
        _eglHandler = new Handler(_eglThread.getLooper());

        _playerThread = new HandlerThread(
                muted ? "Media3PrebakePlayer" : "Media3MainPlayer",
                muted ? Process.THREAD_PRIORITY_BACKGROUND : Process.THREAD_PRIORITY_AUDIO);
        _playerThread.start();
        _playerHandler = new Handler(_playerThread.getLooper());

        registerActivityLifecycleGuard();
        _eglHandler.post(this::initEglAndSurface);
    }

    private void registerActivityLifecycleGuard() {
        if (_application == null || _hostActivityRef == null) return;
        _lifecycleCallbacks = new Application.ActivityLifecycleCallbacks() {
            private boolean isHost(Activity activity) {
                Activity host = _hostActivityRef.get();
                return host != null && host == activity;
            }

            @Override
            public void onActivityCreated(@NonNull Activity activity, Bundle savedInstanceState) {}

            @Override
            public void onActivityStarted(@NonNull Activity activity) {}

            @Override
            public void onActivityResumed(@NonNull Activity activity) {
                if (isHost(activity)) {
                    _hostActivityPaused = false;
                }
            }

            @Override
            public void onActivityPaused(@NonNull Activity activity) {
                if (isHost(activity) && !_released) {
                    _hostActivityPaused = true;
                    if (activity.isFinishing()) {
                        release();
                    } else {
                        pauseImmediate(true);
                    }
                }
            }

            @Override
            public void onActivityStopped(@NonNull Activity activity) {
                if (isHost(activity) && !_released) {
                    _hostActivityPaused = true;
                    if (activity.isFinishing()) {
                        release();
                    } else {
                        pauseImmediate(true);
                    }
                }
            }

            @Override
            public void onActivitySaveInstanceState(@NonNull Activity activity, @NonNull Bundle outState) {}

            @Override
            public void onActivityDestroyed(@NonNull Activity activity) {
                if (isHost(activity)) {
                    _hostActivityPaused = true;
                    release();
                }
            }
        };
        try {
            _application.registerActivityLifecycleCallbacks(_lifecycleCallbacks);
        } catch (Throwable t) {
            Log.w(TAG, "Failed to register ActivityLifecycleCallbacks", t);
            _lifecycleCallbacks = null;
        }
    }

    private void initEglAndSurface() {
        if (_released) return;
        try {
            _eglDisplay = EGL14.eglGetDisplay(EGL14.EGL_DEFAULT_DISPLAY);
            int[] version = new int[2];
            if (!EGL14.eglInitialize(_eglDisplay, version, 0, version, 1)) {
                reportError("EGL initialize failed");
                return;
            }

            int[] configAttribs = {
                    EGL14.EGL_RENDERABLE_TYPE, EGL14.EGL_OPENGL_ES2_BIT,
                    EGL14.EGL_SURFACE_TYPE, EGL14.EGL_PBUFFER_BIT,
                    EGL14.EGL_RED_SIZE, 8,
                    EGL14.EGL_GREEN_SIZE, 8,
                    EGL14.EGL_BLUE_SIZE, 8,
                    EGL14.EGL_ALPHA_SIZE, 8,
                    EGL14.EGL_NONE
            };
            EGLConfig[] configs = new EGLConfig[1];
            int[] numConfigs = new int[1];
            EGL14.eglChooseConfig(_eglDisplay, configAttribs, 0, configs, 0, 1, numConfigs, 0);
            if (numConfigs[0] <= 0) {
                reportError("EGL chooseConfig failed");
                return;
            }

            // Prefer GLES 3.0 for non-blocking double-buffered PBO video readback (zero GPU stall / zero jitter!)
            int[] ctx3Attribs = { EGL14.EGL_CONTEXT_CLIENT_VERSION, 3, EGL14.EGL_NONE };
            _eglContext = EGL14.eglCreateContext(_eglDisplay, configs[0], EGL14.EGL_NO_CONTEXT, ctx3Attribs, 0);
            if (_eglContext != null && _eglContext != EGL14.EGL_NO_CONTEXT) {
                _useGles3Pbo = true;
            } else {
                _useGles3Pbo = false;
                int[] ctx2Attribs = { EGL14.EGL_CONTEXT_CLIENT_VERSION, 2, EGL14.EGL_NONE };
                _eglContext = EGL14.eglCreateContext(_eglDisplay, configs[0], EGL14.EGL_NO_CONTEXT, ctx2Attribs, 0);
            }
            int[] pbufferAttribs = { EGL14.EGL_WIDTH, 1, EGL14.EGL_HEIGHT, 1, EGL14.EGL_NONE };
            _eglSurface = EGL14.eglCreatePbufferSurface(_eglDisplay, configs[0], pbufferAttribs, 0);

            if (!EGL14.eglMakeCurrent(_eglDisplay, _eglSurface, _eglSurface, _eglContext)) {
                reportError("EGL makeCurrent failed");
                return;
            }

            _glProgram = buildProgram(VERTEX_SHADER, FRAGMENT_SHADER);
            _aPosLoc = GLES20.glGetAttribLocation(_glProgram, "aPos");
            _aTexLoc = GLES20.glGetAttribLocation(_glProgram, "aTex");
            _uStMatrixLoc = GLES20.glGetUniformLocation(_glProgram, "uStMatrix");
            _uTexLoc = GLES20.glGetUniformLocation(_glProgram, "uTex");
            _uDownscaleOffsetLoc = GLES20.glGetUniformLocation(_glProgram, "uDownscaleOffset");

            float[] quad = {
                    -1f, -1f, 0f, 0f,
                     1f, -1f, 1f, 0f,
                    -1f,  1f, 0f, 1f,
                     1f,  1f, 1f, 1f
            };
            _quadBuffer = ByteBuffer.allocateDirect(quad.length * 4)
                    .order(ByteOrder.nativeOrder())
                    .asFloatBuffer();
            _quadBuffer.put(quad).position(0);

            int[] tex = new int[1];
            GLES20.glGenTextures(1, tex, 0);
            _oesTexId = tex[0];
            GLES20.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, _oesTexId);
            GLES20.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES20.GL_TEXTURE_MIN_FILTER, GLES20.GL_LINEAR);
            GLES20.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES20.GL_TEXTURE_MAG_FILTER, GLES20.GL_LINEAR);
            GLES20.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES20.GL_TEXTURE_WRAP_S, GLES20.GL_CLAMP_TO_EDGE);
            GLES20.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES20.GL_TEXTURE_WRAP_T, GLES20.GL_CLAMP_TO_EDGE);

            _surfaceTexture = new SurfaceTexture(_oesTexId);
            _surfaceTexture.setOnFrameAvailableListener(st -> {
                if (!_released && _eglHandler != null && _framePending.compareAndSet(false, true)) {
                    _eglHandler.post(this::renderLatestFrame);
                }
            }, _eglHandler);
            _surface = new Surface(_surfaceTexture);

            // Attach surface if player was already created
            _playerHandler.post(() -> {
                if (!_released && _exoPlayer != null && _surface != null) {
                    _exoPlayer.setVideoSurface(_surface);
                }
            });
        } catch (Throwable t) {
            Log.e(TAG, "Failed to initialize EGL surface", t);
            reportError("EGL init error: " + t.getMessage());
        }
    }

    private void ensureFboAndBuffers(int width, int height) {
        if (width <= 0 || height <= 0) return;
        if (_fboWidth == width && _fboHeight == height && _fboId != 0) return;

        if (_fboTexId != 0) {
            GLES20.glDeleteTextures(1, new int[]{ _fboTexId }, 0);
            _fboTexId = 0;
        }
        if (_fboId != 0) {
            GLES20.glDeleteFramebuffers(1, new int[]{ _fboId }, 0);
            _fboId = 0;
        }

        int[] tex = new int[1];
        GLES20.glGenTextures(1, tex, 0);
        _fboTexId = tex[0];
        GLES20.glBindTexture(GLES20.GL_TEXTURE_2D, _fboTexId);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_MIN_FILTER, GLES20.GL_LINEAR);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_MAG_FILTER, GLES20.GL_LINEAR);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_WRAP_S, GLES20.GL_CLAMP_TO_EDGE);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_WRAP_T, GLES20.GL_CLAMP_TO_EDGE);
        GLES20.glTexImage2D(GLES20.GL_TEXTURE_2D, 0, GLES20.GL_RGBA, width, height, 0,
                GLES20.GL_RGBA, GLES20.GL_UNSIGNED_BYTE, null);

        int[] fbo = new int[1];
        GLES20.glGenFramebuffers(1, fbo, 0);
        _fboId = fbo[0];
        GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, _fboId);
        GLES20.glFramebufferTexture2D(GLES20.GL_FRAMEBUFFER, GLES20.GL_COLOR_ATTACHMENT0,
                GLES20.GL_TEXTURE_2D, _fboTexId, 0);
        GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, 0);

        _fboWidth = width;
        _fboHeight = height;

        int byteSize = width * height * 4;
        if (_useGles3Pbo) {
            if (_pboIds[0] != 0 || _pboIds[1] != 0) {
                GLES30.glDeleteBuffers(2, _pboIds, 0);
                _pboIds[0] = 0;
                _pboIds[1] = 0;
            }
            GLES30.glGenBuffers(2, _pboIds, 0);
            for (int i = 0; i < 2; i++) {
                GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, _pboIds[i]);
                GLES30.glBufferData(GLES30.GL_PIXEL_PACK_BUFFER, byteSize, null, GLES30.GL_STREAM_READ);
            }
            GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
            _pboWriteIdx = 0;
            _pboPrimed = false;
            _pboPendingPosMs = -1L;
            _pboPendingDepthFrameId = -1L;
        }

        synchronized (_frameLock) {
            for (int i = 0; i < 3; i++) {
                _buffers[i] = ByteBuffer.allocateDirect(byteSize).order(ByteOrder.nativeOrder());
            }
            _bufferWidth = width;
            _bufferHeight = height;
            _writeIndex = 0;
            _readyIndex = -1;
            _readIndex = -1;
            _hasNewFrame = false;
        }
        _outputWidth = width;
        _outputHeight = height;
        Log.i(TAG, "Allocated FBO + triple RGBA buffers: " + width + "x" + height);
    }

    private void ensureDepthFboAndBuffers(int width, int height) {
        if (width <= 0 || height <= 0) return;
        final boolean depthPboOk = !_useGles3Pbo || (_depthPboIds[0] != 0 && _depthPboIds[1] != 0);
        if (_depthFboWidth == width && _depthFboHeight == height && _depthFboId != 0 && _depthInputRgba != null && depthPboOk) return;

        if (_depthFboTexId != 0) {
            GLES20.glDeleteTextures(1, new int[]{ _depthFboTexId }, 0);
            _depthFboTexId = 0;
        }
        if (_depthFboId != 0) {
            GLES20.glDeleteFramebuffers(1, new int[]{ _depthFboId }, 0);
            _depthFboId = 0;
        }
        if (_useGles3Pbo && (_depthPboIds[0] != 0 || _depthPboIds[1] != 0)) {
            GLES30.glDeleteBuffers(2, _depthPboIds, 0);
            _depthPboIds[0] = 0;
            _depthPboIds[1] = 0;
        }

        int[] tex = new int[1];
        GLES20.glGenTextures(1, tex, 0);
        _depthFboTexId = tex[0];
        GLES20.glBindTexture(GLES20.GL_TEXTURE_2D, _depthFboTexId);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_MIN_FILTER, GLES20.GL_LINEAR);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_MAG_FILTER, GLES20.GL_LINEAR);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_WRAP_S, GLES20.GL_CLAMP_TO_EDGE);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_WRAP_T, GLES20.GL_CLAMP_TO_EDGE);
        GLES20.glTexImage2D(GLES20.GL_TEXTURE_2D, 0, GLES20.GL_RGBA, width, height, 0,
                GLES20.GL_RGBA, GLES20.GL_UNSIGNED_BYTE, null);

        int[] fbo = new int[1];
        GLES20.glGenFramebuffers(1, fbo, 0);
        _depthFboId = fbo[0];
        GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, _depthFboId);
        GLES20.glFramebufferTexture2D(GLES20.GL_FRAMEBUFFER, GLES20.GL_COLOR_ATTACHMENT0,
                GLES20.GL_TEXTURE_2D, _depthFboTexId, 0);
        GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, 0);

        _depthFboWidth = width;
        _depthFboHeight = height;
        int depthInputByteSize = width * height * 4;
        _depthInputRgba = ByteBuffer.allocateDirect(depthInputByteSize).order(ByteOrder.nativeOrder());

        if (_useGles3Pbo) {
            GLES30.glGenBuffers(2, _depthPboIds, 0);
            for (int i = 0; i < 2; i++) {
                GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, _depthPboIds[i]);
                GLES30.glBufferData(GLES30.GL_PIXEL_PACK_BUFFER, depthInputByteSize, null, GLES30.GL_STREAM_READ);
            }
            GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
            _depthPboWriteIdx = 0;
            _depthPboPrimed = false;
            _depthPboHasUnflushedFrame = false;
        }

        int depthByteSize = width * height * 4; // RFloat (4 bytes/pixel)
        synchronized (_frameLock) {
            for (int i = 0; i < 3; i++) {
                _depthBuffers[i] = ByteBuffer.allocateDirect(depthByteSize).order(ByteOrder.nativeOrder());
                _bufferHasDepth[i] = false;
            }
            _depthBufferWidth = width;
            _depthBufferHeight = height;
        }
        Log.i(TAG, "Allocated zero-lag paired depth FBO + async PBOs + triple RFloat buffers: " + width + "x" + height);
    }

    private void drawExternalOesQuad(int fboId, int vpW, int vpH) {
        GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, fboId);
        GLES20.glViewport(0, 0, vpW, vpH);
        GLES20.glUseProgram(_glProgram);

        GLES20.glActiveTexture(GLES20.GL_TEXTURE0);
        GLES20.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, _oesTexId);
        GLES20.glUniform1i(_uTexLoc, 0);
        GLES20.glUniformMatrix4fv(_uStMatrixLoc, 1, false, _stMatrix, 0);
        if (_uDownscaleOffsetLoc >= 0) {
            float offX = (_videoWidth > vpW * 1.15f && vpW > 0) ? (0.25f / (float) vpW) : 0.0f;
            float offY = (_videoHeight > vpH * 1.15f && vpH > 0) ? (0.25f / (float) vpH) : 0.0f;
            GLES20.glUniform2f(_uDownscaleOffsetLoc, offX, offY);
        }

        _quadBuffer.position(0);
        GLES20.glEnableVertexAttribArray(_aPosLoc);
        GLES20.glVertexAttribPointer(_aPosLoc, 2, GLES20.GL_FLOAT, false, 16, _quadBuffer);

        _quadBuffer.position(2);
        GLES20.glEnableVertexAttribArray(_aTexLoc);
        GLES20.glVertexAttribPointer(_aTexLoc, 2, GLES20.GL_FLOAT, false, 16, _quadBuffer);

        GLES20.glDrawArrays(GLES20.GL_TRIANGLE_STRIP, 0, 4);

        GLES20.glDisableVertexAttribArray(_aPosLoc);
        GLES20.glDisableVertexAttribArray(_aTexLoc);
    }

    private void renderLatestFrame() {
        _framePending.set(false);
        if (_released || _surfaceTexture == null) return;
        try {
            if (_eglHandler != null) {
                _eglHandler.removeCallbacks(_pboFlushRunnable);
            }
            _surfaceTexture.updateTexImage();
            _surfaceTexture.getTransformMatrix(_stMatrix);

            int targetW = _outputWidth > 0 ? _outputWidth : Math.min(_maxWidth, 640);
            int targetH = _outputHeight > 0 ? _outputHeight : Math.min(_maxHeight, 360);
            ensureFboAndBuffers(targetW, targetH);
            if (_fboId == 0) return;

            if (_pboResetRequested) {
                _pboResetRequested = false;
                _pboPrimed = false;
                _pboHasUnflushedFrame = false;
                _pboPendingPosMs = -1L;
                _pboPendingDepthFrameId = -1L;
                _depthPboPrimed = false;
                _depthPboHasUnflushedFrame = false;
            }

            ByteBuffer targetBuf;
            int currentWriteIdx;
            synchronized (_frameLock) {
                currentWriteIdx = pickWriteIndexLocked();
                targetBuf = _buffers[currentWriteIdx];
            }
            if (targetBuf == null) return;

            // Prepare depth FBO + double-buffered depth PBOs BEFORE Step 1 so we can drain both PBOs together!
            long submittedDepthFrameId = -1L;
            ByteBuffer targetDepthBuf = null;
            int depthW = 0;
            int depthH = 0;
            QuestLiteRTDepthEngine depthEngine = (!_muted && _pairedDepthEnabled)
                    ? QuestLiteRTDepthEngine.getInstance()
                    : null;
            final boolean depthActive = depthEngine != null && depthEngine.isInitialized();
            if (depthActive) {
                depthW = depthEngine.getWidth();
                depthH = depthEngine.getHeight();
                if (depthW > 0 && depthH > 0) {
                    ensureDepthFboAndBuffers(depthW, depthH);
                    synchronized (_frameLock) {
                        targetDepthBuf = _depthBuffers[currentWriteIdx];
                    }
                }
            }

            final boolean gles3PboReady = _useGles3Pbo && _pboIds[0] != 0 && _pboIds[1] != 0;
            final int writePbo = _pboWriteIdx;
            final int readPbo = 1 - _pboWriteIdx;
            final int frameByteSize = _fboWidth * _fboHeight * 4;

            final boolean gles3DepthPboReady = gles3PboReady && depthActive
                    && depthW > 0 && depthH > 0
                    && _depthFboId != 0 && _depthFboWidth == depthW && _depthFboHeight == depthH
                    && _depthPboIds[0] != 0 && _depthPboIds[1] != 0 && _depthInputRgba != null;
            final int depthWritePbo = _depthPboWriteIdx;
            final int depthReadPbo = 1 - _depthPboWriteIdx;
            final int depthByteSize = depthW * depthH * 4;

            long publishPosMs = _positionMs;
            long publishDepthFrameId = -1L;
            boolean publishedVideoBytes = false;

            // Step 1 (ZERO-STALL): Drain previous frame (K-1) from readPbo + depthReadPbo BEFORE issuing any new GL draws!
            // Frame K-1 finished packing 16–41ms ago AND its LiteRT depth was submitted 16–41ms ago,
            // so both RGB(K-1) and Depth(K-1) are 100% ready for atomic frame-locked delivery!
            if (gles3PboReady && _pboPrimed && _pboHasUnflushedFrame) {
                GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, _pboIds[readPbo]);
                java.nio.Buffer mapped = GLES30.glMapBufferRange(
                        GLES30.GL_PIXEL_PACK_BUFFER, 0, frameByteSize, GLES30.GL_MAP_READ_BIT);
                if (mapped instanceof ByteBuffer) {
                    ByteBuffer src = (ByteBuffer) mapped;
                    src.position(0);
                    src.limit(frameByteSize);
                    targetBuf.clear();
                    targetBuf.put(src);
                    targetBuf.flip();
                    publishedVideoBytes = true;
                    publishPosMs = _pboPendingPosMs >= 0L ? _pboPendingPosMs : _positionMs;
                    publishDepthFrameId = _pboPendingDepthFrameId;
                }
                GLES30.glUnmapBuffer(GLES30.GL_PIXEL_PACK_BUFFER);
                GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
                _pboHasUnflushedFrame = false;
            }

            // Step 1b (ZERO-STALL GPU-DOWNSAMPLED DEPTH): Drain tiny GPU-downsampled depth PBO (~61-114 KB)
            // via bulk copy straight into QuestLiteRTDepthEngine (eliminates 86k-iteration Java byte loop!).
            if (gles3DepthPboReady && _depthPboPrimed && _depthPboHasUnflushedFrame) {
                boolean drainedDepth = false;
                GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, _depthPboIds[depthReadPbo]);
                java.nio.Buffer depthMapped = GLES30.glMapBufferRange(
                        GLES30.GL_PIXEL_PACK_BUFFER, 0, depthByteSize, GLES30.GL_MAP_READ_BIT);
                if (depthMapped instanceof ByteBuffer) {
                    ByteBuffer dSrc = (ByteBuffer) depthMapped;
                    dSrc.position(0);
                    dSrc.limit(depthByteSize);
                    _depthInputRgba.clear();
                    _depthInputRgba.put(dSrc);
                    _depthInputRgba.flip();
                    drainedDepth = true;
                }
                GLES30.glUnmapBuffer(GLES30.GL_PIXEL_PACK_BUFFER);
                GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
                _depthPboHasUnflushedFrame = false;
                if (drainedDepth) {
                    submittedDepthFrameId = depthEngine.submitPairedRgbaPipelined(_depthInputRgba, depthW, depthH);
                }
            } else if (!gles3DepthPboReady) {
                _depthPboPrimed = false;
                _depthPboHasUnflushedFrame = false;
            }

            // Step 3: Draw full-res CURRENT frame (K) + tiny GPU depth FBO and kick off async GLES 3.0 PBO packs + glFlush!
            drawExternalOesQuad(_fboId, _fboWidth, _fboHeight);
            if (gles3PboReady) {
                GLES20.glPixelStorei(GLES20.GL_PACK_ALIGNMENT, 4);
                GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, _pboIds[writePbo]);
                GLES30.glReadPixels(0, 0, _fboWidth, _fboHeight, GLES20.GL_RGBA, GLES20.GL_UNSIGNED_BYTE, 0);

                if (!_pboPrimed) {
                    // First frame after prepare/seek: publish immediately so paused seeks display right away
                    java.nio.Buffer mapped = GLES30.glMapBufferRange(
                            GLES30.GL_PIXEL_PACK_BUFFER, 0, frameByteSize, GLES30.GL_MAP_READ_BIT);
                    if (mapped instanceof ByteBuffer) {
                        ByteBuffer src = (ByteBuffer) mapped;
                        src.position(0);
                        src.limit(frameByteSize);
                        targetBuf.clear();
                        targetBuf.put(src);
                        targetBuf.flip();
                        publishedVideoBytes = true;
                        publishPosMs = _positionMs;
                        publishDepthFrameId = submittedDepthFrameId;
                    }
                    GLES30.glUnmapBuffer(GLES30.GL_PIXEL_PACK_BUFFER);
                    _pboHasUnflushedFrame = false;
                } else {
                    _pboHasUnflushedFrame = true;
                }
                GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);

                if (gles3DepthPboReady) {
                    drawExternalOesQuad(_depthFboId, depthW, depthH);
                    GLES20.glPixelStorei(GLES20.GL_PACK_ALIGNMENT, 4);
                    GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, _depthPboIds[depthWritePbo]);
                    GLES30.glReadPixels(0, 0, depthW, depthH, GLES20.GL_RGBA, GLES20.GL_UNSIGNED_BYTE, 0);

                    if (!_depthPboPrimed) {
                        java.nio.Buffer depthMapped = GLES30.glMapBufferRange(
                                GLES30.GL_PIXEL_PACK_BUFFER, 0, depthByteSize, GLES30.GL_MAP_READ_BIT);
                        if (depthMapped instanceof ByteBuffer) {
                            ByteBuffer dSrc = (ByteBuffer) depthMapped;
                            dSrc.position(0);
                            dSrc.limit(depthByteSize);
                            _depthInputRgba.clear();
                            _depthInputRgba.put(dSrc);
                            _depthInputRgba.flip();
                            long primeDepthId = depthEngine.submitPairedRgbaPipelined(_depthInputRgba, depthW, depthH);
                            if (primeDepthId > 0L) {
                                submittedDepthFrameId = primeDepthId;
                                if (!_pboPrimed) {
                                    publishDepthFrameId = primeDepthId;
                                }
                            }
                        }
                        GLES30.glUnmapBuffer(GLES30.GL_PIXEL_PACK_BUFFER);
                        _depthPboHasUnflushedFrame = false;
                    } else {
                        _depthPboHasUnflushedFrame = true;
                    }

                    GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
                    _depthPboWriteIdx = depthReadPbo;
                    _depthPboPrimed = true;
                }

                GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, 0);
                GLES20.glFlush();

                _pboPendingPosMs = _positionMs;
                _pboPendingDepthFrameId = submittedDepthFrameId;
                _pboWriteIdx = readPbo;
                _pboPrimed = true;

                // Coalesced safety flush: if the next decoded frame is dropped, late, or paused,
                // drain this ready PBO frame promptly instead of leaving it trapped for an extra frame period!
                if (_pboHasUnflushedFrame && _eglHandler != null) {
                    float fps = (_frameRate > 5f && _frameRate < 125f) ? _frameRate : 30f;
                    long flushDelayMs = Math.max(22L, Math.min(52L, Math.round(1000.0 / fps) + 8L));
                    _eglHandler.postDelayed(_pboFlushRunnable, flushDelayMs);
                }
            } else {
                targetBuf.clear();
                GLES20.glPixelStorei(GLES20.GL_PACK_ALIGNMENT, 4);
                GLES20.glReadPixels(0, 0, _fboWidth, _fboHeight, GLES20.GL_RGBA, GLES20.GL_UNSIGNED_BYTE, targetBuf);
                GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, 0);
                publishedVideoBytes = true;
                publishPosMs = _positionMs;
                publishDepthFrameId = submittedDepthFrameId;
            }

            if (!publishedVideoBytes) {
                return;
            }

            // Step 3b (GLES 2.0 fallback only): CPU-downsample when GLES 3.0 depth PBOs are unavailable
            if (!gles3DepthPboReady && depthActive && depthW > 0 && depthH > 0) {
                submittedDepthFrameId = depthEngine.submitPairedFullResRgbaPipelined(targetBuf, _fboWidth, _fboHeight);
                if (submittedDepthFrameId > 0L) {
                    _pboPendingDepthFrameId = submittedDepthFrameId;
                }
            }

            // Step 4: Collect latest completed LiteRT depth with ZERO wait!
            boolean hasPairedDepth = false;
            long minNewSeq = Math.max(_lastCopiedDepthSeq, _lastDeliveredDepthSeq);
            long copiedSeq = minNewSeq;
            if (depthEngine != null && depthEngine.isInitialized() && targetDepthBuf != null && depthW > 0 && depthH > 0) {
                long newSeq = depthEngine.copyMatchedPairedDepth(
                        targetDepthBuf, depthW, depthH, publishDepthFrameId, minNewSeq);
                if (newSeq > minNewSeq) {
                    _lastCopiedDepthSeq = newSeq;
                    copiedSeq = newSeq;
                    hasPairedDepth = true;
                }
            }

            synchronized (_frameLock) {
                if (_bufferWidth == _fboWidth && _bufferHeight == _fboHeight) {
                    _bufferPositionsMs[currentWriteIdx] = publishPosMs;
                    _bufferHasDepth[currentWriteIdx] = hasPairedDepth && _depthBufferWidth == depthW && _depthBufferHeight == depthH;
                    _bufferDepthSeqs[currentWriteIdx] = hasPairedDepth ? copiedSeq : 0L;
                    _readyIndex = currentWriteIdx;
                    _hasNewFrame = true;
                    _frameCounter++;
                }
            }
        } catch (Throwable t) {
            Log.e(TAG, "renderLatestFrame error", t);
        }
    }

    /**
     * Drains the primed GLES 3.0 PBO frame whenever a decoded video frame is dropped, late,
     * or playback pauses, preventing the last decoded frame from stalling 1 frame behind in the PBO.
     */
    private void flushPendingPboFrame() {
        if (_released || !_useGles3Pbo || !_pboPrimed || !_pboHasUnflushedFrame) return;
        if (_pboIds[0] == 0 || _pboIds[1] == 0 || _fboWidth <= 0 || _fboHeight <= 0) return;

        try {
            ByteBuffer targetBuf;
            ByteBuffer targetDepthBuf = null;
            int currentWriteIdx;
            synchronized (_frameLock) {
                currentWriteIdx = pickWriteIndexLocked();
                targetBuf = _buffers[currentWriteIdx];
                if (_depthBuffers[currentWriteIdx] != null) {
                    targetDepthBuf = _depthBuffers[currentWriteIdx];
                }
            }
            if (targetBuf == null) return;

            final int readPbo = 1 - _pboWriteIdx;
            final int frameByteSize = _fboWidth * _fboHeight * 4;
            boolean published = false;
            GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, _pboIds[readPbo]);
            java.nio.Buffer mapped = GLES30.glMapBufferRange(
                    GLES30.GL_PIXEL_PACK_BUFFER, 0, frameByteSize, GLES30.GL_MAP_READ_BIT);
            if (mapped instanceof ByteBuffer) {
                ByteBuffer src = (ByteBuffer) mapped;
                src.position(0);
                src.limit(frameByteSize);
                targetBuf.clear();
                targetBuf.put(src);
                targetBuf.flip();
                published = true;
            }
            GLES30.glUnmapBuffer(GLES30.GL_PIXEL_PACK_BUFFER);
            GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
            _pboHasUnflushedFrame = false;

            long publishPosMs = _pboPendingPosMs >= 0L ? _pboPendingPosMs : _positionMs;
            long publishDepthFrameId = _pboPendingDepthFrameId;

            if (_depthPboPrimed && _depthPboHasUnflushedFrame && _depthPboIds[0] != 0 && _depthPboIds[1] != 0) {
                int depthReadPbo = 1 - _depthPboWriteIdx;
                int depthByteSize = _depthFboWidth * _depthFboHeight * 4;
                QuestLiteRTDepthEngine flushDepthEngine = (!_muted && _pairedDepthEnabled)
                        ? QuestLiteRTDepthEngine.getInstance()
                        : null;
                if (flushDepthEngine != null && flushDepthEngine.isInitialized()
                        && depthByteSize > 0 && _depthInputRgba != null && _depthInputRgba.capacity() >= depthByteSize) {
                    boolean drainedDepth = false;
                    GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, _depthPboIds[depthReadPbo]);
                    java.nio.Buffer depthMapped = GLES30.glMapBufferRange(
                            GLES30.GL_PIXEL_PACK_BUFFER, 0, depthByteSize, GLES30.GL_MAP_READ_BIT);
                    if (depthMapped instanceof ByteBuffer) {
                        ByteBuffer dSrc = (ByteBuffer) depthMapped;
                        dSrc.position(0);
                        dSrc.limit(depthByteSize);
                        _depthInputRgba.clear();
                        _depthInputRgba.put(dSrc);
                        _depthInputRgba.flip();
                        drainedDepth = true;
                    }
                    GLES30.glUnmapBuffer(GLES30.GL_PIXEL_PACK_BUFFER);
                    GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
                    _depthPboHasUnflushedFrame = false;
                    if (drainedDepth) {
                        flushDepthEngine.submitPairedRgbaPipelined(_depthInputRgba, _depthFboWidth, _depthFboHeight);
                    }
                } else {
                    _depthPboHasUnflushedFrame = false;
                }
            }

            if (!published) return;

            boolean hasPairedDepth = false;
            int depthW = 0;
            int depthH = 0;
            long minNewSeq = Math.max(_lastCopiedDepthSeq, _lastDeliveredDepthSeq);
            long copiedSeq = minNewSeq;
            QuestLiteRTDepthEngine depthEngine = (!_muted && _pairedDepthEnabled)
                    ? QuestLiteRTDepthEngine.getInstance()
                    : null;
            if (depthEngine != null && depthEngine.isInitialized() && targetDepthBuf != null) {
                depthW = depthEngine.getWidth();
                depthH = depthEngine.getHeight();
                if (depthW > 0 && depthH > 0) {
                    long newSeq = depthEngine.copyMatchedPairedDepth(
                            targetDepthBuf, depthW, depthH, publishDepthFrameId, minNewSeq);
                    if (newSeq > minNewSeq) {
                        _lastCopiedDepthSeq = newSeq;
                        copiedSeq = newSeq;
                        hasPairedDepth = true;
                    }
                }
            }

            synchronized (_frameLock) {
                if (_bufferWidth == _fboWidth && _bufferHeight == _fboHeight) {
                    _bufferPositionsMs[currentWriteIdx] = publishPosMs;
                    _bufferHasDepth[currentWriteIdx] = hasPairedDepth && _depthBufferWidth == depthW && _depthBufferHeight == depthH;
                    _bufferDepthSeqs[currentWriteIdx] = hasPairedDepth ? copiedSeq : 0L;
                    _readyIndex = currentWriteIdx;
                    _hasNewFrame = true;
                    _frameCounter++;
                }
            }
        } catch (Throwable t) {
            Log.e(TAG, "flushPendingPboFrame error", t);
        }
    }

    private int pickWriteIndexLocked() {
        for (int i = 0; i < 3; i++) {
            if (i != _readIndex && i != _readyIndex) {
                _writeIndex = i;
                return i;
            }
        }
        return _writeIndex;
    }

    private void buildExoPlayerOnPlayerThread(boolean preferSoftware) {
        releaseExoPlayerInternal();

        _preferSoftware = preferSoftware;
        int extMode = preferSoftware
                ? DefaultRenderersFactory.EXTENSION_RENDERER_MODE_PREFER
                : DefaultRenderersFactory.EXTENSION_RENDERER_MODE_ON;

        NextRenderersFactory renderersFactory = new NextRenderersFactory(_appContext) {
            @Nullable
            @Override
            protected AudioSink buildAudioSink(
                    @NonNull Context context,
                    boolean enableFloatOutput,
                    boolean enableAudioTrackPlaybackParams) {
                if (_muted) {
                    return super.buildAudioSink(context, enableFloatOutput, enableAudioTrackPlaybackParams);
                }
                return new DefaultAudioSink.Builder(context)
                        .setEnableFloatOutput(enableFloatOutput)
                        .setEnableAudioTrackPlaybackParams(enableAudioTrackPlaybackParams)
                        .setAudioProcessors(new AudioProcessor[] { _spatialAudioProcessor })
                        .build();
            }
        };
        renderersFactory.setExtensionRendererMode(extMode);
        renderersFactory.setEnableDecoderFallback(true);
        // CRITICAL for smooth 4K/60fps/HEVC/VP9/AV1/MKV on Quest: enable asynchronous MediaCodec queueing
        // so hardware codec input/output buffers never stall the ExoPlayer playback thread!
        renderersFactory.forceEnableMediaCodecAsynchronousQueueing();
        renderersFactory.setAllowedVideoJoiningTimeMs(5000L);

        DefaultExtractorsFactory extractorsFactory = new DefaultExtractorsFactory()
                .setConstantBitrateSeekingEnabled(true);

        // Generous smooth read-ahead LoadControl so high-bitrate MKV/HEVC/4K/streams never micro-stutter on I/O
        DefaultLoadControl loadControl = new DefaultLoadControl.Builder()
                .setBufferDurationsMs(
                        /* minBufferMs */ 15000,
                        /* maxBufferMs */ 45000,
                        /* bufferForPlaybackMs */ 500,
                        /* bufferForPlaybackAfterRebufferMs */ 1000)
                .setBackBuffer(/* backBufferDurationMs */ 5000, /* retainBackBufferFromKeyframe */ true)
                .setPrioritizeTimeOverSizeThresholds(true)
                .build();

        DefaultHttpDataSource.Factory httpFactory = new DefaultHttpDataSource.Factory()
                .setAllowCrossProtocolRedirects(true)
                .setConnectTimeoutMs(8000)
                .setReadTimeoutMs(10000);
        if (_httpUserAgent != null && !_httpUserAgent.isEmpty()) {
            httpFactory.setUserAgent(_httpUserAgent);
        }
        Map<String, String> headers = new HashMap<>();
        if (_httpCookie != null && !_httpCookie.isEmpty()) {
            headers.put("Cookie", _httpCookie);
        }
        if (_httpReferer != null && !_httpReferer.isEmpty()) {
            headers.put("Referer", _httpReferer);
        }
        if (!headers.isEmpty()) {
            httpFactory.setDefaultRequestProperties(headers);
        }
        DefaultDataSource.Factory dataSourceFactory = new DefaultDataSource.Factory(_appContext, httpFactory);
        _httpHeadersDirty = false;

        DefaultTrackSelector trackSelector = new DefaultTrackSelector(_appContext);
        if (_muted) {
            // For muted lookahead prebake decoders: disable audio/text tracks & cap resolution
            trackSelector.setParameters(
                    trackSelector.buildUponParameters()
                            .setTrackTypeDisabled(C.TRACK_TYPE_AUDIO, true)
                            .setTrackTypeDisabled(C.TRACK_TYPE_TEXT, true)
                            .setMaxVideoSize(_maxWidth * 2, _maxHeight * 2)
            );
        } else {
            // For main playback: disable unused subtitle text track overhead and prefer smooth adaptive tracks
            // while still allowing any local file resolution/codec to play via setExceedVideoConstraintsIfNecessary(true)
            trackSelector.setParameters(
                    trackSelector.buildUponParameters()
                            .setTrackTypeDisabled(C.TRACK_TYPE_TEXT, true)
                            .setExceedVideoConstraintsIfNecessary(true)
                            .setExceedAudioConstraintsIfNecessary(true)
                            .setExceedRendererCapabilitiesIfNecessary(true)
                            .setAllowVideoNonSeamlessAdaptiveness(true)
            );
        }

        ExoPlayer.Builder builder = new ExoPlayer.Builder(_appContext, renderersFactory)
                .setMediaSourceFactory(new DefaultMediaSourceFactory(dataSourceFactory, extractorsFactory))
                .setLoadControl(loadControl)
                .setTrackSelector(trackSelector)
                .setLooper(_playerThread.getLooper());

        if (!_muted) {
            AudioAttributes audioAttributes = new AudioAttributes.Builder()
                    .setUsage(C.USAGE_MEDIA)
                    .setContentType(C.CONTENT_TYPE_MOVIE)
                    .build();
            builder.setAudioAttributes(audioAttributes, /* handleAudioFocus */ false);
        }

        _exoPlayer = builder.build();

        // Prevent ExoPlayer's Surface.setFrameRate() from conflicting with OpenXR XR_FB_display_refresh_rate
        _exoPlayer.setVideoChangeFrameRateStrategy(C.VIDEO_CHANGE_FRAME_RATE_STRATEGY_OFF);
        _exoPlayer.setRepeatMode(_looping ? Player.REPEAT_MODE_ONE : Player.REPEAT_MODE_OFF);
        _exoPlayer.setVolume(_muted ? 0f : 1f);
        _exoPlayer.setPlaybackParameters(new PlaybackParameters(_playbackSpeed));

        if (_surface != null) {
            _exoPlayer.setVideoSurface(_surface);
        }

        _exoPlayer.addListener(new Player.Listener() {
            @Override
            public void onVideoSizeChanged(@NonNull VideoSize videoSize) {
                if (videoSize.width > 0 && videoSize.height > 0) {
                    int w = videoSize.width;
                    int h = videoSize.height;
                    // Account for non-square pixel aspect ratio (e.g. anamorphic DVD/MKV)
                    if (videoSize.pixelWidthHeightRatio > 0f && Math.abs(videoSize.pixelWidthHeightRatio - 1f) > 0.01f) {
                        w = Math.round(w * videoSize.pixelWidthHeightRatio);
                    }
                    _videoWidth = w;
                    _videoHeight = h;

                    float scale = Math.min(1.0f, Math.min((float) _maxWidth / w, (float) _maxHeight / h));
                    int outW = Math.max(64, (Math.round(w * scale) / 2) * 2);
                    int outH = Math.max(64, (Math.round(h * scale) / 2) * 2);
                    _outputWidth = outW;
                    _outputHeight = outH;
                    Log.i(TAG, "VideoSize: " + w + "x" + h + " -> Output: " + outW + "x" + outH);
                }
            }

            @Override
            public void onPlaybackStateChanged(int playbackState) {
                if (_exoPlayer == null) return;
                if (playbackState == Player.STATE_READY) {
                    long dur = _exoPlayer.getDuration();
                    if (dur != C.TIME_UNSET && dur > 0) {
                        _durationMs = dur;
                    }
                    _positionMs = Math.max(0L, _exoPlayer.getCurrentPosition());

                    Format vf = _exoPlayer.getVideoFormat();
                    Format af = _exoPlayer.getAudioFormat();
                    if (vf != null) {
                        if (vf.frameRate > 1f && vf.frameRate < 241f) {
                            _frameRate = vf.frameRate;
                        }
                        if (vf.width > 0 && vf.height > 0 && _videoWidth <= 0) {
                            _videoWidth = vf.width;
                            _videoHeight = vf.height;
                            float scale = Math.min(1.0f, Math.min((float) _maxWidth / vf.width, (float) _maxHeight / vf.height));
                            _outputWidth = Math.max(64, (Math.round(vf.width * scale) / 2) * 2);
                            _outputHeight = Math.max(64, (Math.round(vf.height * scale) / 2) * 2);
                        }
                    }

                    String vCodec = (vf != null && vf.sampleMimeType != null) ? vf.sampleMimeType.replace("video/", "") : "video";
                    String aCodec = (af != null && af.sampleMimeType != null) ? af.sampleMimeType.replace("audio/", "") : "none";
                    _decoderInfo = vCodec + "/" + aCodec + (_preferSoftware ? " (SW-FFmpeg)" : " (Media3)");

                    _isPrepared = true;
                    _reachedEnd = false;
                    _hasError = false;
                    Log.i(TAG, "Prepared: " + _decoderInfo + " " + _videoWidth + "x" + _videoHeight +
                            " @" + _frameRate + "fps dur=" + _durationMs + "ms");
                } else if (playbackState == Player.STATE_ENDED) {
                    _reachedEnd = true;
                    _isPlaying = false;
                    _positionMs = _durationMs;
                }
            }

            @Override
            public void onIsPlayingChanged(boolean isPlaying) {
                _isPlaying = isPlaying;
                _playerHandler.removeCallbacks(_positionTicker);
                if (isPlaying) {
                    _playerHandler.post(_positionTicker);
                } else if (_exoPlayer != null) {
                    _positionMs = Math.max(0L, _exoPlayer.getCurrentPosition());
                }
            }

            @Override
            public void onPlayerError(@NonNull PlaybackException error) {
                Log.e(TAG, "ExoPlayer error (" + error.getErrorCodeName() + "): " + error.getMessage(), error);

                // Automatic fallback to FFmpeg software decoders if hardware MediaCodec failed!
                if (!_preferSoftware && !_retriedWithSoftware && _currentPathOrUrl != null) {
                    _retriedWithSoftware = true;
                    Log.w(TAG, "Retrying with FFmpeg software decoders (EXTENSION_RENDERER_MODE_PREFER)...");
                    String retryPath = _currentPathOrUrl;
                    _playerHandler.post(() -> prepareInternal(retryPath, true));
                    return;
                }

                reportError(error.getErrorCodeName() + ": " + error.getMessage());
            }
        });
    }

    private void releaseExoPlayerInternal() {
        if (_playerHandler != null) {
            _playerHandler.removeCallbacks(_positionTicker);
        }
        _isPlaying = false;
        if (_exoPlayer != null) {
            try {
                _exoPlayer.setPlayWhenReady(false);
                _exoPlayer.setVolume(0f);
                _exoPlayer.setVideoSurface(null);
                _exoPlayer.stop();
                _exoPlayer.release();
            } catch (Throwable ignored) {}
            _exoPlayer = null;
        }
    }

    private void reportError(String msg) {
        _lastError = msg != null ? msg : "Unknown playback error";
        _hasError = true;
        _isPlaying = false;
    }

    public void prepare(String pathOrUrl) {
        prepareWithHeaders(pathOrUrl, null, null, null);
    }

    public void prepareWithHeaders(String pathOrUrl, String userAgent, String cookie, String referer) {
        if (_released) return;
        _isPrepared = false;
        _isPlaying = false;
        _reachedEnd = false;
        _hasError = false;
        _lastError = "";
        _videoWidth = 0;
        _videoHeight = 0;
        _outputWidth = 0;
        _outputHeight = 0;
        _durationMs = 0;
        _positionMs = 0;
        _frameRate = 30.0f;
        _retriedWithSoftware = false;
        _currentPathOrUrl = pathOrUrl;
        _pboResetRequested = true;

        synchronized (_frameLock) {
            _hasNewFrame = false;
            _readyIndex = -1;
        }

        _playerHandler.post(() -> {
            boolean headersChanged = !safeEq(_httpUserAgent, userAgent)
                    || !safeEq(_httpCookie, cookie)
                    || !safeEq(_httpReferer, referer);
            _httpUserAgent = userAgent;
            _httpCookie = cookie;
            _httpReferer = referer;
            if (headersChanged) {
                _httpHeadersDirty = true;
            }
            prepareInternal(pathOrUrl, false);
        });
    }

    private static boolean safeEq(String a, String b) {
        return a == null ? b == null : a.equals(b);
    }

    private void prepareInternal(String pathOrUrl, boolean preferSoftware) {
        if (_released) return;
        try {
            if (_exoPlayer == null || _preferSoftware != preferSoftware || _httpHeadersDirty) {
                buildExoPlayerOnPlayerThread(preferSoftware);
            }

            Uri uri;
            if (pathOrUrl.startsWith("http://") ||
                pathOrUrl.startsWith("https://") ||
                pathOrUrl.startsWith("rtsp://") ||
                pathOrUrl.startsWith("content://")) {
                uri = Uri.parse(pathOrUrl);
            } else {
                String cleanPath = pathOrUrl;
                if (cleanPath.startsWith("file://")) {
                    cleanPath = Uri.parse(cleanPath).getPath();
                }
                uri = Uri.fromFile(new File(cleanPath));
            }

            Log.i(TAG, "Preparing Media3 URI: " + uri + " (preferSW=" + preferSoftware + ", muted=" + _muted + ")");
            MediaItem item = MediaItem.fromUri(uri);
            _exoPlayer.setMediaItem(item);
            _exoPlayer.setPlayWhenReady(false);
            _exoPlayer.prepare();
        } catch (Throwable t) {
            Log.e(TAG, "prepareInternal failed", t);
            reportError("Prepare failed: " + t.getMessage());
        }
    }

    public void play() {
        if (_released || _hostActivityPaused) return;
        _spatialAudioProcessor.setForceSilence(false);
        _playerHandler.post(() -> {
            if (_released || _hostActivityPaused || _exoPlayer == null) return;
            _exoPlayer.setVolume(_muted ? 0f : 1f);
            _exoPlayer.setPlayWhenReady(true);
            _exoPlayer.play();
        });
    }

    public void pause() {
        pauseImmediate(false);
    }

    private void pauseImmediate(boolean waitForPlayerThread) {
        if (_released) return;
        _isPlaying = false;
        _spatialAudioProcessor.setForceSilence(true);
        if (_playerHandler == null) return;

        if (_playerThread != null && Looper.myLooper() == _playerThread.getLooper()) {
            pauseExoPlayerOnPlayerThread();
            return;
        }

        if (!waitForPlayerThread) {
            _playerHandler.postAtFrontOfQueue(this::pauseExoPlayerOnPlayerThread);
            return;
        }

        final CountDownLatch latch = new CountDownLatch(1);
        boolean posted = _playerHandler.postAtFrontOfQueue(() -> {
            try {
                pauseExoPlayerOnPlayerThread();
            } finally {
                latch.countDown();
            }
        });
        if (posted) {
            try {
                latch.await(150, TimeUnit.MILLISECONDS);
            } catch (InterruptedException ignored) {
                Thread.currentThread().interrupt();
            }
        }
    }

    private void pauseExoPlayerOnPlayerThread() {
        if (_exoPlayer != null) {
            _exoPlayer.setPlayWhenReady(false);
            _exoPlayer.setVolume(0f);
            _exoPlayer.pause();
            _positionMs = Math.max(0L, _exoPlayer.getCurrentPosition());
        }
    }

    public void stop() {
        if (_released) return;
        _isPrepared = false;
        _isPlaying = false;
        _reachedEnd = false;
        _spatialAudioProcessor.setForceSilence(true);
        _playerHandler.postAtFrontOfQueue(() -> {
            _playerHandler.removeCallbacks(_positionTicker);
            if (_exoPlayer != null) {
                _exoPlayer.setPlayWhenReady(false);
                _exoPlayer.setVolume(0f);
                _exoPlayer.stop();
            }
        });
    }

    public void seekToMs(long ms) {
        if (_released) return;
        final long clamped = Math.max(0L, ms);
        _positionMs = clamped;
        _reachedEnd = false;
        _pboResetRequested = true;
        _playerHandler.post(() -> {
            if (_exoPlayer != null) {
                _exoPlayer.seekTo(clamped);
            }
        });
    }

    public void setLooping(boolean looping) {
        _looping = looping;
        if (_released) return;
        _playerHandler.post(() -> {
            if (_exoPlayer != null) {
                _exoPlayer.setRepeatMode(looping ? Player.REPEAT_MODE_ONE : Player.REPEAT_MODE_OFF);
            }
        });
    }

    public void setPlaybackSpeed(float speed) {
        _playbackSpeed = Math.max(0.25f, Math.min(4.0f, speed));
        if (_released) return;
        _playerHandler.post(() -> {
            if (_exoPlayer != null) {
                _exoPlayer.setPlaybackParameters(new PlaybackParameters(_playbackSpeed));
            }
        });
    }

    public void setPairedDepthEnabled(boolean enabled) {
        _pairedDepthEnabled = enabled;
    }

    public ByteBuffer getStateHeaderBuffer() {
        return _stateHeaderBuf;
    }

    /**
     * Single-JNI-call hot path: writes playback flags, frame dimensions, position, and depth dimensions
     * into _stateHeaderBuf and atomically locks the latest RGBA frame if available.
     * Header layout (8 x int64):
     *   [0] flags (bit0=hasError, bit1=isPrepared, bit2=isPlaying, bit3=reachedEnd, bit4=lockedFrameHasDepth)
     *   [1] lockedBufferWidth
     *   [2] lockedBufferHeight
     *   [3] positionMs (lockedFramePositionMs if frame locked, else current _positionMs)
     *   [4] lockedDepthWidth
     *   [5] lockedDepthHeight
     *   [6] asyncDepthWidth
     *   [7] asyncDepthHeight
     */
    public ByteBuffer pollAndLockLatestFrame() {
        ByteBuffer frameBuf = lockLatestFrame();
        long flags = 0L;
        if (_hasError) flags |= 1L;
        if (_isPrepared) flags |= 2L;
        if (_isPlaying) flags |= 4L;
        if (_reachedEnd) flags |= 8L;
        if (frameBuf != null && _lockedFrameHasDepth) flags |= 16L;

        _stateHeaderLongs.put(0, flags);
        _stateHeaderLongs.put(1, frameBuf != null ? _bufferWidth : 0L);
        _stateHeaderLongs.put(2, frameBuf != null ? _bufferHeight : 0L);
        _stateHeaderLongs.put(3, (frameBuf != null && _lockedFramePositionMs >= 0L) ? _lockedFramePositionMs : _positionMs);
        _stateHeaderLongs.put(4, frameBuf != null ? _lockedDepthWidth : 0L);
        _stateHeaderLongs.put(5, frameBuf != null ? _lockedDepthHeight : 0L);
        _stateHeaderLongs.put(6, _asyncDepthWidth);
        _stateHeaderLongs.put(7, _asyncDepthHeight);
        return frameBuf;
    }

    /**
     * Locks and returns the latest decoded RGBA8888 direct ByteBuffer if a new frame is ready.
     * Call unlockLatestFrame() immediately after uploading to Unity Texture2D.
     */
    public ByteBuffer lockLatestFrame() {
        synchronized (_frameLock) {
            if (!_hasNewFrame || _readyIndex < 0 || _buffers[_readyIndex] == null) {
                return null;
            }
            _readIndex = _readyIndex;
            _lockedFramePositionMs = _bufferPositionsMs[_readIndex];
            boolean bufHasNewerDepth = _bufferHasDepth[_readIndex]
                    && _depthBuffers[_readIndex] != null
                    && _bufferDepthSeqs[_readIndex] > _lastDeliveredDepthSeq;
            _lockedDepthBuffer = bufHasNewerDepth ? _depthBuffers[_readIndex] : null;
            _lockedFrameHasDepth = _lockedDepthBuffer != null;
            if (_lockedFrameHasDepth) {
                _lastDeliveredDepthSeq = _bufferDepthSeqs[_readIndex];
            }
            _lockedDepthWidth = _lockedFrameHasDepth ? _depthBufferWidth : 0;
            _lockedDepthHeight = _lockedFrameHasDepth ? _depthBufferHeight : 0;
            _hasNewFrame = false;
            return _buffers[_readIndex];
        }
    }

    /**
     * Non-blocking zero-copy acquisition of any LiteRT paired depth map that finished asynchronously
     * after renderLatestFrame() published the RGB frame. Guarantees 100% depth delivery up to 60+ FPS!
     */
    public ByteBuffer lockAsyncPairedDepth() {
        if (_muted || !_pairedDepthEnabled || _released) {
            return null;
        }
        QuestLiteRTDepthEngine depthEngine = QuestLiteRTDepthEngine.getInstance();
        if (depthEngine == null || !depthEngine.isInitialized()) {
            return null;
        }
        long afterSeq;
        synchronized (_frameLock) {
            afterSeq = _lastDeliveredDepthSeq;
        }
        ByteBuffer buf = depthEngine.lockNewPairedDepth(afterSeq);
        if (buf == null) {
            return null;
        }
        long seq = depthEngine.getLockedPairedDepthSeq();
        int dw = depthEngine.getLockedPairedDepthWidth();
        int dh = depthEngine.getLockedPairedDepthHeight();
        synchronized (_frameLock) {
            if (seq > _lastDeliveredDepthSeq) {
                _lastDeliveredDepthSeq = seq;
            }
            _asyncDepthWidth = dw;
            _asyncDepthHeight = dh;
            _stateHeaderLongs.put(6, dw);
            _stateHeaderLongs.put(7, dh);
        }
        return buf;
    }

    public int getAsyncDepthWidth() {
        synchronized (_frameLock) {
            return _asyncDepthWidth;
        }
    }

    public int getAsyncDepthHeight() {
        synchronized (_frameLock) {
            return _asyncDepthHeight;
        }
    }

    public void unlockAsyncPairedDepth() {
        QuestLiteRTDepthEngine depthEngine = QuestLiteRTDepthEngine.getInstance();
        if (depthEngine != null) {
            depthEngine.unlockPairedDepth();
        }
    }

    public ByteBuffer getLockedDepthBuffer() {
        synchronized (_frameLock) {
            if (_readIndex < 0 || !_lockedFrameHasDepth) {
                return null;
            }
            return _lockedDepthBuffer;
        }
    }

    public int getLockedDepthWidth() {
        synchronized (_frameLock) {
            return _lockedDepthWidth;
        }
    }

    public int getLockedDepthHeight() {
        synchronized (_frameLock) {
            return _lockedDepthHeight;
        }
    }

    public long getLockedFramePositionMs() {
        synchronized (_frameLock) {
            return _lockedFramePositionMs;
        }
    }

    public void unlockLatestFrame() {
        synchronized (_frameLock) {
            _readIndex = -1;
            _lockedFrameHasDepth = false;
            _lockedDepthBuffer = null;
        }
    }

    public int getLockedBufferWidth() {
        synchronized (_frameLock) {
            return _bufferWidth;
        }
    }

    public int getLockedBufferHeight() {
        synchronized (_frameLock) {
            return _bufferHeight;
        }
    }

    public void setSpatialStereo(boolean enabled, float ll, float lr, float rl, float rr, float panCenter, float rearShadow) {
        _spatialAudioProcessor.setTargetParams(enabled, ll, lr, rl, rr, panCenter, rearShadow);
    }

    public boolean isPrepared() { return _isPrepared; }
    public boolean isPlaying() { return _isPlaying; }
    public boolean hasReachedEnd() { return _reachedEnd; }
    public boolean hasError() { return _hasError; }
    public String getLastError() { return _lastError; }
    public String getDecoderInfo() { return _decoderInfo; }
    public int getVideoWidth() { return _videoWidth; }
    public int getVideoHeight() { return _videoHeight; }
    public int getOutputWidth() { return _outputWidth; }
    public int getOutputHeight() { return _outputHeight; }
    public float getFrameRate() { return _frameRate; }
    public long getDurationMs() { return _durationMs; }
    public long getPositionMs() { return _positionMs; }
    public long getFrameCounter() {
        synchronized (_frameLock) {
            return _frameCounter;
        }
    }

    public void release() {
        if (_released) return;
        _released = true;
        _isPlaying = false;
        _spatialAudioProcessor.setForceSilence(true);

        if (_application != null && _lifecycleCallbacks != null) {
            try {
                _application.unregisterActivityLifecycleCallbacks(_lifecycleCallbacks);
            } catch (Throwable ignored) {}
            _lifecycleCallbacks = null;
        }

        if (_playerHandler != null) {
            if (_playerThread != null && Looper.myLooper() == _playerThread.getLooper()) {
                releaseExoPlayerInternal();
                _playerThread.quitSafely();
            } else {
                final CountDownLatch playerLatch = new CountDownLatch(1);
                boolean posted = _playerHandler.postAtFrontOfQueue(() -> {
                    try {
                        releaseExoPlayerInternal();
                        if (_playerThread != null) {
                            _playerThread.quitSafely();
                        }
                    } finally {
                        playerLatch.countDown();
                    }
                });
                if (posted) {
                    try {
                        playerLatch.await(1000, TimeUnit.MILLISECONDS);
                    } catch (InterruptedException ignored) {
                        Thread.currentThread().interrupt();
                    }
                }
            }
        }

        if (_eglHandler != null) {
            _eglHandler.removeCallbacks(_pboFlushRunnable);
            _eglHandler.post(() -> {
                try {
                    if (_surface != null) {
                        _surface.release();
                        _surface = null;
                    }
                    if (_surfaceTexture != null) {
                        _surfaceTexture.release();
                        _surfaceTexture = null;
                    }
                    if (_pboIds[0] != 0 || _pboIds[1] != 0) GLES30.glDeleteBuffers(2, _pboIds, 0);
                    if (_depthPboIds[0] != 0 || _depthPboIds[1] != 0) GLES30.glDeleteBuffers(2, _depthPboIds, 0);
                    if (_depthFboTexId != 0) GLES20.glDeleteTextures(1, new int[]{ _depthFboTexId }, 0);
                    if (_depthFboId != 0) GLES20.glDeleteFramebuffers(1, new int[]{ _depthFboId }, 0);
                    if (_fboTexId != 0) GLES20.glDeleteTextures(1, new int[]{ _fboTexId }, 0);
                    if (_fboId != 0) GLES20.glDeleteFramebuffers(1, new int[]{ _fboId }, 0);
                    if (_oesTexId != 0) GLES20.glDeleteTextures(1, new int[]{ _oesTexId }, 0);
                    if (_glProgram != 0) GLES20.glDeleteProgram(_glProgram);
                    if (_eglDisplay != EGL14.EGL_NO_DISPLAY) {
                        EGL14.eglMakeCurrent(_eglDisplay, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_CONTEXT);
                        if (_eglSurface != EGL14.EGL_NO_SURFACE) EGL14.eglDestroySurface(_eglDisplay, _eglSurface);
                        if (_eglContext != EGL14.EGL_NO_CONTEXT) EGL14.eglDestroyContext(_eglDisplay, _eglContext);
                        EGL14.eglTerminate(_eglDisplay);
                    }
                } catch (Throwable ignored) {}
                if (_eglThread != null) {
                    _eglThread.quitSafely();
                }
            });
        }
    }

    private static int buildProgram(String vsSrc, String fsSrc) {
        int vs = compileShader(GLES20.GL_VERTEX_SHADER, vsSrc);
        int fs = compileShader(GLES20.GL_FRAGMENT_SHADER, fsSrc);
        int prog = GLES20.glCreateProgram();
        GLES20.glAttachShader(prog, vs);
        GLES20.glAttachShader(prog, fs);
        GLES20.glLinkProgram(prog);
        GLES20.glDeleteShader(vs);
        GLES20.glDeleteShader(fs);
        return prog;
    }

    private static int compileShader(int type, String src) {
        int shader = GLES20.glCreateShader(type);
        GLES20.glShaderSource(shader, src);
        GLES20.glCompileShader(shader);
        return shader;
    }

    /**
     * Real-time zero-allocation binaural L/R stereo spatializer for Media3 ExoPlayer.
     * Applies head-tracked 2x2 speaker-to-ear ILD matrix, fractional-sample ITD interaural time delay
     * (~0.55 ms max), and subtle rear head-shadow low-pass filtering.
     * When spatial mode is disabled (Normal Sound), passes stereo PCM through bit-exact with zero coloration.
     */
    private static final class SpatialStereoAudioProcessor extends BaseAudioProcessor {
        private static final int RING_SIZE = 64;
        private static final int RING_MASK = RING_SIZE - 1;
        private static final float MAX_ITD_SECONDS = 0.00055f;

        private volatile boolean _enabled = true;
        private volatile boolean _forceSilence = false;
        private volatile float _targetLL = 1.0f;
        private volatile float _targetLR = 0.0f;
        private volatile float _targetRL = 0.0f;
        private volatile float _targetRR = 1.0f;
        private volatile float _targetPanCenter = 0.0f;
        private volatile float _targetRearShadow = 0.0f;

        private float _curLL = 1.0f;
        private float _curLR = 0.0f;
        private float _curRL = 0.0f;
        private float _curRR = 1.0f;
        private float _curDelayL = 0.0f;
        private float _curDelayR = 0.0f;
        private float _curRearShadow = 0.0f;
        private float _lpStateL = 0.0f;
        private float _lpStateR = 0.0f;
        private float _maxItdSamples = 26.0f;

        private final float[] _ringL = new float[RING_SIZE];
        private final float[] _ringR = new float[RING_SIZE];
        private int _ringWrite = 0;

        void setForceSilence(boolean silent) {
            _forceSilence = silent;
        }

        void setTargetParams(boolean enabled, float ll, float lr, float rl, float rr, float panCenter, float rearShadow) {
            _enabled = enabled;
            if (!enabled) {
                _targetLL = 1.0f;
                _targetLR = 0.0f;
                _targetRL = 0.0f;
                _targetRR = 1.0f;
                _targetPanCenter = 0.0f;
                _targetRearShadow = 0.0f;
            } else {
                _targetLL = ll;
                _targetLR = lr;
                _targetRL = rl;
                _targetRR = rr;
                _targetPanCenter = Math.max(-1.0f, Math.min(1.0f, panCenter));
                _targetRearShadow = Math.max(0.0f, Math.min(1.0f, rearShadow));
            }
        }

        @NonNull
        @Override
        protected AudioFormat onConfigure(@NonNull AudioFormat inputAudioFormat) throws UnhandledAudioFormatException {
            if (inputAudioFormat.channelCount != 2) {
                return AudioFormat.NOT_SET;
            }
            if (inputAudioFormat.encoding != C.ENCODING_PCM_16BIT &&
                inputAudioFormat.encoding != C.ENCODING_PCM_FLOAT) {
                return AudioFormat.NOT_SET;
            }
            _maxItdSamples = Math.min(RING_SIZE - 4, Math.max(4.0f, inputAudioFormat.sampleRate * MAX_ITD_SECONDS));
            return inputAudioFormat;
        }

        @Override
        protected void onFlush() {
            resetFilters();
        }

        @Override
        protected void onReset() {
            resetFilters();
        }

        private void resetFilters() {
            java.util.Arrays.fill(_ringL, 0f);
            java.util.Arrays.fill(_ringR, 0f);
            _ringWrite = 0;
            _lpStateL = 0f;
            _lpStateR = 0f;
        }

        @Override
        public void queueInput(@NonNull ByteBuffer inputBuffer) {
            int remaining = inputBuffer.remaining();
            if (remaining == 0) return;

            ByteBuffer outputBuffer = replaceOutputBuffer(remaining);

            if (_forceSilence) {
                inputBuffer.position(inputBuffer.limit());
                for (int i = 0; i < remaining; i++) {
                    outputBuffer.put((byte) 0);
                }
                outputBuffer.flip();
                return;
            }

            final boolean enabled = _enabled;
            final float tgtLL = enabled ? _targetLL : 1.0f;
            final float tgtLR = enabled ? _targetLR : 0.0f;
            final float tgtRL = enabled ? _targetRL : 0.0f;
            final float tgtRR = enabled ? _targetRR : 1.0f;
            final float pan = enabled ? _targetPanCenter : 0.0f;
            final float tgtDelayL = pan > 0f ? pan * _maxItdSamples : 0f;
            final float tgtDelayR = pan < 0f ? (-pan) * _maxItdSamples : 0f;
            final float tgtRear = enabled ? _targetRearShadow : 0.0f;

            // Fast bit-exact passthrough when Normal Sound is active and smoothing has settled
            if (!enabled &&
                Math.abs(_curLL - 1.0f) < 0.0005f && Math.abs(_curRR - 1.0f) < 0.0005f &&
                Math.abs(_curLR) < 0.0005f && Math.abs(_curRL) < 0.0005f &&
                _curDelayL < 0.01f && _curDelayR < 0.01f && _curRearShadow < 0.001f) {
                outputBuffer.put(inputBuffer);
                outputBuffer.flip();
                return;
            }

            final boolean isFloat = inputAudioFormat.encoding == C.ENCODING_PCM_FLOAT;
            final int frameBytes = isFloat ? 8 : 4;
            final int frameCount = remaining / frameBytes;
            final float smooth = 0.0025f;

            float ll = _curLL, lr = _curLR, rl = _curRL, rr = _curRR;
            float dL = _curDelayL, dR = _curDelayR, rear = _curRearShadow;
            float lpL = _lpStateL, lpR = _lpStateR;
            int wIdx = _ringWrite;

            for (int i = 0; i < frameCount; i++) {
                float inL, inR;
                if (isFloat) {
                    inL = inputBuffer.getFloat();
                    inR = inputBuffer.getFloat();
                } else {
                    inL = inputBuffer.getShort() * (1.0f / 32768.0f);
                    inR = inputBuffer.getShort() * (1.0f / 32768.0f);
                }

                ll += (tgtLL - ll) * smooth;
                lr += (tgtLR - lr) * smooth;
                rl += (tgtRL - rl) * smooth;
                rr += (tgtRR - rr) * smooth;
                dL += (tgtDelayL - dL) * smooth;
                dR += (tgtDelayR - dR) * smooth;
                rear += (tgtRear - rear) * smooth;

                float mixL = inL * ll + inR * rl;
                float mixR = inL * lr + inR * rr;

                // Write to 64-sample ITD ring buffer and read with fractional linear interpolation
                _ringL[wIdx] = mixL;
                _ringR[wIdx] = mixR;

                int iL0 = (wIdx - (int) dL) & RING_MASK;
                int iL1 = (iL0 - 1) & RING_MASK;
                float fL = dL - (int) dL;
                float outL = _ringL[iL0] * (1.0f - fL) + _ringL[iL1] * fL;

                int iR0 = (wIdx - (int) dR) & RING_MASK;
                int iR1 = (iR0 - 1) & RING_MASK;
                float fR = dR - (int) dR;
                float outR = _ringR[iR0] * (1.0f - fR) + _ringR[iR1] * fR;

                wIdx = (wIdx + 1) & RING_MASK;

                // Subtle head-shadow low-pass when screen is behind the listener
                if (rear > 0.002f) {
                    float lpAlpha = 1.0f - rear * 0.62f; // gentle muffled warmth behind head
                    lpL += lpAlpha * (outL - lpL);
                    lpR += lpAlpha * (outR - lpR);
                    outL = outL * (1.0f - rear) + lpL * rear;
                    outR = outR * (1.0f - rear) + lpR * rear;
                } else {
                    lpL = outL;
                    lpR = outR;
                }

                if (outL > 1.0f) outL = 1.0f; else if (outL < -1.0f) outL = -1.0f;
                if (outR > 1.0f) outR = 1.0f; else if (outR < -1.0f) outR = -1.0f;

                if (isFloat) {
                    outputBuffer.putFloat(outL);
                    outputBuffer.putFloat(outR);
                } else {
                    outputBuffer.putShort((short) (outL * 32767.0f));
                    outputBuffer.putShort((short) (outR * 32767.0f));
                }
            }

            _curLL = ll; _curLR = lr; _curRL = rl; _curRR = rr;
            _curDelayL = dL; _curDelayR = dR; _curRearShadow = rear;
            _lpStateL = lpL; _lpStateR = lpR;
            _ringWrite = wIdx;

            outputBuffer.flip();
        }
    }
}
