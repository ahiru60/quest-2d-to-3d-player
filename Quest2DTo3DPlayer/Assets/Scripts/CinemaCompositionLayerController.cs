using UnityEngine;
using UnityEngine.XR;
#if XR_COMPOSITION_LAYERS
using Unity.XR.CompositionLayers;
using Unity.XR.CompositionLayers.Extensions;
using Unity.XR.CompositionLayers.Layers;
using Unity.XR.CompositionLayers.Services;
using UnityEngine.XR.OpenXR.CompositionLayers;
#endif

namespace Quest2DTo3D
{
    /// <summary>
    /// NEX 3D-grade OpenXR Composition Layer Underlay controller for CurvedCinemaScreen.
    ///
    /// Uses TWO independent single-eye OpenXR Composition Layers (Left + Right via TargetEyeEnum.Left / Right)
    /// rather than Unity OpenXR 1.19's single-layer Individual stereo path. Each eye layer owns its own
    /// swapchain and QuestLayerSuperSamplingExtension, driven by OpenXRCustomLayerHandler's battle-tested
    /// async RequestRenderTextureId pipeline (eliminating one-eye freezes, swapchain phase flicker, and
    /// runtime stereo/mono downgrade bugs).
    ///
    /// When running on Meta Quest OpenXR:
    ///   - Renders StereoViewSynthesis.shader Pass 2 (OffscreenEyeSynthesisPass) ONCE per video/depth frame
    ///     (24-60 FPS instead of 72-90 FPS) into fixed-size Left/Right eye RenderTextures.
    ///   - Submits those eye textures directly to Meta Quest's hardware TimeWarp compositor as Underlay
    ///     Quad (when flat) or Cylinder (when curved) Composition Layers with XR_FB_composition_layer_settings
    ///     hardware SuperSampling & Sharpening.
    ///   - Switches the cinema screen MeshRenderer to Quest2DTo3D/UnderlayPunchHole so controllers, laser rays,
    ///     HUD panels, and analytical fwidth() rounded corners composite cleanly in front of the hardware layer.
    ///
    /// In the Unity Editor (or whenever native OpenXR Composition Layers are unavailable):
    ///   - Gracefully keeps the standard eye-buffer StereoViewSynthesis MeshRenderer active with zero overhead.
    /// </summary>
    [DisallowMultipleComponent]
    public class CinemaCompositionLayerController : MonoBehaviour
    {
        [Header("Composition Layer Settings")]
        [SerializeField] private bool enableCompositionLayer = true;
        [SerializeField] private int underlayOrder = -1;
        [SerializeField, Range(640, 2560)] private int maxEyeTextureWidth = 1920;
        [SerializeField, Range(360, 1440)] private int maxEyeTextureHeight = 1080;

        public bool IsHardwareLayerActive { get; private set; }
        public int ActiveEyeWidth => _leftEyeRT != null ? _leftEyeRT.width : 0;
        public int ActiveEyeHeight => _leftEyeRT != null ? _leftEyeRT.height : 0;
        public Texture SourceVideoTexture => _stereoMaterial != null ? _stereoMaterial.GetTexture(MainTexId) : null;

        private static readonly int OffscreenEyeSignId = Shader.PropertyToID("_OffscreenEyeSign");
        private static readonly int CornerRadiusId = Shader.PropertyToID("_CornerRadius");
        private static readonly int ScreenAspectId = Shader.PropertyToID("_ScreenAspect");
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int ViewModeId = Shader.PropertyToID("_ViewMode");

        private const int OffscreenEyeSynthesisPassIndex = 2;

        private CurvedCinemaScreen _curvedScreen;
        private MeshRenderer _screenRenderer;
        private Material _stereoMaterial;
        private Material _punchHoleMaterial;

        private RenderTexture _leftEyeRT;
        private RenderTexture _rightEyeRT;
        private RenderTexture _prevLeftEyeRT;
        private RenderTexture _currLeftEyeRT;
        private RenderTexture _prevRightEyeRT;
        private RenderTexture _currRightEyeRT;
        private VideoFrameSmoother _frameSmoother;
        private bool _contentDirty = true;
        private bool _newVideoFramePending;
        private float _pendingVideoFps = 30f;
        private bool _pendingSceneCut;
        private bool _geometryDirty = true;
        private bool _lastLayerWasFlat = true;
        private float _activationRetryTimer;

#if XR_COMPOSITION_LAYERS
        private GameObject _leftLayerGo;
        private CompositionLayer _leftCompositionLayer;
        private TexturesExtension _leftTexturesExt;
        private QuestLayerSuperSamplingExtension _leftSuperSamplingExt;

        private GameObject _rightLayerGo;
        private CompositionLayer _rightCompositionLayer;
        private TexturesExtension _rightTexturesExt;
        private QuestLayerSuperSamplingExtension _rightSuperSamplingExt;
#endif

        public void Initialize(CurvedCinemaScreen screen, MeshRenderer screenRenderer, Material stereoMaterial)
        {
            if (_curvedScreen != null)
                _curvedScreen.OnMeshRebuilt -= HandleScreenGeometryChanged;

            _curvedScreen = screen;
            _screenRenderer = screenRenderer;
            _stereoMaterial = stereoMaterial;

            if (_curvedScreen != null)
                _curvedScreen.OnMeshRebuilt += HandleScreenGeometryChanged;

            EnsurePunchHoleMaterial();
            _geometryDirty = true;
            _contentDirty = true;
            TryActivateOrDeactivateHardwareLayer();
        }

        public void SetStereoMaterial(Material stereoMaterial)
        {
            _stereoMaterial = stereoMaterial;
            _contentDirty = true;
        }

        public void SetFrameSmoother(VideoFrameSmoother smoother)
        {
            _frameSmoother = smoother;
        }

        /// <summary>
        /// Marks the offscreen L/R stereo layer textures dirty so they are re-synthesized on the next LateUpdate.
        /// Call whenever a depth frame, browser UI repaint, or stereo slider parameter updates.
        /// </summary>
        public void MarkContentDirty()
        {
            _contentDirty = true;
        }

        /// <summary>
        /// Marks a NEW decoded video RGB frame ready for stereo synthesis + motion-compensated frame smoothing.
        /// </summary>
        public void MarkVideoFrameDirty(float nominalVideoFps, bool forceSceneCut = false)
        {
            _newVideoFramePending = true;
            _pendingVideoFps = nominalVideoFps > 1f ? nominalVideoFps : 30f;
            if (forceSceneCut)
                _pendingSceneCut = true;
            _contentDirty = true;
        }

        /// <summary>
        /// Resets ping-pong motion history (call on video switch, seek, pause, or browse mode).
        /// </summary>
        public void ResetSmoothingHistory()
        {
            _newVideoFramePending = false;
            _pendingSceneCut = true;
            _frameSmoother?.ResetHistory();
        }

        /// <summary>
        /// Forces immediate re-check of hardware OpenXR layer state (e.g., if user toggles Composition Layers).
        /// </summary>
        public void SetEnabled(bool enabledState)
        {
            if (enableCompositionLayer == enabledState)
                return;
            enableCompositionLayer = enabledState;
            TryActivateOrDeactivateHardwareLayer();
        }

        private void HandleScreenGeometryChanged()
        {
            _geometryDirty = true;
        }

        private void EnsurePunchHoleMaterial()
        {
            if (_punchHoleMaterial != null)
                return;

            Shader punchShader = Shader.Find("Quest2DTo3D/UnderlayPunchHole");
            if (punchShader != null)
            {
                _punchHoleMaterial = new Material(punchShader)
                {
                    name = "CinemaUnderlayPunchHole_Runtime"
                };
            }
        }

        private bool IsNativeOpenXrProviderReady()
        {
#if XR_COMPOSITION_LAYERS && !UNITY_EDITOR
            if (!enableCompositionLayer || !XRSettings.isDeviceActive)
                return false;
            var mgr = CompositionLayerManager.Instance;
            return mgr != null && mgr.LayerProvider is OpenXRLayerProvider;
#else
            return false;
#endif
        }

        private void TryActivateOrDeactivateHardwareLayer()
        {
            bool shouldBeActive = IsNativeOpenXrProviderReady() && _curvedScreen != null && _screenRenderer != null && _stereoMaterial != null && _punchHoleMaterial != null;
            if (shouldBeActive == IsHardwareLayerActive)
                return;

            if (shouldBeActive)
            {
                ActivateHardwareLayer();
            }
            else
            {
                DeactivateHardwareLayer();
            }
        }

        private void ActivateHardwareLayer()
        {
#if XR_COMPOSITION_LAYERS
            // Allocate fixed-size stereo eye RTs ONCE and never destroy/resize them while OpenXR layers are active.
            // On Quest Android, 1280x720 matches the 720p Media3/Browser capture cap 1:1 (cutting StereoViewSynthesis
            // fillrate & OpenXR swapchain mipgen by ~36% vs 1600x900) while hardware SuperSampling keeps it crisp!
#if UNITY_ANDROID && !UNITY_EDITOR
            int eyeW = Mathf.Min(maxEyeTextureWidth, 1280);
            int eyeH = Mathf.Min(maxEyeTextureHeight, 720);
#else
            int eyeW = maxEyeTextureWidth;
            int eyeH = maxEyeTextureHeight;
#endif
            EnsureEyeRenderTextures(eyeW, eyeH);
            EnsureLayerGameObjects();

            if (_leftCompositionLayer == null || _rightCompositionLayer == null)
                return;

            _leftLayerGo.SetActive(true);
            _leftCompositionLayer.enabled = true;
            _rightLayerGo.SetActive(true);
            _rightCompositionLayer.enabled = true;

            IsHardwareLayerActive = true;
            _geometryDirty = true;
            _contentDirty = true;

            SyncPunchHoleMaterial();
            if (_screenRenderer != null && _punchHoleMaterial != null)
                _screenRenderer.sharedMaterial = _punchHoleMaterial;

            SyncLayerGeometry();
            RenderOffscreenEyesIfNeeded();

            Debug.Log($"[CinemaCompositionLayer] Activated dual-eye OpenXR Underlay Layers ({ActiveEyeWidth}x{ActiveEyeHeight}, SuperSampling={QuestCompositionLayerSettingsFeature.IsExtensionAvailable}).");
#endif
        }

        private void DeactivateHardwareLayer()
        {
            IsHardwareLayerActive = false;
#if XR_COMPOSITION_LAYERS
            if (_leftLayerGo != null)
                _leftLayerGo.SetActive(false);
            if (_rightLayerGo != null)
                _rightLayerGo.SetActive(false);
#endif
            if (_screenRenderer != null && _stereoMaterial != null)
                _screenRenderer.sharedMaterial = _stereoMaterial;
        }

#if XR_COMPOSITION_LAYERS
        private bool _useCylinderAlways;

        private void EnsureLayerGameObjects()
        {
            // Always use CylinderLayerData when XR_KHR_composition_layer_cylinder is supported (Meta Quest):
            // calling ChangeLayerDataType<CylinderLayerData>() at runtime on an active QuadLayer does NOT
            // trigger OpenXRCylinderLayer.CreateLayer(), so a Quad layer can never curve dynamically.
            // A CylinderLayer with min CentralAngle = 0.01 rad (~0.57 deg) is visually flat at curvature=0
            // and bends smoothly to full cinema curve in real time with zero swapchain teardown!
            _useCylinderAlways = UnityEngine.XR.OpenXR.OpenXRRuntime.IsExtensionEnabled("XR_KHR_composition_layer_cylinder");

            // CRITICAL: CompositionLayerManager requires UNIQUE Order values per layer!
            // If both Left and Right request Order = -1, the second layer collides in OccupiedLayers and gets
            // auto-reassigned to Order = +1 (OVERLAY), causing one eye to overlap the Beach & HUD!
            int rightOrder = Mathf.Min(underlayOrder, -1);
            int leftOrder = rightOrder - 1; // e.g. -2 and -1 (both strictly < 0 = Underlay!)

            if (_leftLayerGo == null)
            {
                CreateSingleEyeLayer(
                    "CinemaUnderlayLayer_Left",
                    TexturesExtension.TargetEyeEnum.Left,
                    leftOrder,
                    _leftEyeRT,
                    out _leftLayerGo,
                    out _leftCompositionLayer,
                    out _leftTexturesExt,
                    out _leftSuperSamplingExt);
            }

            if (_rightLayerGo == null)
            {
                CreateSingleEyeLayer(
                    "CinemaUnderlayLayer_Right",
                    TexturesExtension.TargetEyeEnum.Right,
                    rightOrder,
                    _rightEyeRT,
                    out _rightLayerGo,
                    out _rightCompositionLayer,
                    out _rightTexturesExt,
                    out _rightSuperSamplingExt);
            }
        }

        private void CreateSingleEyeLayer(
            string goName,
            TexturesExtension.TargetEyeEnum targetEye,
            int layerOrder,
            RenderTexture eyeTexture,
            out GameObject layerGo,
            out CompositionLayer compLayer,
            out TexturesExtension texExt,
            out QuestLayerSuperSamplingExtension ssExt)
        {
            layerGo = new GameObject(goName);
            layerGo.transform.SetParent(transform, worldPositionStays: false);
            layerGo.SetActive(false);

            compLayer = layerGo.AddComponent<CompositionLayer>();
            compLayer.Order = layerOrder;
            if (_useCylinderAlways)
                compLayer.ChangeLayerDataType<CylinderLayerData>();
            else
                compLayer.ChangeLayerDataType<QuadLayerData>();

            texExt = layerGo.AddComponent<TexturesExtension>();
            texExt.sourceTexture = TexturesExtension.SourceTextureEnum.LocalTexture;
            texExt.CropToAspect = false;
            texExt.IsDynamic = true;
            // When Quest hardware SuperSampling (XR_FB_composition_layer_settings) is available, the compositor
            // handles anti-aliased filtering in hardware — skip AutoGenerate to save 2 swapchain mipmap passes/frame.
            texExt.MipMapMode = QuestCompositionLayerSettingsFeature.IsExtensionAvailable
                ? TexturesExtension.MipMapModeEnum.None
                : TexturesExtension.MipMapModeEnum.AutoGenerate;
            texExt.TargetEye = targetEye;
            // OpenXR single-eye layers (Left / Right) always read their texture from LeftTexture
            texExt.LeftTexture = eyeTexture;
            texExt.RightTexture = null;

            ssExt = layerGo.AddComponent<QuestLayerSuperSamplingExtension>();
            ssExt.EnableSuperSampling = true;
            ssExt.EnableSharpening = true;
        }
#endif

        private void EnsureEyeRenderTextures(int targetW, int targetH)
        {
            int w = Mathf.Clamp((targetW / 2) * 2, 320, maxEyeTextureWidth);
            int h = Mathf.Clamp((targetH / 2) * 2, 180, maxEyeTextureHeight);

            if (_leftEyeRT != null && _rightEyeRT != null && _leftEyeRT.width == w && _leftEyeRT.height == h)
                return;

            ReleaseEyeRenderTextures();

            _leftEyeRT = CreateEyeRT(w, h, "CinemaLayerEye_L");
            _rightEyeRT = CreateEyeRT(w, h, "CinemaLayerEye_R");

#if XR_COMPOSITION_LAYERS
            if (_leftTexturesExt != null)
            {
                _leftTexturesExt.TargetEye = TexturesExtension.TargetEyeEnum.Left;
                _leftTexturesExt.LeftTexture = _leftEyeRT;
            }
            if (_rightTexturesExt != null)
            {
                _rightTexturesExt.TargetEye = TexturesExtension.TargetEyeEnum.Right;
                _rightTexturesExt.LeftTexture = _rightEyeRT;
            }
#endif
            _contentDirty = true;
        }

        private static RenderTexture CreateEyeRT(int width, int height, string rtName)
        {
            // No mipmaps needed on the intermediate RT: OpenXR's MipMapMode.AutoGenerate blits mip 0
            // into the swapchain and generates hardware swapchain mipmaps directly (saves 2x 1080p mip chains!).
            var rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                filterMode = FilterMode.Bilinear,
                anisoLevel = 1,
                useMipMap = false,
                autoGenerateMips = false,
                wrapMode = TextureWrapMode.Clamp,
                name = $"{rtName}_{width}x{height}"
            };
            rt.Create();

            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            GL.Clear(false, true, Color.black);
            RenderTexture.active = prev;
            return rt;
        }

        private void ReleaseEyeRenderTextures()
        {
            if (_leftEyeRT != null)
            {
                _leftEyeRT.Release();
                Destroy(_leftEyeRT);
                _leftEyeRT = null;
            }
            if (_rightEyeRT != null)
            {
                _rightEyeRT.Release();
                Destroy(_rightEyeRT);
                _rightEyeRT = null;
            }
            ReleaseSmoothingEyeRenderTextures();
        }

        private void EnsureSmoothingEyeRenderTextures(int width, int height)
        {
            if (_prevLeftEyeRT != null && _currLeftEyeRT != null &&
                _prevRightEyeRT != null && _currRightEyeRT != null &&
                _currLeftEyeRT.width == width && _currLeftEyeRT.height == height)
                return;

            ReleaseSmoothingEyeRenderTextures();
            _prevLeftEyeRT = CreateEyeRT(width, height, "CinemaLayerEye_L_Prev");
            _currLeftEyeRT = CreateEyeRT(width, height, "CinemaLayerEye_L_Curr");
            _prevRightEyeRT = CreateEyeRT(width, height, "CinemaLayerEye_R_Prev");
            _currRightEyeRT = CreateEyeRT(width, height, "CinemaLayerEye_R_Curr");
            _frameSmoother?.ResetHistory();
        }

        private void ReleaseSmoothingEyeRenderTextures()
        {
            ReleaseSingleEyeRT(ref _prevLeftEyeRT);
            ReleaseSingleEyeRT(ref _currLeftEyeRT);
            ReleaseSingleEyeRT(ref _prevRightEyeRT);
            ReleaseSingleEyeRT(ref _currRightEyeRT);
        }

        private static void ReleaseSingleEyeRT(ref RenderTexture rt)
        {
            if (rt != null)
            {
                rt.Release();
                Destroy(rt);
                rt = null;
            }
        }

        private void LateUpdate()
        {
            // Periodically check for OpenXRLayerProvider startup (OpenXR session begins slightly after Awake)
            if (!IsHardwareLayerActive && enableCompositionLayer)
            {
                _activationRetryTimer += Time.unscaledDeltaTime;
                if (_activationRetryTimer >= 0.25f)
                {
                    _activationRetryTimer = 0f;
                    TryActivateOrDeactivateHardwareLayer();
                }
                return;
            }

            if (!IsHardwareLayerActive)
                return;

            if (!IsNativeOpenXrProviderReady())
            {
                DeactivateHardwareLayer();
                return;
            }

            if (_geometryDirty)
                SyncLayerGeometry();

            RenderOffscreenEyesIfNeeded();
        }

        private void SyncPunchHoleMaterial()
        {
            if (_punchHoleMaterial == null || _curvedScreen == null)
                return;
            _punchHoleMaterial.SetFloat(ScreenAspectId, Mathf.Max(0.25f, _curvedScreen.AspectRatio));
            _punchHoleMaterial.SetFloat(CornerRadiusId, Mathf.Clamp(_curvedScreen.CornerRadius, 0f, 0.25f));
        }

        private void SyncLayerGeometry()
        {
            _geometryDirty = false;
            SyncPunchHoleMaterial();

#if XR_COMPOSITION_LAYERS
            if (_curvedScreen == null)
                return;

            bool isFlat = _curvedScreen.IsFlat;
            SyncSingleEyeLayerGeometry(_leftLayerGo, _leftCompositionLayer, isFlat);
            SyncSingleEyeLayerGeometry(_rightLayerGo, _rightCompositionLayer, isFlat);
            _lastLayerWasFlat = isFlat;
#endif
        }

#if XR_COMPOSITION_LAYERS
        private void SyncSingleEyeLayerGeometry(GameObject layerGo, CompositionLayer compLayer, bool isFlat)
        {
            if (layerGo == null || compLayer == null || _curvedScreen == null)
                return;

            float baseRadius = _curvedScreen.BaseRadius;
            float baseWidth = _curvedScreen.BaseWidth;
            float baseHeight = _curvedScreen.BaseHeight;
            float aspectRatio = Mathf.Max(0.25f, _curvedScreen.AspectRatio);

            if (!_useCylinderAlways)
            {
                var quad = compLayer.LayerData as QuadLayerData;
                if (quad != null)
                {
                    quad.ApplyTransformScale = true;
                    quad.Size = new Vector2(baseWidth, baseHeight);
                }

                // Matches CurvedCinemaScreen flat mesh: vertices lie on local Z = baseRadius
                layerGo.transform.localPosition = new Vector3(0f, 0f, baseRadius);
                layerGo.transform.localRotation = Quaternion.identity;
                layerGo.transform.localScale = Vector3.one;
            }
            else
            {
                float baseArcRad = baseWidth / Mathf.Max(0.01f, baseRadius);
                // Min 0.01 rad (~0.57 deg across 5.3m = visually flat) when curvature=0, smoothly curving up to 100%!
                float effectiveArcRad = Mathf.Clamp(baseArcRad * Mathf.Clamp01(_curvedScreen.Curvature), 0.01f, Mathf.PI * 1.95f);
                float curveRadius = baseWidth / effectiveArcRad;

                var cyl = compLayer.LayerData as CylinderLayerData;
                if (cyl != null)
                {
                    cyl.ApplyTransformScale = true;
                    cyl.Radius = curveRadius;
                    cyl.CentralAngle = effectiveArcRad;
                    cyl.AspectRatio = aspectRatio;
                }

                // Matches CurvedCinemaScreen curved mesh:
                //   px = sin(angle) * curveRadius
                //   pz = (baseRadius - curveRadius) + cos(angle) * curveRadius
                layerGo.transform.localPosition = new Vector3(0f, 0f, baseRadius - curveRadius);
                layerGo.transform.localRotation = Quaternion.identity;
                layerGo.transform.localScale = Vector3.one;
            }
        }
#endif

        private void RenderOffscreenEyesIfNeeded()
        {
            if (_stereoMaterial == null)
                return;

            int viewModeInt = Mathf.RoundToInt(_stereoMaterial.GetFloat(ViewModeId));
            // Keep Depth_Debug (2) raw & unwarped so depth inspection is always exact
            bool useSmoothing = _frameSmoother != null
                && _frameSmoother.EnableMotionSmoothing
                && _frameSmoother.IsActiveForPlayback
                && viewModeInt != 2;

            if (!useSmoothing)
            {
                if (!_contentDirty)
                    return;

                _contentDirty = false;
                _newVideoFramePending = false;
                _pendingSceneCut = false;

                Texture directMainTex = _stereoMaterial.GetTexture(MainTexId);
                if (directMainTex == null)
                    return;

                if (_leftEyeRT == null || _rightEyeRT == null)
                    EnsureEyeRenderTextures(maxEyeTextureWidth, maxEyeTextureHeight);

                SynthesizeIntoEyePair(directMainTex, _leftEyeRT, _rightEyeRT);
                return;
            }

            // Motion-compensated smooth playback path:
            //   1. New video frame -> swap Prev/Curr eye pair, synthesize into Curr, compute 128x72 MV, present interpolated.
            //   2. Depth / slider update -> re-synthesize Curr only (preserve Prev + phase), present interpolated.
            //   3. Intermediate VR frame (or dropped video frame) -> ultra-fast 3-tap warp blit only (no stereo raymarch!).
            bool needNewVideo = _newVideoFramePending;
            bool needContentRefresh = _contentDirty;
            bool needIntermediate = !needNewVideo && !needContentRefresh && _frameSmoother.ShouldRenderIntermediateFrame();

            if (!needNewVideo && !needContentRefresh && !needIntermediate)
                return;

            Texture mainTex = _stereoMaterial.GetTexture(MainTexId);
            if (mainTex == null)
                return;

            if (_leftEyeRT == null || _rightEyeRT == null)
                EnsureEyeRenderTextures(maxEyeTextureWidth, maxEyeTextureHeight);

            EnsureSmoothingEyeRenderTextures(_leftEyeRT.width, _leftEyeRT.height);

            bool isStereo = (viewModeInt == 0 || viewModeInt == 4 || viewModeInt == 5);
            bool isNativePacked3D = (viewModeInt == 4 || viewModeInt == 5);

            if (needNewVideo)
            {
                _newVideoFramePending = false;
                _contentDirty = false;

                (_prevLeftEyeRT, _currLeftEyeRT) = (_currLeftEyeRT, _prevLeftEyeRT);
                (_prevRightEyeRT, _currRightEyeRT) = (_currRightEyeRT, _prevRightEyeRT);

                SynthesizeIntoEyePair(mainTex, _currLeftEyeRT, _currRightEyeRT);
                // Native SBS (4) / OU (5) pack two eyes into mainTex, so estimate motion in full-frame eye space (_currLeftEyeRT).
                // AI 2D-to-3D VR_Stereo (0) uses center-eye mainTex so L/R warping stays symmetric with zero binocular rivalry.
                Texture motionSourceTex = isNativePacked3D ? (Texture)_currLeftEyeRT : mainTex;
                bool canInterpolate = _frameSmoother.OnNewVideoFrame(motionSourceTex, _pendingVideoFps, _pendingSceneCut);
                _pendingSceneCut = false;

                if (canInterpolate)
                {
                    PresentInterpolatedEyes(isStereo);
                }
                else
                {
                    Graphics.CopyTexture(_currLeftEyeRT, _leftEyeRT);
                    Graphics.CopyTexture(_currRightEyeRT, _rightEyeRT);
                }
            }
            else if (needContentRefresh)
            {
                _contentDirty = false;
                SynthesizeIntoEyePair(mainTex, _currLeftEyeRT, _currRightEyeRT);

                if (_frameSmoother.IsReady)
                {
                    PresentInterpolatedEyes(isStereo);
                }
                else
                {
                    Graphics.CopyTexture(_currLeftEyeRT, _leftEyeRT);
                    Graphics.CopyTexture(_currRightEyeRT, _rightEyeRT);
                }
            }
            else if (needIntermediate)
            {
                PresentInterpolatedEyes(isStereo);
            }
        }

        private void SynthesizeIntoEyePair(Texture mainTex, RenderTexture leftTarget, RenderTexture rightTarget)
        {
            int viewModeInt = Mathf.RoundToInt(_stereoMaterial.GetFloat(ViewModeId));
            // Modes 0 (VR_Stereo), 4 (VR_Native_SBS), 5 (VR_Native_OU) have distinct Left & Right eye images.
            // Modes 1 (SBS_Preview), 2 (Depth_Debug), 3 (Anaglyph), 6 (VR_Flat_2D) are identical for both eyes!
            bool isStereo = (viewModeInt == 0 || viewModeInt == 4 || viewModeInt == 5);
            int passIdx = _stereoMaterial.passCount > OffscreenEyeSynthesisPassIndex ? OffscreenEyeSynthesisPassIndex : 0;

            RenderTexture prevActive = RenderTexture.active;
            try
            {
                _stereoMaterial.SetFloat(OffscreenEyeSignId, -1.0f);
                Graphics.Blit(mainTex, leftTarget, _stereoMaterial, passIdx);

                if (rightTarget != null)
                {
                    if (isStereo)
                    {
                        _stereoMaterial.SetFloat(OffscreenEyeSignId, 1.0f);
                        Graphics.Blit(mainTex, rightTarget, _stereoMaterial, passIdx);
                    }
                    else
                    {
                        // Identical 2D / preview frame for both eyes via zero-render-pass GPU copy
                        Graphics.CopyTexture(leftTarget, rightTarget);
                    }
                }
            }
            finally
            {
                RenderTexture.active = prevActive;
            }
        }

        private void PresentInterpolatedEyes(bool isStereo)
        {
            _frameSmoother.RenderInterpolated(_prevLeftEyeRT, _currLeftEyeRT, _leftEyeRT);
            if (_rightEyeRT != null)
            {
                if (isStereo)
                    _frameSmoother.RenderInterpolated(_prevRightEyeRT, _currRightEyeRT, _rightEyeRT);
                else
                    Graphics.CopyTexture(_leftEyeRT, _rightEyeRT);
            }
        }

        private void OnDisable()
        {
            DeactivateHardwareLayer();
        }

        private void OnDestroy()
        {
            if (_curvedScreen != null)
                _curvedScreen.OnMeshRebuilt -= HandleScreenGeometryChanged;

            DeactivateHardwareLayer();
            ReleaseEyeRenderTextures();

            if (_punchHoleMaterial != null)
            {
                Destroy(_punchHoleMaterial);
                _punchHoleMaterial = null;
            }
#if XR_COMPOSITION_LAYERS
            if (_leftLayerGo != null)
            {
                Destroy(_leftLayerGo);
                _leftLayerGo = null;
            }
            if (_rightLayerGo != null)
            {
                Destroy(_rightLayerGo);
                _rightLayerGo = null;
            }
#endif
        }
    }
}
