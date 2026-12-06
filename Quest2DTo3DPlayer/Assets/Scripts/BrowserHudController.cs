using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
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
        private GameObject _keyboardCanvasGo;
        private CinemaHudController _cinemaHud;
        private bool _isAttachedToDock;

        private TMP_Text _urlBarText;
        private TMP_Text _backLabel;
        private TMP_Text _forwardLabel;
        private TMP_Text _fullscreenLabel;
        private TMP_Text _desktopLabel;
        private TMP_Text _stereoToggleLabel;
        private Image _stereoToggleBg;
        private Image _progressFill;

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

        private static readonly (string label, string url)[] QuickBookmarks =
        {
            ("YouTube", "https://www.youtube.com"),
            ("Vimeo", "https://vimeo.com/watch"),
            ("Twitch", "https://www.twitch.tv"),
            ("Google", "https://www.google.com"),
            ("Wikipedia", "https://en.wikipedia.org")
        };

        private void Awake()
        {
            if (playerController == null)
                playerController = FindAnyObjectByType<Quest2DTo3DPlayerController>();
            if (worldCamera == null)
                worldCamera = Camera.main;
            _cinemaHud = FindAnyObjectByType<CinemaHudController>();

            BuildToolbarUi();
            BuildKeyboardUi();
            SetBrowserUiVisible(false);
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
                _toolbarCanvasGo.transform.rotation = yawRot * Quaternion.Euler(10f, 0f, 0f);
                _toolbarCanvasGo.GetComponent<MovableHudPanel>()?.ResolveCollisions(head);
            }
            if (includeKeyboard && _keyboardCanvasGo != null)
            {
                // Float keyboard comfortably within close arm's reach, clear of the Cinema Dock & attached Browser Bar
                _keyboardCanvasGo.transform.position = head.position + flatFwd * 0.92f + Vector3.up * -0.16f;
                _keyboardCanvasGo.transform.rotation = yawRot * Quaternion.Euler(16f, 0f, 0f);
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

            if (_backLabel != null)
                _backLabel.color = browser.CanGoBack || browser.IsFullscreenVideo ? Color.white : new Color(0.55f, 0.58f, 0.65f, 1f);
            if (_forwardLabel != null)
                _forwardLabel.color = browser.CanGoForward ? Color.white : new Color(0.55f, 0.58f, 0.65f, 1f);
            if (_fullscreenLabel != null)
                _fullscreenLabel.text = browser.IsFullscreenVideo ? "Exit Full" : "Full Vid";
            if (_desktopLabel != null)
                _desktopLabel.text = browser.IsDesktopMode ? "Desktop" : "Mobile";

            if (_stereoToggleLabel != null && playerController != null)
            {
                bool is3D = playerController.CurrentViewMode != StereoViewMode.VR_Flat_2D;
                _stereoToggleLabel.text = is3D ? "3D: ON" : "2D Flat";
                if (_stereoToggleBg != null)
                {
                    _stereoToggleBg.color = is3D
                        ? VisionOsGlassStyle.PillActiveTealBg
                        : VisionOsGlassStyle.PillAmberBg;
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
                _keyboardCanvasGo.SetActive(true);
        }

        private void CloseKeyboard()
        {
            _keyboardTarget = KeyboardTarget.None;
            _wasWebInputFocused = false;
            playerController?.BrowserBackend?.ClearTextInputFocus();
            if (_keyboardCanvasGo != null)
                _keyboardCanvasGo.SetActive(false);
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

            RectTransform rt;
            if (_isAttachedToDock)
            {
                // Attach directly above the main Cinema Dock so both move together as one unified floating console!
                _toolbarCanvasGo.transform.SetParent(_cinemaHud.transform, false);
                rt = _toolbarCanvasGo.AddComponent<RectTransform>();
                rt.anchoredPosition = new Vector2(0f, 150f);
                rt.sizeDelta = new Vector2(900f, 134f);

                var dockCol = _toolbarCanvasGo.AddComponent<BoxCollider>();
                dockCol.center = new Vector3(0f, 0f, 2f);
                dockCol.size = new Vector3(900f, 134f, 4f);
            }
            else
            {
                _toolbarCanvasGo.transform.SetParent(transform, false);
                _toolbarCanvasGo.transform.localScale = Vector3.one * 0.00095f;
                if (worldCamera != null)
                {
                    PositionPanelsInFrontOfHead(worldCamera.transform, includeKeyboard: false);
                }
                else
                {
                    _toolbarCanvasGo.transform.position = new Vector3(0f, 1.18f, 1.05f);
                    _toolbarCanvasGo.transform.rotation = Quaternion.Euler(14f, 0f, 0f);
                }

                var canvas = _toolbarCanvasGo.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                canvas.worldCamera = worldCamera;
                var scaler = _toolbarCanvasGo.AddComponent<CanvasScaler>();
                scaler.dynamicPixelsPerUnit = 2f;
                scaler.referencePixelsPerUnit = 100f;
                _toolbarCanvasGo.AddComponent<GraphicRaycaster>();

                rt = _toolbarCanvasGo.GetComponent<RectTransform>();
                rt.sizeDelta = new Vector2(900f, 134f);
                _toolbarCanvasGo.AddComponent<MovableHudPanel>();
            }

            var bg = _toolbarCanvasGo.AddComponent<Image>();
            bg.color = VisionOsGlassStyle.PanelGlassBg;
            bg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(visionOsGlassShader, 900f, 134f, 30f, 1.35f, 0.58f, 0.10f, 0.008f, 0.08f);

            // Thin luminous loading progress bar inset smoothly inside top edge
            var progBg = new GameObject("LoadProgressBar");
            progBg.transform.SetParent(_toolbarCanvasGo.transform, false);
            var progBgRt = progBg.AddComponent<RectTransform>();
            progBgRt.anchorMin = new Vector2(0.03f, 1f);
            progBgRt.anchorMax = new Vector2(0.97f, 1f);
            progBgRt.pivot = new Vector2(0.5f, 1f);
            progBgRt.anchoredPosition = new Vector2(0f, -4f);
            progBgRt.sizeDelta = new Vector2(0f, 4f);
            progBg.AddComponent<Image>().color = VisionOsGlassStyle.SliderTrackBg;

            var progFillGo = new GameObject("Fill");
            progFillGo.transform.SetParent(progBg.transform, false);
            var progFillRt = progFillGo.AddComponent<RectTransform>();
            progFillRt.anchorMin = Vector2.zero;
            progFillRt.anchorMax = new Vector2(0f, 1f);
            progFillRt.sizeDelta = Vector2.zero;
            _progressFill = progFillGo.AddComponent<Image>();
            _progressFill.color = VisionOsGlassStyle.SliderFillBg;

            // Row 1 (y = +28): Back, Fwd, Reload, Home, Address Bar, Keys, Full, Close (fits cleanly inside 900px)
            var backBtn = CreateUiButton("BackBtn", _toolbarCanvasGo.transform, uiFont, "<",
                new Vector2(-406f, 28f), new Vector2(46f, 44f), 22f, VisionOsGlassStyle.PillNeutralBg, out _backLabel);
            backBtn.onClick.AddListener(() => playerController?.BrowserBackend?.GoBack());

            var fwdBtn = CreateUiButton("ForwardBtn", _toolbarCanvasGo.transform, uiFont, ">",
                new Vector2(-354f, 28f), new Vector2(46f, 44f), 22f, VisionOsGlassStyle.PillNeutralBg, out _forwardLabel);
            fwdBtn.onClick.AddListener(() => playerController?.BrowserBackend?.GoForward());

            var reloadBtn = CreateUiButton("ReloadBtn", _toolbarCanvasGo.transform, uiFont, "Reload",
                new Vector2(-288f, 28f), new Vector2(74f, 44f), 17f, VisionOsGlassStyle.PillNeutralBg, out _);
            reloadBtn.onClick.AddListener(() => playerController?.BrowserBackend?.Reload());

            var homeBtn = CreateUiButton("HomeBtn", _toolbarCanvasGo.transform, uiFont, "Home",
                new Vector2(-210f, 28f), new Vector2(70f, 44f), 17f, VisionOsGlassStyle.PillNeutralBg, out _);
            homeBtn.onClick.AddListener(() =>
            {
                if (playerController != null && playerController.BrowserBackend != null)
                    playerController.BrowserBackend.Navigate(playerController.BrowserHomeUrl);
            });

            // Clickable visionOS frosted Address / Search capsule
            var urlBtn = CreateUiButton("AddressBarBtn", _toolbarCanvasGo.transform, uiFont, "https://www.youtube.com",
                new Vector2(14f, 28f), new Vector2(364f, 44f), 17f, VisionOsGlassStyle.AddressBarBg, out _urlBarText);
            _urlBarText.alignment = TextAlignmentOptions.MidlineLeft;
            _urlBarText.overflowMode = TextOverflowModes.Ellipsis;
            _urlBarText.rectTransform.anchoredPosition = new Vector2(14f, 0f);
            _urlBarText.rectTransform.sizeDelta = new Vector2(336f, 40f);
            urlBtn.onClick.AddListener(() => OpenKeyboard(KeyboardTarget.UrlBar));

            var typeBtn = CreateUiButton("TypeInPageBtn", _toolbarCanvasGo.transform, uiFont, "Keys",
                new Vector2(238f, 28f), new Vector2(72f, 44f), 17f, VisionOsGlassStyle.PillActiveBlueBg, out _);
            typeBtn.onClick.AddListener(() =>
            {
                if (_keyboardTarget == KeyboardTarget.PageInput)
                    CloseKeyboard();
                else
                    OpenKeyboard(KeyboardTarget.PageInput);
            });

            var fullBtn = CreateUiButton("FullscreenVidBtn", _toolbarCanvasGo.transform, uiFont, "Full",
                new Vector2(316f, 28f), new Vector2(72f, 44f), 17f, VisionOsGlassStyle.PillActiveBlueBg, out _fullscreenLabel);
            fullBtn.onClick.AddListener(() => playerController?.BrowserBackend?.ToggleFullscreenVideo());

            var exitBtn = CreateUiButton("CloseBrowserBtn", _toolbarCanvasGo.transform, uiFont, "X",
                new Vector2(394f, 28f), new Vector2(50f, 44f), 20f, VisionOsGlassStyle.PillDangerBg, out _);
            exitBtn.onClick.AddListener(() => playerController?.ExitBrowserMode());

            // Row 2 (y = -30): Quick Bookmark Chips + Desktop/Mobile + Scroll Up/Down (fits cleanly inside 900px)
            float xCursor = -376f;
            foreach (var bm in QuickBookmarks)
            {
                string targetUrl = bm.url;
                var bmBtn = CreateUiButton($"Bookmark_{bm.label}", _toolbarCanvasGo.transform, uiFont, bm.label,
                    new Vector2(xCursor, -30f), new Vector2(104f, 40f), 17f, VisionOsGlassStyle.PillInactiveDarkBg, out _);
                bmBtn.onClick.AddListener(() => playerController?.BrowserBackend?.Navigate(targetUrl));
                xCursor += 112f;
            }

            var deskBtn = CreateUiButton("DesktopModeBtn", _toolbarCanvasGo.transform, uiFont, "Desktop",
                new Vector2(184f, -30f), new Vector2(94f, 40f), 17f, VisionOsGlassStyle.PillNeutralBg, out _desktopLabel);
            deskBtn.onClick.AddListener(() =>
            {
                var browser = playerController?.BrowserBackend;
                if (browser != null)
                    browser.SetDesktopMode(!browser.IsDesktopMode);
                RefreshToolbarState();
            });

            var scrollUpBtn = CreateUiButton("ScrollUpBtn", _toolbarCanvasGo.transform, uiFont, "Up",
                new Vector2(282f, -30f), new Vector2(86f, 40f), 17f, VisionOsGlassStyle.PillNeutralBg, out _);
            scrollUpBtn.onClick.AddListener(() => playerController?.BrowserBackend?.SendScroll(new Vector2(0.5f, 0.5f), 0f, 3.0f));

            var scrollDownBtn = CreateUiButton("ScrollDownBtn", _toolbarCanvasGo.transform, uiFont, "Down",
                new Vector2(374f, -30f), new Vector2(86f, 40f), 17f, VisionOsGlassStyle.PillNeutralBg, out _);
            scrollDownBtn.onClick.AddListener(() => playerController?.BrowserBackend?.SendScroll(new Vector2(0.5f, 0.5f), 0f, -3.0f));
        }

        private void BuildKeyboardUi()
        {
            TMP_FontAsset uiFont = ResolveSdfFont();
            if (visionOsGlassShader == null)
                visionOsGlassShader = Shader.Find(VisionOsGlassStyle.ShaderName);

            _keyboardCanvasGo = new GameObject("BrowserVRKeyboard_Canvas");
            _keyboardCanvasGo.transform.SetParent(transform, false);
            _keyboardCanvasGo.transform.localScale = Vector3.one * 0.00092f;
            if (worldCamera != null)
            {
                PositionPanelsInFrontOfHead(worldCamera.transform, includeKeyboard: true);
            }
            else
            {
                _keyboardCanvasGo.transform.position = new Vector3(0f, 1.17f, 0.92f);
                _keyboardCanvasGo.transform.rotation = Quaternion.Euler(16f, 0f, 0f);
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

            var bg = _keyboardCanvasGo.AddComponent<Image>();
            bg.color = VisionOsGlassStyle.PanelGlassBg;
            bg.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(visionOsGlassShader, 1040f, 428f, 32f, 1.35f, 0.58f, 0.10f, 0.008f, 0.08f);
            _keyboardCanvasGo.AddComponent<MovableHudPanel>();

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
                new Vector2(386f, 140f), new Vector2(88f, 44f), 20f, VisionOsGlassStyle.PillActiveTealBg, out _);
            goBtn.onClick.AddListener(PressKeyboardSubmit);

            var closeBtn = CreateUiButton("KbClose", _keyboardCanvasGo.transform, uiFont, "X",
                new Vector2(466f, 140f), new Vector2(56f, 44f), 20f, VisionOsGlassStyle.PillDangerBg, out _);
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

            var enterBtn = CreateUiButton("Key_Enter", _keyboardCanvasGo.transform, uiFont, "Enter / Go",
                new Vector2(368f, -166f), new Vector2(204f, 50f), 20f, VisionOsGlassStyle.PillActiveTealBg, out _);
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

        private Button CreateUiButton(string name, Transform parent, TMP_FontAsset font, string label,
            Vector2 anchoredPos, Vector2 size, float fontSize, Color bgColor, out TMP_Text labelText)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            var img = go.AddComponent<Image>();
            img.color = bgColor;
            float radius = Mathf.Min(size.y * 0.48f, 20f);
            img.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(visionOsGlassShader, size.x, size.y, radius, 1.5f);

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;

            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(size.x, size.y, 6f);

            labelText = CreateUiText("Label", go.transform, font, label, fontSize, Vector2.zero, size, TextAlignmentOptions.Center);
            return btn;
        }
    }
}
