using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;

namespace Quest2DTo3D
{
    /// <summary>
    /// Clean, minimal visionOS-inspired Consumer Cinema Dock, Local Media Picker,
    /// and collapsible Display & Environment Drawer.
    /// Hides all technical/developer telemetry (FPS, Depth Hz, MiDaS model names,
    /// auto-convergence/smoothing internals, debug modes) while keeping them running
    /// automatically under the hood.
    /// </summary>
    public class CinemaHudController : MonoBehaviour
    {
        [SerializeField] private Quest2DTo3DPlayerController playerController;
        [SerializeField] private DepthEstimator depthEstimator;
        [SerializeField] private BeachEnvironmentController beachEnvironment;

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

        // Dock proximity & layout constants (ergonomic close arm's-reach distance near user)
        private const float DockDefaultDistance = 1.05f;
        private const float DockVerticalOffset = -0.28f;
        private const float DockPitchTiltDegrees = 14f;
        private const float DockCanvasScale = 0.00095f;
        private const float DockCompactHeight = 134f;
        private const float DockExpandedHeight = 182f;

        private MovableHudPanel _movablePanel;
        private bool _userMovedHud;
        private bool _hasAlignedToTrackedHead;
        private float _startupElapsed;
        private Vector3 _initialHeadLocalPos;
        private Quaternion _initialHeadLocalRot = Quaternion.identity;

        // Redesigned Dock UI
        private Shader _glassShader;
        private TMP_FontAsset _sdfFont;
        private RectTransform _dockRt;
        private Image _dockBg;
        private BoxCollider _dockCollider;
        private RectTransform _pillRowRt;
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
        private Button _mediaPickerBtn;
        private TMP_Text _mediaPickerBtnLabel;
        private Button _playPauseBtn;
        private TMP_Text _playPauseBtnLabel;
        private Button _stopBtn;
        private Button _browserBtn;
        private TMP_Text _browserBtnLabel;
        private Button _toggle3DBtn;
        private TMP_Text _toggle3DBtnLabel;
        private Button _displayDrawerBtn;
        private TMP_Text _displayDrawerBtnLabel;

        // Collapsible Drawers (mutually exclusive, floating cleanly above the dock)
        private GameObject _mediaPickerPanel;
        private GameObject _displayDrawerPanel;

        // Media Picker Controls (3x2 Grid View with Thumbnails)
        private const int GridColumns = 3;
        private const int GridRows = 2;
        private const int ItemsPerPage = GridColumns * GridRows;
        private MediaThumbnailLoader _thumbnailLoader;
        private TMP_Text _mediaCountLabel;
        private TMP_Text _mediaPageLabel;
        private TMP_Text _mediaEmptyLabel;
        private Button _prevPageBtn;
        private Button _nextPageBtn;
        private readonly List<MediaRowSlot> _mediaRows = new List<MediaRowSlot>();
        private readonly List<FilterChipSlot> _filterChips = new List<FilterChipSlot>();
        private readonly List<LocalMediaItem> _filteredMedia = new List<LocalMediaItem>();
        private string _activeFolderFilter = "All";
        private int _currentPage = 0;

        // Display & Environment Drawer Controls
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
        private Button _uiAutoDepthBtn;
        private TMP_Text _uiAutoDepthLabel;
        private Button _uiAutoConvBtn;
        private TMP_Text _uiAutoConvLabel;
        private Button _uiFlatCurvedBtn;
        private TMP_Text _uiFlatCurvedLabel;
        private Button _uiEnvBtn;
        private TMP_Text _uiEnvLabel;
        private Button _uiTimeBtn;
        private TMP_Text _uiTimeLabel;

        // Development Debug Telemetry Panel (auto-hidden when Quest2DTo3DPlayerController.IsDevDebugEnabled == false)
        private GameObject _devDebugPanel;
        private TMP_Text _devDebugText;
        private Button _devModelBtn;
        private TMP_Text _devModelBtnLabel;

        private float _uiRefreshTimer;

        public event Action<bool> OnDrawerOpenChanged;
        public bool IsAnyDrawerOpen =>
            (_mediaPickerPanel != null && _mediaPickerPanel.activeSelf) ||
            (_displayDrawerPanel != null && _displayDrawerPanel.activeSelf);

        private class MediaRowSlot
        {
            public GameObject Root;
            public Button Button;
            public Image Bg;
            public RawImage Thumbnail;
            public GameObject PlaceholderIcon;
            public GameObject DurationBadge;
            public TMP_Text DurationLabel;
            public TMP_Text Title;
            public TMP_Text Meta;
            public LocalMediaItem BoundItem;
        }

        private class FilterChipSlot
        {
            public GameObject Root;
            public Button Button;
            public Image Bg;
            public TMP_Text Label;
            public string FolderName;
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

            BuildConsumerCinemaDock();

            _movablePanel = GetComponent<MovableHudPanel>();
            if (_movablePanel == null)
                _movablePanel = gameObject.AddComponent<MovableHudPanel>();
        }

        private void OnEnable()
        {
            if (playerController != null)
            {
                playerController.OnRecenterRequested += HandleRecenter;
                playerController.OnScreenScaleChanged += HandleScreenScaleChanged;
                playerController.OnMediaLibraryUpdated += HandleMediaLibraryUpdated;
                playerController.OnPlaybackStateChanged += HandlePlaybackStateChanged;
                playerController.OnBrowserModeChanged += HandleBrowserModeChanged;
            }
            if (beachEnvironment == null)
                beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
            if (beachEnvironment != null)
                beachEnvironment.OnSunAnglesChanged += HandleSunAnglesChanged;
        }

        private void OnDisable()
        {
            if (playerController != null)
            {
                playerController.OnRecenterRequested -= HandleRecenter;
                playerController.OnScreenScaleChanged -= HandleScreenScaleChanged;
                playerController.OnMediaLibraryUpdated -= HandleMediaLibraryUpdated;
                playerController.OnPlaybackStateChanged -= HandlePlaybackStateChanged;
                playerController.OnBrowserModeChanged -= HandleBrowserModeChanged;
            }
            if (beachEnvironment != null)
                beachEnvironment.OnSunAnglesChanged -= HandleSunAnglesChanged;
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

            SyncDisplaySlidersFromController();
            RebuildFilteredMedia();
            RefreshDockState();

            // Open the clean Media Picker by default when launching on the black screen
            if (playerController == null || playerController.IsIdleBlackScreen)
                SetMediaPickerOpen(true);
        }

        private void Update()
        {
            if (_movablePanel != null && _movablePanel.IsBeingMoved)
                _userMovedHud = true;

            // On Quest OpenXR, 6DoF head tracking often locks in a few frames after Awake/Start.
            // Snap the dock once to the user's real tracked head pose during startup so it always opens close by!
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

            _seekerRefreshTimer += Time.unscaledDeltaTime;
            if (_seekerRefreshTimer >= 0.10f)
            {
                _seekerRefreshTimer = 0f;
                RefreshSeekerProgress();
            }

            _uiRefreshTimer += Time.unscaledDeltaTime;
            if (_uiRefreshTimer >= 0.35f)
            {
                _uiRefreshTimer = 0f;
                RefreshDockState();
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
            flatFwd.Normalize();

            Quaternion yawRot = Quaternion.LookRotation(flatFwd, Vector3.up);
            transform.position = head.position + flatFwd * DockDefaultDistance + Vector3.up * DockVerticalOffset;
            transform.rotation = yawRot * Quaternion.Euler(DockPitchTiltDegrees, 0f, 0f);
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
            RefreshDockState();
        }

        private void HandlePlaybackStateChanged()
        {
            RefreshDockState();
            if (_mediaPickerPanel != null && _mediaPickerPanel.activeSelf)
                RenderMediaPickerPage();
        }

        private void HandleBrowserModeChanged(bool browserActive)
        {
            if (browserActive)
            {
                SetMediaPickerOpen(false);
                SetDisplayDrawerOpen(false);
            }
            RefreshDockState();
        }

        // ==================== UI Construction ====================

        private void BuildConsumerCinemaDock()
        {
            // Remove legacy cluttered developer-dashboard children (preserve MovableHudPanel grab bar and attached browser bar)
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                Transform child = transform.GetChild(i);
                if (child.name == "HudGrabBar" || child.name == "BrowserToolbar_Attached")
                    continue;
                Destroy(child.gameObject);
            }

            // Configure sleek compact World-Space Cinema Dock Canvas right in front of the user's head
            transform.localScale = Vector3.one * DockCanvasScale;
            Camera headCam = Camera.main;
            if (headCam != null)
            {
                HandleRecenter(headCam.transform);
            }
            else
            {
                transform.rotation = Quaternion.Euler(DockPitchTiltDegrees, 0f, 0f);
            }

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

            _dockRt = GetComponent<RectTransform>();
            if (_dockRt != null)
                _dockRt.sizeDelta = new Vector2(900f, DockCompactHeight);

            _dockBg = GetComponent<Image>();
            if (_dockBg == null)
                _dockBg = gameObject.AddComponent<Image>();
            _dockBg.color = VisionOsGlassStyle.PanelGlassBg;
            _dockBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, 900f, DockCompactHeight, 34f, 1.4f, 0.58f, 0.10f, 0.008f, 0.08f);

            // Ensure Dock background collider sits slightly behind interactive buttons/sliders
            _dockCollider = GetComponent<BoxCollider>();
            if (_dockCollider != null)
            {
                _dockCollider.center = new Vector3(0f, 0f, 6f);
                _dockCollider.size = new Vector3(900f, DockCompactHeight, 2f);
            }

            // Subtle clean title capsule at top of dock
            _nowPlayingTitle = CreateText("NowPlayingTitle", transform,
                "Select a video or open Browser", 21f,
                new Vector2(0f, 38f), new Vector2(840f, 34f), TextAlignmentOptions.Center,
                VisionOsGlassStyle.SecondaryTextColor);
            _nowPlayingTitle.overflowMode = TextOverflowModes.Ellipsis;

            // Local Media Timeline Seeker Row (visible when playing local video)
            BuildLocalMediaSeekerRow();

            // Main Action Pill Row (6 large, clean, hand-tracking-friendly glass pills)
            var pillRowGo = new GameObject("DockActionRow");
            pillRowGo.transform.SetParent(transform, false);
            _pillRowRt = pillRowGo.AddComponent<RectTransform>();
            _pillRowRt.anchoredPosition = new Vector2(0f, -18f);
            _pillRowRt.sizeDelta = new Vector2(860f, 60f);

            float pillH = 54f;

            _mediaPickerBtn = CreatePillButton("MediaBtn", _pillRowRt, "Media",
                new Vector2(-355f, 0f), new Vector2(138f, pillH), 20f, VisionOsGlassStyle.PillActiveBlueBg, out _mediaPickerBtnLabel);
            _mediaPickerBtn.onClick.AddListener(ToggleMediaPicker);

            _playPauseBtn = CreatePillButton("PlayPauseBtn", _pillRowRt, "Play",
                new Vector2(-207f, 0f), new Vector2(138f, pillH), 20f, VisionOsGlassStyle.PillNeutralBg, out _playPauseBtnLabel);
            _playPauseBtn.onClick.AddListener(OnPlayPauseClicked);

            _stopBtn = CreatePillButton("StopBtn", _pillRowRt, "Stop",
                new Vector2(-77f, 0f), new Vector2(102f, pillH), 20f, VisionOsGlassStyle.PillInactiveDarkBg, out _);
            _stopBtn.onClick.AddListener(OnStopClicked);

            _browserBtn = CreatePillButton("BrowserBtn", _pillRowRt, "Browser",
                new Vector2(53f, 0f), new Vector2(138f, pillH), 20f, VisionOsGlassStyle.PillNeutralBg, out _browserBtnLabel);
            _browserBtn.onClick.AddListener(OnBrowserClicked);

            _toggle3DBtn = CreatePillButton("Toggle3DBtn", _pillRowRt, "3D On",
                new Vector2(201f, 0f), new Vector2(138f, pillH), 20f, VisionOsGlassStyle.PillActiveTealBg, out _toggle3DBtnLabel);
            _toggle3DBtn.onClick.AddListener(OnToggle3DClicked);

            _displayDrawerBtn = CreatePillButton("DisplayBtn", _pillRowRt, "Display",
                new Vector2(349f, 0f), new Vector2(138f, pillH), 20f, VisionOsGlassStyle.PillNeutralBg, out _displayDrawerBtnLabel);
            _displayDrawerBtn.onClick.AddListener(ToggleDisplayDrawer);

            BuildMediaPickerDrawer();
            BuildDisplayDrawer();
            BuildDevDebugPanel();
            ApplyDockExpandedLayout(false, force: true);
        }

        private void BuildDevDebugPanel()
        {
            _devDebugPanel = new GameObject("DevDebugTelemetryPanel");
            _devDebugPanel.transform.SetParent(transform, false);
            var rt = _devDebugPanel.AddComponent<RectTransform>();
            rt.anchoredPosition = new Vector2(0f, -158f);
            rt.sizeDelta = new Vector2(880f, 156f);

            var bg = _devDebugPanel.AddComponent<Image>();
            bg.color = new Color(0.04f, 0.06f, 0.10f, 0.88f);
            bg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, 880f, 156f, 20f, 1.4f);
            bg.raycastTarget = false;

            _devDebugText = CreateText("DevDebugText", _devDebugPanel.transform, "DEV DEBUG — Initializing...", 15.5f,
                new Vector2(-78f, 0f), new Vector2(692f, 140f), TextAlignmentOptions.MidlineLeft,
                new Color(0.86f, 0.96f, 1.0f, 0.98f));
            _devDebugText.textWrappingMode = TextWrappingModes.Normal;
            _devDebugText.raycastTarget = false;

            _devModelBtn = CreatePillButton("DevModelCycleBtn", _devDebugPanel.transform, "Model",
                new Vector2(354f, 0f), new Vector2(144f, 54f), 17f, VisionOsGlassStyle.PillNeutralBg, out _devModelBtnLabel);
            _devModelBtn.onClick.AddListener(OnDevCycleModelClicked);

            bool showDev = playerController != null && playerController.IsDevDebugEnabled;
            _devDebugPanel.SetActive(showDev);
        }

        private void OnDevCycleModelClicked()
        {
            if (playerController == null || depthEstimator == null) return;
            int next = ((int)depthEstimator.ActivePreset + 1) % 3;
            playerController.SetModelPreset(next);
            RefreshDockState();
        }

        private void BuildLocalMediaSeekerRow()
        {
            _seekerRow = new GameObject("LocalMediaSeekerRow");
            _seekerRow.transform.SetParent(transform, false);
            var rowRt = _seekerRow.AddComponent<RectTransform>();
            rowRt.anchoredPosition = new Vector2(0f, 20f);
            rowRt.sizeDelta = new Vector2(840f, 34f);

            _seekerElapsedLabel = CreateText("SeekerElapsed", _seekerRow.transform, "0:00", 17f,
                new Vector2(-378f, 0f), new Vector2(84f, 30f), TextAlignmentOptions.MidlineRight,
                VisionOsGlassStyle.SecondaryTextColor);

            var sliderGo = new GameObject("LocalMediaSeekerSlider");
            sliderGo.transform.SetParent(_seekerRow.transform, false);
            var sliderRt = sliderGo.AddComponent<RectTransform>();
            sliderRt.anchoredPosition = Vector2.zero;
            sliderRt.sizeDelta = new Vector2(656f, 34f);

            var col = sliderGo.AddComponent<BoxCollider>();
            col.size = new Vector3(656f, 40f, 8f);

            var bgGo = new GameObject("Background");
            bgGo.transform.SetParent(sliderGo.transform, false);
            var bgRt = bgGo.AddComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0f, 0.34f);
            bgRt.anchorMax = new Vector2(1f, 0.66f);
            bgRt.sizeDelta = Vector2.zero;
            var bgImg = bgGo.AddComponent<Image>();
            bgImg.color = VisionOsGlassStyle.SliderTrackBg;
            bgImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, 656f, 12f, 6f, 1.0f);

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
            fillImg.color = VisionOsGlassStyle.SliderFillBg;
            fillImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, 656f, 12f, 6f, 0.8f);

            var handleArea = new GameObject("Handle Slide Area");
            handleArea.transform.SetParent(sliderGo.transform, false);
            var handleAreaRt = handleArea.AddComponent<RectTransform>();
            handleAreaRt.anchorMin = Vector2.zero;
            handleAreaRt.anchorMax = Vector2.one;
            handleAreaRt.sizeDelta = Vector2.zero;

            var handle = new GameObject("Handle");
            handle.transform.SetParent(handleArea.transform, false);
            var handleRt = handle.AddComponent<RectTransform>();
            handleRt.sizeDelta = new Vector2(24f, 24f);
            var handleImg = handle.AddComponent<Image>();
            handleImg.color = VisionOsGlassStyle.SliderKnobBg;
            handleImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, 24f, 24f, 12f, 1.2f);

            _seekerSlider = sliderGo.AddComponent<Slider>();
            _seekerSlider.fillRect = fillRt;
            _seekerSlider.handleRect = handleRt;
            _seekerSlider.targetGraphic = handleImg;
            _seekerSlider.minValue = 0f;
            _seekerSlider.maxValue = 1f;
            _seekerSlider.value = 0f;
            _seekerSlider.onValueChanged.AddListener(OnSeekerSliderChanged);

            _seekerDurationLabel = CreateText("SeekerDuration", _seekerRow.transform, "0:00", 17f,
                new Vector2(378f, 0f), new Vector2(84f, 30f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.SecondaryTextColor);

            _seekerRow.SetActive(false);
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

        private void ApplyDockExpandedLayout(bool expanded, bool force = false)
        {
            if (!force && _isDockExpanded == expanded)
                return;

            _isDockExpanded = expanded;
            float dockH = expanded ? DockExpandedHeight : DockCompactHeight;

            if (_dockRt != null)
                _dockRt.sizeDelta = new Vector2(900f, dockH);

            if (_dockBg != null)
                _dockBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, 900f, dockH, 34f, 1.4f, 0.58f, 0.10f, 0.008f, 0.08f);

            if (_dockCollider == null)
                _dockCollider = GetComponent<BoxCollider>();
            if (_dockCollider != null)
            {
                _dockCollider.center = new Vector3(0f, 0f, 6f);
                _dockCollider.size = new Vector3(900f, dockH, 2f);
            }

            if (_nowPlayingTitle != null)
                _nowPlayingTitle.rectTransform.anchoredPosition = new Vector2(0f, expanded ? 62f : 38f);

            if (_seekerRow != null)
                _seekerRow.SetActive(expanded);

            if (_pillRowRt != null)
                _pillRowRt.anchoredPosition = new Vector2(0f, expanded ? -42f : -18f);

            float halfDock = dockH * 0.5f;
            if (_mediaPickerPanel != null)
            {
                var rt = _mediaPickerPanel.GetComponent<RectTransform>();
                if (rt != null)
                    rt.anchoredPosition = new Vector2(0f, halfDock + 17f + rt.sizeDelta.y * 0.5f);
            }
            if (_displayDrawerPanel != null)
            {
                var rt = _displayDrawerPanel.GetComponent<RectTransform>();
                if (rt != null)
                    rt.anchoredPosition = new Vector2(0f, halfDock + 17f + rt.sizeDelta.y * 0.5f);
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

            // Avoid overwriting slider knob while user is scrubbing or waiting for ExoPlayer seek settle
            if (Time.unscaledTime - _lastSeekerUserInputTime < 0.45f)
                return;

            double pos = playerController.LocalMediaPositionSeconds;
            float norm = duration > 0.1 ? Mathf.Clamp01((float)(pos / duration)) : 0f;
            if (_seekerSlider != null)
                _seekerSlider.SetValueWithoutNotify(norm);
            if (_seekerElapsedLabel != null)
                _seekerElapsedLabel.text = FormatTimeSeconds(pos);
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

        private void BuildMediaPickerDrawer()
        {
            if (_thumbnailLoader == null)
            {
                _thumbnailLoader = GetComponent<MediaThumbnailLoader>();
                if (_thumbnailLoader == null)
                    _thumbnailLoader = gameObject.AddComponent<MediaThumbnailLoader>();
            }

            const float panelW = 920f;
            const float panelH = 516f;

            _mediaPickerPanel = new GameObject("MediaPicker_Drawer");
            _mediaPickerPanel.transform.SetParent(transform, false);
            var rt = _mediaPickerPanel.AddComponent<RectTransform>();
            rt.anchoredPosition = new Vector2(0f, 342f);
            rt.sizeDelta = new Vector2(panelW, panelH);

            var bg = _mediaPickerPanel.AddComponent<Image>();
            bg.color = VisionOsGlassStyle.PanelGlassBg;
            bg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, panelW, panelH, 32f, 1.4f, 0.58f, 0.10f, 0.008f, 0.08f);

            var bgCol = _mediaPickerPanel.AddComponent<BoxCollider>();
            bgCol.center = new Vector3(0f, 0f, 2f);
            bgCol.size = new Vector3(panelW, panelH, 4f);

            // Header
            CreateText("MediaHeader", _mediaPickerPanel.transform, "Local Videos", 24f,
                new Vector2(-288f, 222f), new Vector2(280f, 38f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.PrimaryTextColor);

            _mediaCountLabel = CreateText("MediaCount", _mediaPickerPanel.transform, "0 videos", 18f,
                new Vector2(-46f, 222f), new Vector2(240f, 32f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.SecondaryTextColor);

            var refreshBtn = CreatePillButton("RefreshMediaBtn", _mediaPickerPanel.transform, "Refresh",
                new Vector2(302f, 222f), new Vector2(118f, 40f), 18f, VisionOsGlassStyle.PillNeutralBg, out _);
            refreshBtn.onClick.AddListener(() => playerController?.RefreshLocalVideos());

            var closeBtn = CreatePillButton("CloseMediaBtn", _mediaPickerPanel.transform, "X",
                new Vector2(404f, 222f), new Vector2(56f, 40f), 19f, VisionOsGlassStyle.PillInactiveDarkBg, out _);
            closeBtn.onClick.AddListener(() => SetMediaPickerOpen(false));

            // Folder filter chips row (5 reusable slots)
            _filterChips.Clear();
            for (int i = 0; i < 5; i++)
            {
                float x = -344f + i * 172f;
                var chipBtn = CreatePillButton($"FilterChip_{i}", _mediaPickerPanel.transform, "All",
                    new Vector2(x, 168f), new Vector2(158f, 36f), 17f, VisionOsGlassStyle.PillInactiveDarkBg, out var chipLbl);
                var slot = new FilterChipSlot
                {
                    Root = chipBtn.gameObject,
                    Button = chipBtn,
                    Bg = chipBtn.GetComponent<Image>(),
                    Label = chipLbl,
                    FolderName = "All"
                };
                chipBtn.onClick.AddListener(() =>
                {
                    _activeFolderFilter = slot.FolderName;
                    _currentPage = 0;
                    RebuildFilteredMedia();
                });
                _filterChips.Add(slot);
            }

            // 3x2 Thumbnail Grid Cards
            _mediaRows.Clear();
            const float cardW = 274f;
            const float cardH = 164f;
            const float gapX = 18f;
            const float gapY = 16f;
            const float thumbW = 258f;
            const float thumbH = 104f;
            float gridStartX = -(cardW + gapX);
            float gridStartY = 56f;

            for (int i = 0; i < ItemsPerPage; i++)
            {
                int col = i % GridColumns;
                int row = i / GridColumns;
                float cx = gridStartX + col * (cardW + gapX);
                float cy = gridStartY - row * (cardH + gapY);

                var cardGo = new GameObject($"MediaCard_{i}");
                cardGo.transform.SetParent(_mediaPickerPanel.transform, false);
                var cardRt = cardGo.AddComponent<RectTransform>();
                cardRt.anchoredPosition = new Vector2(cx, cy);
                cardRt.sizeDelta = new Vector2(cardW, cardH);

                var cardImg = cardGo.AddComponent<Image>();
                cardImg.color = VisionOsGlassStyle.PillNeutralBg;
                cardImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, cardW, cardH, 20f, 1.25f);

                var cardBtn = cardGo.AddComponent<Button>();
                cardBtn.targetGraphic = cardImg;

                var cardCol = cardGo.AddComponent<BoxCollider>();
                cardCol.size = new Vector3(cardW, cardH, 6f);

                // Thumbnail container background (dark cinematic slate while thumbnail loads)
                var thumbBgGo = new GameObject("ThumbBg");
                thumbBgGo.transform.SetParent(cardGo.transform, false);
                var thumbBgRt = thumbBgGo.AddComponent<RectTransform>();
                thumbBgRt.anchoredPosition = new Vector2(0f, 22f);
                thumbBgRt.sizeDelta = new Vector2(thumbW, thumbH);
                var thumbBgImg = thumbBgGo.AddComponent<Image>();
                thumbBgImg.color = new Color(0.06f, 0.09f, 0.14f, 0.96f);
                thumbBgImg.raycastTarget = false;

                // Actual Video Thumbnail RawImage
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

                // Subtle centered Play placeholder icon while thumbnail loads or if unavailable
                var placeholderTxt = CreateText("PlaceholderIcon", thumbBgGo.transform, "▶", 28f,
                    Vector2.zero, new Vector2(60f, 44f), TextAlignmentOptions.Center,
                    new Color(0.82f, 0.90f, 1.0f, 0.45f));

                // Bottom-right duration badge overlay on thumbnail
                var durBadgeGo = new GameObject("DurationBadge");
                durBadgeGo.transform.SetParent(thumbBgGo.transform, false);
                var durBadgeRt = durBadgeGo.AddComponent<RectTransform>();
                durBadgeRt.anchorMin = new Vector2(1f, 0f);
                durBadgeRt.anchorMax = new Vector2(1f, 0f);
                durBadgeRt.pivot = new Vector2(1f, 0f);
                durBadgeRt.anchoredPosition = new Vector2(-6f, 6f);
                durBadgeRt.sizeDelta = new Vector2(64f, 22f);
                var durBadgeImg = durBadgeGo.AddComponent<Image>();
                durBadgeImg.color = new Color(0.02f, 0.04f, 0.08f, 0.80f);
                durBadgeImg.raycastTarget = false;

                var durTxt = CreateText("DurLabel", durBadgeGo.transform, "", 13f,
                    Vector2.zero, new Vector2(60f, 20f), TextAlignmentOptions.Center,
                    Color.white);
                durBadgeGo.SetActive(false);

                // Title & Folder/Size subtitle beneath thumbnail
                var titleTxt = CreateText("Title", cardGo.transform, "", 16.5f,
                    new Vector2(0f, -45f), new Vector2(thumbW - 4f, 26f), TextAlignmentOptions.MidlineLeft,
                    VisionOsGlassStyle.PrimaryTextColor);
                titleTxt.overflowMode = TextOverflowModes.Ellipsis;
                titleTxt.fontStyle = FontStyles.Bold;

                var metaTxt = CreateText("Meta", cardGo.transform, "", 13.5f,
                    new Vector2(0f, -66f), new Vector2(thumbW - 4f, 22f), TextAlignmentOptions.MidlineLeft,
                    VisionOsGlassStyle.SecondaryTextColor);
                metaTxt.overflowMode = TextOverflowModes.Ellipsis;

                var slot = new MediaRowSlot
                {
                    Root = cardGo,
                    Button = cardBtn,
                    Bg = cardImg,
                    Thumbnail = thumbRaw,
                    PlaceholderIcon = placeholderTxt.gameObject,
                    DurationBadge = durBadgeGo,
                    DurationLabel = durTxt,
                    Title = titleTxt,
                    Meta = metaTxt
                };

                cardBtn.onClick.AddListener(() =>
                {
                    if (slot.BoundItem != null)
                    {
                        playerController?.PlayLocalVideo(slot.BoundItem);
                        SetMediaPickerOpen(false);
                    }
                });

                _mediaRows.Add(slot);
            }

            // Empty state helper
            _mediaEmptyLabel = CreateText("EmptyMediaHint", _mediaPickerPanel.transform,
                "No local videos found.\nCopy videos to your Quest Movies or Downloads folder, then tap Refresh.", 20f,
                new Vector2(0f, -20f), new Vector2(760f, 96f), TextAlignmentOptions.Center,
                VisionOsGlassStyle.SecondaryTextColor);
            _mediaEmptyLabel.textWrappingMode = TextWrappingModes.Normal;
            _mediaEmptyLabel.gameObject.SetActive(false);

            // Pagination footer
            _prevPageBtn = CreatePillButton("PrevPageBtn", _mediaPickerPanel.transform, "< Prev",
                new Vector2(-260f, -226f), new Vector2(124f, 40f), 18f, VisionOsGlassStyle.PillNeutralBg, out _);
            _prevPageBtn.onClick.AddListener(() =>
            {
                if (_currentPage > 0)
                {
                    _currentPage--;
                    RenderMediaPickerPage();
                }
            });

            _mediaPageLabel = CreateText("PageLabel", _mediaPickerPanel.transform, "Page 1 / 1", 18f,
                new Vector2(0f, -226f), new Vector2(220f, 34f), TextAlignmentOptions.Center,
                VisionOsGlassStyle.SecondaryTextColor);

            _nextPageBtn = CreatePillButton("NextPageBtn", _mediaPickerPanel.transform, "Next >",
                new Vector2(260f, -226f), new Vector2(124f, 40f), 18f, VisionOsGlassStyle.PillNeutralBg, out _);
            _nextPageBtn.onClick.AddListener(() =>
            {
                int totalPages = Mathf.Max(1, Mathf.CeilToInt(_filteredMedia.Count / (float)ItemsPerPage));
                if (_currentPage < totalPages - 1)
                {
                    _currentPage++;
                    RenderMediaPickerPage();
                }
            });

            _mediaPickerPanel.SetActive(false);
        }

        private void BuildDisplayDrawer()
        {
            _displayDrawerPanel = new GameObject("DisplaySettings_Drawer");
            _displayDrawerPanel.transform.SetParent(transform, false);
            var rt = _displayDrawerPanel.AddComponent<RectTransform>();
            rt.anchoredPosition = new Vector2(0f, 292f);
            rt.sizeDelta = new Vector2(900f, 422f);

            var bg = _displayDrawerPanel.AddComponent<Image>();
            bg.color = VisionOsGlassStyle.PanelGlassBg;
            bg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, 900f, 422f, 30f, 1.4f, 0.58f, 0.10f, 0.008f, 0.08f);

            var bgCol = _displayDrawerPanel.AddComponent<BoxCollider>();
            bgCol.center = new Vector3(0f, 0f, 2f);
            bgCol.size = new Vector3(900f, 422f, 4f);

            // Header
            CreateText("DisplayHeader", _displayDrawerPanel.transform, "Screen & Environment", 22f,
                new Vector2(-240f, 180f), new Vector2(360f, 34f), TextAlignmentOptions.MidlineLeft,
                VisionOsGlassStyle.PrimaryTextColor);

            var closeBtn = CreatePillButton("CloseDisplayBtn", _displayDrawerPanel.transform, "X",
                new Vector2(394f, 180f), new Vector2(56f, 38f), 19f, VisionOsGlassStyle.PillInactiveDarkBg, out _);
            closeBtn.onClick.AddListener(() => SetDisplayDrawerOpen(false));

            // 6 Clean Consumer Sliders (Screen + Sun Height & Angle)
            _uiDepthSlider = CreateConsumerSlider("DepthSlider", _displayDrawerPanel.transform, "3D Depth",
                new Vector2(0f, 132f), 0f, 0.06f, 0.032f, out _uiDepthVal);
            _uiDepthSlider.onValueChanged.AddListener(v =>
            {
                playerController?.SetDepthStrength(v);
                if (_uiDepthVal != null) _uiDepthVal.text = $"{Mathf.RoundToInt((v / 0.06f) * 100f)}%";
            });

            _uiSizeSlider = CreateConsumerSlider("SizeSlider", _displayDrawerPanel.transform, "Screen Size",
                new Vector2(0f, 88f), 0.5f, 3.5f, 1.0f, out _uiSizeVal);
            _uiSizeSlider.onValueChanged.AddListener(v =>
            {
                playerController?.SetScreenScale(v);
                if (_uiSizeVal != null) _uiSizeVal.text = $"{v * 100f:F0}%";
            });

            _uiDistSlider = CreateConsumerSlider("DistSlider", _displayDrawerPanel.transform, "Distance",
                new Vector2(0f, 44f), 1.5f, 40f, 4.5f, out _uiDistVal);
            _uiDistSlider.onValueChanged.AddListener(v =>
            {
                playerController?.SetScreenDistance(v);
                if (_uiDistVal != null) _uiDistVal.text = $"{v:F1}m";
            });

            _uiCurveSlider = CreateConsumerSlider("CurveSlider", _displayDrawerPanel.transform, "Curve",
                new Vector2(0f, 0f), 0f, 1f, 0f, out _uiCurveVal);
            _uiCurveSlider.onValueChanged.AddListener(v =>
            {
                playerController?.SetScreenCurvature(v);
                RefreshDisplayDrawerState();
            });

            _uiSunHeightSlider = CreateConsumerSlider("SunHeightSlider", _displayDrawerPanel.transform, "Sun Height",
                new Vector2(0f, -44f), -18f, 75f, 24f, out _uiSunHeightVal);
            _uiSunHeightSlider.onValueChanged.AddListener(v =>
            {
                if (beachEnvironment == null)
                    beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
                beachEnvironment?.SetSunElevation(v);
                if (_uiSunHeightVal != null) _uiSunHeightVal.text = $"{v:F0}°";
            });

            _uiSunAngleSlider = CreateConsumerSlider("SunAngleSlider", _displayDrawerPanel.transform, "Sun Angle",
                new Vector2(0f, -88f), -180f, 180f, 18f, out _uiSunAngleVal);
            _uiSunAngleSlider.onValueChanged.AddListener(v =>
            {
                if (beachEnvironment == null)
                    beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
                beachEnvironment?.SetSunAzimuth(v);
                if (_uiSunAngleVal != null) _uiSunAngleVal.text = $"{v:F0}°";
            });

            // Auto 3D Depth & Auto Convergence toggle pills
            float autoPillY = -134f;
            _uiAutoDepthBtn = CreatePillButton("AutoDepthToggleBtn", _displayDrawerPanel.transform, "Auto 3D Depth: On",
                new Vector2(-215f, autoPillY), new Vector2(408f, 38f), 18f, VisionOsGlassStyle.PillActiveTealBg, out _uiAutoDepthLabel);
            _uiAutoDepthBtn.onClick.AddListener(() =>
            {
                playerController?.ToggleAutoDepthStrength();
                RefreshDisplayDrawerState();
            });

            _uiAutoConvBtn = CreatePillButton("AutoConvToggleBtn", _displayDrawerPanel.transform, "Auto Convergence: On",
                new Vector2(215f, autoPillY), new Vector2(408f, 38f), 18f, VisionOsGlassStyle.PillActiveTealBg, out _uiAutoConvLabel);
            _uiAutoConvBtn.onClick.AddListener(() =>
            {
                playerController?.ToggleAutoConvergence();
                RefreshDisplayDrawerState();
            });

            // Quick Consumer Environment & Screen Pills
            float pillY = -182f;
            _uiFlatCurvedBtn = CreatePillButton("FlatCurvedBtn", _displayDrawerPanel.transform, "Flat",
                new Vector2(-285f, pillY), new Vector2(170f, 40f), 18f, VisionOsGlassStyle.PillNeutralBg, out _uiFlatCurvedLabel);
            _uiFlatCurvedBtn.onClick.AddListener(() =>
            {
                playerController?.ToggleScreenFlatCurved();
                if (_uiCurveSlider != null && playerController != null)
                    _uiCurveSlider.SetValueWithoutNotify(playerController.ScreenCurvature);
                RefreshDisplayDrawerState();
            });

            _uiEnvBtn = CreatePillButton("EnvToggleBtn", _displayDrawerPanel.transform, "Beach",
                new Vector2(-95f, pillY), new Vector2(170f, 40f), 18f, VisionOsGlassStyle.PillActiveTealBg, out _uiEnvLabel);
            _uiEnvBtn.onClick.AddListener(() =>
            {
                if (beachEnvironment == null)
                    beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
                beachEnvironment?.ToggleEnvironment();
                RefreshDisplayDrawerState();
            });

            _uiTimeBtn = CreatePillButton("TimeOfDayBtn", _displayDrawerPanel.transform, "Day",
                new Vector2(95f, pillY), new Vector2(170f, 40f), 18f, VisionOsGlassStyle.PillAmberBg, out _uiTimeLabel);
            _uiTimeBtn.onClick.AddListener(() =>
            {
                if (beachEnvironment == null)
                    beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
                beachEnvironment?.CycleTimeOfDay();
                RefreshDisplayDrawerState();
            });

            var recenterBtn = CreatePillButton("RecenterBtn", _displayDrawerPanel.transform, "Recenter",
                new Vector2(285f, pillY), new Vector2(170f, 40f), 18f, VisionOsGlassStyle.PillInactiveDarkBg, out _);
            recenterBtn.onClick.AddListener(() =>
            {
                playerController?.RecenterScreen();
                SyncDisplaySlidersFromController();
            });

            _displayDrawerPanel.SetActive(false);
        }

        // ==================== Actions & State Sync ====================

        private void ToggleMediaPicker()
        {
            bool nextOpen = _mediaPickerPanel == null || !_mediaPickerPanel.activeSelf;
            SetMediaPickerOpen(nextOpen);
        }

        private void SetMediaPickerOpen(bool open)
        {
            if (open)
            {
                SetDisplayDrawerOpen(false);
                if (playerController != null && playerController.LocalVideos.Count == 0)
                    playerController.RefreshLocalVideos();
                RebuildFilteredMedia();
            }

            if (_mediaPickerPanel != null)
                _mediaPickerPanel.SetActive(open);

            RefreshDockState();
            OnDrawerOpenChanged?.Invoke(IsAnyDrawerOpen);
        }

        private void ToggleDisplayDrawer()
        {
            bool nextOpen = _displayDrawerPanel == null || !_displayDrawerPanel.activeSelf;
            SetDisplayDrawerOpen(nextOpen);
        }

        private void SetDisplayDrawerOpen(bool open)
        {
            if (open)
            {
                if (_mediaPickerPanel != null)
                    _mediaPickerPanel.SetActive(false);
                SyncDisplaySlidersFromController();
            }

            if (_displayDrawerPanel != null)
                _displayDrawerPanel.SetActive(open);

            RefreshDockState();
            OnDrawerOpenChanged?.Invoke(IsAnyDrawerOpen);
        }

        private void OnPlayPauseClicked()
        {
            if (playerController == null) return;
            if (playerController.IsIdleBlackScreen)
            {
                SetMediaPickerOpen(true);
                return;
            }
            playerController.TogglePlayPause();
            RefreshDockState();
        }

        private void OnStopClicked()
        {
            playerController?.EnterIdleBlackScreen();
            RefreshDockState();
        }

        private void OnBrowserClicked()
        {
            playerController?.ToggleBrowserMode();
            RefreshDockState();
        }

        private void OnToggle3DClicked()
        {
            playerController?.ToggleSimple3DMode();
            RefreshDockState();
        }

        private void RebuildFilteredMedia()
        {
            _filteredMedia.Clear();
            var all = playerController != null ? playerController.LocalVideos : null;

            // Collect unique folders for filter chips
            var folders = new List<string> { "All" };
            if (all != null)
            {
                for (int i = 0; i < all.Count; i++)
                {
                    string f = all[i].FolderName;
                    if (!string.IsNullOrEmpty(f) && !folders.Contains(f) && folders.Count < _filterChips.Count)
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

            for (int i = 0; i < _filterChips.Count; i++)
            {
                var chip = _filterChips[i];
                if (i < folders.Count)
                {
                    chip.Root.SetActive(true);
                    chip.FolderName = folders[i];
                    chip.Label.text = folders[i];
                    chip.Bg.color = string.Equals(_activeFolderFilter, chip.FolderName, StringComparison.OrdinalIgnoreCase)
                        ? VisionOsGlassStyle.PillActiveTealBg
                        : VisionOsGlassStyle.PillInactiveDarkBg;
                }
                else
                {
                    chip.Root.SetActive(false);
                }
            }

            int totalPages = Mathf.Max(1, Mathf.CeilToInt(_filteredMedia.Count / (float)ItemsPerPage));
            _currentPage = Mathf.Clamp(_currentPage, 0, totalPages - 1);
            RenderMediaPickerPage();
        }

        private void RenderMediaPickerPage()
        {
            int count = _filteredMedia.Count;
            if (_mediaCountLabel != null)
                _mediaCountLabel.text = count == 1 ? "1 video" : $"{count} videos";

            int totalPages = Mathf.Max(1, Mathf.CeilToInt(count / (float)ItemsPerPage));
            _currentPage = Mathf.Clamp(_currentPage, 0, totalPages - 1);

            if (_mediaPageLabel != null)
                _mediaPageLabel.text = $"Page {_currentPage + 1} / {totalPages}";

            if (_prevPageBtn != null)
                _prevPageBtn.gameObject.SetActive(totalPages > 1);
            if (_nextPageBtn != null)
                _nextPageBtn.gameObject.SetActive(totalPages > 1);

            if (_mediaEmptyLabel != null)
                _mediaEmptyLabel.gameObject.SetActive(count == 0);

            string activePath = playerController != null && !playerController.IsIdleBlackScreen && !playerController.IsBrowserMode
                ? playerController.CurrentVideoPath
                : "";

            int startIdx = _currentPage * ItemsPerPage;
            for (int i = 0; i < _mediaRows.Count; i++)
            {
                var slot = _mediaRows[i];
                int idx = startIdx + i;
                if (idx < count)
                {
                    var item = _filteredMedia[idx];
                    slot.BoundItem = item;
                    slot.Root.SetActive(true);
                    slot.Title.text = item.DisplayName;
                    slot.Meta.text = item.FormattedFolderAndSize;

                    string dur = item.FormattedDuration;
                    bool hasDur = !string.IsNullOrEmpty(dur);
                    if (slot.DurationBadge != null)
                        slot.DurationBadge.SetActive(hasDur);
                    if (hasDur && slot.DurationLabel != null)
                        slot.DurationLabel.text = dur;

                    bool isPlayingThis = !string.IsNullOrEmpty(activePath) &&
                                         string.Equals(activePath, item.PathOrUri, StringComparison.OrdinalIgnoreCase);
                    slot.Bg.color = isPlayingThis
                        ? VisionOsGlassStyle.PillActiveTealBg
                        : VisionOsGlassStyle.PillNeutralBg;

                    // Bind cached thumbnail immediately or request async extraction
                    if (slot.Thumbnail != null)
                    {
                        if (_thumbnailLoader != null && _thumbnailLoader.TryGetCached(item.PathOrUri, out Texture2D cachedThumb))
                        {
                            slot.Thumbnail.texture = cachedThumb;
                            slot.Thumbnail.enabled = true;
                            if (slot.PlaceholderIcon != null) slot.PlaceholderIcon.SetActive(false);
                        }
                        else
                        {
                            slot.Thumbnail.texture = null;
                            slot.Thumbnail.enabled = false;
                            if (slot.PlaceholderIcon != null) slot.PlaceholderIcon.SetActive(true);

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
                                    if (capturedSlot.PlaceholderIcon != null)
                                        capturedSlot.PlaceholderIcon.SetActive(false);
                                });
                            }
                        }
                    }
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

        private void SyncDisplaySlidersFromController()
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

            if (beachEnvironment == null)
                beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
            if (beachEnvironment != null)
                HandleSunAnglesChanged(beachEnvironment.SunElevationDegrees, beachEnvironment.SunAzimuthDegrees);

            RefreshDisplayDrawerState();
        }

        private void RefreshDisplayDrawerState()
        {
            if (playerController != null)
            {
                bool autoDepth = playerController.AutoDepthStrengthEnabled;
                if (_uiAutoDepthLabel != null)
                    _uiAutoDepthLabel.text = autoDepth ? "Auto 3D Depth: On" : "Auto 3D Depth: Off";
                if (_uiAutoDepthBtn != null && _uiAutoDepthBtn.targetGraphic != null)
                    _uiAutoDepthBtn.targetGraphic.color = autoDepth
                        ? VisionOsGlassStyle.PillActiveTealBg
                        : VisionOsGlassStyle.PillInactiveDarkBg;

                bool autoConv = playerController.AutoConvergenceEnabled;
                if (_uiAutoConvLabel != null)
                    _uiAutoConvLabel.text = autoConv ? "Auto Convergence: On" : "Auto Convergence: Off";
                if (_uiAutoConvBtn != null && _uiAutoConvBtn.targetGraphic != null)
                    _uiAutoConvBtn.targetGraphic.color = autoConv
                        ? VisionOsGlassStyle.PillActiveTealBg
                        : VisionOsGlassStyle.PillInactiveDarkBg;
            }

            float curve = playerController != null ? playerController.ScreenCurvature : 0f;
            bool isFlat = curve <= 0.01f;
            if (_uiCurveVal != null)
                _uiCurveVal.text = isFlat ? "Flat" : $"{curve * 100f:F0}%";
            if (_uiFlatCurvedLabel != null)
                _uiFlatCurvedLabel.text = isFlat ? "Flat Screen" : "Curved Screen";
            if (_uiFlatCurvedBtn != null && _uiFlatCurvedBtn.targetGraphic != null)
                _uiFlatCurvedBtn.targetGraphic.color = isFlat ? VisionOsGlassStyle.PillActiveBlueBg : VisionOsGlassStyle.PillNeutralBg;

            if (beachEnvironment == null)
                beachEnvironment = FindAnyObjectByType<BeachEnvironmentController>();
            if (beachEnvironment != null)
            {
                bool isBeach = beachEnvironment.IsBeachActive;
                if (_uiEnvLabel != null)
                    _uiEnvLabel.text = isBeach ? "Beach" : "Dark Theater";
                if (_uiEnvBtn != null && _uiEnvBtn.targetGraphic != null)
                    _uiEnvBtn.targetGraphic.color = isBeach ? VisionOsGlassStyle.PillActiveTealBg : VisionOsGlassStyle.PillInactiveDarkBg;

                if (_uiTimeLabel != null)
                    _uiTimeLabel.text = beachEnvironment.TimeOfDayLabel;
                if (_uiTimeBtn != null && _uiTimeBtn.targetGraphic != null)
                {
                    _uiTimeBtn.targetGraphic.color = beachEnvironment.CurrentTimeOfDay switch
                    {
                        BeachTimeOfDay.Sunset => VisionOsGlassStyle.PillDangerBg,
                        BeachTimeOfDay.Night => VisionOsGlassStyle.PillNightIndigoBg,
                        BeachTimeOfDay.LateNight => VisionOsGlassStyle.PillLateNightBg,
                        _ => VisionOsGlassStyle.PillAmberBg
                    };
                }
            }
        }

        private void RefreshDockState()
        {
            if (playerController == null) return;

            bool isIdle = playerController.IsIdleBlackScreen;
            bool inBrowser = playerController.IsBrowserMode;
            bool isPlaying = playerController.IsPlayingMedia;
            bool is3D = playerController.CurrentViewMode != StereoViewMode.VR_Flat_2D;

            if (_nowPlayingTitle != null)
            {
                if (isIdle)
                    _nowPlayingTitle.text = "Ready  •  Pick a local video or open Browser";
                else if (inBrowser)
                    _nowPlayingTitle.text = string.IsNullOrWhiteSpace(playerController.CurrentSourceName)
                        ? "Web Browser"
                        : playerController.CurrentSourceName;
                else
                    _nowPlayingTitle.text = string.IsNullOrWhiteSpace(playerController.CurrentSourceName)
                        ? "Playing Video"
                        : playerController.CurrentSourceName;
            }

            if (_mediaPickerBtn != null && _mediaPickerBtn.targetGraphic != null)
            {
                bool pickerOpen = _mediaPickerPanel != null && _mediaPickerPanel.activeSelf;
                _mediaPickerBtn.targetGraphic.color = pickerOpen
                    ? VisionOsGlassStyle.PillActiveTealBg
                    : VisionOsGlassStyle.PillActiveBlueBg;
                if (_mediaPickerBtnLabel != null)
                    _mediaPickerBtnLabel.text = pickerOpen ? "Media •" : "Media";
            }

            if (_playPauseBtnLabel != null)
                _playPauseBtnLabel.text = isPlaying ? "Pause" : "Play";

            if (_browserBtn != null && _browserBtn.targetGraphic != null)
            {
                _browserBtn.targetGraphic.color = inBrowser
                    ? VisionOsGlassStyle.PillActiveTealBg
                    : VisionOsGlassStyle.PillNeutralBg;
                if (_browserBtnLabel != null)
                    _browserBtnLabel.text = inBrowser ? "Browser On" : "Browser";
            }

            if (_toggle3DBtn != null && _toggle3DBtn.targetGraphic != null)
            {
                StereoViewMode vm = playerController.CurrentViewMode;
                if (vm == StereoViewMode.Depth_Debug)
                {
                    _toggle3DBtn.targetGraphic.color = new Color(0.76f, 0.44f, 0.12f, 0.95f);
                    if (_toggle3DBtnLabel != null)
                        _toggle3DBtnLabel.text = "Depth";
                }
                else
                {
                    _toggle3DBtn.targetGraphic.color = is3D
                        ? VisionOsGlassStyle.PillActiveTealBg
                        : VisionOsGlassStyle.PillInactiveDarkBg;
                    if (_toggle3DBtnLabel != null)
                        _toggle3DBtnLabel.text = is3D ? "3D On" : "2D";
                }
            }

            if (_displayDrawerBtn != null && _displayDrawerBtn.targetGraphic != null)
            {
                bool dispOpen = _displayDrawerPanel != null && _displayDrawerPanel.activeSelf;
                _displayDrawerBtn.targetGraphic.color = dispOpen
                    ? VisionOsGlassStyle.PillActiveTealBg
                    : VisionOsGlassStyle.PillNeutralBg;
                if (_displayDrawerBtnLabel != null)
                    _displayDrawerBtnLabel.text = dispOpen ? "Display •" : "Display";
            }

            if (_displayDrawerPanel != null && _displayDrawerPanel.activeSelf)
                RefreshDisplayDrawerState();

            RefreshDevDebugOverlay();
            RefreshSeekerProgress();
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
                $"Depth — Str: {playerController.UserDepthStrength:F3} (Eff: {playerController.EffectiveDepthStrength:F3})  |  Conv: {playerController.EffectiveConvergence:F2}  |  Contrast: {playerController.DepthContrastValue:F2}\n" +
                $"Cache: {playerController.CachedTotalCount}f (+{playerController.CachedFramesAhead}f ahead, {playerController.CacheHitRatePercent:F0}% hit)  |  {playerController.BufferStatusText}{webExtra}";

            if (_devModelBtnLabel != null && depthEstimator != null)
            {
                _devModelBtnLabel.text = $"{modelW}x{modelH}";
            }
        }

        // ==================== UI Helpers ====================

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

        private Button CreatePillButton(string name, Transform parent, string label,
            Vector2 anchoredPos, Vector2 size, float fontSize, Color bgColor, out TMP_Text labelText)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            var img = go.AddComponent<Image>();
            img.color = bgColor;
            float radius = Mathf.Min(size.y * 0.48f, 24f);
            img.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, size.x, size.y, radius, 1.4f);

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;

            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(size.x, size.y, 6f);

            labelText = CreateText("Label", go.transform, label, fontSize, Vector2.zero, size,
                TextAlignmentOptions.Center, VisionOsGlassStyle.PrimaryTextColor);
            return btn;
        }

        private Slider CreateConsumerSlider(string name, Transform parent, string title,
            Vector2 anchoredPos, float min, float max, float initial, out TMP_Text valueText)
        {
            var row = new GameObject(name + "_Row");
            row.transform.SetParent(parent, false);
            var rowRt = row.AddComponent<RectTransform>();
            rowRt.anchoredPosition = anchoredPos;
            rowRt.sizeDelta = new Vector2(836f, 38f);

            CreateText("Title", row.transform, title, 19f, new Vector2(-318f, 0f), new Vector2(180f, 34f),
                TextAlignmentOptions.MidlineLeft, VisionOsGlassStyle.SecondaryTextColor);

            var sliderGo = new GameObject(name);
            sliderGo.transform.SetParent(row.transform, false);
            var sliderRt = sliderGo.AddComponent<RectTransform>();
            sliderRt.anchoredPosition = new Vector2(26f, 0f);
            sliderRt.sizeDelta = new Vector2(510f, 34f);

            var col = sliderGo.AddComponent<BoxCollider>();
            col.size = new Vector3(510f, 38f, 8f);

            var bgGo = new GameObject("Background");
            bgGo.transform.SetParent(sliderGo.transform, false);
            var bgRt = bgGo.AddComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0f, 0.30f);
            bgRt.anchorMax = new Vector2(1f, 0.70f);
            bgRt.sizeDelta = Vector2.zero;
            var bgImg = bgGo.AddComponent<Image>();
            bgImg.color = VisionOsGlassStyle.SliderTrackBg;
            bgImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, 510f, 14f, 7f, 1.0f);

            var fillArea = new GameObject("Fill Area");
            fillArea.transform.SetParent(sliderGo.transform, false);
            var fillAreaRt = fillArea.AddComponent<RectTransform>();
            fillAreaRt.anchorMin = new Vector2(0f, 0.30f);
            fillAreaRt.anchorMax = new Vector2(1f, 0.70f);
            fillAreaRt.sizeDelta = Vector2.zero;

            var fill = new GameObject("Fill");
            fill.transform.SetParent(fillArea.transform, false);
            var fillRt = fill.AddComponent<RectTransform>();
            fillRt.sizeDelta = Vector2.zero;
            var fillImg = fill.AddComponent<Image>();
            fillImg.color = VisionOsGlassStyle.SliderFillBg;
            fillImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, 510f, 14f, 7f, 0.8f);

            var handleArea = new GameObject("Handle Slide Area");
            handleArea.transform.SetParent(sliderGo.transform, false);
            var handleAreaRt = handleArea.AddComponent<RectTransform>();
            handleAreaRt.anchorMin = Vector2.zero;
            handleAreaRt.anchorMax = Vector2.one;
            handleAreaRt.sizeDelta = Vector2.zero;

            var handle = new GameObject("Handle");
            handle.transform.SetParent(handleArea.transform, false);
            var handleRt = handle.AddComponent<RectTransform>();
            handleRt.sizeDelta = new Vector2(28f, 28f);
            var handleImg = handle.AddComponent<Image>();
            handleImg.color = VisionOsGlassStyle.SliderKnobBg;
            handleImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(_glassShader, 28f, 28f, 14f, 1.2f);

            var slider = sliderGo.AddComponent<Slider>();
            slider.fillRect = fillRt;
            slider.handleRect = handleRt;
            slider.targetGraphic = handleImg;
            slider.minValue = min;
            slider.maxValue = max;
            slider.value = initial;

            valueText = CreateText("Value", row.transform, "", 19f, new Vector2(358f, 0f), new Vector2(104f, 34f),
                TextAlignmentOptions.MidlineRight, VisionOsGlassStyle.PrimaryTextColor);

            return slider;
        }
    }
}
