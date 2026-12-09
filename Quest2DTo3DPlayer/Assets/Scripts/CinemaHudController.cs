using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;
using UnityEngine.XR;

namespace Quest2DTo3D
{
    /// <summary>
    /// STAGE3D Spatial Cinema VR HUD — redesigned from Stitch project "STAGE3D — Design System".
    /// Features:
    ///   - Floating Spatial Playback Dock (bottom-centered with champagne-gold hero play ring,
    ///     ±15s skip, timeline seeker, Browser toggle, and luminous cyan VR 3D mode switch)
    ///   - Main Spatial Shell with Left Navigation Rail (Home, Library, Conversions, Settings)
    ///     and live Virtual Cinema status pill
    ///   - Home: 2x2 large cinematic media cards, filters, Convert to 3D & Launch Cinema CTAs
    ///   - Library: 3x2 paginated local media grid with dynamic folder filter chips
    ///   - Conversions: Real-time 2D-to-3D Depth Engine view with dual-tone Champagne Gold & Cyan
    ///     radial ring, Depth Intensity presets, and Spatial Output switches
    ///   - Settings: Screen & Beach Environment sliders and quick presets
    /// </summary>
    public class CinemaHudController : MonoBehaviour
    {
        [SerializeField] private Quest2DTo3DPlayerController playerController;
        [SerializeField] private DepthEstimator depthEstimator;
        [SerializeField] private BeachEnvironmentController beachEnvironment;

        [Header("HUD Auto-Hide")]
        [SerializeField] private bool autoHideWhenUnpointed = true;
        [SerializeField] private float autoHideDelaySeconds = 6.0f;
        [SerializeField] private float hudFadeOutDuration = 0.75f;
        [SerializeField] private float hudFadeInDuration = 0.16f;

        // Legacy serialized fields kept so existing QuestCinema.unity scene references stay warning-free
        [HideInInspector, SerializeField] private Button playPauseButton;
        [HideInInspector, SerializeField] private Button nextVideoButton;
        [HideInInspector, SerializeField] private Button browserButton;
        [HideInInspector, SerializeField] private Button viewModeButton;
        [HideInInspector, SerializeField] private Button modelSwitchButton;
        [HideInInspector, SerializeField] private Button autoConvergenceButton;
        [HideInInspector, SerializeField] private Button autoDepthButton;
        [HideInInspector, SerializeField] private Button handheldSmoothingButton;
        [HideInInspector, SerializeField] private Button timeOfDayButton;
        [HideInInspector, SerializeField] private Button environmentToggleButton;
        [HideInInspector, SerializeField] private Button screenFlatToggleButton;
        [HideInInspector, SerializeField] private Button screenResetButton;
        [HideInInspector, SerializeField] private Slider depthStrengthSlider;
        [HideInInspector, SerializeField] private Slider convergenceSlider;
        [HideInInspector, SerializeField] private Slider smoothingSlider;
        [HideInInspector, SerializeField] private Slider screenCurveSlider;
        [HideInInspector, SerializeField] private Slider screenDistanceSlider;
        [HideInInspector, SerializeField] private Slider screenSizeSlider;
        [HideInInspector, SerializeField] private Slider sunElevationSlider;
        [HideInInspector, SerializeField] private Slider sunAzimuthSlider;
        [HideInInspector, SerializeField] private TMP_Text statusLabel;
        [HideInInspector, SerializeField] private TMP_Text depthValueLabel;
        [HideInInspector, SerializeField] private TMP_Text convergenceValueLabel;
        [HideInInspector, SerializeField] private TMP_Text smoothingValueLabel;
        [HideInInspector, SerializeField] private TMP_Text screenCurveValueLabel;
        [HideInInspector, SerializeField] private TMP_Text screenDistanceValueLabel;
        [HideInInspector, SerializeField] private TMP_Text screenSizeValueLabel;
        [HideInInspector, SerializeField] private TMP_Text sunElevationValueLabel;
        [HideInInspector, SerializeField] private TMP_Text sunAzimuthValueLabel;
        [HideInInspector, SerializeField] private TMP_Text viewModeLabel;
        [HideInInspector, SerializeField] private TMP_Text modelSwitchLabel;
        [HideInInspector, SerializeField] private TMP_Text sourceLabel;
        [HideInInspector, SerializeField] private TMP_Text browserButtonLabel;
        [HideInInspector, SerializeField] private TMP_Text autoConvergenceLabel;
        [HideInInspector, SerializeField] private TMP_Text autoDepthLabel;
        [HideInInspector, SerializeField] private TMP_Text handheldSmoothingLabel;
        [HideInInspector, SerializeField] private TMP_Text timeOfDayLabel;
        [HideInInspector, SerializeField] private TMP_Text environmentToggleLabel;
        [HideInInspector, SerializeField] private TMP_Text screenFlatToggleLabel;

        private enum ShellTab
        {
            Home = 0,
            Library = 1,
            Conversions = 2,
            Settings = 3
        }

        // Dock proximity & layout constants (ergonomic Quest 1.42m optical comfort zone — strictly upright unless near floor)
        private const float DockDefaultDistance = 1.42f;
        private const float DockVerticalOffset = -0.24f;
        private const float DockPitchTiltDegrees = 0f;
        private const float DockCanvasScale = 0.00098f;
        private const float DockWidth = 940f;
        private const float DockCompactHeight = 82f;
        private const float DockExpandedHeight = 132f;

        // Frameless Centered Horizon OS Menu dimensions
        private const float ShellWidth = 868f;
        private const float ShellHeight = 588f;
        private const float RailWidth = 204f;

        private MovableHudPanel _movablePanel;
        private bool _userMovedHud;
        private bool _hasAlignedToTrackedHead;
        private float _startupElapsed;
        private Vector3 _initialHeadLocalPos;
        private Quaternion _initialHeadLocalRot = Quaternion.identity;

        // Shared style resources
        private Shader _glassShader;
        private TMP_FontAsset _sdfFont;

        // Floating Spatial Playback Dock
        private RectTransform _dockRt;
        private Image _dockBg;
        private BoxCollider _dockCollider;
        private RectTransform _transportRowRt;
        private TMP_Text _nowPlayingTitle;
        private GameObject _seekerRow;
        private Slider _seekerSlider;
        private TMP_Text _seekerElapsedLabel;
        private TMP_Text _seekerDurationLabel;
        private bool _isDockExpanded;
        private float _seekerRefreshTimer;
        private float _lastSeekerUserInputTime = -10f;
        private float _lastSeekDispatchTime = -10f;
        private bool _hasPendingSeek;
        private double _pendingSeekSeconds;

        private Button _shellToggleBtn;
        private Image _shellToggleBg;
        private TMP_Text _shellToggleLabel;
        private Image _shellToggleIconImg;
        private Button _bookmarksBtn;
        private Image _bookmarksBtnBg;
        private Image _bookmarksBtnIconImg;
        private Button _browserBtn;
        private Image _browserBtnBg;
        private TMP_Text _browserBtnLabel;
        private Image _browserBtnIconImg;
        private Button _theaterBtn;
        private Image _theaterBtnBg;
        private TMP_Text _theaterBtnLabel;
        private Image _theaterBtnIconImg;
        private Image _dockShadowImg;
        private Button _rewindBtn;
        private Button _playPauseBtn;
        private Image _playPauseIconImg;
        private Button _forwardBtn;
        private Button _stopBtn;
        private ToggleSwitchSlot _dock3DSwitch;

        // Main Spatial Window + Left Navigation Rail
        private GameObject _spatialShellPanel;
        private ShellTab _activeTab = ShellTab.Home;
        private readonly List<NavItemSlot> _navItems = new List<NavItemSlot>();
        private TMP_Text _railCinemaModeLabel;
        private Image _railCinemaDot;

        // Tab Root Containers
        private GameObject _homeTabRoot;
        private GameObject _libraryTabRoot;
        private GameObject _conversionsTabRoot;
        private GameObject _settingsTabRoot;

        // Home Tab (2x2 Recent Videos Grid)
        private MediaThumbnailLoader _thumbnailLoader;
        private readonly List<MediaCardSlot> _homeCards = new List<MediaCardSlot>();
        private readonly List<FilterChipSlot> _homeFilterChips = new List<FilterChipSlot>();
        private int _homeFilterIndex = 0; // 0=All Media, 1=3D & Converted, 2=Curved Cinema
        private TMP_Text _homeScreenArcLabel;
        private GameObject _homeEmptyState;

        // Library Tab (3x2 Full Local Videos Grid + Pagination)
        private const int LibGridColumns = 3;
        private const int LibGridRows = 2;
        private const int LibItemsPerPage = LibGridColumns * LibGridRows;
        private TMP_Text _libCountLabel;
        private TMP_Text _libPageLabel;
        private TMP_Text _libEmptyLabel;
        private Button _libPrevPageBtn;
        private Button _libNextPageBtn;
        private readonly List<MediaCardSlot> _libCards = new List<MediaCardSlot>();
        private readonly List<FilterChipSlot> _libFolderChips = new List<FilterChipSlot>();
        private readonly List<LocalMediaItem> _filteredMedia = new List<LocalMediaItem>();
        private string _activeFolderFilter = "All";
        private int _currentPage = 0;

        // Conversions Tab (2D-to-3D Depth Synthesis Engine View)
        private Image _convStatusBadgeBg;
        private TMP_Text _convStatusBadgeLabel;
        private TMP_Text _convMediaTitleLabel;
        private TMP_Text _convProgressPctLabel;
        private TMP_Text _convStatsLabel;
        private Button _convPlayPauseBtn;
        private TMP_Text _convPlayPauseLabel;
        private Button _convToggle3DBtn;
        private Image _convToggle3DBg;
        private TMP_Text _convToggle3DLabel;
        private Button _convInvertDepthBtn;
        private Image _convInvertDepthBg;
        private TMP_Text _convInvertDepthLabel;
        private readonly List<SegmentBtnSlot> _modeSegmentBtns = new List<SegmentBtnSlot>();
        private readonly List<SegmentBtnSlot> _modelSegmentBtns = new List<SegmentBtnSlot>();
        private readonly List<SegmentBtnSlot> _depthPresetBtns = new List<SegmentBtnSlot>();
        private ToggleSwitchSlot _convCurvedSwitch;
        private ToggleSwitchSlot _convAutoDepthSwitch;
        private ToggleSwitchSlot _convAutoConvSwitch;
        private TMP_Text _convSpecFormatLabel;

        // Settings Tab (Screen & Beach Environment Controls)
        private Slider _uiDepthSlider;
        private TMP_Text _uiDepthVal;
        private Slider _uiSizeSlider;
        private TMP_Text _uiSizeVal;
        private Slider _uiDistSlider;
        private TMP_Text _uiDistVal;
        private Slider _uiCurveSlider;
        private TMP_Text _uiCurveVal;
        private Slider _uiSunHeightSlider;
        private TMP_Text _uiSunHeightVal;
        private Slider _uiSunAngleSlider;
        private TMP_Text _uiSunAngleVal;
        private Slider _uiEnvSoundSlider;
        private TMP_Text _uiEnvSoundVal;
        private Slider _uiUpscaleSlider;
        private TMP_Text _uiUpscaleVal;
        private Button _uiFlatCurvedBtn;
        private TMP_Text _uiFlatCurvedLabel;
        private Button _uiEnvBtn;
        private TMP_Text _uiEnvLabel;
        private Button _uiTimeBtn;
        private TMP_Text _uiTimeLabel;
        private Button _uiSpatialSoundBtn;
        private TMP_Text _uiSpatialSoundLabel;
        private Button _uiLoungeMusicBtn;
        private TMP_Text _uiLoungeMusicLabel;
        private Button _uiTheaterWallBtn;
        private Image _uiTheaterWallBg;
        private TMP_Text _uiTheaterWallLabel;
        private GameObject _legalComplianceModal;
        private TMP_Text _legalStoreStatusLabel;
        private LoungeChairController _loungeChair;
        private bool _hasAutoMovedHudForCurrentSnapSide;

        // Development Debug Telemetry Panel
        private GameObject _devDebugPanel;
        private TMP_Text _devDebugText;
        private Button _devModelBtn;
        private TMP_Text _devModelBtnLabel;

        private float _uiRefreshTimer;

        // Auto-hide visibility state
        private Canvas _hudCanvas;
        private CanvasGroup _hudCanvasGroup;
        private BrowserHudController _browserHud;
        private UniversalAdditionalCameraData _mainCamUrpData;
        private ScreenCornerGrips _screenCornerGrips;
        private bool? _lastOpaqueTexRequested;
        private static readonly int HasOpaqueTexShaderId = Shader.PropertyToID("_VisionOsHasOpaqueTex");
        private bool _pointerOnHudThisFrame;
        private float _timeSincePointerLeftHud;
        private float _hudVisibilityAlpha = 1f;

        public event Action<bool> OnDrawerOpenChanged;
        public bool IsAnyDrawerOpen => _spatialShellPanel != null && _spatialShellPanel.activeSelf;
        public bool IsHudVisible => _hudVisibilityAlpha >= 0.25f;

        public void NotifyPointerOnHud()
        {
            _pointerOnHudThisFrame = true;
        }

        public void WakeHud()
        {
            bool wasHidden = _hudVisibilityAlpha < 0.35f;
            _pointerOnHudThisFrame = true;
            _timeSincePointerLeftHud = 0f;
            if (wasHidden)
            {
                RefreshSeekerProgress();
                RefreshAllUiState();

                // Smart Gaze-Summon: smoothly glide to comfortable gaze if looking >38° away when waking
                if (Camera.main != null && (_movablePanel == null || !_movablePanel.IsBeingMoved))
                {
                    Transform head = Camera.main.transform;
                    Vector3 toHudXZ = Vector3.ProjectOnPlane(transform.position - head.position, Vector3.up);
                    Vector3 gazeXZ = Vector3.ProjectOnPlane(head.forward, Vector3.up);
                    if (toHudXZ.sqrMagnitude > 0.01f && gazeXZ.sqrMagnitude > 0.01f)
                    {
                        if (Vector3.Angle(gazeXZ.normalized, toHudXZ.normalized) > 38f)
                            GlideHudToComfortableGaze(head);
                    }
                }
            }
        }

        public void GlideHudToComfortableGaze(Transform head)
        {
            if (head == null) return;
            Vector3 flatFwd = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (flatFwd.sqrMagnitude < 0.001f)
                flatFwd = Vector3.forward;
            flatFwd.Normalize();

            Vector3 targetPos = head.position + flatFwd * DockDefaultDistance + Vector3.up * DockVerticalOffset;
            Quaternion targetRot = Quaternion.LookRotation(flatFwd, Vector3.up);

            if (_movablePanel != null)
                _movablePanel.SmoothGlideTo(targetPos, targetRot);
            else
            {
                transform.position = targetPos;
                transform.rotation = targetRot;
            }
        }

        private class NavItemSlot
        {
            public ShellTab Tab;
            public Button Button;
            public Image Bg;
            public Image IconImage;
            public TMP_Text IconLabel;
            public TMP_Text TitleLabel;
        }

        private class MediaCardSlot
        {
            public GameObject Root;
            public Button Button;
            public Image Bg;
            public RawImage Thumbnail;
            public GameObject PlayRingOverlay;
            public GameObject FormatBadge;
            public Image FormatBadgeBg;
            public TMP_Text FormatBadgeLabel;
            public GameObject DurationBadge;
            public TMP_Text DurationLabel;
            public TMP_Text Title;
            public TMP_Text Meta;
            public LocalMediaItem BoundItem;
            public float Width;
            public float Height;
            public float Radius;
        }

        private class FilterChipSlot
        {
            public GameObject Root;
            public Button Button;
            public Image Bg;
            public TMP_Text Label;
            public string Key;
            public float Width;
            public float Height;
        }

        private class ToggleSwitchSlot
        {
            public Button Button;
            public Image TrackBg;
            public RectTransform ThumbRt;
            public Image ThumbBg;
            public TMP_Text CaptionLabel;
            public float TrackW;
            public float TrackH;
        }

        private class SegmentBtnSlot
        {
            public Button Button;
            public Image Bg;
            public TMP_Text Label;
            public float DepthStrengthValue;
            public int IntValue;
            public float Width;
            public float Height;
        }

        private void Awake()
        {
            if (playerController == null)
                playerController = FindAnyObjectByType<Quest2DTo3DPlayerController>();
            if (depthEstimator == null)
                depthEstimator = FindAnyObjectByType<DepthEstimator>();
            if (beachEnvironment == null)
                beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();

            _glassShader = Shader.Find(VisionOsGlassStyle.ShaderName);
            _sdfFont = ResolveSdfFont();

            BuildStage3DSpatialUi();

            _movablePanel = GetComponent<MovableHudPanel>();
            if (_movablePanel == null)
                _movablePanel = gameObject.AddComponent<MovableHudPanel>();
            _movablePanel.SetBaseScale(DockCanvasScale);

            _hudCanvas = GetComponent<Canvas>();
            _hudCanvasGroup = GetComponent<CanvasGroup>();
            if (_hudCanvasGroup == null)
                _hudCanvasGroup = gameObject.AddComponent<CanvasGroup>();
            _hudCanvasGroup.alpha = 1f;
            _browserHud = FindAnyObjectByType<BrowserHudController>();
        }

        private void OnEnable()
        {
            if (playerController != null)
            {
                playerController.OnRecenterRequested += HandleRecenter;
                playerController.OnScreenScaleChanged += HandleScreenScaleChanged;
                playerController.OnScreenWallSnapChanged += HandleScreenWallSnapChanged;
                playerController.OnMediaLibraryUpdated += HandleMediaLibraryUpdated;
                playerController.OnPlaybackStateChanged += HandlePlaybackStateChanged;
                playerController.OnBrowserModeChanged += HandleBrowserModeChanged;
            }
            if (beachEnvironment == null)
                beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
            if (beachEnvironment != null)
            {
                beachEnvironment.OnSunAnglesChanged += HandleSunAnglesChanged;
                beachEnvironment.OnBeachActiveChanged += HandleBeachEnvironmentChanged;
            }

            if (_loungeChair == null)
                _loungeChair = LoungeChairController.EnsureOnLoungeChair();
            if (_loungeChair != null)
                _loungeChair.OnChairTurned += HandleChairTurned;
        }

        private void OnDisable()
        {
            if (playerController != null)
            {
                playerController.OnRecenterRequested -= HandleRecenter;
                playerController.OnScreenScaleChanged -= HandleScreenScaleChanged;
                playerController.OnScreenWallSnapChanged -= HandleScreenWallSnapChanged;
                playerController.OnMediaLibraryUpdated -= HandleMediaLibraryUpdated;
                playerController.OnPlaybackStateChanged -= HandlePlaybackStateChanged;
                playerController.OnBrowserModeChanged -= HandleBrowserModeChanged;
            }
            if (beachEnvironment != null)
            {
                beachEnvironment.OnSunAnglesChanged -= HandleSunAnglesChanged;
                beachEnvironment.OnBeachActiveChanged -= HandleBeachEnvironmentChanged;
            }
            if (_loungeChair != null)
                _loungeChair.OnChairTurned -= HandleChairTurned;
        }

        private void HandleBeachEnvironmentChanged(bool _)
        {
            RefreshAllUiState();
        }

        private void HandleChairTurned(bool facingTheaterWall, Vector3 chairForwardXZ)
        {
            _hasAutoMovedHudForCurrentSnapSide = facingTheaterWall;
            Camera cam = Camera.main;
            if (cam != null)
                MoveHudToFacingDirection(cam.transform, chairForwardXZ);
        }

        private void HandleSunAnglesChanged(float elevDeg, float azimDeg)
        {
            if (_uiSunHeightSlider != null && Mathf.Abs(_uiSunHeightSlider.value - elevDeg) > 0.2f)
                _uiSunHeightSlider.SetValueWithoutNotify(elevDeg);
            if (_uiSunHeightVal != null)
                _uiSunHeightVal.text = $"{elevDeg:F0}°";

            if (_uiSunAngleSlider != null && Mathf.Abs(_uiSunAngleSlider.value - azimDeg) > 0.5f)
                _uiSunAngleSlider.SetValueWithoutNotify(azimDeg);
            if (_uiSunAngleVal != null)
                _uiSunAngleVal.text = $"{azimDeg:F0}°";
        }

        private void Start()
        {
            Camera cam = Camera.main;
            if (cam != null)
            {
                _initialHeadLocalPos = cam.transform.localPosition;
                _initialHeadLocalRot = cam.transform.localRotation;
                HandleRecenter(cam.transform);
            }

            SyncSettingsSlidersFromController();
            RebuildFilteredMedia();
            SelectShellTab(ShellTab.Home);
            RefreshAllUiState();

            // Open the STAGE3D Home Shell by default when launching on the idle black screen
            if (playerController == null || playerController.IsIdleBlackScreen)
                SetSpatialShellOpen(true, ShellTab.Home);
        }

        private void Update()
        {
            if (_movablePanel != null && _movablePanel.IsBeingMoved)
                _userMovedHud = true;

            if (!_hasAlignedToTrackedHead && !_userMovedHud)
            {
                _startupElapsed += Time.unscaledDeltaTime;
                Camera cam = Camera.main;
                if (cam != null)
                {
                    bool poseChanged = (cam.transform.localPosition - _initialHeadLocalPos).sqrMagnitude > 0.0004f ||
                                       Quaternion.Angle(cam.transform.localRotation, _initialHeadLocalRot) > 2.0f;
                    if ((XRSettings.isDeviceActive && poseChanged) || _startupElapsed >= 0.45f)
                    {
                        HandleRecenter(cam.transform);
                        if (poseChanged || !XRSettings.isDeviceActive || _startupElapsed >= 1.5f)
                            _hasAlignedToTrackedHead = true;
                    }
                }
                else if (_startupElapsed >= 1.5f)
                {
                    _hasAlignedToTrackedHead = true;
                }
            }

            if (_hasPendingSeek && Time.unscaledTime - _lastSeekDispatchTime >= 0.14f)
            {
                _hasPendingSeek = false;
                _lastSeekDispatchTime = Time.unscaledTime;
                playerController?.SeekLocalMediaSeconds(_pendingSeekSeconds);
            }

            // Skip periodic HUD refreshes while completely auto-hidden during movie playback (0 ms CPU / 0 B GC)
            if (_hudVisibilityAlpha <= 0.005f)
                return;

            _seekerRefreshTimer += Time.unscaledDeltaTime;
            if (_seekerRefreshTimer >= 0.10f)
            {
                _seekerRefreshTimer = 0f;
                RefreshSeekerProgress();
            }

            _uiRefreshTimer += Time.unscaledDeltaTime;
            if (_uiRefreshTimer >= 0.30f)
            {
                _uiRefreshTimer = 0f;
                RefreshAllUiState();
            }
        }

        private void LateUpdate()
        {
            if (_hudCanvasGroup == null)
                return;

            if (_browserHud == null)
                _browserHud = FindAnyObjectByType<BrowserHudController>();

            bool keepAwake = _pointerOnHudThisFrame ||
                             (_movablePanel != null && _movablePanel.IsBeingMoved) ||
                             (_browserHud != null && _browserHud.IsKeyboardOpen);
            _pointerOnHudThisFrame = false;

            float dt = Time.unscaledDeltaTime;
            float prevAlpha = _hudVisibilityAlpha;

            if (!autoHideWhenUnpointed || keepAwake)
            {
                _timeSincePointerLeftHud = 0f;
                float step = hudFadeInDuration > 0.001f ? dt / hudFadeInDuration : 1f;
                _hudVisibilityAlpha = Mathf.MoveTowards(_hudVisibilityAlpha, 1f, step);
            }
            else
            {
                _timeSincePointerLeftHud += dt;
                if (_timeSincePointerLeftHud >= autoHideDelaySeconds)
                {
                    float step = hudFadeOutDuration > 0.001f ? dt / hudFadeOutDuration : 1f;
                    _hudVisibilityAlpha = Mathf.MoveTowards(_hudVisibilityAlpha, 0f, step);
                }
            }

            if (Mathf.Abs(_hudVisibilityAlpha - prevAlpha) > 0.0001f ||
                (_hudCanvas != null && _hudCanvas.enabled != (_hudVisibilityAlpha > 0.005f)))
            {
                _hudCanvasGroup.alpha = _hudVisibilityAlpha;
                bool shouldRender = _hudVisibilityAlpha > 0.005f;
                if (_hudCanvas != null && _hudCanvas.enabled != shouldRender)
                    _hudCanvas.enabled = shouldRender;
            }

            // Smart GPU Saver + Zero-GMEM Dual-Ray Liquid Glass Backdrop:
            // - Always track glass UI visibility so VisionOsGlassBackdropProvider sleeps at 0.00 ms when HUD auto-hides.
            // - On Quest Android (Adreno tile-based GPU), NEVER enable _CameraOpaqueTexture because CopyColorPass
            //   forces a mid-frame 4x MSAA resolve + GMEM-to-DRAM store/reload at 1.40x stereo resolution.
            //   Instead, VisionOsGlassUI & VisionOsAdaptiveTMP_SDF use our Zero-GMEM Dual-Ray Backdrop
            //   (360° HDR environment cubemap + analytical ray-traced live cinema screen texture)!
            // - On PC / Editor, toggle _CameraOpaqueTexture on only while glass UI is visible (unless Quest preview is enabled).
            if (_screenCornerGrips == null)
                _screenCornerGrips = FindAnyObjectByType<ScreenCornerGrips>();
            bool needsGlassBackdrop = _hudVisibilityAlpha > 0.005f ||
                                      (_browserHud != null && (_browserHud.IsKeyboardOpen || _browserHud.IsBookmarksMenuOpen)) ||
                                      (_screenCornerGrips != null && _screenCornerGrips.IsVisible);

            var glassBackdrop = VisionOsGlassBackdropProvider.EnsureInstance();
            if (glassBackdrop != null)
                glassBackdrop.SetGlassUiVisible(needsGlassBackdrop);

#if UNITY_ANDROID && !UNITY_EDITOR
            if (!_lastOpaqueTexRequested.HasValue || _lastOpaqueTexRequested.Value)
            {
                _lastOpaqueTexRequested = false;
                if (_mainCamUrpData == null && Camera.main != null)
                    _mainCamUrpData = Camera.main.GetUniversalAdditionalCameraData();
                if (_mainCamUrpData != null)
                    _mainCamUrpData.requiresColorOption = CameraOverrideOption.Off;
                Shader.SetGlobalFloat(HasOpaqueTexShaderId, 0f);
            }
#else
            bool requestOpaqueTex = needsGlassBackdrop && (glassBackdrop == null || !glassBackdrop.PreviewQuestDualRayInEditor);
            if (!_lastOpaqueTexRequested.HasValue || requestOpaqueTex != _lastOpaqueTexRequested.Value)
            {
                _lastOpaqueTexRequested = requestOpaqueTex;
                if (_mainCamUrpData == null && Camera.main != null)
                    _mainCamUrpData = Camera.main.GetUniversalAdditionalCameraData();
                if (_mainCamUrpData != null)
                    _mainCamUrpData.requiresColorOption = requestOpaqueTex ? CameraOverrideOption.On : CameraOverrideOption.Off;
                Shader.SetGlobalFloat(HasOpaqueTexShaderId, requestOpaqueTex ? 1f : 0f);
            }
#endif

            // Keep upper Horizon OS menu strictly upright/perpendicular (0° pitch)
            // even if the lower play hub tilts upward near a floor surface
            if (_spatialShellPanel != null && _spatialShellPanel.activeSelf)
            {
                Vector3 flatFwd = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
                if (flatFwd.sqrMagnitude > 0.0001f)
                    _spatialShellPanel.transform.rotation = Quaternion.LookRotation(flatFwd.normalized, Vector3.up);
            }
        }

        private void HandleRecenter(Transform head)
        {
            if (head == null) return;
            Vector3 flatFwd = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (flatFwd.sqrMagnitude < 0.001f)
                flatFwd = Vector3.ProjectOnPlane(head.up, Vector3.up);
            if (flatFwd.sqrMagnitude < 0.001f)
                flatFwd = Vector3.forward;
            MoveHudToFacingDirection(head, flatFwd);
        }

        /// <summary>
        /// Places the Cinema HUD (and Browser HUD if active) in front of the user along facingDirection
        /// and resolves UI collisions so the panel never clips into scene geometry or the screen.
        /// </summary>
        public void MoveHudToFacingDirection(Transform head, Vector3 facingDirection)
        {
            if (head == null) return;
            WakeHud();

            Vector3 flatFwd = Vector3.ProjectOnPlane(facingDirection, Vector3.up);
            if (flatFwd.sqrMagnitude < 0.001f)
                flatFwd = Vector3.forward;
            flatFwd.Normalize();

            Quaternion yawRot = Quaternion.LookRotation(flatFwd, Vector3.up);
            transform.position = head.position + flatFwd * DockDefaultDistance + Vector3.up * DockVerticalOffset;
            transform.rotation = yawRot * Quaternion.Euler(DockPitchTiltDegrees, 0f, 0f);
            _movablePanel?.ResolveCollisions(head);

            if (_browserHud == null)
                _browserHud = FindAnyObjectByType<BrowserHudController>();
            _browserHud?.PositionPanelsInDirection(head, flatFwd, includeKeyboard: true);
        }

        private void HandleScreenWallSnapChanged(bool isSnapped, bool triggeredManually)
        {
            if (isSnapped && triggeredManually)
            {
                // Only move the UI to the theater-facing side on manual snap if it isn't already on that side
                // (avoids resetting the user's HUD position on repeated snaps within the same 180-degree turn).
                Camera cam = Camera.main;
                if (cam != null && playerController != null && !_hasAutoMovedHudForCurrentSnapSide)
                {
                    Vector3 theaterFacingDir = Vector3.ProjectOnPlane(-playerController.SnappedWallNormal, Vector3.up);
                    Vector3 hudOffsetXZ = Vector3.ProjectOnPlane(transform.position - cam.transform.position, Vector3.up);
                    bool hudAlreadyOnTheaterSide = theaterFacingDir.sqrMagnitude > 0.001f &&
                                                   hudOffsetXZ.sqrMagnitude > 0.001f &&
                                                   Vector3.Dot(hudOffsetXZ.normalized, theaterFacingDir.normalized) > 0.25f;

                    if (!hudAlreadyOnTheaterSide)
                        MoveHudToFacingDirection(cam.transform, theaterFacingDir);

                    _hasAutoMovedHudForCurrentSnapSide = true;
                }
            }

            SyncSettingsSlidersFromController();
            RefreshAllUiState();
        }

        private void OnTheaterWallClicked()
        {
            if (playerController == null)
                return;

            Camera cam = Camera.main;
            Transform head = cam != null ? cam.transform : null;

            if (_loungeChair == null)
                _loungeChair = LoungeChairController.EnsureOnLoungeChair();

            if (!playerController.IsScreenWallSnapped)
            {
                // Snap screen to theater wall, turn user (XR Origin) 180 deg, turn lounge chair 180 deg, and move UI to theater side
                if (playerController.SnapScreenToTheaterWall())
                {
                    Vector3 theaterFacingDir = -playerController.SnappedWallNormal;
                    TurnUserToFaceDirection(head, theaterFacingDir);
                    _loungeChair?.SetFacingTheaterWall(true, immediate: false, triggeredByButton: true);
                    if (head != null)
                        MoveHudToFacingDirection(head, theaterFacingDir);
                }
            }
            else
            {
                // Exit theater wall: turn user (XR Origin) 180 deg back to front, turn lounge chair back, unsnap screen, and move UI back
                Vector3 frontFacingDir = playerController.SnappedWallNormal;
                if (frontFacingDir.sqrMagnitude < 0.001f)
                    frontFacingDir = Vector3.forward;

                TurnUserToFaceDirection(head, frontFacingDir);
                _loungeChair?.SetFacingTheaterWall(false, immediate: false, triggeredByButton: true);
                playerController.UnsnapScreenFromTheaterWall(frontFacingDir);
                if (head != null)
                    MoveHudToFacingDirection(head, frontFacingDir);
            }

            SyncSettingsSlidersFromController();
            RefreshAllUiState();
        }

        private static void TurnUserToFaceDirection(Transform head, Vector3 targetFacingDir)
        {
            if (head == null)
                return;

            Transform xrOrigin = head.root;
            if (xrOrigin == null)
                return;

            Vector3 targetXZ = Vector3.ProjectOnPlane(targetFacingDir, Vector3.up);
            if (targetXZ.sqrMagnitude < 0.001f)
                return;
            targetXZ.Normalize();

            Vector3 headFwdXZ = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (headFwdXZ.sqrMagnitude < 0.001f)
                headFwdXZ = Vector3.ProjectOnPlane(xrOrigin.forward, Vector3.up);
            if (headFwdXZ.sqrMagnitude < 0.001f)
                headFwdXZ = Vector3.forward;
            headFwdXZ.Normalize();

            float deltaYaw = Vector3.SignedAngle(headFwdXZ, targetXZ, Vector3.up);
            if (Mathf.Abs(deltaYaw) > 0.5f)
            {
                // Snap-turn XR Origin around the user's exact world head position (zero lateral shift, VR-comfortable)
                xrOrigin.RotateAround(head.position, Vector3.up, deltaYaw);
            }
        }

        private void HandleScreenScaleChanged(float newScale)
        {
            if (_uiSizeSlider != null && Mathf.Abs(_uiSizeSlider.value - newScale) > 0.008f)
                _uiSizeSlider.SetValueWithoutNotify(newScale);
            if (_uiSizeVal != null)
                _uiSizeVal.text = $"{newScale * 100f:F0}%";
        }

        private void HandleMediaLibraryUpdated()
        {
            RebuildFilteredMedia();
            RefreshAllUiState();
        }

        private void HandlePlaybackStateChanged()
        {
            RefreshAllUiState();
            if (_spatialShellPanel != null && _spatialShellPanel.activeSelf)
            {
                RenderHomeCards();
                RenderLibraryPage();
            }
        }

        private void HandleBrowserModeChanged(bool browserActive)
        {
            if (browserActive)
                SetSpatialShellOpen(false);
            RefreshAllUiState();
        }

        // ==================== UI Construction ====================

        private void BuildStage3DSpatialUi()
        {
            // Remove legacy children while preserving MovableHudPanel grab bar and attached browser panels
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                Transform child = transform.GetChild(i);
                if (child.name == "HudGrabBar" || child.name == "BrowserToolbar_Attached" || child.name == "BrowserBookmarks_Attached")
                    continue;
                Destroy(child.gameObject);
            }

            if (_thumbnailLoader == null)
            {
                _thumbnailLoader = GetComponent<MediaThumbnailLoader>();
                if (_thumbnailLoader == null)
                    _thumbnailLoader = gameObject.AddComponent<MediaThumbnailLoader>();
            }

            transform.localScale = Vector3.one * DockCanvasScale;
            Camera headCam = Camera.main;
            if (headCam != null)
                HandleRecenter(headCam.transform);
            else
                transform.rotation = Quaternion.Euler(DockPitchTiltDegrees, 0f, 0f);

            var canvas = GetComponent<Canvas>();
            if (canvas != null)
            {
                canvas.renderMode = RenderMode.WorldSpace;
                if (canvas.worldCamera == null)
                    canvas.worldCamera = Camera.main;
            }

            var scaler = GetComponent<CanvasScaler>();
            if (scaler != null)
            {
                scaler.dynamicPixelsPerUnit = 2f;
                scaler.referencePixelsPerUnit = 100f;
            }

            BuildFloatingPlaybackDock();
            BuildMainSpatialShell();
            BuildDevDebugPanel();
            ApplyDockExpandedLayout(false, force: true);
        }

        // ==================== Floating Spatial Playback Dock ====================

        private void BuildFloatingPlaybackDock()
        {
            _dockRt = GetComponent<RectTransform>();
            if (_dockRt != null)
                _dockRt.sizeDelta = new Vector2(DockWidth, DockCompactHeight);

            _dockBg = GetComponent<Image>();
            if (_dockBg == null)
                _dockBg = gameObject.AddComponent<Image>();
            _dockBg.enabled = true;
            _dockBg.color = VisionOsGlassStyle.SurfaceContainerBg;
            _dockBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, DockWidth, DockCompactHeight, DockCompactHeight * 0.5f, 1.30f, 0.72f, 0.14f, 0.010f, 0.10f,
                VisionOsGlassStyle.GlassRimIce);

            _dockShadowImg = SpatialUiInteractable.AttachSoftShadow(
                transform, new Vector2(DockWidth, DockCompactHeight), spreadPx: 26f, zBehind: 12f, alpha: 0.32f);

            _dockCollider = GetComponent<BoxCollider>();
            if (_dockCollider != null)
            {
                _dockCollider.center = new Vector3(0f, 0f, 6f);
                _dockCollider.size = new Vector3(DockWidth, DockCompactHeight, 2f);
            }

            // Now Playing title (visible when dock expands for active local media)
            _nowPlayingTitle = CreateText("NowPlayingTitle", transform,
                "STAGE3D  •  Select a video or open Browser", 14.5f,
                new Vector2(0f, 48f), new Vector2(DockWidth - 76f, 24f), TextAlignmentOptions.Center,
                VisionOsGlassStyle.OnSurfaceVariantText);
            _nowPlayingTitle.overflowMode = TextOverflowModes.Ellipsis;
            _nowPlayingTitle.gameObject.SetActive(false);

            BuildLocalMediaSeekerRow();

            // Apple visionOS Floating Spatial Playback Capsule Transport Row
            var rowGo = new GameObject("DockTransportRow");
            rowGo.transform.SetParent(transform, false);
            _transportRowRt = rowGo.AddComponent<RectTransform>();
            _transportRowRt.anchoredPosition3D = new Vector3(0f, 0f, -4f);
            _transportRowRt.sizeDelta = new Vector2(DockWidth - 36f, 58f);

            // Left cluster: Three-Dot Horizon Menu (•••) + Dedicated Bookmarks Launcher + Web Browser + Theater Wall
            _shellToggleBtn = CreateCircleButton("ShellMenuBtn", _transportRowRt, "", 20f,
                new Vector2(-420f, 0f), 46f, VisionOsGlassStyle.SurfaceContainerHighBg,
                VisionOsGlassStyle.GlassRimIce, 1.25f, out _shellToggleBg, out _shellToggleLabel, rimIntensity: 0.72f);
            _shellToggleIconImg = CreateSpatialIconImage("ShellIcon", _shellToggleBtn.transform, SpatialIcon.ThreeDots, 22f, VisionOsGlassStyle.OnSurfaceText);
            _shellToggleBtn.onClick.AddListener(ToggleSpatialShell);

            _bookmarksBtn = CreateCircleButton("BookmarksMenuBtn", _transportRowRt, "", 20f,
                new Vector2(-366f, 0f), 46f, VisionOsGlassStyle.SurfaceContainerHighBg,
                VisionOsGlassStyle.GlassRimSoft, 1.25f, out _bookmarksBtnBg, out _, rimIntensity: 0.64f);
            _bookmarksBtnIconImg = CreateSpatialIconImage("BookmarksIcon", _bookmarksBtn.transform, SpatialIcon.Bookmarks, 20f, VisionOsGlassStyle.OnSurfaceVariantText);
            _bookmarksBtn.onClick.AddListener(OnBookmarksDockClicked);

            _browserBtn = CreateStyledPillButton("BrowserBtn", _transportRowRt, "Web",
                new Vector2(-292f, 0f), new Vector2(82f, 40f), 14.5f,
                VisionOsGlassStyle.SurfaceContainerHighBg, VisionOsGlassStyle.OnSurfaceVariantText,
                VisionOsGlassStyle.GlassRimSoft, 1.20f, out _browserBtnBg, out _browserBtnLabel, rimIntensity: 0.60f);
            _browserBtnLabel.rectTransform.anchoredPosition = new Vector2(10f, 0f);
            _browserBtnIconImg = CreateSpatialIconImage("BrowserIcon", _browserBtn.transform, SpatialIcon.Browser, 16f, VisionOsGlassStyle.OnSurfaceVariantText, new Vector2(-23f, 0f));
            _browserBtn.onClick.AddListener(OnBrowserClicked);

            _theaterBtn = CreateStyledPillButton("TheaterWallDockBtn", _transportRowRt, "Theater",
                new Vector2(-196f, 0f), new Vector2(96f, 40f), 14f,
                VisionOsGlassStyle.SurfaceContainerHighBg, VisionOsGlassStyle.OnSurfaceVariantText,
                VisionOsGlassStyle.GlassRimSoft, 1.20f, out _theaterBtnBg, out _theaterBtnLabel, rimIntensity: 0.60f);
            _theaterBtnLabel.rectTransform.anchoredPosition = new Vector2(10f, 0f);
            _theaterBtnIconImg = CreateSpatialIconImage("TheaterIcon", _theaterBtn.transform, SpatialIcon.Theater, 16f, VisionOsGlassStyle.OnSurfaceVariantText, new Vector2(-30f, 0f));
            _theaterBtn.onClick.AddListener(OnTheaterWallClicked);

            // Center transport cluster: Rewind -15s, Hero Play/Pause, Forward +15s, Stop
            _rewindBtn = CreateStyledPillButton("Rewind15Btn", _transportRowRt, "15",
                new Vector2(-92f, 0f), new Vector2(64f, 40f), 14f,
                VisionOsGlassStyle.SurfaceContainerBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.GlassRimSoft, 1.15f, out _, out TMP_Text rwLbl, rimIntensity: 0.56f);
            rwLbl.rectTransform.anchoredPosition = new Vector2(10f, 0f);
            CreateSpatialIconImage("RewindIcon", _rewindBtn.transform, SpatialIcon.Rewind15, 16f, VisionOsGlassStyle.OnSurfaceText, new Vector2(-14f, 0f));
            _rewindBtn.onClick.AddListener(() => SkipLocalMediaSeconds(-15.0));

            _playPauseBtn = CreateCircleButton("HeroPlayPauseBtn", _transportRowRt, "", 20f,
                new Vector2(-18f, 0f), 56f, VisionOsGlassStyle.SurfaceContainerHighestBg,
                VisionOsGlassStyle.GlassRimGold, 2.0f, out _, out _,
                rimIntensity: 0.94f, textColor: VisionOsGlassStyle.PrimaryCyan);
            var playRt = _playPauseBtn.GetComponent<RectTransform>();
            if (playRt != null)
                playRt.anchoredPosition3D = new Vector3(-18f, 0f, -6f);
            var playShadow = SpatialUiInteractable.AttachSoftShadow(_playPauseBtn.transform, new Vector2(56f, 56f), spreadPx: 14f, zBehind: 5f, alpha: 0.28f);
            _playPauseBtn.GetComponent<SpatialUiInteractable>()?.Configure(zLift: -16f, scaleOnHover: 1.07f, optionalShadow: playShadow, shadowBaseAlpha: 0.28f);
            _playPauseIconImg = CreatePlayIconImage("HeroPlayIcon", _playPauseBtn.transform, 24f, VisionOsGlassStyle.OnSurfaceText);
            _playPauseBtn.onClick.AddListener(OnPlayPauseClicked);

            _forwardBtn = CreateStyledPillButton("Forward15Btn", _transportRowRt, "15",
                new Vector2(56f, 0f), new Vector2(64f, 40f), 14f,
                VisionOsGlassStyle.SurfaceContainerBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.GlassRimSoft, 1.15f, out _, out TMP_Text fwLbl, rimIntensity: 0.56f);
            fwLbl.rectTransform.anchoredPosition = new Vector2(-10f, 0f);
            CreateSpatialIconImage("ForwardIcon", _forwardBtn.transform, SpatialIcon.Forward15, 16f, VisionOsGlassStyle.OnSurfaceText, new Vector2(14f, 0f));
            _forwardBtn.onClick.AddListener(() => SkipLocalMediaSeconds(15.0));

            _stopBtn = CreateCircleButton("StopBtn", _transportRowRt, "", 16f,
                new Vector2(120f, 0f), 40f, VisionOsGlassStyle.SurfaceContainerBg,
                VisionOsGlassStyle.GlassRimSoft, 1.15f, out _, out _, rimIntensity: 0.54f);
            CreateSpatialIconImage("StopIcon", _stopBtn.transform, SpatialIcon.Stop, 15f, VisionOsGlassStyle.OnSurfaceVariantText);
            _stopBtn.onClick.AddListener(OnStopClicked);

            // Spatial 3D Mode pill switch
            _dock3DSwitch = CreateToggleSwitch("Vr3DModeToggle", _transportRowRt, "2D → 3D",
                new Vector2(288f, 0f), 54f, 28f, labelWidth: 112f, onClicked: OnToggle3DClicked);

            // Ergonomic one-tap "Center" ornament right beside the bottom visionOS Grab Bar pill
            var recenterGo = new GameObject("HudRecenterOrnament");
            recenterGo.transform.SetParent(transform, false);
            var recRt = recenterGo.AddComponent<RectTransform>();
            recRt.anchorMin = new Vector2(0.5f, 0f);
            recRt.anchorMax = new Vector2(0.5f, 0f);
            recRt.pivot = new Vector2(0.5f, 0.5f);
            recRt.anchoredPosition3D = new Vector3(-156f, -24f, -3f);
            recRt.sizeDelta = new Vector2(78f, 24f);

            var recBg = recenterGo.AddComponent<Image>();
            recBg.color = VisionOsGlassStyle.SurfaceContainerHighBg;
            recBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, 78f, 24f, 12f, 1.1f, 0.64f, rimColor: VisionOsGlassStyle.GlassRimIce);

            var recBtn = recenterGo.AddComponent<Button>();
            recBtn.targetGraphic = recBg;
            recBtn.onClick.AddListener(() =>
            {
                if (Camera.main != null)
                {
                    GlideHudToComfortableGaze(Camera.main.transform);
                    SpatialUiAudio.PlayPanelReveal(transform.position, true);
                }
            });

            var recCol = recenterGo.AddComponent<BoxCollider>();
            recCol.size = new Vector3(96f, 44f, 10f);
            recenterGo.AddComponent<SpatialUiInteractable>().Configure(zLift: -10f, scaleOnHover: 1.07f);

            var recLbl = CreateText("Label", recenterGo.transform, "Center", 12f, Vector2.zero,
                new Vector2(74f, 22f), TextAlignmentOptions.Center, VisionOsGlassStyle.OnSurfaceText);
            recLbl.fontStyle = FontStyles.Bold;
        }

        private void BuildLocalMediaSeekerRow()
        {
            _seekerRow = new GameObject("LocalMediaSeekerRow");
            _seekerRow.transform.SetParent(transform, false);
            var rowRt = _seekerRow.AddComponent<RectTransform>();
            rowRt.anchoredPosition = new Vector2(0f, 22f);
            rowRt.sizeDelta = new Vector2(DockWidth - 52f, 28f);

            _seekerElapsedLabel = CreateText("SeekerElapsed", _seekerRow.transform, "0:00", 14.5f,
                new Vector2(-326f, 0f), new Vector2(72f, 24f), TextAlignmentOptions.MidlineRight,
                VisionOsGlassStyle.OnSurfaceVariantText);

            var sliderGo = new GameObject("LocalMediaSeekerSlider");
            sliderGo.transform.SetParent(_seekerRow.transform, false);
            var sliderRt = sliderGo.AddComponent<RectTransform>();
            sliderRt.anchoredPosition = Vector2.zero;
            sliderRt.sizeDelta = new Vector2(560f, 28f);

            var col = sliderGo.AddComponent<BoxCollider>();
            col.size = new Vector3(568f, 46f, 10f);

            var bgGo = new GameObject("Background");
            bgGo.transform.SetParent(sliderGo.transform, false);
            var bgRt = bgGo.AddComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0f, 0.36f);
            bgRt.anchorMax = new Vector2(1f, 0.64f);
            bgRt.sizeDelta = Vector2.zero;
            var bgImg = bgGo.AddComponent<Image>();
            bgImg.color = VisionOsGlassStyle.SurfaceContainerHighBg;
            bgImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, 560f, 10f, 5f, 0.9f, 0.35f);

            var fillArea = new GameObject("Fill Area");
            fillArea.transform.SetParent(sliderGo.transform, false);
            var fillAreaRt = fillArea.AddComponent<RectTransform>();
            fillAreaRt.anchorMin = new Vector2(0f, 0.36f);
            fillAreaRt.anchorMax = new Vector2(1f, 0.64f);
            fillAreaRt.sizeDelta = Vector2.zero;

            var fill = new GameObject("Fill");
            fill.transform.SetParent(fillArea.transform, false);
            var fillRt = fill.AddComponent<RectTransform>();
            fillRt.sizeDelta = Vector2.zero;
            var fillImg = fill.AddComponent<Image>();
            fillImg.color = VisionOsGlassStyle.PrimaryContainerCyan;
            fillImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, 560f, 10f, 5f, 0.6f, 0.4f);

            var handleArea = new GameObject("Handle Slide Area");
            handleArea.transform.SetParent(sliderGo.transform, false);
            var handleAreaRt = handleArea.AddComponent<RectTransform>();
            handleAreaRt.anchorMin = new Vector2(0f, 0.5f);
            handleAreaRt.anchorMax = new Vector2(1f, 0.5f);
            handleAreaRt.anchoredPosition = Vector2.zero;
            handleAreaRt.sizeDelta = new Vector2(-20f, 20f);

            var handle = new GameObject("Handle");
            handle.transform.SetParent(handleArea.transform, false);
            var handleRt = handle.AddComponent<RectTransform>();
            handleRt.anchoredPosition3D = new Vector3(0f, 0f, -4f);
            handleRt.sizeDelta = new Vector2(22f, 0f);
            var handleImg = handle.AddComponent<Image>();
            handleImg.color = VisionOsGlassStyle.SliderKnobBg;
            handleImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, 22f, 22f, 11f, 1.2f, 0.88f, rimColor: VisionOsGlassStyle.GlassRimIce);

            _seekerSlider = sliderGo.AddComponent<Slider>();
            _seekerSlider.fillRect = fillRt;
            _seekerSlider.handleRect = handleRt;
            _seekerSlider.targetGraphic = handleImg;
            _seekerSlider.minValue = 0f;
            _seekerSlider.maxValue = 1f;
            _seekerSlider.value = 0f;
            _seekerSlider.onValueChanged.AddListener(OnSeekerSliderChanged);

            _seekerDurationLabel = CreateText("SeekerDuration", _seekerRow.transform, "0:00", 14.5f,
                new Vector2(326f, 0f), new Vector2(72f, 24f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceVariantText);

            _seekerRow.SetActive(false);
        }

        // ==================== Frameless Centered Meta Horizon OS Menu (No Outer Main Card) ====================

        private void BuildMainSpatialShell()
        {
            // Frameless centered spatial root — NO outer main card wrapper box!
            _spatialShellPanel = new GameObject("Stage3D_SpatialShell");
            _spatialShellPanel.transform.SetParent(transform, false);
            var shellRootRt = _spatialShellPanel.AddComponent<RectTransform>();
            shellRootRt.anchoredPosition3D = new Vector3(0f, 344f, 0f);
            shellRootRt.localRotation = Quaternion.identity;
            shellRootRt.sizeDelta = new Vector2(ShellWidth, ShellHeight + 68f);
            _spatialShellPanel.AddComponent<SpatialSpringReveal>();

            // 1. Centered Floating Meta Horizon OS Top Navigation Pill Bar
            BuildHorizonTopNavBar(_spatialShellPanel.transform);

            // 2. Centered Frameless Main Stage (individual floating glass cards directly in 3D space!)
            float stageW = ShellWidth - 16f;
            var stageGo = new GameObject("MainStage");
            stageGo.transform.SetParent(_spatialShellPanel.transform, false);
            var stageRt = stageGo.AddComponent<RectTransform>();
            stageRt.anchoredPosition3D = new Vector3(0f, -20f, -4f);
            stageRt.sizeDelta = new Vector2(stageW, ShellHeight);

            BuildHomeTab(stageGo.transform, stageW);
            BuildLibraryTab(stageGo.transform, stageW);
            BuildConversionsTab(stageGo.transform, stageW);
            BuildSettingsTab(stageGo.transform, stageW);

            _homeTabRoot?.AddComponent<SpatialSpringReveal>();
            _libraryTabRoot?.AddComponent<SpatialSpringReveal>();
            _conversionsTabRoot?.AddComponent<SpatialSpringReveal>();
            _settingsTabRoot?.AddComponent<SpatialSpringReveal>();

            _spatialShellPanel.SetActive(false);
        }

        private void BuildHorizonTopNavBar(Transform shellParent)
        {
            const float barW = 736f;
            const float barH = 54f;

            var barGo = new GameObject("HorizonTopNavPill");
            barGo.transform.SetParent(shellParent, false);
            var barRt = barGo.AddComponent<RectTransform>();
            barRt.anchoredPosition3D = new Vector3(0f, 304f, -6f);
            barRt.sizeDelta = new Vector2(barW, barH);

            var barBg = barGo.AddComponent<Image>();
            barBg.color = VisionOsGlassStyle.SurfaceContainerLowestBg;
            barBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, barW, barH, barH * 0.5f, 1.35f, 0.76f, 0.14f, 0.010f, 0.10f,
                VisionOsGlassStyle.GlassRimIce);

            SpatialUiInteractable.AttachSoftShadow(
                barGo.transform, new Vector2(barW, barH), spreadPx: 20f, zBehind: 10f, alpha: 0.30f);

            var barCol = barGo.AddComponent<BoxCollider>();
            barCol.center = new Vector3(0f, 0f, 5f);
            barCol.size = new Vector3(barW, barH, 4f);

            _navItems.Clear();
            (ShellTab tab, SpatialIcon icon, string title)[] navDefs =
            {
                (ShellTab.Home,        SpatialIcon.Home,     "Home"),
                (ShellTab.Library,     SpatialIcon.Library,  "Library"),
                (ShellTab.Conversions, SpatialIcon.Depth3D,  "3D Engine"),
                (ShellTab.Settings,    SpatialIcon.Settings, "Settings")
            };

            const float itemSpacing = 158f;
            float startX = -270f;
            for (int i = 0; i < navDefs.Length; i++)
            {
                var def = navDefs[i];
                var slot = CreateNavItem(barGo.transform, def.tab, def.icon, def.title, new Vector2(startX + i * itemSpacing, 0f));
                _navItems.Add(slot);
            }

            var closeNavBtn = CreateCircleButton("CloseHorizonNavBtn", barGo.transform, "", 16f,
                new Vector2(334f, 0f), 38f, VisionOsGlassStyle.SurfaceContainerHighBg,
                VisionOsGlassStyle.GlassRimSoft, 1.2f, out _, out _, rimIntensity: 0.60f);
            CreateSpatialIconImage("CloseNavIcon", closeNavBtn.transform, SpatialIcon.Close, 15f, VisionOsGlassStyle.OnSurfaceVariantText);
            closeNavBtn.onClick.AddListener(() => SetSpatialShellOpen(false));
        }

        private NavItemSlot CreateNavItem(Transform parent, ShellTab tab, SpatialIcon icon, string label, Vector2 pos)
        {
            const float w = 148f;
            const float h = 40f;

            var go = new GameObject($"Nav_{label}");
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition3D = new Vector3(pos.x, pos.y, -4f);
            rt.sizeDelta = new Vector2(w, h);

            var bg = go.AddComponent<Image>();
            bg.color = Color.clear;

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.onClick.AddListener(() => SelectShellTab(tab));

            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(w + 6f, h + 10f, 8f);
            go.AddComponent<SpatialUiInteractable>().Configure(zLift: -12f, scaleOnHover: 1.05f);

            var iconImg = CreateSpatialIconImage("Icon", go.transform, icon, 18f, VisionOsGlassStyle.OnSurfaceVariantText, new Vector2(-46f, 0f));

            var labelTxt = CreateText("Label", go.transform, label, 14.5f,
                new Vector2(14f, 0f), new Vector2(100f, 26f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceVariantText);
            labelTxt.fontStyle = FontStyles.Bold;

            return new NavItemSlot
            {
                Tab = tab,
                Button = btn,
                Bg = bg,
                IconImage = iconImg,
                IconLabel = null,
                TitleLabel = labelTxt
            };
        }

        // ==================== Tab 1: Home (RECENT VIDEOS — Stitch Screen 1) ====================

        private void BuildHomeTab(Transform stageParent, float stageW)
        {
            _homeTabRoot = new GameObject("Tab_Home");
            _homeTabRoot.transform.SetParent(stageParent, false);
            var rt = _homeTabRoot.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            // Header Left (cleanly bounded to -384..-4 so subtitle never overlaps right CTAs)
            var title = CreateText("HomeTitle", _homeTabRoot.transform, "RECENT VIDEOS", 24f,
                new Vector2(-194f, 254f), new Vector2(380f, 32f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceText);
            title.fontStyle = FontStyles.Bold;
            title.characterSpacing = 1.4f;

            var homeSub = CreateText("HomeSubtitle", _homeTabRoot.transform,
                "Play local videos or tune live 3D playback.", 13f,
                new Vector2(-194f, 228f), new Vector2(380f, 20f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceVariantText);
            homeSub.overflowMode = TextOverflowModes.Ellipsis;

            // Header Right CTAs: "3D Engine" + "Launch Cinema" + Close
            var convertBtn = CreateStyledPillButton("ConvertTo3DBtn", _homeTabRoot.transform, "3D Engine",
                new Vector2(102f, 244f), new Vector2(138f, 38f), 14.5f,
                VisionOsGlassStyle.PrimaryTintBg, VisionOsGlassStyle.PrimaryCyan,
                VisionOsGlassStyle.PrimaryContainerCyan, 1.3f, out _, out var convBtnLbl);
            convBtnLbl.fontStyle = FontStyles.Bold;
            convertBtn.onClick.AddListener(() => SelectShellTab(ShellTab.Conversions));

            var launchBtn = CreateStyledPillButton("LaunchCinemaBtn", _homeTabRoot.transform, "Launch Cinema",
                new Vector2(258f, 244f), new Vector2(152f, 38f), 14.5f,
                VisionOsGlassStyle.PrimaryContainerCyan, VisionOsGlassStyle.OnPrimaryContainer,
                VisionOsGlassStyle.PrimaryCyan, 1.2f, out _, out var launchLbl, rimIntensity: 0.72f);
            launchLbl.fontStyle = FontStyles.Bold;
            launchBtn.onClick.AddListener(OnLaunchCinemaClicked);

            var closeBtn = CreateCircleButton("CloseHomeBtn", _homeTabRoot.transform, "X", 15.5f,
                new Vector2(364f, 244f), 36f, VisionOsGlassStyle.SurfaceContainerBg,
                VisionOsGlassStyle.OutlineVariantColor, 1.2f, out _, out _,
                textColor: VisionOsGlassStyle.OnSurfaceVariantText);
            closeBtn.onClick.AddListener(() => SetSpatialShellOpen(false));

            // Filter & Screen Arc Bar
            _homeFilterChips.Clear();
            (string label, float w, float x)[] chipDefs =
            {
                ("All Media",      108f, -330f),
                ("3D & Stereo",    136f, -198f),
                ("Curved Cinema",  142f, -46f)
            };

            for (int i = 0; i < chipDefs.Length; i++)
            {
                int capturedIdx = i;
                var def = chipDefs[i];
                var btn = CreateStyledPillButton($"HomeFilter_{i}", _homeTabRoot.transform, def.label,
                    new Vector2(def.x, 180f), new Vector2(def.w, 34f), 13.5f,
                    VisionOsGlassStyle.SurfaceContainerBg, VisionOsGlassStyle.OnSurfaceVariantText,
                    VisionOsGlassStyle.OutlineVariantColor, 1.2f, out var bg, out var lbl);
                btn.onClick.AddListener(() =>
                {
                    _homeFilterIndex = capturedIdx;
                    if (capturedIdx == 2 && playerController != null && playerController.IsScreenFlat)
                    {
                        playerController.SetScreenCurvature(0.65f);
                        SyncSettingsSlidersFromController();
                    }
                    RefreshHomeFilterChips();
                    RenderHomeCards();
                });

                _homeFilterChips.Add(new FilterChipSlot
                {
                    Root = btn.gameObject,
                    Button = btn,
                    Bg = bg,
                    Label = lbl,
                    Key = def.label,
                    Width = def.w,
                    Height = 34f
                });
            }

            // Right Screen Arc pill badge
            var arcBtn = CreateStyledPillButton("ScreenArcBadge", _homeTabRoot.transform, "Screen Arc: Flat",
                new Vector2(304f, 180f), new Vector2(174f, 34f), 13.5f,
                VisionOsGlassStyle.SurfaceContainerBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.OutlineVariantColor, 1.2f, out _, out _homeScreenArcLabel);
            arcBtn.onClick.AddListener(() =>
            {
                playerController?.ToggleScreenFlatCurved();
                SyncSettingsSlidersFromController();
                RefreshAllUiState();
            });

            // 2x2 Large Interactive Video Cards (Stitch card-interactive)
            _homeCards.Clear();
            const float cardW = 374f;
            const float cardH = 196f;
            const float gapX = 20f;
            const float gapY = 18f;
            float startX = -(cardW * 0.5f + gapX * 0.5f);
            float startY = 48f;

            for (int i = 0; i < 4; i++)
            {
                int col = i % 2;
                int row = i / 2;
                float cx = startX + col * (cardW + gapX);
                float cy = startY - row * (cardH + gapY);
                var slot = CreateMediaCard($"HomeCard_{i}", _homeTabRoot.transform, new Vector2(cx, cy), cardW, cardH, 16f, 128f);
                _homeCards.Add(slot);
            }

            // Empty state helper
            _homeEmptyState = new GameObject("HomeEmptyState");
            _homeEmptyState.transform.SetParent(_homeTabRoot.transform, false);
            var emptyRt = _homeEmptyState.AddComponent<RectTransform>();
            emptyRt.anchoredPosition = new Vector2(0f, -40f);
            emptyRt.sizeDelta = new Vector2(680f, 180f);

            var emptyTxt = CreateText("EmptyHint", _homeEmptyState.transform,
                "No local videos discovered yet.\nCopy videos to your Quest Movies or Downloads folder, or launch the built-in Browser.", 17f,
                new Vector2(0f, 32f), new Vector2(640f, 76f), TextAlignmentOptions.Center,
                VisionOsGlassStyle.OnSurfaceVariantText);
            emptyTxt.textWrappingMode = TextWrappingModes.Normal;

            var refreshEmptyBtn = CreateStyledPillButton("EmptyRefreshBtn", _homeEmptyState.transform, "Refresh Videos",
                new Vector2(-92f, -38f), new Vector2(164f, 40f), 15f,
                VisionOsGlassStyle.PrimaryContainerCyan, VisionOsGlassStyle.OnPrimaryContainer,
                VisionOsGlassStyle.PrimaryCyan, 1.2f, out _, out var refLbl);
            refLbl.fontStyle = FontStyles.Bold;
            refreshEmptyBtn.onClick.AddListener(() => playerController?.RefreshLocalVideos());

            var browserEmptyBtn = CreateStyledPillButton("EmptyBrowserBtn", _homeEmptyState.transform, "Open Browser",
                new Vector2(92f, -38f), new Vector2(164f, 40f), 15f,
                VisionOsGlassStyle.SurfaceContainerHighBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.OutlineVariantColor, 1.25f, out _, out _);
            browserEmptyBtn.onClick.AddListener(OnBrowserClicked);

            _homeEmptyState.SetActive(false);
            RefreshHomeFilterChips();
        }

        // ==================== Tab 2: Library (3x2 Paginated Local Videos) ====================

        private void BuildLibraryTab(Transform stageParent, float stageW)
        {
            _libraryTabRoot = new GameObject("Tab_Library");
            _libraryTabRoot.transform.SetParent(stageParent, false);
            var rt = _libraryTabRoot.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            var title = CreateText("LibTitle", _libraryTabRoot.transform, "LOCAL LIBRARY", 24f,
                new Vector2(-254f, 250f), new Vector2(260f, 32f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceText);
            title.fontStyle = FontStyles.Bold;
            title.characterSpacing = 1.4f;

            _libCountLabel = CreateText("LibCount", _libraryTabRoot.transform, "0 videos", 15f,
                new Vector2(-30f, 250f), new Vector2(160f, 26f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.PrimaryCyan);

            var refreshBtn = CreateStyledPillButton("LibRefreshBtn", _libraryTabRoot.transform, "Refresh",
                new Vector2(276f, 250f), new Vector2(116f, 36f), 14.5f,
                VisionOsGlassStyle.SurfaceContainerHighBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.OutlineVariantColor, 1.25f, out _, out _);
            refreshBtn.onClick.AddListener(() => playerController?.RefreshLocalVideos());

            var closeBtn = CreateCircleButton("CloseLibBtn", _libraryTabRoot.transform, "X", 15.5f,
                new Vector2(364f, 250f), 36f, VisionOsGlassStyle.SurfaceContainerBg,
                VisionOsGlassStyle.OutlineVariantColor, 1.2f, out _, out _,
                textColor: VisionOsGlassStyle.OnSurfaceVariantText);
            closeBtn.onClick.AddListener(() => SetSpatialShellOpen(false));

            // Dynamic Folder Filter Chips (5 slots)
            _libFolderChips.Clear();
            for (int i = 0; i < 5; i++)
            {
                float x = -310f + i * 154f;
                var btn = CreateStyledPillButton($"LibFolderChip_{i}", _libraryTabRoot.transform, "All",
                    new Vector2(x, 196f), new Vector2(142f, 34f), 13.5f,
                    VisionOsGlassStyle.SurfaceContainerBg, VisionOsGlassStyle.OnSurfaceVariantText,
                    VisionOsGlassStyle.OutlineVariantColor, 1.2f, out var bg, out var lbl);
                var slot = new FilterChipSlot
                {
                    Root = btn.gameObject,
                    Button = btn,
                    Bg = bg,
                    Label = lbl,
                    Key = "All",
                    Width = 142f,
                    Height = 34f
                };
                btn.onClick.AddListener(() =>
                {
                    _activeFolderFilter = slot.Key;
                    _currentPage = 0;
                    RebuildFilteredMedia();
                });
                _libFolderChips.Add(slot);
            }

            // 3x2 Media Cards
            _libCards.Clear();
            const float cardW = 244f;
            const float cardH = 166f;
            const float gapX = 18f;
            const float gapY = 16f;
            float startX = -(cardW + gapX);
            float startY = 74f;

            for (int i = 0; i < LibItemsPerPage; i++)
            {
                int col = i % LibGridColumns;
                int row = i / LibGridColumns;
                float cx = startX + col * (cardW + gapX);
                float cy = startY - row * (cardH + gapY);
                var slot = CreateMediaCard($"LibCard_{i}", _libraryTabRoot.transform, new Vector2(cx, cy), cardW, cardH, 14f, 102f);
                _libCards.Add(slot);
            }

            _libEmptyLabel = CreateText("LibEmptyHint", _libraryTabRoot.transform,
                "No local videos found in this folder.", 17f,
                new Vector2(0f, -12f), new Vector2(620f, 64f), TextAlignmentOptions.Center,
                VisionOsGlassStyle.OnSurfaceVariantText);
            _libEmptyLabel.gameObject.SetActive(false);

            // Pagination footer
            _libPrevPageBtn = CreateStyledPillButton("LibPrevBtn", _libraryTabRoot.transform, "< Prev",
                new Vector2(-220f, -244f), new Vector2(116f, 36f), 14.5f,
                VisionOsGlassStyle.SurfaceContainerHighBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.OutlineVariantColor, 1.2f, out _, out _);
            _libPrevPageBtn.onClick.AddListener(() =>
            {
                if (_currentPage > 0)
                {
                    _currentPage--;
                    RenderLibraryPage();
                }
            });

            _libPageLabel = CreateText("LibPageLabel", _libraryTabRoot.transform, "Page 1 / 1", 15f,
                new Vector2(0f, -244f), new Vector2(180f, 28f), TextAlignmentOptions.Center,
                VisionOsGlassStyle.OnSurfaceVariantText);

            _libNextPageBtn = CreateStyledPillButton("LibNextBtn", _libraryTabRoot.transform, "Next >",
                new Vector2(220f, -244f), new Vector2(116f, 36f), 14.5f,
                VisionOsGlassStyle.SurfaceContainerHighBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.OutlineVariantColor, 1.2f, out _, out _);
            _libNextPageBtn.onClick.AddListener(() =>
            {
                int totalPages = Mathf.Max(1, Mathf.CeilToInt(_filteredMedia.Count / (float)LibItemsPerPage));
                if (_currentPage < totalPages - 1)
                {
                    _currentPage++;
                    RenderLibraryPage();
                }
            });

            _libraryTabRoot.SetActive(false);
        }

        // ==================== Tab 3: Conversions (Real-Time 2D TO 3D CONVERSION) ====================

        private void BuildConversionsTab(Transform stageParent, float stageW)
        {
            _conversionsTabRoot = new GameObject("Tab_Conversions");
            _conversionsTabRoot.transform.SetParent(stageParent, false);
            var rt = _conversionsTabRoot.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            // Header (clean non-overlapping bounds inside -384..+384)
            var title = CreateText("ConvTitle", _conversionsTabRoot.transform, "LIVE 3D ENGINE", 24f,
                new Vector2(-174f, 254f), new Vector2(420f, 32f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceText);
            title.fontStyle = FontStyles.Bold;
            title.characterSpacing = 1.4f;

            var convSub = CreateText("ConvSubtitle", _conversionsTabRoot.transform,
                "Real-time stereoscopic depth playback for local & web video.", 13f,
                new Vector2(-154f, 228f), new Vector2(460f, 20f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceVariantText);
            convSub.overflowMode = TextOverflowModes.Ellipsis;

            var browseBtn = CreateStyledPillButton("QueueVideoBtn", _conversionsTabRoot.transform, "+  Select Video",
                new Vector2(256f, 244f), new Vector2(156f, 38f), 14.5f,
                VisionOsGlassStyle.SurfaceContainerHighBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.OutlineVariantColor, 1.25f, out _, out _);
            browseBtn.onClick.AddListener(() => SelectShellTab(ShellTab.Library));

            var closeBtn = CreateCircleButton("CloseConvBtn", _conversionsTabRoot.transform, "X", 15.5f,
                new Vector2(364f, 244f), 36f, VisionOsGlassStyle.SurfaceContainerBg,
                VisionOsGlassStyle.OutlineVariantColor, 1.2f, out _, out _,
                textColor: VisionOsGlassStyle.OnSurfaceVariantText);
            closeBtn.onClick.AddListener(() => SetSpatialShellOpen(false));

            // ---- Left Column: Real-Time 2D-to-3D Conversion Controls (404 x 460, spans -384..+20, borderless) ----
            const float leftW = 404f;
            const float cardH = 460f;
            var heroCard = CreateTransparentContainer("HeroConversionCard", _conversionsTabRoot.transform,
                new Vector2(-182f, -34f), new Vector2(leftW, cardH));

            // Top Status Row: Mode Badge (left) + Live Depth FPS Badge (right)
            var badgeGo = new GameObject("StatusBadge");
            badgeGo.transform.SetParent(heroCard.transform, false);
            var badgeRt = badgeGo.AddComponent<RectTransform>();
            badgeRt.anchoredPosition = new Vector2(-104f, 194f);
            badgeRt.sizeDelta = new Vector2(156f, 30f);
            _convStatusBadgeBg = badgeGo.AddComponent<Image>();
            _convStatusBadgeBg.color = VisionOsGlassStyle.PrimaryTintBg;
            _convStatusBadgeBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, 156f, 30f, 15f, 1.2f, 0.72f, rimColor: VisionOsGlassStyle.PrimaryContainerCyan);
            _convStatusBadgeBg.raycastTarget = false;

            _convStatusBadgeLabel = CreateText("BadgeLabel", badgeGo.transform, "REAL-TIME 3D", 12f,
                Vector2.zero, new Vector2(148f, 24f), TextAlignmentOptions.Center, VisionOsGlassStyle.PrimaryCyan);
            _convStatusBadgeLabel.fontStyle = FontStyles.Bold;
            _convStatusBadgeLabel.characterSpacing = 1.0f;

            var fpsBadge = CreateCardContainer("LiveFpsBadge", heroCard.transform,
                new Vector2(104f, 194f), new Vector2(156f, 30f), 15f,
                VisionOsGlassStyle.SurfaceContainerLowBg, VisionOsGlassStyle.OutlineVariantColor, 1.1f);
            _convProgressPctLabel = CreateText("LiveFpsValue", fpsBadge.transform, "READY", 12.5f,
                Vector2.zero, new Vector2(148f, 24f), TextAlignmentOptions.Center, VisionOsGlassStyle.SecondaryGold);
            _convProgressPctLabel.fontStyle = FontStyles.Bold;

            // Active Source Title + Metrics
            _convMediaTitleLabel = CreateText("HeroMediaName", heroCard.transform, "Ready for local video or browser", 15.5f,
                new Vector2(0f, 148f), new Vector2(364f, 24f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceText);
            _convMediaTitleLabel.fontStyle = FontStyles.Bold;
            _convMediaTitleLabel.overflowMode = TextOverflowModes.Ellipsis;

            _convStatsLabel = CreateText("HeroStats", heroCard.transform, "Depth 53%  •  Auto  •  Stereo VR", 13f,
                new Vector2(0f, 122f), new Vector2(364f, 20f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceVariantText);
            _convStatsLabel.overflowMode = TextOverflowModes.Ellipsis;

            // Prominent Primary 2D -> 3D Conversion Switch CTA
            _convToggle3DBtn = CreateStyledPillButton("ConvToggle3DBtn", heroCard.transform, "2D → 3D Conversion: ON",
                new Vector2(0f, 68f), new Vector2(364f, 46f), 15.5f,
                VisionOsGlassStyle.PrimaryTintBg, VisionOsGlassStyle.PrimaryCyan,
                VisionOsGlassStyle.PrimaryContainerCyan, 1.4f, out _convToggle3DBg, out _convToggle3DLabel, rimIntensity: 0.85f);
            _convToggle3DLabel.fontStyle = FontStyles.Bold;
            _convToggle3DBtn.onClick.AddListener(OnToggle3DClicked);

            // Stereo Output Mode 4-Segment Selector (AI 3D | 2D Flat | 3D SBS | 3D OU)
            CreateText("StereoModeLbl", heroCard.transform, "Stereo Output Mode", 13.5f,
                new Vector2(0f, 14f), new Vector2(364f, 20f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceText);

            var modeTrack = CreateCardContainer("StereoModeTrack", heroCard.transform,
                new Vector2(0f, -20f), new Vector2(364f, 40f), 10f,
                VisionOsGlassStyle.SurfaceContainerLowestBg, VisionOsGlassStyle.OutlineVariantColor, 1.0f);

            _modeSegmentBtns.Clear();
            (string lbl, StereoViewMode mode, float x)[] modeDefs =
            {
                ("AI 3D",   StereoViewMode.VR_Stereo,     -135f),
                ("2D Flat", StereoViewMode.VR_Flat_2D,     -45f),
                ("3D SBS",  StereoViewMode.VR_Native_SBS,   45f),
                ("3D OU",   StereoViewMode.VR_Native_OU,   135f)
            };
            for (int i = 0; i < modeDefs.Length; i++)
            {
                var def = modeDefs[i];
                var segBtn = CreateStyledPillButton($"ModeSeg_{def.lbl}", modeTrack.transform, def.lbl,
                    new Vector2(def.x, 0f), new Vector2(86f, 32f), 13f,
                    Color.clear, VisionOsGlassStyle.OnSurfaceVariantText,
                    VisionOsGlassStyle.OutlineVariantColor, 0.0f, out var sBg, out var sLbl);
                segBtn.onClick.AddListener(() =>
                {
                    playerController?.SetViewMode((int)def.mode);
                    RefreshAllUiState();
                });
                _modeSegmentBtns.Add(new SegmentBtnSlot
                {
                    Button = segBtn,
                    Bg = sBg,
                    Label = sLbl,
                    IntValue = (int)def.mode,
                    Width = 86f,
                    Height = 32f
                });
            }

            // AI Depth Model 3-Segment Selector (Fast | Turbo | Detailed)
            CreateText("DepthModelLbl", heroCard.transform, "AI Depth Quality", 13.5f,
                new Vector2(0f, -68f), new Vector2(364f, 20f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceText);

            var modelTrack = CreateCardContainer("DepthModelTrack", heroCard.transform,
                new Vector2(0f, -102f), new Vector2(364f, 40f), 10f,
                VisionOsGlassStyle.SurfaceContainerLowestBg, VisionOsGlassStyle.OutlineVariantColor, 1.0f);

            _modelSegmentBtns.Clear();
            (string lbl, DepthModelPreset preset, float x)[] modelDefs =
            {
                ("Fast",     DepthModelPreset.MiDaS128x64_Ultra,     -120f),
                ("Turbo",    DepthModelPreset.MiDaS160x96_Turbo,        0f),
                ("Detailed", DepthModelPreset.MiDaS224x128_Balanced,  120f)
            };
            for (int i = 0; i < modelDefs.Length; i++)
            {
                var def = modelDefs[i];
                var segBtn = CreateStyledPillButton($"ModelSeg_{def.lbl}", modelTrack.transform, def.lbl,
                    new Vector2(def.x, 0f), new Vector2(116f, 32f), 13f,
                    Color.clear, VisionOsGlassStyle.OnSurfaceVariantText,
                    VisionOsGlassStyle.OutlineVariantColor, 0.0f, out var sBg, out var sLbl);
                segBtn.onClick.AddListener(() =>
                {
                    playerController?.SetModelPreset((int)def.preset);
                    RefreshAllUiState();
                });
                _modelSegmentBtns.Add(new SegmentBtnSlot
                {
                    Button = segBtn,
                    Bg = sBg,
                    Label = sLbl,
                    IntValue = (int)def.preset,
                    Width = 116f,
                    Height = 32f
                });
            }

            // Bottom Action Row: Play/Pause + Invert Depth
            _convPlayPauseBtn = CreateStyledPillButton("ConvPlayPauseBtn", heroCard.transform, "Play",
                new Vector2(-95f, -176f), new Vector2(174f, 42f), 14.5f,
                VisionOsGlassStyle.SurfaceContainerHighBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.OutlineVariantColor, 1.3f, out _, out _convPlayPauseLabel);
            _convPlayPauseBtn.onClick.AddListener(OnPlayPauseClicked);

            _convInvertDepthBtn = CreateStyledPillButton("ConvInvertDepthBtn", heroCard.transform, "Invert Depth: OFF",
                new Vector2(95f, -176f), new Vector2(174f, 42f), 13.5f,
                VisionOsGlassStyle.SurfaceContainerHighBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.OutlineVariantColor, 1.3f, out _convInvertDepthBg, out _convInvertDepthLabel);
            _convInvertDepthBtn.onClick.AddListener(() =>
            {
                playerController?.ToggleInvertDepth();
                RefreshConversionsTabState();
            });

            // ---- Right Column: Depth & Projection Tuning (348 x 460, spans +36..+384, borderless) ----
            const float rightW = 348f;
            var rightCard = CreateTransparentContainer("SpatialOutputCard", _conversionsTabRoot.transform,
                new Vector2(210f, -34f), new Vector2(rightW, cardH));

            var rightTitle = CreateText("RightTitle", rightCard.transform, "Depth & Projection Tuning", 17f,
                new Vector2(0f, 194f), new Vector2(308f, 26f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceText);
            rightTitle.fontStyle = FontStyles.Bold;

            // Depth Intensity 3-Segment Selector (Balanced | High | Extreme)
            CreateText("DepthIntensityLbl", rightCard.transform, "Depth Intensity", 13.5f,
                new Vector2(0f, 158f), new Vector2(308f, 22f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceText);

            var segTrack = CreateCardContainer("DepthSegTrack", rightCard.transform,
                new Vector2(0f, 122f), new Vector2(308f, 38f), 10f,
                VisionOsGlassStyle.SurfaceContainerLowestBg, VisionOsGlassStyle.OutlineVariantColor, 1.0f);

            _depthPresetBtns.Clear();
            (string lbl, float val, float x)[] depthPresets =
            {
                ("Balanced", 0.0114f, -100f), // 19% of 0.06f
                ("High",     0.0144f,    0f), // 24% of 0.06f
                ("Extreme",  0.0180f,  100f)  // 30% of 0.06f
            };
            for (int i = 0; i < depthPresets.Length; i++)
            {
                var p = depthPresets[i];
                var segBtn = CreateStyledPillButton($"DepthSeg_{p.lbl}", segTrack.transform, p.lbl,
                    new Vector2(p.x, 0f), new Vector2(96f, 30f), 13f,
                    Color.clear, VisionOsGlassStyle.OnSurfaceVariantText,
                    VisionOsGlassStyle.OutlineVariantColor, 0.0f, out var sBg, out var sLbl);
                segBtn.onClick.AddListener(() =>
                {
                    playerController?.SetDepthStrength(p.val);
                    SyncSettingsSlidersFromController();
                    RefreshConversionsTabState();
                });
                _depthPresetBtns.Add(new SegmentBtnSlot
                {
                    Button = segBtn,
                    Bg = sBg,
                    Label = sLbl,
                    DepthStrengthValue = p.val,
                    Width = 96f,
                    Height = 30f
                });
            }

            // Clean Toggle Description Cards
            _convAutoDepthSwitch = CreateDescriptionToggleCard("AutoDepthCard", rightCard.transform,
                "Auto 3D Depth", "Adaptive per-frame stereo pop-out.",
                new Vector2(0f, 48f), new Vector2(308f, 68f), () =>
                {
                    playerController?.ToggleAutoDepthStrength();
                    RefreshAllUiState();
                });

            _convAutoConvSwitch = CreateDescriptionToggleCard("AutoConvCard", rightCard.transform,
                "Auto Convergence", "Dynamic comfort for close-ups.",
                new Vector2(0f, -30f), new Vector2(308f, 68f), () =>
                {
                    playerController?.ToggleAutoConvergence();
                    RefreshAllUiState();
                });

            _convCurvedSwitch = CreateDescriptionToggleCard("CurvedProjCard", rightCard.transform,
                "Curved Cinema Projection", "Wrap screen onto a 140° theater arc.",
                new Vector2(0f, -108f), new Vector2(308f, 68f), () =>
                {
                    playerController?.ToggleScreenFlatCurved();
                    SyncSettingsSlidersFromController();
                    RefreshAllUiState();
                });

            // Output Spec Summary Card (FORMAT)
            var specCard = CreateCardContainer("OutputSpecSummary", rightCard.transform,
                new Vector2(0f, -186f), new Vector2(308f, 54f), 12f,
                VisionOsGlassStyle.SurfaceContainerLowBg, VisionOsGlassStyle.OutlineVariantColor, 1.1f);

            var fmtHdr = CreateText("FmtHdr", specCard.transform, "FORMAT", 10.5f,
                new Vector2(0f, 12f), new Vector2(276f, 16f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceVariantText);
            fmtHdr.characterSpacing = 1.2f;
            _convSpecFormatLabel = CreateText("FmtVal", specCard.transform, "VR Stereo", 13.5f,
                new Vector2(0f, -10f), new Vector2(276f, 20f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceText);
            _convSpecFormatLabel.fontStyle = FontStyles.Bold;

            _conversionsTabRoot.SetActive(false);
        }

        // ==================== Tab 4: Settings (Screen & Environment) ====================

        private void BuildSettingsTab(Transform stageParent, float stageW)
        {
            _settingsTabRoot = new GameObject("Tab_Settings");
            _settingsTabRoot.transform.SetParent(stageParent, false);
            var rt = _settingsTabRoot.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            var title = CreateText("SetTitle", _settingsTabRoot.transform, "SCREEN & ENVIRONMENT", 24f,
                new Vector2(-214f, 254f), new Vector2(340f, 32f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceText);
            title.fontStyle = FontStyles.Bold;
            title.characterSpacing = 1.4f;

            var setSub = CreateText("SetSubtitle", _settingsTabRoot.transform,
                "Adjust virtual theater geometry, 3D depth, and environment.", 13f,
                new Vector2(-204f, 228f), new Vector2(360f, 20f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceVariantText);
            setSub.overflowMode = TextOverflowModes.Ellipsis;

            var legalBtn = CreateStyledPillButton("SettingsLegalBtn", _settingsTabRoot.transform, "Legal",
                new Vector2(34f, 244f), new Vector2(80f, 36f), 14f,
                VisionOsGlassStyle.SurfaceContainerHighBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.OutlineVariantColor, 1.25f, out _, out _);
            legalBtn.onClick.AddListener(ToggleLegalComplianceModal);

            _uiTheaterWallBtn = CreateStyledPillButton("SettingsTheaterWallBtn", _settingsTabRoot.transform, "Theater Wall",
                new Vector2(144f, 244f), new Vector2(122f, 36f), 14f,
                VisionOsGlassStyle.SurfaceContainerHighBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.OutlineVariantColor, 1.25f, out _uiTheaterWallBg, out _uiTheaterWallLabel);
            _uiTheaterWallBtn.onClick.AddListener(OnTheaterWallClicked);

            var recenterTopBtn = CreateStyledPillButton("SettingsRecenterTopBtn", _settingsTabRoot.transform, "Recenter",
                new Vector2(274f, 244f), new Vector2(118f, 36f), 14.5f,
                VisionOsGlassStyle.SurfaceContainerHighBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.OutlineVariantColor, 1.25f, out _, out _);
            recenterTopBtn.onClick.AddListener(() =>
            {
                playerController?.RecenterScreen();
                SyncSettingsSlidersFromController();
            });

            var closeBtn = CreateCircleButton("CloseSetBtn", _settingsTabRoot.transform, "X", 15.5f,
                new Vector2(364f, 244f), 36f, VisionOsGlassStyle.SurfaceContainerBg,
                VisionOsGlassStyle.OutlineVariantColor, 1.2f, out _, out _,
                textColor: VisionOsGlassStyle.OnSurfaceVariantText);
            closeBtn.onClick.AddListener(() => SetSpatialShellOpen(false));

            // Sliders container (8 sliders cleanly spaced 44px apart with zero collider overlap, borderless)
            var slidersCard = CreateTransparentContainer("SettingsSlidersCard", _settingsTabRoot.transform,
                new Vector2(0f, 12f), new Vector2(768f, 366f));

            _uiDepthSlider = CreateConsumerSlider("DepthSlider", slidersCard.transform, "3D Depth",
                new Vector2(0f, 154f), 0f, 0.06f, 0.032f, out _uiDepthVal);
            _uiDepthSlider.onValueChanged.AddListener(v =>
            {
                playerController?.SetDepthStrength(v);
                if (_uiDepthVal != null) _uiDepthVal.text = $"{Mathf.RoundToInt((v / 0.06f) * 100f)}%";
            });

            _uiSizeSlider = CreateConsumerSlider("SizeSlider", slidersCard.transform, "Screen Size",
                new Vector2(0f, 110f), 0.5f, 3.5f, 1.0f, out _uiSizeVal);
            _uiSizeSlider.onValueChanged.AddListener(v =>
            {
                playerController?.SetScreenScale(v);
                if (_uiSizeVal != null) _uiSizeVal.text = $"{v * 100f:F0}%";
            });

            _uiDistSlider = CreateConsumerSlider("DistSlider", slidersCard.transform, "Distance",
                new Vector2(0f, 66f), 1.5f, 40f, 4.5f, out _uiDistVal);
            _uiDistSlider.onValueChanged.AddListener(v =>
            {
                playerController?.SetScreenDistance(v);
                if (_uiDistVal != null) _uiDistVal.text = $"{v:F1}m";
            });

            _uiCurveSlider = CreateConsumerSlider("CurveSlider", slidersCard.transform, "Screen Arc",
                new Vector2(0f, 22f), 0f, 1f, 0f, out _uiCurveVal);
            _uiCurveSlider.onValueChanged.AddListener(v =>
            {
                playerController?.SetScreenCurvature(v);
                RefreshSettingsTabState();
                RefreshRailCinemaBadge();
            });

            _uiSunHeightSlider = CreateConsumerSlider("SunHeightSlider", slidersCard.transform, "Sun Height",
                new Vector2(0f, -22f), -18f, 75f, 24f, out _uiSunHeightVal);
            _uiSunHeightSlider.onValueChanged.AddListener(v =>
            {
                if (beachEnvironment == null) beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
                beachEnvironment?.SetSunElevation(v);
                if (_uiSunHeightVal != null) _uiSunHeightVal.text = $"{v:F0}°";
            });

            _uiSunAngleSlider = CreateConsumerSlider("SunAngleSlider", slidersCard.transform, "Sun Angle",
                new Vector2(0f, -66f), -180f, 180f, 18f, out _uiSunAngleVal);
            _uiSunAngleSlider.onValueChanged.AddListener(v =>
            {
                if (beachEnvironment == null) beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
                beachEnvironment?.SetSunAzimuth(v);
                if (_uiSunAngleVal != null) _uiSunAngleVal.text = $"{v:F0}°";
            });

            _uiEnvSoundSlider = CreateConsumerSlider("EnvSoundSlider", slidersCard.transform, "Env Sound",
                new Vector2(0f, -110f), 0f, 1f, 0.35f, out _uiEnvSoundVal);
            _uiEnvSoundSlider.onValueChanged.AddListener(v =>
            {
                if (beachEnvironment == null) beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
                beachEnvironment?.SetEnvironmentVolume(v);
                RefreshSettingsTabState();
            });

            _uiUpscaleSlider = CreateConsumerSlider("UpscaleSlider", slidersCard.transform, "Upscaling",
                new Vector2(0f, -154f), 0.85f, 1.50f, 1.37f, out _uiUpscaleVal);
            _uiUpscaleSlider.onValueChanged.AddListener(v =>
            {
                float snapped = Mathf.Round(v * 100f) * 0.01f;
                playerController?.SetVrEyeResolutionScale(snapped);
                if (_uiUpscaleVal != null) _uiUpscaleVal.text = $"{snapped:F2}x";
            });

            // Quick Environment, Audio & Screen Action Pills (6 evenly spaced 120px pills with 8px gaps)
            float pillY = -218f;
            _uiFlatCurvedBtn = CreateStyledPillButton("FlatCurvedBtn", _settingsTabRoot.transform, "Flat Screen",
                new Vector2(-320f, pillY), new Vector2(120f, 44f), 13f,
                VisionOsGlassStyle.SurfaceContainerHighBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.OutlineVariantColor, 1.25f, out _, out _uiFlatCurvedLabel);
            _uiFlatCurvedBtn.onClick.AddListener(() =>
            {
                playerController?.ToggleScreenFlatCurved();
                if (_uiCurveSlider != null && playerController != null)
                    _uiCurveSlider.SetValueWithoutNotify(playerController.ScreenCurvature);
                RefreshAllUiState();
            });

            _uiEnvBtn = CreateStyledPillButton("EnvToggleBtn", _settingsTabRoot.transform, "Beach",
                new Vector2(-192f, pillY), new Vector2(120f, 44f), 13f,
                VisionOsGlassStyle.PrimaryTintBg, VisionOsGlassStyle.PrimaryCyan,
                VisionOsGlassStyle.PrimaryContainerCyan, 1.25f, out _, out _uiEnvLabel);
            _uiEnvBtn.onClick.AddListener(() =>
            {
                if (beachEnvironment == null) beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
                beachEnvironment?.ToggleEnvironment();
                RefreshSettingsTabState();
            });

            _uiTimeBtn = CreateStyledPillButton("TimeOfDayBtn", _settingsTabRoot.transform, "Day",
                new Vector2(-64f, pillY), new Vector2(120f, 44f), 13f,
                VisionOsGlassStyle.SecondaryContainerGold, VisionOsGlassStyle.SecondaryGold,
                VisionOsGlassStyle.SecondaryGold, 1.25f, out _, out _uiTimeLabel);
            _uiTimeBtn.onClick.AddListener(() =>
            {
                if (beachEnvironment == null) beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
                beachEnvironment?.CycleTimeOfDay();
                RefreshSettingsTabState();
            });

            _uiSpatialSoundBtn = CreateStyledPillButton("SpatialSoundBtn", _settingsTabRoot.transform, "Spatial Sound",
                new Vector2(64f, pillY), new Vector2(120f, 44f), 13f,
                VisionOsGlassStyle.PrimaryTintBg, VisionOsGlassStyle.PrimaryCyan,
                VisionOsGlassStyle.PrimaryContainerCyan, 1.25f, out _, out _uiSpatialSoundLabel);
            _uiSpatialSoundBtn.onClick.AddListener(() =>
            {
                if (beachEnvironment == null) beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
                beachEnvironment?.ToggleSpatialSound();
                RefreshSettingsTabState();
            });

            _uiLoungeMusicBtn = CreateStyledPillButton("LoungeMusicBtn", _settingsTabRoot.transform, "Lounge Music",
                new Vector2(192f, pillY), new Vector2(120f, 44f), 13f,
                VisionOsGlassStyle.SecondaryContainerGold, VisionOsGlassStyle.SecondaryGold,
                VisionOsGlassStyle.SecondaryGold, 1.25f, out _, out _uiLoungeMusicLabel);
            _uiLoungeMusicBtn.onClick.AddListener(() =>
            {
                if (beachEnvironment == null) beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
                beachEnvironment?.ToggleLoungeMusic();
                RefreshSettingsTabState();
            });

            var recenterBtn = CreateStyledPillButton("RecenterBtn", _settingsTabRoot.transform, "Recenter",
                new Vector2(320f, pillY), new Vector2(120f, 44f), 13f,
                VisionOsGlassStyle.SurfaceContainerHighBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.OutlineVariantColor, 1.25f, out _, out _);
            recenterBtn.onClick.AddListener(() =>
            {
                playerController?.RecenterScreen();
                SyncSettingsSlidersFromController();
            });

            BuildLegalComplianceModal(_settingsTabRoot.transform);

            _settingsTabRoot.SetActive(false);
        }

        private void BuildLegalComplianceModal(Transform settingsRoot)
        {
            _legalComplianceModal = CreateCardContainer("LegalComplianceModal", settingsRoot,
                new Vector2(0f, -20f), new Vector2(768f, 446f), 18f,
                VisionOsGlassStyle.SurfaceContainerHighBg, VisionOsGlassStyle.PrimaryContainerCyan, 1.5f);

            var modalTitle = CreateText("LegalModalTitle", _legalComplianceModal.transform, "PRIVACY, STORE & OPEN-SOURCE LICENSES", 18f,
                new Vector2(-112f, 192f), new Vector2(500f, 28f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceText);
            modalTitle.fontStyle = FontStyles.Bold;
            modalTitle.characterSpacing = 1.0f;

            var backBtn = CreateStyledPillButton("LegalModalBackBtn", _legalComplianceModal.transform, "Back",
                new Vector2(316f, 192f), new Vector2(96f, 34f), 13.5f,
                VisionOsGlassStyle.SurfaceContainerBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.OutlineVariantColor, 1.25f, out _, out _);
            backBtn.onClick.AddListener(() => SetLegalComplianceModalVisible(false));

            _legalStoreStatusLabel = CreateText("LegalStoreStatus", _legalComplianceModal.transform,
                "Meta Store: Checking entitlement...", 12.5f,
                new Vector2(-106f, 148f), new Vector2(512f, 26f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.PrimaryCyan);
            _legalStoreStatusLabel.fontStyle = FontStyles.Bold;

            var restoreBtn = CreateStyledPillButton("RestorePurchasesBtn", _legalComplianceModal.transform, "Restore Purchases",
                new Vector2(274f, 148f), new Vector2(180f, 34f), 13f,
                VisionOsGlassStyle.PrimaryTintBg, VisionOsGlassStyle.PrimaryCyan,
                VisionOsGlassStyle.PrimaryContainerCyan, 1.25f, out _, out _);
            restoreBtn.onClick.AddListener(() =>
            {
                MetaPlatformComplianceManager.Instance?.RestorePurchases();
                RefreshLegalStoreStatus();
            });

            var privacyText = CreateText("LegalPrivacyText", _legalComplianceModal.transform,
                LegalAndComplianceNotices.PrivacySummary, 12f,
                new Vector2(0f, 40f), new Vector2(724f, 168f), TextAlignmentOptions.TopLeft,
                VisionOsGlassStyle.OnSurfaceText);
            privacyText.textWrappingMode = TextWrappingModes.Normal;

            var licensesText = CreateText("LegalLicensesText", _legalComplianceModal.transform,
                LegalAndComplianceNotices.OpenSourceLicenses, 11.5f,
                new Vector2(0f, -124f), new Vector2(724f, 152f), TextAlignmentOptions.TopLeft,
                VisionOsGlassStyle.OnSurfaceVariantText);
            licensesText.textWrappingMode = TextWrappingModes.Normal;

            _legalComplianceModal.SetActive(false);
        }

        private void ToggleLegalComplianceModal()
        {
            if (_legalComplianceModal == null)
                return;
            SetLegalComplianceModalVisible(!_legalComplianceModal.activeSelf);
        }

        private void SetLegalComplianceModalVisible(bool visible)
        {
            if (_legalComplianceModal == null)
                return;
            _legalComplianceModal.SetActive(visible);
            if (visible)
                RefreshLegalStoreStatus();
        }

        private void RefreshLegalStoreStatus()
        {
            if (_legalStoreStatusLabel == null)
                return;
            var mgr = MetaPlatformComplianceManager.Instance;
            _legalStoreStatusLabel.text = mgr != null
                ? $"Meta Store: {mgr.StatusMessage}"
                : "Meta Store: Ready";
        }

        private void BuildDevDebugPanel()
        {
            _devDebugPanel = new GameObject("DevDebugTelemetryPanel");
            _devDebugPanel.transform.SetParent(transform, false);
            var rt = _devDebugPanel.AddComponent<RectTransform>();
            rt.anchoredPosition = new Vector2(0f, -148f);
            rt.sizeDelta = new Vector2(780f, 150f);

            var bg = _devDebugPanel.AddComponent<Image>();
            bg.color = VisionOsGlassStyle.SurfaceContainerLowestBg;
            bg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, 780f, 150f, 18f, 1.3f);
            bg.raycastTarget = false;

            _devDebugText = CreateText("DevDebugText", _devDebugPanel.transform, "DEV DEBUG — Initializing...", 14.5f,
                new Vector2(-72f, 0f), new Vector2(610f, 134f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.PrimaryCyan);
            _devDebugText.textWrappingMode = TextWrappingModes.Normal;
            _devDebugText.raycastTarget = false;

            _devModelBtn = CreateStyledPillButton("DevModelCycleBtn", _devDebugPanel.transform, "Model",
                new Vector2(308f, 0f), new Vector2(132f, 48f), 15.5f,
                VisionOsGlassStyle.SurfaceContainerHighBg, VisionOsGlassStyle.OnSurfaceText,
                VisionOsGlassStyle.OutlineVariantColor, 1.2f, out _, out _devModelBtnLabel);
            _devModelBtn.onClick.AddListener(OnDevCycleModelClicked);

            bool showDev = playerController != null && playerController.IsDevDebugEnabled;
            _devDebugPanel.SetActive(showDev);
        }

        // ==================== Actions & Navigation ====================

        private void ToggleSpatialShell()
        {
            bool nextOpen = _spatialShellPanel == null || !_spatialShellPanel.activeSelf;
            SetSpatialShellOpen(nextOpen);
        }

        public void CloseSpatialShellIfOpen()
        {
            if (_spatialShellPanel != null && _spatialShellPanel.activeSelf)
                SetSpatialShellOpen(false);
        }

        private void OnBookmarksDockClicked()
        {
            if (_browserHud == null)
                _browserHud = FindAnyObjectByType<BrowserHudController>();
            if (_browserHud == null)
                return;

            bool willOpen = !_browserHud.IsBookmarksMenuOpen;
            if (willOpen)
                CloseSpatialShellIfOpen();
            _browserHud.ToggleBookmarksMenu();
            RefreshAllUiState();
        }

        private void SetSpatialShellOpen(bool open, ShellTab? targetTab = null)
        {
            if (targetTab.HasValue)
                _activeTab = targetTab.Value;

            if (open)
            {
                if (_browserHud == null)
                    _browserHud = FindAnyObjectByType<BrowserHudController>();
                _browserHud?.CloseBookmarksMenu();

                if (playerController != null && playerController.LocalVideos.Count == 0)
                    playerController.RefreshLocalVideos();
                RebuildFilteredMedia();
                SyncSettingsSlidersFromController();
                SelectShellTab(_activeTab);
            }

            bool wasOpen = _spatialShellPanel != null && _spatialShellPanel.activeSelf;
            if (_spatialShellPanel != null)
                _spatialShellPanel.SetActive(open);

            if (wasOpen != open)
                SpatialUiAudio.PlayPanelReveal(transform.position, open);

            if (open && Camera.main != null)
                _movablePanel?.ResolveCollisions(Camera.main.transform);

            RefreshAllUiState();
            OnDrawerOpenChanged?.Invoke(IsAnyDrawerOpen);
        }

        private void SelectShellTab(ShellTab tab)
        {
            _activeTab = tab;

            if (_homeTabRoot != null) _homeTabRoot.SetActive(tab == ShellTab.Home);
            if (_libraryTabRoot != null) _libraryTabRoot.SetActive(tab == ShellTab.Library);
            if (_conversionsTabRoot != null) _conversionsTabRoot.SetActive(tab == ShellTab.Conversions);
            if (_settingsTabRoot != null) _settingsTabRoot.SetActive(tab == ShellTab.Settings);

            for (int i = 0; i < _navItems.Count; i++)
            {
                var item = _navItems[i];
                bool active = item.Tab == tab;
                if (item.Bg != null)
                {
                    item.Bg.color = active ? VisionOsGlassStyle.PrimaryTintBg : Color.clear;
                    item.Bg.material = active
                        ? VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                            _glassShader, 148f, 40f, 20f, 1.30f, 0.84f, rimColor: VisionOsGlassStyle.GlassRimCyan)
                        : null;
                }
                Color iconCol = active ? VisionOsGlassStyle.PrimaryCyan : VisionOsGlassStyle.OnSurfaceVariantText;
                if (item.IconImage != null) item.IconImage.color = iconCol;
                if (item.IconLabel != null) item.IconLabel.color = iconCol;
                if (item.TitleLabel != null) item.TitleLabel.color = active ? VisionOsGlassStyle.OnSurfaceText : VisionOsGlassStyle.OnSurfaceVariantText;
            }

            if (tab == ShellTab.Home) RenderHomeCards();
            else if (tab == ShellTab.Library) RenderLibraryPage();
            else if (tab == ShellTab.Conversions) RefreshConversionsTabState();
            else if (tab == ShellTab.Settings)
            {
                SyncSettingsSlidersFromController();
                RefreshSettingsTabState();
            }
        }

        private void OnLaunchCinemaClicked()
        {
            if (playerController == null)
            {
                SetSpatialShellOpen(false);
                return;
            }

            if (playerController.IsIdleBlackScreen)
            {
                if (_filteredMedia.Count > 0)
                    playerController.PlayLocalVideo(_filteredMedia[0]);
                else if (playerController.LocalVideos.Count > 0)
                    playerController.PlayLocalVideo(playerController.LocalVideos[0]);
                else
                    playerController.StartLiveDemo();
            }
            else if (!playerController.IsPlayingMedia)
            {
                playerController.TogglePlayPause();
            }

            SetSpatialShellOpen(false);
        }

        private void OnPlayPauseClicked()
        {
            if (playerController == null) return;
            if (playerController.IsIdleBlackScreen)
            {
                SetSpatialShellOpen(true, ShellTab.Home);
                return;
            }
            playerController.TogglePlayPause();
            RefreshAllUiState();
        }

        private void OnStopClicked()
        {
            playerController?.EnterIdleBlackScreen();
            RefreshAllUiState();
        }

        private void SkipLocalMediaSeconds(double deltaSeconds)
        {
            if (playerController == null || !playerController.CanSeekLocalMedia)
                return;

            double duration = playerController.LocalMediaDurationSeconds;
            if (duration <= 0.1)
                return;

            double target = Math.Max(0.0, Math.Min(duration, playerController.LocalMediaPositionSeconds + deltaSeconds));
            playerController.SeekLocalMediaSeconds(target);
            _lastSeekerUserInputTime = Time.unscaledTime;
            if (_seekerSlider != null)
                _seekerSlider.SetValueWithoutNotify(Mathf.Clamp01((float)(target / duration)));
            if (_seekerElapsedLabel != null)
                _seekerElapsedLabel.text = FormatTimeSeconds(target);
        }

        private void OnBrowserClicked()
        {
            playerController?.ToggleBrowserMode();
            RefreshAllUiState();
        }

        private void OnToggle3DClicked()
        {
            playerController?.ToggleSimple3DMode();
            bool is3D = playerController != null && playerController.CurrentViewMode != StereoViewMode.VR_Flat_2D;
            SpatialUiAudio.PlayToggle(transform.position, is3D);
            RefreshAllUiState();
        }

        private void OnDevCycleModelClicked()
        {
            if (playerController == null || depthEstimator == null) return;
            int modelCount = playerController.IsWebModelRestrictedToFastAndTurbo ? 2 : 3;
            int next = ((int)depthEstimator.ActivePreset + 1) % modelCount;
            playerController.SetModelPreset(next);
            RefreshAllUiState();
        }

        private void OnSeekerSliderChanged(float normalizedValue)
        {
            if (playerController == null || !playerController.CanSeekLocalMedia)
                return;

            double duration = playerController.LocalMediaDurationSeconds;
            if (duration <= 0.1)
                return;

            double targetSec = Mathf.Clamp01(normalizedValue) * duration;
            if (_seekerElapsedLabel != null)
                _seekerElapsedLabel.text = FormatTimeSeconds(targetSec);

            _lastSeekerUserInputTime = Time.unscaledTime;
            _pendingSeekSeconds = targetSec;
            _hasPendingSeek = true;

            if (Time.unscaledTime - _lastSeekDispatchTime >= 0.14f)
            {
                _hasPendingSeek = false;
                _lastSeekDispatchTime = Time.unscaledTime;
                playerController.SeekLocalMediaSeconds(targetSec);
            }
        }

        // ==================== Layout & State Refresh ====================

        private void ApplyDockExpandedLayout(bool expanded, bool force = false)
        {
            if (!force && _isDockExpanded == expanded)
                return;

            _isDockExpanded = expanded;
            float dockH = expanded ? DockExpandedHeight : DockCompactHeight;

            if (_dockRt != null)
                _dockRt.sizeDelta = new Vector2(DockWidth, dockH);

            if (_dockBg != null)
            {
                _dockBg.enabled = true;
                float radius = expanded ? 30f : dockH * 0.5f;
                _dockBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                    _glassShader, DockWidth, dockH, radius, 1.30f, 0.72f, 0.14f, 0.010f, 0.10f,
                    VisionOsGlassStyle.GlassRimIce);
            }
            if (_dockShadowImg != null)
                _dockShadowImg.rectTransform.sizeDelta = new Vector2(DockWidth + 52f, dockH + 52f);

            if (_dockCollider == null)
                _dockCollider = GetComponent<BoxCollider>();
            if (_dockCollider != null)
            {
                _dockCollider.center = new Vector3(0f, 0f, 6f);
                _dockCollider.size = new Vector3(DockWidth, dockH, 2f);
            }

            if (_nowPlayingTitle != null)
            {
                _nowPlayingTitle.gameObject.SetActive(expanded);
                _nowPlayingTitle.rectTransform.anchoredPosition = new Vector2(0f, 48f);
            }

            if (_seekerRow != null)
                _seekerRow.SetActive(expanded);

            if (_transportRowRt != null)
                _transportRowRt.anchoredPosition = new Vector2(0f, expanded ? -26f : 0f);

            if (_spatialShellPanel != null)
            {
                var rt = _spatialShellPanel.GetComponent<RectTransform>();
                if (rt != null)
                    rt.anchoredPosition = new Vector2(0f, dockH * 0.5f + 20f + ShellHeight * 0.5f);
            }
        }

        private void RefreshSeekerProgress()
        {
            bool showSeeker = playerController != null && playerController.CanSeekLocalMedia;
            ApplyDockExpandedLayout(showSeeker);

            if (!showSeeker)
                return;

            double duration = playerController.LocalMediaDurationSeconds;
            if (_seekerDurationLabel != null)
                _seekerDurationLabel.text = FormatTimeSeconds(duration);

            if (Time.unscaledTime - _lastSeekerUserInputTime < 0.45f)
                return;

            double pos = playerController.LocalMediaPositionSeconds;
            float norm = duration > 0.1 ? Mathf.Clamp01((float)(pos / duration)) : 0f;
            if (_seekerSlider != null)
                _seekerSlider.SetValueWithoutNotify(norm);
            if (_seekerElapsedLabel != null)
                _seekerElapsedLabel.text = FormatTimeSeconds(pos);
        }

        private void RebuildFilteredMedia()
        {
            _filteredMedia.Clear();
            var all = playerController != null ? playerController.LocalVideos : null;

            var folders = new List<string> { "All" };
            if (all != null)
            {
                for (int i = 0; i < all.Count; i++)
                {
                    string f = all[i].FolderName;
                    if (!string.IsNullOrEmpty(f) && !folders.Contains(f) && folders.Count < _libFolderChips.Count)
                        folders.Add(f);
                }

                if (!folders.Contains(_activeFolderFilter))
                    _activeFolderFilter = "All";

                for (int i = 0; i < all.Count; i++)
                {
                    if (_activeFolderFilter == "All" ||
                        string.Equals(all[i].FolderName, _activeFolderFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        _filteredMedia.Add(all[i]);
                    }
                }
            }

            for (int i = 0; i < _libFolderChips.Count; i++)
            {
                var chip = _libFolderChips[i];
                if (i < folders.Count)
                {
                    chip.Root.SetActive(true);
                    chip.Key = folders[i];
                    chip.Label.text = folders[i];
                    bool active = string.Equals(_activeFolderFilter, chip.Key, StringComparison.OrdinalIgnoreCase);
                    ApplyChipStyle(chip, active);
                }
                else
                {
                    chip.Root.SetActive(false);
                }
            }

            int totalPages = Mathf.Max(1, Mathf.CeilToInt(_filteredMedia.Count / (float)LibItemsPerPage));
            _currentPage = Mathf.Clamp(_currentPage, 0, totalPages - 1);

            RenderHomeCards();
            RenderLibraryPage();
        }

        private void RefreshHomeFilterChips()
        {
            for (int i = 0; i < _homeFilterChips.Count; i++)
                ApplyChipStyle(_homeFilterChips[i], i == _homeFilterIndex);
        }

        private void ApplyChipStyle(FilterChipSlot chip, bool active)
        {
            if (chip == null || chip.Bg == null) return;
            chip.Bg.color = active ? VisionOsGlassStyle.PrimaryTintBg : VisionOsGlassStyle.SurfaceContainerBg;
            chip.Bg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, chip.Width, chip.Height, chip.Height * 0.5f, 1.25f,
                active ? 0.80f : 0.42f,
                rimColor: active ? VisionOsGlassStyle.PrimaryContainerCyan : VisionOsGlassStyle.OutlineVariantColor);
            if (chip.Label != null)
                chip.Label.color = active ? VisionOsGlassStyle.PrimaryCyan : VisionOsGlassStyle.OnSurfaceVariantText;
        }

        private void RenderHomeCards()
        {
            var all = playerController != null ? playerController.LocalVideos : null;
            int total = all != null ? all.Count : 0;

            if (_homeEmptyState != null)
                _homeEmptyState.SetActive(total == 0);

            string activePath = playerController != null && !playerController.IsIdleBlackScreen && !playerController.IsBrowserMode
                ? playerController.CurrentVideoPath
                : "";

            for (int i = 0; i < _homeCards.Count; i++)
            {
                var slot = _homeCards[i];
                if (i < total)
                {
                    BindMediaCard(slot, all[i], activePath);
                }
                else
                {
                    slot.BoundItem = null;
                    if (slot.Thumbnail != null)
                    {
                        slot.Thumbnail.texture = null;
                        slot.Thumbnail.enabled = false;
                    }
                    slot.Root.SetActive(false);
                }
            }
        }

        private void RenderLibraryPage()
        {
            int count = _filteredMedia.Count;
            if (_libCountLabel != null)
                _libCountLabel.text = count == 1 ? "1 video" : $"{count} videos";

            int totalPages = Mathf.Max(1, Mathf.CeilToInt(count / (float)LibItemsPerPage));
            _currentPage = Mathf.Clamp(_currentPage, 0, totalPages - 1);

            if (_libPageLabel != null)
                _libPageLabel.text = $"Page {_currentPage + 1} / {totalPages}";

            if (_libPrevPageBtn != null) _libPrevPageBtn.gameObject.SetActive(totalPages > 1);
            if (_libNextPageBtn != null) _libNextPageBtn.gameObject.SetActive(totalPages > 1);
            if (_libEmptyLabel != null) _libEmptyLabel.gameObject.SetActive(count == 0);

            string activePath = playerController != null && !playerController.IsIdleBlackScreen && !playerController.IsBrowserMode
                ? playerController.CurrentVideoPath
                : "";

            int startIdx = _currentPage * LibItemsPerPage;
            for (int i = 0; i < _libCards.Count; i++)
            {
                var slot = _libCards[i];
                int idx = startIdx + i;
                if (idx < count)
                {
                    BindMediaCard(slot, _filteredMedia[idx], activePath);
                }
                else
                {
                    slot.BoundItem = null;
                    if (slot.Thumbnail != null)
                    {
                        slot.Thumbnail.texture = null;
                        slot.Thumbnail.enabled = false;
                    }
                    slot.Root.SetActive(false);
                }
            }
        }

        private void BindMediaCard(MediaCardSlot slot, LocalMediaItem item, string activePath)
        {
            slot.BoundItem = item;
            slot.Root.SetActive(true);
            slot.Title.text = item.DisplayName;
            slot.Meta.text = item.FormattedFolderAndSize;

            string dur = item.FormattedDuration;
            bool hasDur = !string.IsNullOrEmpty(dur);
            if (slot.DurationBadge != null) slot.DurationBadge.SetActive(hasDur);
            if (hasDur && slot.DurationLabel != null) slot.DurationLabel.text = dur;

            bool isPlayingThis = !string.IsNullOrEmpty(activePath) &&
                                 string.Equals(activePath, item.PathOrUri, StringComparison.OrdinalIgnoreCase);

            // Card border highlights luminous cyan when active
            slot.Bg.color = isPlayingThis ? VisionOsGlassStyle.PrimaryTintBg : VisionOsGlassStyle.SurfaceContainerBg;
            slot.Bg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, slot.Width, slot.Height, slot.Radius, isPlayingThis ? 1.6f : 1.25f,
                isPlayingThis ? 0.85f : 0.45f,
                rimColor: isPlayingThis ? VisionOsGlassStyle.PrimaryContainerCyan : VisionOsGlassStyle.OutlineVariantColor);

            if (slot.FormatBadgeLabel != null)
            {
                bool isSbs = item.DisplayName.IndexOf("SBS", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             item.DisplayName.IndexOf("3D", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isPlayingThis)
                {
                    slot.FormatBadgeLabel.text = "NOW PLAYING";
                    slot.FormatBadgeLabel.color = VisionOsGlassStyle.PrimaryCyan;
                }
                else if (isSbs)
                {
                    slot.FormatBadgeLabel.text = "3D SBS";
                    slot.FormatBadgeLabel.color = VisionOsGlassStyle.SecondaryGold;
                }
                else
                {
                    slot.FormatBadgeLabel.text = "2D → 3D";
                    slot.FormatBadgeLabel.color = VisionOsGlassStyle.PrimaryCyan;
                }
            }

            if (slot.Thumbnail != null)
            {
                if (_thumbnailLoader != null && _thumbnailLoader.TryGetCached(item.PathOrUri, out Texture2D cachedThumb))
                {
                    slot.Thumbnail.texture = cachedThumb;
                    slot.Thumbnail.enabled = true;
                }
                else
                {
                    slot.Thumbnail.texture = null;
                    slot.Thumbnail.enabled = false;
                    if (_thumbnailLoader != null)
                    {
                        var capturedSlot = slot;
                        var capturedItem = item;
                        _thumbnailLoader.RequestThumbnail(item.PathOrUri, tex =>
                        {
                            if (capturedSlot == null || capturedSlot.Thumbnail == null || capturedSlot.BoundItem != capturedItem)
                                return;
                            capturedSlot.Thumbnail.texture = tex;
                            capturedSlot.Thumbnail.enabled = true;
                        });
                    }
                }
            }
        }

        private void SyncSettingsSlidersFromController()
        {
            if (playerController == null) return;

            if (_uiSizeSlider != null)
            {
                _uiSizeSlider.minValue = playerController.ScreenMinScale;
                _uiSizeSlider.maxValue = playerController.ScreenMaxScale;
                _uiSizeSlider.SetValueWithoutNotify(playerController.ScreenScale);
                if (_uiSizeVal != null) _uiSizeVal.text = $"{playerController.ScreenScale * 100f:F0}%";
            }

            if (_uiDistSlider != null)
            {
                _uiDistSlider.minValue = playerController.ScreenMinDistance;
                _uiDistSlider.maxValue = playerController.ScreenMaxDistance;
                _uiDistSlider.SetValueWithoutNotify(playerController.ScreenDistance);
                if (_uiDistVal != null) _uiDistVal.text = $"{playerController.ScreenDistance:F1}m";
            }

            if (_uiCurveSlider != null)
                _uiCurveSlider.SetValueWithoutNotify(playerController.ScreenCurvature);

            if (_uiDepthSlider != null)
            {
                _uiDepthSlider.SetValueWithoutNotify(playerController.UserDepthStrength);
                if (_uiDepthVal != null)
                    _uiDepthVal.text = $"{Mathf.RoundToInt((playerController.UserDepthStrength / 0.06f) * 100f)}%";
            }

            if (_uiUpscaleSlider != null)
            {
                float eyeScale = playerController.VrEyeResolutionScale;
                _uiUpscaleSlider.SetValueWithoutNotify(eyeScale);
                if (_uiUpscaleVal != null)
                    _uiUpscaleVal.text = $"{eyeScale:F2}x";
            }

            if (beachEnvironment == null)
                beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
            if (beachEnvironment != null)
            {
                HandleSunAnglesChanged(beachEnvironment.SunElevationDegrees, beachEnvironment.SunAzimuthDegrees);
                if (_uiEnvSoundSlider != null)
                    _uiEnvSoundSlider.SetValueWithoutNotify(beachEnvironment.EnvironmentVolume);
            }

            RefreshSettingsTabState();
        }

        private void RefreshAllUiState()
        {
            RefreshDockState();
            RefreshRailCinemaBadge();

            if (_spatialShellPanel != null && _spatialShellPanel.activeSelf)
            {
                if (_activeTab == ShellTab.Conversions) RefreshConversionsTabState();
                else if (_activeTab == ShellTab.Settings) RefreshSettingsTabState();
            }

            RefreshDevDebugOverlay();
            RefreshSeekerProgress();
        }

        private void RefreshRailCinemaBadge()
        {
            bool wallSnapped = playerController != null && playerController.IsScreenWallSnapped;
            float curve = playerController != null ? playerController.ScreenCurvature : 0f;
            bool isFlat = curve <= 0.01f;
            string arcText = wallSnapped
                ? "Theater Wall"
                : (isFlat ? "Flat Cinema" : $"{Mathf.RoundToInt(Mathf.Lerp(40f, 140f, curve))}° Curved");

            if (_railCinemaModeLabel != null)
                _railCinemaModeLabel.text = arcText;
            if (_homeScreenArcLabel != null)
                _homeScreenArcLabel.text = wallSnapped
                    ? "Screen: Theater Wall"
                    : (isFlat ? "Screen Arc: Flat" : $"Screen Arc: {Mathf.RoundToInt(Mathf.Lerp(40f, 140f, curve))}°");
        }

        private void RefreshDockState()
        {
            if (playerController == null) return;

            bool isIdle = playerController.IsIdleBlackScreen;
            bool inBrowser = playerController.IsBrowserMode;
            bool isPlaying = playerController.IsPlayingMedia;
            StereoViewMode vm = playerController.CurrentViewMode;
            bool is3D = vm != StereoViewMode.VR_Flat_2D;
            bool shellOpen = _spatialShellPanel != null && _spatialShellPanel.activeSelf;

            if (_nowPlayingTitle != null)
            {
                if (isIdle)
                    _nowPlayingTitle.text = "STAGE3D  •  Ready";
                else if (inBrowser)
                    _nowPlayingTitle.text = string.IsNullOrWhiteSpace(playerController.CurrentSourceName)
                        ? "Web Browser"
                        : playerController.CurrentSourceName;
                else
                    _nowPlayingTitle.text = string.IsNullOrWhiteSpace(playerController.CurrentSourceName)
                        ? "Playing Video"
                        : playerController.CurrentSourceName;
            }

            // Shell Three-Dot toggle button
            if (_shellToggleBg != null)
            {
                _shellToggleBg.color = shellOpen ? VisionOsGlassStyle.PrimaryTintBg : VisionOsGlassStyle.SurfaceContainerHighBg;
                _shellToggleBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                    _glassShader, 46f, 46f, 23f, 1.30f, shellOpen ? 0.88f : 0.68f,
                    rimColor: shellOpen ? VisionOsGlassStyle.GlassRimCyan : VisionOsGlassStyle.GlassRimIce);
            }
            if (_shellToggleIconImg != null)
                _shellToggleIconImg.color = shellOpen ? VisionOsGlassStyle.PrimaryCyan : VisionOsGlassStyle.OnSurfaceText;
            if (_shellToggleLabel != null)
                _shellToggleLabel.color = shellOpen ? VisionOsGlassStyle.PrimaryCyan : VisionOsGlassStyle.OnSurfaceText;

            // Bookmarks Launcher toggle button
            bool bmOpen = _browserHud != null && _browserHud.IsBookmarksMenuOpen;
            if (_bookmarksBtnBg != null)
            {
                _bookmarksBtnBg.color = bmOpen ? VisionOsGlassStyle.SecondaryContainerGold : VisionOsGlassStyle.SurfaceContainerHighBg;
                _bookmarksBtnBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                    _glassShader, 46f, 46f, 23f, 1.25f, bmOpen ? 0.88f : 0.64f,
                    rimColor: bmOpen ? VisionOsGlassStyle.GlassRimGold : VisionOsGlassStyle.GlassRimSoft);
            }
            if (_bookmarksBtnIconImg != null)
                _bookmarksBtnIconImg.color = bmOpen ? VisionOsGlassStyle.SecondaryGold : VisionOsGlassStyle.OnSurfaceVariantText;

            // Browser toggle button
            if (_browserBtnBg != null)
            {
                _browserBtnBg.color = inBrowser ? VisionOsGlassStyle.PrimaryTintBg : VisionOsGlassStyle.SurfaceContainerHighBg;
                _browserBtnBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                    _glassShader, 82f, 40f, 20f, 1.25f, inBrowser ? 0.88f : 0.60f,
                    rimColor: inBrowser ? VisionOsGlassStyle.GlassRimCyan : VisionOsGlassStyle.GlassRimSoft);
            }
            if (_browserBtnIconImg != null)
                _browserBtnIconImg.color = inBrowser ? VisionOsGlassStyle.PrimaryCyan : VisionOsGlassStyle.OnSurfaceVariantText;
            if (_browserBtnLabel != null)
            {
                _browserBtnLabel.text = "Web";
                _browserBtnLabel.color = inBrowser ? VisionOsGlassStyle.OnSurfaceText : VisionOsGlassStyle.OnSurfaceVariantText;
            }

            // Theater Wall toggle button
            bool wallSnapped = playerController.IsScreenWallSnapped;
            if (_theaterBtnBg != null)
            {
                _theaterBtnBg.color = wallSnapped ? VisionOsGlassStyle.SecondaryContainerGold : VisionOsGlassStyle.SurfaceContainerHighBg;
                _theaterBtnBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                    _glassShader, 96f, 40f, 20f, 1.25f, wallSnapped ? 0.90f : 0.60f,
                    rimColor: wallSnapped ? VisionOsGlassStyle.GlassRimGold : VisionOsGlassStyle.GlassRimSoft);
            }
            if (_theaterBtnIconImg != null)
                _theaterBtnIconImg.color = wallSnapped ? VisionOsGlassStyle.SecondaryGold : VisionOsGlassStyle.OnSurfaceVariantText;
            if (_theaterBtnLabel != null)
            {
                _theaterBtnLabel.text = "Theater";
                _theaterBtnLabel.color = wallSnapped ? VisionOsGlassStyle.OnSurfaceText : VisionOsGlassStyle.OnSurfaceVariantText;
            }

            // Hero Play/Pause icon
            if (_playPauseIconImg != null)
                _playPauseIconImg.sprite = isPlaying
                    ? VisionOsGlassStyle.GetOrCreatePauseIconSprite()
                    : VisionOsGlassStyle.GetOrCreatePlayIconSprite();

            // VR 3D mode Stitch switch
            if (_dock3DSwitch != null)
            {
                if (vm == StereoViewMode.Depth_Debug)
                {
                    UpdateToggleSwitchVisual(_dock3DSwitch, true, overrideGold: true);
                    if (_dock3DSwitch.CaptionLabel != null)
                        _dock3DSwitch.CaptionLabel.text = "Depth map";
                }
                else
                {
                    UpdateToggleSwitchVisual(_dock3DSwitch, is3D);
                    if (_dock3DSwitch.CaptionLabel != null)
                        _dock3DSwitch.CaptionLabel.text = "2D → 3D";
                }
            }
        }

        private void RefreshConversionsTabState()
        {
            if (playerController == null) return;

            StereoViewMode curMode = playerController.CurrentViewMode;
            bool is3D = curMode != StereoViewMode.VR_Flat_2D;
            bool isIdle = playerController.IsIdleBlackScreen;
            bool isPlaying = playerController.IsPlayingMedia;
            bool inverted = playerController.IsDepthInverted;

            if (_convStatusBadgeBg != null)
            {
                _convStatusBadgeBg.color = is3D ? VisionOsGlassStyle.PrimaryTintBg : VisionOsGlassStyle.SurfaceContainerHighBg;
                _convStatusBadgeBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                    _glassShader, 156f, 30f, 15f, 1.2f, is3D ? 0.80f : 0.45f,
                    rimColor: is3D ? VisionOsGlassStyle.PrimaryContainerCyan : VisionOsGlassStyle.OutlineVariantColor);
            }
            if (_convStatusBadgeLabel != null)
            {
                _convStatusBadgeLabel.text = isIdle ? "STANDBY" : (is3D ? "REAL-TIME 3D" : "2D FLAT");
                _convStatusBadgeLabel.color = is3D ? VisionOsGlassStyle.PrimaryCyan : VisionOsGlassStyle.OnSurfaceVariantText;
            }

            if (_convMediaTitleLabel != null)
            {
                _convMediaTitleLabel.text = isIdle
                    ? "Select a video or open Browser for 2D → 3D"
                    : (string.IsNullOrWhiteSpace(playerController.CurrentSourceName) ? "Active Video" : playerController.CurrentSourceName);
            }

            if (_convProgressPctLabel != null)
            {
                if (isIdle)
                    _convProgressPctLabel.text = "READY";
                else if (!is3D)
                    _convProgressPctLabel.text = "2D MODE";
                else
                {
                    float depthFps = depthEstimator != null ? depthEstimator.DepthFps : 0f;
                    _convProgressPctLabel.text = depthFps > 1f ? $"LIVE • {depthFps:F0} FPS" : "LIVE 3D";
                }
            }

            if (_convStatsLabel != null)
            {
                int depthPct = Mathf.RoundToInt((playerController.UserDepthStrength / 0.06f) * 100f);
                string res = string.IsNullOrEmpty(playerController.VideoResolutionLabel) ? "Auto" : playerController.VideoResolutionLabel;
                string modeName = curMode switch
                {
                    StereoViewMode.VR_Native_SBS => "3D SBS",
                    StereoViewMode.VR_Native_OU => "3D OU",
                    StereoViewMode.VR_Flat_2D => "Flat 2D",
                    _ => "AI 2D→3D"
                };
                _convStatsLabel.text = $"Depth {depthPct}%  •  {res}  •  {modeName}";
            }

            if (_convToggle3DBg != null)
            {
                _convToggle3DBg.color = is3D ? VisionOsGlassStyle.PrimaryTintBg : VisionOsGlassStyle.SurfaceContainerHighBg;
                _convToggle3DBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                    _glassShader, 364f, 46f, 23f, 1.4f, is3D ? 0.88f : 0.45f,
                    rimColor: is3D ? VisionOsGlassStyle.PrimaryContainerCyan : VisionOsGlassStyle.OutlineVariantColor);
            }
            if (_convToggle3DLabel != null)
            {
                _convToggle3DLabel.text = is3D ? "2D → 3D Conversion: ON" : "Enable 2D → 3D Conversion";
                _convToggle3DLabel.color = is3D ? VisionOsGlassStyle.PrimaryCyan : VisionOsGlassStyle.OnSurfaceText;
            }

            if (_convPlayPauseLabel != null)
                _convPlayPauseLabel.text = isPlaying ? "Pause" : "Play";

            if (_convInvertDepthBg != null)
            {
                _convInvertDepthBg.color = inverted ? VisionOsGlassStyle.SecondaryContainerGold : VisionOsGlassStyle.SurfaceContainerHighBg;
                _convInvertDepthBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                    _glassShader, 174f, 42f, 21f, 1.3f, inverted ? 0.85f : 0.45f,
                    rimColor: inverted ? VisionOsGlassStyle.SecondaryGold : VisionOsGlassStyle.OutlineVariantColor);
            }
            if (_convInvertDepthLabel != null)
            {
                _convInvertDepthLabel.text = inverted ? "Invert Depth: ON" : "Invert Depth: OFF";
                _convInvertDepthLabel.color = inverted ? VisionOsGlassStyle.SecondaryGold : VisionOsGlassStyle.OnSurfaceText;
            }

            // Highlight active Stereo Output Mode segment
            for (int i = 0; i < _modeSegmentBtns.Count; i++)
            {
                var seg = _modeSegmentBtns[i];
                bool sel = seg.IntValue == (int)curMode;
                seg.Bg.color = sel ? VisionOsGlassStyle.PrimaryTintBg : Color.clear;
                seg.Bg.material = sel
                    ? VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                        _glassShader, seg.Width, seg.Height, 7f, 1.2f, 0.80f, rimColor: VisionOsGlassStyle.PrimaryContainerCyan)
                    : null;
                seg.Label.color = sel ? VisionOsGlassStyle.PrimaryCyan : VisionOsGlassStyle.OnSurfaceVariantText;
            }

            // Highlight active AI Depth Model segment (restrict Detailed for web content in Beach & Lounge)
            bool webFastTurboOnly = playerController != null && playerController.IsWebModelRestrictedToFastAndTurbo;
            int activePreset = depthEstimator != null ? (int)depthEstimator.ActivePreset : (int)DepthModelPreset.MiDaS160x96_Turbo;
            for (int i = 0; i < _modelSegmentBtns.Count; i++)
            {
                var seg = _modelSegmentBtns[i];
                bool isRestricted = webFastTurboOnly && seg.IntValue == (int)DepthModelPreset.MiDaS224x128_Balanced;
                if (seg.Button != null)
                    seg.Button.interactable = !isRestricted;

                bool sel = !isRestricted && seg.IntValue == activePreset;
                seg.Bg.color = sel ? VisionOsGlassStyle.SecondaryContainerGold : Color.clear;
                seg.Bg.material = sel
                    ? VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                        _glassShader, seg.Width, seg.Height, 7f, 1.2f, 0.80f, rimColor: VisionOsGlassStyle.SecondaryGold)
                    : null;
                seg.Label.color = isRestricted
                    ? new Color(0.58f, 0.65f, 0.75f, 0.34f)
                    : (sel ? VisionOsGlassStyle.SecondaryGold : VisionOsGlassStyle.OnSurfaceVariantText);
            }

            // Highlight closest Depth Intensity preset (Balanced / High / Extreme)
            float curDepth = playerController.UserDepthStrength;
            int bestIdx = 1;
            float bestDist = float.MaxValue;
            for (int i = 0; i < _depthPresetBtns.Count; i++)
            {
                float d = Mathf.Abs(curDepth - _depthPresetBtns[i].DepthStrengthValue);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestIdx = i;
                }
            }

            for (int i = 0; i < _depthPresetBtns.Count; i++)
            {
                var seg = _depthPresetBtns[i];
                bool sel = i == bestIdx;
                seg.Bg.color = sel ? VisionOsGlassStyle.PrimaryTintBg : Color.clear;
                seg.Bg.material = sel
                    ? VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                        _glassShader, seg.Width, seg.Height, 7f, 1.2f, 0.80f, rimColor: VisionOsGlassStyle.PrimaryContainerCyan)
                    : null;
                seg.Label.color = sel ? VisionOsGlassStyle.PrimaryCyan : VisionOsGlassStyle.OnSurfaceVariantText;
            }

            bool wallSnappedConv = playerController.IsScreenWallSnapped;
            if (_convCurvedSwitch != null && _convCurvedSwitch.Button != null)
                _convCurvedSwitch.Button.interactable = !wallSnappedConv;
            UpdateToggleSwitchVisual(_convCurvedSwitch, !wallSnappedConv && !playerController.IsScreenFlat);
            UpdateToggleSwitchVisual(_convAutoDepthSwitch, playerController.AutoDepthStrengthEnabled);
            UpdateToggleSwitchVisual(_convAutoConvSwitch, playerController.AutoConvergenceEnabled);

            if (_convSpecFormatLabel != null)
            {
                _convSpecFormatLabel.text = curMode switch
                {
                    StereoViewMode.VR_Native_SBS => "Native 3D SBS",
                    StereoViewMode.VR_Native_OU => "Native 3D OU",
                    StereoViewMode.VR_Flat_2D => "Flat 2D",
                    _ => "AI Stereo VR"
                };
            }
        }

        private void RefreshSettingsTabState()
        {
            bool wallSnapped = playerController != null && playerController.IsScreenWallSnapped;
            float curve = playerController != null ? playerController.ScreenCurvature : 0f;
            bool isFlat = wallSnapped || curve <= 0.01f;

            // Lock resize & curve controls while snapped to the theater wall
            if (_uiSizeSlider != null)
                _uiSizeSlider.interactable = !wallSnapped;
            if (_uiSizeVal != null && wallSnapped)
                _uiSizeVal.text = "Wall";

            if (_uiDistSlider != null)
                _uiDistSlider.interactable = !wallSnapped;
            if (_uiDistVal != null && wallSnapped)
                _uiDistVal.text = "Wall";

            if (_uiCurveSlider != null)
            {
                _uiCurveSlider.interactable = !wallSnapped;
                if (wallSnapped)
                    _uiCurveSlider.SetValueWithoutNotify(0f);
            }
            if (_uiCurveVal != null)
                _uiCurveVal.text = wallSnapped ? "Wall Flat" : (isFlat ? "Flat" : $"{Mathf.RoundToInt(Mathf.Lerp(40f, 140f, curve))}°");

            if (_uiFlatCurvedBtn != null)
                _uiFlatCurvedBtn.interactable = !wallSnapped;
            if (_uiFlatCurvedLabel != null)
                _uiFlatCurvedLabel.text = wallSnapped ? "Wall Flat" : (isFlat ? "Flat Screen" : "Curved Screen");
            if (_uiFlatCurvedBtn != null && _uiFlatCurvedBtn.targetGraphic != null)
                _uiFlatCurvedBtn.targetGraphic.color = isFlat ? VisionOsGlassStyle.SurfaceContainerHighBg : VisionOsGlassStyle.PrimaryTintBg;

            if (_uiTheaterWallBg != null)
            {
                _uiTheaterWallBg.color = wallSnapped ? VisionOsGlassStyle.SecondaryContainerGold : VisionOsGlassStyle.SurfaceContainerHighBg;
                _uiTheaterWallBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                    _glassShader, 122f, 36f, 18f, 1.25f, wallSnapped ? 0.88f : 0.45f,
                    rimColor: wallSnapped ? VisionOsGlassStyle.SecondaryGold : VisionOsGlassStyle.OutlineVariantColor);
            }
            if (_uiTheaterWallLabel != null)
            {
                _uiTheaterWallLabel.text = wallSnapped ? "Exit Wall" : "Theater Wall";
                _uiTheaterWallLabel.color = wallSnapped ? VisionOsGlassStyle.SecondaryGold : VisionOsGlassStyle.OnSurfaceText;
            }

            if (beachEnvironment == null)
                beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
            if (beachEnvironment != null)
            {
                bool isBeach = beachEnvironment.IsBeachActive;
                if (_uiEnvLabel != null)
                    _uiEnvLabel.text = isBeach ? "Beach" : "Cinema Lounge";
                if (_uiEnvBtn != null && _uiEnvBtn.targetGraphic != null)
                    _uiEnvBtn.targetGraphic.color = isBeach ? VisionOsGlassStyle.PrimaryTintBg : VisionOsGlassStyle.SurfaceContainerHighBg;

                if (_uiTimeLabel != null)
                    _uiTimeLabel.text = beachEnvironment.TimeOfDayLabel;
                if (_uiTimeBtn != null && _uiTimeBtn.targetGraphic != null)
                {
                    _uiTimeBtn.targetGraphic.color = beachEnvironment.CurrentTimeOfDay switch
                    {
                        BeachTimeOfDay.Dawn => VisionOsGlassStyle.PillDawnRoseBg,
                        BeachTimeOfDay.Sunset => VisionOsGlassStyle.ErrorContainerRed,
                        BeachTimeOfDay.Night => VisionOsGlassStyle.PillNightIndigoBg,
                        BeachTimeOfDay.LateNight => VisionOsGlassStyle.PillLateNightBg,
                        _ => VisionOsGlassStyle.SecondaryContainerGold
                    };
                }

                bool spatialEnabled = beachEnvironment.IsSpatialSoundEnabled;
                if (_uiSpatialSoundLabel != null)
                    _uiSpatialSoundLabel.text = spatialEnabled ? "Spatial Sound" : "Normal Sound";
                if (_uiSpatialSoundBtn != null && _uiSpatialSoundBtn.targetGraphic != null)
                    _uiSpatialSoundBtn.targetGraphic.color = spatialEnabled
                        ? VisionOsGlassStyle.PrimaryTintBg
                        : VisionOsGlassStyle.SurfaceContainerHighBg;

                bool loungeMusicEnabled = beachEnvironment.IsLoungeMusicEnabled;
                if (_uiLoungeMusicLabel != null)
                    _uiLoungeMusicLabel.text = loungeMusicEnabled ? "Lounge Music" : "Music Off";
                if (_uiLoungeMusicBtn != null)
                {
                    _uiLoungeMusicBtn.interactable = spatialEnabled;
                    if (_uiLoungeMusicBtn.targetGraphic != null)
                    {
                        _uiLoungeMusicBtn.targetGraphic.color = (spatialEnabled && loungeMusicEnabled && !isBeach)
                            ? VisionOsGlassStyle.SecondaryContainerGold
                            : (spatialEnabled && loungeMusicEnabled)
                                ? VisionOsGlassStyle.PrimaryTintBg
                                : VisionOsGlassStyle.SurfaceContainerHighBg;
                    }
                }

                float envVol = beachEnvironment.EnvironmentVolume;
                if (_uiEnvSoundSlider != null)
                {
                    _uiEnvSoundSlider.interactable = spatialEnabled;
                    if (Mathf.Abs(_uiEnvSoundSlider.value - envVol) > 0.005f)
                        _uiEnvSoundSlider.SetValueWithoutNotify(envVol);
                }
                if (_uiEnvSoundVal != null)
                {
                    if (!spatialEnabled)
                        _uiEnvSoundVal.text = "Off";
                    else if (envVol <= 0.005f)
                        _uiEnvSoundVal.text = "Muted";
                    else
                        _uiEnvSoundVal.text = $"{Mathf.RoundToInt(envVol * 100f)}%";
                }
            }
        }

        private void RefreshDevDebugOverlay()
        {
            if (_devDebugPanel == null || playerController == null) return;

            bool devEnabled = playerController.IsDevDebugEnabled;
            if (_devDebugPanel.activeSelf != devEnabled)
                _devDebugPanel.SetActive(devEnabled);
            if (!devEnabled || _devDebugText == null)
                return;

            string viewStr = playerController.CurrentViewMode switch
            {
                StereoViewMode.VR_Stereo => "3D Stereo",
                StereoViewMode.VR_Flat_2D => "2D Flat",
                StereoViewMode.Depth_Debug => "DEPTH LAYER",
                StereoViewMode.VR_Native_SBS => "Native SBS",
                StereoViewMode.VR_Native_OU => "Native OU",
                _ => playerController.CurrentViewMode.ToString()
            };

            string modelName = depthEstimator != null ? depthEstimator.ActivePresetDisplayName : "None";
            string backend = depthEstimator != null ? depthEstimator.ActiveBackendLabel : "--";
            float depthFps = depthEstimator != null ? depthEstimator.DepthFps : 0f;
            int modelW = depthEstimator != null ? depthEstimator.ModelInputWidth : 0;
            int modelH = depthEstimator != null ? depthEstimator.ModelInputHeight : 0;

            string webExtra = string.IsNullOrEmpty(playerController.WebTwinStatusLabel)
                ? ""
                : $"  |  {playerController.WebTwinStatusLabel}";

            _devDebugText.text =
                $"<b>DEV DEBUG</b>  |  {playerController.ActivePipelineModeLabel}  |  View: <b>{viewStr}</b>\n" +
                $"Model: {modelName}  |  Backend: {backend}\n" +
                $"FPS — VR: {playerController.MeasuredVrFps:F0}  |  Video: <b>{playerController.MeasuredVideoFps:F1}</b>  |  Depth: <b>{depthFps:F1}</b>\n" +
                $"Res — Video: {playerController.VideoResolutionLabel}  |  Model: {modelW}x{modelH}  |  Depth Out: {playerController.DepthOutputWidth}x{playerController.DepthOutputHeight}\n" +
                $"Depth — Str: {playerController.UserDepthStrength:F3} (Eff: {playerController.EffectiveDepthStrength:F3})  |  Conv: {playerController.EffectiveConvergence:F2}\n" +
                $"Cache: {playerController.CachedTotalCount}f (+{playerController.CachedFramesAhead}f ahead, {playerController.CacheHitRatePercent:F0}% hit)  |  {playerController.BufferStatusText}{webExtra}";

            if (_devModelBtnLabel != null && depthEstimator != null)
                _devModelBtnLabel.text = $"{modelW}x{modelH}";
        }

        // ==================== Stitch Component Builders ====================

        private MediaCardSlot CreateMediaCard(string name, Transform parent, Vector2 pos, float w, float h, float radius, float thumbH)
        {
            var cardGo = new GameObject(name);
            cardGo.transform.SetParent(parent, false);
            var cardRt = cardGo.AddComponent<RectTransform>();
            cardRt.anchoredPosition3D = new Vector3(pos.x, pos.y, -6f);
            cardRt.sizeDelta = new Vector2(w, h);

            var cardImg = cardGo.AddComponent<Image>();
            cardImg.color = VisionOsGlassStyle.SurfaceContainerBg;
            cardImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, w, h, Mathf.Max(radius, 18f), 1.25f, 0.68f, 0.14f, 0.010f, 0.10f,
                VisionOsGlassStyle.GlassRimSoft);

            var cardShadow = SpatialUiInteractable.AttachSoftShadow(
                cardGo.transform, new Vector2(w, h), spreadPx: 18f, zBehind: 5f, alpha: 0.28f);

            var cardBtn = cardGo.AddComponent<Button>();
            cardBtn.targetGraphic = cardImg;

            var cardCol = cardGo.AddComponent<BoxCollider>();
            cardCol.size = new Vector3(w + 6f, h + 6f, 8f);
            cardGo.AddComponent<SpatialUiInteractable>().Configure(
                zLift: -18f, scaleOnHover: 1.038f, optionalShadow: cardShadow, shadowBaseAlpha: 0.28f);

            // Top thumbnail container
            float thumbW = w - 12f;
            float thumbY = (h - thumbH) * 0.5f - 6f;
            var thumbBgGo = new GameObject("ThumbBg");
            thumbBgGo.transform.SetParent(cardGo.transform, false);
            var thumbBgRt = thumbBgGo.AddComponent<RectTransform>();
            thumbBgRt.anchoredPosition = new Vector2(0f, thumbY);
            thumbBgRt.sizeDelta = new Vector2(thumbW, thumbH);
            var thumbBgImg = thumbBgGo.AddComponent<Image>();
            thumbBgImg.color = VisionOsGlassStyle.SurfaceContainerLowestBg;
            thumbBgImg.raycastTarget = false;

            var thumbGo = new GameObject("Thumbnail");
            thumbGo.transform.SetParent(thumbBgGo.transform, false);
            var thumbRt = thumbGo.AddComponent<RectTransform>();
            thumbRt.anchorMin = Vector2.zero;
            thumbRt.anchorMax = Vector2.one;
            thumbRt.offsetMin = Vector2.zero;
            thumbRt.offsetMax = Vector2.zero;
            var thumbRaw = thumbGo.AddComponent<RawImage>();
            thumbRaw.color = Color.white;
            thumbRaw.raycastTarget = false;
            thumbRaw.enabled = false;

            // Subtle dark scrim over thumbnail
            var scrimGo = new GameObject("Scrim");
            scrimGo.transform.SetParent(thumbBgGo.transform, false);
            var scrimRt = scrimGo.AddComponent<RectTransform>();
            scrimRt.anchorMin = Vector2.zero;
            scrimRt.anchorMax = Vector2.one;
            scrimRt.offsetMin = Vector2.zero;
            scrimRt.offsetMax = Vector2.zero;
            var scrimImg = scrimGo.AddComponent<Image>();
            scrimImg.color = new Color(0.03f, 0.05f, 0.09f, 0.30f);
            scrimImg.raycastTarget = false;

            // Centered Champagne-Gold-rimmed Play Circle (matches Stitch card-interactive!)
            var playCircleGo = new GameObject("PlayCircle");
            playCircleGo.transform.SetParent(thumbBgGo.transform, false);
            var playCircleRt = playCircleGo.AddComponent<RectTransform>();
            playCircleRt.sizeDelta = new Vector2(42f, 42f);
            var playCircleImg = playCircleGo.AddComponent<Image>();
            playCircleImg.color = VisionOsGlassStyle.SurfaceContainerBg;
            playCircleImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, 42f, 42f, 21f, 1.8f, 0.90f, rimColor: VisionOsGlassStyle.SecondaryGold);
            playCircleImg.raycastTarget = false;

            CreatePlayIconImage("PlayArrow", playCircleGo.transform, 18f, VisionOsGlassStyle.PrimaryCyan);

            // Top-left format badge ("2D → 3D" / "3D SBS")
            var fmtBadgeGo = new GameObject("FormatBadge");
            fmtBadgeGo.transform.SetParent(thumbBgGo.transform, false);
            var fmtBadgeRt = fmtBadgeGo.AddComponent<RectTransform>();
            fmtBadgeRt.anchorMin = new Vector2(0f, 1f);
            fmtBadgeRt.anchorMax = new Vector2(0f, 1f);
            fmtBadgeRt.pivot = new Vector2(0f, 1f);
            fmtBadgeRt.anchoredPosition = new Vector2(8f, -8f);
            fmtBadgeRt.sizeDelta = new Vector2(78f, 22f);
            var fmtBadgeImg = fmtBadgeGo.AddComponent<Image>();
            fmtBadgeImg.color = VisionOsGlassStyle.SurfaceContainerLowestBg;
            fmtBadgeImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, 78f, 22f, 6f, 1.0f, 0.45f, rimColor: VisionOsGlassStyle.OutlineVariantColor);
            fmtBadgeImg.raycastTarget = false;

            var fmtTxt = CreateText("FmtLabel", fmtBadgeGo.transform, "2D → 3D", 10.5f,
                Vector2.zero, new Vector2(74f, 18f), TextAlignmentOptions.Center,
                VisionOsGlassStyle.PrimaryCyan);
            fmtTxt.fontStyle = FontStyles.Bold;

            // Bottom-right duration badge
            var durBadgeGo = new GameObject("DurationBadge");
            durBadgeGo.transform.SetParent(thumbBgGo.transform, false);
            var durBadgeRt = durBadgeGo.AddComponent<RectTransform>();
            durBadgeRt.anchorMin = new Vector2(1f, 0f);
            durBadgeRt.anchorMax = new Vector2(1f, 0f);
            durBadgeRt.pivot = new Vector2(1f, 0f);
            durBadgeRt.anchoredPosition = new Vector2(-8f, 8f);
            durBadgeRt.sizeDelta = new Vector2(58f, 22f);
            var durBadgeImg = durBadgeGo.AddComponent<Image>();
            durBadgeImg.color = VisionOsGlassStyle.SurfaceContainerLowestBg;
            durBadgeImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, 58f, 22f, 6f, 0.8f, 0.30f);
            durBadgeImg.raycastTarget = false;

            var durTxt = CreateText("DurLabel", durBadgeGo.transform, "", 11.5f,
                Vector2.zero, new Vector2(54f, 18f), TextAlignmentOptions.Center,
                VisionOsGlassStyle.OnSurfaceText);
            durBadgeGo.SetActive(false);

            // Footer: Title + Meta + subtle "···"
            float footerBaseY = -h * 0.5f + 30f;
            var titleTxt = CreateText("Title", cardGo.transform, "", 15f,
                new Vector2(-12f, footerBaseY + 10f), new Vector2(w - 50f, 22f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceText);
            titleTxt.overflowMode = TextOverflowModes.Ellipsis;
            titleTxt.fontStyle = FontStyles.Bold;

            var metaTxt = CreateText("Meta", cardGo.transform, "", 12.5f,
                new Vector2(-12f, footerBaseY - 11f), new Vector2(w - 50f, 20f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceVariantText);
            metaTxt.overflowMode = TextOverflowModes.Ellipsis;

            CreateText("MoreDots", cardGo.transform, "···", 16f,
                new Vector2(w * 0.5f - 22f, footerBaseY), new Vector2(28f, 24f), TextAlignmentOptions.Center,
                VisionOsGlassStyle.OnSurfaceVariantText);

            var slot = new MediaCardSlot
            {
                Root = cardGo,
                Button = cardBtn,
                Bg = cardImg,
                Thumbnail = thumbRaw,
                PlayRingOverlay = playCircleGo,
                FormatBadge = fmtBadgeGo,
                FormatBadgeBg = fmtBadgeImg,
                FormatBadgeLabel = fmtTxt,
                DurationBadge = durBadgeGo,
                DurationLabel = durTxt,
                Title = titleTxt,
                Meta = metaTxt,
                Width = w,
                Height = h,
                Radius = radius
            };

            cardBtn.onClick.AddListener(() =>
            {
                if (slot.BoundItem != null)
                {
                    playerController?.PlayLocalVideo(slot.BoundItem);
                    SetSpatialShellOpen(false);
                }
            });

            return slot;
        }

        private ToggleSwitchSlot CreateToggleSwitch(string name, Transform parent, string caption,
            Vector2 pos, float trackW, float trackH, float labelWidth, Action onClicked)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            var rootRt = root.AddComponent<RectTransform>();
            rootRt.anchoredPosition = pos;
            float totalW = labelWidth + trackW + 10f;
            rootRt.sizeDelta = new Vector2(totalW, trackH + 10f);

            TMP_Text capTxt = null;
            if (!string.IsNullOrEmpty(caption) && labelWidth > 0f)
            {
                capTxt = CreateText("Caption", root.transform, caption, 14f,
                    new Vector2(-trackW * 0.5f - 4f, 0f), new Vector2(labelWidth, 24f),
                    TextAlignmentOptions.MidlineRight, VisionOsGlassStyle.OnSurfaceText);
                capTxt.fontStyle = FontStyles.Bold;
            }

            var trackGo = new GameObject("Track");
            trackGo.transform.SetParent(root.transform, false);
            var trackRt = trackGo.AddComponent<RectTransform>();
            trackRt.anchoredPosition = labelWidth > 0f ? new Vector2(labelWidth * 0.5f + 6f, 0f) : Vector2.zero;
            trackRt.sizeDelta = new Vector2(trackW, trackH);

            var trackImg = trackGo.AddComponent<Image>();
            trackImg.color = VisionOsGlassStyle.PrimaryTintBg;
            trackImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, trackW, trackH, trackH * 0.5f, 1.35f, 0.85f,
                rimColor: VisionOsGlassStyle.PrimaryContainerCyan);

            var btn = trackGo.AddComponent<Button>();
            btn.targetGraphic = trackImg;
            if (onClicked != null)
                btn.onClick.AddListener(() => onClicked());

            var col = trackGo.AddComponent<BoxCollider>();
            col.size = new Vector3(trackW + (labelWidth > 0f ? 42f : 18f), Mathf.Max(trackH + 20f, 44f), 10f);
            trackGo.AddComponent<SpatialUiInteractable>().Configure(zLift: -10f, scaleOnHover: 1.06f);

            float thumbSize = trackH - 8f;
            var thumbGo = new GameObject("Thumb");
            thumbGo.transform.SetParent(trackGo.transform, false);
            var thumbRt = thumbGo.AddComponent<RectTransform>();
            thumbRt.sizeDelta = new Vector2(thumbSize, thumbSize);
            thumbRt.anchoredPosition = new Vector2((trackW - thumbSize) * 0.5f - 4f, 0f);
            var thumbImg = thumbGo.AddComponent<Image>();
            thumbImg.color = VisionOsGlassStyle.PrimaryCyan;
            thumbImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, thumbSize, thumbSize, thumbSize * 0.5f, 0.8f, 0.65f,
                rimColor: VisionOsGlassStyle.PrimaryCyan);
            thumbImg.raycastTarget = false;

            return new ToggleSwitchSlot
            {
                Button = btn,
                TrackBg = trackImg,
                ThumbRt = thumbRt,
                ThumbBg = thumbImg,
                CaptionLabel = capTxt,
                TrackW = trackW,
                TrackH = trackH
            };
        }

        private ToggleSwitchSlot CreateDescriptionToggleCard(string name, Transform parent, string title, string desc,
            Vector2 pos, Vector2 size, Action onClicked)
        {
            var card = CreateCardContainer(name, parent, pos, size, 12f,
                VisionOsGlassStyle.SurfaceContainerLowBg, VisionOsGlassStyle.OutlineVariantColor, 1.1f);

            var t = CreateText("Title", card.transform, title, 14f,
                new Vector2(-34f, 13f), new Vector2(size.x - 84f, 20f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceText);
            t.fontStyle = FontStyles.Bold;

            var d = CreateText("Desc", card.transform, desc, 11.5f,
                new Vector2(-34f, -11f), new Vector2(size.x - 84f, 22f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.OnSurfaceVariantText);
            d.overflowMode = TextOverflowModes.Ellipsis;

            return CreateToggleSwitch("Switch", card.transform, "", new Vector2(size.x * 0.5f - 38f, 0f),
                48f, 26f, labelWidth: 0f, onClicked: onClicked);
        }

        private void UpdateToggleSwitchVisual(ToggleSwitchSlot slot, bool isOn, bool overrideGold = false)
        {
            if (slot == null || slot.TrackBg == null || slot.ThumbRt == null) return;

            float thumbSize = slot.TrackH - 8f;
            float offset = (slot.TrackW - thumbSize) * 0.5f - 4f;
            slot.ThumbRt.anchoredPosition = new Vector2(isOn ? offset : -offset, 0f);

            if (overrideGold)
            {
                slot.TrackBg.color = VisionOsGlassStyle.SecondaryContainerGold;
                slot.TrackBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                    _glassShader, slot.TrackW, slot.TrackH, slot.TrackH * 0.5f, 1.35f, 0.90f,
                    rimColor: VisionOsGlassStyle.SecondaryGold);
                if (slot.ThumbBg != null) slot.ThumbBg.color = VisionOsGlassStyle.SecondaryGold;
                return;
            }

            slot.TrackBg.color = isOn ? VisionOsGlassStyle.PrimaryTintBg : VisionOsGlassStyle.SurfaceContainerHighestBg;
            slot.TrackBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, slot.TrackW, slot.TrackH, slot.TrackH * 0.5f, 1.35f, isOn ? 0.85f : 0.45f,
                rimColor: isOn ? VisionOsGlassStyle.PrimaryContainerCyan : VisionOsGlassStyle.OutlineVariantColor);

            if (slot.ThumbBg != null)
                slot.ThumbBg.color = isOn ? VisionOsGlassStyle.PrimaryCyan : VisionOsGlassStyle.OnSurfaceVariantText;
        }

        private GameObject CreateTransparentContainer(string name, Transform parent, Vector2 pos, Vector2 size)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            return go;
        }

        private GameObject CreateCardContainer(string name, Transform parent, Vector2 pos, Vector2 size,
            float radius, Color bgColor, Color rimColor, float borderPx)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition3D = new Vector3(pos.x, pos.y, -4f);
            rt.sizeDelta = size;
            var img = go.AddComponent<Image>();
            img.color = bgColor;
            img.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, size.x, size.y, Mathf.Max(radius, 18f), borderPx, 0.64f, 0.13f, 0.010f, 0.09f,
                rimColor: rimColor == VisionOsGlassStyle.OutlineVariantColor ? VisionOsGlassStyle.GlassRimSoft : rimColor);
            img.raycastTarget = false;
            return go;
        }

        private Button CreateCircleButton(string name, Transform parent, string glyph, float fontSize,
            Vector2 pos, float diameter, Color bgColor, Color rimColor, float borderPx,
            out Image bgImg, out TMP_Text glyphTxt, float rimIntensity = 0.64f, Color? textColor = null)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition3D = new Vector3(pos.x, pos.y, -3f);
            rt.sizeDelta = new Vector2(diameter, diameter);

            bgImg = go.AddComponent<Image>();
            bgImg.color = bgColor;
            Color resolvedRim = rimColor == VisionOsGlassStyle.OutlineVariantColor ? VisionOsGlassStyle.GlassRimSoft : rimColor;
            bgImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, diameter, diameter, diameter * 0.5f, borderPx, rimIntensity, rimColor: resolvedRim);

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = bgImg;

            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(diameter + 12f, diameter + 12f, 8f);
            go.AddComponent<SpatialUiInteractable>().Configure(zLift: -12f, scaleOnHover: 1.06f);

            glyphTxt = CreateText("Glyph", go.transform, glyph, fontSize, Vector2.zero,
                new Vector2(diameter, diameter), TextAlignmentOptions.Center,
                textColor ?? VisionOsGlassStyle.OnSurfaceText);
            return btn;
        }

        private Button CreateStyledPillButton(string name, Transform parent, string label,
            Vector2 pos, Vector2 size, float fontSize, Color bgColor, Color textColor,
            Color rimColor, float borderPx, out Image bgImg, out TMP_Text labelTxt, float rimIntensity = 0.60f)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition3D = new Vector3(pos.x, pos.y, -3f);
            rt.sizeDelta = size;

            bgImg = go.AddComponent<Image>();
            bgImg.color = bgColor;
            float radius = Mathf.Min(size.y * 0.5f, 24f);
            if (borderPx > 0.01f)
            {
                Color resolvedRim = rimColor == VisionOsGlassStyle.OutlineVariantColor ? VisionOsGlassStyle.GlassRimSoft : rimColor;
                bgImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                    _glassShader, size.x, size.y, radius, borderPx, rimIntensity, rimColor: resolvedRim);
            }

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = bgImg;

            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(size.x + 8f, Mathf.Max(size.y + 8f, 44f), 8f);
            go.AddComponent<SpatialUiInteractable>().Configure(zLift: -12f, scaleOnHover: 1.045f);

            labelTxt = CreateText("Label", go.transform, label, fontSize, Vector2.zero, size,
                TextAlignmentOptions.Center, textColor);
            return btn;
        }

        private Slider CreateConsumerSlider(string name, Transform parent, string title,
            Vector2 anchoredPos, float min, float max, float initial, out TMP_Text valueText)
        {
            var row = new GameObject(name + "_Row");
            row.transform.SetParent(parent, false);
            var rowRt = row.AddComponent<RectTransform>();
            rowRt.anchoredPosition = anchoredPos;
            rowRt.sizeDelta = new Vector2(716f, 36f);

            CreateText("Title", row.transform, title, 15.5f, new Vector2(-276f, 0f), new Vector2(154f, 30f),
                TextAlignmentOptions.MidlineLeft, VisionOsGlassStyle.OnSurfaceVariantText);

            var sliderGo = new GameObject(name);
            sliderGo.transform.SetParent(row.transform, false);
            var sliderRt = sliderGo.AddComponent<RectTransform>();
            sliderRt.anchoredPosition = new Vector2(22f, 0f);
            sliderRt.sizeDelta = new Vector2(440f, 32f);

            var col = sliderGo.AddComponent<BoxCollider>();
            col.size = new Vector3(452f, 42f, 10f);

            var bgGo = new GameObject("Background");
            bgGo.transform.SetParent(sliderGo.transform, false);
            var bgRt = bgGo.AddComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0f, 0.34f);
            bgRt.anchorMax = new Vector2(1f, 0.66f);
            bgRt.sizeDelta = Vector2.zero;
            var bgImg = bgGo.AddComponent<Image>();
            bgImg.color = VisionOsGlassStyle.SurfaceContainerHighBg;
            bgImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, 440f, 12f, 6f, 0.9f, 0.35f);

            var fillArea = new GameObject("Fill Area");
            fillArea.transform.SetParent(sliderGo.transform, false);
            var fillAreaRt = fillArea.AddComponent<RectTransform>();
            fillAreaRt.anchorMin = new Vector2(0f, 0.34f);
            fillAreaRt.anchorMax = new Vector2(1f, 0.66f);
            fillAreaRt.sizeDelta = Vector2.zero;

            var fill = new GameObject("Fill");
            fill.transform.SetParent(fillArea.transform, false);
            var fillRt = fill.AddComponent<RectTransform>();
            fillRt.sizeDelta = Vector2.zero;
            var fillImg = fill.AddComponent<Image>();
            fillImg.color = VisionOsGlassStyle.PrimaryContainerCyan;
            fillImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, 440f, 12f, 6f, 0.6f, 0.45f);

            var handleArea = new GameObject("Handle Slide Area");
            handleArea.transform.SetParent(sliderGo.transform, false);
            var handleAreaRt = handleArea.AddComponent<RectTransform>();
            handleAreaRt.anchorMin = new Vector2(0f, 0.5f);
            handleAreaRt.anchorMax = new Vector2(1f, 0.5f);
            handleAreaRt.anchoredPosition = Vector2.zero;
            handleAreaRt.sizeDelta = new Vector2(-24f, 24f);

            var handle = new GameObject("Handle");
            handle.transform.SetParent(handleArea.transform, false);
            var handleRt = handle.AddComponent<RectTransform>();
            handleRt.sizeDelta = new Vector2(24f, 0f);
            var handleImg = handle.AddComponent<Image>();
            handleImg.color = VisionOsGlassStyle.PrimaryCyan;
            handleImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                _glassShader, 24f, 24f, 12f, 1.2f, 0.75f, rimColor: VisionOsGlassStyle.PrimaryCyan);

            var slider = sliderGo.AddComponent<Slider>();
            slider.fillRect = fillRt;
            slider.handleRect = handleRt;
            slider.targetGraphic = handleImg;
            slider.minValue = min;
            slider.maxValue = max;
            slider.value = initial;

            valueText = CreateText("Value", row.transform, "", 15.5f, new Vector2(304f, 0f), new Vector2(96f, 30f),
                TextAlignmentOptions.MidlineRight, VisionOsGlassStyle.OnSurfaceText);
            valueText.fontStyle = FontStyles.Bold;

            return slider;
        }

        private Image CreatePlayIconImage(string name, Transform parent, float sizePx, Color color)
        {
            return CreateSpatialIconImage(name, parent, SpatialIcon.Play, sizePx, color, Vector2.zero);
        }

        private Image CreateSpatialIconImage(string name, Transform parent, SpatialIcon icon, float sizePx, Color color, Vector2 anchoredPos = default)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = new Vector2(sizePx, sizePx);
            var img = go.AddComponent<Image>();
            img.sprite = VisionOsGlassStyle.GetIconSprite(icon);
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        private TMP_FontAsset ResolveSdfFont()
        {
            var font = Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");
            if (font == null && TMP_Settings.instance != null)
                font = TMP_Settings.defaultFontAsset;
            return font;
        }

        private TMP_Text CreateText(string name, Transform parent, string text, float fontSize,
            Vector2 anchoredPos, Vector2 size, TextAlignmentOptions align, Color color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;
            var uiText = go.AddComponent<TextMeshProUGUI>();
            if (_sdfFont != null)
                uiText.font = _sdfFont;
            uiText.text = text;
            uiText.fontSize = fontSize;
            uiText.alignment = align;
            uiText.color = color;
            uiText.textWrappingMode = TextWrappingModes.NoWrap;
            uiText.overflowMode = TextOverflowModes.Overflow;
            uiText.extraPadding = true;
            uiText.raycastTarget = false;
            VisionOsGlassStyle.ApplyCrispTypography(uiText);
            return uiText;
        }

        private static string FormatTimeSeconds(double seconds)
        {
            if (seconds < 0.0 || double.IsNaN(seconds) || double.IsInfinity(seconds))
                seconds = 0.0;
            int total = (int)Math.Floor(seconds);
            int hours = total / 3600;
            int mins = (total % 3600) / 60;
            int secs = total % 60;
            return hours > 0 ? $"{hours}:{mins:D2}:{secs:D2}" : $"{mins}:{secs:D2}";
        }
    }
}
