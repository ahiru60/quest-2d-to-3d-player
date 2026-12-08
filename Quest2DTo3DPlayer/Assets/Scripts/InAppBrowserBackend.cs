using System;
using System.Collections.Generic;
using UnityEngine;

namespace Quest2DTo3D
{
    /// <summary>
    /// Cross-platform in-app web browser display backend that feeds live rendered frames
    /// directly into the 2D-to-3D video player's RenderTexture pipeline:
    /// - On Meta Quest / Android: wraps com.quest2dto3d.browser.QuestInAppBrowser
    ///   (hardware-accelerated VirtualDisplay + Presentation + Chromium WebView) with zero-copy
    ///   direct ByteBuffer upload via AndroidJNI.GetDirectBufferAddress (100% Vulkan compatible).
    /// - In Unity Editor / Desktop: provides an interactive simulated browser preview rendered
    ///   into TargetTexture so navigation, scrolling, ray clicks, keyboard input, and live 2D-to-3D
    ///   stereo depth conversion can be tested directly in Play Mode.
    /// </summary>
    public sealed class InAppBrowserBackend : IDisposable
    {
        public RenderTexture TargetTexture { get; set; }
        /// <summary>
        /// When true (e.g. OpenXR Composition Layer active), binds the uploaded Texture2D directly
        /// instead of blitting into TargetTexture every frame, eliminating a full-res Vulkan render pass + mipgen.
        /// </summary>
        public bool DirectBindVideoTexture { get; set; }

        public int Width { get; }
        public int Height { get; }
        public bool IsReady { get; private set; }
        public bool IsPaused { get; private set; }
        public bool IsLoading { get; private set; }
        public int LoadProgress { get; private set; } = 100;
        public bool CanGoBack { get; private set; }
        public bool CanGoForward { get; private set; }
        public bool IsFullscreenVideo { get; private set; }
        public bool IsDesktopMode { get; private set; } = true;
        public bool IsTextInputFocused { get; private set; }
        public string CurrentUrl { get; private set; } = "https://m.youtube.com";
        public string PageTitle { get; private set; } = "YouTube";
        public string LastError { get; private set; } = "";

        // Fullscreen HTML5 <video> telemetry for lookahead depth caching
        public long VideoPositionMs { get; private set; }
        public long VideoDurationMs { get; private set; }
        public long VideoBufferedEndMs { get; private set; }
        public bool IsVideoPaused { get; private set; } = true;
        public bool IsVideoLive { get; private set; }
        public float VideoPlaybackRate { get; private set; } = 1f;
        public int ActiveVideoWidth { get; private set; }
        public int ActiveVideoHeight { get; private set; }
        public bool IsTwinLookaheadActive { get; private set; }
        public bool HasTwinLookaheadFailed { get; private set; }
        public string TwinLastError { get; private set; } = "";
        public long TwinAvailAheadMs { get; private set; }
        public int TwinResetVersion { get; private set; }
        public bool HasPairedDepthThisTick { get; private set; }
        public bool HasPairedDepthGridThisTick { get; private set; }
        public float[] PairedDepthGrid16x9 => _pairedDepthGrid;
        public bool IsHardwarePairedDepthActive { get; private set; }
        public Texture DisplayTexture
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (DirectBindVideoTexture && _uploadTexture != null)
                    return _uploadTexture;
#endif
                if (TargetTexture != null)
                    return TargetTexture;
#if UNITY_ANDROID && !UNITY_EDITOR
                return _uploadTexture;
#else
                return null;
#endif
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

        public string BackendLabel =>
#if UNITY_ANDROID && !UNITY_EDITOR
            "Quest WebView";
#else
            "Editor WebSim";
#endif

        private bool _disposed;
        private float _statePollTimer;
        private RenderTexture _pairedDepthRT;
        private readonly float[] _pairedDepthGrid = new float[16 * 9];

#if UNITY_ANDROID && !UNITY_EDITOR
        private AndroidJavaObject _javaBrowser;
        private Texture2D _uploadTexture;
        private Texture2D _twinUploadTexture;
        private Texture2D _pairedDepthUploadTex;
        private bool _awaitingLateDepth;
        private int _gridSampleCountdown;
#else
        private Texture2D _editorPreviewTex;
        private Color32[] _editorPixels;
        private readonly List<string> _history = new List<string>();
        private int _historyIndex = -1;
        private float _editorScrollY;
        private float _editorAnimTime;
        private bool _editorVideoPlaying = true;
        private float _editorPlaybackRate = 1.0f;
        private float _editorTwinTime;
        private float _editorTwinEmitTimer;
        private Vector2 _editorCursorUv = new Vector2(0.5f, 0.5f);
        private float _editorClickFlash;
        private float _editorFrameTimer;
        private string _editorTypedText = "";
        private const int SimW = 320;
        private const int SimH = 180;
#endif

        public InAppBrowserBackend(int width = 1280, int height = 720, string initialUrl = "https://m.youtube.com")
        {
            Width = Mathf.Clamp((width / 2) * 2, 320, 1920);
            Height = Mathf.Clamp((height / 2) * 2, 180, 1080);
            CurrentUrl = NormalizeUrl(initialUrl);

#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var unityPlayerClass = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = unityPlayerClass.GetStatic<AndroidJavaObject>("currentActivity");
                _javaBrowser = new AndroidJavaObject(
                    "com.quest2dto3d.browser.QuestInAppBrowser",
                    activity,
                    Width,
                    Height,
                    CurrentUrl);
                Debug.Log($"[InAppBrowserBackend] Initialized native QuestInAppBrowser ({Width}x{Height}) -> {CurrentUrl}");
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Debug.LogError($"[InAppBrowserBackend] Failed to initialize QuestInAppBrowser: {ex}");
                _javaBrowser = null;
            }
#else
            _history.Add(CurrentUrl);
            _historyIndex = 0;
            PageTitle = ExtractHostLabel(CurrentUrl);
            IsReady = true;
            _editorPreviewTex = new Texture2D(SimW, SimH, TextureFormat.RGBA32, mipChain: false, linear: false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = "EditorBrowserPreviewTex"
            };
            _editorPixels = new Color32[SimW * SimH];
            Debug.Log($"[InAppBrowserBackend] Initialized Editor Browser Simulator ({Width}x{Height}) -> {CurrentUrl}");
#endif
        }

        public void Navigate(string urlOrQuery)
        {
            if (_disposed || string.IsNullOrWhiteSpace(urlOrQuery))
                return;

            string normalized = NormalizeUrl(urlOrQuery);
            CurrentUrl = normalized;

#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("loadUrl", normalized);
#else
            if (_historyIndex < _history.Count - 1)
                _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
            _history.Add(normalized);
            _historyIndex = _history.Count - 1;
            CanGoBack = _historyIndex > 0;
            CanGoForward = false;
            _editorScrollY = 0f;
            IsFullscreenVideo = false;
            PageTitle = ExtractHostLabel(normalized);
#endif
        }

        public void GoBack()
        {
            if (_disposed) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("goBack");
#else
            if (IsFullscreenVideo)
            {
                IsFullscreenVideo = false;
                return;
            }
            if (_historyIndex > 0)
            {
                _historyIndex--;
                CurrentUrl = _history[_historyIndex];
                PageTitle = ExtractHostLabel(CurrentUrl);
                CanGoBack = _historyIndex > 0;
                CanGoForward = _historyIndex < _history.Count - 1;
                _editorScrollY = 0f;
            }
#endif
        }

        public void GoForward()
        {
            if (_disposed) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("goForward");
#else
            if (_historyIndex < _history.Count - 1)
            {
                _historyIndex++;
                CurrentUrl = _history[_historyIndex];
                PageTitle = ExtractHostLabel(CurrentUrl);
                CanGoBack = _historyIndex > 0;
                CanGoForward = _historyIndex < _history.Count - 1;
                _editorScrollY = 0f;
            }
#endif
        }

        public void Reload()
        {
            if (_disposed) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("reload");
#else
            _editorClickFlash = 0.6f;
#endif
        }

        public void SetPairedDepthEnabled(bool enabled)
        {
            if (_disposed) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!enabled) _awaitingLateDepth = false;
            _javaBrowser?.Call("setPairedDepthEnabled", enabled);
#endif
        }

        public void SetPaused(bool paused)
        {
            if (_disposed) return;
            IsPaused = paused;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (paused) _awaitingLateDepth = false;
            _javaBrowser?.Call("setPaused", paused);
#endif
        }

        public void SetSpatialStereo(bool enabled, float ll, float lr, float rl, float rr)
        {
            if (_disposed || IsPaused) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("setSpatialStereo", enabled, ll, lr, rl, rr);
#endif
        }

        public void SetDesktopMode(bool desktop)
        {
            if (_disposed) return;
            IsDesktopMode = desktop;
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("setDesktopMode", desktop);
#endif
        }

        public void ToggleVideoPlayPause()
        {
            if (_disposed) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("toggleActiveVideoPlayPause");
#else
            _editorVideoPlaying = !_editorVideoPlaying;
#endif
        }

        public void ToggleFullscreenVideo()
        {
            if (_disposed) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("toggleFullscreenVideo");
#else
            IsFullscreenVideo = !IsFullscreenVideo;
            if (IsFullscreenVideo)
            {
                VideoDurationMs = 120000;
                VideoBufferedEndMs = 120000;
                IsVideoLive = false;
                ActiveVideoWidth = Width;
                ActiveVideoHeight = Height;
                IsVideoPaused = !_editorVideoPlaying;
                VideoPlaybackRate = _editorPlaybackRate;
                VideoPositionMs = (long)Math.Round(Mathf.Repeat(_editorAnimTime, 120f) * 1000.0);
            }
#endif
        }

        public void SetActiveVideoPaused(bool paused)
        {
            if (_disposed) return;
            IsVideoPaused = paused;
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("setActiveVideoPaused", paused);
#else
            _editorVideoPlaying = !paused;
#endif
        }

        public void SeekActiveVideoMs(long positionMs)
        {
            if (_disposed) return;
            long clamped = Math.Max(0L, positionMs);
            VideoPositionMs = clamped;
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("seekActiveVideoMs", clamped);
#else
            _editorAnimTime = clamped / 1000f;
#endif
        }

        public void BeginBurstPreScan(float speed = 2.0f)
        {
            if (_disposed) return;
            float clamped = Mathf.Clamp(speed, 1.25f, 3.0f);
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("beginBurstPreScan", clamped);
#else
            _editorPlaybackRate = clamped;
            _editorVideoPlaying = true;
            IsVideoPaused = false;
            VideoPlaybackRate = clamped;
#endif
        }

        public void EndBurstPreScan(long restorePosMs, bool resumePlay)
        {
            if (_disposed) return;
            long clamped = Math.Max(0L, restorePosMs);
            VideoPositionMs = clamped;
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("endBurstPreScan", clamped, resumePlay);
#else
            _editorPlaybackRate = 1.0f;
            _editorAnimTime = clamped / 1000f;
            _editorVideoPlaying = resumePlay;
            IsVideoPaused = !resumePlay;
            VideoPlaybackRate = 1.0f;
#endif
        }

        public string GetBestPrebakeStreamUrl()
        {
            if (_disposed) return "";
#if UNITY_ANDROID && !UNITY_EDITOR
            return _javaBrowser != null ? (_javaBrowser.Call<string>("getBestPrebakeStreamUrl") ?? "") : "";
#else
            return "";
#endif
        }

        public string GetBestStreamCookie()
        {
            if (_disposed) return "";
#if UNITY_ANDROID && !UNITY_EDITOR
            return _javaBrowser != null ? (_javaBrowser.Call<string>("getBestStreamCookie") ?? "") : "";
#else
            return "";
#endif
        }

        public string GetActiveUserAgent()
        {
            if (_disposed) return "";
#if UNITY_ANDROID && !UNITY_EDITOR
            return _javaBrowser != null ? (_javaBrowser.Call<string>("getActiveUserAgent") ?? "") : "";
#else
            return "";
#endif
        }

        public string GetBestStreamReferer()
        {
            if (_disposed) return "";
#if UNITY_ANDROID && !UNITY_EDITOR
            return _javaBrowser != null ? (_javaBrowser.Call<string>("getBestStreamReferer") ?? "") : "";
#else
            return CurrentUrl;
#endif
        }

        public void StartTwinLookahead()
        {
            if (_disposed) return;
            IsTwinLookaheadActive = true;
            HasTwinLookaheadFailed = false;
            TwinLastError = "";
            TwinAvailAheadMs = 0;
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("startTwinLookahead");
#else
            _editorTwinTime = Mathf.Repeat(_editorAnimTime, 120f);
            _editorTwinEmitTimer = 0f;
            TwinAvailAheadMs = 60000;
#endif
        }

        public void SeekTwinLookaheadToMain()
        {
            if (_disposed) return;
            IsTwinLookaheadActive = true;
            HasTwinLookaheadFailed = false;
            TwinLastError = "";
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("seekTwinLookaheadToMain");
#else
            _editorTwinTime = Mathf.Repeat(_editorAnimTime, 120f);
            _editorTwinEmitTimer = 0f;
#endif
        }

        public void StopTwinLookahead()
        {
            IsTwinLookaheadActive = false;
            if (_disposed) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("stopTwinLookahead");
#endif
        }

        /// <summary>
        /// Zero-copy pulls the latest future lookahead frame decoded by the in-browser MSE Twin <video>
        /// and blits it into destinationRT (_prebakeRT). Returns true if a new future frame was uploaded.
        /// </summary>
        public bool TryConsumeLookaheadFrame(RenderTexture destinationRT, out long timestampMs)
        {
            timestampMs = -1;
            if (_disposed || !IsTwinLookaheadActive || destinationRT == null)
                return false;

#if UNITY_ANDROID && !UNITY_EDITOR
            if (_javaBrowser == null)
                return false;

            using (AndroidJavaObject bufObj = _javaBrowser.Call<AndroidJavaObject>("lockLatestLookaheadFrame"))
            {
                if (bufObj == null)
                    return false;

                try
                {
                    int tw = _javaBrowser.Call<int>("getTwinWidth");
                    int th = _javaBrowser.Call<int>("getTwinHeight");
                    long ts = _javaBrowser.Call<long>("getLockedLookaheadTimestampMs");
                    IntPtr rawPtr;
                    unsafe
                    {
                        rawPtr = (IntPtr)AndroidJNI.GetDirectBufferAddress(bufObj.GetRawObject());
                    }

                    if (tw > 0 && th > 0 && rawPtr != IntPtr.Zero)
                    {
                        EnsureTwinUploadTexture(tw, th);
                        _twinUploadTexture.LoadRawTextureData(rawPtr, tw * th * 4);
                        _twinUploadTexture.Apply(updateMipmaps: false, makeNoLongerReadable: false);
                        Graphics.Blit(_twinUploadTexture, destinationRT);
                        timestampMs = ts;
                        return true;
                    }
                }
                finally
                {
                    _javaBrowser.Call("unlockLatestLookaheadFrame");
                }
            }
            return false;
#else
            float mainSec = Mathf.Repeat(_editorAnimTime, 120f);
            if (_editorTwinTime < mainSec)
                _editorTwinTime = mainSec;
            float ahead = _editorTwinTime - mainSec;
            float rate = ahead < 4f ? 2.5f : (ahead < 12f ? 2.0f : (ahead < 28f ? 1.65f : 1.35f));
            if (ahead < 55f)
                _editorTwinTime = Mathf.Min(119.8f, _editorTwinTime + Time.unscaledDeltaTime * rate);

            _editorTwinEmitTimer += Time.unscaledDeltaTime;
            if (_editorTwinEmitTimer >= 0.08f && _editorPreviewTex != null)
            {
                _editorTwinEmitTimer = 0f;
                Graphics.Blit(_editorPreviewTex, destinationRT);
                timestampMs = (long)Math.Round(_editorTwinTime * 1000.0);
                return true;
            }
            return false;
#endif
        }

        public void SendPointerDown(Vector2 uv)
        {
            if (_disposed) return;
            uv.x = Mathf.Clamp01(uv.x);
            uv.y = Mathf.Clamp01(uv.y);
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("sendTouchEvent", 0, uv.x, uv.y);
#else
            _editorCursorUv = uv;
            _editorClickFlash = 1.0f;
            // Clicking central video area toggles play/pause in Editor simulator
            if (uv.x > 0.12f && uv.x < 0.88f && uv.y > 0.22f && uv.y < 0.84f)
                _editorVideoPlaying = !_editorVideoPlaying;
#endif
        }

        public void SendPointerMove(Vector2 uv)
        {
            if (_disposed) return;
            uv.x = Mathf.Clamp01(uv.x);
            uv.y = Mathf.Clamp01(uv.y);
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("sendTouchEvent", 2, uv.x, uv.y);
#else
            _editorCursorUv = uv;
#endif
        }

        public void SendPointerUp(Vector2 uv)
        {
            if (_disposed) return;
            uv.x = Mathf.Clamp01(uv.x);
            uv.y = Mathf.Clamp01(uv.y);
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("sendTouchEvent", 1, uv.x, uv.y);
#else
            _editorCursorUv = uv;
#endif
        }

        public void SendPointerCancel(Vector2 uv)
        {
            if (_disposed) return;
            uv.x = Mathf.Clamp01(uv.x);
            uv.y = Mathf.Clamp01(uv.y);
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("sendTouchEvent", 3, uv.x, uv.y);
#endif
        }

        public void SendScroll(Vector2 uv, float deltaX, float deltaY)
        {
            if (_disposed) return;
            uv.x = Mathf.Clamp01(uv.x);
            uv.y = Mathf.Clamp01(uv.y);
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("sendScroll", uv.x, uv.y, deltaX, deltaY);
#else
            _editorCursorUv = uv;
            _editorScrollY = Mathf.Clamp(_editorScrollY - deltaY * 0.25f, 0f, 3f);
#endif
        }

        public void SendTextInput(string text)
        {
            if (_disposed || string.IsNullOrEmpty(text)) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("injectText", text);
#else
            _editorTypedText += text;
#endif
        }

        public void SendBackspace()
        {
            if (_disposed) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("sendBackspace");
#else
            if (_editorTypedText.Length > 0)
                _editorTypedText = _editorTypedText.Substring(0, _editorTypedText.Length - 1);
#endif
        }

        public void SendEnter()
        {
            if (_disposed) return;
            IsTextInputFocused = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("sendEnterKey");
#else
            if (!string.IsNullOrWhiteSpace(_editorTypedText))
            {
                Navigate(_editorTypedText);
                _editorTypedText = "";
            }
#endif
        }

        public void ClearTextInputFocus()
        {
            IsTextInputFocused = false;
            if (_disposed) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            _javaBrowser?.Call("clearTextInputFocus");
#endif
        }

        /// <summary>
        /// Must be called once per Unity Update() while Browser Mode is active.
        /// Polls metadata and uploads the latest browser frame into TargetTexture.
        /// Returns true if a fresh browser frame was uploaded into TargetTexture.
        /// </summary>
        public bool Tick()
        {
            if (_disposed || IsPaused)
                return false;

#if UNITY_ANDROID && !UNITY_EDITOR
            if (_javaBrowser == null)
                return false;

            // Poll general metadata (including fullscreen video position) at ~4 Hz so JNI overhead stays negligible
            // (frame-locked VideoPositionMs is also updated on every uploaded video frame below).
            _statePollTimer += Time.unscaledDeltaTime;
            if (_statePollTimer >= 0.25f)
            {
                _statePollTimer = 0f;
                IsReady = _javaBrowser.Call<bool>("isReady");
                IsHardwarePairedDepthActive = _javaBrowser.Call<bool>("isPairedDepthSupported");
                IsLoading = _javaBrowser.Call<bool>("isLoading");
                LoadProgress = _javaBrowser.Call<int>("getLoadProgress");
                CanGoBack = _javaBrowser.Call<bool>("canGoBack");
                CanGoForward = _javaBrowser.Call<bool>("canGoForward");
                IsFullscreenVideo = _javaBrowser.Call<bool>("isFullscreenVideo");
                IsDesktopMode = _javaBrowser.Call<bool>("isDesktopMode");
                IsTextInputFocused = _javaBrowser.Call<bool>("isTextInputFocused");
                string url = _javaBrowser.Call<string>("getCurrentUrl");
                if (!string.IsNullOrEmpty(url)) CurrentUrl = url;
                string title = _javaBrowser.Call<string>("getPageTitle");
                if (!string.IsNullOrEmpty(title)) PageTitle = title;
                string err = _javaBrowser.Call<string>("getLastError");
                if (!string.IsNullOrEmpty(err)) LastError = err;

                if (IsFullscreenVideo)
                {
                    VideoPositionMs = _javaBrowser.Call<long>("getEstimatedVideoPositionMs");
                    VideoDurationMs = _javaBrowser.Call<long>("getVideoDurationMs");
                    VideoBufferedEndMs = _javaBrowser.Call<long>("getVideoBufferedEndMs");
                    IsVideoPaused = _javaBrowser.Call<bool>("isVideoPaused");
                    IsVideoLive = _javaBrowser.Call<bool>("isVideoLive");
                    VideoPlaybackRate = _javaBrowser.Call<float>("getVideoPlaybackRate");
                    ActiveVideoWidth = _javaBrowser.Call<int>("getActiveVideoWidth");
                    ActiveVideoHeight = _javaBrowser.Call<int>("getActiveVideoHeight");
                    IsTwinLookaheadActive = _javaBrowser.Call<bool>("isTwinLookaheadActive");
                    HasTwinLookaheadFailed = _javaBrowser.Call<bool>("hasTwinLookaheadFailed");
                    TwinLastError = _javaBrowser.Call<string>("getTwinLastError") ?? "";
                    TwinAvailAheadMs = _javaBrowser.Call<long>("getTwinAvailAheadMs");
                    TwinResetVersion = _javaBrowser.Call<int>("getTwinResetVersion");
                }
            }

            HasPairedDepthThisTick = false;
            HasPairedDepthGridThisTick = false;
            bool uploaded = false;
            using (AndroidJavaObject bufObj = _javaBrowser.Call<AndroidJavaObject>("lockLatestFrame"))
            {
                if (bufObj != null)
                {
                    try
                    {
                        long frameVideoPosMs = _javaBrowser.Call<long>("getLockedFrameVideoPosMs");
                        IntPtr rawPtr;
                        unsafe
                        {
                            rawPtr = (IntPtr)AndroidJNI.GetDirectBufferAddress(bufObj.GetRawObject());
                        }

                        if (rawPtr != IntPtr.Zero)
                        {
                            EnsureUploadTexture(Width, Height);
                            _uploadTexture.LoadRawTextureData(rawPtr, Width * Height * 4);
                            _uploadTexture.Apply(updateMipmaps: false, makeNoLongerReadable: false);

                            // Skip redundant full-res Graphics.Blit when DirectBindVideoTexture is active
                            // (OpenXR Composition Layer handles hardware swapchain mipmaps & SuperSampling directly!)
                            if (!DirectBindVideoTexture && TargetTexture != null)
                            {
                                Graphics.Blit(_uploadTexture, TargetTexture);
                            }
                            if (IsFullscreenVideo && frameVideoPosMs >= 0)
                            {
                                VideoPositionMs = frameVideoPosMs;
                            }
                            uploaded = true;

                            // Atomic frame-locked paired depth map computed on native LiteRT GPU thread for this exact browser frame!
                            using (AndroidJavaObject depthBufObj = _javaBrowser.Call<AndroidJavaObject>("getLockedDepthBuffer"))
                            {
                                if (depthBufObj != null)
                                {
                                    int dw = _javaBrowser.Call<int>("getLockedDepthWidth");
                                    int dh = _javaBrowser.Call<int>("getLockedDepthHeight");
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
                                        IsHardwarePairedDepthActive = true;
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
                        _javaBrowser.Call("unlockLatestFrame");
                    }
                }
            }

            // Fallback async depth poll ONLY when the latest published RGB frame arrived without paired depth
            // (eliminates out-of-phase mid-frame stereo snaps when atomic paired depth already arrived!).
            if (!HasPairedDepthThisTick && _awaitingLateDepth)
            {
                using (AndroidJavaObject asyncDepthObj = _javaBrowser.Call<AndroidJavaObject>("lockAsyncPairedDepth"))
                {
                    if (asyncDepthObj != null)
                    {
                        try
                        {
                            int dw = _javaBrowser.Call<int>("getAsyncDepthWidth");
                            int dh = _javaBrowser.Call<int>("getAsyncDepthHeight");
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
                                IsHardwarePairedDepthActive = true;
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
                            _javaBrowser.Call("unlockAsyncPairedDepth");
                        }
                    }
                }
            }
            return uploaded;
#else
            // Editor simulator: render animated 30 FPS browser preview into TargetTexture
            _editorFrameTimer += Time.unscaledDeltaTime;
            if (_editorFrameTimer < 0.033f)
                return false;
            float dt = _editorFrameTimer;
            _editorFrameTimer = 0f;

            if (_editorVideoPlaying)
                _editorAnimTime += dt * _editorPlaybackRate;
            if (IsFullscreenVideo)
            {
                VideoDurationMs = 120000;
                VideoBufferedEndMs = 120000;
                IsVideoLive = false;
                IsVideoPaused = !_editorVideoPlaying;
                VideoPlaybackRate = _editorPlaybackRate;
                VideoPositionMs = (long)Math.Round(Mathf.Repeat(_editorAnimTime, 120f) * 1000.0);
            }
            if (_editorClickFlash > 0f)
                _editorClickFlash = Mathf.Max(0f, _editorClickFlash - dt * 3f);

            RenderEditorPreview();
            if (TargetTexture != null && _editorPreviewTex != null)
            {
                Graphics.Blit(_editorPreviewTex, TargetTexture);
                return true;
            }
            return false;
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void EnsureUploadTexture(int width, int height)
        {
            if (_uploadTexture != null && _uploadTexture.width == width && _uploadTexture.height == height)
                return;

            if (_uploadTexture != null)
                UnityEngine.Object.Destroy(_uploadTexture);

            // linear: false -> sRGB texture so Linear-space Quest VR matches browser colors accurately
            _uploadTexture = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = $"BrowserUploadTex_{width}x{height}"
            };
        }

        private void EnsureTwinUploadTexture(int width, int height)
        {
            if (_twinUploadTexture != null && _twinUploadTexture.width == width && _twinUploadTexture.height == height)
                return;

            if (_twinUploadTexture != null)
                UnityEngine.Object.Destroy(_twinUploadTexture);

            _twinUploadTexture = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = $"BrowserTwinUploadTex_{width}x{height}"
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
                name = $"BrowserPairedDepthTex_{width}x{height}"
            };

            _pairedDepthRT = new RenderTexture(width, height, 0, RenderTextureFormat.RHalf)
            {
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = $"BrowserPairedDepthRT_{width}x{height}"
            };
            _pairedDepthRT.Create();
        }
#else
        private void RenderEditorPreview()
        {
            if (_editorPreviewTex == null || _editorPixels == null)
                return;

            // Hash current URL into an accent hue so navigation visibly changes page theme
            int hash = Math.Abs(CurrentUrl.GetHashCode());
            float hue = (hash % 360) / 360f;
            Color accent = Color.HSVToRGB(hue, 0.72f, 0.90f);

            float t = _editorAnimTime;
            float cx = 0.5f + Mathf.Sin(t * 0.9f) * 0.16f;
            float cy = 0.52f + Mathf.Cos(t * 1.2f) * 0.08f;

            for (int y = 0; y < SimH; y++)
            {
                float v = y / (float)(SimH - 1); // 0 = bottom, 1 = top
                int rowOffset = y * SimW;
                for (int x = 0; x < SimW; x++)
                {
                    float u = x / (float)(SimW - 1);
                    Color col;

                    if (!IsFullscreenVideo && v > 0.88f)
                    {
                        // Simulated top webpage header bar
                        col = new Color(0.08f, 0.10f, 0.15f, 1f);
                        if (u > 0.18f && u < 0.82f && v > 0.905f && v < 0.965f)
                            col = new Color(0.14f, 0.17f, 0.24f, 1f);
                    }
                    else if (IsFullscreenVideo || (u > 0.10f && u < 0.90f && v > 0.20f && v < 0.84f))
                    {
                        // Simulated embedded HTML5 video player with rich 3D depth cues (foreground orb + receding corridor)
                        float vu = IsFullscreenVideo ? u : Mathf.InverseLerp(0.10f, 0.90f, u);
                        float vv = IsFullscreenVideo ? v : Mathf.InverseLerp(0.20f, 0.84f, v);

                        float grid = Mathf.Sin((vu - 0.5f) * 28f + t * 1.5f) * Mathf.Sin((vv - 0.5f) * 18f);
                        float radial = Vector2.Distance(new Vector2(vu, vv), new Vector2(0.5f, 0.5f));
                        col = Color.Lerp(new Color(0.06f, 0.09f, 0.16f, 1f), accent * 0.45f, Mathf.Clamp01(0.65f - radial));
                        if (grid > 0.85f) col += new Color(0.12f, 0.16f, 0.24f, 0f);

                        // Foreground moving sphere (gives AI depth estimator strong near-vs-far parallax!)
                        float dOrb = Vector2.Distance(new Vector2((vu - cx) * 1.77f, vv - cy), Vector2.zero);
                        if (dOrb < 0.22f)
                        {
                            float shade = Mathf.Clamp01(1f - dOrb / 0.22f);
                            col = Color.Lerp(accent * 0.4f, Color.white, shade * 0.85f);
                        }

                        // Video scrub bar at bottom of video frame
                        if (vv < 0.055f)
                        {
                            float progress = Mathf.Repeat(t * 0.06f, 1f);
                            col = vu < progress ? accent : new Color(0.2f, 0.22f, 0.28f, 1f);
                        }
                    }
                    else
                    {
                        // Page background & recommendation cards below video
                        float scrolledV = v - _editorScrollY * 0.15f;
                        col = new Color(0.05f, 0.06f, 0.09f, 1f);
                        if (scrolledV > 0.03f && scrolledV < 0.16f)
                        {
                            float card = Mathf.Repeat(u * 4f, 1f);
                            if (card > 0.08f && card < 0.92f)
                                col = new Color(0.12f, 0.15f, 0.22f, 1f);
                        }
                    }

                    // Draw interactive VR pointer cursor dot
                    float dCur = Vector2.Distance(new Vector2((u - _editorCursorUv.x) * 1.77f, v - _editorCursorUv.y), Vector2.zero);
                    if (dCur < 0.025f)
                    {
                        col = Color.Lerp(Color.white, new Color(1f, 0.8f, 0.2f, 1f), _editorClickFlash);
                    }

                    _editorPixels[rowOffset + x] = (Color32)col;
                }
            }

            _editorPreviewTex.SetPixels32(_editorPixels);
            _editorPreviewTex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
        }

        private static string ExtractHostLabel(string url)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out Uri uri) && !string.IsNullOrEmpty(uri.Host))
                return uri.Host.Replace("www.", "");
            return "Web Browser";
        }
#endif

        public static string NormalizeUrl(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "https://m.youtube.com";

            string trimmed = raw.Trim();
            string resolved;
            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                resolved = "https://" + trimmed.Substring(7);
            }
            else if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                     trimmed.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
            {
                resolved = trimmed;
            }
            else if (!trimmed.Contains(" ") && (trimmed.Contains(".") || trimmed.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)))
            {
                resolved = "https://" + trimmed;
            }
            else
            {
                return "https://www.google.com/search?q=" + Uri.EscapeDataString(trimmed);
            }

            if (Uri.TryCreate(resolved, UriKind.Absolute, out Uri uri) &&
                (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) || uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) &&
                (uri.Host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("www.youtube.com", StringComparison.OrdinalIgnoreCase)))
            {
                var builder = new UriBuilder(uri)
                {
                    Scheme = "https",
                    Host = "m.youtube.com",
                    Port = -1
                };
                return builder.Uri.AbsoluteUri;
            }

            return resolved;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

#if UNITY_ANDROID && !UNITY_EDITOR
            if (_javaBrowser != null)
            {
                try { _javaBrowser.Call("release"); } catch { }
                _javaBrowser.Dispose();
                _javaBrowser = null;
            }
            if (_uploadTexture != null)
            {
                UnityEngine.Object.Destroy(_uploadTexture);
                _uploadTexture = null;
            }
            if (_twinUploadTexture != null)
            {
                UnityEngine.Object.Destroy(_twinUploadTexture);
                _twinUploadTexture = null;
            }
            if (_pairedDepthUploadTex != null)
            {
                UnityEngine.Object.Destroy(_pairedDepthUploadTex);
                _pairedDepthUploadTex = null;
            }
#else
            if (_editorPreviewTex != null)
            {
                UnityEngine.Object.Destroy(_editorPreviewTex);
                _editorPreviewTex = null;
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
