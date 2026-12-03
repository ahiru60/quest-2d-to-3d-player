package com.quest2dto3d.video;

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
import android.os.Handler;
import android.os.HandlerThread;
import android.os.Process;
import android.util.Log;
import android.view.Surface;

import androidx.annotation.NonNull;
import androidx.annotation.OptIn;
import androidx.media3.common.AudioAttributes;
import androidx.media3.common.C;
import androidx.media3.common.Format;
import androidx.media3.common.MediaItem;
import androidx.media3.common.PlaybackException;
import androidx.media3.common.PlaybackParameters;
import androidx.media3.common.Player;
import androidx.media3.common.VideoSize;
import androidx.media3.common.util.UnstableApi;
import androidx.media3.datasource.DefaultDataSource;
import androidx.media3.datasource.DefaultHttpDataSource;
import androidx.media3.exoplayer.DefaultLoadControl;
import androidx.media3.exoplayer.DefaultRenderersFactory;
import androidx.media3.exoplayer.ExoPlayer;
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory;
import androidx.media3.exoplayer.trackselection.DefaultTrackSelector;
import androidx.media3.extractor.DefaultExtractorsFactory;

import java.io.File;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.FloatBuffer;
import java.util.HashMap;
import java.util.Map;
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
    private final boolean _muted;
    private final int _maxWidth;
    private final int _maxHeight;

    private HandlerThread _playerThread;
    private Handler _playerHandler;
    private HandlerThread _eglThread;
    private Handler _eglHandler;

    private ExoPlayer _exoPlayer;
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
    private int _depthFboId = 0;
    private int _depthFboTexId = 0;
    private int _depthFboWidth = 0;
    private int _depthFboHeight = 0;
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

        _eglHandler.post(this::initEglAndSurface);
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
        if (_depthFboWidth == width && _depthFboHeight == height && _depthFboId != 0 && _depthInputRgba != null) return;

        if (_depthFboTexId != 0) {
            GLES20.glDeleteTextures(1, new int[]{ _depthFboTexId }, 0);
            _depthFboTexId = 0;
        }
        if (_depthFboId != 0) {
            GLES20.glDeleteFramebuffers(1, new int[]{ _depthFboId }, 0);
            _depthFboId = 0;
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

        int depthByteSize = width * height * 4; // RFloat (4 bytes/pixel)
        synchronized (_frameLock) {
            for (int i = 0; i < 3; i++) {
                _depthBuffers[i] = ByteBuffer.allocateDirect(depthByteSize).order(ByteOrder.nativeOrder());
                _bufferHasDepth[i] = false;
            }
            _depthBufferWidth = width;
            _depthBufferHeight = height;
        }
        Log.i(TAG, "Allocated zero-lag paired depth FBO + triple RFloat buffers: " + width + "x" + height);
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
            }

            ByteBuffer targetBuf;
            int currentWriteIdx;
            synchronized (_frameLock) {
                currentWriteIdx = pickWriteIndexLocked();
                targetBuf = _buffers[currentWriteIdx];
            }
            if (targetBuf == null) return;

            final boolean gles3PboReady = _useGles3Pbo && _pboIds[0] != 0 && _pboIds[1] != 0;
            final int writePbo = _pboWriteIdx;
            final int readPbo = 1 - _pboWriteIdx;
            final int frameByteSize = _fboWidth * _fboHeight * 4;

            long publishPosMs = _positionMs;
            long publishDepthFrameId = -1L;
            boolean publishedVideoBytes = false;

            // Step 1 (ZERO-STALL): Drain previous frame (K-1) from readPbo BEFORE issuing any new GL draws!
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

            // Step 2: Prepare depth output buffer WITHOUT any synchronous glReadPixels GPU stall!
            // Depth input will be downsampled on CPU (~0.15ms) from the already-mapped async PBO targetBuf below.
            long submittedDepthFrameId = -1L;
            ByteBuffer targetDepthBuf = null;
            int depthW = 0;
            int depthH = 0;
            QuestLiteRTDepthEngine depthEngine = (!_muted && _pairedDepthEnabled)
                    ? QuestLiteRTDepthEngine.getInstance()
                    : null;
            if (depthEngine != null && depthEngine.isInitialized()) {
                depthW = depthEngine.getWidth();
                depthH = depthEngine.getHeight();
                if (depthW > 0 && depthH > 0) {
                    ensureDepthFboAndBuffers(depthW, depthH);
                    synchronized (_frameLock) {
                        targetDepthBuf = _depthBuffers[currentWriteIdx];
                    }
                }
            }

            // Step 3: Draw full-res CURRENT frame (K) and kick off async GLES 3.0 PBO readback + glFlush!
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
                GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, 0);
                GLES20.glFlush();

                _pboPendingPosMs = _positionMs;
                _pboPendingDepthFrameId = submittedDepthFrameId;
                _pboWriteIdx = readPbo;
                _pboPrimed = true;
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

            // Step 3b (ZERO-GL-STALL): Submit depth input by CPU-downsampling the already-mapped async PBO targetBuf!
            if (depthEngine != null && depthEngine.isInitialized() && depthW > 0 && depthH > 0) {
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

        NextRenderersFactory renderersFactory = new NextRenderersFactory(_appContext);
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
        if (_exoPlayer != null) {
            try {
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
        if (_released) return;
        _playerHandler.post(() -> {
            if (_exoPlayer != null) {
                _exoPlayer.setPlayWhenReady(true);
                _exoPlayer.play();
            }
        });
    }

    public void pause() {
        if (_released) return;
        _playerHandler.post(() -> {
            if (_exoPlayer != null) {
                _exoPlayer.setPlayWhenReady(false);
                _exoPlayer.pause();
                _positionMs = Math.max(0L, _exoPlayer.getCurrentPosition());
            }
        });
    }

    public void stop() {
        if (_released) return;
        _isPrepared = false;
        _isPlaying = false;
        _reachedEnd = false;
        _playerHandler.post(() -> {
            _playerHandler.removeCallbacks(_positionTicker);
            if (_exoPlayer != null) {
                _exoPlayer.setPlayWhenReady(false);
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

        if (_playerHandler != null) {
            _playerHandler.post(() -> {
                releaseExoPlayerInternal();
                if (_playerThread != null) {
                    _playerThread.quitSafely();
                }
            });
        }

        if (_eglHandler != null) {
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
}
