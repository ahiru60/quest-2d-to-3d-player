using System;
using System.IO;
using UnityEngine;
using UnityEngine.Video;

namespace Quest2DTo3D
{
    /// <summary>
    /// Cross-platform universal video playback backend:
    /// - On Meta Quest / Android: uses AndroidX Media3 (ExoPlayer) + NextLib FFmpeg/dav1d decoders
    ///   (plays fMP4, MP4, MKV, WebM, MOV, AVI, FLV, TS/M2TS, OGV, WMV, HLS, DASH, H.264, HEVC 8/10-bit,
    ///   VP8/VP9, AV1, AAC, Opus, Vorbis, AC-3/E-AC-3, DTS, FLAC, MP3, PCM) with zero-copy direct ByteBuffer
    ///   upload into Unity RenderTextures (100% Vulkan & VR 3D compatible).
    /// - In Unity Editor / Desktop: wraps UnityEngine.Video.VideoPlayer with proper URI encoding.
    /// </summary>
    public sealed class UniversalVideoPlayerBackend : IDisposable
    {
        public event Action OnPrepared;
        public event Action OnEndReached;
        public event Action<string> OnError;

        public RenderTexture TargetTexture
        {
            get => _targetTexture;
            set
            {
                _targetTexture = value;
#if !UNITY_ANDROID || UNITY_EDITOR
                if (_unityPlayer != null)
                    _unityPlayer.targetTexture = value;
#endif
            }
        }

        public bool IsPrepared { get; private set; }
        public bool IsPlaying
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return _javaPlayer != null && _javaPlayer.Call<bool>("isPlaying");
#else
                return _unityPlayer != null && _unityPlayer.isPlaying;
#endif
            }
        }

        public int Width { get; private set; }
        public int Height { get; private set; }
        public float FrameRate { get; private set; } = 30f;
        public long FrameCount { get; private set; }
        public double DurationSeconds { get; private set; }
        public double PositionSeconds
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (_javaPlayer == null || !IsPrepared) return 0.0;
                long posMs = _lastUploadedPositionMs >= 0 ? _lastUploadedPositionMs : _javaPlayer.Call<long>("getPositionMs");
                return Math.Max(0.0, posMs / 1000.0);
#else
                if (_unityPlayer == null || !IsPrepared) return 0.0;
                return Math.Max(0.0, _unityPlayer.time);
#endif
            }
        }
        public string DecoderInfo { get; private set; } = "Unity";
        public bool HasPairedDepthThisTick { get; private set; }
        public bool HasPairedDepthGridThisTick { get; private set; }
        public float[] PairedDepthGrid16x9 => _pairedDepthGrid;
        public bool DirectBindVideoTexture { get; set; }
        public Texture DisplayTexture
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (DirectBindVideoTexture && _uploadTexture != null)
                    return _uploadTexture;
#endif
                return _targetTexture;
            }
        }
        public Texture PairedDepthTexture
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (_pairedDepthUploadTex != null)
                    return _pairedDepthUploadTex;
#endif
                return _pairedDepthRT;
            }
        }

        public long Frame
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (_javaPlayer == null || !IsPrepared) return -1;
                long posMs = _lastUploadedPositionMs >= 0 ? _lastUploadedPositionMs : _javaPlayer.Call<long>("getPositionMs");
                float fps = FrameRate > 1f ? FrameRate : 30f;
                return (long)Math.Round((posMs / 1000.0) * fps);
#else
                return _unityPlayer != null ? _unityPlayer.frame : -1;
#endif
            }
        }

        public bool IsUsingMedia3
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return _javaPlayer != null;
#else
                return false;
#endif
            }
        }

        private RenderTexture _targetTexture;
        private RenderTexture _pairedDepthRT;
        private readonly float[] _pairedDepthGrid = new float[16 * 9];
        private readonly bool _muted;
        private readonly int _maxWidth;
        private readonly int _maxHeight;
        private bool _disposed;

#if UNITY_ANDROID && !UNITY_EDITOR
        private AndroidJavaObject _javaPlayer;
        private Texture2D _uploadTexture;
        private Texture2D _pairedDepthUploadTex;
        private long _lastUploadedPositionMs = -1;
        private bool _firedPrepared;
        private bool _firedEndReached;
        private bool _firedError;
        private bool _awaitingLateDepth;
        private int _gridSampleCountdown;
#else
        private VideoPlayer _unityPlayer;
#endif

        public UniversalVideoPlayerBackend(VideoPlayer fallbackUnityPlayer, bool muted, int maxWidth, int maxHeight)
        {
            _muted = muted;
            // Always route decoded frames through the GPU-mipmapped TargetTexture (Trilinear + 8x Aniso)
            // so minified VR video stays crisp and shimmer-free on Meta Quest.
            DirectBindVideoTexture = false;
            _maxWidth = Mathf.Max(64, maxWidth);
            _maxHeight = Mathf.Max(64, maxHeight);

#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var unityPlayerClass = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = unityPlayerClass.GetStatic<AndroidJavaObject>("currentActivity");
                _javaPlayer = new AndroidJavaObject(
                    "com.quest2dto3d.video.UniversalMedia3VideoPlayer",
                    activity,
                    _muted,
                    _maxWidth,
                    _maxHeight);
                DecoderInfo = "Media3+FFmpeg";
                Debug.Log($"[UniversalVideoBackend] Initialized AndroidX Media3 + FFmpeg decoder (muted={_muted}, max={_maxWidth}x{_maxHeight}).");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[UniversalVideoBackend] Failed to create UniversalMedia3VideoPlayer: {ex}");
                _javaPlayer = null;
            }
#else
            _unityPlayer = fallbackUnityPlayer;
            if (_unityPlayer != null)
            {
                _unityPlayer.renderMode = VideoRenderMode.RenderTexture;
                _unityPlayer.playOnAwake = false;
                _unityPlayer.skipOnDrop = true;
                if (_muted)
                    _unityPlayer.audioOutputMode = VideoAudioOutputMode.None;
                _unityPlayer.prepareCompleted += HandleUnityPrepared;
                _unityPlayer.loopPointReached += HandleUnityEndReached;
                _unityPlayer.errorReceived += HandleUnityError;
            }
#endif
        }

        public void SetPairedDepthEnabled(bool enabled)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!enabled) _awaitingLateDepth = false;
            _javaPlayer?.Call("setPairedDepthEnabled", enabled);
#endif
        }

        public void SetLooping(bool looping)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaPlayer?.Call("setLooping", looping);
#else
            if (_unityPlayer != null)
                _unityPlayer.isLooping = looping;
#endif
        }

        public void SetPlaybackSpeed(float speed)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaPlayer?.Call("setPlaybackSpeed", Mathf.Clamp(speed, 0.25f, 4.0f));
#else
            if (_unityPlayer != null)
                _unityPlayer.playbackSpeed = Mathf.Clamp(speed, 0.25f, 4.0f);
#endif
        }

        public void Prepare(string pathOrUrl)
        {
            PrepareWithHeaders(pathOrUrl, null, null, null);
        }

        public void PrepareWithHeaders(string pathOrUrl, string userAgent, string cookie, string referer)
        {
            IsPrepared = false;
            Width = 0;
            Height = 0;
            FrameCount = 0;
            DurationSeconds = 0.0;
            FrameRate = 30f;

#if UNITY_ANDROID && !UNITY_EDITOR
            _lastUploadedPositionMs = -1;
            _firedPrepared = false;
            _firedEndReached = false;
            _firedError = false;
            _awaitingLateDepth = false;

            if (_javaPlayer == null)
            {
                OnError?.Invoke("Media3 native player unavailable");
                return;
            }

            _javaPlayer.Call("prepareWithHeaders", pathOrUrl, userAgent ?? "", cookie ?? "", referer ?? "");
#else
            if (_unityPlayer == null)
            {
                OnError?.Invoke("Unity VideoPlayer unavailable");
                return;
            }

            string formattedUrl = FormatUrlForUnityVideoPlayer(pathOrUrl);
            _unityPlayer.source = VideoSource.Url;
            _unityPlayer.url = formattedUrl;
            _unityPlayer.Prepare();
#endif
        }

        public void Play()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            _firedEndReached = false;
            _javaPlayer?.Call("play");
#else
            _unityPlayer?.Play();
#endif
        }

        public void Pause()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaPlayer?.Call("pause");
#else
            _unityPlayer?.Pause();
#endif
        }

        public void Stop()
        {
            IsPrepared = false;
            DurationSeconds = 0.0;
#if UNITY_ANDROID && !UNITY_EDITOR
            _lastUploadedPositionMs = -1;
            _firedPrepared = false;
            _firedEndReached = false;
            _firedError = false;
            _awaitingLateDepth = false;
            _javaPlayer?.Call("stop");
#else
            _unityPlayer?.Stop();
#endif
        }

        public void SeekToFrame(long frameIndex)
        {
            long clamped = Math.Max(0L, frameIndex);
#if UNITY_ANDROID && !UNITY_EDITOR
            if (_javaPlayer != null)
            {
                float fps = FrameRate > 1f ? FrameRate : 30f;
                long targetMs = (long)Math.Round((clamped / (double)fps) * 1000.0);
                _lastUploadedPositionMs = -1;
                _firedEndReached = false;
                _javaPlayer.Call("seekToMs", targetMs);
            }
#else
            if (_unityPlayer != null)
                _unityPlayer.frame = clamped;
#endif
        }

        public void SeekToSeconds(double seconds)
        {
            double clamped = Math.Max(0.0, seconds);
            if (DurationSeconds > 0.0)
                clamped = Math.Min(clamped, DurationSeconds);
#if UNITY_ANDROID && !UNITY_EDITOR
            if (_javaPlayer != null)
            {
                long targetMs = (long)Math.Round(clamped * 1000.0);
                _lastUploadedPositionMs = -1;
                _firedEndReached = false;
                _javaPlayer.Call("seekToMs", targetMs);
            }
#else
            if (_unityPlayer != null)
                _unityPlayer.time = clamped;
#endif
        }

        /// <summary>
        /// Must be called once per Unity Update() frame.
        /// Pumps Media3 state events and uploads the latest decoded RGBA frame into TargetTexture.
        /// Returns true if a new video frame was uploaded this tick.
        /// </summary>
        public bool Tick()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (_disposed || _javaPlayer == null)
                return false;

            // 1. Check for error
            if (!_firedError && _javaPlayer.Call<bool>("hasError"))
            {
                _firedError = true;
                string err = _javaPlayer.Call<string>("getLastError");
                OnError?.Invoke(err);
                return false;
            }

            // 2. Check for prepared transition
            if (!_firedPrepared && _javaPlayer.Call<bool>("isPrepared"))
            {
                int vw = _javaPlayer.Call<int>("getVideoWidth");
                int vh = _javaPlayer.Call<int>("getVideoHeight");
                if (vw > 0 && vh > 0)
                {
                    _firedPrepared = true;
                    IsPrepared = true;
                    Width = vw;
                    Height = vh;
                    float fps = _javaPlayer.Call<float>("getFrameRate");
                    FrameRate = (fps > 1f && fps < 241f) ? fps : 30f;
                    long durMs = _javaPlayer.Call<long>("getDurationMs");
                    FrameCount = durMs > 0 ? (long)Math.Round((durMs / 1000.0) * FrameRate) : 0;
                    DurationSeconds = durMs > 0 ? (durMs / 1000.0) : (FrameCount > 0 ? FrameCount / (double)FrameRate : 0.0);
                    DecoderInfo = _javaPlayer.Call<string>("getDecoderInfo") ?? "Media3";
                    OnPrepared?.Invoke();
                }
            }

            // 3. Check for end-of-stream transition
            if (_firedPrepared && !_firedEndReached && _javaPlayer.Call<bool>("hasReachedEnd"))
            {
                _firedEndReached = true;
                OnEndReached?.Invoke();
            }

            // 4. Upload latest decoded RGBA8888 frame + atomic zero-lag paired LiteRT depth buffer (zero-copy via JNI!)
            HasPairedDepthThisTick = false;
            HasPairedDepthGridThisTick = false;
            bool uploaded = false;
            using (AndroidJavaObject bufObj = _javaPlayer.Call<AndroidJavaObject>("lockLatestFrame"))
            {
                if (bufObj != null)
                {
                    try
                    {
                        int bw = _javaPlayer.Call<int>("getLockedBufferWidth");
                        int bh = _javaPlayer.Call<int>("getLockedBufferHeight");
                        long framePosMs = _javaPlayer.Call<long>("getLockedFramePositionMs");
                        IntPtr rawPtr;
                        unsafe
                        {
                            rawPtr = (IntPtr)AndroidJNI.GetDirectBufferAddress(bufObj.GetRawObject());
                        }

                        if (bw > 0 && bh > 0 && rawPtr != IntPtr.Zero)
                        {
                            EnsureUploadTexture(bw, bh);
                            _uploadTexture.LoadRawTextureData(rawPtr, bw * bh * 4);
                            _uploadTexture.Apply(updateMipmaps: false, makeNoLongerReadable: false);

                            // Skip redundant full-res Graphics.Blit when DirectBindVideoTexture is active
                            // (eliminates a 1280x720 Vulkan render pass + layout barrier every video frame!)
                            if (!DirectBindVideoTexture && _targetTexture != null)
                            {
                                Graphics.Blit(_uploadTexture, _targetTexture);
                            }
                            if (framePosMs >= 0)
                                _lastUploadedPositionMs = framePosMs;
                            uploaded = true;

                            // Atomic frame-locked paired depth map computed on native LiteRT GPU thread for this exact video frame!
                            using (AndroidJavaObject depthBufObj = _javaPlayer.Call<AndroidJavaObject>("getLockedDepthBuffer"))
                            {
                                if (depthBufObj != null)
                                {
                                    int dw = _javaPlayer.Call<int>("getLockedDepthWidth");
                                    int dh = _javaPlayer.Call<int>("getLockedDepthHeight");
                                    IntPtr depthPtr;
                                    unsafe
                                    {
                                        depthPtr = (IntPtr)AndroidJNI.GetDirectBufferAddress(depthBufObj.GetRawObject());
                                    }

                                    if (dw > 0 && dh > 0 && depthPtr != IntPtr.Zero)
                                    {
                                        EnsurePairedDepthTargets(dw, dh);
                                        _pairedDepthUploadTex.LoadRawTextureData(depthPtr, dw * dh * 4);
                                        _pairedDepthUploadTex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
                                        HasPairedDepthThisTick = true;
                                        _awaitingLateDepth = false;

                                        if (++_gridSampleCountdown >= 5)
                                        {
                                            _gridSampleCountdown = 0;
                                            HasPairedDepthGridThisTick = DynamicConvergenceAnalyzer.SampleRFloatBottomUpToGrid16x9(depthPtr, dw, dh, _pairedDepthGrid);
                                        }
                                    }
                                }
                            }

                            if (!HasPairedDepthThisTick)
                                _awaitingLateDepth = true;
                        }
                    }
                    finally
                    {
                        _javaPlayer.Call("unlockLatestFrame");
                    }
                }
            }

            // 5. Fallback async depth poll ONLY when the latest published RGB frame arrived without paired depth
            // (prevents out-of-phase mid-frame stereo snaps when atomic paired depth already arrived!).
            if (!HasPairedDepthThisTick && _awaitingLateDepth)
            {
                using (AndroidJavaObject asyncDepthObj = _javaPlayer.Call<AndroidJavaObject>("lockAsyncPairedDepth"))
                {
                    if (asyncDepthObj != null)
                    {
                        try
                        {
                            int dw = _javaPlayer.Call<int>("getAsyncDepthWidth");
                            int dh = _javaPlayer.Call<int>("getAsyncDepthHeight");
                            IntPtr depthPtr;
                            unsafe
                            {
                                depthPtr = (IntPtr)AndroidJNI.GetDirectBufferAddress(asyncDepthObj.GetRawObject());
                            }

                            if (dw > 0 && dh > 0 && depthPtr != IntPtr.Zero)
                            {
                                EnsurePairedDepthTargets(dw, dh);
                                _pairedDepthUploadTex.LoadRawTextureData(depthPtr, dw * dh * 4);
                                _pairedDepthUploadTex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
                                HasPairedDepthThisTick = true;
                                _awaitingLateDepth = false;

                                if (++_gridSampleCountdown >= 5)
                                {
                                    _gridSampleCountdown = 0;
                                    HasPairedDepthGridThisTick = DynamicConvergenceAnalyzer.SampleRFloatBottomUpToGrid16x9(depthPtr, dw, dh, _pairedDepthGrid);
                                }
                            }
                        }
                        finally
                        {
                            _javaPlayer.Call("unlockAsyncPairedDepth");
                        }
                    }
                }
            }
            return uploaded;
#else
            return false;
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void EnsureUploadTexture(int width, int height)
        {
            if (_uploadTexture != null && _uploadTexture.width == width && _uploadTexture.height == height)
                return;

            if (_uploadTexture != null)
            {
                UnityEngine.Object.Destroy(_uploadTexture);
            }

            // linear: false -> sRGB texture so Unity Linear-space VR rendering decodes video gamma accurately
            _uploadTexture = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = $"Media3UploadTex_{width}x{height}"
            };
        }

        private void EnsurePairedDepthTargets(int width, int height)
        {
            if (_pairedDepthUploadTex != null && _pairedDepthRT != null &&
                _pairedDepthUploadTex.width == width && _pairedDepthUploadTex.height == height)
                return;

            if (_pairedDepthUploadTex != null)
                UnityEngine.Object.Destroy(_pairedDepthUploadTex);
            if (_pairedDepthRT != null)
            {
                _pairedDepthRT.Release();
                UnityEngine.Object.Destroy(_pairedDepthRT);
            }

            _pairedDepthUploadTex = new Texture2D(width, height, TextureFormat.RFloat, mipChain: false, linear: true)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = $"Media3PairedDepthTex_{width}x{height}"
            };

            _pairedDepthRT = new RenderTexture(width, height, 0, RenderTextureFormat.RHalf)
            {
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = $"Media3PairedDepthRT_{width}x{height}"
            };
            _pairedDepthRT.Create();
        }
#else
        private static string FormatUrlForUnityVideoPlayer(string pathOrUrl)
        {
            if (string.IsNullOrWhiteSpace(pathOrUrl))
                return pathOrUrl;

            if (pathOrUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                pathOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                pathOrUrl.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase) ||
                pathOrUrl.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                return pathOrUrl;
            }

            try
            {
                // Properly percent-encodes spaces, parentheses, commas, etc.
                return new Uri(Path.GetFullPath(pathOrUrl)).AbsoluteUri;
            }
            catch
            {
                return "file://" + pathOrUrl;
            }
        }

        private void HandleUnityPrepared(VideoPlayer vp)
        {
            IsPrepared = true;
            Width = Mathf.Max(64, (int)vp.width);
            Height = Mathf.Max(64, (int)vp.height);
            FrameRate = (vp.frameRate > 1f && vp.frameRate < 241f) ? vp.frameRate : 30f;
            FrameCount = (long)vp.frameCount;
            DurationSeconds = vp.length > 0.0 ? vp.length : (FrameCount > 0 ? FrameCount / (double)FrameRate : 0.0);
            DecoderInfo = "UnityVideo";
            OnPrepared?.Invoke();
        }

        private void HandleUnityEndReached(VideoPlayer vp)
        {
            OnEndReached?.Invoke();
        }

        private void HandleUnityError(VideoPlayer vp, string message)
        {
            OnError?.Invoke(message);
        }
#endif

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

#if UNITY_ANDROID && !UNITY_EDITOR
            if (_javaPlayer != null)
            {
                try { _javaPlayer.Call("release"); } catch { }
                _javaPlayer.Dispose();
                _javaPlayer = null;
            }
            if (_uploadTexture != null)
            {
                UnityEngine.Object.Destroy(_uploadTexture);
                _uploadTexture = null;
            }
            if (_pairedDepthUploadTex != null)
            {
                UnityEngine.Object.Destroy(_pairedDepthUploadTex);
                _pairedDepthUploadTex = null;
            }
#else
            if (_unityPlayer != null)
            {
                _unityPlayer.prepareCompleted -= HandleUnityPrepared;
                _unityPlayer.loopPointReached -= HandleUnityEndReached;
                _unityPlayer.errorReceived -= HandleUnityError;
                _unityPlayer.Stop();
                _unityPlayer.targetTexture = null;
            }
#endif
            if (_pairedDepthRT != null)
            {
                _pairedDepthRT.Release();
                UnityEngine.Object.Destroy(_pairedDepthRT);
                _pairedDepthRT = null;
            }
        }
    }
}
