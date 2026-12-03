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
    /// When running on Meta Quest OpenXR:
    ///   - Renders StereoViewSynthesis.shader Pass 2 (OffscreenEyeSynthesisPass) ONCE per video/depth frame
    ///     (24-60 FPS instead of 72-90 FPS) into dedicated high-res mipmapped Left/Right eye RenderTextures.
    ///   - Submits those eye textures directly to Meta Quest's hardware TimeWarp compositor as an Underlay
    ///     Quad (when flat) or Cylinder (when curved) Composition Layer with XR_FB_composition_layer_settings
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
        private bool _contentDirty = true;
        private bool _geometryDirty = true;
        private bool _lastModeWasStereo = true;
        private bool _lastLayerWasFlat = true;
        private float _activationRetryTimer;

#if XR_COMPOSITION_LAYERS
        private GameObject _layerGo;
        private CompositionLayer _compositionLayer;
        private TexturesExtension _texturesExtension;
        private QuestLayerSuperSamplingExtension _superSamplingExt;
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

        /// <summary>
        /// Marks the offscreen L/R stereo layer textures dirty so they are re-synthesized on the next LateUpdate.
        /// Call whenever a new video frame, depth frame, browser frame, or stereo slider parameter updates.
        /// </summary>
        public void MarkContentDirty()
        {
            _contentDirty = true;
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
            EnsureEyeRenderTextures(1280, 720);
            EnsureLayerGameObject();

            if (_compositionLayer == null || _texturesExtension == null)
                return;

            _layerGo.SetActive(true);
            _compositionLayer.enabled = true;
            IsHardwareLayerActive = true;
            _geometryDirty = true;
            _contentDirty = true;

            SyncPunchHoleMaterial();
            if (_screenRenderer != null && _punchHoleMaterial != null)
                _screenRenderer.sharedMaterial = _punchHoleMaterial;

            SyncLayerGeometry();
            RenderOffscreenEyesIfNeeded();

            Debug.Log($"[CinemaCompositionLayer] Activated native OpenXR Underlay Composition Layer ({ActiveEyeWidth}x{ActiveEyeHeight}, SuperSampling={QuestCompositionLayerSettingsFeature.IsExtensionAvailable}).");
#endif
        }

        private void DeactivateHardwareLayer()
        {
            IsHardwareLayerActive = false;
#if XR_COMPOSITION_LAYERS
            if (_layerGo != null)
                _layerGo.SetActive(false);
#endif
            if (_screenRenderer != null && _stereoMaterial != null)
                _screenRenderer.sharedMaterial = _stereoMaterial;
        }

#if XR_COMPOSITION_LAYERS
        private void EnsureLayerGameObject()
        {
            if (_layerGo != null && _compositionLayer != null && _texturesExtension != null)
                return;

            _layerGo = new GameObject("CinemaUnderlayCompositionLayer");
            _layerGo.transform.SetParent(transform, worldPositionStays: false);
            _layerGo.SetActive(false);

            _compositionLayer = _layerGo.AddComponent<CompositionLayer>();
            _compositionLayer.Order = underlayOrder;
            _lastLayerWasFlat = _curvedScreen == null || _curvedScreen.IsFlat;
            if (_lastLayerWasFlat)
                _compositionLayer.ChangeLayerDataType<QuadLayerData>();
            else
                _compositionLayer.ChangeLayerDataType<CylinderLayerData>();

            _texturesExtension = _layerGo.AddComponent<TexturesExtension>();
            _texturesExtension.sourceTexture = TexturesExtension.SourceTextureEnum.LocalTexture;
            _texturesExtension.CropToAspect = false;
            _texturesExtension.IsDynamic = true;
            _texturesExtension.MipMapMode = TexturesExtension.MipMapModeEnum.AutoGenerate;
            _texturesExtension.TargetEye = TexturesExtension.TargetEyeEnum.Individual;
            _texturesExtension.LeftTexture = _leftEyeRT;
            _texturesExtension.RightTexture = _rightEyeRT;

            _superSamplingExt = _layerGo.AddComponent<QuestLayerSuperSamplingExtension>();
            _superSamplingExt.EnableSuperSampling = true;
            _superSamplingExt.EnableSharpening = true;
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
            if (_texturesExtension != null)
            {
                _texturesExtension.LeftTexture = _leftEyeRT;
                _texturesExtension.RightTexture = _lastModeWasStereo ? _rightEyeRT : null;
            }
#endif
            _contentDirty = true;
        }

        private static RenderTexture CreateEyeRT(int width, int height, string rtName)
        {
            var rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8,
                useMipMap = true,
                autoGenerateMips = true,
                mipMapBias = 0f,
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
            if (_curvedScreen == null || _compositionLayer == null || _layerGo == null)
                return;

            bool isFlat = _curvedScreen.IsFlat;
            float baseRadius = _curvedScreen.BaseRadius;
            float baseWidth = _curvedScreen.BaseWidth;
            float baseHeight = _curvedScreen.BaseHeight;
            float aspectRatio = Mathf.Max(0.25f, _curvedScreen.AspectRatio);

            if (isFlat)
            {
                if (!(_compositionLayer.LayerData is QuadLayerData))
                    _compositionLayer.ChangeLayerDataType<QuadLayerData>();

                var quad = _compositionLayer.LayerData as QuadLayerData;
                if (quad != null)
                {
                    quad.ApplyTransformScale = true;
                    quad.Size = new Vector2(baseWidth, baseHeight);
                }

                // Matches CurvedCinemaScreen flat mesh: vertices lie on local Z = baseRadius
                _layerGo.transform.localPosition = new Vector3(0f, 0f, baseRadius);
                _layerGo.transform.localRotation = Quaternion.identity;
                _layerGo.transform.localScale = Vector3.one;
            }
            else
            {
                if (!(_compositionLayer.LayerData is CylinderLayerData))
                    _compositionLayer.ChangeLayerDataType<CylinderLayerData>();

                float baseArcRad = baseWidth / Mathf.Max(0.01f, baseRadius);
                float effectiveArcRad = Mathf.Clamp(baseArcRad * Mathf.Clamp01(_curvedScreen.Curvature), 0.01f, Mathf.PI * 1.95f);
                float curveRadius = baseWidth / effectiveArcRad;

                var cyl = _compositionLayer.LayerData as CylinderLayerData;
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
                _layerGo.transform.localPosition = new Vector3(0f, 0f, baseRadius - curveRadius);
                _layerGo.transform.localRotation = Quaternion.identity;
                _layerGo.transform.localScale = Vector3.one;
            }

            _lastLayerWasFlat = isFlat;
#endif
        }

        private void RenderOffscreenEyesIfNeeded()
        {
            if (!_contentDirty || _stereoMaterial == null)
                return;

            _contentDirty = false;

            Texture mainTex = _stereoMaterial.GetTexture(MainTexId);
            if (mainTex == null)
                return;

            int viewModeInt = Mathf.RoundToInt(_stereoMaterial.GetFloat(ViewModeId));
            // Modes 0 (VR_Stereo), 4 (VR_Native_SBS), 5 (VR_Native_OU) have distinct Left & Right eye images.
            // Modes 1 (SBS_Preview), 2 (Depth_Debug), 3 (Anaglyph), 6 (VR_Flat_2D) are identical for both eyes!
            bool isStereo = (viewModeInt == 0 || viewModeInt == 4 || viewModeInt == 5);

            // Preserve crisp native per-eye resolution (for Native SBS/OU, each half is one eye)
            int desiredW = mainTex.width;
            int desiredH = mainTex.height;
            if (viewModeInt == 4 && desiredW >= 640)
                desiredW = Mathf.Max(320, desiredW / 2);
            else if (viewModeInt == 5 && desiredH >= 360)
                desiredH = Mathf.Max(180, desiredH / 2);

            EnsureEyeRenderTextures(desiredW, desiredH);

#if XR_COMPOSITION_LAYERS
            if (_texturesExtension != null && isStereo != _lastModeWasStereo)
            {
                _lastModeWasStereo = isStereo;
                if (isStereo)
                {
                    _texturesExtension.TargetEye = TexturesExtension.TargetEyeEnum.Individual;
                    _texturesExtension.LeftTexture = _leftEyeRT;
                    _texturesExtension.RightTexture = _rightEyeRT;
                }
                else
                {
                    _texturesExtension.TargetEye = TexturesExtension.TargetEyeEnum.Both;
                    _texturesExtension.LeftTexture = _leftEyeRT;
                    _texturesExtension.RightTexture = null;
                }
            }
#endif

            // Ensure Pass 2 (OffscreenEyeSynthesisPass) exists before blitting
            int passIdx = _stereoMaterial.passCount > OffscreenEyeSynthesisPassIndex ? OffscreenEyeSynthesisPassIndex : 0;

            _stereoMaterial.SetFloat(OffscreenEyeSignId, -1.0f);
            Graphics.Blit(mainTex, _leftEyeRT, _stereoMaterial, passIdx);

            if (isStereo && _rightEyeRT != null)
            {
                _stereoMaterial.SetFloat(OffscreenEyeSignId, 1.0f);
                Graphics.Blit(mainTex, _rightEyeRT, _stereoMaterial, passIdx);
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
            if (_layerGo != null)
            {
                Destroy(_layerGo);
                _layerGo = null;
            }
#endif
        }
    }
}
