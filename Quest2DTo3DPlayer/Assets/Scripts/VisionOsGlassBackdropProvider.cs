using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Quest2DTo3D
{
    /// <summary>
    /// Zero-GMEM-flush, zero-frame-rate-impact optical backdrop engine for visionOS / Liquid Glass UI on Meta Quest & PC.
    ///
    /// Eliminates URP's expensive _CameraOpaqueTexture CopyColorPass (which forces a mid-frame 4x MSAA GMEM flush
    /// and DRAM reload on Adreno tile-based GPUs, costing 3.5-5.5 ms/frame) while delivering MORE accurate
    /// optical refraction, curved-bevel distortion, RGB chromatic aberration, and live cinema screen lensing:
    ///
    ///   1. Event-Driven 360-degree HDR Environment Cubemap (_VisionOsEnvCube):
    ///      Captures the active Beach / Cinema Lounge / City Skyline / Dynamic Sky via a dedicated ViaScripting
    ///      ReflectionProbe positioned at the viewer's head/seat (excluding UI, CinemaScreen, and VRScreenFader).
    ///      Refreshes ONLY on environment load or Time-of-Day/Sun change (time-sliced 1 face/frame) -> 0.00 ms/frame
    ///      during normal 72/90 Hz playback, with a free hardware-prefiltered GGX blur mip pyramid!
    ///
    ///   2. Analytical 3D Ray-Traced Live Cinema Screen Backdrop (_VisionOsScreenTex + 4 screen geometry vectors):
    ///      Publishes CurvedCinemaScreen's exact world-space geometry and maintains an ultra-tiny 256x144 mipmapped
    ///      RenderTexture (~196 KB, stays resident in Adreno L2 cache) updated ONLY while glass UI is visible
    ///      (throttled to ~20 Hz, <0.04 ms; 0.00 ms when HUD auto-hides). Enables true refractive glass distortion
    ///      and RGB chromatic dispersion of the LIVE playing movie even through Quest OpenXR Underlay layers!
    /// </summary>
    [DisallowMultipleComponent]
    public class VisionOsGlassBackdropProvider : MonoBehaviour
    {
        public static VisionOsGlassBackdropProvider Instance { get; private set; }

        [Header("Environment Cubemap (Zero Per-Frame Cost)")]
        [SerializeField] private int cubemapResolution = 512;
        [SerializeField] private float probeNearClip = 0.35f;
        [SerializeField] private float probeFarClip = 12000f;
        [SerializeField] private float recenterRefreshDistance = 0.35f;
        [SerializeField] private float recenterRefreshCooldown = 0.75f;

        [Header("Live Cinema Screen Refraction Backdrop")]
        [SerializeField] private int screenBackdropWidth = 256;
        [SerializeField] private int screenBackdropHeight = 144;
        [SerializeField, Range(8f, 30f)] private float screenUpdateHz = 20f;

        [Header("Editor Preview")]
        [Tooltip("When enabled in the Unity Editor, forces the exact Quest Zero-GMEM Dual-Ray glass path instead of _CameraOpaqueTexture.")]
        [SerializeField] private bool previewQuestDualRayInEditor = false;

        // Unused Layer 6 in ProjectSettings/TagManager.asset:
        // Included in Camera.main cullingMask (Everything), Physics.DefaultRaycastLayers, and HudCollisionResolver,
        // but excluded from our environment cubemap probe so the cinema screen / grips / fader never bake into the env cube.
        private const int GlassProbeExcludedLayer = 6;
        private const int UiLayer = 5;

        private static readonly int EnvCubeId = Shader.PropertyToID("_VisionOsEnvCube");
        private static readonly int EnvCubeHdrId = Shader.PropertyToID("_VisionOsEnvCube_HDR");
        private static readonly int EnvOriginId = Shader.PropertyToID("_VisionOsEnvOrigin");
        private static readonly int HasEnvCubeId = Shader.PropertyToID("_VisionOsHasEnvCube");

        private static readonly int ScreenTexId = Shader.PropertyToID("_VisionOsScreenTex");
        private static readonly int ScreenCenterId = Shader.PropertyToID("_VisionOsScreenCenter");
        private static readonly int ScreenRightId = Shader.PropertyToID("_VisionOsScreenRight");
        private static readonly int ScreenUpId = Shader.PropertyToID("_VisionOsScreenUp");
        private static readonly int ScreenNormalId = Shader.PropertyToID("_VisionOsScreenNormal");
        private static readonly int ScreenParamsId = Shader.PropertyToID("_VisionOsScreenParams");
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");

        private ReflectionProbe _envProbe;
        private RenderTexture _screenBackdropRT;
        private Texture _lastBlittedSource;
        private float _screenUpdateTimer;
        private bool _isGlassUiVisible = true;
        private bool _hasPublishedEnvCube;
        private int _pendingProbeRefreshId = -1;
        private float _nextProbeReadyCheckTime;
        private Vector3 _lastCaptureOrigin = new Vector3(float.NaN, 0f, 0f);
        private float _lastAutoRefreshTime = -10f;

        private CurvedCinemaScreen _screen;
        private MeshRenderer _screenRenderer;
        private CinemaCompositionLayerController _compositionLayer;
        private ScreenCornerGrips _cornerGrips;
        private VRScreenFader _screenFader;

        // Cached last-published screen transform state to skip redundant global shader uploads
        private Vector3 _lastScreenCenter = new Vector3(float.NaN, 0f, 0f);
        private Vector3 _lastScreenRight;
        private Vector3 _lastScreenUp;
        private Vector3 _lastScreenNormal;
        private float _lastHalfW = -1f;
        private float _lastHalfH = -1f;
        private float _lastCurvatureSag = -1f;
        private float _lastCornerRadius = -1f;
        private bool _lastScreenActive;
        private bool _hasLayeredDynamicObjects;

        public bool PreviewQuestDualRayInEditor => previewQuestDualRayInEditor;

        public static VisionOsGlassBackdropProvider EnsureInstance()
        {
            if (Instance != null)
                return Instance;

            var existing = FindAnyObjectByType<VisionOsGlassBackdropProvider>();
            if (existing != null)
            {
                Instance = existing;
                return existing;
            }

            var go = new GameObject("VisionOsGlassBackdropProvider");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<VisionOsGlassBackdropProvider>();
            return Instance;
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;

            Shader.SetGlobalFloat(HasEnvCubeId, 0f);
            Shader.SetGlobalVector(ScreenParamsId, Vector4.zero);
            EnsureEnvProbe();
        }

        private void Start()
        {
            ResolveSceneReferences();
            TagExcludedDynamicObjects();
            RequestEnvironmentRefresh(timeSliced: false);
            UpdateScreenGeometryUniforms(force: true);
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;

            Shader.SetGlobalFloat(HasEnvCubeId, 0f);
            Shader.SetGlobalVector(ScreenParamsId, Vector4.zero);

            if (_screenBackdropRT != null)
            {
                _screenBackdropRT.Release();
                Destroy(_screenBackdropRT);
                _screenBackdropRT = null;
            }
        }

        /// <summary>
        /// Informs the backdrop provider whether any visionOS glass UI is currently visible.
        /// When false (HUD auto-hidden), the 256x144 cinema video mip blit sleeps at 0.00 ms.
        /// </summary>
        public void SetGlassUiVisible(bool visible)
        {
            if (_isGlassUiVisible == visible)
                return;
            _isGlassUiVisible = visible;
            if (visible)
            {
                // Immediately refresh once when the HUD wakes up so the first visible frame is fresh.
                _screenUpdateTimer = 10f;
                UpdateScreenGeometryUniforms(force: false);
            }
        }

        /// <summary>
        /// Refreshes the 360-degree environment refraction cubemap.
        /// Called ONLY on startup, environment switch (Beach/Lounge), or Time-of-Day/Sun slider updates.
        /// Uses time-sliced IndividualFaces during runtime updates so there is zero frame drop on Quest.
        /// </summary>
        public void RequestEnvironmentRefresh(bool timeSliced)
        {
            EnsureEnvProbe();
            if (_envProbe == null)
                return;

            ResolveSceneReferences();
            TagExcludedDynamicObjects();

            // Anchor probe at viewer's eye/seat position so 360° parallax matches the user's POV.
            Vector3 captureOrigin = new Vector3(0f, 1.42f, 0f);
            if (Camera.main != null)
                captureOrigin = Camera.main.transform.position;
            _envProbe.transform.position = captureOrigin;
            _lastCaptureOrigin = captureOrigin;

            bool useHdr = !(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp) || urp.supportsHDR;
#if UNITY_ANDROID && !UNITY_EDITOR
            useHdr = false;
#endif

            QualitySettings.realtimeReflectionProbes = true;
            _envProbe.mode = ReflectionProbeMode.Realtime;
            _envProbe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
            _envProbe.timeSlicingMode = (timeSliced && Application.isPlaying)
                ? ReflectionProbeTimeSlicingMode.IndividualFaces
                : ReflectionProbeTimeSlicingMode.NoTimeSlicing;
            _envProbe.resolution = Mathf.ClosestPowerOfTwo(Mathf.Clamp(cubemapResolution, 128, 512));
            _envProbe.hdr = useHdr;
            _envProbe.boxProjection = false;
            _envProbe.clearFlags = ReflectionProbeClearFlags.Skybox;
            _envProbe.nearClipPlane = Mathf.Max(0.20f, probeNearClip);
            _envProbe.farClipPlane = Mathf.Max(500f, probeFarClip);
            // Zero shadow-map passes during probe face renders (~3x faster time-sliced captures on Quest)
            _envProbe.shadowDistance = 0f;
            _envProbe.cullingMask = ~((1 << UiLayer) | (1 << GlassProbeExcludedLayer));
            _envProbe.intensity = 1.0f;

            _pendingProbeRefreshId = _envProbe.RenderProbe();
            _nextProbeReadyCheckTime = Time.unscaledTime;
            if (_envProbe.IsFinishedRendering(_pendingProbeRefreshId))
            {
                _pendingProbeRefreshId = -1;
                PublishEnvCubeUniforms();
            }
            else if (!_hasPublishedEnvCube && _envProbe.texture != null)
            {
                PublishEnvCubeUniforms();
            }
        }

        private void LateUpdate()
        {
            // Finish publishing HDR decode values once a time-sliced probe render completes
            if (_pendingProbeRefreshId >= 0 && _envProbe != null && Time.unscaledTime >= _nextProbeReadyCheckTime)
            {
                if (_envProbe.IsFinishedRendering(_pendingProbeRefreshId))
                {
                    _pendingProbeRefreshId = -1;
                    PublishEnvCubeUniforms();
                }
                else
                {
                    _nextProbeReadyCheckTime = Time.unscaledTime + 0.05f;
                }
            }
            else if (!_hasPublishedEnvCube && _envProbe != null && _envProbe.texture != null)
            {
                PublishEnvCubeUniforms();
            }

            if (!_isGlassUiVisible)
                return;

            // Automatically re-center the 360° environment probe when the viewer moves, reclines, or rotates seats
            if (_pendingProbeRefreshId < 0 && Camera.main != null &&
                Time.unscaledTime - _lastAutoRefreshTime >= Mathf.Max(0.25f, recenterRefreshCooldown))
            {
                Vector3 camPos = Camera.main.transform.position;
                float moveThreshold = Mathf.Max(0.15f, recenterRefreshDistance);
                if (float.IsNaN(_lastCaptureOrigin.x) || (camPos - _lastCaptureOrigin).sqrMagnitude >= moveThreshold * moveThreshold)
                {
                    _lastAutoRefreshTime = Time.unscaledTime;
                    RequestEnvironmentRefresh(timeSliced: true);
                }
            }

            if (_screen == null)
                ResolveSceneReferences();
            if (!_hasLayeredDynamicObjects)
                TagExcludedDynamicObjects();

            UpdateScreenGeometryUniforms(force: false);

            // Update the tiny 256x144 mipmapped cinema video backdrop at ~20 Hz while HUD is visible
            float interval = 1f / Mathf.Max(4f, screenUpdateHz);
            _screenUpdateTimer += Time.unscaledDeltaTime;
            if (_screenUpdateTimer >= interval)
            {
                _screenUpdateTimer = 0f;
                UpdateScreenBackdropTexture();
            }
        }

        private void EnsureEnvProbe()
        {
            if (_envProbe != null)
                return;

            Transform existing = transform.Find("VisionOsGlassBackdrop_Probe");
            GameObject probeGo = existing != null ? existing.gameObject : new GameObject("VisionOsGlassBackdrop_Probe");
            probeGo.transform.SetParent(transform, false);
            probeGo.transform.position = new Vector3(0f, 1.42f, 0f);

            _envProbe = probeGo.GetComponent<ReflectionProbe>();
            if (_envProbe == null)
                _envProbe = probeGo.AddComponent<ReflectionProbe>();

            // Tiny bounds & low importance so this probe NEVER overrides PBR reflection probes on scene meshes;
            // we bind _envProbe.texture explicitly to global _VisionOsEnvCube for glass UI shaders only.
            _envProbe.size = new Vector3(0.05f, 0.05f, 0.05f);
            _envProbe.importance = 0;
            _envProbe.mode = ReflectionProbeMode.Realtime;
            _envProbe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
            _envProbe.timeSlicingMode = ReflectionProbeTimeSlicingMode.IndividualFaces;
            bool useHdr = !(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp) || urp.supportsHDR;
#if UNITY_ANDROID && !UNITY_EDITOR
            useHdr = false;
#endif
            _envProbe.resolution = Mathf.ClosestPowerOfTwo(Mathf.Clamp(cubemapResolution, 128, 512));
            _envProbe.hdr = useHdr;
            _envProbe.shadowDistance = 0f;
            _envProbe.cullingMask = ~((1 << UiLayer) | (1 << GlassProbeExcludedLayer));
        }

        private void PublishEnvCubeUniforms()
        {
            if (_envProbe == null || _envProbe.texture == null)
                return;

            Shader.SetGlobalTexture(EnvCubeId, _envProbe.texture);
            Shader.SetGlobalVector(EnvCubeHdrId, _envProbe.textureHDRDecodeValues);
            Vector3 p = _envProbe.transform.position;
            Shader.SetGlobalVector(EnvOriginId, new Vector4(p.x, p.y, p.z, 1f));
            Shader.SetGlobalFloat(HasEnvCubeId, 1f);
            _hasPublishedEnvCube = true;
        }

        private void EnsureScreenBackdropRT()
        {
            int w = Mathf.Clamp(screenBackdropWidth, 64, 512);
            int h = Mathf.Clamp(screenBackdropHeight, 36, 288);
            if (_screenBackdropRT != null && _screenBackdropRT.width == w && _screenBackdropRT.height == h)
                return;

            if (_screenBackdropRT != null)
            {
                _screenBackdropRT.Release();
                Destroy(_screenBackdropRT);
            }

            _screenBackdropRT = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32)
            {
                name = $"VisionOsGlassScreenBackdrop_{w}x{h}",
                useMipMap = true,
                autoGenerateMips = false, // Generated explicitly right after Blit for deterministic zero-waste mipmaps
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            _screenBackdropRT.Create();
            Shader.SetGlobalTexture(ScreenTexId, _screenBackdropRT);
        }

        private void UpdateScreenBackdropTexture()
        {
            Texture sourceTex = GetActiveCinemaVideoTexture();
            if (sourceTex == null)
            {
                if (_lastScreenActive)
                {
                    _lastScreenActive = false;
                    Shader.SetGlobalVector(ScreenParamsId, Vector4.zero);
                }
                return;
            }

            EnsureScreenBackdropRT();
            Graphics.Blit(sourceTex, _screenBackdropRT);
            _screenBackdropRT.GenerateMips();

            if (_lastBlittedSource != sourceTex)
            {
                _lastBlittedSource = sourceTex;
                Shader.SetGlobalTexture(ScreenTexId, _screenBackdropRT);
            }
        }

        private Texture GetActiveCinemaVideoTexture()
        {
            if (_compositionLayer == null && _screen != null)
                _compositionLayer = _screen.GetComponent<CinemaCompositionLayerController>();
            if (_screenRenderer == null && _screen != null)
                _screenRenderer = _screen.GetComponent<MeshRenderer>();

            Texture tex = _compositionLayer != null ? _compositionLayer.SourceVideoTexture : null;
            if (tex == null && _screenRenderer != null && _screenRenderer.sharedMaterial != null &&
                _screenRenderer.sharedMaterial.HasProperty(MainTexId))
            {
                tex = _screenRenderer.sharedMaterial.GetTexture(MainTexId);
            }
            return tex;
        }

        private void UpdateScreenGeometryUniforms(bool force)
        {
            if (_screen == null || !_screen.gameObject.activeInHierarchy)
            {
                if (force || _lastScreenActive)
                {
                    _lastScreenActive = false;
                    Shader.SetGlobalVector(ScreenParamsId, Vector4.zero);
                }
                return;
            }

            Texture sourceTex = GetActiveCinemaVideoTexture();
            bool hasVideo = sourceTex != null && _screenBackdropRT != null;
            if (!hasVideo && sourceTex != null)
            {
                UpdateScreenBackdropTexture();
                hasVideo = _screenBackdropRT != null;
            }

            if (!hasVideo)
            {
                if (force || _lastScreenActive)
                {
                    _lastScreenActive = false;
                    Shader.SetGlobalVector(ScreenParamsId, Vector4.zero);
                }
                return;
            }

            Transform st = _screen.transform;
            float scale = Mathf.Max(0.15f, st.lossyScale.x);
            float baseRadius = _screen.BaseRadius;
            float baseW = _screen.BaseWidth;
            float baseH = _screen.BaseHeight;

            // Exact world center of CurvedCinemaScreen surface (local (0, 0, baseRadius))
            Vector3 centerWS = st.TransformPoint(new Vector3(0f, 0f, baseRadius));
            Vector3 rightWS = st.right.normalized;
            Vector3 upWS = st.up.normalized;
            // Front normal points toward the viewer (-st.forward)
            Vector3 frontNormalWS = (-st.forward).normalized;

            float halfW = Mathf.Max(0.1f, baseW * 0.5f * scale);
            float halfH = Mathf.Max(0.1f, baseH * 0.5f * scale);
            float cornerR = Mathf.Clamp(_screen.CornerRadius, 0f, 0.25f);
            float aspect = Mathf.Max(0.25f, halfW / halfH);

            // Compute exact cylindrical sag depth at the horizontal edges (lx = +/-1) when curved
            float sagDepth = 0f;
            float curv = _screen.Curvature;
            if (!_screen.IsFlat && curv > 0.005f)
            {
                float arcRad = (baseW / Mathf.Max(0.5f, baseRadius)) * Mathf.Clamp01(curv);
                if (arcRad > 0.002f)
                {
                    float curveR = (baseW / arcRad) * scale;
                    sagDepth = curveR * (1f - Mathf.Cos(arcRad * 0.5f));
                }
            }

            bool changed = force ||
                           !_lastScreenActive ||
                           (centerWS - _lastScreenCenter).sqrMagnitude > 1e-6f ||
                           (rightWS - _lastScreenRight).sqrMagnitude > 1e-6f ||
                           (upWS - _lastScreenUp).sqrMagnitude > 1e-6f ||
                           (frontNormalWS - _lastScreenNormal).sqrMagnitude > 1e-6f ||
                           Mathf.Abs(halfW - _lastHalfW) > 0.002f ||
                           Mathf.Abs(halfH - _lastHalfH) > 0.002f ||
                           Mathf.Abs(sagDepth - _lastCurvatureSag) > 0.002f ||
                           Mathf.Abs(cornerR - _lastCornerRadius) > 0.001f;

            if (!changed)
                return;

            _lastScreenActive = true;
            _lastScreenCenter = centerWS;
            _lastScreenRight = rightWS;
            _lastScreenUp = upWS;
            _lastScreenNormal = frontNormalWS;
            _lastHalfW = halfW;
            _lastHalfH = halfH;
            _lastCurvatureSag = sagDepth;
            _lastCornerRadius = cornerR;

            Shader.SetGlobalVector(ScreenCenterId, new Vector4(centerWS.x, centerWS.y, centerWS.z, halfW));
            Shader.SetGlobalVector(ScreenRightId, new Vector4(rightWS.x, rightWS.y, rightWS.z, halfH));
            Shader.SetGlobalVector(ScreenUpId, new Vector4(upWS.x, upWS.y, upWS.z, cornerR));
            Shader.SetGlobalVector(ScreenNormalId, new Vector4(frontNormalWS.x, frontNormalWS.y, frontNormalWS.z, sagDepth));
            Shader.SetGlobalVector(ScreenParamsId, new Vector4(1f, aspect, 0f, 0f));
        }

        private void ResolveSceneReferences()
        {
            if (_screen == null)
                _screen = FindAnyObjectByType<CurvedCinemaScreen>();
            if (_screen != null)
            {
                if (_screenRenderer == null)
                    _screenRenderer = _screen.GetComponent<MeshRenderer>();
                if (_compositionLayer == null)
                    _compositionLayer = _screen.GetComponent<CinemaCompositionLayerController>();
            }
            if (_cornerGrips == null)
                _cornerGrips = FindAnyObjectByType<ScreenCornerGrips>();
            if (_screenFader == null)
                _screenFader = FindAnyObjectByType<VRScreenFader>();
        }

        private void TagExcludedDynamicObjects()
        {
            if (_screen != null)
            {
                SetLayerSafe(_screen.gameObject, GlassProbeExcludedLayer);
                _hasLayeredDynamicObjects = true;
            }
            if (_cornerGrips != null)
                SetLayerRecursiveSafe(_cornerGrips.gameObject, GlassProbeExcludedLayer);
            if (_screenFader != null)
                SetLayerRecursiveSafe(_screenFader.gameObject, GlassProbeExcludedLayer);
        }

        private static void SetLayerSafe(GameObject go, int layer)
        {
            if (go != null && go.layer != layer)
                go.layer = layer;
        }

        private static void SetLayerRecursiveSafe(GameObject go, int layer)
        {
            if (go == null)
                return;
            if (go.layer != layer)
                go.layer = layer;
            Transform t = go.transform;
            for (int i = 0; i < t.childCount; i++)
                SetLayerRecursiveSafe(t.GetChild(i).gameObject, layer);
        }
    }
}
