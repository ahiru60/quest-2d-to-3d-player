using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Quest2DTo3D
{
    /// <summary>
    /// Real-time cinema screen light emitter for Meta Quest Standalone VR & PC.
    /// Continuously samples the active video/browser/demo frame via non-blocking 8x4 AsyncGPUReadback
    /// (zero main-thread stall, zero GC) and drives:
    ///   1. A dynamic URP Point Light anchored in front of the cinema screen that moves & scales
    ///      automatically with CurvedCinemaScreen, illuminating the beach sand, wooden deck,
    ///      loungers, palm trees, rocks, and dark theater floor with live movie colors.
    ///   2. Global shader uniforms (_CinemaScreenLightPos, _CinemaScreenLightColor) so the
    ///      procedural ocean waves and wet shoreline shimmer with real-time screen reflections.
    ///   3. Subtle live-colored rim accent on the cinema screen bezel.
    /// </summary>
    [RequireComponent(typeof(CurvedCinemaScreen))]
    public class CinemaScreenLightEmitter : MonoBehaviour
    {
        [Header("Screen Light Emission")]
        [SerializeField] private bool emitLight = true;
        [SerializeField, Range(0f, 16f)] private float baseIntensity = 5.5f;
        [SerializeField, Range(4f, 50f)] private float baseRange = 22f;
        [SerializeField, Range(0.5f, 2.2f)] private float colorSaturationBoost = 1.30f;
        [SerializeField, Range(0.05f, 1.0f)] private float colorSmoothTime = 0.14f;
        [SerializeField, Range(0.02f, 0.25f)] private float sampleIntervalSeconds = 0.055f;

        [Header("Environment Adaptation")]
        [SerializeField, Range(0.1f, 1.5f)] private float daytimeMultiplier = 0.42f;
        [SerializeField, Range(0.3f, 2.0f)] private float sunsetMultiplier = 0.95f;
        [SerializeField, Range(0.5f, 2.5f)] private float nightMultiplier = 1.45f;
        [SerializeField, Range(0.5f, 2.5f)] private float darkTheaterMultiplier = 1.35f;

        [Header("Placement & Front-Only Cutoff")]
        [SerializeField, Range(0.01f, 0.5f)] private float forwardOffsetMeters = 0.05f;
        [SerializeField, Range(-1.0f, 1.0f)] private float verticalOffsetMeters = 0.0f;
        [SerializeField, Range(90f, 172f)] private float outerSpotAngle = 156f;
        [SerializeField, Range(30f, 140f)] private float innerSpotAngle = 86f;

        [Header("Ocean & Bezel Glow")]
        [SerializeField, Range(0f, 2.5f)] private float waterReflectionStrength = 1.15f;
        [SerializeField] private bool tintScreenRim = false;

        public bool EmitLight
        {
            get => emitLight;
            set
            {
                emitLight = value;
                ApplyLightStateImmediate();
            }
        }

        public Color CurrentEmittedColor => _smoothedColor;
        public float CurrentIntensity => _screenLight != null ? _screenLight.intensity : 0f;

        private const int SampleW = 8;
        private const int SampleH = 4;

        private CurvedCinemaScreen _screen;
        private MeshRenderer _screenRenderer;
        private CinemaCompositionLayerController _compositionLayer;
        private BeachEnvironmentController _beachController;
        private Light _screenLight;
        private RenderTexture _sampleRT;
        private bool _readbackInFlight;
        private float _sampleTimer;

        private Color _targetColor = new Color(0.55f, 0.68f, 0.92f, 1f);
        private Color _smoothedColor = new Color(0.55f, 0.68f, 0.92f, 1f);
        private float _targetBrightness = 0.55f;
        private float _smoothedBrightness = 0.55f;
        private float _cachedLocalZ = float.NaN;
        private float _cachedVertOffset = float.NaN;
        private bool _hasSetLightRotation;
        private Color _lastAppliedColor = new Color(-1f, -1f, -1f, -1f);
        private float _lastAppliedBrightness = -1f;
        private float _lastAppliedScale = -1f;
        private float _lastAppliedEnvMult = -1f;
        private Vector3 _lastAppliedLightPos = new Vector3(float.NaN, 0f, 0f);

        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int BezelColorId = Shader.PropertyToID("_BezelColor");
        private static readonly int GlobalScreenLightPosId = Shader.PropertyToID("_CinemaScreenLightPos");
        private static readonly int GlobalScreenLightColorId = Shader.PropertyToID("_CinemaScreenLightColor");
        private static readonly int GlobalScreenLightForwardId = Shader.PropertyToID("_CinemaScreenLightForward");

        private void Awake()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // Sample at ~8 Hz on Quest Vulkan (interpolated smoothly at 72-90 Hz) to eliminate AsyncGPUReadback pressure during 3D playback
            sampleIntervalSeconds = Mathf.Max(sampleIntervalSeconds, 0.125f);
#endif
            _screen = GetComponent<CurvedCinemaScreen>();
            _screenRenderer = GetComponent<MeshRenderer>();
            _beachController = FindAnyObjectByType<BeachEnvironmentController>();
            EnsureLightCreated();
            EnsureSampleRT();
        }

        private void OnEnable()
        {
            EnsureLightCreated();
            UpdateLightPlacement();
            ApplyLightStateImmediate();
        }

        private void OnDisable()
        {
            if (_screenLight != null)
                _screenLight.enabled = false;
            Shader.SetGlobalVector(GlobalScreenLightColorId, Vector4.zero);
        }

        private void OnDestroy()
        {
            Shader.SetGlobalVector(GlobalScreenLightColorId, Vector4.zero);
            if (_sampleRT != null)
            {
                _sampleRT.Release();
                Destroy(_sampleRT);
                _sampleRT = null;
            }
        }

        public void EnsureLightCreated()
        {
            if (_screenLight != null)
                return;

            Transform existing = transform.Find("CinemaScreen_DynamicLight");
            GameObject lightGo;
            if (existing != null)
            {
                lightGo = existing.gameObject;
                _screenLight = lightGo.GetComponent<Light>();
            }
            else
            {
                lightGo = new GameObject("CinemaScreen_DynamicLight");
                lightGo.transform.SetParent(transform, false);
                _screenLight = lightGo.AddComponent<Light>();
            }

            if (_screenLight == null)
                _screenLight = lightGo.AddComponent<Light>();

            // Use a wide forward-facing Spot Light anchored on the screen plane so light ONLY emits
            // from the front side of the screen with a clean cutoff plane (zero emission behind the screen!).
            _screenLight.type = LightType.Spot;
            _screenLight.spotAngle = Mathf.Clamp(outerSpotAngle, 90f, 172f);
            _screenLight.innerSpotAngle = Mathf.Clamp(innerSpotAngle, 30f, _screenLight.spotAngle - 8f);
            _screenLight.shadows = LightShadows.None;
            _screenLight.renderMode = LightRenderMode.ForcePixel;
            _screenLight.range = baseRange;
            _screenLight.intensity = baseIntensity * 0.5f;
            _screenLight.color = _smoothedColor;
            _screenLight.enabled = emitLight;
            UpdateLightPlacement();
        }

        private void EnsureSampleRT()
        {
            if (_sampleRT != null)
                return;

            _sampleRT = new RenderTexture(SampleW, SampleH, 0, RenderTextureFormat.ARGB32)
            {
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = "CinemaScreenLightSample_8x4"
            };
            _sampleRT.Create();
        }

        private void Update()
        {
            if (!emitLight)
            {
                if (_screenLight != null && _screenLight.enabled)
                    _screenLight.enabled = false;
                Shader.SetGlobalVector(GlobalScreenLightColorId, Vector4.zero);
                return;
            }

            EnsureLightCreated();
            UpdateLightPlacement();

            // 1. Sample live video/browser/demo screen color asynchronously (skip in bright Beach daytime when bounce light is off)
            bool isBrightBeachDaytime = _beachController != null && _beachController.IsBeachActive && _beachController.SunElevationDegrees >= 10f;
            if (!isBrightBeachDaytime)
            {
                _sampleTimer += Time.unscaledDeltaTime;
                if (_sampleTimer >= sampleIntervalSeconds && !_readbackInFlight)
                {
                    _sampleTimer = 0f;
                    RequestScreenColorSample();
                }
            }

            // 2. Smoothly blend screen color & brightness so cuts/flashes cast silky cinema bounce
            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0.001f, 0.1f);
            float factor = 1f - Mathf.Exp(-dt / Mathf.Max(0.03f, colorSmoothTime));
            _smoothedColor = Color.Lerp(_smoothedColor, _targetColor, factor);
            _smoothedBrightness = Mathf.Lerp(_smoothedBrightness, _targetBrightness, factor);

            // 3. Apply environment-aware intensity & publish global uniforms only when state meaningfully changed
            float curScale = _screen != null ? Mathf.Max(0.5f, _screen.CurrentScale) : 1.0f;
            float curEnv = ComputeEnvironmentMultiplier();
            Vector3 curPos = _screen != null ? _screen.GetScreenCenterWorld() : (_screenLight != null ? _screenLight.transform.position : Vector3.zero);
            bool changed = Mathf.Abs(_smoothedBrightness - _lastAppliedBrightness) > 0.0015f ||
                           Mathf.Abs(_smoothedColor.r - _lastAppliedColor.r) > 0.002f ||
                           Mathf.Abs(_smoothedColor.g - _lastAppliedColor.g) > 0.002f ||
                           Mathf.Abs(_smoothedColor.b - _lastAppliedColor.b) > 0.002f ||
                           Mathf.Abs(curScale - _lastAppliedScale) > 0.002f ||
                           Mathf.Abs(curEnv - _lastAppliedEnvMult) > 0.002f ||
                           (curPos - _lastAppliedLightPos).sqrMagnitude > 0.0001f;
            if (changed)
            {
                _lastAppliedColor = _smoothedColor;
                _lastAppliedBrightness = _smoothedBrightness;
                _lastAppliedScale = curScale;
                _lastAppliedEnvMult = curEnv;
                _lastAppliedLightPos = curPos;
                ApplyLightStateImmediate();
            }
        }

        private void UpdateLightPlacement()
        {
            if (_screenLight == null)
                return;
            if (_screen == null)
                _screen = GetComponent<CurvedCinemaScreen>();
            if (_screen == null)
                return;

            // Screen mesh sits at local Z = BaseRadius and faces toward -Z (viewer).
            // Place the wide Spot Light right on the front plane of the screen facing strictly along -Z
            // so everything in front of the screen receives realistic bounce light while everything
            // behind the screen plane receives zero emission.
            float clampedForwardOffset = Mathf.Clamp(forwardOffsetMeters, 0.01f, 0.35f);
            float localZ = Mathf.Max(0.10f, _screen.BaseRadius - clampedForwardOffset);
            if (!_hasSetLightRotation || Mathf.Abs(localZ - _cachedLocalZ) > 0.0005f || Mathf.Abs(verticalOffsetMeters - _cachedVertOffset) > 0.0005f)
            {
                _cachedLocalZ = localZ;
                _cachedVertOffset = verticalOffsetMeters;
                _hasSetLightRotation = true;
                _screenLight.transform.localPosition = new Vector3(0f, verticalOffsetMeters, localZ);
                _screenLight.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            }
        }

        private void ApplyLightStateImmediate()
        {
            if (_screenLight == null)
                return;

            if (!emitLight)
            {
                _screenLight.enabled = false;
                Shader.SetGlobalVector(GlobalScreenLightColorId, Vector4.zero);
                return;
            }

            float scale = _screen != null ? Mathf.Max(0.5f, _screen.CurrentScale) : 1.0f;
            float envMult = ComputeEnvironmentMultiplier();

            // Nonlinear brightness curve keeps dark movie scenes moody while making bright/colorful scenes glow richly
            float lumResponse = Mathf.Pow(Mathf.Clamp(_smoothedBrightness, 0.04f, 1.0f), 0.78f);
            float finalIntensity = baseIntensity * 1.28f * lumResponse * envMult * Mathf.Lerp(0.85f, 1.45f, Mathf.InverseLerp(0.5f, 3.0f, scale));
            float finalRange = baseRange * Mathf.Lerp(0.75f, 1.85f, Mathf.InverseLerp(0.5f, 3.5f, scale));

            if (_screenLight.type != LightType.Spot)
                _screenLight.type = LightType.Spot;
            float outerAngle = Mathf.Clamp(outerSpotAngle, 90f, 172f);
            float innerAngle = Mathf.Clamp(innerSpotAngle, 30f, outerAngle - 8f);
            if (Mathf.Abs(_screenLight.spotAngle - outerAngle) > 0.05f)
                _screenLight.spotAngle = outerAngle;
            if (Mathf.Abs(_screenLight.innerSpotAngle - innerAngle) > 0.05f)
                _screenLight.innerSpotAngle = innerAngle;

            // In bright Beach daytime, skip the real-time pixel Spot Light so URP avoids running
            // _ADDITIONAL_LIGHTS across 200+ Beach renderers when sunlight dominates.
            bool isBrightBeachDaytime = _beachController != null && _beachController.IsBeachActive && _beachController.SunElevationDegrees >= 10f;
            bool shouldEnable = finalIntensity > 0.02f && !isBrightBeachDaytime;
            if (_screenLight.enabled != shouldEnable)
                _screenLight.enabled = shouldEnable;
            _screenLight.color = _smoothedColor;
            _screenLight.intensity = finalIntensity;
            if (Mathf.Abs(_screenLight.range - finalRange) > 0.02f)
                _screenLight.range = finalRange;

            // Publish world-space screen center, front-facing normal (toward viewer), and live color
            // to BeachOceanWater shader so water reflections strictly obey the front-only cutoff plane!
            Vector3 screenCenterWS = _screen != null ? _screen.GetScreenCenterWorld() : _screenLight.transform.position;
            Vector3 screenFrontNormalWS = (-transform.forward).normalized;
            float waterGlow = lumResponse * envMult * waterReflectionStrength;
            Shader.SetGlobalVector(GlobalScreenLightPosId, new Vector4(screenCenterWS.x, screenCenterWS.y, screenCenterWS.z, finalRange));
            Shader.SetGlobalVector(GlobalScreenLightForwardId, new Vector4(screenFrontNormalWS.x, screenFrontNormalWS.y, screenFrontNormalWS.z, 1.0f));
            Shader.SetGlobalVector(GlobalScreenLightColorId, new Vector4(
                _smoothedColor.r * waterGlow,
                _smoothedColor.g * waterGlow,
                _smoothedColor.b * waterGlow,
                1.0f));

            // Subtly tint the cinema screen's hairline glass rim with the live emitted light color
            if (tintScreenRim && _screenRenderer != null && _screenRenderer.sharedMaterial != null &&
                _screenRenderer.sharedMaterial.HasProperty(BezelColorId))
            {
                Color rim = Color.Lerp(new Color(0.76f, 0.84f, 0.96f, 1f), _smoothedColor, 0.55f);
                rim.a = Mathf.Lerp(0.32f, 0.62f, lumResponse);
                _screenRenderer.sharedMaterial.SetColor(BezelColorId, rim);
            }
        }

        private float ComputeEnvironmentMultiplier()
        {
            if (_beachController == null)
                _beachController = FindAnyObjectByType<BeachEnvironmentController>();

            if (_beachController == null)
                return 1.0f;

            float elev = _beachController.SunElevationDegrees;
            if (!_beachController.IsBeachActive)
            {
                // Covered Cinema Lounge pavilion: subtle screen bounce by day, rich cinema glow at dusk/night
                if (elev >= 16f)
                    return Mathf.Max(daytimeMultiplier, 0.35f);
                if (elev >= 1.5f)
                    return Mathf.Lerp(sunsetMultiplier * 1.15f, Mathf.Max(daytimeMultiplier, 0.35f), (elev - 1.5f) / 14.5f);
                return Mathf.Lerp(darkTheaterMultiplier, sunsetMultiplier * 1.15f, Mathf.Clamp01((elev + 10f) / 11.5f));
            }

            if (elev >= 16f)
                return daytimeMultiplier;
            if (elev >= 2f)
                return Mathf.Lerp(sunsetMultiplier, daytimeMultiplier, Mathf.InverseLerp(2f, 16f, elev));
            if (elev >= -8f)
                return Mathf.Lerp(nightMultiplier, sunsetMultiplier, Mathf.InverseLerp(-8f, 2f, elev));
            return nightMultiplier;
        }

        private void RequestScreenColorSample()
        {
            if (_compositionLayer == null)
                _compositionLayer = GetComponent<CinemaCompositionLayerController>();
            if (_screenRenderer == null)
                _screenRenderer = GetComponent<MeshRenderer>();

            Texture mainTex = _compositionLayer != null ? _compositionLayer.SourceVideoTexture : null;
            if (mainTex == null && _screenRenderer != null && _screenRenderer.sharedMaterial != null && _screenRenderer.sharedMaterial.HasProperty(MainTexId))
                mainTex = _screenRenderer.sharedMaterial.GetTexture(MainTexId);
            if (mainTex == null)
                return;

            EnsureSampleRT();
            Graphics.Blit(mainTex, _sampleRT);
            _readbackInFlight = true;

            AsyncGPUReadback.Request(_sampleRT, 0, TextureFormat.RGBA32, OnColorSampleReady);
        }

        private void OnColorSampleReady(AsyncGPUReadbackRequest request)
        {
            _readbackInFlight = false;
            if (this == null || !isActiveAndEnabled || request.hasError)
                return;

            NativeArray<Color32> pixels = request.GetData<Color32>();
            if (pixels.Length < SampleW * SampleH)
                return;

            // Weighted average favoring center-screen content while rejecting black letterbox bars!
            float sumR = 0f, sumG = 0f, sumB = 0f, sumW = 0f;
            float maxLuma = 0f;

            for (int y = 0; y < SampleH; y++)
            {
                // Slightly downweight top/bottom rows (letterbox bars in 21:9 movies)
                float rowW = (y == 0 || y == SampleH - 1) ? 0.55f : 1.0f;
                for (int x = 0; x < SampleW; x++)
                {
                    Color32 p = pixels[y * SampleW + x];
                    float r = p.r * (1f / 255f);
                    float g = p.g * (1f / 255f);
                    float b = p.b * (1f / 255f);
                    float luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    if (luma > maxLuma) maxLuma = luma;

                    // Weight bright & colorful pixels higher so colorful scenes cast vibrant cinema light
                    float w = rowW * (0.25f + luma * 0.75f);
                    sumR += r * w;
                    sumG += g * w;
                    sumB += b * w;
                    sumW += w;
                }
            }

            if (sumW <= 1e-4f)
                return;

            float avgR = sumR / sumW;
            float avgG = sumG / sumW;
            float avgB = sumB / sumW;
            float avgLuma = 0.2126f * avgR + 0.7152f * avgG + 0.0722f * avgB;

            // Boost chroma slightly so emitted light has rich, cinematic movie color (instead of washed gray)
            float boostedR = Mathf.Clamp01(avgLuma + (avgR - avgLuma) * colorSaturationBoost);
            float boostedG = Mathf.Clamp01(avgLuma + (avgG - avgLuma) * colorSaturationBoost);
            float boostedB = Mathf.Clamp01(avgLuma + (avgB - avgLuma) * colorSaturationBoost);

            // Normalize color chromaticity to peak channel so Light.color carries hue and Light.intensity carries brightness
            float peak = Mathf.Max(boostedR, Mathf.Max(boostedG, boostedB));
            if (peak > 0.04f)
            {
                float invPeak = 1f / peak;
                _targetColor = new Color(boostedR * invPeak, boostedG * invPeak, boostedB * invPeak, 1f);
            }
            else
            {
                _targetColor = new Color(0.45f, 0.55f, 0.75f, 1f);
            }

            _targetBrightness = Mathf.Clamp01(Mathf.Lerp(avgLuma, maxLuma, 0.35f));
        }
    }
}
