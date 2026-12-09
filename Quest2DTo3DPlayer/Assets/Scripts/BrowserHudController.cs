using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Quest2DTo3D
{
    /// <summary>
    /// World-Space VR Browser Toolbar + On-Screen QWERTY Keyboard for Quest 2D-to-3D Player.
    /// Uses TextMeshPro SDF typography for razor-sharp, zero-shimmer legibility in VR.
    /// </summary>
    public class BrowserHudController : MonoBehaviour
    {
        [SerializeField] private Quest2DTo3DPlayerController playerController;
        [SerializeField] private Camera worldCamera;
        [SerializeField] private Shader visionOsGlassShader;
        [SerializeField] private TMP_FontAsset uiFontAsset;

        private enum KeyboardTarget
        {
            None = 0,
            UrlBar = 1,
            PageInput = 2
        }

        private GameObject _toolbarCanvasGo;
        private GameObject _bookmarksCanvasGo;
        private GameObject _keyboardCanvasGo;
        private CinemaHudController _cinemaHud;
        private bool _isAttachedToDock;

        private TMP_Text _urlBarText;
        private Image _backIcon;
        private Image _forwardIcon;
        private TMP_Text _backLabel;
        private TMP_Text _forwardLabel;
        private TMP_Text _fullscreenLabel;
        private TMP_Text _desktopLabel;
        private TMP_Text _stereoToggleLabel;
        private Image _stereoToggleBg;
        private Image _progressFill;

        private Image _bookmarkCurrentBg;
        private TMP_Text _bookmarkCurrentLabel;
        private TMP_Text _bookmarkStatusLabel;

        private class BookmarkTileSlot
        {
            public bool IsCustom;
            public int CustomSlotIndex;
            public string Label;
            public string Url;
            public Image CardBg;
            public RawImage FaviconImage;
            public Image IconWellBg;
            public TMP_Text FallbackGlyph;
            public TMP_Text TitleLabel;
            public GameObject RemoveBtnGo;
        }

        private readonly List<BookmarkTileSlot> _bookmarkTiles = new List<BookmarkTileSlot>();
        private static readonly Dictionary<string, Texture2D> FaviconCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> FaviconInFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private TMP_Text _keyboardHeaderText;
        private TMP_Text _keyboardInputPreview;
        private TMP_Text _shiftLabel;
        private TMP_Text _symbolsLabel;
        private readonly List<(Button btn, TMP_Text label, string lower, string upper, string symbol)> _dynamicKeys =
            new List<(Button, TMP_Text, string, string, string)>();

        private KeyboardTarget _keyboardTarget = KeyboardTarget.None;
        private string _keyboardBuffer = "";
        private bool _shiftActive = false;
        private bool _symbolsActive = false;
        private bool _wasWebInputFocused = false;
        private float _uiRefreshTimer = 0f;

        public bool IsKeyboardOpen => _keyboardCanvasGo != null && _keyboardCanvasGo.activeSelf;
        public bool IsBookmarksMenuOpen => _bookmarksCanvasGo != null && _bookmarksCanvasGo.activeSelf;

        private static readonly (string label, string url)[] QuickBookmarks =
        {
            ("YouTube", "https://m.youtube.com"),
            ("Vimeo", "https://vimeo.com/watch"),
            ("Twitch", "https://www.twitch.tv"),
            ("Google", "https://www.google.com")
        };

        private void Awake()
        {
            if (playerController == null)
                playerController = FindAnyObjectByType<Quest2DTo3DPlayerController>();
            if (worldCamera == null)
                worldCamera = Camera.main;
            _cinemaHud = FindAnyObjectByType<CinemaHudController>();

            BuildToolbarUi();
            BuildBookmarksMenuUi();
            BuildKeyboardUi();
            SetBrowserUiVisible(false);
            if (_bookmarksCanvasGo != null)
                _bookmarksCanvasGo.SetActive(false);
        }

        public void ToggleBookmarksMenu()
        {
            if (IsBookmarksMenuOpen)
                CloseBookmarksMenu();
            else
                OpenBookmarksMenu();
        }

        public void OpenBookmarksMenu()
        {
            if (_bookmarksCanvasGo == null)
                return;
            if (_cinemaHud == null)
                _cinemaHud = FindAnyObjectByType<CinemaHudController>();
            _cinemaHud?.CloseSpatialShellIfOpen();

            RefreshBookmarkGrid();
            if (!_bookmarksCanvasGo.activeSelf)
            {
                _bookmarksCanvasGo.SetActive(true);
                SpatialUiAudio.PlayPanelReveal(_bookmarksCanvasGo.transform.position, true);
            }
            if (_toolbarCanvasGo != null && playerController != null && playerController.IsBrowserMode)
                _toolbarCanvasGo.SetActive(false);
        }

        public void CloseBookmarksMenu()
        {
            if (_bookmarksCanvasGo != null && _bookmarksCanvasGo.activeSelf)
            {
                _bookmarksCanvasGo.SetActive(false);
                SpatialUiAudio.PlayPanelReveal(_bookmarksCanvasGo.transform.position, false);
            }
            if (_toolbarCanvasGo != null && playerController != null && playerController.IsBrowserMode &&
                (_cinemaHud == null || !_cinemaHud.IsAnyDrawerOpen))
            {
                _toolbarCanvasGo.SetActive(true);
            }
        }

        private void LateUpdate()
        {
            if (_bookmarksCanvasGo != null && _bookmarksCanvasGo.activeSelf && _cinemaHud != null)
            {
                Vector3 flatFwd = Vector3.ProjectOnPlane(_cinemaHud.transform.forward, Vector3.up);
                if (flatFwd.sqrMagnitude > 0.0001f)
                    _bookmarksCanvasGo.transform.rotation = Quaternion.LookRotation(flatFwd.normalized, Vector3.up);
            }
        }

        private void OnEnable()
        {
            if (playerController != null)
            {
                playerController.OnBrowserModeChanged += HandleBrowserModeChanged;
                playerController.OnRecenterRequested += HandleRecenter;
            }
            if (_cinemaHud == null)
                _cinemaHud = FindAnyObjectByType<CinemaHudController>();
            if (_cinemaHud != null)
                _cinemaHud.OnDrawerOpenChanged += HandleDockDrawerChanged;

#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null)
                Keyboard.current.onTextInput += HandlePhysicalTextInput;
#endif
        }

        private void OnDisable()
        {
            if (playerController != null)
            {
                playerController.OnBrowserModeChanged -= HandleBrowserModeChanged;
                playerController.OnRecenterRequested -= HandleRecenter;
            }
            if (_cinemaHud != null)
                _cinemaHud.OnDrawerOpenChanged -= HandleDockDrawerChanged;

#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null)
                Keyboard.current.onTextInput -= HandlePhysicalTextInput;
#endif
        }

        private void HandleDockDrawerChanged(bool drawerOpen)
        {
            if (playerController == null || !playerController.IsBrowserMode)
                return;
            if (_toolbarCanvasGo != null)
                _toolbarCanvasGo.SetActive(!drawerOpen);
        }

        private void HandleRecenter(Transform head)
        {
            if (head == null)
                return;

            PositionPanelsInFrontOfHead(head, includeKeyboard: true);
        }

        public void PositionPanelsInDirection(Transform head, Vector3 facingDir, bool includeKeyboard = true)
        {
            if (head == null)
                return;

            Vector3 flatFwd = Vector3.ProjectOnPlane(facingDir, Vector3.up);
            if (flatFwd.sqrMagnitude < 0.001f)
                flatFwd = Vector3.forward;
            flatFwd.Normalize();

            Quaternion yawRot = Quaternion.LookRotation(flatFwd, Vector3.up);
            if (!_isAttachedToDock && _toolbarCanvasGo != null)
            {
                _toolbarCanvasGo.transform.position = head.position + flatFwd * 1.05f + Vector3.up * -0.14f;
                _toolbarCanvasGo.transform.rotation = yawRot;
                _toolbarCanvasGo.GetComponent<MovableHudPanel>()?.ResolveCollisions(head);
            }
            if (includeKeyboard && _keyboardCanvasGo != null)
            {
                // Float keyboard comfortably within close arm's reach, upright with zero pitch tilt
                _keyboardCanvasGo.transform.position = head.position + flatFwd * 0.92f + Vector3.up * -0.16f;
                _keyboardCanvasGo.transform.rotation = yawRot;
                _keyboardCanvasGo.GetComponent<MovableHudPanel>()?.ResolveCollisions(head);
            }
        }

        private void PositionPanelsInFrontOfHead(Transform head, bool includeKeyboard)
        {
            if (head == null)
                return;

            Vector3 flatFwd = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (flatFwd.sqrMagnitude < 0.001f)
                flatFwd = Vector3.ProjectOnPlane(head.up, Vector3.up);
            if (flatFwd.sqrMagnitude < 0.001f)
                flatFwd = Vector3.forward;

            PositionPanelsInDirection(head, flatFwd, includeKeyboard);
        }

        private void Start()
        {
            if (playerController != null)
                HandleBrowserModeChanged(playerController.IsBrowserMode);
        }

        private void Update()
        {
            if (playerController == null || !playerController.IsBrowserMode)
                return;

#if ENABLE_INPUT_SYSTEM
            PollPhysicalControlKeys();
#endif

            _uiRefreshTimer += Time.unscaledDeltaTime;
            if (_uiRefreshTimer >= 0.2f)
            {
                _uiRefreshTimer = 0f;
                RefreshToolbarState();

                // Auto-open VR keyboard whenever user taps/pinches a text or search field in the webpage!
                var browser = playerController.BrowserBackend;
                if (browser != null)
                {
                    bool focusedNow = browser.IsTextInputFocused && !browser.IsFullscreenVideo;
                    if (focusedNow && !_wasWebInputFocused && _keyboardTarget == KeyboardTarget.None)
                    {
                        OpenKeyboard(KeyboardTarget.PageInput);
                    }
                    _wasWebInputFocused = focusedNow;
                }
            }
        }

        private void HandleBrowserModeChanged(bool browserActive)
        {
            SetBrowserUiVisible(browserActive);
            if (!browserActive)
            {
                CloseKeyboard();
            }
            else
            {
                if (worldCamera == null)
                    worldCamera = Camera.main;
                if (worldCamera != null)
                    PositionPanelsInFrontOfHead(worldCamera.transform, includeKeyboard: false);
                RefreshToolbarState();
            }
        }

        private void SetBrowserUiVisible(bool visible)
        {
            if (_toolbarCanvasGo != null)
            {
                bool hideForDrawer = _cinemaHud != null && _cinemaHud.IsAnyDrawerOpen;
                _toolbarCanvasGo.SetActive(visible && !hideForDrawer);
            }
            if (!visible && _keyboardCanvasGo != null)
                _keyboardCanvasGo.SetActive(false);
        }

        private void RefreshToolbarState()
        {
            var browser = playerController != null ? playerController.BrowserBackend : null;
            if (browser == null)
                return;

            if (_urlBarText != null)
            {
                string displayUrl = string.IsNullOrWhiteSpace(browser.CurrentUrl) ? "Enter URL or search..." : browser.CurrentUrl;
                if (displayUrl.Length > 52)
                    displayUrl = displayUrl.Substring(0, 51) + "…";
                _urlBarText.text = browser.IsLoading ? $"[{browser.LoadProgress}%] {displayUrl}" : displayUrl;
            }

            if (_progressFill != null)
            {
                float frac = browser.IsLoading ? Mathf.Clamp01(browser.LoadProgress / 100f) : 0f;
                _progressFill.rectTransform.anchorMax = new Vector2(frac, 1f);
            }

            Color backCol = browser.CanGoBack || browser.IsFullscreenVideo ? VisionOsGlassStyle.OnSurfaceText : new Color(0.55f, 0.60f, 0.68f, 0.72f);
            Color fwdCol = browser.CanGoForward ? VisionOsGlassStyle.OnSurfaceText : new Color(0.55f, 0.60f, 0.68f, 0.72f);
            if (_backIcon != null) _backIcon.color = backCol;
            if (_backLabel != null) _backLabel.color = backCol;
            if (_forwardIcon != null) _forwardIcon.color = fwdCol;
            if (_forwardLabel != null) _forwardLabel.color = fwdCol;
            if (_fullscreenLabel != null)
                _fullscreenLabel.text = browser.IsFullscreenVideo ? "Exit Full" : "Full";
            if (_desktopLabel != null)
                _desktopLabel.text = browser.IsDesktopMode ? "Desktop" : "Mobile";

            RefreshBookmarkCurrentButton(browser.CurrentUrl);

            if (_stereoToggleLabel != null && playerController != null)
            {
                bool is3D = playerController.CurrentViewMode != StereoViewMode.VR_Flat_2D;
                _stereoToggleLabel.text = is3D ? "2D→3D: ON" : "2D→3D: OFF";
                if (_stereoToggleBg != null)
                {
                    _stereoToggleBg.color = is3D
                        ? VisionOsGlassStyle.PillActiveTealBg
                        : VisionOsGlassStyle.PillNeutralBg;
                }
            }
        }

        // ==================== VR Keyboard Controls ====================

        private void OpenKeyboard(KeyboardTarget target)
        {
            _keyboardTarget = target;
            if (target == KeyboardTarget.UrlBar)
            {
                var browser = playerController?.BrowserBackend;
                _keyboardBuffer = browser != null ? browser.CurrentUrl : "";
                if (_keyboardHeaderText != null)
                    _keyboardHeaderText.text = "Search or Enter Web Address";
            }
            else if (target == KeyboardTarget.PageInput)
            {
                _keyboardBuffer = "";
                if (_keyboardHeaderText != null)
                    _keyboardHeaderText.text = "Type Into Webpage";
            }

            if (worldCamera == null)
                worldCamera = Camera.main;
            if (worldCamera != null)
                PositionPanelsInFrontOfHead(worldCamera.transform, includeKeyboard: true);

            RefreshKeyboardPreview();
            if (_keyboardCanvasGo != null)
            {
                bool wasActive = _keyboardCanvasGo.activeSelf;
                _keyboardCanvasGo.SetActive(true);
                if (!wasActive)
                    SpatialUiAudio.PlayPanelReveal(_keyboardCanvasGo.transform.position, true);
            }
        }

        private void CloseKeyboard()
        {
            _keyboardTarget = KeyboardTarget.None;
            _wasWebInputFocused = false;
            playerController?.BrowserBackend?.ClearTextInputFocus();
            if (_keyboardCanvasGo != null)
            {
                if (_keyboardCanvasGo.activeSelf)
                    SpatialUiAudio.PlayPanelReveal(_keyboardCanvasGo.transform.position, false);
                _keyboardCanvasGo.SetActive(false);
            }
        }

        private void AppendKeyboardText(string text)
        {
            if (string.IsNullOrEmpty(text) || _keyboardTarget == KeyboardTarget.None)
                return;

            _keyboardBuffer += text;
            if (_keyboardTarget == KeyboardTarget.PageInput)
            {
                playerController?.BrowserBackend?.SendTextInput(text);
            }
            RefreshKeyboardPreview();
        }

        private void PressKeyboardBackspace()
        {
            if (_keyboardTarget == KeyboardTarget.None)
                return;

            if (_keyboardBuffer.Length > 0)
                _keyboardBuffer = _keyboardBuffer.Substring(0, _keyboardBuffer.Length - 1);

            if (_keyboardTarget == KeyboardTarget.PageInput)
            {
                playerController?.BrowserBackend?.SendBackspace();
            }
            RefreshKeyboardPreview();
        }

        private void PressKeyboardClear()
        {
            if (_keyboardTarget == KeyboardTarget.UrlBar)
            {
                _keyboardBuffer = "";
            }
            else if (_keyboardTarget == KeyboardTarget.PageInput)
            {
                for (int i = 0; i < _keyboardBuffer.Length; i++)
                    playerController?.BrowserBackend?.SendBackspace();
                _keyboardBuffer = "";
            }
            RefreshKeyboardPreview();
        }

        private void PressKeyboardSubmit()
        {
            var browser = playerController?.BrowserBackend;
            if (browser == null)
                return;

            if (_keyboardTarget == KeyboardTarget.UrlBar)
            {
                if (!string.IsNullOrWhiteSpace(_keyboardBuffer))
                    browser.Navigate(_keyboardBuffer);
                CloseKeyboard();
            }
            else if (_keyboardTarget == KeyboardTarget.PageInput)
            {
                browser.SendEnter();
                CloseKeyboard();
            }
            RefreshToolbarState();
        }

        private void ToggleShift()
        {
            _shiftActive = !_shiftActive;
            if (_shiftActive)
                _symbolsActive = false;
            RefreshKeyCaps();
        }

        private void ToggleSymbols()
        {
            _symbolsActive = !_symbolsActive;
            if (_symbolsActive)
                _shiftActive = false;
            RefreshKeyCaps();
        }

        private void RefreshKeyCaps()
        {
            if (_shiftLabel != null)
                _shiftLabel.text = _shiftActive ? "SHIFT" : "Shift";
            if (_symbolsLabel != null)
                _symbolsLabel.text = _symbolsActive ? "ABC" : "!@#";

            foreach (var key in _dynamicKeys)
            {
                if (_symbolsActive)
                    key.label.text = key.symbol;
                else
                    key.label.text = _shiftActive ? key.upper : key.lower;
            }
        }

        private void RefreshKeyboardPreview()
        {
            if (_keyboardInputPreview == null)
                return;
            string shown = _keyboardBuffer.Length > 62
                ? "…" + _keyboardBuffer.Substring(_keyboardBuffer.Length - 61)
                : _keyboardBuffer;
            _keyboardInputPreview.text = shown + "|";
        }

#if ENABLE_INPUT_SYSTEM
        private void HandlePhysicalTextInput(char ch)
        {
            if (playerController == null || !playerController.IsBrowserMode)
                return;
            if (char.IsControl(ch))
                return;

            if (_keyboardTarget != KeyboardTarget.None)
            {
                AppendKeyboardText(ch.ToString());
            }
            else
            {
                // Direct physical/Bluetooth keyboard typing straight into active web page input
                playerController.BrowserBackend?.SendTextInput(ch.ToString());
            }
        }

        private void PollPhysicalControlKeys()
        {
            var kb = Keyboard.current;
            if (kb == null) return;

            if (kb.backspaceKey.wasPressedThisFrame)
            {
                if (_keyboardTarget != KeyboardTarget.None)
                    PressKeyboardBackspace();
                else
                    playerController?.BrowserBackend?.SendBackspace();
            }
            else if (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)
            {
                if (_keyboardTarget != KeyboardTarget.None)
                    PressKeyboardSubmit();
                else
                    playerController?.BrowserBackend?.SendEnter();
            }
            else if (kb.escapeKey.wasPressedThisFrame && _keyboardTarget != KeyboardTarget.None)
            {
                CloseKeyboard();
            }
        }
#endif

        // ==================== World-Space UI Construction ====================

        private TMP_FontAsset ResolveSdfFont()
        {
            if (uiFontAsset != null)
                return uiFontAsset;
            uiFontAsset = Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");
            if (uiFontAsset == null && TMP_Settings.instance != null)
                uiFontAsset = TMP_Settings.defaultFontAsset;
            return uiFontAsset;
        }

        private void BuildToolbarUi()
        {
            TMP_FontAsset uiFont = ResolveSdfFont();
            if (visionOsGlassShader == null)
                visionOsGlassShader = Shader.Find(VisionOsGlassStyle.ShaderName);

            if (_cinemaHud == null)
                _cinemaHud = FindAnyObjectByType<CinemaHudController>();

            _isAttachedToDock = _cinemaHud != null;
            _toolbarCanvasGo = new GameObject(_isAttachedToDock ? "BrowserToolbar_Attached" : "BrowserToolbar_Canvas");

            const float toolbarW = 900f;
            const float toolbarH = 108f;

            RectTransform rt;
            if (_isAttachedToDock)
            {
                _toolbarCanvasGo.transform.SetParent(_cinemaHud.transform, false);
                rt = _toolbarCanvasGo.AddComponent<RectTransform>();
                rt.anchoredPosition = new Vector2(0f, 122f);
                rt.sizeDelta = new Vector2(toolbarW, toolbarH);

                var dockCol = _toolbarCanvasGo.AddComponent<BoxCollider>();
                dockCol.center = new Vector3(0f, 0f, 2f);
                dockCol.size = new Vector3(toolbarW, toolbarH, 4f);
            }
            else
            {
                _toolbarCanvasGo.transform.SetParent(transform, false);
                _toolbarCanvasGo.transform.localScale = Vector3.one * 0.00098f;
                if (worldCamera != null)
                {
                    PositionPanelsInFrontOfHead(worldCamera.transform, includeKeyboard: false);
                }
                else
                {
                    _toolbarCanvasGo.transform.position = new Vector3(0f, 1.18f, 1.05f);
                    _toolbarCanvasGo.transform.rotation = Quaternion.identity;
                }

                var canvas = _toolbarCanvasGo.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                canvas.worldCamera = worldCamera;
                var scaler = _toolbarCanvasGo.AddComponent<CanvasScaler>();
                scaler.dynamicPixelsPerUnit = 2f;
                scaler.referencePixelsPerUnit = 100f;
                _toolbarCanvasGo.AddComponent<GraphicRaycaster>();

                rt = _toolbarCanvasGo.GetComponent<RectTransform>();
                rt.sizeDelta = new Vector2(toolbarW, toolbarH);
                _toolbarCanvasGo.AddComponent<MovableHudPanel>();
            }

            // Borderless floating browser toolbar (no main slab background card)
            _toolbarCanvasGo.AddComponent<SpatialSpringReveal>();

            // Thin luminous loading progress bar
            var progBg = new GameObject("LoadProgressBar");
            progBg.transform.SetParent(_toolbarCanvasGo.transform, false);
            var progBgRt = progBg.AddComponent<RectTransform>();
            progBgRt.anchorMin = new Vector2(0.04f, 1f);
            progBgRt.anchorMax = new Vector2(0.96f, 1f);
            progBgRt.pivot = new Vector2(0.5f, 1f);
            progBgRt.anchoredPosition = new Vector2(0f, -2f);
            progBgRt.sizeDelta = new Vector2(0f, 3.5f);
            progBg.AddComponent<Image>().color = VisionOsGlassStyle.SliderTrackBg;

            var progFillGo = new GameObject("Fill");
            progFillGo.transform.SetParent(progBg.transform, false);
            var progFillRt = progFillGo.AddComponent<RectTransform>();
            progFillRt.anchorMin = Vector2.zero;
            progFillRt.anchorMax = new Vector2(0f, 1f);
            progFillRt.sizeDelta = Vector2.zero;
            _progressFill = progFillGo.AddComponent<Image>();
            _progressFill.color = VisionOsGlassStyle.SliderFillBg;

            // Row 1 (y = +20): SDF Icon Navigation + Address Bar + Save Bookmark + Keys + Full + Close
            const float row1Y = 20f;
            var backBtn = CreateUiButton("BackBtn", _toolbarCanvasGo.transform, uiFont, "",
                new Vector2(-406f, row1Y), new Vector2(46f, 44f), 18f, VisionOsGlassStyle.PillNeutralBg, out _backLabel);
            _backIcon = CreateSpatialIcon("BackIcon", backBtn.transform, SpatialIcon.Back, 20f, VisionOsGlassStyle.OnSurfaceText);
            backBtn.onClick.AddListener(() => playerController?.BrowserBackend?.GoBack());

            var fwdBtn = CreateUiButton("ForwardBtn", _toolbarCanvasGo.transform, uiFont, "",
                new Vector2(-354f, row1Y), new Vector2(46f, 44f), 18f, VisionOsGlassStyle.PillNeutralBg, out _forwardLabel);
            _forwardIcon = CreateSpatialIcon("FwdIcon", fwdBtn.transform, SpatialIcon.Forward, 20f, VisionOsGlassStyle.OnSurfaceText);
            fwdBtn.onClick.AddListener(() => playerController?.BrowserBackend?.GoForward());

            var reloadBtn = CreateUiButton("ReloadBtn", _toolbarCanvasGo.transform, uiFont, "",
                new Vector2(-302f, row1Y), new Vector2(46f, 44f), 16f, VisionOsGlassStyle.PillNeutralBg, out _);
            CreateSpatialIcon("ReloadIcon", reloadBtn.transform, SpatialIcon.Reload, 20f, VisionOsGlassStyle.OnSurfaceText);
            reloadBtn.onClick.AddListener(() => playerController?.BrowserBackend?.Reload());

            var homeBtn = CreateUiButton("HomeBtn", _toolbarCanvasGo.transform, uiFont, "",
                new Vector2(-250f, row1Y), new Vector2(46f, 44f), 16f, VisionOsGlassStyle.PillNeutralBg, out _);
            CreateSpatialIcon("HomeIcon", homeBtn.transform, SpatialIcon.Home, 20f, VisionOsGlassStyle.OnSurfaceText);
            homeBtn.onClick.AddListener(() =>
            {
                if (playerController != null && playerController.BrowserBackend != null)
                    playerController.BrowserBackend.Navigate(playerController.BrowserHomeUrl);
            });

            var urlBtn = CreateUiButton("AddressBarBtn", _toolbarCanvasGo.transform, uiFont, "https://m.youtube.com",
                new Vector2(-34f, row1Y), new Vector2(364f, 44f), 16f, VisionOsGlassStyle.AddressBarBg, out _urlBarText);
            _urlBarText.alignment = TextAlignmentOptions.MidlineLeft;
            _urlBarText.overflowMode = TextOverflowModes.Ellipsis;
            _urlBarText.rectTransform.anchoredPosition = new Vector2(18f, 0f);
            _urlBarText.rectTransform.sizeDelta = new Vector2(328f, 40f);
            urlBtn.onClick.AddListener(() => OpenKeyboard(KeyboardTarget.UrlBar));

            var bmCurrentBtn = CreateUiButton("BookmarkCurrentBtn", _toolbarCanvasGo.transform, uiFont, "+ Save",
                new Vector2(194f, row1Y), new Vector2(78f, 44f), 14.5f, VisionOsGlassStyle.PillNeutralBg, out _bookmarkCurrentLabel);
            _bookmarkCurrentBg = bmCurrentBtn.GetComponent<Image>();
            _bookmarkCurrentLabel.fontStyle = FontStyles.Bold;
            bmCurrentBtn.onClick.AddListener(OnToggleBookmarkCurrentSite);

            var typeBtn = CreateUiButton("TypeInPageBtn", _toolbarCanvasGo.transform, uiFont, "",
                new Vector2(264f, row1Y), new Vector2(50f, 44f), 16f, VisionOsGlassStyle.PillActiveTealBg, out _);
            CreateSpatialIcon("KbIcon", typeBtn.transform, SpatialIcon.Keyboard, 22f, VisionOsGlassStyle.PrimaryCyan);
            typeBtn.onClick.AddListener(() =>
            {
                if (_keyboardTarget == KeyboardTarget.PageInput)
                    CloseKeyboard();
                else
                    OpenKeyboard(KeyboardTarget.PageInput);
            });

            var fullBtn = CreateUiButton("FullscreenVidBtn", _toolbarCanvasGo.transform, uiFont, "Full",
                new Vector2(330f, row1Y), new Vector2(70f, 44f), 15f, VisionOsGlassStyle.PillActiveTealBg, out _fullscreenLabel);
            _fullscreenLabel.color = VisionOsGlassStyle.PrimaryCyan;
            fullBtn.onClick.AddListener(() => playerController?.BrowserBackend?.ToggleFullscreenVideo());

            var exitBtn = CreateUiButton("CloseBrowserBtn", _toolbarCanvasGo.transform, uiFont, "",
                new Vector2(396f, row1Y), new Vector2(46f, 44f), 18f, VisionOsGlassStyle.PillDangerBg, out _);
            CreateSpatialIcon("CloseIcon", exitBtn.transform, SpatialIcon.Close, 18f, VisionOsGlassStyle.ErrorRed);
            exitBtn.onClick.AddListener(() => playerController?.ExitBrowserMode());

            // Row 2 (y = -28): Bookmarks Launcher + 2D->3D + Desktop/Mobile + Scroll Up/Down
            const float row2Y = -28f;
            var openBmBtn = CreateUiButton("OpenBookmarksGridBtn", _toolbarCanvasGo.transform, uiFont, "Bookmarks",
                new Vector2(-344f, row2Y), new Vector2(142f, 36f), 14.5f, VisionOsGlassStyle.SecondaryContainerGold, out TMP_Text bmBtnLbl);
            bmBtnLbl.color = VisionOsGlassStyle.SecondaryGold;
            bmBtnLbl.fontStyle = FontStyles.Bold;
            bmBtnLbl.rectTransform.anchoredPosition = new Vector2(10f, 0f);
            var bmBtnIcon = CreateSpatialIcon("BmGridIcon", openBmBtn.transform, SpatialIcon.Bookmarks, 15f, VisionOsGlassStyle.SecondaryGold);
            bmBtnIcon.rectTransform.anchoredPosition = new Vector2(-48f, 0f);
            openBmBtn.onClick.AddListener(ToggleBookmarksMenu);

            var stereoBtn = CreateUiButton("Stereo3DToggleBtn", _toolbarCanvasGo.transform, uiFont, "2D→3D: OFF",
                new Vector2(54f, row2Y), new Vector2(134f, 36f), 14.5f, VisionOsGlassStyle.PillNeutralBg, out _stereoToggleLabel);
            _stereoToggleBg = stereoBtn.GetComponent<Image>();
            stereoBtn.onClick.AddListener(() =>
            {
                playerController?.ToggleSimple3DMode();
                RefreshToolbarState();
            });

            var deskBtn = CreateUiButton("DesktopModeBtn", _toolbarCanvasGo.transform, uiFont, "Mobile",
                new Vector2(180f, row2Y), new Vector2(98f, 36f), 14.5f, VisionOsGlassStyle.PillNeutralBg, out _desktopLabel);
            deskBtn.onClick.AddListener(() =>
            {
                var browser = playerController?.BrowserBackend;
                if (browser != null)
                    browser.SetDesktopMode(!browser.IsDesktopMode);
                RefreshToolbarState();
            });

            var scrollUpBtn = CreateUiButton("ScrollUpBtn", _toolbarCanvasGo.transform, uiFont, "Scroll Up",
                new Vector2(286f, row2Y), new Vector2(94f, 36f), 14f, VisionOsGlassStyle.PillNeutralBg, out _);
            scrollUpBtn.onClick.AddListener(() => playerController?.BrowserBackend?.SendScroll(new Vector2(0.5f, 0.5f), 0f, 3.0f));

            var scrollDownBtn = CreateUiButton("ScrollDownBtn", _toolbarCanvasGo.transform, uiFont, "Scroll Dn",
                new Vector2(386f, row2Y), new Vector2(90f, 36f), 14f, VisionOsGlassStyle.PillNeutralBg, out _);
            scrollDownBtn.onClick.AddListener(() => playerController?.BrowserBackend?.SendScroll(new Vector2(0.5f, 0.5f), 0f, -3.0f));
        }

        // ==================== Centered Frameless Meta Horizon OS 5x3 Bookmarks Launcher ====================

        private void BuildBookmarksMenuUi()
        {
            TMP_FontAsset uiFont = ResolveSdfFont();
            if (visionOsGlassShader == null)
                visionOsGlassShader = Shader.Find(VisionOsGlassStyle.ShaderName);

            _bookmarksCanvasGo = new GameObject(_isAttachedToDock ? "BrowserBookmarks_Attached" : "BrowserBookmarks_Canvas");
            if (_isAttachedToDock && _cinemaHud != null)
            {
                _bookmarksCanvasGo.transform.SetParent(_cinemaHud.transform, false);
                var rt = _bookmarksCanvasGo.AddComponent<RectTransform>();
                rt.anchoredPosition3D = new Vector3(0f, 316f, 0f);
                rt.sizeDelta = new Vector2(880f, 400f);
            }
            else
            {
                _bookmarksCanvasGo.transform.SetParent(transform, false);
                _bookmarksCanvasGo.transform.localScale = Vector3.one * 0.00098f;
                var canvas = _bookmarksCanvasGo.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                canvas.worldCamera = worldCamera;
                var scaler = _bookmarksCanvasGo.AddComponent<CanvasScaler>();
                scaler.dynamicPixelsPerUnit = 2f;
                scaler.referencePixelsPerUnit = 100f;
                _bookmarksCanvasGo.AddComponent<GraphicRaycaster>();
                var rt = _bookmarksCanvasGo.GetComponent<RectTransform>();
                rt.sizeDelta = new Vector2(880f, 400f);
            }

            // Frameless Meta Horizon OS launcher — NO outer main card box!
            _bookmarksCanvasGo.AddComponent<SpatialSpringReveal>();

            // Floating Top Header Pill
            const float headerW = 640f;
            const float headerH = 52f;
            var headerGo = new GameObject("BookmarksHeaderPill");
            headerGo.transform.SetParent(_bookmarksCanvasGo.transform, false);
            var headerRt = headerGo.AddComponent<RectTransform>();
            headerRt.anchoredPosition3D = new Vector3(0f, 166f, -6f);
            headerRt.sizeDelta = new Vector2(headerW, headerH);

            var headerBg = headerGo.AddComponent<Image>();
            headerBg.color = VisionOsGlassStyle.SurfaceContainerLowestBg;
            headerBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                visionOsGlassShader, headerW, headerH, headerH * 0.5f, 1.35f, 0.76f, 0.14f, 0.010f, 0.10f,
                VisionOsGlassStyle.GlassRimIce);
            SpatialUiInteractable.AttachSoftShadow(
                headerGo.transform, new Vector2(headerW, headerH), spreadPx: 18f, zBehind: 10f, alpha: 0.30f);

            var hIcon = CreateSpatialIcon("HeaderBmIcon", headerGo.transform, SpatialIcon.Bookmarks, 18f, VisionOsGlassStyle.SecondaryGold);
            hIcon.rectTransform.anchoredPosition = new Vector2(-286f, 0f);

            var hTitle = CreateUiText("BookmarksHeader", headerGo.transform, uiFont,
                "BOOKMARKS", 14.5f, new Vector2(-206f, 0f), new Vector2(126f, 26f), TextAlignmentOptions.MidlineLeft);
            hTitle.fontStyle = FontStyles.Bold;
            hTitle.characterSpacing = 1.4f;
            hTitle.color = VisionOsGlassStyle.OnSurfaceText;

            _bookmarkStatusLabel = CreateUiText("BookmarksCount", headerGo.transform, uiFont,
                "5 Built-in  •  0/9 Custom", 13f, new Vector2(-24f, 0f), new Vector2(210f, 24f), TextAlignmentOptions.MidlineLeft);
            _bookmarkStatusLabel.color = VisionOsGlassStyle.OnSurfaceVariantText;

            var saveHereBtn = CreateUiButton("HeaderSaveSiteBtn", headerGo.transform, uiFont, "+ Save Current",
                new Vector2(182f, 0f), new Vector2(138f, 36f), 13.5f, VisionOsGlassStyle.PrimaryTintBg, out TMP_Text saveHereLbl);
            saveHereLbl.color = VisionOsGlassStyle.PrimaryCyan;
            saveHereLbl.fontStyle = FontStyles.Bold;
            saveHereBtn.onClick.AddListener(OnToggleBookmarkCurrentSite);

            var closeBmBtn = CreateUiButton("CloseBookmarksBtn", headerGo.transform, uiFont, "",
                new Vector2(284f, 0f), new Vector2(36f, 36f), 16f, VisionOsGlassStyle.SurfaceContainerHighBg, out _);
            CreateSpatialIcon("CloseBmIcon", closeBmBtn.transform, SpatialIcon.Close, 14f, VisionOsGlassStyle.OnSurfaceVariantText);
            closeBmBtn.onClick.AddListener(CloseBookmarksMenu);

            BuildBookmarkGrid(uiFont, _bookmarksCanvasGo.transform);
            RefreshBookmarkGrid();
        }

        private void BuildBookmarkGrid(TMP_FontAsset uiFont, Transform gridParent)
        {
            _bookmarkTiles.Clear();

            const int cols = 5;
            const float tileW = 160f;
            const float tileH = 82f;
            const float spacingX = 172f;
            const float spacingY = 96f;
            float startX = -((cols - 1) * spacingX) * 0.5f;
            float row0Y = 74f;

            // Row 1 (indices 0..4): 5 Built-in Websites
            for (int i = 0; i < QuickBookmarks.Length && i < cols; i++)
            {
                float x = startX + i * spacingX;
                var bm = QuickBookmarks[i];
                var slot = CreateBookmarkTile(gridParent, uiFont, isCustom: false, customIndex: -1,
                    new Vector2(x, row0Y), new Vector2(tileW, tileH), bm.label, bm.url);
                _bookmarkTiles.Add(slot);
            }

            // Rows 2 & 3 (indices 0..8): 9 Custom User Bookmark Slots
            for (int i = 0; i < UserPreferences.CustomBookmarkSlotCount; i++)
            {
                int gridIdx = cols + i;
                int row = gridIdx / cols;
                int col = gridIdx % cols;
                float x = startX + col * spacingX;
                float y = row0Y - row * spacingY;

                string label = "";
                string url = "";
                if (UserPreferences.TryGetCustomBookmark(i, out string savedLabel, out string savedUrl))
                {
                    label = savedLabel;
                    url = savedUrl;
                }
                var slot = CreateBookmarkTile(gridParent, uiFont, isCustom: true, customIndex: i,
                    new Vector2(x, y), new Vector2(tileW, tileH), label, url);
                _bookmarkTiles.Add(slot);
            }

            // Slot 15 (Row 3, Col 5): Quick "Enter URL" tile
            float urlTileX = startX + 4 * spacingX;
            float urlTileY = row0Y - 2 * spacingY;
            var enterUrlBtn = CreateUiButton("BookmarkTile_EnterUrl", gridParent, uiFont, "Enter URL",
                new Vector2(urlTileX, urlTileY), new Vector2(tileW, tileH), 13.5f, VisionOsGlassStyle.PrimaryTintBg, out TMP_Text enterUrlLbl);
            enterUrlLbl.rectTransform.anchoredPosition = new Vector2(0f, -22f);
            enterUrlLbl.color = VisionOsGlassStyle.PrimaryCyan;
            enterUrlLbl.fontStyle = FontStyles.Bold;
            SpatialUiInteractable.AttachSoftShadow(enterUrlBtn.transform, new Vector2(tileW, tileH), spreadPx: 14f, zBehind: 5f, alpha: 0.28f);
            var urlIcon = CreateSpatialIcon("EnterUrlIcon", enterUrlBtn.transform, SpatialIcon.Keyboard, 26f, VisionOsGlassStyle.PrimaryCyan);
            urlIcon.rectTransform.anchoredPosition = new Vector2(0f, 12f);
            enterUrlBtn.onClick.AddListener(() =>
            {
                if (playerController != null && !playerController.IsBrowserMode)
                    playerController.ToggleBrowserMode();
                CloseBookmarksMenu();
                OpenKeyboard(KeyboardTarget.UrlBar);
            });
        }

        private BookmarkTileSlot CreateBookmarkTile(
            Transform parent,
            TMP_FontAsset uiFont,
            bool isCustom,
            int customIndex,
            Vector2 anchoredPos,
            Vector2 size,
            string label,
            string url)
        {
            string goName = isCustom ? $"CustomBookmark_{customIndex}" : $"Bookmark_{label}";
            var go = new GameObject(goName);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition3D = new Vector3(anchoredPos.x, anchoredPos.y, -4f);
            rt.sizeDelta = size;

            var cardBg = go.AddComponent<Image>();
            cardBg.color = VisionOsGlassStyle.SurfaceContainerBg;
            cardBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                visionOsGlassShader, size.x, size.y, 20f, 1.25f, 0.68f, 0.14f, 0.010f, 0.10f,
                VisionOsGlassStyle.GlassRimSoft);

            var tileShadow = SpatialUiInteractable.AttachSoftShadow(
                go.transform, size, spreadPx: 14f, zBehind: 5f, alpha: 0.28f);

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = cardBg;

            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(size.x + 6f, size.y + 6f, 8f);
            go.AddComponent<SpatialUiInteractable>().Configure(zLift: -15f, scaleOnHover: 1.055f, optionalShadow: tileShadow, shadowBaseAlpha: 0.28f);

            var wellGo = new GameObject("IconWell");
            wellGo.transform.SetParent(go.transform, false);
            var wellRt = wellGo.AddComponent<RectTransform>();
            wellRt.anchoredPosition = new Vector2(0f, 12f);
            wellRt.sizeDelta = new Vector2(36f, 36f);
            var wellBg = wellGo.AddComponent<Image>();
            wellBg.color = VisionOsGlassStyle.SurfaceContainerLowestBg;
            wellBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                visionOsGlassShader, 36f, 36f, 10f, 1.0f, 0.55f, rimColor: VisionOsGlassStyle.GlassRimSoft);
            wellBg.raycastTarget = false;

            var favGo = new GameObject("Favicon");
            favGo.transform.SetParent(wellGo.transform, false);
            var favRt = favGo.AddComponent<RectTransform>();
            favRt.anchoredPosition = Vector2.zero;
            favRt.sizeDelta = new Vector2(26f, 26f);
            var favImg = favGo.AddComponent<RawImage>();
            favImg.color = Color.white;
            favImg.raycastTarget = false;
            favImg.enabled = false;

            var fallbackGlyph = CreateUiText("Glyph", wellGo.transform, uiFont, "+", 17f,
                Vector2.zero, new Vector2(34f, 34f), TextAlignmentOptions.Center);
            fallbackGlyph.fontStyle = FontStyles.Bold;

            var titleLbl = CreateUiText("Title", go.transform, uiFont, label, 13f,
                new Vector2(0f, -22f), new Vector2(size.x - 16f, 22f), TextAlignmentOptions.Center);
            titleLbl.overflowMode = TextOverflowModes.Ellipsis;
            titleLbl.fontStyle = FontStyles.Bold;

            GameObject removeGo = null;
            if (isCustom)
            {
                removeGo = new GameObject("RemoveBtn");
                removeGo.transform.SetParent(go.transform, false);
                var remRt = removeGo.AddComponent<RectTransform>();
                remRt.anchoredPosition3D = new Vector3(size.x * 0.5f - 14f, size.y * 0.5f - 14f, -4f);
                remRt.sizeDelta = new Vector2(20f, 20f);

                var remImg = removeGo.AddComponent<Image>();
                remImg.color = VisionOsGlassStyle.ErrorContainerRed;
                remImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                    visionOsGlassShader, 20f, 20f, 10f, 1.0f, 0.72f, rimColor: VisionOsGlassStyle.ErrorRed);

                var remBtn = removeGo.AddComponent<Button>();
                remBtn.targetGraphic = remImg;
                var remCol = removeGo.AddComponent<BoxCollider>();
                remCol.size = new Vector3(30f, 30f, 10f);
                removeGo.AddComponent<SpatialUiInteractable>().Configure(zLift: -8f, scaleOnHover: 1.14f);
                CreateSpatialIcon("RemoveIcon", removeGo.transform, SpatialIcon.Close, 10f, VisionOsGlassStyle.ErrorRed);

                int capturedSlot = customIndex;
                remBtn.onClick.AddListener(() => RemoveCustomBookmark(capturedSlot));
                removeGo.SetActive(false);
            }

            var slot = new BookmarkTileSlot
            {
                IsCustom = isCustom,
                CustomSlotIndex = customIndex,
                Label = label,
                Url = url,
                CardBg = cardBg,
                FaviconImage = favImg,
                IconWellBg = wellBg,
                FallbackGlyph = fallbackGlyph,
                TitleLabel = titleLbl,
                RemoveBtnGo = removeGo
            };

            btn.onClick.AddListener(() => OnBookmarkTileClicked(slot));
            return slot;
        }

        private void OnBookmarkTileClicked(BookmarkTileSlot slot)
        {
            if (slot == null) return;
            if (!string.IsNullOrWhiteSpace(slot.Url))
            {
                if (playerController != null && !playerController.IsBrowserMode)
                    playerController.ToggleBrowserMode();
                playerController?.BrowserBackend?.Navigate(slot.Url);
                CloseBookmarksMenu();
                return;
            }

            if (slot.IsCustom)
            {
                var browser = playerController?.BrowserBackend;
                string curUrl = browser != null ? browser.CurrentUrl : "";
                if (!string.IsNullOrWhiteSpace(curUrl) && !curUrl.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
                {
                    SaveCustomBookmarkToSlot(slot.CustomSlotIndex, curUrl);
                }
                else
                {
                    if (playerController != null && !playerController.IsBrowserMode)
                        playerController.ToggleBrowserMode();
                    CloseBookmarksMenu();
                    OpenKeyboard(KeyboardTarget.UrlBar);
                }
            }
        }

        private void OnToggleBookmarkCurrentSite()
        {
            var browser = playerController?.BrowserBackend;
            string curUrl = browser != null ? browser.CurrentUrl : "";
            if (string.IsNullOrWhiteSpace(curUrl) || curUrl.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
                return;

            int existingSlot = FindCustomBookmarkSlotByUrl(curUrl);
            if (existingSlot >= 0)
            {
                RemoveCustomBookmark(existingSlot);
                return;
            }

            int freeSlot = -1;
            for (int i = 0; i < UserPreferences.CustomBookmarkSlotCount; i++)
            {
                if (!UserPreferences.TryGetCustomBookmark(i, out _, out _))
                {
                    freeSlot = i;
                    break;
                }
            }
            if (freeSlot < 0)
                freeSlot = UserPreferences.CustomBookmarkSlotCount - 1;

            SaveCustomBookmarkToSlot(freeSlot, curUrl);
        }

        private void SaveCustomBookmarkToSlot(int slotIndex, string url)
        {
            string label = DeriveSiteLabel(url);
            UserPreferences.SetCustomBookmark(slotIndex, label, url);
            SpatialUiAudio.PlayToggle(transform.position, true);
            RefreshBookmarkGrid();
            RefreshBookmarkCurrentButton(url);
        }

        private void RemoveCustomBookmark(int slotIndex)
        {
            UserPreferences.ClearCustomBookmark(slotIndex);
            SpatialUiAudio.PlayToggle(transform.position, false);
            RefreshBookmarkGrid();
            var browser = playerController?.BrowserBackend;
            RefreshBookmarkCurrentButton(browser != null ? browser.CurrentUrl : "");
        }

        private int FindCustomBookmarkSlotByUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return -1;
            string normTarget = NormalizeBookmarkUrl(url);
            for (int i = 0; i < UserPreferences.CustomBookmarkSlotCount; i++)
            {
                if (UserPreferences.TryGetCustomBookmark(i, out _, out string savedUrl) &&
                    string.Equals(NormalizeBookmarkUrl(savedUrl), normTarget, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return -1;
        }

        private void RefreshBookmarkCurrentButton(string currentUrl)
        {
            if (_bookmarkCurrentBg == null || _bookmarkCurrentLabel == null)
                return;

            bool isSaved = FindCustomBookmarkSlotByUrl(currentUrl) >= 0;
            _bookmarkCurrentLabel.text = isSaved ? "Saved" : "+ Save";
            _bookmarkCurrentLabel.color = isSaved ? VisionOsGlassStyle.SecondaryGold : VisionOsGlassStyle.OnSurfaceText;
            _bookmarkCurrentBg.color = isSaved ? VisionOsGlassStyle.SecondaryContainerGold : VisionOsGlassStyle.PillNeutralBg;
            _bookmarkCurrentBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                visionOsGlassShader, 78f, 44f, 22f, 1.25f, isSaved ? 0.86f : 0.64f,
                rimColor: isSaved ? VisionOsGlassStyle.GlassRimGold : VisionOsGlassStyle.GlassRimSoft);
        }

        private void RefreshBookmarkGrid()
        {
            int filledCustom = 0;
            for (int i = 0; i < _bookmarkTiles.Count; i++)
            {
                var slot = _bookmarkTiles[i];
                if (slot.IsCustom)
                {
                    if (UserPreferences.TryGetCustomBookmark(slot.CustomSlotIndex, out string savedLabel, out string savedUrl))
                    {
                        slot.Label = string.IsNullOrWhiteSpace(savedLabel) ? DeriveSiteLabel(savedUrl) : savedLabel;
                        slot.Url = savedUrl;
                        filledCustom++;
                    }
                    else
                    {
                        slot.Label = "";
                        slot.Url = "";
                    }
                }

                bool hasSite = !string.IsNullOrWhiteSpace(slot.Url);
                if (slot.RemoveBtnGo != null)
                    slot.RemoveBtnGo.SetActive(slot.IsCustom && hasSite);

                if (hasSite)
                {
                    slot.CardBg.color = VisionOsGlassStyle.SurfaceContainerBg;
                    slot.CardBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                        visionOsGlassShader, 160f, 82f, 20f, 1.25f, 0.68f, 0.14f, 0.010f, 0.10f,
                        slot.IsCustom ? VisionOsGlassStyle.GlassRimCyan : VisionOsGlassStyle.GlassRimSoft);
                    slot.TitleLabel.text = slot.Label;
                    slot.TitleLabel.color = VisionOsGlassStyle.OnSurfaceText;
                    slot.FallbackGlyph.text = string.IsNullOrEmpty(slot.Label) ? "•" : slot.Label.Substring(0, 1).ToUpperInvariant();
                    slot.FallbackGlyph.color = VisionOsGlassStyle.PrimaryCyan;

                    string host = ExtractHost(slot.Url);
                    if (!string.IsNullOrEmpty(host) && FaviconCache.TryGetValue(host, out Texture2D cachedTex) && cachedTex != null)
                    {
                        slot.FaviconImage.texture = cachedTex;
                        slot.FaviconImage.enabled = true;
                        slot.FallbackGlyph.gameObject.SetActive(false);
                    }
                    else
                    {
                        slot.FaviconImage.enabled = false;
                        slot.FallbackGlyph.gameObject.SetActive(true);
                        if (!string.IsNullOrEmpty(host) && !FaviconInFlight.Contains(host) && isActiveAndEnabled)
                            StartCoroutine(FetchFaviconCoroutine(host));
                    }
                }
                else
                {
                    slot.CardBg.color = VisionOsGlassStyle.SurfaceContainerLowestBg;
                    slot.CardBg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                        visionOsGlassShader, 160f, 82f, 20f, 1.0f, 0.42f, 0.08f, 0.006f, 0.05f,
                        VisionOsGlassStyle.OutlineVariantColor);
                    slot.FaviconImage.enabled = false;
                    slot.FallbackGlyph.gameObject.SetActive(true);
                    slot.FallbackGlyph.text = "+";
                    slot.FallbackGlyph.color = VisionOsGlassStyle.OnSurfaceVariantText;
                    slot.TitleLabel.text = "Add Current";
                    slot.TitleLabel.color = VisionOsGlassStyle.OnSurfaceVariantText;
                }
            }

            if (_bookmarkStatusLabel != null)
                _bookmarkStatusLabel.text = $"5 Built-in  •  {filledCustom}/{UserPreferences.CustomBookmarkSlotCount} Custom";
        }

        private IEnumerator FetchFaviconCoroutine(string host)
        {
            if (string.IsNullOrEmpty(host) || FaviconCache.ContainsKey(host) || FaviconInFlight.Contains(host))
                yield break;

            FaviconInFlight.Add(host);
            string primaryUrl = $"https://www.google.com/s2/favicons?sz=64&domain={UnityWebRequest.EscapeURL(host)}";
            Texture2D loaded = null;

            using (var req = UnityWebRequestTexture.GetTexture(primaryUrl, nonReadable: true))
            {
                req.timeout = 8;
                yield return req.SendWebRequest();
                if (req.result == UnityWebRequest.Result.Success)
                    loaded = DownloadHandlerTexture.GetContent(req);
            }

            if (loaded == null)
            {
                string fallbackUrl = $"https://{host}/favicon.ico";
                using (var req2 = UnityWebRequestTexture.GetTexture(fallbackUrl, nonReadable: true))
                {
                    req2.timeout = 6;
                    yield return req2.SendWebRequest();
                    if (req2.result == UnityWebRequest.Result.Success)
                        loaded = DownloadHandlerTexture.GetContent(req2);
                }
            }

            FaviconInFlight.Remove(host);
            if (loaded != null)
            {
                loaded.wrapMode = TextureWrapMode.Clamp;
                loaded.filterMode = FilterMode.Bilinear;
                FaviconCache[host] = loaded;
                ApplyCachedFaviconToTiles(host, loaded);
            }
        }

        private void ApplyCachedFaviconToTiles(string host, Texture2D tex)
        {
            for (int i = 0; i < _bookmarkTiles.Count; i++)
            {
                var slot = _bookmarkTiles[i];
                if (string.IsNullOrWhiteSpace(slot.Url)) continue;
                if (string.Equals(ExtractHost(slot.Url), host, StringComparison.OrdinalIgnoreCase))
                {
                    slot.FaviconImage.texture = tex;
                    slot.FaviconImage.enabled = true;
                    if (slot.FallbackGlyph != null)
                        slot.FallbackGlyph.gameObject.SetActive(false);
                }
            }
        }

        private static string ExtractHost(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "";
            string trimmed = url.Trim();
            if (!trimmed.Contains("://"))
                trimmed = "https://" + trimmed;
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri uri) && !string.IsNullOrWhiteSpace(uri.Host))
                return uri.Host;
            return "";
        }

        private static string DeriveSiteLabel(string url)
        {
            string host = ExtractHost(url);
            if (string.IsNullOrEmpty(host)) return "Website";
            if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
                host = host.Substring(4);
            if (host.StartsWith("m.", StringComparison.OrdinalIgnoreCase))
                host = host.Substring(2);
            int dot = host.IndexOf('.');
            string core = dot > 0 ? host.Substring(0, dot) : host;
            if (string.IsNullOrEmpty(core)) return host;
            return char.ToUpperInvariant(core[0]) + (core.Length > 1 ? core.Substring(1) : "");
        }

        private static string NormalizeBookmarkUrl(string url)
        {
            return (url ?? "").Trim().TrimEnd('/');
        }

        private void BuildKeyboardUi()
        {
            TMP_FontAsset uiFont = ResolveSdfFont();
            if (visionOsGlassShader == null)
                visionOsGlassShader = Shader.Find(VisionOsGlassStyle.ShaderName);

            const float keyboardScale = 0.00068f;
            _keyboardCanvasGo = new GameObject("BrowserVRKeyboard_Canvas");
            _keyboardCanvasGo.transform.SetParent(transform, false);
            _keyboardCanvasGo.transform.localScale = Vector3.one * keyboardScale;
            if (worldCamera != null)
            {
                PositionPanelsInFrontOfHead(worldCamera.transform, includeKeyboard: true);
            }
            else
            {
                _keyboardCanvasGo.transform.position = new Vector3(0f, 1.17f, 0.92f);
                _keyboardCanvasGo.transform.rotation = Quaternion.identity;
            }

            var canvas = _keyboardCanvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = worldCamera;
            var kbScaler = _keyboardCanvasGo.AddComponent<CanvasScaler>();
            kbScaler.dynamicPixelsPerUnit = 2f;
            kbScaler.referencePixelsPerUnit = 100f;
            _keyboardCanvasGo.AddComponent<GraphicRaycaster>();

            var rt = _keyboardCanvasGo.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(1040f, 428f);

            // Borderless floating VR keyboard (no main slab background card)
            _keyboardCanvasGo.AddComponent<SpatialSpringReveal>();
            var kbMovable = _keyboardCanvasGo.AddComponent<MovableHudPanel>();
            kbMovable.SetBaseScale(keyboardScale);

            // Header label
            _keyboardHeaderText = CreateUiText("KbHeader", _keyboardCanvasGo.transform, uiFont,
                "URL / Search", 20f, new Vector2(-120f, 184f), new Vector2(700f, 32f), TextAlignmentOptions.MidlineLeft);

            // Input preview glass capsule
            var previewGo = new GameObject("InputPreviewBg");
            previewGo.transform.SetParent(_keyboardCanvasGo.transform, false);
            var previewRt = previewGo.AddComponent<RectTransform>();
            previewRt.anchoredPosition = new Vector2(-120f, 140f);
            previewRt.sizeDelta = new Vector2(720f, 44f);
            var previewImg = previewGo.AddComponent<Image>();
            previewImg.color = VisionOsGlassStyle.AddressBarBg;
            previewImg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(visionOsGlassShader, 720f, 44f, 20f, 1.4f, 0.45f, 0.15f, 0.012f, 0.10f);

            _keyboardInputPreview = CreateUiText("InputPreviewText", previewGo.transform, uiFont,
                "|", 21f, new Vector2(14f, 0f), new Vector2(692f, 38f), TextAlignmentOptions.MidlineLeft);

            // Clear + Go + Close on top-right
            var clearBtn = CreateUiButton("KbClear", _keyboardCanvasGo.transform, uiFont, "Clear",
                new Vector2(292f, 140f), new Vector2(86f, 44f), 18f, VisionOsGlassStyle.PillInactiveDarkBg, out _);
            clearBtn.onClick.AddListener(PressKeyboardClear);

            var goBtn = CreateUiButton("KbGo", _keyboardCanvasGo.transform, uiFont, "Go",
                new Vector2(386f, 140f), new Vector2(88f, 44f), 19f, VisionOsGlassStyle.PrimaryContainerCyan, out TMP_Text goLbl);
            goLbl.color = VisionOsGlassStyle.OnPrimaryContainer;
            goLbl.fontStyle = FontStyles.Bold;
            goBtn.onClick.AddListener(PressKeyboardSubmit);

            var closeBtn = CreateUiButton("KbClose", _keyboardCanvasGo.transform, uiFont, "",
                new Vector2(466f, 140f), new Vector2(54f, 44f), 18f, VisionOsGlassStyle.PillDangerBg, out _);
            CreateSpatialIcon("KbCloseIcon", closeBtn.transform, SpatialIcon.Close, 18f, VisionOsGlassStyle.ErrorRed);
            closeBtn.onClick.AddListener(CloseKeyboard);

            // Key Rows (QWERTY + Symbols layer for URLs, logins, and search)
            string[] row0 = { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "/", ":" };
            string[] row0Sym = { "!", "@", "#", "$", "%", "^", "&", "*", "(", ")", "_", "+", "=" };
            string[] row1 = { "q", "w", "e", "r", "t", "y", "u", "i", "o", "p" };
            string[] row1Sym = { "[", "]", "{", "}", "\\", "|", "~", "`", "<", ">" };
            string[] row2 = { "a", "s", "d", "f", "g", "h", "j", "k", "l", "." };
            string[] row2Sym = { ";", ":", "'", "\"", ",", ".", "?", "!", "/", "-" };
            string[] row3 = { "z", "x", "c", "v", "b", "n", "m", "_", "?" };
            string[] row3Sym = { "@", "#", "$", "&", "*", "(", ")", ",", "." };

            BuildKeyRow(uiFont, row0, row0Sym, 76f, 68f, 52f, 74f, isAlpha: false);
            BuildKeyRow(uiFont, row1, row1Sym, 16f, 78f, 52f, 86f, isAlpha: true);
            BuildKeyRow(uiFont, row2, row2Sym, -44f, 78f, 52f, 86f, isAlpha: true);

            // Row 3 with Shift on left and Bksp on right
            var shiftBtn = CreateUiButton("Key_Shift", _keyboardCanvasGo.transform, uiFont, "Shift",
                new Vector2(-438f, -104f), new Vector2(106f, 52f), 18f, VisionOsGlassStyle.PillActiveBlueBg, out _shiftLabel);
            shiftBtn.onClick.AddListener(ToggleShift);

            BuildKeyRow(uiFont, row3, row3Sym, -104f, 74f, 52f, 82f, isAlpha: true, xOffset: 0f);

            var bkspBtn = CreateUiButton("Key_Bksp", _keyboardCanvasGo.transform, uiFont, "Bksp",
                new Vector2(438f, -104f), new Vector2(106f, 52f), 18f, VisionOsGlassStyle.PillDangerBg, out _);
            bkspBtn.onClick.AddListener(PressKeyboardBackspace);

            // Bottom Row: !@#, .com, Space, Enter
            var symBtn = CreateUiButton("Key_Symbols", _keyboardCanvasGo.transform, uiFont, "!@#",
                new Vector2(-416f, -166f), new Vector2(110f, 50f), 18f, VisionOsGlassStyle.PillActiveBlueBg, out _symbolsLabel);
            symBtn.onClick.AddListener(ToggleSymbols);

            var comBtn = CreateUiButton("Key_Com", _keyboardCanvasGo.transform, uiFont, ".com",
                new Vector2(-294f, -166f), new Vector2(114f, 50f), 18f, VisionOsGlassStyle.PillNeutralBg, out _);
            comBtn.onClick.AddListener(() => AppendKeyboardText(".com"));

            var spaceBtn = CreateUiButton("Key_Space", _keyboardCanvasGo.transform, uiFont, "Space",
                new Vector2(20f, -166f), new Vector2(468f, 50f), 20f, VisionOsGlassStyle.PillNeutralBg, out _);
            spaceBtn.onClick.AddListener(() => AppendKeyboardText(" "));

            var enterBtn = CreateUiButton("Key_Enter", _keyboardCanvasGo.transform, uiFont, "Go",
                new Vector2(368f, -166f), new Vector2(204f, 50f), 19f, VisionOsGlassStyle.PrimaryContainerCyan, out TMP_Text enterLbl);
            enterLbl.color = VisionOsGlassStyle.OnPrimaryContainer;
            enterLbl.fontStyle = FontStyles.Bold;
            enterBtn.onClick.AddListener(PressKeyboardSubmit);
        }

        private void BuildKeyRow(TMP_FontAsset font, string[] keys, string[] symbols, float y, float keyW, float keyH, float spacing, bool isAlpha, float xOffset = 0f)
        {
            float totalSpan = (keys.Length - 1) * spacing;
            float startX = -totalSpan * 0.5f + xOffset;

            for (int i = 0; i < keys.Length; i++)
            {
                string lower = keys[i];
                string upper = isAlpha ? lower.ToUpperInvariant() : lower;
                string sym = (symbols != null && i < symbols.Length) ? symbols[i] : lower;
                float x = startX + i * spacing;

                var btn = CreateUiButton($"Key_{lower}", _keyboardCanvasGo.transform, font, lower,
                    new Vector2(x, y), new Vector2(keyW, keyH), 22f, VisionOsGlassStyle.PillNeutralBg, out var lbl);

                _dynamicKeys.Add((btn, lbl, lower, upper, sym));
                btn.onClick.AddListener(() =>
                {
                    if (_symbolsActive)
                    {
                        AppendKeyboardText(sym);
                    }
                    else
                    {
                        AppendKeyboardText(_shiftActive ? upper : lower);
                        if (_shiftActive && isAlpha)
                            ToggleShift();
                    }
                });
            }
        }

        private static TMP_Text CreateUiText(string name, Transform parent, TMP_FontAsset font, string text, float fontSize,
            Vector2 anchoredPos, Vector2 size, TextAlignmentOptions align)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;
            var uiText = go.AddComponent<TextMeshProUGUI>();
            if (font != null)
                uiText.font = font;
            uiText.text = text;
            uiText.fontSize = fontSize;
            uiText.alignment = align;
            uiText.color = VisionOsGlassStyle.PrimaryTextColor;
            uiText.textWrappingMode = TextWrappingModes.NoWrap;
            uiText.overflowMode = TextOverflowModes.Overflow;
            uiText.extraPadding = true;
            uiText.raycastTarget = false;
            VisionOsGlassStyle.ApplyCrispTypography(uiText);
            return uiText;
        }

        private static Image CreateSpatialIcon(string name, Transform parent, SpatialIcon icon, float sizePx, Color color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = new Vector2(sizePx, sizePx);
            var img = go.AddComponent<Image>();
            img.sprite = VisionOsGlassStyle.GetIconSprite(icon);
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        private Button CreateUiButton(string name, Transform parent, TMP_FontAsset font, string label,
            Vector2 anchoredPos, Vector2 size, float fontSize, Color bgColor, out TMP_Text labelText)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition3D = new Vector3(anchoredPos.x, anchoredPos.y, -4f);
            rt.sizeDelta = size;

            var img = go.AddComponent<Image>();
            img.color = bgColor;
            float radius = Mathf.Min(size.y * 0.50f, 22f);
            Color rim = bgColor == VisionOsGlassStyle.PrimaryContainerCyan
                ? VisionOsGlassStyle.GlassRimCyan
                : VisionOsGlassStyle.GlassRimSoft;
            img.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                visionOsGlassShader, size.x, size.y, radius, 1.25f, 0.68f, 0.14f, 0.010f, 0.10f, rim);

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;

            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(size.x + 6f, size.y + 6f, 8f);
            go.AddComponent<SpatialUiInteractable>().Configure(zLift: -13f, scaleOnHover: 1.055f);

            labelText = CreateUiText("Label", go.transform, font, label, fontSize, Vector2.zero, size, TextAlignmentOptions.Center);
            return btn;
        }
    }
}
