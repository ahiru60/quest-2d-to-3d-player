using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Video;
using UnityEngine.XR;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

namespace Quest2DTo3D
{
    public enum StereoViewMode
    {
        VR_Stereo = 0,
        SBS_Preview = 1,
        Depth_Debug = 2,
        Anaglyph_Preview = 3,
        VR_Native_SBS = 4,
        VR_Native_OU = 5,
        VR_Flat_2D = 6
    }

    /// <summary>
    /// Top-level controller for the Meta Quest Standalone 2D-to-3D VR Video Player.
    /// Features:
    ///   - Universal Media3 (ExoPlayer) + FFmpeg/dav1d Android backend (fMP4, MP4, MKV, WebM, MOV, AVI, FLV,
    ///     TS/M2TS, OGV, WMV, HLS, DASH, H.264, HEVC 8/10-bit, VP8/VP9, AV1, AAC, Opus, AC-3/E-AC-3, DTS, FLAC)
    ///   - Lookahead Depth Pre-Buffering: muted offscreen decoder pre-computes depth frames into DepthFrameCache
    ///   - Full VR 3D compatibility: real-time AI 2D-to-3D stereo synthesis + Native 3D SBS/OU auto-detection
    ///   - Dynamic CurvedCinemaScreen aspect-ratio fitting + Dynamic Auto-Convergence
    ///   - Hardened for Android Vulkan (no mipmaps, safe detach before resize, <=1080p cap)
    /// </summary>
    [RequireComponent(typeof(VideoPlayer), typeof(DepthEstimator), typeof(TemporalDepthFilter))]
    public class Quest2DTo3DPlayerController : MonoBehaviour
    {
        [Header("Scene References")]
        [SerializeField] private MeshRenderer screenRenderer;
        [SerializeField] private Material stereoMaterial;
        [SerializeField] private Shader demoSceneShader;

        [Header("Video Source")]
        [SerializeField] private string videoUrl = "";
        [SerializeField] private int defaultWidth = 1920;
        [SerializeField] private int defaultHeight = 1080;

        [Header("Lookahead Depth Pre-Buffering (Detailed Ahead-of-Play Depth Cache)")]
        [SerializeField] private bool enableLookaheadPrebuffer = true;
        [SerializeField] private bool enableWebLookaheadPrebuffer = false;
        [SerializeField, Range(6, 180)] private int initialPrebufferFrames = 24;
        [SerializeField, Range(60, 3600)] private int maxAheadFrames = 1800;

        [Header("Development Debug Overlay (Turn OFF for Production Builds)")]
        [SerializeField] private bool enableDevDebug = false;

        [Header("3D Stereo Parameters")]
        [SerializeField, Range(0.0f, 0.08f)] private float depthStrength = 0.032f;
        [SerializeField, Range(0.0f, 1.0f)] private float convergence = 0.5f;
        [SerializeField] private StereoViewMode viewMode = StereoViewMode.VR_Stereo;
        [SerializeField] private bool invertDepth = false;

        [Header("Dynamic Auto-Convergence (Wide vs. Close-Up, 0.00 - 0.85)")]
        [SerializeField] private bool enableAutoConvergence = true;
        [SerializeField, Range(0.1f, 2.0f)] private float autoConvergenceSmoothTime = 0.30f;
        [SerializeField, Range(0.0f, 0.08f)] private float autoConvergenceDeadzone = 0.012f;
        [SerializeField, Range(0.10f, 1.50f)] private float autoConvergenceMaxSlewPerSec = 0.65f;
        [SerializeField, Range(0.004f, 0.040f)] private float maxFarParallaxShift = 0.0135f;
        [SerializeField] private bool enforceNonDivergentComfortLimit = true;
        [SerializeField, Range(0.055f, 0.072f)] private float comfortIpdMeters = 0.063f;

        [Header("Dynamic Auto-Depth Strength (Per-Frame 3D Maximizer)")]
        [SerializeField] private bool enableAutoDepthStrength = true;
        [SerializeField, Range(0.018f, 0.048f)] private float autoDepthTargetSpanShift = 0.038f;
        [SerializeField, Range(0.012f, 0.036f)] private float maxNearParallaxShift = 0.028f;
        [SerializeField, Range(0.012f, 0.036f)] private float maxDisocclusionShift = 0.028f;
        [SerializeField, Range(0.006f, 0.024f)] private float maxBorderPopOutShift = 0.016f;
        [SerializeField, Range(0.004f, 0.025f)] private float autoDepthMinStrength = 0.014f;
        [SerializeField, Range(0.035f, 0.075f)] private float autoDepthMaxStrength = 0.065f;
        [SerializeField, Range(0.15f, 2.0f)] private float autoDepthSmoothTimeUp = 0.50f;
        [SerializeField, Range(0.08f, 1.0f)] private float autoDepthSmoothTimeDown = 0.20f;
        [SerializeField, Range(0.0f, 0.005f)] private float autoDepthDeadzone = 0.0012f;
        [SerializeField, Range(0.008f, 0.080f)] private float autoDepthMaxSlewPerSec = 0.028f;

        [Header("Handheld Camera Motion Smoothing")]
        [SerializeField] private bool enableHandheldMotionSmoothing = true;

        [Header("Smooth Video Playback (Frame-Drop Interpolation)")]
        [SerializeField] private bool enableSmoothMotionPlayback = true;

        [Header("VR Display Clarity & Comfort (Meta Quest 72-90 FPS)")]
        [SerializeField, Range(0.85f, 1.6f)] private float vrEyeResolutionScale = 1.37f;
        [SerializeField, Range(0.85f, 1.5f)] private float beachEyeResolutionScale = 1.37f;
        [SerializeField, Range(0.0f, 1.0f)] private float vrFoveatedRenderingLevel = 0.40f;
        [SerializeField, Range(0.0f, 1.0f)] private float beachFoveatedRenderingLevel = 0.70f;
        [SerializeField] private bool enableSpaceWarpInBeach = true;
        [SerializeField, Range(0.0f, 1.0f)] private float screenSharpness = 0.15f;

        [Header("In-App Browser")]
        [SerializeField] private string browserHomeUrl = "https://m.youtube.com";
        [SerializeField] private int browserWidth = 1280;
        [SerializeField] private int browserHeight = 720;
        [SerializeField] private bool autoFlat2DWhileBrowsing = true;
        [SerializeField, Range(1.0f, 8.0f)] private float browserBurstLookaheadSeconds = 3.0f;

        public event Action<bool> OnBrowserModeChanged;
        public event Action<Transform> OnRecenterRequested;
        public event Action<float> OnScreenScaleChanged;
        public event Action<bool, bool> OnScreenWallSnapChanged;
        public event Action OnMediaLibraryUpdated;
        public event Action OnPlaybackStateChanged;

        public bool IsBrowserMode => _isBrowserMode;
        public bool IsIdleBlackScreen => _isIdleBlackScreen;
        public bool CanSeekLocalMedia =>
            !_isIdleBlackScreen && !_isBrowserMode && !_isDemoMode && !_isPreparingVideo &&
            _mainBackend != null && _mainBackend.IsPrepared && _mainBackend.DurationSeconds > 0.1;
        public double LocalMediaPositionSeconds => CanSeekLocalMedia ? _mainBackend.PositionSeconds : 0.0;
        public double LocalMediaDurationSeconds => CanSeekLocalMedia ? _mainBackend.DurationSeconds : 0.0;
        public bool IsPlayingMedia
        {
            get
            {
                if (_isIdleBlackScreen) return false;
                if (_isBrowserMode) return _browserBackend != null && !_browserBackend.IsVideoPaused;
                if (_isDemoMode) return !_isDemoPaused;
                return _mainBackend != null && _mainBackend.IsPlaying;
            }
        }
        public InAppBrowserBackend BrowserBackend => _browserBackend;
        public string BrowserHomeUrl => browserHomeUrl;
        public string CurrentSourceName { get; private set; } = "";
        public string CurrentVideoPath => videoUrl;
        public string BufferStatusText { get; private set; } = "";
        public int DiscoveredVideoCount => _localMediaItems.Count;
        public IReadOnlyList<LocalMediaItem> LocalVideos => _localMediaItems;
        public bool AutoConvergenceEnabled => enableAutoConvergence;
        public bool AutoDepthStrengthEnabled => enableAutoDepthStrength;
        public bool IsDepthInverted => invertDepth;
        public bool HandheldMotionSmoothingEnabled => enableHandheldMotionSmoothing;
        public bool SmoothPlaybackEnabled => enableSmoothMotionPlayback && (_frameSmoother == null || _frameSmoother.EnableMotionSmoothing);
        public float CameraMotionLevel => _smoothedCameraMotion;
        public StereoViewMode CurrentViewMode => viewMode;
        public bool IsDevDebugEnabled => enableDevDebug;
        public float MeasuredVideoFps { get; private set; }
        public float MeasuredVrFps { get; private set; }
        public int CachedFramesAhead { get; private set; }
        public int CachedTotalCount => _depthCache != null ? _depthCache.CachedCount : 0;
        public float CacheHitRatePercent => _cacheLookupTotal > 0 ? (100f * _cacheLookupHits / _cacheLookupTotal) : 0f;
        public float DepthContrastValue => _temporalFilter != null ? _temporalFilter.DepthContrast : 1.0f;
        public int DepthOutputWidth => _temporalFilter != null ? _temporalFilter.OutputWidth : 0;
        public int DepthOutputHeight => _temporalFilter != null ? _temporalFilter.OutputHeight : 0;
        public string VideoResolutionLabel
        {
            get
            {
                if (_isBrowserMode && _browserBackend != null)
                {
                    if (_browserBackend.ActiveVideoWidth > 0 && _browserBackend.ActiveVideoHeight > 0)
                        return $"{_browserBackend.ActiveVideoWidth}x{_browserBackend.ActiveVideoHeight}";
                    return $"{_browserBackend.Width}x{_browserBackend.Height}";
                }
                if (_videoRT != null)
                    return $"{_videoRT.width}x{_videoRT.height}";
                return "--";
            }
        }
        public string ActivePipelineModeLabel
        {
            get
            {
                if (_isIdleBlackScreen) return "Idle";
                if (_isDemoMode) return "Demo RT";
                if (_isBrowserMode)
                {
                    if (_browserBackend == null || !_browserBackend.IsFullscreenVideo)
                        return "Web Browse (2D Only)";
                    return _browserCacheMode switch
                    {
                        BrowserFullscreenCacheMode.TwinLookaheadBuffering => "Web FS: MSE Twin Buf",
                        BrowserFullscreenCacheMode.TwinLookaheadPlaying => "Web FS: MSE Twin Cache",
                        BrowserFullscreenCacheMode.Media3Preparing => "Web FS: Media3 Prep",
                        BrowserFullscreenCacheMode.Media3Buffering => "Web FS: Media3 Buf",
                        BrowserFullscreenCacheMode.Media3Playing => "Web FS: Media3 Cache",
                        BrowserFullscreenCacheMode.BurstBuffering => "Web FS: Burst Cache",
                        BrowserFullscreenCacheMode.LiveFallback => _browserUsingLowResFallback
                            ? "Web FS: RT Low-Res Fallback"
                            : "Web FS: RT Live",
                        _ => "Web FS: Init"
                    };
                }
                if (IsDepthBypassed) return "Local 2D Bypass";
                if (IsPrebufferActive) return _isBufferingDepth ? "Local PreBuf (Fill)" : "Local PreBuf Cache";
                return "Local RT Paired";
            }
        }
        public string WebTwinStatusLabel
        {
            get
            {
                if (!_isBrowserMode || _browserBackend == null) return "";
                if (!_browserBackend.IsFullscreenVideo) return "FS: No (3D off)";
                if (_browserBackend.IsTwinLookaheadActive)
                    return $"FS: Yes | Twin OK (+{_browserBackend.TwinAvailAheadMs / 1000f:F1}s)";
                if (!string.IsNullOrEmpty(_browserBackend.TwinLastError))
                    return $"FS: Yes | Fallback ({_browserBackend.TwinLastError})";
                return _browserUsingLowResFallback ? "FS: Yes | RT Low-Res" : "FS: Yes";
            }
        }
        public float UserDepthStrength => depthStrength;
        public float UserConvergence => convergence;
        public float EffectiveConvergence => enableAutoConvergence ? _effectiveConvergence : convergence;
        public float EffectiveDepthStrength => ((enableAutoDepthStrength || enableAutoConvergence) && _hasAutoConvergenceSample) ? _effectiveDepthStrength : depthStrength;
        public float ScreenCurvature => _curvedScreen != null ? _curvedScreen.Curvature : 0.0f;
        public bool IsScreenFlat => _curvedScreen == null || _curvedScreen.IsFlat;
        public bool IsScreenWallSnapped => _curvedScreen != null && _curvedScreen.IsWallSnapped;
        public Vector3 SnappedWallNormal => _curvedScreen != null ? _curvedScreen.SnappedWallNormal : Vector3.forward;
        public float ScreenDistance => _curvedScreen != null ? _curvedScreen.CurrentDistance : 4.5f;
        public float ScreenMinDistance => _curvedScreen != null ? _curvedScreen.MinDistance : 1.5f;
        public float ScreenMaxDistance => _curvedScreen != null ? _curvedScreen.MaxDistance : 40.0f;
        public float ScreenScale => _curvedScreen != null ? _curvedScreen.CurrentScale : 1.0f;
        public float ScreenMinScale => _curvedScreen != null ? _curvedScreen.MinScale : 0.50f;
        public float ScreenMaxScale => _curvedScreen != null ? _curvedScreen.MaxScale : 3.50f;
        public float CurrentCloseUpScore => _currentCloseUpScore;
        public string CurrentShotTypeLabel =>
            _currentCloseUpScore < 0.36f ? "Wide" :
            (_currentCloseUpScore > 0.64f ? "Close" : "Mid");

        private static readonly HashSet<string> SupportedVideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".m4v", ".mkv", ".webm", ".mov", ".avi", ".flv", ".f4v",
            ".ts", ".m2ts", ".mts", ".wmv", ".asf", ".ogv", ".ogg",
            ".3gp", ".3g2", ".mpg", ".mpeg", ".vob", ".rmvb"
        };

        private VideoPlayer _videoPlayer;
        private VideoPlayer _prebakeVideoPlayer;
        private UniversalVideoPlayerBackend _mainBackend;
        private UniversalVideoPlayerBackend _prebakeBackend;
        private InAppBrowserBackend _browserBackend;
        private CurvedCinemaScreen _curvedScreen;
        private DepthEstimator _depthEstimator;
        private TemporalDepthFilter _temporalFilter;
        private DepthFrameCache _depthCache;
        private DynamicConvergenceAnalyzer _liveConvergenceAnalyzer;
        private BeachEnvironmentController _beachEnvironment;

        // Head-tracked spatial L/R stereo audio cache (avoids redundant JNI calls when head is still)
        private bool _hasSentSpatialAudio;
        private bool _lastSentSpatialEnabled = true;
        private float _lastSentPanCenter;
        private float _lastSentRearShadow;
        private float _lastSentLL;
        private float _lastSentRR;

        // App lifecycle / background-suspend state (prevents native ExoPlayer & WebView audio leaking on pause/quit)
        private bool _appPaused;
        private bool _appFocused = true;
        private bool _suspendedByLifecycle;
        private bool _mainWasPlayingBeforeSuspend;
        private bool _prebakeWasPlayingBeforeSuspend;
        private bool _browserWasPlayingBeforeSuspend;
        private bool _isShuttingDown;

        // Dynamic auto-convergence & adaptive depth-strength state
        private const float ReferenceAutoDepthStrength = 0.032f;
        private float _smoothedAutoConvergence = 0.5f;
        private float _targetAutoConvergence = 0.5f;
        private float _smoothedAutoDepthStrength = 0.032f;
        private float _targetAutoDepthStrength = 0.032f;
        private float _currentFarDepth = 0.08f;
        private float _currentNearDepth = 0.85f;
        private float _currentDepthSpan = 0.77f;
        private float _currentDepthIqr = 0.35f;
        private float _currentMaxHorizontalJump = 0.20f;
        private float _currentDisocclusionRisk = 0.20f;
        private float _currentSideBorderNear = 0.45f;
        private float _currentCloseUpScore = 0.5f;
        private float _effectiveConvergence = 0.5f;
        private float _effectiveDepthStrength = 0.032f;
        private float _targetCameraMotion;
        private float _smoothedCameraMotion;
        private bool _hasAutoConvergenceSample;
        private bool _pendingSceneCutSnap;
        private int _liveAnalysisFrameCounter;
        private float _lastAppliedStereoStrength = float.NaN;
        private float _lastAppliedStereoConvergence = float.NaN;
        private int _lastSentMainPairedDepth = -1;
        private int _lastSentBrowserPairedDepth = -1;

        private RenderTexture _videoRT;
        private RenderTexture _prebakeRT;
        private RenderTexture _frozenBrowserRT;
        private Material _demoMaterial;
        private CinemaCompositionLayerController _compositionLayer;
        private VideoFrameSmoother _frameSmoother;
        private long _lastProcessedFrame = -1;

        private enum BrowserFullscreenCacheMode
        {
            None = 0,
            WaitingMetadata = 1,
            Media3Preparing = 2,
            Media3Buffering = 3,
            Media3Playing = 4,
            TwinLookaheadBuffering = 5,
            TwinLookaheadPlaying = 6,
            BurstBuffering = 7,
            BurstPlaying = 8,
            LiveFallback = 9
        }

        // Fullscreen browser future-depth caching state (mirrors local video pre-buffering)
        private BrowserFullscreenCacheMode _browserCacheMode = BrowserFullscreenCacheMode.None;
        private bool _wasBrowserFullscreen = false;
        private bool _browserWasPlayingBeforeBuffer = true;
        private bool _browserUserPaused = false;
        private float _browserCacheTimer = 0f;
        private float _browserVideoFps = 30f;
        private long _browserStartFrame = 0;
        private long _browserBurstReturnPosMs = 0;
        private long _browserBurstTargetPosMs = 0;
        private long _browserLastBurstSubmittedFrame = -1;
        private bool _browserShowedFirstPreview = false;
        private int _lastSeenTwinResetVersion = 0;

        // Pre-buffer state
        private bool _prebakePrepared;
        private bool _mainPrepared;
        private bool _isBufferingDepth;
        private bool _prebakeReachedEnd;
        private bool _prebakeFailed;
        private bool _userPaused;
        private long _lastPrebakeSubmittedFrame = -1;
        private long _pendingPrebakeFrameIndex = -1;
        private long _bufferTargetFrame = 0;
        private float _prebakeStallTimer = 0f;
        private int _bgPrebakeCooldownFrames = 0;
        private float _appliedPrebakeSpeed = -1f;
        private float _prebakePlayRetryTimer = 0f;
        private float _prebakeCatchupSeekCooldown = 0f;
        private int _liveMissSkipCounter = 0;
        private string _failedBrowserStreamUrl = "";
        private float _browserUpgradeCheckTimer = 0f;
        private bool _browserBgUpgradePreparing = false;

        private readonly List<string> _discoveredVideos = new List<string>();
        private readonly List<LocalMediaItem> _localMediaItems = new List<LocalMediaItem>();
        private int _currentVideoIndex = -1;
        private bool _isIdleBlackScreen = true;
        private bool _isDemoMode = false;
        private bool _isBrowserMode = false;
        private bool _browserNeedsDepth = false;
        private bool _browserManualStereoOverride = false;
        private StereoViewMode _preBrowserViewMode = StereoViewMode.VR_Stereo;
        private bool _isDemoPaused = false;
        private bool _isPreparingVideo = false;
        private float _demoTime = 0f;

        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int DepthTexId = Shader.PropertyToID("_DepthTex");
        private static readonly int DepthStrengthId = Shader.PropertyToID("_DepthStrength");
        private static readonly int ConvergenceId = Shader.PropertyToID("_Convergence");
        private static readonly int ViewModeId = Shader.PropertyToID("_ViewMode");
        private static readonly int InvertDepthId = Shader.PropertyToID("_InvertDepth");
        private static readonly int SharpnessId = Shader.PropertyToID("_Sharpness");
        private static readonly int DemoTimeId = Shader.PropertyToID("_DemoTime");

        private bool _appliedFoveation;
        private int _xrMsaaRetryFrames;
        private bool _isRestoringPrefs;
        private float _lastRequestedRefreshFps = -1f;
        private bool _lastRequestedRefresh3D;
        private string _lastBrowserPageTitle = "";
        private string _lastRtBackendLabel = "";
        private string _lastBrowserStatusKey = "";
        private readonly List<XRDisplaySubsystem> _xrDisplays = new List<XRDisplaySubsystem>();

        // Dev debug telemetry & web low-res realtime fallback state
        private DepthModelPreset _preferredHighResPreset = DepthModelPreset.MiDaS224x128_Balanced;
        private bool _browserUsingLowResFallback;
        private float _fpsSampleTimer;
        private int _vrFrameCounter;
        private int _videoFrameCounter;
        private int _cacheLookupHits;
        private int _cacheLookupTotal;
        private float _pendingPrebakeTimer;
        private Camera _cachedMainCamera;

        private bool IsNative3DMode => viewMode == StereoViewMode.VR_Native_SBS || viewMode == StereoViewMode.VR_Native_OU;
        private bool IsDepthBypassed => IsNative3DMode || viewMode == StereoViewMode.VR_Flat_2D;

        private void Awake()
        {
#if !UNITY_EDITOR && !DEVELOPMENT_BUILD
            // Meta Horizon Store VRC: never ship developer debug telemetry overlay or verbose Info log spam in production builds.
            enableDevDebug = false;
            Debug.unityLogger.filterLogType = LogType.Warning;
#endif
            Application.runInBackground = true;
            AudioListener.pause = false;
            AudioListener.volume = 1f;
            Application.quitting += HandleApplicationQuitting;
#if UNITY_ANDROID && !UNITY_EDITOR
            Application.targetFrameRate = 72;
#else
            Application.targetFrameRate = 90;
#endif
            QualitySettings.vSyncCount = 0;
#if UNITY_ANDROID && !UNITY_EDITOR
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.None);
#endif
            ApplyProductionVrDisplaySettings();

            _videoPlayer = GetComponent<VideoPlayer>();
            _curvedScreen = GetComponent<CurvedCinemaScreen>();
            if (_curvedScreen != null)
            {
                _curvedScreen.OnScaleChanged += HandleScreenScaleChanged;
                _curvedScreen.OnScreenLayoutCommitted += HandleScreenLayoutCommitted;
                _curvedScreen.OnWallSnapChanged += HandleScreenWallSnapChanged;
            }
            LoungeChairController.EnsureOnLoungeChair();
            _depthEstimator = GetComponent<DepthEstimator>();
            _temporalFilter = GetComponent<TemporalDepthFilter>();

            RestoreSavedUserPreferencesInAwake();

            _temporalFilter.EnableHandheldMotionSmoothing = enableHandheldMotionSmoothing;
            _depthCache = new DepthFrameCache { InvertDepthForAnalysis = invertDepth };
            _liveConvergenceAnalyzer = new DynamicConvergenceAnalyzer();
            _effectiveConvergence = convergence;
            _effectiveDepthStrength = depthStrength;
            _smoothedAutoDepthStrength = depthStrength;
            _targetAutoDepthStrength = depthStrength;

            CreateOrResizeVideoRT(defaultWidth, defaultHeight);

            // Cap Android Media3 PBO capture to 720p (3.68 MB vs 8.29 MB at 1080p -> 2.25x less copy/upload bandwidth)
            // while OpenXR Composition Layer hardware SuperSampling keeps the curved theater screen crisp.
#if UNITY_ANDROID && !UNITY_EDITOR
            const int maxVideoW = 1280;
            const int maxVideoH = 720;
#else
            const int maxVideoW = 1920;
            const int maxVideoH = 1080;
#endif
            _mainBackend = new UniversalVideoPlayerBackend(_videoPlayer, muted: false, maxWidth: maxVideoW, maxHeight: maxVideoH);
            _lastSentMainPairedDepth = -1;
            _mainBackend.TargetTexture = _videoRT;
            _mainBackend.SetPairedDepthEnabled(!IsDepthBypassed);
            _mainBackend.SetLooping(true);
            _mainBackend.OnPrepared += OnVideoPrepared;
            _mainBackend.OnError += OnVideoError;

            if (stereoMaterial == null)
            {
                var shader = Shader.Find("Quest2DTo3D/StereoViewSynthesis");
                if (shader != null)
                    stereoMaterial = new Material(shader);
            }

            if (screenRenderer != null && stereoMaterial != null)
            {
                screenRenderer.sharedMaterial = stereoMaterial;
                stereoMaterial.SetTexture(MainTexId, _videoRT);
            }

            _compositionLayer = GetComponent<CinemaCompositionLayerController>();
            if (_compositionLayer == null)
                _compositionLayer = gameObject.AddComponent<CinemaCompositionLayerController>();
            _frameSmoother = GetComponent<VideoFrameSmoother>();
            if (_frameSmoother == null)
                _frameSmoother = gameObject.AddComponent<VideoFrameSmoother>();
            _frameSmoother.EnableMotionSmoothing = enableSmoothMotionPlayback;
            _compositionLayer.SetFrameSmoother(_frameSmoother);
            _compositionLayer.Initialize(_curvedScreen, screenRenderer, stereoMaterial);

            if (demoSceneShader == null)
                demoSceneShader = Shader.Find("Quest2DTo3D/Demo2DScene");
            if (demoSceneShader != null)
                _demoMaterial = new Material(demoSceneShader);

            _depthEstimator.OnDepthFrameReady += HandleDepthReady;
            ApplyShaderParameters();
        }

        private bool IsBeachEnvironmentActive()
        {
            if (_beachEnvironment == null)
                _beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
            return _beachEnvironment != null && _beachEnvironment.IsBeachActive;
        }

        private bool IsBeachOrLoungeEnvironmentActive()
        {
            if (_beachEnvironment == null)
                _beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
            return _beachEnvironment != null && (_beachEnvironment.IsBeachActive || _beachEnvironment.IsLoungeActive);
        }

        public bool IsWebModelRestrictedToFastAndTurbo =>
            _isBrowserMode && IsBeachOrLoungeEnvironmentActive();

        private void EnforceWebDepthModelLimitIfNeeded()
        {
            if (!IsWebModelRestrictedToFastAndTurbo || _depthEstimator == null)
                return;

            if (_depthEstimator.ActivePreset == DepthModelPreset.MiDaS224x128_Balanced)
            {
                _preferredHighResPreset = DepthModelPreset.MiDaS224x128_Balanced;
                _browserUsingLowResFallback = true;
                _temporalFilter?.ResetHistory();
                _depthEstimator.SwitchModel(DepthModelPreset.MiDaS160x96_Turbo);
                Debug.Log("[Quest2DTo3D] Beach/Lounge web content: restricted depth model to MiDaS 160x96 Turbo (only Fast & Turbo allowed for web).");
            }
        }

        public float VrEyeResolutionScale => GetEffectiveVrEyeResolutionScale();

        public void SetVrEyeResolutionScale(float scale)
        {
            float clamped = Mathf.Clamp(Mathf.Round(scale * 100f) * 0.01f, 0.85f, 1.50f);
            if (Mathf.Abs(vrEyeResolutionScale - clamped) < 0.005f &&
                Mathf.Abs(beachEyeResolutionScale - clamped) < 0.005f)
            {
                return;
            }

            vrEyeResolutionScale = clamped;
            beachEyeResolutionScale = clamped;
            if (!_isRestoringPrefs)
                UserPreferences.SetVrEyeResolutionScale(clamped);

            if (XRSettings.isDeviceActive)
            {
                XRSettings.eyeTextureResolutionScale = clamped;
                _xrDisplays.Clear();
                SubsystemManager.GetSubsystems(_xrDisplays);
                for (int i = 0; i < _xrDisplays.Count; i++)
                {
                    var display = _xrDisplays[i];
                    if (display != null && display.running)
                        display.scaleOfAllRenderTargets = clamped;
                }
            }

            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
                urp.renderScale = XRSettings.isDeviceActive ? clamped : 1.0f;
        }

        private float GetEffectiveVrEyeResolutionScale()
        {
            float raw = IsBeachEnvironmentActive() ? beachEyeResolutionScale : vrEyeResolutionScale;
            return Mathf.Clamp(raw, 0.85f, 1.50f);
        }

        private float GetEffectiveVrFoveatedRenderingLevel()
        {
            float raw = IsBeachEnvironmentActive() ? beachFoveatedRenderingLevel : vrFoveatedRenderingLevel;
            return Mathf.Clamp01(raw);
        }

        private bool _spaceWarpActive;

        private void HandleBeachActiveChanged(bool isBeachActive)
        {
            ApplyFoveatedRenderingLevel();
            UpdateSpaceWarpState(isBeachActive);
            EnforceWebDepthModelLimitIfNeeded();
        }

        private void UpdateSpaceWarpState(bool isBeachActive)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            var openXr = OpenXRSettings.Instance;
            var swFeature = openXr != null ? openXr.GetFeature<SpaceWarpFeature>() : null;
            bool shouldEnable = enableSpaceWarpInBeach && isBeachActive && swFeature != null && swFeature.enabled;
            if (_spaceWarpActive != shouldEnable)
            {
                bool ok = SpaceWarpFeature.SetSpaceWarp(shouldEnable);
                _spaceWarpActive = shouldEnable && ok;
                Debug.Log($"[Quest2DTo3D] Application SpaceWarp {(shouldEnable ? "ENABLED" : "DISABLED")} (ok={ok}, beach={isBeachActive}).");
            }
#else
            _spaceWarpActive = false;
#endif
        }

        private void LateUpdate()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (_spaceWarpActive)
            {
                Camera cam = Camera.main;
                Transform appSpace = cam != null && cam.transform.parent != null ? cam.transform.parent : (cam != null ? cam.transform : transform);
                SpaceWarpFeature.SetAppSpacePosition(appSpace.position);
                SpaceWarpFeature.SetAppSpaceRotation(appSpace.rotation);
            }
#endif
        }

        private void ApplyProductionVrDisplaySettings()
        {
            bool isXrRunning = XRSettings.isDeviceActive;
            // Adaptive XR Supersampling + 4x Hardware MSAA on 32-bit RGBA8 swapchain (paired with SpaceWarp + FFR in Beach)
            float targetScale = isXrRunning ? GetEffectiveVrEyeResolutionScale() : 1.0f;
            const int targetMsaa = 4;

            if (isXrRunning)
            {
                XRSettings.eyeTextureResolutionScale = targetScale;
                XRSettings.useOcclusionMesh = true;
            }

            QualitySettings.antiAliasing = targetMsaa;
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.ForceEnable;
            QualitySettings.realtimeReflectionProbes = true;

            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
            {
                // In Unity 6 URP XR, UniversalRenderPipeline.cs calls XRSystem.SetRenderScale(urp.renderScale)
                // every frame, so urp.renderScale MUST match targetScale (1.12f) to apply cleanly!
                urp.renderScale = targetScale;
                urp.msaaSampleCount = targetMsaa;
#if UNITY_ANDROID && !UNITY_EDITOR
                // 32-bit RGBA8 sRGB + 4x Hardware MSAA fits cleanly inside Adreno on-chip GMEM with ZERO
                // tile-overflow resolves to RAM and preserves full 8-bit alpha for the Underlay 3D cinema screen!
                urp.supportsHDR = false;
                urp.supportsCameraOpaqueTexture = false;
                urp.supportsCameraDepthTexture = false;
                urp.shadowCascadeCount = 1;
                urp.shadowDistance = 12f;
#else
                urp.supportsHDR = true;
#endif
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            Camera cam = Camera.main;
            if (cam != null)
            {
                cam.allowMSAA = true;
                cam.allowHDR = false;
                var camData = cam.GetUniversalAdditionalCameraData();
                if (camData != null)
                {
                    // Disable intermediate HDR/Bloom post-processing pass on Quest Adreno to avoid full-res
                    // MSAA resolve + multi-pass Bloom bandwidth stalls while keeping crisp 4x MSAA directly on swapchain.
                    camData.renderPostProcessing = false;
                    camData.antialiasing = AntialiasingMode.None;
                    camData.requiresColorOption = CameraOverrideOption.Off;
                    camData.requiresDepthOption = CameraOverrideOption.Off;
                    camData.allowHDROutput = false;
                }
            }
#endif

            ApplyFoveatedRenderingLevel();
        }

        private void ApplyFoveatedRenderingLevel()
        {
            const int targetMsaa = 4;
            _xrDisplays.Clear();
            SubsystemManager.GetSubsystems(_xrDisplays);
            for (int i = 0; i < _xrDisplays.Count; i++)
            {
                var display = _xrDisplays[i];
                if (display != null && display.running)
                {
                    float targetScale = GetEffectiveVrEyeResolutionScale();
                    float targetFoveation = GetEffectiveVrFoveatedRenderingLevel();
                    XRSettings.eyeTextureResolutionScale = targetScale;
                    XRSettings.useOcclusionMesh = true;

                    // CRITICAL FIX for Unity 6 URP + OpenXR 1x MSAA bug:
                    // URP's constructor calls XRSystem.SetDisplayMSAASamples(4) BEFORE OpenXRLoader starts
                    // XRDisplaySubsystem, caching s_MSAASamples = 4 while s_DisplayList is empty. On every
                    // subsequent frame, XRSystem.SetDisplayMSAASamples(4) early-returns without ever calling
                    // display.SetMSAALevel(4), leaving the actual Quest swapchain stuck at 1x MSAA!
                    display.SetMSAALevel(targetMsaa);
                    display.scaleOfAllRenderTargets = targetScale;
                    QualitySettings.antiAliasing = targetMsaa;

                    if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
                    {
                        urp.renderScale = targetScale;
                        urp.msaaSampleCount = targetMsaa;
#if UNITY_ANDROID && !UNITY_EDITOR
                        urp.supportsHDR = false;
                        urp.shadowCascadeCount = 1;
                        urp.shadowDistance = 12f;
#endif
                    }

#if UNITY_ANDROID && !UNITY_EDITOR
                    QualitySettings.realtimeReflectionProbes = true;
                    Camera cam = Camera.main;
                    if (cam != null)
                    {
                        cam.allowMSAA = true;
                        cam.allowHDR = false;
                        var camData = cam.GetUniversalAdditionalCameraData();
                        if (camData != null)
                        {
                            camData.renderPostProcessing = false;
                            camData.antialiasing = AntialiasingMode.None;
                            camData.requiresColorOption = CameraOverrideOption.Off;
                            camData.requiresDepthOption = CameraOverrideOption.Off;
                            camData.allowHDROutput = false;
                        }
                    }
#endif

                    display.foveatedRenderingFlags = XRDisplaySubsystem.FoveatedRenderingFlags.None;
                    display.foveatedRenderingLevel = targetFoveation;

                    // Verify the actual hardware OpenXR render pass MSAA sample count!
                    int actualPassMsaa = 0;
                    int actualPassW = XRSettings.eyeTextureWidth;
                    int actualPassH = XRSettings.eyeTextureHeight;
                    if (display.GetRenderPassCount() > 0)
                    {
                        display.GetRenderPass(0, out XRDisplaySubsystem.XRRenderPass renderPass);
                        actualPassMsaa = renderPass.renderTargetDesc.msaaSamples;
                        actualPassW = renderPass.renderTargetDesc.width;
                        actualPassH = renderPass.renderTargetDesc.height;
                    }

                    // Keep retrying for up to 30 frames until OpenXR reallocates the swapchain at 4x MSAA
                    if (actualPassMsaa >= targetMsaa || _xrMsaaRetryFrames >= 30)
                    {
                        _appliedFoveation = true;
                        Debug.Log($"[Quest2DTo3D] Verified VR AA: eyeScale={targetScale:F2} ({actualPassW}x{actualPassH}), PassMSAA={actualPassMsaa}x (requested {targetMsaa}x), foveation={display.foveatedRenderingLevel:F2}");
                    }
                    else
                    {
                        _xrMsaaRetryFrames++;
                    }
                }
            }
        }

        private void CreatePrebakeResources()
        {
            // Sharp & fast 16:9 RT for offscreen depth pre-baking (cleanly supersamples MiDaS 224x128 for rapid pre-buffering)
            _prebakeRT = new RenderTexture(320, 180, 0, RenderTextureFormat.ARGB32)
            {
                filterMode = FilterMode.Bilinear,
                useMipMap = false,
                autoGenerateMips = false,
                wrapMode = TextureWrapMode.Clamp,
                name = "PrebakeVideoRT_320x180"
            };
            _prebakeRT.Create();

            var prebakeGo = new GameObject("DepthPrebakeVideoPlayer");
            prebakeGo.transform.SetParent(transform, false);
            _prebakeVideoPlayer = prebakeGo.AddComponent<VideoPlayer>();
            _prebakeVideoPlayer.audioOutputMode = VideoAudioOutputMode.None;
            _prebakeVideoPlayer.playOnAwake = false;

            _prebakeBackend = new UniversalVideoPlayerBackend(_prebakeVideoPlayer, muted: true, maxWidth: 320, maxHeight: 180);
            _prebakeBackend.TargetTexture = _prebakeRT;
            _prebakeBackend.DirectBindVideoTexture = true;
            _prebakeBackend.SetLooping(false);
            _prebakeBackend.OnPrepared += OnPrebakePrepared;
            _prebakeBackend.OnEndReached += OnPrebakeEndReached;
            _prebakeBackend.OnError += OnPrebakeError;
        }

        private void RestoreSavedUserPreferencesInAwake()
        {
            _isRestoringPrefs = true;
            if (UserPreferences.TryGetDepthStrength(out float savedDepth))
                depthStrength = savedDepth;
            if (UserPreferences.TryGetConvergence(out float savedConv))
                convergence = savedConv;
            if (UserPreferences.TryGetAutoDepthStrength(out bool savedAutoDepth))
                enableAutoDepthStrength = savedAutoDepth;
            if (UserPreferences.TryGetAutoConvergence(out bool savedAutoConv))
                enableAutoConvergence = savedAutoConv;
            if (UserPreferences.TryGetHandheldSmoothing(out bool savedHandheld))
                enableHandheldMotionSmoothing = savedHandheld;
            if (UserPreferences.TryGetPrefer3D(out bool savedPrefer3D))
                viewMode = savedPrefer3D ? StereoViewMode.VR_Stereo : StereoViewMode.VR_Flat_2D;
            if (UserPreferences.TryGetVrEyeResolutionScale(out float savedEyeScale))
            {
                vrEyeResolutionScale = savedEyeScale;
                beachEyeResolutionScale = savedEyeScale;
            }
            // Always reset screen geometry on app start (clear any previously saved screen layout keys)
            UserPreferences.ClearScreenGeometry();
            _isRestoringPrefs = false;
        }

        private void ResetScreenOnAppStart()
        {
            if (_curvedScreen == null)
                return;

            Transform head = Camera.main != null ? Camera.main.transform : null;
            _isRestoringPrefs = true;
            _curvedScreen.ResetToDefault(head);
            _isRestoringPrefs = false;
        }

        private void Start()
        {
            if (_beachEnvironment == null)
                _beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
            if (_beachEnvironment != null)
            {
                _beachEnvironment.OnBeachActiveChanged -= HandleBeachActiveChanged;
                _beachEnvironment.OnBeachActiveChanged += HandleBeachActiveChanged;
            }

            ApplyFoveatedRenderingLevel();
            UpdateSpaceWarpState(IsBeachEnvironmentActive());

            // On Quest Android with Native LiteRT GPU active, bypass the muted second prebake decoder:
            // UniversalMedia3VideoPlayer already runs zero-readback paired LiteRT depth overlapped with PBOs,
            // saving a 2nd MediaCodec decoder, 2nd EGL context, and two AsyncGPUReadback round-trips.
            if ((enableLookaheadPrebuffer && !ShouldBypassPrebufferForNativeLiteRT()) || enableWebLookaheadPrebuffer)
                CreatePrebakeResources();

            // Always reset the screen to its clean default position, scale, distance, and curvature on app start
            ResetScreenOnAppStart();

            // Always start on a clean black screen (never auto-play videos or demo on launch)
            EnterIdleBlackScreen();
            RequestStoragePermissionAndScan();
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            _appPaused = pauseStatus;
            if (pauseStatus)
            {
                // Meta VRC (Functional / Audio): pause media, depth inference, and audio when headset is removed or app is backgrounded.
                UserPreferences.SaveNow();
                SuspendMediaForLifecycle();
                AudioListener.pause = true;
            }
            else if (_appFocused && !_isShuttingDown)
            {
                AudioListener.pause = false;
                if (_suspendedByLifecycle)
                    ResumeMediaAfterLifecycle();
            }
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            _appFocused = hasFocus;
            if (!hasFocus)
            {
                // Meta VRC (Functional / Audio): pause playback and mute audio while Horizon OS universal menu or system overlay has focus.
                UserPreferences.SaveNow();
                SuspendMediaForLifecycle();
                AudioListener.pause = true;
            }
            else if (!_appPaused && !_isShuttingDown)
            {
                AudioListener.pause = false;
                if (_suspendedByLifecycle)
                    ResumeMediaAfterLifecycle();
            }
        }

        private void HandleApplicationQuitting()
        {
            UserPreferences.SaveNow();
            ShutdownAllMediaBackends();
        }

        private void OnApplicationQuit()
        {
            UserPreferences.SaveNow();
            ShutdownAllMediaBackends();
        }

        private void SuspendMediaForLifecycle()
        {
            if (_isShuttingDown)
                return;

            if (!_suspendedByLifecycle)
            {
                _suspendedByLifecycle = true;
                _mainWasPlayingBeforeSuspend =
                    !_isBrowserMode && !_isIdleBlackScreen && !_isDemoMode &&
                    _mainPrepared && !_userPaused &&
                    _mainBackend != null && _mainBackend.IsPlaying;
                _prebakeWasPlayingBeforeSuspend =
                    _prebakeBackend != null && _prebakeBackend.IsPlaying;
                _browserWasPlayingBeforeSuspend =
                    _isBrowserMode && _browserBackend != null &&
                    _browserBackend.IsFullscreenVideo && !_browserBackend.IsVideoPaused;
            }

            _mainBackend?.Pause();
            _prebakeBackend?.Pause();
            _browserBackend?.SetPaused(true);
        }

        private void ResumeMediaAfterLifecycle()
        {
            if (!_suspendedByLifecycle || _isShuttingDown || _appPaused || !_appFocused)
                return;

            _suspendedByLifecycle = false;

            if (_isBrowserMode && _browserBackend != null)
            {
                _browserBackend.SetPaused(false);
                if (_browserWasPlayingBeforeSuspend && !_browserUserPaused)
                    _browserBackend.SetActiveVideoPaused(false);
            }
            else if (!_isIdleBlackScreen && !_isDemoMode)
            {
                if (_mainWasPlayingBeforeSuspend && !_userPaused && _mainPrepared && _mainBackend != null)
                    _mainBackend.Play();
                if (_prebakeWasPlayingBeforeSuspend && _prebakePrepared && !_prebakeReachedEnd && _prebakeBackend != null)
                    _prebakeBackend.Play();
            }

            _mainWasPlayingBeforeSuspend = false;
            _prebakeWasPlayingBeforeSuspend = false;
            _browserWasPlayingBeforeSuspend = false;
        }

        private void ShutdownAllMediaBackends()
        {
            _isShuttingDown = true;
            _suspendedByLifecycle = true;
            _mainWasPlayingBeforeSuspend = false;
            _prebakeWasPlayingBeforeSuspend = false;
            _browserWasPlayingBeforeSuspend = false;

            // Immediately silence all Unity FMOD audio (ambient soundscape & Editor audio sources) on quit
            AudioListener.pause = true;
            AudioListener.volume = 0f;

            if (_mainBackend != null)
            {
                _mainBackend.OnPrepared -= OnVideoPrepared;
                _mainBackend.OnError -= OnVideoError;
                try { _mainBackend.Stop(); } catch { }
                _mainBackend.Dispose();
                _mainBackend = null;
            }

            if (_prebakeBackend != null)
            {
                _prebakeBackend.OnPrepared -= OnPrebakePrepared;
                _prebakeBackend.OnEndReached -= OnPrebakeEndReached;
                _prebakeBackend.OnError -= OnPrebakeError;
                try { _prebakeBackend.Stop(); } catch { }
                _prebakeBackend.Dispose();
                _prebakeBackend = null;
            }

            if (_browserBackend != null)
            {
                try { _browserBackend.SetPaused(true); } catch { }
                _browserBackend.Dispose();
                _browserBackend = null;
            }
        }

        private void OnDestroy()
        {
            Application.quitting -= HandleApplicationQuitting;
            UserPreferences.SaveNow();
            if (_curvedScreen != null)
            {
                _curvedScreen.OnScaleChanged -= HandleScreenScaleChanged;
                _curvedScreen.OnScreenLayoutCommitted -= HandleScreenLayoutCommitted;
            }
            if (_depthEstimator != null)
                _depthEstimator.OnDepthFrameReady -= HandleDepthReady;
            if (_beachEnvironment != null)
                _beachEnvironment.OnBeachActiveChanged -= HandleBeachActiveChanged;
            if (_spaceWarpActive)
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                SpaceWarpFeature.SetSpaceWarp(false);
#endif
                _spaceWarpActive = false;
            }

            ShutdownAllMediaBackends();

            _depthCache?.Dispose();
            _liveConvergenceAnalyzer?.Dispose();

            if (_videoRT != null)
            {
                _videoRT.Release();
                Destroy(_videoRT);
            }

            if (_prebakeRT != null)
            {
                _prebakeRT.Release();
                Destroy(_prebakeRT);
            }

            if (_frozenBrowserRT != null)
            {
                _frozenBrowserRT.Release();
                Destroy(_frozenBrowserRT);
            }

            if (_demoMaterial != null)
                Destroy(_demoMaterial);
        }

        private void RequestStoragePermissionAndScan()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            const string readMediaVideo = "android.permission.READ_MEDIA_VIDEO";
            const string readExternal = Permission.ExternalStorageRead;

            if (!Permission.HasUserAuthorizedPermission(readMediaVideo) &&
                !Permission.HasUserAuthorizedPermission(readExternal))
            {
                var callbacks = new PermissionCallbacks();
                callbacks.PermissionGranted += _ => OnStoragePermissionResult();
                callbacks.PermissionDenied += _ => OnStoragePermissionResult();
                Permission.RequestUserPermissions(new[] { readMediaVideo, readExternal }, callbacks);
                return;
            }
#endif
            OnStoragePermissionResult();
        }

        private void OnStoragePermissionResult()
        {
            ScanLocalVideos();
            // Stay on clean black screen until the user selects a video from the Media Picker or opens Browser
        }

        private void OnVideoPrepared()
        {
            _mainPrepared = true;
            _lastProcessedFrame = -1;
            _compositionLayer?.ResetSmoothingHistory();

            // Full 1080p video RenderTexture on Quest & PC preserving aspect ratio for crisp OpenXR Composition Layers
            int srcW = Mathf.Max(320, _mainBackend.Width);
            int srcH = Mathf.Max(180, _mainBackend.Height);
#if UNITY_ANDROID && !UNITY_EDITOR
            const float maxRtW = 1280f;
            const float maxRtH = 720f;
#else
            const float maxRtW = 1920f;
            const float maxRtH = 1080f;
#endif
            float scale = Mathf.Min(1.0f, Mathf.Min(maxRtW / srcW, maxRtH / srcH));
            int targetW = Mathf.Max(320, (Mathf.RoundToInt(srcW * scale) / 2) * 2);
            int targetH = Mathf.Max(180, (Mathf.RoundToInt(srcH * scale) / 2) * 2);

            bool needVideoMips = !(_compositionLayer != null && _compositionLayer.IsHardwareLayerActive);
            CreateOrResizeVideoRT(targetW, targetH, allowMips: needVideoMips);
            _mainBackend.TargetTexture = _videoRT;
            if (stereoMaterial != null)
                stereoMaterial.SetTexture(MainTexId, _videoRT);

            // Auto-detect native 3D stereo layout from filename tags (e.g., _SBS, HSBS, _OU, _TB)
            // and fit the CurvedCinemaScreen aspect ratio to the video!
            ApplyAutoStereoAndAspect(videoUrl, srcW, srcH);

            // Match Quest display refresh rate to video FPS and active 3D workload (72 Hz steady budget in 3D)
            UpdateDisplayRefreshRateForCurrentState();

            _temporalFilter.ResetHistory();
            _depthEstimator.ResetPendingInference();

            if (IsNative3DMode)
            {
                // Native 3D SBS/OU video: skip AI depth estimation and play directly at full framerate in VR 3D!
                _isPreparingVideo = false;
                _isBufferingDepth = false;
                _depthEstimator.IsPrebaking = false;
                _depthEstimator.CountInferenceInDisplayFps = false;
                _prebakeBackend?.Stop();
                BufferStatusText = $"3D Native ({_mainBackend.DecoderInfo})";
                if (_suspendedByLifecycle || _isShuttingDown)
                {
                    if (!_isShuttingDown && !_userPaused)
                        _mainWasPlayingBeforeSuspend = true;
                    _mainBackend.Pause();
                }
                else
                {
                    _mainBackend.Play();
                }
                return;
            }

            if (IsPrebufferActive)
            {
                // Hold main playback at frame 0 while lookahead pre-buffer fills!
                _isPreparingVideo = false;
                _isBufferingDepth = true;
                _depthEstimator.IsPrebaking = true;
                _depthEstimator.CountInferenceInDisplayFps = false;
                long totalFrames = _mainBackend.FrameCount;
                int targetCount = totalFrames > 0
                    ? (int)Mathf.Min(initialPrebufferFrames, Mathf.Max(1, totalFrames - 2))
                    : initialPrebufferFrames;
                _bufferTargetFrame = targetCount;
                _mainBackend.Pause();
                TryStartPrebakeDecoder();
            }
            else
            {
                _isPreparingVideo = false;
                _isBufferingDepth = false;
                _depthEstimator.IsPrebaking = false;
                _depthEstimator.CountInferenceInDisplayFps = true;
                BufferStatusText = $"Live ({_mainBackend.DecoderInfo})";
                if (_suspendedByLifecycle || _isShuttingDown)
                {
                    if (!_isShuttingDown && !_userPaused)
                        _mainWasPlayingBeforeSuspend = true;
                    _mainBackend.Pause();
                }
                else
                {
                    _mainBackend.Play();
                }
            }
        }

        private void ApplyAutoStereoAndAspect(string pathOrUrl, int srcW, int srcH)
        {
            string nameUpper = Path.GetFileNameWithoutExtension(pathOrUrl ?? "").ToUpperInvariant();
            float rawAspect = srcW / (float)Mathf.Max(1, srcH);

            if (nameUpper.Contains("HSBS") || nameUpper.Contains("_SBS") || nameUpper.Contains(" SBS") ||
                nameUpper.Contains("3D-SBS") || nameUpper.Contains("3DSBS") || nameUpper.Contains(".SBS"))
            {
                viewMode = StereoViewMode.VR_Native_SBS;
                // Full-SBS (e.g. 3840x1080) has ~3.55 aspect -> per-eye is rawAspect * 0.5; Half-SBS (1920x1080) is 16:9
                float eyeAspect = rawAspect > 2.6f ? rawAspect * 0.5f : rawAspect;
                _curvedScreen?.SetAspectRatio(eyeAspect);
            }
            else if (nameUpper.Contains("_OU") || nameUpper.Contains(" OU") || nameUpper.Contains("3D-OU") ||
                     nameUpper.Contains("_TB") || nameUpper.Contains("3D-TB") || nameUpper.Contains("TAB") ||
                     nameUpper.Contains("OVER-UNDER") || nameUpper.Contains("TOP-BOTTOM"))
            {
                viewMode = StereoViewMode.VR_Native_OU;
                // Full-OU (e.g. 1920x2160) has ~0.88 aspect -> per-eye is rawAspect * 2; Half-OU (1920x1080) is 16:9
                float eyeAspect = rawAspect < 1.1f ? rawAspect * 2.0f : rawAspect;
                _curvedScreen?.SetAspectRatio(eyeAspect);
            }
            else
            {
                // Standard 2D video: use AI 2D-to-3D VR Stereo if we were previously in a native 3D mode
                if (IsNative3DMode)
                    viewMode = StereoViewMode.VR_Stereo;
                _curvedScreen?.SetAspectRatio(rawAspect);
            }

            ApplyShaderParameters();
        }

        private void ApplyPrebakeSpeedIfChanged(float speed)
        {
            if (_prebakeBackend == null) return;
            float clamped = Mathf.Clamp(speed, 0.5f, 3.0f);
            if (Mathf.Abs(clamped - _appliedPrebakeSpeed) > 0.03f)
            {
                _appliedPrebakeSpeed = clamped;
                _prebakeBackend.SetPlaybackSpeed(clamped);
            }
        }

        private float ComputeAdaptiveLookaheadSpeed(bool isInitialBuf, int framesAhead, float fps)
        {
            if (isInitialBuf)
                return 3.0f;

            float safeFps = fps > 1f ? fps : 30f;
            float secAhead = framesAhead / safeFps;

            // Keep building buffer lead smoothly & visibly all the way up to maxAheadFrames (+60s @ 30fps)!
            if (secAhead < 3.0f) return 2.25f;
            if (secAhead < 10.0f) return 1.85f;
            if (secAhead < 30.0f) return 1.50f;
            return 1.30f;
        }

        private static int ComputeSafeMaxGapFrames(float fps)
        {
            float safeFps = fps > 1f ? fps : 30f;
            // ~0.9s interpolation tolerance so 60fps videos never false-miss during fast lookahead
            return Mathf.Clamp(Mathf.RoundToInt(safeFps * 0.9f), 26, 60);
        }

        private void OnPrebakePrepared()
        {
            _prebakePrepared = true;
            _prebakeFailed = false;
            _prebakeStallTimer = 0f;
            _appliedPrebakeSpeed = -1f;
            _prebakePlayRetryTimer = 0f;

            if (_isBrowserMode)
            {
                if (_browserBgUpgradePreparing && _prebakeBackend != null)
                {
                    // Seamless background upgrade into Tier 1 Continuous Media3 Lookahead (zero playback pause!)
                    _browserBgUpgradePreparing = false;
                    _browserVideoFps = _prebakeBackend.FrameRate > 1f ? _prebakeBackend.FrameRate : 30f;
                    long curFrame = ComputeBrowserVideoFrame(_browserBackend.VideoPositionMs);
                    long startAhead = curFrame + 20;
                    _prebakeReachedEnd = false;
                    _pendingPrebakeFrameIndex = -1;
                    _lastPrebakeSubmittedFrame = -1;
                    _browserCacheMode = BrowserFullscreenCacheMode.Media3Playing;
                    _depthEstimator.IsPrebaking = false;
                    _depthEstimator.CountInferenceInDisplayFps = false;

                    _prebakeBackend.SeekToFrame(startAhead);
                    ApplyPrebakeSpeedIfChanged(2.0f);
                    _prebakeBackend.Play();
                    Debug.Log($"[Quest2DTo3D] Upgraded browser fullscreen seamlessly to continuous Media3 lookahead at frame {startAhead}.");
                    return;
                }

                if (_browserCacheMode == BrowserFullscreenCacheMode.Media3Preparing && _prebakeBackend != null)
                {
                    _browserVideoFps = _prebakeBackend.FrameRate > 1f ? _prebakeBackend.FrameRate : 30f;
                    _browserStartFrame = ComputeBrowserVideoFrame(_browserBurstReturnPosMs);
                    long totalFrames = _prebakeBackend.FrameCount;
                    long target = _browserStartFrame + initialPrebufferFrames;
                    if (totalFrames > 0)
                        target = Math.Min(target, Math.Max(_browserStartFrame + 1, totalFrames - 2));
                    _bufferTargetFrame = target;

                    _browserCacheMode = BrowserFullscreenCacheMode.Media3Buffering;
                    _browserCacheTimer = 0f;
                    _browserShowedFirstPreview = false;
                    _depthEstimator.IsPrebaking = true;
                    _depthEstimator.CountInferenceInDisplayFps = false;

                    _prebakeBackend.SeekToFrame(_browserStartFrame);
                    ApplyPrebakeSpeedIfChanged(3.0f);
                    _prebakeBackend.Play();
                    Debug.Log($"[Quest2DTo3D] Browser fullscreen Media3 lookahead prepared (fps={_browserVideoFps:F1}, startFrame={_browserStartFrame}).");
                }
                return;
            }

            TryStartPrebakeDecoder();
        }

        private void OnPrebakeEndReached()
        {
            _prebakeReachedEnd = true;
            _prebakeBackend?.Pause();
            if (_isBrowserMode)
            {
                if (_browserCacheMode == BrowserFullscreenCacheMode.Media3Buffering)
                    FinishBrowserMedia3BufferingAndResume();
                return;
            }
            if (_isBufferingDepth)
                FinishBufferingAndResumePlayback();
        }

        private void OnPrebakeError(string message)
        {
            if (_isBrowserMode)
            {
                string curUrl = _browserBackend != null ? _browserBackend.GetBestPrebakeStreamUrl() : "";
                if (!string.IsNullOrEmpty(curUrl))
                    _failedBrowserStreamUrl = curUrl;

                _prebakeBackend?.Stop();
                _prebakePrepared = false;
                _appliedPrebakeSpeed = -1f;

                if (_browserBgUpgradePreparing)
                {
                    _browserBgUpgradePreparing = false;
                    Debug.LogWarning($"[Quest2DTo3D] Background browser Media3 upgrade failed ({message}); staying in current mode.");
                    return;
                }

                Debug.LogWarning($"[Quest2DTo3D] Browser Media3 lookahead unavailable ({message}); switching to in-browser MSE Twin Lookahead.");
                StartBrowserTwinLookahead();
                return;
            }
            Debug.LogWarning($"[Quest2DTo3D] Prebake decoder fallback to Live mode: {message}");
            FallbackToLiveMode();
        }

        private void TryStartPrebakeDecoder()
        {
            if (!_mainPrepared || !_prebakePrepared || !IsPrebufferActive)
                return;

            // Run at 3.0x during initial buffer so playback starts almost immediately, then 2.0x to build lead!
            ApplyPrebakeSpeedIfChanged(_isBufferingDepth ? 3.0f : 2.0f);
            _prebakeBackend.Play();
        }

        private void FallbackToLiveMode()
        {
            _prebakeFailed = true;
            _isBufferingDepth = false;
            _pendingPrebakeFrameIndex = -1;
            _appliedPrebakeSpeed = -1f;
            _depthEstimator.IsPrebaking = false;
            _depthEstimator.CountInferenceInDisplayFps = true;
            _prebakeBackend?.Stop();
            BufferStatusText = $"Live ({_mainBackend?.DecoderInfo ?? "Media3"})";

            if (_mainPrepared && !_isDemoMode && !_userPaused && _mainBackend != null && !_mainBackend.IsPlaying)
            {
                if (_suspendedByLifecycle || _isShuttingDown)
                {
                    if (!_isShuttingDown)
                        _mainWasPlayingBeforeSuspend = true;
                }
                else
                {
                    _mainBackend.Play();
                }
            }
        }

        private void FinishBufferingAndResumePlayback()
        {
            _isBufferingDepth = false;
            _depthEstimator.IsPrebaking = false; // Switch back to smooth chunked mode for background pre-bake
            if (_prebakeBackend != null && _prebakePrepared && !_prebakeReachedEnd)
                ApplyPrebakeSpeedIfChanged(1.85f);
            if (!_userPaused && _mainPrepared && _mainBackend != null && !_mainBackend.IsPlaying)
            {
                if (_suspendedByLifecycle || _isShuttingDown)
                {
                    if (!_isShuttingDown)
                        _mainWasPlayingBeforeSuspend = true;
                }
                else
                {
                    _mainBackend.Play();
                }
            }
        }

        private bool ShouldBypassPrebufferForNativeLiteRT()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return _depthEstimator != null && _depthEstimator.IsUsingNativeLiteRT;
#else
            return false;
#endif
        }

        private bool IsPrebufferActive =>
            enableLookaheadPrebuffer &&
            !ShouldBypassPrebufferForNativeLiteRT() &&
            !_isDemoMode && !_isBrowserMode && !_prebakeFailed && !IsDepthBypassed;

        private bool IsBrowserCacheWriteActive =>
            _isBrowserMode && !IsDepthBypassed &&
            (_browserCacheMode == BrowserFullscreenCacheMode.Media3Buffering ||
             _browserCacheMode == BrowserFullscreenCacheMode.Media3Playing ||
             _browserCacheMode == BrowserFullscreenCacheMode.TwinLookaheadBuffering ||
             _browserCacheMode == BrowserFullscreenCacheMode.TwinLookaheadPlaying ||
             _browserCacheMode == BrowserFullscreenCacheMode.BurstBuffering);

        private void OnVideoError(string message)
        {
            _isPreparingVideo = false;
            Debug.LogError($"[Quest2DTo3D] Video playback error: {message}");
            EnterIdleBlackScreen();
        }

        private static void ClearRenderTextureToBlack(RenderTexture rt)
        {
            if (rt == null) return;
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            GL.Clear(true, true, Color.black);
            RenderTexture.active = prev;
        }

        private void CreateOrResizeVideoRT(int width, int height, bool allowMips = true)
        {
            // Disable mipmaps in Browser Mode and when OpenXR Composition Layer already handles swapchain mipmaps
            // (eliminates an 11-level GPU mipmap rebuild on every video frame!).
            bool useMips = allowMips;
            width = Mathf.Min(width, 1920);
            height = Mathf.Min(height, 1080);
            if (_videoRT != null && _videoRT.width == width && _videoRT.height == height && _videoRT.useMipMap == useMips)
                return;

            // CRITICAL for Android Vulkan: detach VideoPlayer BEFORE releasing the RenderTexture!
            if (_mainBackend != null)
                _mainBackend.TargetTexture = null;
            if (_browserBackend != null)
                _browserBackend.TargetTexture = null;
            if (_videoPlayer != null)
                _videoPlayer.targetTexture = null;

            if (_videoRT != null)
            {
                _videoRT.Release();
                Destroy(_videoRT);
            }

            _videoRT = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
            {
                filterMode = useMips ? FilterMode.Trilinear : FilterMode.Bilinear,
                anisoLevel = useMips ? 8 : 2,
                useMipMap = useMips,
                autoGenerateMips = useMips,
                mipMapBias = 0f,
                wrapMode = TextureWrapMode.Clamp,
                name = $"VideoSourceRT_{width}x{height}"
            };
            _videoRT.Create();
            ClearRenderTextureToBlack(_videoRT);

            if (_mainBackend != null)
                _mainBackend.TargetTexture = _videoRT;
            if (_browserBackend != null)
                _browserBackend.TargetTexture = _videoRT;
            if (stereoMaterial != null)
                stereoMaterial.SetTexture(MainTexId, _videoRT);
            _compositionLayer?.MarkContentDirty();
        }

        private void UpdateMediaSpatialAudio()
        {
            if (_isShuttingDown || _suspendedByLifecycle)
                return;

            if (_beachEnvironment == null)
                _beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();

            bool spatialEnabled = _beachEnvironment == null || _beachEnvironment.IsSpatialSoundEnabled;

            if (!spatialEnabled)
            {
                if (!_hasSentSpatialAudio || _lastSentSpatialEnabled)
                {
                    _hasSentSpatialAudio = true;
                    _lastSentSpatialEnabled = false;
                    _lastSentPanCenter = 0f;
                    _lastSentRearShadow = 0f;
                    _lastSentLL = 1f;
                    _lastSentRR = 1f;
                    _mainBackend?.SetSpatialStereo(false, 1f, 0f, 0f, 1f, 0f, 0f);
                    if (_isBrowserMode)
                        _browserBackend?.SetSpatialStereo(false, 1f, 0f, 0f, 1f);
                }
                return;
            }

            if (_cachedMainCamera == null || !_cachedMainCamera.isActiveAndEnabled)
                _cachedMainCamera = Camera.main;
            Camera cam = _cachedMainCamera;
            if (cam == null || _curvedScreen == null)
                return;

            Transform head = cam.transform;
            Transform screen = _curvedScreen.transform;

            Vector3 centerPos = screen.position;
            Vector3 toCenter = centerPos - head.position;
            float centerDist = toCenter.magnitude;
            Vector3 dirCenter = centerDist > 0.01f ? (toCenter / centerDist) : head.forward;

            float panCenter = Mathf.Clamp(Vector3.Dot(dirCenter, head.right), -1f, 1f);
            float frontCenter = Mathf.Clamp(Vector3.Dot(dirCenter, head.forward), -1f, 1f);
            float stereoAxis = Mathf.Clamp(Vector3.Dot(screen.right, head.right), -1f, 1f);

            float halfSpan = Mathf.Clamp(_curvedScreen.CurrentScale * 1.85f, 0.8f, 6.0f);
            Vector3 dirL = (centerPos - screen.right * halfSpan - head.position).normalized;
            Vector3 dirR = (centerPos + screen.right * halfSpan - head.position).normalized;

            float rawPanL = Mathf.Clamp(Vector3.Dot(dirL, head.right), -1f, 1f);
            float rawPanR = Mathf.Clamp(Vector3.Dot(dirR, head.right), -1f, 1f);

            // Preserve crisp L/R cinema separation looking straight ahead while rotating continuously across 360 degrees
            float panL = Mathf.Clamp(rawPanL - 0.48f * stereoAxis, -1f, 1f);
            float panR = Mathf.Clamp(rawPanR + 0.48f * stereoAxis, -1f, 1f);

            float thetaL = (panL + 1f) * (Mathf.PI * 0.25f);
            float thetaR = (panR + 1f) * (Mathf.PI * 0.25f);

            float rearT = Mathf.Clamp01((0.15f - frontCenter) / 1.0f);
            float rearShadow = rearT * rearT * (3f - 2f * rearT) * 0.72f;
            float rearGain = Mathf.Lerp(1f, 0.78f, rearShadow);
            float distGain = Mathf.Clamp(1f / (1f + 0.010f * Mathf.Max(0f, centerDist - 2.5f)), 0.76f, 1f);
            float gain = rearGain * distGain;

            float ll = Mathf.Cos(thetaL) * gain;
            float lr = Mathf.Sin(thetaL) * gain;
            float rl = Mathf.Cos(thetaR) * gain;
            float rr = Mathf.Sin(thetaR) * gain;

            bool changed = !_hasSentSpatialAudio || !_lastSentSpatialEnabled ||
                           Mathf.Abs(panCenter - _lastSentPanCenter) > 0.008f ||
                           Mathf.Abs(rearShadow - _lastSentRearShadow) > 0.01f ||
                           Mathf.Abs(ll - _lastSentLL) > 0.008f ||
                           Mathf.Abs(rr - _lastSentRR) > 0.008f;

            if (!changed)
                return;

            _hasSentSpatialAudio = true;
            _lastSentSpatialEnabled = true;
            _lastSentPanCenter = panCenter;
            _lastSentRearShadow = rearShadow;
            _lastSentLL = ll;
            _lastSentRR = rr;

            if (_isBrowserMode)
            {
                _browserBackend?.SetSpatialStereo(true, ll, lr, rl, rr);
            }
            else
            {
                _mainBackend?.SetSpatialStereo(true, ll, lr, rl, rr, panCenter, rearShadow);
            }
        }

        private void Update()
        {
            UserPreferences.FlushIfDue(Time.unscaledTime);

            _vrFrameCounter++;
            _fpsSampleTimer += Time.unscaledDeltaTime;
            if (_fpsSampleTimer >= 0.75f)
            {
                MeasuredVrFps = _vrFrameCounter / _fpsSampleTimer;
                MeasuredVideoFps = _videoFrameCounter / _fpsSampleTimer;
                _vrFrameCounter = 0;
                _videoFrameCounter = 0;
                _fpsSampleTimer = 0f;
            }

            if (_pendingPrebakeFrameIndex >= 0)
            {
                _pendingPrebakeTimer += Time.unscaledDeltaTime;
                if (_pendingPrebakeTimer >= 0.65f)
                {
                    _pendingPrebakeFrameIndex = -1;
                    _pendingPrebakeTimer = 0f;
                }
            }
            else
            {
                _pendingPrebakeTimer = 0f;
            }

            if (!_appliedFoveation && XRSettings.isDeviceActive)
                ApplyFoveatedRenderingLevel();

            if (_isIdleBlackScreen)
            {
                if (_frameSmoother != null)
                    _frameSmoother.IsActiveForPlayback = false;
                return;
            }

            // Advance motion-compensated frame smoother phase & VR GPU budget monitor once per VR frame
            if (_frameSmoother != null)
            {
                float targetDisplayHz = QuestDisplayRefreshRateFeature.Instance != null
                    ? QuestDisplayRefreshRateFeature.Instance.ActiveTargetRefreshRate
                    : 72f;
                bool activeVideoPlayback =
                    (!_isBrowserMode && !_isDemoMode && !_isPreparingVideo && !_isBufferingDepth && _mainBackend != null && _mainBackend.IsPlaying)
                    || (_isBrowserMode && _browserBackend != null && _browserBackend.IsFullscreenVideo && !_browserBackend.IsVideoPaused);
                _frameSmoother.EnableMotionSmoothing = enableSmoothMotionPlayback;
                _frameSmoother.IsActiveForPlayback = activeVideoPlayback;
                _frameSmoother.AdvanceVrFrame(Time.unscaledDeltaTime, targetDisplayHz);
                if (_compositionLayer != null && _compositionLayer.IsHardwareLayerActive)
                    _frameSmoother.ReleaseFallbackResources();
            }

            UpdateMediaSpatialAudio();

            if (_isBrowserMode)
            {
                UpdateBrowserPlayback();
                return;
            }

            // Always pump Media3 state & frame uploads even during prepare/buffering
            bool mainUploaded = false;
            if (!_isDemoMode)
            {
                if (_mainBackend != null)
                {
                    // Skip redundant 1080p Graphics.Blit + mipmap generation when the OpenXR hardware
                    // Composition Layer is active (it already generates mipmaps on its eye textures).
                    _mainBackend.DirectBindVideoTexture = _compositionLayer != null && _compositionLayer.IsHardwareLayerActive;
                    mainUploaded = _mainBackend.Tick();
                }
                if (mainUploaded)
                {
                    _videoFrameCounter++;
                    float vidFps = _mainBackend != null && _mainBackend.FrameRate > 1f ? _mainBackend.FrameRate : 30f;
                    if (!_isPreparingVideo && !_isBufferingDepth && _mainBackend != null && _mainBackend.IsPlaying)
                        _compositionLayer?.MarkVideoFrameDirty(vidFps, _pendingSceneCutSnap);
                    else
                        _compositionLayer?.MarkContentDirty();
                }
                if (_prebakeBackend != null && ((_isPreparingVideo && enableLookaheadPrebuffer) || (IsPrebufferActive && !_prebakeReachedEnd)))
                {
                    _prebakeBackend.Tick();
                }
            }

            if (_isPreparingVideo)
                return;

            // Non-hardware-layer fallback (Unity Editor / Desktop MeshRenderer): smooth video frames directly
            bool useFallbackSmoother = _frameSmoother != null
                && _frameSmoother.EnableMotionSmoothing
                && _frameSmoother.IsActiveForPlayback
                && (_compositionLayer == null || !_compositionLayer.IsHardwareLayerActive);
            if (useFallbackSmoother && !_isDemoMode && _mainBackend != null)
            {
                Texture rawTex = _mainBackend.DisplayTexture != null ? _mainBackend.DisplayTexture : _videoRT;
                if (rawTex != null && stereoMaterial != null)
                {
                    float vidFps = _mainBackend.FrameRate > 1f ? _mainBackend.FrameRate : 30f;
                    bool isNewFallbackFrame = mainUploaded;
#if !UNITY_ANDROID || UNITY_EDITOR
                    long fallbackFrame = _mainBackend.Frame;
                    if (fallbackFrame >= 0 && fallbackFrame != _lastProcessedFrame)
                        isNewFallbackFrame = true;
#endif
                    RenderTexture smoothedFallback = _frameSmoother.CaptureAndInterpolateFallback(rawTex, isNewFallbackFrame, vidFps, _pendingSceneCutSnap);
                    if (smoothedFallback != null)
                        stereoMaterial.SetTexture(MainTexId, smoothedFallback);
                }
            }

            if (_isDemoMode)
            {
                if (!_isDemoPaused && _demoMaterial != null && _videoRT != null)
                {
                    _demoTime += Time.deltaTime;
                    _demoMaterial.SetFloat(DemoTimeId, _demoTime);
                    Graphics.Blit(null, _videoRT, _demoMaterial);
                    _compositionLayer?.MarkContentDirty();
                    if (!IsDepthBypassed)
                        _depthEstimator.SubmitVideoFrame(_videoRT);
                }
                if (!IsDepthBypassed)
                    UpdateDynamicConvergence();
                return;
            }

            if (IsDepthBypassed)
            {
                if (!useFallbackSmoother && mainUploaded && stereoMaterial != null && _mainBackend != null && _mainBackend.DisplayTexture != null)
                    stereoMaterial.SetTexture(MainTexId, _mainBackend.DisplayTexture);
                return;
            }

            if (IsPrebufferActive)
            {
                UpdatePrebufferedPlayback();
            }
            else if (_mainBackend != null && (_mainBackend.IsPlaying || _mainBackend.HasPairedDepthThisTick))
            {
                Texture displayTex = _mainBackend.DisplayTexture != null ? _mainBackend.DisplayTexture : _videoRT;
                if (!useFallbackSmoother && mainUploaded && stereoMaterial != null && displayTex != null)
                    stereoMaterial.SetTexture(MainTexId, displayTex);

                long curFrame = _mainBackend.Frame;
                if (_mainBackend.HasPairedDepthThisTick && _mainBackend.PairedDepthTexture != null)
                {
                    // Zero-drop paired / async-completed LiteRT GPU depth path (delivers up to 60 FPS!)
                    if (mainUploaded)
                        _lastProcessedFrame = curFrame;
                    _depthEstimator.ReportDeliveredDepthFrame();
                    float[] preSampledGrid = _mainBackend.HasPairedDepthGridThisTick ? _mainBackend.PairedDepthGrid16x9 : null;
                    HandlePairedDepthReady(_mainBackend.PairedDepthTexture, displayTex, preSampledGrid, skipGpuReadback: _depthEstimator.IsUsingNativeLiteRT);
                    string rtLabel = _depthEstimator.ActiveBackendLabel;
                    if (!string.Equals(rtLabel, _lastRtBackendLabel, StringComparison.Ordinal))
                    {
                        _lastRtBackendLabel = rtLabel;
                        BufferStatusText = $"RT {rtLabel}";
                    }
                }
                else if (_mainBackend.IsUsingMedia3 && _depthEstimator.IsUsingNativeLiteRT)
                {
                    // On Android Media3 + LiteRT, paired depth runs continuously on the native EGL/LiteRT thread.
                    // If a 60fps RGB frame arrived while LiteRT adaptively paced depth, re-project the latest
                    // depth map onto the fresh RGB edges so moving silhouettes glide smoothly without stalling!
                    if (mainUploaded)
                    {
                        _lastProcessedFrame = curFrame;
                        // Under VR GPU pressure, skip redundant RGB-only depth reprojection to keep video smooth
                        bool allowExtraDepthPass = _frameSmoother == null || !_frameSmoother.IsGpuThrottled;
                        if (allowExtraDepthPass && _mainBackend.PairedDepthTexture != null && displayTex != null && stereoMaterial != null)
                        {
                            RenderTexture smoothed = _temporalFilter.Process(_mainBackend.PairedDepthTexture, displayTex);
                            stereoMaterial.SetTexture(DepthTexId, smoothed);
                        }
                    }
                }
                else if (_mainBackend.IsPlaying && ((curFrame > 0 && curFrame != _lastProcessedFrame) || (mainUploaded && !_depthEstimator.IsBusy)))
                {
                    _lastProcessedFrame = curFrame;
                    _depthEstimator.SubmitVideoFrame(_videoRT);
                    string rtLabel = _depthEstimator.ActiveBackendLabel;
                    if (!string.Equals(rtLabel, _lastRtBackendLabel, StringComparison.Ordinal))
                    {
                        _lastRtBackendLabel = rtLabel;
                        BufferStatusText = $"RT {rtLabel}";
                    }
                }
            }

            UpdateDynamicConvergence();
        }

        private void UpdateBrowserPlayback()
        {
            if (_browserBackend == null)
                return;

            // Skip redundant full-res Graphics.Blit + mipmap generation when OpenXR Composition Layer is active
            _browserBackend.DirectBindVideoTexture = _compositionLayer != null && _compositionLayer.IsHardwareLayerActive;
            bool browserUploaded = _browserBackend.Tick();
            if (browserUploaded)
            {
                _browserNeedsDepth = true;
                if (_browserBackend.IsFullscreenVideo && !_browserBackend.IsVideoPaused)
                    _compositionLayer?.MarkVideoFrameDirty(_browserVideoFps);
                else
                    _compositionLayer?.MarkContentDirty();
                _videoFrameCounter++;
            }

            // Pump Media3 lookahead decoder whenever browser fullscreen Tier-1 caching or bg upgrade is active
            if (_browserCacheMode == BrowserFullscreenCacheMode.Media3Preparing ||
                _browserCacheMode == BrowserFullscreenCacheMode.Media3Buffering ||
                _browserCacheMode == BrowserFullscreenCacheMode.Media3Playing ||
                _browserBgUpgradePreparing)
            {
                _prebakeBackend?.Tick();
            }

            // Enforce fullscreen-only 3D for web streams:
            //   - Normal browsing is always flat 2D (zero depth GPU cost, crisp web UI).
            //   - Entering HTML5 fullscreen automatically enables 3D + lookahead caching (MSE Twin / Media3),
            //     falling back to realtime low-res model only if web stream blocks lookahead access.
            bool isFullNow = _browserBackend.IsFullscreenVideo;
            if (isFullNow && !_wasBrowserFullscreen)
            {
                _wasBrowserFullscreen = true;
                _browserManualStereoOverride = false;
                _compositionLayer?.ResetSmoothingHistory();
                if (viewMode == StereoViewMode.VR_Flat_2D)
                {
                    viewMode = StereoViewMode.VR_Stereo;
                    _browserNeedsDepth = true;
                }
                ApplyShaderParameters();
                UpdateDisplayRefreshRateForCurrentState();
                if (enableWebLookaheadPrebuffer && !IsDepthBypassed)
                    BeginBrowserFullscreenCaching();
            }
            else if (!isFullNow && _wasBrowserFullscreen)
            {
                _wasBrowserFullscreen = false;
                _browserManualStereoOverride = false;
                _compositionLayer?.ResetSmoothingHistory();
                CancelBrowserFullscreenCaching(restoreVideoIfBursted: true);
                if (viewMode != StereoViewMode.VR_Flat_2D)
                {
                    viewMode = StereoViewMode.VR_Flat_2D;
                    ApplyShaderParameters();
                }
                UpdateDisplayRefreshRateForCurrentState();
            }
            else if (!isFullNow && !_browserManualStereoOverride && viewMode != StereoViewMode.VR_Flat_2D)
            {
                // Keep normal browsing flat 2D by default unless the user explicitly toggled 3D on
                viewMode = StereoViewMode.VR_Flat_2D;
                ApplyShaderParameters();
            }

            string rawTitle = _browserBackend.PageTitle ?? "";
            if (!string.Equals(rawTitle, _lastBrowserPageTitle, StringComparison.Ordinal) || string.IsNullOrEmpty(CurrentSourceName))
            {
                _lastBrowserPageTitle = rawTitle;
                string title = string.IsNullOrWhiteSpace(rawTitle) ? "Browser" : rawTitle;
                if (title.Length > 26)
                    title = title.Substring(0, 25) + "…";
                CurrentSourceName = $"Web: {title}";
            }

            Texture browserDisplayTex = _browserBackend.DisplayTexture != null ? _browserBackend.DisplayTexture : _videoRT;

            if (IsDepthBypassed)
            {
                if (_browserCacheMode != BrowserFullscreenCacheMode.None)
                    CancelBrowserFullscreenCaching(restoreVideoIfBursted: true);

                if (stereoMaterial != null && browserDisplayTex != null)
                    stereoMaterial.SetTexture(MainTexId, browserDisplayTex);

                string bypassKey = viewMode == StereoViewMode.VR_Flat_2D ? "2DWeb" : "3DNativeWeb";
                if (!string.Equals(_lastBrowserStatusKey, bypassKey, StringComparison.Ordinal))
                {
                    _lastBrowserStatusKey = bypassKey;
                    BufferStatusText = viewMode == StereoViewMode.VR_Flat_2D
                        ? $"2D Web ({_browserBackend.BackendLabel})"
                        : $"3D Native Web ({_browserBackend.BackendLabel})";
                }
                return;
            }

            // Fullscreen video lookahead depth caching (disabled by default for web so fullscreen uses live paired depth)
            if (isFullNow && enableWebLookaheadPrebuffer && _browserCacheMode != BrowserFullscreenCacheMode.None &&
                _browserCacheMode != BrowserFullscreenCacheMode.LiveFallback)
            {
                UpdateBrowserFullscreenCaching(browserUploaded);
                UpdateDynamicConvergence();
                return;
            }

            // While in fullscreen LiveFallback, keep watching for a newly available stream URL to upgrade to Tier-1 Media3!
            if (isFullNow && enableWebLookaheadPrebuffer && _browserCacheMode == BrowserFullscreenCacheMode.LiveFallback)
            {
                TryBackgroundUpgradeBrowserToMedia3();
            }

            if (_browserBackend.IsLoading && _browserBackend.LoadProgress < 100)
            {
                string loadKey = $"Load{_browserBackend.LoadProgress}";
                if (!string.Equals(_lastBrowserStatusKey, loadKey, StringComparison.Ordinal))
                {
                    _lastBrowserStatusKey = loadKey;
                    BufferStatusText = $"Loading {_browserBackend.LoadProgress}%";
                }
            }
            else
            {
                string liveKey = isFullNow ? "FullVid" : "Live";
                if (!string.Equals(_lastBrowserStatusKey, liveKey, StringComparison.Ordinal))
                {
                    _lastBrowserStatusKey = liveKey;
                    BufferStatusText = isFullNow
                        ? $"3D FullVid ({_browserBackend.BackendLabel})"
                        : $"3D Live ({_browserBackend.BackendLabel})";
                }
            }

            if (stereoMaterial != null && browserDisplayTex != null)
                stereoMaterial.SetTexture(MainTexId, browserDisplayTex);

            if (_browserBackend.HasPairedDepthThisTick && _browserBackend.PairedDepthTexture != null)
            {
                // Zero-drop paired / async-completed LiteRT GPU depth path (delivers up to 60 FPS!)
                _browserNeedsDepth = false;
                _depthEstimator.ReportDeliveredDepthFrame();
                float[] preSampledGrid = _browserBackend.HasPairedDepthGridThisTick ? _browserBackend.PairedDepthGrid16x9 : null;
                HandlePairedDepthReady(_browserBackend.PairedDepthTexture, browserDisplayTex, preSampledGrid, skipGpuReadback: _depthEstimator.IsUsingNativeLiteRT);
                if (!(_browserBackend.IsLoading && _browserBackend.LoadProgress < 100))
                {
                    string rtLabel = _depthEstimator.ActiveBackendLabel;
                    if (!string.Equals(_lastBrowserStatusKey, rtLabel, StringComparison.Ordinal))
                    {
                        _lastBrowserStatusKey = rtLabel;
                        BufferStatusText = $"Web RT {rtLabel}";
                    }
                }
            }
            else if (_browserBackend.IsHardwarePairedDepthActive && _depthEstimator.IsUsingNativeLiteRT && _browserBackend.PairedDepthTexture != null)
            {
                // On Quest Android WebView + LiteRT, paired depth runs continuously on the native EGL/LiteRT thread.
                // Re-project latest depth onto fresh RGB edges whenever a paced 60fps RGB frame arrives.
                _browserNeedsDepth = false;
                if (browserUploaded && browserDisplayTex != null && stereoMaterial != null)
                {
                    RenderTexture smoothed = _temporalFilter.Process(_browserBackend.PairedDepthTexture, browserDisplayTex);
                    stereoMaterial.SetTexture(DepthTexId, smoothed);
                    _depthEstimator.ReportDeliveredDepthFrame();
                }
            }
            else if (_browserNeedsDepth && browserDisplayTex != null && !_depthEstimator.IsBusy)
            {
                if (_depthEstimator.SubmitVideoFrame(browserDisplayTex))
                    _browserNeedsDepth = false;
            }

            UpdateDynamicConvergence();
        }

        private long ComputeBrowserVideoFrame(long positionMs)
        {
            float fps = _browserVideoFps > 1f ? _browserVideoFps : 30f;
            return Math.Max(0L, (long)Math.Round((Math.Max(0L, positionMs) / 1000.0) * fps));
        }

        private void EnsureFrozenBrowserRT()
        {
            if (_videoRT == null) return;
            if (_frozenBrowserRT != null && _frozenBrowserRT.width == _videoRT.width && _frozenBrowserRT.height == _videoRT.height)
                return;

            if (_frozenBrowserRT != null)
            {
                _frozenBrowserRT.Release();
                Destroy(_frozenBrowserRT);
            }

            _frozenBrowserRT = new RenderTexture(_videoRT.width, _videoRT.height, 0, RenderTextureFormat.ARGB32)
            {
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8,
                useMipMap = true,
                autoGenerateMips = true,
                mipMapBias = 0f,
                wrapMode = TextureWrapMode.Clamp,
                name = $"FrozenBrowserRT_{_videoRT.width}x{_videoRT.height}"
            };
            _frozenBrowserRT.Create();
        }

        private void BeginBrowserFullscreenCaching()
        {
            CancelBrowserFullscreenCaching(restoreVideoIfBursted: false);
            _browserCacheMode = BrowserFullscreenCacheMode.WaitingMetadata;
            _browserCacheTimer = 0f;
            _browserVideoFps = 30f;
            _browserUserPaused = false;
            _lastProcessedFrame = -1;
            _pendingPrebakeFrameIndex = -1;
            _lastPrebakeSubmittedFrame = -1;
            _browserLastBurstSubmittedFrame = -1;
            _browserShowedFirstPreview = false;
            BufferStatusText = "Buffering 3D: 0%";
        }

        private void StartBrowserMedia3Lookahead(string streamUrl)
        {
            _depthCache.Clear();
            ResetAutoConvergenceState();
            _temporalFilter.ResetHistory();
            _depthEstimator.ReloadCurrentModel();

            _browserWasPlayingBeforeBuffer = !_browserBackend.IsVideoPaused;
            _browserBurstReturnPosMs = _browserBackend.VideoPositionMs;
            _browserStartFrame = ComputeBrowserVideoFrame(_browserBurstReturnPosMs);
            _prebakePrepared = false;
            _prebakeFailed = false;
            _prebakeReachedEnd = false;
            _prebakeStallTimer = 0f;
            _appliedPrebakeSpeed = -1f;
            _prebakePlayRetryTimer = 0f;
            _prebakeCatchupSeekCooldown = 0f;
            _pendingPrebakeFrameIndex = -1;
            _lastPrebakeSubmittedFrame = -1;
            _bgPrebakeCooldownFrames = 0;

            // Hold browser <video> paused at current position while initial lookahead frames buffer
            _browserBackend.SetActiveVideoPaused(true);

            _browserCacheMode = BrowserFullscreenCacheMode.Media3Preparing;
            _browserCacheTimer = 0f;
            BufferStatusText = "Buffering 3D: 0%";

            string ua = _browserBackend.GetActiveUserAgent();
            string cookie = _browserBackend.GetBestStreamCookie();
            string referer = _browserBackend.GetBestStreamReferer();
            _prebakeBackend?.Stop();
            _prebakeBackend?.PrepareWithHeaders(streamUrl, ua, cookie, referer);
        }

        private void FinishBrowserMedia3BufferingAndResume()
        {
            _browserCacheMode = BrowserFullscreenCacheMode.Media3Playing;
            _depthEstimator.IsPrebaking = false;
            _depthEstimator.CountInferenceInDisplayFps = false;
            if (_prebakeBackend != null && _prebakePrepared && !_prebakeReachedEnd)
                ApplyPrebakeSpeedIfChanged(1.85f);

            if (_browserWasPlayingBeforeBuffer && !_browserUserPaused)
                _browserBackend?.SetActiveVideoPaused(false);
        }

        private void TryBackgroundUpgradeBrowserToMedia3()
        {
            if (_browserBgUpgradePreparing || _prebakeBackend == null || _browserBackend == null || _browserBackend.IsVideoLive)
                return;

            _browserUpgradeCheckTimer += Time.unscaledDeltaTime;
            if (_browserUpgradeCheckTimer < 1.5f)
                return;
            _browserUpgradeCheckTimer = 0f;

            string streamUrl = _browserBackend.GetBestPrebakeStreamUrl();
            if (string.IsNullOrEmpty(streamUrl) ||
                streamUrl.Contains("googlevideo.com") ||
                string.Equals(streamUrl, _failedBrowserStreamUrl, StringComparison.Ordinal))
                return;

            _browserBgUpgradePreparing = true;
            _prebakePrepared = false;
            _appliedPrebakeSpeed = -1f;
            string ua = _browserBackend.GetActiveUserAgent();
            string cookie = _browserBackend.GetBestStreamCookie();
            string referer = _browserBackend.GetBestStreamReferer();
            _prebakeBackend.Stop();
            _prebakeBackend.PrepareWithHeaders(streamUrl, ua, cookie, referer);
        }

        private void StartBrowserTwinLookahead()
        {
            if (_browserBackend == null || !_browserBackend.IsFullscreenVideo || _browserBackend.IsVideoLive)
            {
                FallbackBrowserToLiveMode();
                return;
            }

            _prebakeBackend?.Stop();
            _prebakePrepared = false;
            _depthCache.Clear();
            ResetAutoConvergenceState();
            _temporalFilter.ResetHistory();
            _depthEstimator.ReloadCurrentModel();

            _browserVideoFps = 30f;
            _browserWasPlayingBeforeBuffer = !_browserBackend.IsVideoPaused;
            _browserBurstReturnPosMs = _browserBackend.VideoPositionMs;
            _browserStartFrame = ComputeBrowserVideoFrame(_browserBurstReturnPosMs);
            long totalFrames = _browserBackend.VideoDurationMs > 0 ? ComputeBrowserVideoFrame(_browserBackend.VideoDurationMs) : 0;
            long target = _browserStartFrame + initialPrebufferFrames;
            if (totalFrames > 0)
                target = Math.Min(target, Math.Max(_browserStartFrame + 1, totalFrames - 2));
            _bufferTargetFrame = target;

            _pendingPrebakeFrameIndex = -1;
            _lastPrebakeSubmittedFrame = -1;
            _browserShowedFirstPreview = false;
            _browserCacheTimer = 0f;
            _bgPrebakeCooldownFrames = 0;
            _lastSeenTwinResetVersion = _browserBackend.TwinResetVersion;

            // Hold main browser <video> paused briefly while MSE Twin Lookahead fills initial 3D depth frames
            _browserBackend.SetActiveVideoPaused(true);
            _browserBackend.StartTwinLookahead();

            _depthEstimator.IsPrebaking = true;
            _depthEstimator.CountInferenceInDisplayFps = false;
            _browserCacheMode = BrowserFullscreenCacheMode.TwinLookaheadBuffering;
            ApplyShaderParameters();
            BufferStatusText = "Buffering 3D: 0%";
            Debug.Log($"[Quest2DTo3D] Started in-browser MSE Twin Lookahead at frame {_browserStartFrame} (target={_bufferTargetFrame}).");
        }

        private void RestartBrowserTwinForModelSwitch()
        {
            if (_browserBackend == null || !_browserBackend.IsFullscreenVideo || _browserBackend.IsVideoLive)
            {
                FallbackBrowserToLiveMode();
                return;
            }

            // Preserve whether the video was playing (if we were already buffering, keep previous play intent!)
            if (_browserCacheMode != BrowserFullscreenCacheMode.TwinLookaheadBuffering)
                _browserWasPlayingBeforeBuffer = !_browserBackend.IsVideoPaused;

            _depthCache.Clear();
            ResetAutoConvergenceState();
            _temporalFilter.ResetHistory();
            _depthEstimator.ResetPendingInference();

            _browserBurstReturnPosMs = _browserBackend.VideoPositionMs;
            _browserStartFrame = ComputeBrowserVideoFrame(_browserBurstReturnPosMs);
            long totalFrames = _browserBackend.VideoDurationMs > 0 ? ComputeBrowserVideoFrame(_browserBackend.VideoDurationMs) : 0;
            long target = _browserStartFrame + initialPrebufferFrames;
            if (totalFrames > 0)
                target = Math.Min(target, Math.Max(_browserStartFrame + 1, totalFrames - 2));
            _bufferTargetFrame = target;

            _pendingPrebakeFrameIndex = -1;
            _lastPrebakeSubmittedFrame = -1;
            _lastProcessedFrame = -1;
            _browserShowedFirstPreview = false;
            _browserCacheTimer = 0f;
            _bgPrebakeCooldownFrames = 0;
            _lastSeenTwinResetVersion = _browserBackend.TwinResetVersion;

            // Keep the ALREADY-BUFFERED twin <video> alive and simply rewind it to mainT (zero MediaSource rebuild!)
            _browserBackend.SetActiveVideoPaused(true);
            _browserBackend.SeekTwinLookaheadToMain();

            _depthEstimator.IsPrebaking = true;
            _depthEstimator.CountInferenceInDisplayFps = false;
            _browserCacheMode = BrowserFullscreenCacheMode.TwinLookaheadBuffering;
            BufferStatusText = "Buffering 3D: 0%";
            Debug.Log($"[Quest2DTo3D] Re-caching MSE Twin Lookahead with new model at frame {_browserStartFrame}.");
        }

        private void FinishBrowserTwinBufferingAndResume()
        {
            _browserCacheMode = BrowserFullscreenCacheMode.TwinLookaheadPlaying;
            _depthEstimator.IsPrebaking = false;
            _depthEstimator.CountInferenceInDisplayFps = false;
            _lastProcessedFrame = -1;

            if (_browserWasPlayingBeforeBuffer && !_browserUserPaused)
                _browserBackend?.SetActiveVideoPaused(false);
        }

        private void StartBrowserBurstPreScan()
        {
            if (_browserBackend == null || !_browserBackend.IsFullscreenVideo || _browserBackend.IsVideoLive)
            {
                FallbackBrowserToLiveMode();
                return;
            }

            long durMs = _browserBackend.VideoDurationMs;
            long posMs = _browserBackend.VideoPositionMs;
            if (durMs > 0 && posMs >= durMs - 1200)
            {
                FallbackBrowserToLiveMode();
                return;
            }

            _depthCache.Clear();
            ResetAutoConvergenceState();
            _temporalFilter.ResetHistory();
            _depthEstimator.ReloadCurrentModel();

            // Freeze the current crisp browser frame on the curved cinema screen during muted burst pre-scan
            EnsureFrozenBrowserRT();
            if (_frozenBrowserRT != null && _videoRT != null)
            {
                Graphics.Blit(_videoRT, _frozenBrowserRT);
                if (stereoMaterial != null)
                    stereoMaterial.SetTexture(MainTexId, _frozenBrowserRT);
            }

            _browserVideoFps = 30f;
            _browserWasPlayingBeforeBuffer = !_browserBackend.IsVideoPaused;
            _browserBurstReturnPosMs = posMs;
            long windowMs = (long)Math.Round(browserBurstLookaheadSeconds * 1000.0);
            _browserBurstTargetPosMs = durMs > 0 ? Math.Min(durMs - 400, posMs + windowMs) : posMs + windowMs;
            _browserStartFrame = ComputeBrowserVideoFrame(posMs);
            _bufferTargetFrame = ComputeBrowserVideoFrame(_browserBurstTargetPosMs);
            _pendingPrebakeFrameIndex = -1;
            _browserLastBurstSubmittedFrame = -1;
            _browserShowedFirstPreview = false;
            _browserCacheTimer = 0f;

            _depthEstimator.IsPrebaking = true;
            _depthEstimator.CountInferenceInDisplayFps = false;
            _browserCacheMode = BrowserFullscreenCacheMode.BurstBuffering;
            BufferStatusText = "Buffering 3D: 0%";

            _browserBackend.BeginBurstPreScan(speed: 2.5f);
        }

        private void FinishBrowserBurstPreScan()
        {
            _depthEstimator.IsPrebaking = false;
            _depthEstimator.CountInferenceInDisplayFps = false;
            _pendingPrebakeFrameIndex = -1;

            bool shouldResume = _browserWasPlayingBeforeBuffer && !_browserUserPaused;
            _browserBackend?.EndBurstPreScan(_browserBurstReturnPosMs, shouldResume);

            if (stereoMaterial != null && _videoRT != null)
                stereoMaterial.SetTexture(MainTexId, _videoRT);

            _lastProcessedFrame = -1;
            _browserCacheMode = BrowserFullscreenCacheMode.BurstPlaying;
        }

        private void FallbackBrowserToLiveMode()
        {
            bool wasBurst = _browserCacheMode == BrowserFullscreenCacheMode.BurstBuffering;
            bool wasHeld = _browserCacheMode == BrowserFullscreenCacheMode.Media3Preparing ||
                           _browserCacheMode == BrowserFullscreenCacheMode.Media3Buffering ||
                           _browserCacheMode == BrowserFullscreenCacheMode.TwinLookaheadBuffering;

            _prebakeBackend?.Stop();
            _browserBackend?.StopTwinLookahead();
            _prebakePrepared = false;
            _pendingPrebakeFrameIndex = -1;
            _depthEstimator.IsPrebaking = false;
            _depthEstimator.CountInferenceInDisplayFps = true;

            if (wasBurst)
            {
                _browserBackend?.EndBurstPreScan(_browserBurstReturnPosMs, _browserWasPlayingBeforeBuffer && !_browserUserPaused);
            }
            else if (wasHeld && _browserWasPlayingBeforeBuffer && !_browserUserPaused)
            {
                _browserBackend?.SetActiveVideoPaused(false);
            }

            if (stereoMaterial != null && _videoRT != null)
                stereoMaterial.SetTexture(MainTexId, _videoRT);

            _browserCacheMode = BrowserFullscreenCacheMode.LiveFallback;
            _browserNeedsDepth = true;

            // Web stream blocked lookahead (e.g. YouTube DRM/live/MSE restriction):
            // drop to fast realtime low-res model so depth stays locked at video FPS with zero stutter!
            if (_depthEstimator != null && _depthEstimator.ActivePreset == DepthModelPreset.MiDaS224x128_Balanced)
            {
                _preferredHighResPreset = _depthEstimator.ActivePreset;
                _browserUsingLowResFallback = true;
                _temporalFilter?.ResetHistory();
                _depthEstimator.SwitchModel(DepthModelPreset.MiDaS160x96_Turbo);
                Debug.Log("[Quest2DTo3D] Web stream lookahead unavailable -> switched to realtime low-res MiDaS 160x96 Turbo.");
            }
            ApplyShaderParameters();
        }

        private void RestorePreferredModelAfterBrowserFallback()
        {
            if (!_browserUsingLowResFallback)
                return;
            if (IsWebModelRestrictedToFastAndTurbo && _preferredHighResPreset == DepthModelPreset.MiDaS224x128_Balanced)
                return;
            _browserUsingLowResFallback = false;
            if (_depthEstimator != null && _depthEstimator.ActivePreset != _preferredHighResPreset)
            {
                _temporalFilter?.ResetHistory();
                _depthEstimator.SwitchModel(_preferredHighResPreset);
                Debug.Log($"[Quest2DTo3D] Restored high-res depth preset {_preferredHighResPreset} after web fallback.");
            }
        }

        private void CancelBrowserFullscreenCaching(bool restoreVideoIfBursted)
        {
            bool wasBurst = _browserCacheMode == BrowserFullscreenCacheMode.BurstBuffering;
            bool wasHeld = _browserCacheMode == BrowserFullscreenCacheMode.Media3Preparing ||
                           _browserCacheMode == BrowserFullscreenCacheMode.Media3Buffering ||
                           _browserCacheMode == BrowserFullscreenCacheMode.TwinLookaheadBuffering;

            _browserCacheMode = BrowserFullscreenCacheMode.None;
            _browserBgUpgradePreparing = false;
            _browserUpgradeCheckTimer = 0f;
            _failedBrowserStreamUrl = "";
            _appliedPrebakeSpeed = -1f;
            _pendingPrebakeFrameIndex = -1;
            _lastPrebakeSubmittedFrame = -1;
            _browserLastBurstSubmittedFrame = -1;
            _prebakePrepared = false;
            _prebakeReachedEnd = false;
            _prebakeBackend?.Stop();
            _browserBackend?.StopTwinLookahead();
            _depthCache.Clear();
            CachedFramesAhead = 0;
            _depthEstimator.IsPrebaking = false;
            _depthEstimator.CountInferenceInDisplayFps = true;
            RestorePreferredModelAfterBrowserFallback();

            if (restoreVideoIfBursted && _browserBackend != null)
            {
                if (wasBurst)
                    _browserBackend.EndBurstPreScan(_browserBurstReturnPosMs, _browserWasPlayingBeforeBuffer && !_browserUserPaused);
                else if (wasHeld && _browserWasPlayingBeforeBuffer && !_browserUserPaused)
                    _browserBackend.SetActiveVideoPaused(false);
            }

            if (stereoMaterial != null && _videoRT != null)
                stereoMaterial.SetTexture(MainTexId, _videoRT);
        }

        private void UpdateBrowserFullscreenCaching(bool browserUploaded)
        {
            _browserCacheTimer += Time.unscaledDeltaTime;

            // Stage 0: Wait briefly for HTML5 <video> telemetry (duration, live check, stream URL)
            if (_browserCacheMode == BrowserFullscreenCacheMode.WaitingMetadata)
            {
                if (stereoMaterial != null && _videoRT != null)
                    stereoMaterial.SetTexture(MainTexId, _videoRT);

                // Show immediate live depth while waiting for metadata
                if (browserUploaded && !_depthEstimator.IsBusy && _videoRT != null)
                    _depthEstimator.SubmitVideoFrame(_videoRT);

                if (_browserBackend.IsVideoLive)
                {
                    FallbackBrowserToLiveMode();
                    return;
                }

                bool hasTelemetry = _browserBackend.VideoDurationMs > 5000 || _browserBackend.ActiveVideoWidth > 0;
                if (hasTelemetry || _browserCacheTimer >= 0.35f)
                {
                    if (_browserBackend.IsVideoLive)
                    {
                        FallbackBrowserToLiveMode();
                        return;
                    }

                    string streamUrl = _browserBackend.GetBestPrebakeStreamUrl();
                    // Direct non-YouTube HTTP streams (.m3u8/.mpd/.mp4/.webm) use native Media3 lookahead;
                    // YouTube & MSE blob: streams go straight to our Document-Start MSE Twin Lookahead!
                    bool useMedia3First = !string.IsNullOrEmpty(streamUrl) &&
                                          !streamUrl.Contains("googlevideo.com") &&
                                          _prebakeBackend != null;
                    if (useMedia3First)
                    {
                        StartBrowserMedia3Lookahead(streamUrl);
                    }
                    else if (_browserBackend.VideoDurationMs > 5000)
                    {
                        StartBrowserTwinLookahead();
                    }
                    else
                    {
                        FallbackBrowserToLiveMode();
                    }
                }
                return;
            }

            // Stage 1A: Tier 1 Media3 Preparing (timeout -> switch to in-browser MSE Twin Lookahead!)
            if (_browserCacheMode == BrowserFullscreenCacheMode.Media3Preparing)
            {
                BufferStatusText = "Buffering 3D: 0%";
                if (_browserCacheTimer > 2.2f)
                {
                    Debug.LogWarning("[Quest2DTo3D] Browser Media3 stream prepare timed out; switching to MSE Twin Lookahead.");
                    _prebakeBackend?.Stop();
                    StartBrowserTwinLookahead();
                }
                return;
            }

            // Stage 1T: In-Browser MSE Twin Lookahead (continuous +1.5s -> +55s future depth on YouTube/MSE/blob:!)
            if (_browserCacheMode == BrowserFullscreenCacheMode.TwinLookaheadBuffering ||
                _browserCacheMode == BrowserFullscreenCacheMode.TwinLookaheadPlaying)
            {
                bool isInitialBuf = _browserCacheMode == BrowserFullscreenCacheMode.TwinLookaheadBuffering;
                long currentPlayFrame = ComputeBrowserVideoFrame(_browserBackend.VideoPositionMs);
                long totalFrames = _browserBackend.VideoDurationMs > 0 ? ComputeBrowserVideoFrame(_browserBackend.VideoDurationMs) : 0;
                float fps = _browserVideoFps > 1f ? _browserVideoFps : 30f;

                // Handle automatic self-healing reset after Resolution Quality switch / codec change / next video!
                if (_browserBackend.TwinResetVersion != _lastSeenTwinResetVersion)
                {
                    _lastSeenTwinResetVersion = _browserBackend.TwinResetVersion;
                    _pendingPrebakeFrameIndex = -1;
                    _lastPrebakeSubmittedFrame = -1;
                    _depthEstimator.ReloadCurrentModel();
                    _temporalFilter.ResetHistory();
                    if (!isInitialBuf)
                    {
                        // Evict stale future frames from old quality/video without pausing main playback!
                        _depthCache.Clear();
                    }
                    else
                    {
                        _browserCacheTimer = 0f;
                    }
                }

                // Continuously consume decoded 320x180 future frames from the in-browser MSE Twin <video>
                int framesAhead = _depthCache.CountFramesAhead(currentPlayFrame);
                if (isInitialBuf || framesAhead < maxAheadFrames)
                {
                    if (_bgPrebakeCooldownFrames > 0)
                    {
                        _bgPrebakeCooldownFrames--;
                    }
                    else if (_pendingPrebakeFrameIndex < 0 && !_depthEstimator.IsBusy && !_depthCache.HasReadbackInFlight)
                    {
                        if (_browserBackend.TryConsumeLookaheadFrame(_prebakeRT, out long tsMs) && tsMs >= 0)
                        {
                            long twinFrame = ComputeBrowserVideoFrame(tsMs);
                            if (twinFrame != _lastPrebakeSubmittedFrame)
                            {
                                _prebakeStallTimer = 0f;
                                _pendingPrebakeFrameIndex = twinFrame;
                                _pendingPrebakeTimer = 0f;
                                if (_depthEstimator.SubmitVideoFrame(_prebakeRT))
                                {
                                    _lastPrebakeSubmittedFrame = twinFrame;
                                    if (!isInitialBuf && framesAhead >= Mathf.RoundToInt(fps * 12f))
                                        _bgPrebakeCooldownFrames = 1;
                                }
                                else
                                {
                                    _pendingPrebakeFrameIndex = -1;
                                }
                            }
                        }
                    }
                }

                if (isInitialBuf)
                {
                    if (_browserBackend.HasTwinLookaheadFailed)
                    {
                        Debug.LogWarning($"[Quest2DTo3D] Twin Lookahead failed ({_browserBackend.TwinLastError}); falling back to Live 3D.");
                        FallbackBrowserToLiveMode();
                        return;
                    }

                    long bufferedUpTo = Math.Max(_browserStartFrame, _depthCache.HighestCachedFrame);
                    long needed = Math.Max(1L, _bufferTargetFrame - _browserStartFrame);
                    long progress = Math.Max(0L, bufferedUpTo - _browserStartFrame);
                    int pct = Mathf.Clamp(Mathf.RoundToInt((progress / (float)needed) * 100f), 0, 100);
                    BufferStatusText = $"Buffering 3D: {pct}%";

                    bool reachedTarget = bufferedUpTo >= _bufferTargetFrame;
                    bool softTimeoutWithFrames = _browserCacheTimer >= 1.6f && _depthCache.CachedCount >= 2;
                    if (reachedTarget || softTimeoutWithFrames)
                    {
                        FinishBrowserTwinBufferingAndResume();
                        return;
                    }

                    if (_browserCacheTimer >= 2.8f)
                    {
                        Debug.LogWarning("[Quest2DTo3D] Twin Lookahead produced no initial frames within 2.8s; falling back to Live 3D.");
                        FallbackBrowserToLiveMode();
                    }
                    return;
                }

                // Active Twin-Lookahead cached fullscreen playback (Buf climbs continuously up to +55s!)
                if (stereoMaterial != null && _videoRT != null)
                    stereoMaterial.SetTexture(MainTexId, _videoRT);

                // Handle user timeline scrubbing smoothly (JS Twin auto-snaps to new playhead!)
                if (_lastProcessedFrame >= 0 && Math.Abs(currentPlayFrame - _lastProcessedFrame) > 45)
                {
                    _temporalFilter.ResetHistory();
                    ResetAutoConvergenceState();
                    if (!_depthCache.HasAnyFrameNear(currentPlayFrame))
                    {
                        _depthCache.Clear();
                        _lastPrebakeSubmittedFrame = -1;
                    }
                }

                if (currentPlayFrame != _lastProcessedFrame || browserUploaded)
                {
                    _lastProcessedFrame = currentPlayFrame;
                    DeliverCachedOrLiveBrowserFrame(currentPlayFrame, totalFrames);
                }
                return;
            }

            // Stage 1B & 1C: Tier 1 Continuous Media3 Lookahead (identical to local video files!)
            if (_browserCacheMode == BrowserFullscreenCacheMode.Media3Buffering ||
                _browserCacheMode == BrowserFullscreenCacheMode.Media3Playing)
            {
                bool isInitialBuf = _browserCacheMode == BrowserFullscreenCacheMode.Media3Buffering;
                long currentPlayFrame = ComputeBrowserVideoFrame(_browserBackend.VideoPositionMs);
                long totalFrames = _prebakeBackend != null ? _prebakeBackend.FrameCount : 0;
                float fps = _browserVideoFps > 1f ? _browserVideoFps : 30f;

                if (_prebakePlayRetryTimer > 0f) _prebakePlayRetryTimer -= Time.unscaledDeltaTime;
                if (_prebakeCatchupSeekCooldown > 0f) _prebakeCatchupSeekCooldown -= Time.unscaledDeltaTime;

                // Continuously run offscreen Media3 lookahead decoder ahead of the browser <video> playhead
                if (_prebakePrepared && !_prebakeReachedEnd && _prebakeBackend != null)
                {
                    int framesAhead = _depthCache.CountFramesAhead(currentPlayFrame);
                    bool needMoreFrames = isInitialBuf || framesAhead < maxAheadFrames;

                    if (needMoreFrames)
                    {
                        float targetSpeed = ComputeAdaptiveLookaheadSpeed(isInitialBuf, framesAhead, fps);
                        ApplyPrebakeSpeedIfChanged(targetSpeed);

                        if (!_prebakeBackend.IsPlaying && _prebakePlayRetryTimer <= 0f)
                        {
                            _prebakePlayRetryTimer = 0.4f;
                            _prebakeBackend.Play();
                        }

                        // If lookahead decoder ever slips close to or behind the playhead, jump-seek it ahead!
                        long prebakePos = _prebakeBackend.Frame;
                        if (!isInitialBuf && prebakePos >= 0 && prebakePos < currentPlayFrame + 8 && _prebakeCatchupSeekCooldown <= 0f)
                        {
                            _prebakeCatchupSeekCooldown = 1.2f;
                            long jumpTarget = currentPlayFrame + Mathf.Max(24, Mathf.RoundToInt(fps * 1.0f));
                            if (totalFrames == 0 || jumpTarget < totalFrames - 2)
                                _prebakeBackend.SeekToFrame(jumpTarget);
                        }

                        if (_bgPrebakeCooldownFrames > 0)
                        {
                            _bgPrebakeCooldownFrames--;
                        }
                        else if (_pendingPrebakeFrameIndex < 0 && !_depthEstimator.IsBusy && !_depthCache.HasReadbackInFlight)
                        {
                            long prebakeFrame = _prebakeBackend.Frame;
                            if (prebakeFrame >= 0 && prebakeFrame != _lastPrebakeSubmittedFrame)
                            {
                                _prebakeStallTimer = 0f;
                                _pendingPrebakeFrameIndex = prebakeFrame;
                                _pendingPrebakeTimer = 0f;
                                Texture prebakeTex = _prebakeBackend.DisplayTexture != null ? _prebakeBackend.DisplayTexture : _prebakeRT;
                                if (_depthEstimator.SubmitVideoFrame(prebakeTex))
                                {
                                    _lastPrebakeSubmittedFrame = prebakeFrame;
                                    // Only yield 1 idle VR frame once we already have 10+ seconds safely cached ahead
                                    if (!isInitialBuf && framesAhead >= Mathf.RoundToInt(fps * 10f))
                                        _bgPrebakeCooldownFrames = 1;
                                }
                                else
                                {
                                    _pendingPrebakeFrameIndex = -1;
                                }
                            }
                            else if (isInitialBuf)
                            {
                                _prebakeStallTimer += Time.unscaledDeltaTime;
                                if (_prebakeStallTimer > 3.5f)
                                {
                                    Debug.LogWarning("[Quest2DTo3D] Browser Media3 lookahead stalled; switching to MSE Twin Lookahead.");
                                    _prebakeBackend.Stop();
                                    StartBrowserTwinLookahead();
                                    return;
                                }
                            }
                        }
                    }
                    else if (_prebakeBackend.IsPlaying)
                    {
                        _prebakeBackend.Pause();
                    }
                }

                if (isInitialBuf)
                {
                    long bufferedUpTo = Math.Max(_browserStartFrame, _depthCache.HighestCachedFrame);
                    long needed = Math.Max(1L, _bufferTargetFrame - _browserStartFrame);
                    long progress = Math.Max(0L, bufferedUpTo - _browserStartFrame);
                    int pct = Mathf.Clamp(Mathf.RoundToInt((progress / (float)needed) * 100f), 0, 100);
                    BufferStatusText = $"Buffering 3D: {pct}%";

                    if (_prebakeReachedEnd || bufferedUpTo >= _bufferTargetFrame)
                    {
                        FinishBrowserMedia3BufferingAndResume();
                    }
                    return;
                }

                // Active Media3-cached fullscreen playback
                if (stereoMaterial != null && _videoRT != null)
                    stereoMaterial.SetTexture(MainTexId, _videoRT);

                // Detect user scrubbing/seeking inside the browser player
                if (_lastProcessedFrame >= 0 && Math.Abs(currentPlayFrame - _lastProcessedFrame) > 45)
                {
                    _temporalFilter.ResetHistory();
                    ResetAutoConvergenceState();
                    if (!_depthCache.HasAnyFrameNear(currentPlayFrame))
                    {
                        _depthCache.Clear();
                        _depthEstimator.ResetPendingInference();
                        _pendingPrebakeFrameIndex = -1;
                        _lastPrebakeSubmittedFrame = -1;
                        _prebakeReachedEnd = false;
                        _appliedPrebakeSpeed = -1f;
                        _browserStartFrame = currentPlayFrame;
                        _bufferTargetFrame = currentPlayFrame + initialPrebufferFrames;
                        if (totalFrames > 0)
                            _bufferTargetFrame = Math.Min(_bufferTargetFrame, Math.Max(currentPlayFrame + 1, totalFrames - 2));
                        _browserWasPlayingBeforeBuffer = !_browserBackend.IsVideoPaused;
                        _browserBackend.SetActiveVideoPaused(true);
                        _browserCacheMode = BrowserFullscreenCacheMode.Media3Buffering;
                        _depthEstimator.IsPrebaking = true;
                        _prebakeBackend?.SeekToFrame(currentPlayFrame);
                        ApplyPrebakeSpeedIfChanged(2.0f);
                        _prebakeBackend?.Play();
                        return;
                    }
                }

                if (currentPlayFrame != _lastProcessedFrame || browserUploaded)
                {
                    _lastProcessedFrame = currentPlayFrame;
                    DeliverCachedOrLiveBrowserFrame(currentPlayFrame, totalFrames);
                }
                return;
            }

            // Stage 2A: Tier 2 Universal In-Browser Burst Pre-Scan (works on YouTube MSE/blob: too!)
            if (_browserCacheMode == BrowserFullscreenCacheMode.BurstBuffering)
            {
                // Keep frozen start frame displayed cleanly on screen while offscreen burst scans future frames
                if (stereoMaterial != null && _frozenBrowserRT != null)
                    stereoMaterial.SetTexture(MainTexId, _frozenBrowserRT);

                long curPosMs = _browserBackend.VideoPositionMs;
                long curFrame = ComputeBrowserVideoFrame(curPosMs);

                if (browserUploaded && _pendingPrebakeFrameIndex < 0 && !_depthEstimator.IsBusy && !_depthCache.HasReadbackInFlight)
                {
                    if (curFrame >= _browserStartFrame && curFrame != _browserLastBurstSubmittedFrame)
                    {
                        _browserLastBurstSubmittedFrame = curFrame;
                        _pendingPrebakeFrameIndex = curFrame;
                        _depthEstimator.SubmitVideoFrame(_videoRT);
                    }
                }

                long spanMs = Math.Max(500L, _browserBurstTargetPosMs - _browserBurstReturnPosMs);
                long advancedMs = Math.Max(0L, curPosMs - _browserBurstReturnPosMs);
                int pct = Mathf.Clamp(Mathf.RoundToInt((advancedMs / (float)spanMs) * 100f), 0, 100);
                BufferStatusText = $"Buffering 3D: {pct}%";

                bool reachedTarget = curPosMs >= _browserBurstTargetPosMs;
                bool timedOut = _browserCacheTimer >= 2.2f;
                if (reachedTarget || timedOut)
                {
                    FinishBrowserBurstPreScan();
                }
                return;
            }

            // Stage 2B: Tier 2 Burst-Cached Playback (plays cached future frames + watches for Tier-1 Media3 upgrade!)
            if (_browserCacheMode == BrowserFullscreenCacheMode.BurstPlaying)
            {
                if (stereoMaterial != null && _videoRT != null)
                    stereoMaterial.SetTexture(MainTexId, _videoRT);

                TryBackgroundUpgradeBrowserToMedia3();

                long currentPlayFrame = ComputeBrowserVideoFrame(_browserBackend.VideoPositionMs);
                if (currentPlayFrame != _lastProcessedFrame || browserUploaded)
                {
                    _lastProcessedFrame = currentPlayFrame;
                    DeliverCachedOrLiveBrowserFrame(currentPlayFrame, 0);
                }
            }
        }

        private void DeliverCachedOrLiveBrowserFrame(long currentPlayFrame, long totalFrames)
        {
            float fps = _browserVideoFps > 1f ? _browserVideoFps : 30f;
            int maxGap = ComputeSafeMaxGapFrames(fps);

            if (_depthCache.TryBindInterpolatedKeyframes(currentPlayFrame, maxGapFrames: maxGap))
            {
                _liveMissSkipCounter = 0;
                ApplyConvergenceMeta(_depthCache.CurrentConvergenceMeta);
                RenderTexture smoothed = _temporalFilter.ProcessInterpolated(
                    _depthCache.KeyframeTexA,
                    _depthCache.KeyframeTexB,
                    _depthCache.CurrentInterpT,
                    _videoRT);
                if (stereoMaterial != null)
                {
                    stereoMaterial.SetTexture(MainTexId, _videoRT);
                    stereoMaterial.SetTexture(DepthTexId, smoothed);
                }
                _compositionLayer?.MarkContentDirty();
                _depthEstimator.ReportDeliveredDepthFrame();
            }
            else if (_pendingPrebakeFrameIndex < 0 && !_depthEstimator.IsBusy && _videoRT != null)
            {
                // Avoid starving Media3 or MSE Twin lookahead when it is actively catching up
                bool lookaheadRunning =
                    (_browserCacheMode == BrowserFullscreenCacheMode.Media3Playing && _prebakePrepared && !_prebakeReachedEnd) ||
                    (_browserCacheMode == BrowserFullscreenCacheMode.TwinLookaheadPlaying && _browserBackend.IsTwinLookaheadActive);
                if (!lookaheadRunning || (++_liveMissSkipCounter >= 3))
                {
                    _liveMissSkipCounter = 0;
                    _depthEstimator.CountInferenceInDisplayFps = true;
                    _depthEstimator.SubmitVideoFrame(_videoRT);
                }
            }

            if (totalFrames == 0 || totalFrames > maxAheadFrames)
            {
                _depthCache.EvictOlderThan(currentPlayFrame - 90);
            }

            int ahead = _depthCache.CountFramesAhead(currentPlayFrame);
            CachedFramesAhead = ahead;
            if (_browserCacheMode == BrowserFullscreenCacheMode.Media3Playing && _prebakeReachedEnd)
            {
                BufferStatusText = "Cached (Web)";
            }
            else if (ahead > 0)
            {
                BufferStatusText = $"Buf +{ahead / fps:F1}s";
            }
            else if ((_browserCacheMode == BrowserFullscreenCacheMode.Media3Playing && _prebakePrepared) ||
                     (_browserCacheMode == BrowserFullscreenCacheMode.TwinLookaheadPlaying && _browserBackend.IsTwinLookaheadActive))
            {
                BufferStatusText = "Buf +0.0s (Caching...)";
            }
            else
            {
                BufferStatusText = $"3D Live ({_browserBackend.BackendLabel})";
            }
        }

        private void UpdatePrebufferedPlayback()
        {
            long currentPlayFrame = Math.Max(0L, _mainBackend.Frame);
            long totalFrames = _mainBackend.FrameCount;
            float fps = _mainBackend.FrameRate > 1f ? _mainBackend.FrameRate : 30f;

            if (_prebakePlayRetryTimer > 0f) _prebakePlayRetryTimer -= Time.unscaledDeltaTime;
            if (_prebakeCatchupSeekCooldown > 0f) _prebakeCatchupSeekCooldown -= Time.unscaledDeltaTime;

            // 1. Continuously run lookahead pre-bake decoder (adaptive speed so Buf climbs steadily up to +60s!)
            if (_prebakePrepared && !_prebakeReachedEnd)
            {
                int framesAhead = _depthCache.CountFramesAhead(currentPlayFrame);
                bool needMoreFrames = _isBufferingDepth || framesAhead < maxAheadFrames;

                if (needMoreFrames)
                {
                    float targetSpeed = ComputeAdaptiveLookaheadSpeed(_isBufferingDepth, framesAhead, fps);
                    ApplyPrebakeSpeedIfChanged(targetSpeed);

                    if (!_prebakeBackend.IsPlaying && _prebakePlayRetryTimer <= 0f)
                    {
                        _prebakePlayRetryTimer = 0.4f;
                        _prebakeBackend.Play();
                    }

                    // If lookahead decoder ever slips close to or behind playhead, jump-seek ahead cleanly!
                    long prebakePos = _prebakeBackend.Frame;
                    if (!_isBufferingDepth && prebakePos >= 0 && prebakePos < currentPlayFrame + 8 && _prebakeCatchupSeekCooldown <= 0f)
                    {
                        _prebakeCatchupSeekCooldown = 1.2f;
                        long jumpTarget = currentPlayFrame + Mathf.Max(24, Mathf.RoundToInt(fps * 1.0f));
                        if (totalFrames == 0 || jumpTarget < totalFrames - 2)
                            _prebakeBackend.SeekToFrame(jumpTarget);
                    }

                    if (_bgPrebakeCooldownFrames > 0)
                    {
                        _bgPrebakeCooldownFrames--;
                    }
                    else if (_pendingPrebakeFrameIndex < 0 && !_depthEstimator.IsBusy && !_depthCache.HasReadbackInFlight)
                    {
                        long prebakeFrame = _prebakeBackend.Frame;
                        if (prebakeFrame >= 0 && prebakeFrame != _lastPrebakeSubmittedFrame)
                        {
                            _prebakeStallTimer = 0f;
                            _pendingPrebakeFrameIndex = prebakeFrame;
                            _pendingPrebakeTimer = 0f;
                            Texture prebakeTex = _prebakeBackend.DisplayTexture != null ? _prebakeBackend.DisplayTexture : _prebakeRT;
                            if (_depthEstimator.SubmitVideoFrame(prebakeTex))
                            {
                                _lastPrebakeSubmittedFrame = prebakeFrame;
                                // Smooth GPU-share pacing: once safely buffered ahead, yield idle VR frames so
                                // LiteRT OpenCL never contends with 60 FPS video decode or 72-90 Hz VR rendering!
                                if (!_isBufferingDepth)
                                {
                                    if (framesAhead >= Mathf.RoundToInt(fps * 4f))
                                        _bgPrebakeCooldownFrames = 2;
                                    else if (framesAhead >= Mathf.RoundToInt(fps * 1.5f))
                                        _bgPrebakeCooldownFrames = 1;
                                }
                            }
                            else
                            {
                                _pendingPrebakeFrameIndex = -1;
                            }
                        }
                        else if (_isBufferingDepth)
                        {
                            _prebakeStallTimer += Time.unscaledDeltaTime;
                            if (_prebakeStallTimer > 3.5f)
                            {
                                Debug.LogWarning("[Quest2DTo3D] Prebake decoder stalled >3.5s; falling back to Live mode.");
                                FallbackToLiveMode();
                                return;
                            }
                        }
                    }
                }
                else if (_prebakeBackend.IsPlaying)
                {
                    _prebakeBackend.Pause();
                }
            }

            // 2. Quick initial buffering gate (~1.5s), NEVER pauses mid-video!
            if (_isBufferingDepth)
            {
                long bufferedUpTo = Math.Max(0L, _depthCache.HighestCachedFrame);
                long needed = Math.Max(1L, _bufferTargetFrame - currentPlayFrame);
                long progress = Math.Max(0L, bufferedUpTo - currentPlayFrame);
                int pct = Mathf.Clamp(Mathf.RoundToInt((progress / (float)needed) * 100f), 0, 100);
                BufferStatusText = $"Buffering 3D: {pct}%";

                if (_prebakeReachedEnd || bufferedUpTo >= _bufferTargetFrame)
                {
                    FinishBufferingAndResumePlayback();
                }
                return;
            }

            // 3. Active 30-60 Hz playback via keyframe interpolation + live 1080p RGB edge-snapping (zero pauses!)
            if (_mainBackend.IsPlaying && _mainBackend.Frame >= 0 && _mainBackend.Frame != _lastProcessedFrame)
            {
                // Handle video looping back to start
                if (_lastProcessedFrame > 30 && _mainBackend.Frame < 10)
                {
                    _temporalFilter.ResetHistory();
                    ResetAutoConvergenceState();
                    if (!_depthCache.HasAnyFrameNear(0))
                    {
                        RestartPrebakeFromFrame(0);
                        return;
                    }
                }

                _lastProcessedFrame = _mainBackend.Frame;
                int maxGap = ComputeSafeMaxGapFrames(fps);
                Texture displayTex = _mainBackend.DisplayTexture != null ? _mainBackend.DisplayTexture : _videoRT;
                _cacheLookupTotal++;

                if (_depthCache.TryBindInterpolatedKeyframes(_lastProcessedFrame, maxGapFrames: maxGap))
                {
                    _cacheLookupHits++;
                    _liveMissSkipCounter = 0;
                    ApplyConvergenceMeta(_depthCache.CurrentConvergenceMeta);
                    // Zero-CPU-loop GPU dual-keyframe interpolation + 512x288 RGB-guided bilateral upsample + micro-relief!
                    RenderTexture smoothed = _temporalFilter.ProcessInterpolated(
                        _depthCache.KeyframeTexA,
                        _depthCache.KeyframeTexB,
                        _depthCache.CurrentInterpT,
                        displayTex);
                    if (stereoMaterial != null)
                    {
                        stereoMaterial.SetTexture(MainTexId, displayTex);
                        stereoMaterial.SetTexture(DepthTexId, smoothed);
                    }
                    _compositionLayer?.MarkContentDirty();
                    _depthEstimator.ReportDeliveredDepthFrame();
                }
                else if (_pendingPrebakeFrameIndex < 0 && !_depthEstimator.IsBusy)
                {
                    // Avoid starving background prebake while catching up: only take live fallback every 3rd miss
                    if (_prebakeReachedEnd || (++_liveMissSkipCounter >= 3))
                    {
                        _liveMissSkipCounter = 0;
                        _depthEstimator.SubmitVideoFrame(displayTex);
                    }
                }

                if (totalFrames == 0 || totalFrames > maxAheadFrames)
                {
                    _depthCache.EvictOlderThan(_lastProcessedFrame - 90);
                }

                int ahead = _depthCache.CountFramesAhead(_lastProcessedFrame);
                CachedFramesAhead = ahead;
                if (_prebakeReachedEnd)
                {
                    BufferStatusText = "Cached";
                }
                else
                {
                    BufferStatusText = $"Buf +{ahead / fps:F1}s";
                }
            }
        }

        private void RestartPrebakeFromFrame(long startFrame)
        {
            _depthCache.Clear();
            ResetAutoConvergenceState();
            _depthEstimator.ResetPendingInference();
            _pendingPrebakeFrameIndex = -1;
            _lastPrebakeSubmittedFrame = -1;
            _prebakeReachedEnd = false;
            _prebakeStallTimer = 0f;
            _appliedPrebakeSpeed = -1f;
            _prebakePlayRetryTimer = 0f;
            _prebakeCatchupSeekCooldown = 0f;

            _mainBackend?.Pause();
            _isBufferingDepth = true;
            _depthEstimator.IsPrebaking = true;

            long totalFrames = _mainBackend != null ? _mainBackend.FrameCount : 0;
            long target = startFrame + initialPrebufferFrames;
            if (totalFrames > 0)
                target = Math.Min(target, Math.Max(startFrame + 1, totalFrames - 2));
            _bufferTargetFrame = target;

            if (_prebakePrepared && _prebakeBackend != null)
            {
                _prebakeBackend.SeekToFrame(startFrame);
                ApplyPrebakeSpeedIfChanged(3.0f);
                _prebakeBackend.Play();
            }
        }

        private void HandleDepthReady(RenderTexture rawDepthRT, RenderTexture matchedColorRT)
        {
            if (_isPreparingVideo || _videoRT == null || IsDepthBypassed)
                return;

            // Pre-buffer mode (local video OR browser fullscreen lookahead): capture computed depth into DepthFrameCache
            if ((IsPrebufferActive || IsBrowserCacheWriteActive) && _pendingPrebakeFrameIndex >= 0)
            {
                long frameIdx = _pendingPrebakeFrameIndex;
                bool started = _depthCache.CaptureFrameAsync(frameIdx, rawDepthRT, _ =>
                {
                    _pendingPrebakeFrameIndex = -1;
                });

                if (!started)
                    _pendingPrebakeFrameIndex = -1;

                // Show first frame's depth preview immediately while buffering so screen isn't flat
                bool showLocalPreview = _isBufferingDepth && frameIdx <= 2;
                bool showBrowserPreview = _isBrowserMode &&
                    (_browserCacheMode == BrowserFullscreenCacheMode.Media3Buffering ||
                     _browserCacheMode == BrowserFullscreenCacheMode.TwinLookaheadBuffering ||
                     _browserCacheMode == BrowserFullscreenCacheMode.BurstBuffering) &&
                    !_browserShowedFirstPreview;

                if (showLocalPreview || showBrowserPreview)
                {
                    _browserShowedFirstPreview = true;
                    Texture displayTex = (_browserCacheMode == BrowserFullscreenCacheMode.BurstBuffering && _frozenBrowserRT != null)
                        ? (Texture)_frozenBrowserRT
                        : (!_isBrowserMode && _mainBackend != null && _mainBackend.DisplayTexture != null
                            ? _mainBackend.DisplayTexture
                            : (Texture)_videoRT);
                    RenderTexture preview = _temporalFilter.Process(rawDepthRT, displayTex);
                    if (stereoMaterial != null)
                    {
                        stereoMaterial.SetTexture(MainTexId, displayTex);
                        stereoMaterial.SetTexture(DepthTexId, preview);
                        _compositionLayer?.MarkContentDirty();
                    }
                }
                return;
            }

            // Live / Demo mode: bind exact temporally matched RGB frame alongside its depth map (zero lag!)
            HandlePairedDepthReady(rawDepthRT, matchedColorRT);
        }

        private void HandlePairedDepthReady(Texture rawDepthTex, Texture matchedColorTex, float[] preSampledGrid16x9 = null, bool skipGpuReadback = false)
        {
            if (_isPreparingVideo || rawDepthTex == null || IsDepthBypassed)
                return;

            Texture displayRgb = matchedColorTex != null ? matchedColorTex : _videoRT;
            if (displayRgb == null)
                return;

            if ((enableAutoConvergence || enableAutoDepthStrength || enableHandheldMotionSmoothing) && _liveConvergenceAnalyzer != null)
            {
                if (preSampledGrid16x9 != null)
                {
                    // Zero-GPU-readback CPU analysis directly from the locked native RFloat depth buffer (~3 us!)
                    ConvergenceFrameMeta meta = _liveConvergenceAnalyzer.AnalyzePreSampledGrid16x9(preSampledGrid16x9, invertDepth);
                    ApplyLiveConvergenceMeta(meta);
                }
                else if (!skipGpuReadback)
                {
                    _liveAnalysisFrameCounter++;
                    // Analyze depth distribution at ~10 Hz (every 6th depth frame at 60 FPS) to avoid Vulkan AsyncGPUReadback pressure
                    if (_liveAnalysisFrameCounter >= 6 && !_liveConvergenceAnalyzer.HasLiveReadbackInFlight)
                    {
                        _liveAnalysisFrameCounter = 0;
                        _liveConvergenceAnalyzer.RequestLiveAnalysis(rawDepthTex, invertDepth, ApplyLiveConvergenceMeta);
                    }
                }
            }

            RenderTexture smoothed = _temporalFilter.Process(rawDepthTex, displayRgb);
            if (stereoMaterial != null)
            {
                stereoMaterial.SetTexture(MainTexId, displayRgb);
                stereoMaterial.SetTexture(DepthTexId, smoothed);
            }
            _compositionLayer?.MarkContentDirty();
        }

        private void UpdateDisplayRefreshRateForCurrentState()
        {
            float fps = 0f;
            bool is3DActive = false;

            if (!_isIdleBlackScreen)
            {
                is3DActive = !IsDepthBypassed;
                if (_isBrowserMode)
                    fps = _browserVideoFps > 1f ? _browserVideoFps : 30f;
                else if (_isDemoMode)
                    fps = 60f;
                else if (_mainBackend != null && _mainBackend.IsPrepared)
                    fps = _mainBackend.FrameRate;
            }

            if (Mathf.Abs(fps - _lastRequestedRefreshFps) < 0.25f && is3DActive == _lastRequestedRefresh3D)
                return;

            _lastRequestedRefreshFps = fps;
            _lastRequestedRefresh3D = is3DActive;
            QuestDisplayRefreshRateFeature.Instance?.RequestRefreshRateForVideoFps(fps, is3DActive);
        }

        private void ScanLocalVideos()
        {
            _localMediaItems.Clear();
            _discoveredVideos.Clear();

            var found = LocalMediaLibrary.ScanAllLocalVideos();
            for (int i = 0; i < found.Count; i++)
            {
                _localMediaItems.Add(found[i]);
                _discoveredVideos.Add(found[i].PathOrUri);
            }

            Debug.Log($"[Quest2DTo3D] Scanned storage: found {_localMediaItems.Count} local video(s).");
            OnMediaLibraryUpdated?.Invoke();
        }

        public void RefreshLocalVideos()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            const string readMediaVideo = "android.permission.READ_MEDIA_VIDEO";
            if (!Permission.HasUserAuthorizedPermission(readMediaVideo) &&
                !Permission.HasUserAuthorizedPermission(Permission.ExternalStorageRead))
            {
                RequestStoragePermissionAndScan();
                return;
            }
#endif
            ScanLocalVideos();
        }

        public void PlayLocalVideo(LocalMediaItem item)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.PathOrUri))
                return;

            int idx = _localMediaItems.IndexOf(item);
            if (idx >= 0)
                _currentVideoIndex = idx;

            PlayUrl(item.PathOrUri, item.DisplayName);
        }

        public void PlayLocalVideoAt(int index)
        {
            if (index < 0 || index >= _localMediaItems.Count)
                return;
            _currentVideoIndex = index;
            PlayLocalVideo(_localMediaItems[index]);
        }

        public void EnterIdleBlackScreen()
        {
            DeactivateBrowserIfActive();
            _isIdleBlackScreen = true;
            _isDemoMode = false;
            _isDemoPaused = false;
            _isPreparingVideo = false;
            _isBufferingDepth = false;
            _prebakePrepared = false;
            _mainPrepared = false;
            _userPaused = false;
            _pendingPrebakeFrameIndex = -1;
            _lastProcessedFrame = -1;

            _mainBackend?.Stop();
            _prebakeBackend?.Stop();
            _depthCache?.Clear();
            ResetAutoConvergenceState();
            _temporalFilter?.ResetHistory();
            _depthEstimator?.ResetPendingInference();
            if (_depthEstimator != null)
            {
                _depthEstimator.IsPrebaking = false;
                _depthEstimator.CountInferenceInDisplayFps = false;
            }

            ClearRenderTextureToBlack(_videoRT);
            if (stereoMaterial != null && _videoRT != null)
            {
                stereoMaterial.SetTexture(MainTexId, _videoRT);
                // Render clean flat black while idle (no stereo warp artifacts on black screen)
                stereoMaterial.SetFloat(ViewModeId, (float)StereoViewMode.VR_Flat_2D);
            }
            _compositionLayer?.MarkContentDirty();

            _curvedScreen?.SetAspectRatio(16f / 9f);
            UpdateDisplayRefreshRateForCurrentState();
            CurrentSourceName = "";
            BufferStatusText = "";
            OnPlaybackStateChanged?.Invoke();
        }

        public void ToggleSimple3DMode()
        {
            if (_isBrowserMode)
            {
                ToggleBrowser3DMode();
                OnPlaybackStateChanged?.Invoke();
                return;
            }

            if (enableDevDebug)
            {
                // Dev Debug mode: cycle 3D -> 2D -> Depth -> 3D
                if (viewMode == StereoViewMode.VR_Stereo)
                    SetViewMode((int)StereoViewMode.VR_Flat_2D);
                else if (viewMode == StereoViewMode.VR_Flat_2D)
                    SetViewMode((int)StereoViewMode.Depth_Debug);
                else
                    SetViewMode((int)StereoViewMode.VR_Stereo);
            }
            else
            {
                // Production mode: clean 3D <-> 2D toggle
                if (viewMode == StereoViewMode.VR_Flat_2D)
                    SetViewMode((int)StereoViewMode.VR_Stereo);
                else
                    SetViewMode((int)StereoViewMode.VR_Flat_2D);
            }
            OnPlaybackStateChanged?.Invoke();
        }

        public void NextVideoOrDemo()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            const string readMediaVideo = "android.permission.READ_MEDIA_VIDEO";
            if (!Permission.HasUserAuthorizedPermission(readMediaVideo) &&
                !Permission.HasUserAuthorizedPermission(Permission.ExternalStorageRead))
            {
                RequestStoragePermissionAndScan();
                return;
            }
#endif
            ScanLocalVideos();
            if (_localMediaItems.Count == 0)
            {
                EnterIdleBlackScreen();
                return;
            }

            _currentVideoIndex = (_currentVideoIndex + 1) % _localMediaItems.Count;
            PlayLocalVideo(_localMediaItems[_currentVideoIndex]);
        }

        public void ToggleBrowserMode()
        {
            if (_isBrowserMode)
                ExitBrowserMode();
            else
                EnterBrowserMode();
        }

        public void EnterBrowserMode(string url = null)
        {
            bool wasBrowserMode = _isBrowserMode;
            _isIdleBlackScreen = false;
            _isBrowserMode = true;
            _isDemoMode = false;
            _isPreparingVideo = false;
            _isBufferingDepth = false;
            _prebakePrepared = false;
            _mainPrepared = false;
            _pendingPrebakeFrameIndex = -1;
            _browserNeedsDepth = true;

            _mainBackend?.Stop();
            _prebakeBackend?.Stop();
            _hasSentSpatialAudio = false;
            _depthCache.Clear();
            ResetAutoConvergenceState();
            _temporalFilter.ResetHistory();
            _depthEstimator.ResetPendingInference();
            _depthEstimator.IsPrebaking = false;
            _depthEstimator.CountInferenceInDisplayFps = true;

            if (!wasBrowserMode)
            {
                _preBrowserViewMode = IsNative3DMode ? StereoViewMode.VR_Stereo : viewMode;
                _browserManualStereoOverride = false;
            }

            if (autoFlat2DWhileBrowsing && !_browserManualStereoOverride && (_browserBackend == null || !_browserBackend.IsFullscreenVideo))
            {
                // Keep non-fullscreen web browsing razor-sharp in 2D Flat (no depth warping on webpage text);
                // switches automatically to VR 3D when a video enters fullscreen!
                viewMode = StereoViewMode.VR_Flat_2D;
                ApplyShaderParameters();
            }
            else if (IsNative3DMode)
            {
                viewMode = StereoViewMode.VR_Stereo;
                ApplyShaderParameters();
            }

            int bw = Mathf.Clamp((browserWidth / 2) * 2, 320, 1920);
            int bh = Mathf.Clamp((browserHeight / 2) * 2, 180, 1080);
            CreateOrResizeVideoRT(bw, bh, allowMips: false);
            _curvedScreen?.SetAspectRatio(bw / (float)bh);

            if (_browserBackend == null)
            {
                string startUrl = !string.IsNullOrWhiteSpace(url) ? url : browserHomeUrl;
                _browserBackend = new InAppBrowserBackend(bw, bh, startUrl)
                {
                    TargetTexture = _videoRT,
                    DirectBindVideoTexture = _compositionLayer != null && _compositionLayer.IsHardwareLayerActive
                };
                bool initialBrowserPaired = !IsDepthBypassed && _browserBackend.IsFullscreenVideo;
                _lastSentBrowserPairedDepth = initialBrowserPaired ? 1 : 0;
                _browserBackend.SetPairedDepthEnabled(initialBrowserPaired);
            }
            else
            {
                _browserBackend.TargetTexture = _videoRT;
                _browserBackend.DirectBindVideoTexture = _compositionLayer != null && _compositionLayer.IsHardwareLayerActive;
                bool initialBrowserPaired = !IsDepthBypassed && _browserBackend.IsFullscreenVideo;
                _lastSentBrowserPairedDepth = initialBrowserPaired ? 1 : 0;
                _browserBackend.SetPairedDepthEnabled(initialBrowserPaired);
                _browserBackend.SetPaused(false);
                if (!string.IsNullOrWhiteSpace(url))
                    _browserBackend.Navigate(url);
            }

            if (stereoMaterial != null)
                stereoMaterial.SetTexture(MainTexId, _videoRT);

            EnforceWebDepthModelLimitIfNeeded();
            UpdateDisplayRefreshRateForCurrentState();

            CurrentSourceName = "Web: " + (string.IsNullOrWhiteSpace(_browserBackend.PageTitle) ? "Browser" : _browserBackend.PageTitle);
            BufferStatusText = viewMode == StereoViewMode.VR_Flat_2D
                ? $"2D Web ({_browserBackend.BackendLabel})"
                : $"3D Live ({_browserBackend.BackendLabel})";

            if (!wasBrowserMode)
                OnBrowserModeChanged?.Invoke(true);
            OnPlaybackStateChanged?.Invoke();
        }

        public void ExitBrowserMode()
        {
            if (!_isBrowserMode)
                return;

            EnterIdleBlackScreen();
        }

        public void ToggleBrowser3DMode()
        {
            _browserManualStereoOverride = true;
            if (enableDevDebug)
            {
                // Dev Debug mode: cycle 3D -> 2D -> Depth -> 3D while in fullscreen web video
                if (viewMode == StereoViewMode.VR_Stereo)
                {
                    viewMode = StereoViewMode.VR_Flat_2D;
                    if (_isBrowserMode)
                        CancelBrowserFullscreenCaching(restoreVideoIfBursted: true);
                }
                else if (viewMode == StereoViewMode.VR_Flat_2D)
                {
                    viewMode = StereoViewMode.Depth_Debug;
                    _browserNeedsDepth = true;
                    if (_isBrowserMode && _browserBackend != null && _browserBackend.IsFullscreenVideo && enableWebLookaheadPrebuffer &&
                        _browserCacheMode == BrowserFullscreenCacheMode.None)
                        BeginBrowserFullscreenCaching();
                }
                else
                {
                    viewMode = StereoViewMode.VR_Stereo;
                    _browserNeedsDepth = true;
                    if (_isBrowserMode && _browserBackend != null && _browserBackend.IsFullscreenVideo && enableWebLookaheadPrebuffer &&
                        _browserCacheMode == BrowserFullscreenCacheMode.None)
                        BeginBrowserFullscreenCaching();
                }
            }
            else if (viewMode == StereoViewMode.VR_Flat_2D)
            {
                viewMode = StereoViewMode.VR_Stereo;
                _browserNeedsDepth = true;
                if (_isBrowserMode && _browserBackend != null && _browserBackend.IsFullscreenVideo && enableWebLookaheadPrebuffer)
                    BeginBrowserFullscreenCaching();
            }
            else
            {
                viewMode = StereoViewMode.VR_Flat_2D;
                if (_isBrowserMode)
                    CancelBrowserFullscreenCaching(restoreVideoIfBursted: true);
            }
            ApplyShaderParameters();
            UpdateDisplayRefreshRateForCurrentState();
        }

        private void DeactivateBrowserIfActive()
        {
            if (!_isBrowserMode)
                return;

            _isBrowserMode = false;
            CancelBrowserFullscreenCaching(restoreVideoIfBursted: true);
            _wasBrowserFullscreen = false;
            _browserNeedsDepth = false;
            _browserBackend?.SetPaused(true);

            if (autoFlat2DWhileBrowsing && !_browserManualStereoOverride &&
                viewMode == StereoViewMode.VR_Flat_2D && _preBrowserViewMode != StereoViewMode.VR_Flat_2D)
            {
                viewMode = _preBrowserViewMode;
                ApplyShaderParameters();
            }
            _browserManualStereoOverride = false;

            OnBrowserModeChanged?.Invoke(false);
        }

        public void StartLiveDemo()
        {
            DeactivateBrowserIfActive();
            _isIdleBlackScreen = false;
            _isPreparingVideo = false;
            _isDemoMode = true;
            _isDemoPaused = false;
            _isBufferingDepth = false;
            _prebakePrepared = false;
            _mainPrepared = false;
            _pendingPrebakeFrameIndex = -1;
            _depthEstimator.IsPrebaking = false;
            _depthEstimator.CountInferenceInDisplayFps = true;
            _depthCache.Clear();
            ResetAutoConvergenceState();

            if (IsNative3DMode)
            {
                viewMode = StereoViewMode.VR_Stereo;
                ApplyShaderParameters();
            }

            _mainBackend?.Stop();
            _prebakeBackend?.Stop();
            CreateOrResizeVideoRT(defaultWidth, defaultHeight);
            _curvedScreen?.SetAspectRatio(16f / 9f);
            _temporalFilter.ResetHistory();
            _depthEstimator.ReloadCurrentModel();
            BufferStatusText = "Live Demo";
            CurrentSourceName = _discoveredVideos.Count > 0
                ? $"1440p Demo ({_discoveredVideos.Count} vids)"
                : "1440p Demo (0 vids)";
        }

        public void PlayUrl(string pathOrUrl, string friendlyName = null)
        {
            DeactivateBrowserIfActive();
            _isIdleBlackScreen = false;
            _isDemoMode = false;
            _isPreparingVideo = true;
            _userPaused = false;
            _mainPrepared = false;
            _prebakePrepared = false;
            _prebakeFailed = false;
            _prebakeReachedEnd = false;
            _isBufferingDepth = false;
            _lastProcessedFrame = -1;
            _lastPrebakeSubmittedFrame = -1;
            _pendingPrebakeFrameIndex = -1;
            _prebakeStallTimer = 0f;
            _appliedPrebakeSpeed = -1f;
            _prebakePlayRetryTimer = 0f;
            _prebakeCatchupSeekCooldown = 0f;

            videoUrl = pathOrUrl;
            CurrentSourceName = !string.IsNullOrWhiteSpace(friendlyName)
                ? friendlyName
                : Path.GetFileNameWithoutExtension(pathOrUrl);
            BufferStatusText = "";

            _mainBackend?.Stop();
            _prebakeBackend?.Stop();
            _hasSentSpatialAudio = false;
            _depthCache.Clear();
            ResetAutoConvergenceState();
            _temporalFilter.ResetHistory();
            _depthEstimator.ReloadCurrentModel();

            ApplyShaderParameters();
            _mainBackend?.Prepare(pathOrUrl);

            if (enableLookaheadPrebuffer && _prebakeBackend != null)
            {
                _prebakeBackend.Prepare(pathOrUrl);
            }
            OnPlaybackStateChanged?.Invoke();
        }

        public void TogglePlayPause()
        {
            if (_isIdleBlackScreen)
                return;

            if (_isBrowserMode)
            {
                if (_browserCacheMode == BrowserFullscreenCacheMode.Media3Preparing ||
                    _browserCacheMode == BrowserFullscreenCacheMode.Media3Buffering ||
                    _browserCacheMode == BrowserFullscreenCacheMode.TwinLookaheadBuffering ||
                    _browserCacheMode == BrowserFullscreenCacheMode.BurstBuffering)
                {
                    _browserUserPaused = !_browserUserPaused;
                    return;
                }
                _browserBackend?.ToggleVideoPlayPause();
                return;
            }

            if (_isDemoMode)
            {
                _isDemoPaused = !_isDemoPaused;
                return;
            }

            if (_isPreparingVideo || _isBufferingDepth || _mainBackend == null)
                return;

            if (_mainBackend.IsPlaying)
            {
                _userPaused = true;
                _mainBackend.Pause();
                _compositionLayer?.ResetSmoothingHistory();
            }
            else
            {
                _userPaused = false;
                _compositionLayer?.ResetSmoothingHistory();
                _mainBackend.Play();
            }
        }

        public void SetSmoothPlaybackEnabled(bool enabled)
        {
            enableSmoothMotionPlayback = enabled;
            if (_frameSmoother != null)
                _frameSmoother.EnableMotionSmoothing = enabled;
            if (!enabled)
                _compositionLayer?.ResetSmoothingHistory();
            _compositionLayer?.MarkContentDirty();
        }

        public void SeekLocalMediaSeconds(double targetSeconds)
        {
            if (!CanSeekLocalMedia)
                return;

            double duration = _mainBackend.DurationSeconds;
            double clamped = Math.Max(0.0, Math.Min(targetSeconds, duration));
            _mainBackend.SeekToSeconds(clamped);

            _lastProcessedFrame = -1;
            _pendingSceneCutSnap = true;
            _temporalFilter?.ResetHistory();
            _compositionLayer?.ResetSmoothingHistory();
            _depthEstimator?.ResetPendingInference();

            if (IsPrebufferActive && _prebakeBackend != null && _prebakePrepared)
            {
                _depthCache?.Clear();
                _lastPrebakeSubmittedFrame = -1;
                _pendingPrebakeFrameIndex = -1;
                _prebakeReachedEnd = false;
                _prebakeCatchupSeekCooldown = 0.8f;
                _prebakeBackend.SeekToSeconds(clamped);
            }
        }

        public void SetDepthStrength(float value)
        {
            depthStrength = Mathf.Clamp(value, 0.0f, 0.08f);
            if (!_isRestoringPrefs)
                UserPreferences.SetDepthStrength(depthStrength);
            if (enableAutoDepthStrength && _hasAutoConvergenceSample)
            {
                float appliedConv = enableAutoConvergence ? _effectiveConvergence : convergence;
                _targetAutoDepthStrength = ComputeTargetAutoDepthStrength(appliedConv);
                _smoothedAutoDepthStrength = _targetAutoDepthStrength;
            }
            if (enableAutoConvergence || enableAutoDepthStrength)
                UpdateEffectiveStereoValues();
            ApplyShaderParameters();
        }

        public void SetConvergence(float value)
        {
            convergence = Mathf.Clamp01(value);
            if (!_isRestoringPrefs)
                UserPreferences.SetConvergence(convergence);
            if (enableAutoConvergence || enableAutoDepthStrength)
            {
                if (enableAutoDepthStrength && _hasAutoConvergenceSample)
                {
                    float appliedConv = enableAutoConvergence
                        ? Mathf.Clamp(_smoothedAutoConvergence + (convergence - 0.5f), 0.00f, 0.85f)
                        : convergence;
                    _targetAutoDepthStrength = ComputeTargetAutoDepthStrength(appliedConv);
                    _smoothedAutoDepthStrength = _targetAutoDepthStrength;
                }
                UpdateEffectiveStereoValues();
            }
            ApplyShaderParameters();
        }

        public void ToggleAutoConvergence()
        {
            SetAutoConvergence(!enableAutoConvergence);
        }

        public void SetAutoConvergence(bool enabled)
        {
            if (enableAutoConvergence == enabled)
                return;

            enableAutoConvergence = enabled;
            if (!_isRestoringPrefs)
                UserPreferences.SetAutoConvergence(enableAutoConvergence);
            if (enableAutoConvergence)
            {
                if (_hasAutoConvergenceSample)
                    _smoothedAutoConvergence = _targetAutoConvergence;
                else
                    _smoothedAutoConvergence = convergence;
            }
            UpdateEffectiveStereoValues();
            ApplyShaderParameters();
        }

        public void ToggleAutoDepthStrength()
        {
            SetAutoDepthStrength(!enableAutoDepthStrength);
        }

        public void SetAutoDepthStrength(bool enabled)
        {
            if (enableAutoDepthStrength == enabled)
                return;

            enableAutoDepthStrength = enabled;
            if (!_isRestoringPrefs)
                UserPreferences.SetAutoDepthStrength(enableAutoDepthStrength);
            if (enableAutoDepthStrength)
            {
                if (_hasAutoConvergenceSample)
                {
                    float appliedConv = enableAutoConvergence ? _effectiveConvergence : convergence;
                    _targetAutoDepthStrength = ComputeTargetAutoDepthStrength(appliedConv);
                    _smoothedAutoDepthStrength = _targetAutoDepthStrength;
                }
                else
                {
                    _targetAutoDepthStrength = depthStrength;
                    _smoothedAutoDepthStrength = depthStrength;
                }
            }
            UpdateEffectiveStereoValues();
            ApplyShaderParameters();
        }

        public void ToggleHandheldMotionSmoothing()
        {
            SetHandheldMotionSmoothing(!enableHandheldMotionSmoothing);
        }

        public void SetHandheldMotionSmoothing(bool enabled)
        {
            if (enableHandheldMotionSmoothing == enabled)
                return;

            enableHandheldMotionSmoothing = enabled;
            if (!_isRestoringPrefs)
                UserPreferences.SetHandheldSmoothing(enableHandheldMotionSmoothing);
            if (_temporalFilter != null)
            {
                _temporalFilter.EnableHandheldMotionSmoothing = enableHandheldMotionSmoothing;
                if (!enableHandheldMotionSmoothing)
                    _temporalFilter.CameraMotionLevel = 0f;
            }
        }

        private void ResetAutoConvergenceState()
        {
            _liveConvergenceAnalyzer?.Reset();
            _hasAutoConvergenceSample = false;
            _pendingSceneCutSnap = false;
            _liveAnalysisFrameCounter = 0;
            _targetAutoConvergence = 0.5f;
            _smoothedAutoConvergence = 0.5f;
            _targetAutoDepthStrength = depthStrength;
            _smoothedAutoDepthStrength = depthStrength;
            _currentFarDepth = 0.08f;
            _currentNearDepth = 0.85f;
            _currentDepthSpan = 0.77f;
            _currentDepthIqr = 0.35f;
            _currentMaxHorizontalJump = 0.20f;
            _currentDisocclusionRisk = 0.20f;
            _currentSideBorderNear = 0.45f;
            _currentCloseUpScore = 0.5f;
            _targetCameraMotion = 0f;
            _smoothedCameraMotion = 0f;
            if (_temporalFilter != null)
                _temporalFilter.CameraMotionLevel = 0f;
            _effectiveConvergence = convergence;
            _effectiveDepthStrength = depthStrength;
        }

        private void ApplyLiveConvergenceMeta(ConvergenceFrameMeta meta)
        {
            // Async GPU readback arrives 2-4 frames after the frame was rendered, so NEVER call
            // _temporalFilter.ResetHistory() here (TemporalDepthSmoothing.shader already handles true
            // scene cuts instantaneously via matched RGB motion on the exact frame of the cut!).
            ApplyConvergenceMetaInternal(meta, allowTemporalReset: false);
        }

        private void ApplyConvergenceMeta(ConvergenceFrameMeta meta)
        {
            ApplyConvergenceMetaInternal(meta, allowTemporalReset: true);
        }

        private void ApplyConvergenceMetaInternal(ConvergenceFrameMeta meta, bool allowTemporalReset)
        {
            if (!meta.IsValid)
                return;

            _targetAutoConvergence = meta.TargetConvergence;
            _currentFarDepth = meta.FarDepth;
            _currentNearDepth = meta.NearDepth;
            _currentDepthSpan = meta.DepthSpan;
            _currentDepthIqr = meta.DepthIqr;
            _currentMaxHorizontalJump = meta.MaxHorizontalJump;
            _currentDisocclusionRisk = meta.DisocclusionRisk;
            _currentSideBorderNear = meta.SideBorderNear;
            _currentCloseUpScore = meta.CloseUpScore;

            if (meta.IsSceneCut)
            {
                _targetCameraMotion = 0f;
                _smoothedCameraMotion = 0f;
                if (allowTemporalReset && Mathf.Abs(meta.TargetConvergence - _smoothedAutoConvergence) > 0.04f)
                    _temporalFilter?.ResetHistory();
            }
            else
            {
                _targetCameraMotion = meta.MotionLevel;
            }

            if (!_hasAutoConvergenceSample || meta.IsSceneCut)
            {
                _pendingSceneCutSnap = true;
                _smoothedAutoConvergence = _targetAutoConvergence;
                float snappedConv = enableAutoConvergence
                    ? Mathf.Clamp(_smoothedAutoConvergence + (convergence - 0.5f), 0.00f, 0.85f)
                    : convergence;
                _targetAutoDepthStrength = ComputeTargetAutoDepthStrength(snappedConv);
                _smoothedAutoDepthStrength = _targetAutoDepthStrength;
                _hasAutoConvergenceSample = true;
                UpdateEffectiveStereoValues();
                ApplyShaderParameters();
                return;
            }

            _hasAutoConvergenceSample = true;
        }

        private void UpdateDynamicConvergence()
        {
            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0.001f, 0.1f);

            // Fast attack / smooth release for handheld camera motion level
            if (enableHandheldMotionSmoothing)
            {
                float motionTau = _targetCameraMotion > _smoothedCameraMotion ? 0.12f : 0.45f;
                float motionFactor = 1f - Mathf.Exp(-dt / motionTau);
                _smoothedCameraMotion = Mathf.Lerp(_smoothedCameraMotion, _targetCameraMotion, motionFactor);
                if (_temporalFilter != null)
                {
                    _temporalFilter.EnableHandheldMotionSmoothing = true;
                    _temporalFilter.CameraMotionLevel = _smoothedCameraMotion;
                }
            }
            else
            {
                _smoothedCameraMotion = 0f;
                if (_temporalFilter != null)
                {
                    _temporalFilter.EnableHandheldMotionSmoothing = false;
                    _temporalFilter.CameraMotionLevel = 0f;
                }
            }

            if ((!enableAutoConvergence && !enableAutoDepthStrength) || !_hasAutoConvergenceSample)
                return;

            float handheldBoost = enableHandheldMotionSmoothing ? _smoothedCameraMotion : 0f;

            if (enableAutoConvergence)
            {
                if (_pendingSceneCutSnap)
                {
                    _smoothedAutoConvergence = _targetAutoConvergence;
                }
                else
                {
                    float effectiveDeadzone = autoConvergenceDeadzone * Mathf.Lerp(1f, 1.8f, handheldBoost);
                    float effectiveSmoothTime = autoConvergenceSmoothTime * Mathf.Lerp(1f, 2.2f, handheldBoost);

                    float delta = _targetAutoConvergence - _smoothedAutoConvergence;
                    if (Mathf.Abs(delta) > effectiveDeadzone)
                    {
                        float smoothFactor = 1f - Mathf.Exp(-dt / Mathf.Max(0.05f, effectiveSmoothTime));
                        float step = delta * smoothFactor;
                        float maxStep = autoConvergenceMaxSlewPerSec * dt;
                        _smoothedAutoConvergence += Mathf.Clamp(step, -maxStep, maxStep);
                    }
                }
            }

            if (enableAutoDepthStrength)
            {
                float appliedConv = enableAutoConvergence
                    ? Mathf.Clamp(_smoothedAutoConvergence + (convergence - 0.5f), 0.00f, 0.85f)
                    : convergence;
                _targetAutoDepthStrength = ComputeTargetAutoDepthStrength(appliedConv);

                if (_pendingSceneCutSnap)
                {
                    _smoothedAutoDepthStrength = _targetAutoDepthStrength;
                }
                else
                {
                    float effectiveDeadzone = autoDepthDeadzone * Mathf.Lerp(1f, 1.8f, handheldBoost);
                    float delta = _targetAutoDepthStrength - _smoothedAutoDepthStrength;
                    if (Mathf.Abs(delta) > effectiveDeadzone)
                    {
                        // Pull down promptly when comfort/immersion guardrails tighten; deepen silkily when shots open up
                        float baseTau = delta < 0f ? autoDepthSmoothTimeDown : autoDepthSmoothTimeUp;
                        float effectiveTau = baseTau * Mathf.Lerp(1f, delta < 0f ? 1.2f : 1.9f, handheldBoost);
                        float smoothFactor = 1f - Mathf.Exp(-dt / Mathf.Max(0.05f, effectiveTau));
                        float step = delta * smoothFactor;
                        float maxStep = autoDepthMaxSlewPerSec * dt;
                        _smoothedAutoDepthStrength += Mathf.Clamp(step, -maxStep, maxStep);
                    }
                }
            }

            _pendingSceneCutSnap = false;
            UpdateEffectiveStereoValues();
            ApplyDynamicStereoFloatsOnly();
        }

        private void ApplyDynamicStereoFloatsOnly()
        {
            if (stereoMaterial == null)
                return;

            float appliedStrength = ((enableAutoDepthStrength || enableAutoConvergence) && _hasAutoConvergenceSample)
                ? _effectiveDepthStrength
                : depthStrength;
            float appliedConvergence = (enableAutoConvergence && _hasAutoConvergenceSample)
                ? _effectiveConvergence
                : convergence;

            // Update shader uniforms silently without calling MarkContentDirty() or JNI every VR frame;
            // the OpenXR Composition Layer picks up the updated uniforms automatically on the next video/depth frame.
            if (float.IsNaN(_lastAppliedStereoStrength) || Mathf.Abs(appliedStrength - _lastAppliedStereoStrength) > 1e-5f)
            {
                _lastAppliedStereoStrength = appliedStrength;
                stereoMaterial.SetFloat(DepthStrengthId, appliedStrength);
            }
            if (float.IsNaN(_lastAppliedStereoConvergence) || Mathf.Abs(appliedConvergence - _lastAppliedStereoConvergence) > 1e-5f)
            {
                _lastAppliedStereoConvergence = appliedConvergence;
                stereoMaterial.SetFloat(ConvergenceId, appliedConvergence);
            }
        }

        /// <summary>
        /// Computes the optimal per-frame 3D stereo depth strength that brings out maximum perceived
        /// 3D volume on every shot while enforcing physical VR comfort & immersion guardrails:
        ///   1. Depth-span equalization (boosts compressed/shallow shots so they feel richly 3D)
        ///   2. Volumetric layering & shot-scale scaling (opens up wide vistas, keeps close-up faces natural)
        ///   3. Far-plane divergence ceiling (prevents painful wall-eyed eye strain)
        ///   4. Near-plane pop-out ceiling (prevents double vision / vergence-accommodation fatigue)
        ///   5. Epipolar disocclusion & cliff ceiling (prevents stretched halos/tearing on sharp silhouettes)
        ///   6. Stereo window border-violation ceiling (prevents floating foreground from clipping screen edges)
        ///   7. Handheld motion comfort attenuation + flat/title-card noise gate
        /// </summary>
        private float GetEffectiveMaxFarParallaxShift()
        {
            if (!enforceNonDivergentComfortLimit)
                return maxFarParallaxShift;

            // Optical infinity (parallel eyes, zero outward eye divergence) occurs when total screen
            // separation equals viewer IPD (~63 mm) -> per-eye UV shift = 0.5 * IPD / PhysicalArcWidth.
            // Keep a minimum cinema floor of 0.010 so scaling up the screen doesn't flatten 3D depth.
            float arcWidth = _curvedScreen != null ? _curvedScreen.PhysicalArcWidthMeters : 5.34f;
            float ipdSafePerEyeShift = (0.5f * comfortIpdMeters) / Mathf.Max(1.0f, arcWidth);
            return Mathf.Clamp(ipdSafePerEyeShift * 1.45f, 0.010f, maxFarParallaxShift);
        }

        private float ComputeTargetAutoDepthStrength(float appliedConvergence)
        {
            if (depthStrength <= 0.0001f)
                return 0f;

            // User's depth slider acts as intensity scaling around default 0.032 (0.5x = subtle, 1.0x = cinema, 1.5x = bold)
            float userIntensity = depthStrength / ReferenceAutoDepthStrength;

            // 1. Flat / title-card / fade-to-black protection: avoid amplifying depth-model noise on 2D frames
            float signalConfidence = Mathf.SmoothStep(0.05f, 0.22f, _currentDepthSpan);

            // 2. Depth-span equalization: expand compressed frames toward full comfortable binocular depth volume
            float effectiveSpan = Mathf.Max(_currentDepthSpan, 0.30f);
            float targetSpanShift = autoDepthTargetSpanShift * userIntensity;
            float idealFromSpan = targetSpanShift / effectiveSpan;

            // 3. Shot-scale & volumetric richness shaping:
            //    Wide establishing shots reward extra depth; tight close-ups stay sculpted without flattening
            float shotScaleFactor = Mathf.Lerp(1.15f, 0.88f, _currentCloseUpScore);
            float richnessFactor = Mathf.Lerp(0.92f, 1.10f, Mathf.InverseLerp(0.12f, 0.42f, _currentDepthIqr));
            float desiredStrength = idealFromSpan * shotScaleFactor * richnessFactor;

            // 4. Hard optical & immersion guardrails (independent of aggressive span boosting):
            //    4a. IPD-safe far-plane uncrossed divergence guardrail (prevents outward eye divergence headaches)
            float farSpan = Mathf.Max(0.06f, appliedConvergence - _currentFarDepth);
            float maxByFar = GetEffectiveMaxFarParallaxShift() / farSpan;

            //    4b. Near-plane crossed pop-out guardrail
            float nearSpan = Mathf.Max(0.06f, _currentNearDepth - appliedConvergence);
            float maxByNear = maxNearParallaxShift / nearSpan;

            //    4c. Epipolar horizontal disocclusion / halo-tearing guardrail
            float maxByDisocclusion = maxDisocclusionShift / Mathf.Max(0.18f, _currentMaxHorizontalJump);
            float cliffAttenuation = Mathf.Lerp(1.0f, 0.86f, _currentDisocclusionRisk);

            //    4d. Left/Right screen-edge stereo window-violation guardrail
            float edgePopOut = Mathf.Max(0f, _currentSideBorderNear - appliedConvergence);
            float maxByBorder = edgePopOut > 0.08f
                ? (maxBorderPopOutShift / edgePopOut)
                : autoDepthMaxStrength;

            //    4e. Handheld / rapid camera motion comfort attenuation
            float motionLevel = enableHandheldMotionSmoothing ? _smoothedCameraMotion : Mathf.Clamp01(_targetCameraMotion);
            float motionAttenuation = Mathf.Lerp(1.0f, 0.84f, motionLevel);

            float immersionCeiling = Mathf.Min(maxByFar, Mathf.Min(maxByNear, Mathf.Min(maxByDisocclusion, maxByBorder)));
            float boundedStrength = Mathf.Min(desiredStrength * cliffAttenuation, immersionCeiling) * motionAttenuation;

            // Blend down smoothly on nearly-flat 2D title cards / fades so noise never shimmers
            float flatFallback = Mathf.Min(depthStrength * 0.45f, autoDepthMinStrength);
            float blended = Mathf.Lerp(flatFallback, boundedStrength, signalConfidence);

            float minFloor = Mathf.Min(autoDepthMinStrength * Mathf.Clamp01(userIntensity), depthStrength);
            float maxCap = Mathf.Clamp(autoDepthMaxStrength, minFloor, 0.08f);
            return Mathf.Clamp(blended, minFloor, maxCap);
        }

        private void UpdateEffectiveStereoValues()
        {
            // When Auto-Convergence is enabled, the user's convergence slider acts as a comfort trim/offset around 0.5,
            // allowing full accurate dynamic range from 0.00 (deep wide vistas) up to 0.85 (tight close-ups).
            float userBias = convergence - 0.5f;
            _effectiveConvergence = enableAutoConvergence
                ? Mathf.Clamp(_smoothedAutoConvergence + userBias, 0.00f, 0.85f)
                : convergence;

            if (depthStrength <= 0.0001f)
            {
                _effectiveDepthStrength = 0f;
                return;
            }

            if (enableAutoDepthStrength && _hasAutoConvergenceSample)
            {
                _effectiveDepthStrength = Mathf.Clamp(_smoothedAutoDepthStrength, 0f, 0.08f);
                return;
            }

            if (enableAutoConvergence && _hasAutoConvergenceSample)
            {
                // IPD-safe far-plane divergence guardrail when only Auto-Convergence is active
                float farSpan = Mathf.Max(0.05f, _effectiveConvergence - _currentFarDepth);
                float maxAllowed = GetEffectiveMaxFarParallaxShift() / farSpan;
                float comfortRatio = Mathf.Clamp01(maxAllowed / depthStrength);
                _effectiveDepthStrength = depthStrength * Mathf.Lerp(0.75f, 1.0f, comfortRatio);
            }
            else
            {
                _effectiveDepthStrength = depthStrength;
            }
        }

        public void SetTemporalSmoothing(float alpha)
        {
            _temporalFilter.SmoothingAlpha = alpha;
        }

        public void SetScreenCurvature(float curvature)
        {
            _curvedScreen?.SetCurvature(curvature);
        }

        public void ToggleScreenFlatCurved()
        {
            _curvedScreen?.ToggleFlatCurved();
        }

        public void SetScreenDistance(float distanceMeters)
        {
            if (_curvedScreen == null)
                return;
            Transform head = Camera.main != null ? Camera.main.transform : null;
            _curvedScreen.SetDistance(distanceMeters, head);
        }

        public void SetScreenScale(float scale)
        {
            if (_curvedScreen == null)
                return;
            Transform head = Camera.main != null ? Camera.main.transform : null;
            _curvedScreen.SetScale(scale, head);
        }

        private void HandleScreenScaleChanged(float newScale)
        {
            OnScreenScaleChanged?.Invoke(newScale);
        }

        private void HandleScreenLayoutCommitted(float newDistance, float newScale)
        {
            // Intentionally not persisted: screen always resets to default on app start.
        }

        private void HandleScreenWallSnapChanged(bool isSnapped, bool triggeredManually)
        {
            OnScreenWallSnapChanged?.Invoke(isSnapped, triggeredManually);
        }

        public bool SnapScreenToTheaterWall()
        {
            if (_curvedScreen == null)
                return false;
            Transform head = Camera.main != null ? Camera.main.transform : null;
            return _curvedScreen.SnapToActiveTheaterWall(head, triggeredManually: false);
        }

        public void UnsnapScreenFromTheaterWall(Vector3? targetForwardDirection = null)
        {
            if (_curvedScreen == null)
                return;
            Transform head = Camera.main != null ? Camera.main.transform : null;
            _curvedScreen.UnsnapFromWall(head, keepGrabbing: false, pointerRay: null, targetForwardDirection: targetForwardDirection);
        }

        public void RecenterScreen()
        {
            Transform head = Camera.main != null ? Camera.main.transform : null;
            if (_curvedScreen != null)
            {
                _curvedScreen.RecenterInFrontOfHead(head);
            }
            if (head != null)
                OnRecenterRequested?.Invoke(head);
        }

        public void ToggleInvertDepth()
        {
            invertDepth = !invertDepth;
            ApplyShaderParameters();
            OnPlaybackStateChanged?.Invoke();
        }

        public void SetViewMode(int modeIndex)
        {
            viewMode = (StereoViewMode)Mathf.Clamp(modeIndex, 0, 6);
            if (_isBrowserMode)
                _browserManualStereoOverride = true;
            if (!_isRestoringPrefs && !_isBrowserMode &&
                (viewMode == StereoViewMode.VR_Stereo || viewMode == StereoViewMode.VR_Flat_2D))
            {
                UserPreferences.SetPrefer3D(viewMode != StereoViewMode.VR_Flat_2D);
            }
            if (_isBrowserMode)
            {
                if (IsDepthBypassed)
                {
                    CancelBrowserFullscreenCaching(restoreVideoIfBursted: true);
                }
                else
                {
                    _browserNeedsDepth = true;
                    if (_browserBackend != null && _browserBackend.IsFullscreenVideo &&
                        enableWebLookaheadPrebuffer && _browserCacheMode == BrowserFullscreenCacheMode.None)
                    {
                        BeginBrowserFullscreenCaching();
                    }
                }
            }
            ApplyShaderParameters();
            UpdateDisplayRefreshRateForCurrentState();
        }

        public void SetModelPreset(int presetIndex)
        {
            DepthModelPreset target = (DepthModelPreset)Mathf.Clamp(presetIndex, 0, 2);
            if (IsWebModelRestrictedToFastAndTurbo && target == DepthModelPreset.MiDaS224x128_Balanced)
            {
                if (_depthEstimator != null && _depthEstimator.ActivePreset != DepthModelPreset.MiDaS224x128_Balanced)
                    return;
                target = DepthModelPreset.MiDaS160x96_Turbo;
            }

            if (!(IsWebModelRestrictedToFastAndTurbo && _browserUsingLowResFallback && _preferredHighResPreset == DepthModelPreset.MiDaS224x128_Balanced))
            {
                _preferredHighResPreset = target;
                _browserUsingLowResFallback = false;
            }
            _temporalFilter.ResetHistory();
            _depthEstimator.SwitchModel(target);

            if (_isBrowserMode && _browserBackend != null && _browserBackend.IsFullscreenVideo &&
                enableWebLookaheadPrebuffer && !IsDepthBypassed)
            {
                // If MSE Twin Lookahead is already active, keep twin <video> alive and rewind it in-place (zero rebuild!)
                if ((_browserCacheMode == BrowserFullscreenCacheMode.TwinLookaheadPlaying ||
                     _browserCacheMode == BrowserFullscreenCacheMode.TwinLookaheadBuffering) &&
                    _browserBackend.IsTwinLookaheadActive)
                {
                    RestartBrowserTwinForModelSwitch();
                    return;
                }

                // If Media3 Lookahead is already prepared, simply re-seek and re-buffer with the new model!
                if ((_browserCacheMode == BrowserFullscreenCacheMode.Media3Playing ||
                     _browserCacheMode == BrowserFullscreenCacheMode.Media3Buffering) &&
                    _prebakePrepared && _prebakeBackend != null)
                {
                    long curFrame = ComputeBrowserVideoFrame(_browserBackend.VideoPositionMs);
                    long totalFrames = _prebakeBackend.FrameCount;
                    if (_browserCacheMode != BrowserFullscreenCacheMode.Media3Buffering)
                        _browserWasPlayingBeforeBuffer = !_browserBackend.IsVideoPaused;
                    _depthCache.Clear();
                    ResetAutoConvergenceState();
                    _depthEstimator.ResetPendingInference();
                    _pendingPrebakeFrameIndex = -1;
                    _lastPrebakeSubmittedFrame = -1;
                    _prebakeReachedEnd = false;
                    _appliedPrebakeSpeed = -1f;
                    _browserStartFrame = curFrame;
                    _bufferTargetFrame = curFrame + initialPrebufferFrames;
                    if (totalFrames > 0)
                        _bufferTargetFrame = Math.Min(_bufferTargetFrame, Math.Max(curFrame + 1, totalFrames - 2));
                    _browserBackend.SetActiveVideoPaused(true);
                    _browserCacheMode = BrowserFullscreenCacheMode.Media3Buffering;
                    _depthEstimator.IsPrebaking = true;
                    _prebakeBackend.SeekToFrame(curFrame);
                    ApplyPrebakeSpeedIfChanged(2.0f);
                    _prebakeBackend.Play();
                    return;
                }

                // Otherwise cleanly restore playback state first, then start fresh fullscreen caching
                CancelBrowserFullscreenCaching(restoreVideoIfBursted: true);
                BeginBrowserFullscreenCaching();
                return;
            }

            if (IsPrebufferActive && _mainPrepared && _mainBackend != null)
            {
                long resumeFrame = Math.Max(0L, _mainBackend.Frame);
                RestartPrebakeFromFrame(resumeFrame);
            }
        }

        public void ApplyShaderParameters()
        {
            bool depthActive = !IsDepthBypassed;
            // When local lookahead pre-buffering is active, disable main-player paired LiteRT so _mainBackend
            // has ZERO OpenCL GPU contention while playing 30/60 FPS video!
            bool mainPaired = depthActive && !IsPrebufferActive;
            int mainPairedInt = mainPaired ? 1 : 0;
            if (_mainBackend != null && _lastSentMainPairedDepth != mainPairedInt)
            {
                _lastSentMainPairedDepth = mainPairedInt;
                _mainBackend.SetPairedDepthEnabled(mainPaired);
            }
            // In browser mode, enable live paired depth in fullscreen OR when user explicitly enables 3D mode
            bool browserLivePaired = depthActive && _isBrowserMode && _browserBackend != null &&
                                     (_browserBackend.IsFullscreenVideo || _browserManualStereoOverride) && !IsBrowserCacheWriteActive;
            int browserPairedInt = browserLivePaired ? 1 : 0;
            if (_browserBackend != null && _lastSentBrowserPairedDepth != browserPairedInt)
            {
                _lastSentBrowserPairedDepth = browserPairedInt;
                _browserBackend.SetPairedDepthEnabled(browserLivePaired);
            }

            if (_depthCache != null)
                _depthCache.InvertDepthForAnalysis = invertDepth;

            if (stereoMaterial == null)
                return;

            float appliedStrength = ((enableAutoDepthStrength || enableAutoConvergence) && _hasAutoConvergenceSample)
                ? _effectiveDepthStrength
                : depthStrength;
            float appliedConvergence = (enableAutoConvergence && _hasAutoConvergenceSample)
                ? _effectiveConvergence
                : convergence;

            _lastAppliedStereoStrength = appliedStrength;
            _lastAppliedStereoConvergence = appliedConvergence;
            stereoMaterial.SetFloat(DepthStrengthId, appliedStrength);
            stereoMaterial.SetFloat(ConvergenceId, appliedConvergence);
            stereoMaterial.SetFloat(ViewModeId, (float)viewMode);
            stereoMaterial.SetFloat(InvertDepthId, invertDepth ? 1.0f : 0.0f);
            stereoMaterial.SetFloat(SharpnessId, Mathf.Clamp01(screenSharpness));
            _compositionLayer?.MarkContentDirty();
        }
    }
}
