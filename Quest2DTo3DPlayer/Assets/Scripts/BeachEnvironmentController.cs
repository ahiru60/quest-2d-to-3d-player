using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Quest2DTo3D
{
    public enum BeachTimeOfDay
    {
        Day = 0,
        Sunset = 1,
        Night = 2,
        LateNight = 3
    }

    /// <summary>
    /// Photorealistic, 72+ FPS optimized Tropical Beach Cinema environment controller.
    /// Drives the unified procedural Dynamic Sky (Rayleigh+Mie atmosphere, movable Sun,
    /// moving volumetric-look layered clouds, seamless Moon & starry night), PBR Gerstner ocean,
    /// matte dry / wet tidal sand, mossy triplanar mountains, resort deck, campfire, and lanterns.
    /// Syncs real-time movable sun angles with directional light, ocean specular, fog, Surface Cache GI
    /// (SCGI), and throttled ReflectionProbe updates without frame drops.
    /// </summary>
    public class BeachEnvironmentController : MonoBehaviour
    {
        [Header("Environment State")]
        [SerializeField] private bool startInBeachEnvironment = true;
        [SerializeField] private BeachTimeOfDay initialTimeOfDay = BeachTimeOfDay.Day;

        [Header("Movable Sun & Moving Clouds")]
        [SerializeField, Range(-18f, 75f)] private float sunElevationDegrees = 24f;
        [SerializeField, Range(-180f, 180f)] private float sunAzimuthDegrees = 18f;
        [SerializeField, Range(0f, 1f)] private float cloudCoverage = 0.48f;
        [SerializeField, Range(0f, 0.15f)] private float cloudSpeed = 0.022f;

        [Header("Scene References")]
        [SerializeField] private GameObject beachRoot;
        [SerializeField] private GameObject darkCinemaFloor;
        [SerializeField] private Camera mainCamera;

        [Header("Skyboxes & Lighting (serialized to prevent Android stripping)")]
        [SerializeField] private Material dynamicSkyboxMaterial;
        [SerializeField] private Material beachSkyboxMaterial;
        [SerializeField] private Material nightSkyboxMaterial;
        [SerializeField] private ReflectionProbe skyboxReflectionProbe;
        [SerializeField] private Volume postProcessVolume;
        [SerializeField] private Light sunLight;
        [SerializeField] private Light campfireLight;
        [SerializeField] private Light[] lanternLights;
        [SerializeField] private Renderer campfireEmberRenderer;
        [SerializeField] private Renderer[] lanternCandleRenderers;

        [Header("Dynamic Time-of-Day Materials")]
        [SerializeField] private Material oceanMaterial;
        [SerializeField] private Material sandMaterial;
        [SerializeField] private Material mountainMaterial;
        [SerializeField] private Material[] foliageMaterials;

        [Header("Day Atmosphere Settings")]
        [SerializeField] private Color beachFogColor = new Color(0.56f, 0.65f, 0.74f, 1f);
        [SerializeField] private float beachFogDensity = 0.00105f;
        [SerializeField] private float beachAmbientIntensity = 1.12f;
        [SerializeField] private float beachReflectionIntensity = 0.90f;

        public event Action<float, float> OnSunAnglesChanged;

        public bool IsBeachActive => _isBeachActive;
        public BeachTimeOfDay CurrentTimeOfDay => _timeOfDay;
        public float SunElevationDegrees => sunElevationDegrees;
        public float SunAzimuthDegrees => sunAzimuthDegrees;
        public float CloudCoverage => cloudCoverage;
        public string TimeOfDayLabel => _timeOfDay switch
        {
            BeachTimeOfDay.Sunset => "Sunset",
            BeachTimeOfDay.Night => "Night",
            BeachTimeOfDay.LateNight => "Midnight",
            _ => "Day"
        };

        private bool _isBeachActive;
        private bool _isRestoringPrefs;
        private BeachTimeOfDay _timeOfDay = BeachTimeOfDay.Day;
        private float _activeCampfireIntensity = 3.6f;
        private float _baseCampfireIntensity = 3.6f;
        private float[] _baseLanternIntensities;
        private float _lanternScale = 1.0f;
        private MaterialPropertyBlock _mpb;

        // Throttled environment GI / ReflectionProbe refresh so dragging the sun slider never drops below 72 FPS!
        private bool _envRefreshDirty;
        private float _nextEnvRefreshTime;
        private const float MinEnvRefreshInterval = 0.22f;
        private int _startupProbeRefreshesRemaining = 2;
        private float _nextStartupProbeRefreshTime;
        private float _flickerAccumTime;
        private const float FlickerUpdateInterval = 1f / 30f;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int HorizonFogColorId = Shader.PropertyToID("_HorizonFogColor");
        private static readonly int ShallowColorId = Shader.PropertyToID("_ShallowColor");
        private static readonly int DeepColorId = Shader.PropertyToID("_DeepColor");
        private static readonly int SssColorId = Shader.PropertyToID("_SSSColor");
        private static readonly int SunGlowColorId = Shader.PropertyToID("_SunGlowColor");
        private static readonly int MoonGlowColorId = Shader.PropertyToID("_MoonGlowColor");
        private static readonly int SunDirId = Shader.PropertyToID("_SunDir");
        private static readonly int MoonDirId = Shader.PropertyToID("_MoonDir");
        private static readonly int ReflectionStrengthId = Shader.PropertyToID("_ReflectionStrength");
        private static readonly int CloudCoverageId = Shader.PropertyToID("_CloudCoverage");
        private static readonly int CloudSpeedId = Shader.PropertyToID("_CloudSpeed");
        private static readonly int ExposureId = Shader.PropertyToID("_Exposure");
        private static readonly int StarDensityId = Shader.PropertyToID("_StarDensity");
        private static readonly int MilkyWayIntensityId = Shader.PropertyToID("_MilkyWayIntensity");

        private static readonly Color DarkTheaterBg = new Color(0.02f, 0.025f, 0.04f, 1f);
        private static readonly Color BeachSkyFallbackBg = new Color(0.04f, 0.06f, 0.12f, 1f);
        private static readonly Color DarkAmbient = new Color(0.08f, 0.09f, 0.12f, 1f);

        private void Awake()
        {
            if (mainCamera == null)
                mainCamera = Camera.main;
            if (skyboxReflectionProbe == null)
                skyboxReflectionProbe = FindAnyObjectByType<ReflectionProbe>();
            if (postProcessVolume == null)
                postProcessVolume = FindAnyObjectByType<Volume>();

            _mpb = new MaterialPropertyBlock();
            EnsureDynamicSkyMaterial();

            if (campfireLight != null)
            {
                _baseCampfireIntensity = campfireLight.intensity;
                _activeCampfireIntensity = _baseCampfireIntensity;
            }

            if (lanternLights != null && lanternLights.Length > 0)
            {
                _baseLanternIntensities = new float[lanternLights.Length];
                for (int i = 0; i < lanternLights.Length; i++)
                    _baseLanternIntensities[i] = lanternLights[i] != null ? lanternLights[i].intensity : 1.9f;
            }

            _isRestoringPrefs = true;
            bool hasSavedSun = false;
            if (UserPreferences.TryGetSunElevation(out float savedElev))
            {
                sunElevationDegrees = savedElev;
                hasSavedSun = true;
            }
            if (UserPreferences.TryGetSunAzimuth(out float savedAzim))
            {
                sunAzimuthDegrees = savedAzim;
                hasSavedSun = true;
            }
            if (UserPreferences.TryGetCloudCoverage(out float savedClouds))
            {
                cloudCoverage = savedClouds;
            }

            _timeOfDay = hasSavedSun ? ClassifyTimeOfDayFromSunElevation(sunElevationDegrees) : initialTimeOfDay;
            bool initialBeachEnabled = UserPreferences.TryGetBeachEnabled(out bool savedBeach)
                ? savedBeach
                : startInBeachEnvironment;
            SetBeachEnabled(initialBeachEnabled);
            _isRestoringPrefs = false;
            _startupProbeRefreshesRemaining = 2;
            _nextStartupProbeRefreshTime = Time.unscaledTime + 0.15f;
        }

        private void Start()
        {
            // On Meta Quest OpenXR/Vulkan, Awake() runs before the XR session & skybox shaders finish initializing.
            // Force a clean probe + SH GI refresh in Start() so ocean & sand reflections are never black/stale!
            if (_isBeachActive)
                RefreshEnvironmentLightingImmediate();
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            if (pauseStatus)
                UserPreferences.SaveNow();
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (!hasFocus)
                UserPreferences.SaveNow();
        }

        private void OnDestroy()
        {
            UserPreferences.SaveNow();
        }

        private static BeachTimeOfDay ClassifyTimeOfDayFromSunElevation(float elevDeg)
        {
            if (elevDeg >= 14f) return BeachTimeOfDay.Day;
            if (elevDeg >= -1.5f) return BeachTimeOfDay.Sunset;
            if (elevDeg >= -11.5f) return BeachTimeOfDay.Night;
            return BeachTimeOfDay.LateNight;
        }

        private void EnsureDynamicSkyMaterial()
        {
            if (dynamicSkyboxMaterial != null && dynamicSkyboxMaterial.shader != null &&
                dynamicSkyboxMaterial.shader.name == "Quest2DTo3D/BeachDynamicSky")
                return;

            Shader dynShader = Shader.Find("Quest2DTo3D/BeachDynamicSky");
            if (dynShader != null)
            {
                dynamicSkyboxMaterial = new Material(dynShader) { name = "RuntimeBeachDynamicSky" };
            }
        }

        private void Update()
        {
            UserPreferences.FlushIfDue(Time.unscaledTime);

            if (!_isBeachActive)
                return;

            // Guaranteed post-startup probe/GI warm refresh on Quest OpenXR once first frames have rendered
            if (_startupProbeRefreshesRemaining > 0 && Time.unscaledTime >= _nextStartupProbeRefreshTime)
            {
                _startupProbeRefreshesRemaining--;
                _nextStartupProbeRefreshTime = Time.unscaledTime + 0.45f;
                RefreshEnvironmentLightingImmediate();
            }

            // Process debounced GI / ReflectionProbe refresh cleanly without frame spikes
            if (_envRefreshDirty && Time.unscaledTime >= _nextEnvRefreshTime)
            {
                _envRefreshDirty = false;
                _nextEnvRefreshTime = Time.unscaledTime + MinEnvRefreshInterval;
                RefreshEnvironmentLightingImmediate();
            }

            // Throttle slow organic campfire/lantern flicker to 30 Hz (saves CPU + RenderThread MPB churn at 72-90 Hz)
            _flickerAccumTime += Time.unscaledDeltaTime;
            if (_flickerAccumTime < FlickerUpdateInterval)
                return;
            _flickerAccumTime = 0f;

            float t = Time.time;

            // Organic warm beach campfire flicker
            if (campfireLight != null && campfireLight.enabled)
            {
                float flicker = 0.86f
                    + 0.10f * Mathf.Sin(t * 7.3f)
                    + 0.06f * Mathf.Sin(t * 13.7f + 1.2f)
                    + 0.04f * Mathf.Cos(t * 21.1f);
                campfireLight.intensity = _activeCampfireIntensity * flicker;
            }

            if (campfireEmberRenderer != null && campfireEmberRenderer.enabled)
            {
                float pulse = 0.85f + 0.15f * Mathf.Sin(t * 4.1f) * Mathf.Cos(t * 2.7f);
                float nightBoost = sunElevationDegrees < 4f ? 1.35f : 1.0f;
                Color emberCol = new Color(1.0f * pulse * nightBoost, 0.36f * pulse * nightBoost, 0.05f * pulse * nightBoost, 1f);
                campfireEmberRenderer.GetPropertyBlock(_mpb);
                _mpb.SetColor(BaseColorId, emberCol);
                _mpb.SetColor(ColorId, emberCol);
                campfireEmberRenderer.SetPropertyBlock(_mpb);
            }

            // Gentle cozy candlelight shimmer inside coastal wooden lanterns (skip when lanterns are dimmed off in daylight)
            if (_lanternScale > 0.01f && lanternLights != null && _baseLanternIntensities != null)
            {
                for (int i = 0; i < lanternLights.Length; i++)
                {
                    if (lanternLights[i] == null || !lanternLights[i].enabled) continue;
                    float ph = i * 2.13f;
                    float glow = 0.93f + 0.07f * Mathf.Sin(t * 3.8f + ph) * Mathf.Cos(t * 2.1f + ph);
                    lanternLights[i].intensity = _baseLanternIntensities[i] * _lanternScale * glow;
                }
            }

            if (_lanternScale > 0.01f && lanternCandleRenderers != null)
            {
                float nightBoost = sunElevationDegrees < 4f ? 1.45f : 1.0f;
                for (int i = 0; i < lanternCandleRenderers.Length; i++)
                {
                    var r = lanternCandleRenderers[i];
                    if (r == null || !r.enabled) continue;
                    float ph = i * 1.77f;
                    float glow = (0.90f + 0.10f * Mathf.Sin(t * 4.4f + ph)) * nightBoost;
                    Color c = new Color(1.0f * glow, 0.74f * glow, 0.36f * glow, 1f);
                    r.GetPropertyBlock(_mpb);
                    _mpb.SetColor(BaseColorId, c);
                    _mpb.SetColor(ColorId, c);
                    r.SetPropertyBlock(_mpb);
                }
            }
        }

        public void ToggleEnvironment()
        {
            SetBeachEnabled(!_isBeachActive);
        }

        public void CycleTimeOfDay()
        {
            BeachTimeOfDay next = (BeachTimeOfDay)(((int)_timeOfDay + 1) % 4);
            SetTimeOfDay(next);
        }

        public void SetTimeOfDay(BeachTimeOfDay mode)
        {
            _timeOfDay = mode;
            switch (mode)
            {
                case BeachTimeOfDay.Day:
                    sunElevationDegrees = 26f;
                    sunAzimuthDegrees = 18f;
                    cloudCoverage = 0.46f;
                    break;
                case BeachTimeOfDay.Sunset:
                    sunElevationDegrees = 5.5f;
                    sunAzimuthDegrees = 14f;
                    cloudCoverage = 0.52f;
                    break;
                case BeachTimeOfDay.Night:
                    sunElevationDegrees = -8.5f;
                    sunAzimuthDegrees = 32f;
                    cloudCoverage = 0.34f;
                    break;
                case BeachTimeOfDay.LateNight:
                    sunElevationDegrees = -16f;
                    sunAzimuthDegrees = -28f;
                    cloudCoverage = 0.22f;
                    break;
            }

            if (!_isRestoringPrefs)
            {
                UserPreferences.SetSunElevation(sunElevationDegrees);
                UserPreferences.SetSunAzimuth(sunAzimuthDegrees);
                UserPreferences.SetCloudCoverage(cloudCoverage);
            }

            if (!_isBeachActive)
            {
                SetBeachEnabled(true);
                OnSunAnglesChanged?.Invoke(sunElevationDegrees, sunAzimuthDegrees);
                return;
            }

            ApplyDynamicSunLighting(immediateProbeRefresh: true);
            OnSunAnglesChanged?.Invoke(sunElevationDegrees, sunAzimuthDegrees);
        }

        public void SetSunElevation(float elevationDegrees)
        {
            SetSunAngles(elevationDegrees, sunAzimuthDegrees);
        }

        public void SetSunAzimuth(float azimuthDegrees)
        {
            SetSunAngles(sunElevationDegrees, azimuthDegrees);
        }

        public void SetSunAngles(float elevationDegrees, float azimuthDegrees)
        {
            float clampedElev = Mathf.Clamp(elevationDegrees, -18f, 75f);
            float clampedAzim = Mathf.Clamp(azimuthDegrees, -180f, 180f);
            if (Mathf.Abs(clampedElev - sunElevationDegrees) < 0.05f &&
                Mathf.Abs(clampedAzim - sunAzimuthDegrees) < 0.05f)
                return;

            sunElevationDegrees = clampedElev;
            sunAzimuthDegrees = clampedAzim;

            if (!_isRestoringPrefs)
            {
                UserPreferences.SetSunElevation(sunElevationDegrees);
                UserPreferences.SetSunAzimuth(sunAzimuthDegrees);
            }

            // Classify nearest TimeOfDay label from live sun height
            _timeOfDay = ClassifyTimeOfDayFromSunElevation(sunElevationDegrees);

            if (_isBeachActive)
            {
                ApplyDynamicSunLighting(immediateProbeRefresh: false);
            }
            OnSunAnglesChanged?.Invoke(sunElevationDegrees, sunAzimuthDegrees);
        }

        public void SetCloudCoverage(float coverage)
        {
            cloudCoverage = Mathf.Clamp01(coverage);
            if (!_isRestoringPrefs)
                UserPreferences.SetCloudCoverage(cloudCoverage);
            if (dynamicSkyboxMaterial != null)
                dynamicSkyboxMaterial.SetFloat(CloudCoverageId, cloudCoverage);
        }

        public void SetBeachEnabled(bool enabled)
        {
            _isBeachActive = enabled;
            if (!_isRestoringPrefs)
                UserPreferences.SetBeachEnabled(enabled);

            if (beachRoot != null)
                beachRoot.SetActive(enabled);

            if (darkCinemaFloor != null)
                darkCinemaFloor.SetActive(!enabled);

            if (sunLight != null)
                sunLight.gameObject.SetActive(enabled);

            if (enabled)
            {
                ApplyDynamicSunLighting(immediateProbeRefresh: true);
            }
            else
            {
                RenderSettings.skybox = null;
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = DarkAmbient;
                RenderSettings.reflectionIntensity = 0.1f;
                RenderSettings.fog = false;
                RenderSettings.sun = null;

                if (mainCamera != null)
                {
                    mainCamera.clearFlags = CameraClearFlags.SolidColor;
                    mainCamera.backgroundColor = DarkTheaterBg;
                }
            }
        }

        public void ApplyTimeOfDayVisuals(BeachTimeOfDay mode)
        {
            SetTimeOfDay(mode);
        }

        public void ApplyDynamicSunLighting(bool immediateProbeRefresh = true)
        {
            EnsureDynamicSkyMaterial();

            float elevRad = sunElevationDegrees * Mathf.Deg2Rad;
            float azimRad = sunAzimuthDegrees * Mathf.Deg2Rad;
            float cosElev = Mathf.Cos(elevRad);
            Vector3 sunDir = new Vector3(
                Mathf.Sin(azimRad) * cosElev,
                Mathf.Sin(elevRad),
                Mathf.Cos(azimRad) * cosElev).normalized;

            // Moon rises gracefully across the bay opposite the sun's azimuth when night falls
            float moonElevDeg = Mathf.Clamp(22f - sunElevationDegrees * 0.7f, 14f, 44f);
            float moonAzimDeg = sunAzimuthDegrees + 38f;
            float mElevRad = moonElevDeg * Mathf.Deg2Rad;
            float mAzimRad = moonAzimDeg * Mathf.Deg2Rad;
            Vector3 moonDir = new Vector3(
                Mathf.Sin(mAzimRad) * Mathf.Cos(mElevRad),
                Mathf.Sin(mElevRad),
                Mathf.Cos(mAzimRad) * Mathf.Cos(mElevRad)).normalized;

            float sunElev = sunDir.y;
            float dayWeight = SmoothStep(-0.06f, 0.24f, sunElev);
            float sunsetBell = Mathf.Exp(-Mathf.Pow((sunElev - 0.055f) * 5.6f, 2f));
            float nightWeight = 1f - SmoothStep(-0.15f, 0.04f, sunElev);
            float midnightWeight = SmoothStep(-9.5f, -16.5f, sunElevationDegrees);

            // 1. Update procedural Dynamic Skybox shader uniforms
            Material activeSky = dynamicSkyboxMaterial != null ? dynamicSkyboxMaterial : beachSkyboxMaterial;
            if (dynamicSkyboxMaterial != null)
            {
                dynamicSkyboxMaterial.SetVector(SunDirId, new Vector4(sunDir.x, sunDir.y, sunDir.z, 0f));
                dynamicSkyboxMaterial.SetVector(MoonDirId, new Vector4(moonDir.x, moonDir.y, moonDir.z, 0f));
                dynamicSkyboxMaterial.SetFloat(CloudCoverageId, cloudCoverage);
                dynamicSkyboxMaterial.SetFloat(CloudSpeedId, cloudSpeed);
                float skyExp = Mathf.Lerp(Mathf.Lerp(1.05f, 1.12f, sunsetBell), 0.48f, midnightWeight);
                dynamicSkyboxMaterial.SetFloat(ExposureId, skyExp);
                dynamicSkyboxMaterial.SetFloat(StarDensityId, Mathf.Lerp(1.15f, 1.55f, SmoothStep(-8f, -16f, sunElevationDegrees)));
                dynamicSkyboxMaterial.SetFloat(MilkyWayIntensityId, Mathf.Lerp(0.60f, 0.95f, SmoothStep(-8f, -16f, sunElevationDegrees)));
            }

            // 2. Drive Directional Light (tracks Sun by day/sunset, softly switches to Moon by night)
            bool useMoonLight = sunElev < -0.045f;
            Vector3 activeLightDir = useMoonLight ? moonDir : sunDir;

            Color dayLightCol = new Color(1.00f, 0.965f, 0.920f, 1f);
            Color sunsetLightCol = new Color(1.00f, 0.620f, 0.340f, 1f);
            Color nightLightCol = new Color(0.42f, 0.58f, 0.92f, 1f);

            Color activeLightCol = Color.Lerp(nightLightCol, dayLightCol, dayWeight);
            activeLightCol = Color.Lerp(activeLightCol, sunsetLightCol, sunsetBell * 0.92f);

            float activeLightIntensity = useMoonLight
                ? Mathf.Lerp(0.36f, 0.08f, SmoothStep(-5f, -16.5f, sunElevationDegrees))
                : Mathf.Lerp(0.45f, 1.85f, Mathf.Pow(Mathf.Clamp01((sunElev + 0.06f) / 0.55f), 0.72f));

            // Deep, crisp shadows across all times of day
            float activeShadowStr = useMoonLight ? 0.88f : Mathf.Lerp(0.86f, 0.95f, dayWeight);

            if (sunLight != null)
            {
                sunLight.transform.rotation = Quaternion.LookRotation(-activeLightDir, Vector3.up);
                sunLight.color = activeLightCol;
                sunLight.intensity = activeLightIntensity;
                sunLight.shadowStrength = activeShadowStr;
            }

            // 3. Atmospheric Fog & Ambient/Reflection levels (Midnight is deep, dark obsidian night!)
            Color dayFog = new Color(0.56f, 0.68f, 0.80f, 1f);
            Color sunsetFog = new Color(0.74f, 0.47f, 0.38f, 1f);
            Color nightFog = Color.Lerp(new Color(0.018f, 0.034f, 0.072f, 1f), new Color(0.004f, 0.007f, 0.018f, 1f), midnightWeight);

            Color fogCol = Color.Lerp(nightFog, dayFog, dayWeight);
            fogCol = Color.Lerp(fogCol, sunsetFog, sunsetBell * 0.88f);
            float fogDens = Mathf.Lerp(0.00125f, beachFogDensity, dayWeight);
            float nightAmb = Mathf.Lerp(0.30f, 0.09f, midnightWeight);
            float ambInt = Mathf.Lerp(nightAmb, beachAmbientIntensity, dayWeight) + sunsetBell * 0.12f;
            float nightRefl = Mathf.Lerp(0.48f, 0.16f, midnightWeight);
            float reflInt = Mathf.Lerp(nightRefl, beachReflectionIntensity, dayWeight);
            float exposureVal = Mathf.Lerp(Mathf.Lerp(0.08f, -0.35f, midnightWeight), 0.32f, dayWeight) + sunsetBell * 0.06f;

            // 4. Campfire & Lantern warmth automatically rise as twilight & night arrive
            float fireBoost = Mathf.Lerp(1.0f, 1.72f, nightWeight) + sunsetBell * 0.30f;
            _activeCampfireIntensity = Mathf.Max(_baseCampfireIntensity * fireBoost, 3.6f * fireBoost);
            _lanternScale = Mathf.Lerp(1.0f, 1.85f, nightWeight) + sunsetBell * 0.25f;

            if (campfireLight != null)
            {
                campfireLight.intensity = _activeCampfireIntensity;
                campfireLight.range = Mathf.Lerp(14.0f, 19.0f, nightWeight);
            }

            if (lanternLights != null)
            {
                for (int i = 0; i < lanternLights.Length; i++)
                {
                    if (lanternLights[i] == null) continue;
                    float baseInt = (_baseLanternIntensities != null && i < _baseLanternIntensities.Length)
                        ? _baseLanternIntensities[i] : 1.9f;
                    lanternLights[i].intensity = baseInt * _lanternScale;
                    lanternLights[i].range = Mathf.Lerp(9.0f, 12.5f, nightWeight);
                }
            }

            // 5. Dynamic Ocean Water Palette & Exact Sun + Moon Reflection Alignment
            Color shallow = Color.Lerp(new Color(0.008f, 0.048f, 0.078f, 1f), new Color(0.032f, 0.265f, 0.295f, 1f), dayWeight);
            Color deep = Color.Lerp(new Color(0.003f, 0.010f, 0.030f, 1f), new Color(0.010f, 0.042f, 0.105f, 1f), dayWeight);
            Color sss = Color.Lerp(new Color(0.030f, 0.088f, 0.128f, 1f), new Color(0.140f, 0.440f, 0.400f, 1f), dayWeight);
            Color sunGlow = Color.Lerp(new Color(1.0f, 0.52f, 0.22f, 1f), new Color(1.0f, 0.94f, 0.80f, 1f), dayWeight);
            sunGlow = Color.Lerp(sunGlow, new Color(1.0f, 0.56f, 0.24f, 1f), sunsetBell * 0.92f);
            Color moonGlow = new Color(0.76f, 0.88f, 1.0f, 1f);

            ApplyOceanPalette(shallow, deep, sss, sunGlow, moonGlow, fogCol, Mathf.Lerp(1.12f, 1.04f, dayWeight), sunDir, moonDir);

            // 6. Horizon fog tint on sand, mountains, and foliage
            if (sandMaterial != null && sandMaterial.HasProperty(HorizonFogColorId))
                sandMaterial.SetColor(HorizonFogColorId, fogCol);
            if (mountainMaterial != null && mountainMaterial.HasProperty(HorizonFogColorId))
                mountainMaterial.SetColor(HorizonFogColorId, fogCol);
            if (foliageMaterials != null)
            {
                for (int i = 0; i < foliageMaterials.Length; i++)
                {
                    if (foliageMaterials[i] != null && foliageMaterials[i].HasProperty(HorizonFogColorId))
                        foliageMaterials[i].SetColor(HorizonFogColorId, fogCol);
                }
            }

            // 7. Global RenderSettings
            RenderSettings.skybox = activeSky;
            RenderSettings.ambientMode = AmbientMode.Skybox;
            RenderSettings.ambientIntensity = ambInt;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.reflectionIntensity = reflInt;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = fogCol;
            RenderSettings.fogDensity = fogDens;
            if (sunLight != null)
                RenderSettings.sun = sunLight;

            if (mainCamera != null)
            {
                mainCamera.clearFlags = activeSky != null ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
                mainCamera.backgroundColor = BeachSkyFallbackBg;
            }

            if (postProcessVolume != null)
            {
                VolumeProfile prof = Application.isPlaying ? postProcessVolume.profile : postProcessVolume.sharedProfile;
                if (prof != null && prof.TryGet<ColorAdjustments>(out var colorAdj))
                {
                    colorAdj.postExposure.overrideState = true;
                    colorAdj.postExposure.value = exposureVal;
                }
            }

            // 8. Refresh Spherical Harmonics + ReflectionProbe (immediate on discrete changes, throttled during slider drags!)
            if (immediateProbeRefresh || !Application.isPlaying)
            {
                _envRefreshDirty = false;
                RefreshEnvironmentLightingImmediate();
            }
            else
            {
                _envRefreshDirty = true;
            }
        }

        private void RefreshEnvironmentLightingImmediate()
        {
            QualitySettings.realtimeReflectionProbes = true;
            DynamicGI.UpdateEnvironment();
            if (skyboxReflectionProbe != null)
            {
                skyboxReflectionProbe.mode = ReflectionProbeMode.Realtime;
                skyboxReflectionProbe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
                skyboxReflectionProbe.timeSlicingMode = ReflectionProbeTimeSlicingMode.NoTimeSlicing;
                skyboxReflectionProbe.boxProjection = false;
                skyboxReflectionProbe.intensity = sunElevationDegrees < -12f ? 0.25f : (sunElevationDegrees < -6f ? 0.58f : 1.05f);
                skyboxReflectionProbe.RenderProbe();
            }
        }

        private void ApplyOceanPalette(
            Color shallow, Color deep, Color sss, Color sunGlow, Color moonGlow, Color fogColor, float reflStrength, Vector3 sunDir, Vector3 moonDir)
        {
            if (oceanMaterial == null)
                return;

            if (oceanMaterial.HasProperty(ShallowColorId)) oceanMaterial.SetColor(ShallowColorId, shallow);
            if (oceanMaterial.HasProperty(DeepColorId)) oceanMaterial.SetColor(DeepColorId, deep);
            if (oceanMaterial.HasProperty(SssColorId)) oceanMaterial.SetColor(SssColorId, sss);
            if (oceanMaterial.HasProperty(SunGlowColorId)) oceanMaterial.SetColor(SunGlowColorId, sunGlow);
            if (oceanMaterial.HasProperty(MoonGlowColorId)) oceanMaterial.SetColor(MoonGlowColorId, moonGlow);
            if (oceanMaterial.HasProperty(HorizonFogColorId)) oceanMaterial.SetColor(HorizonFogColorId, fogColor);
            if (oceanMaterial.HasProperty(ReflectionStrengthId)) oceanMaterial.SetFloat(ReflectionStrengthId, reflStrength);
            if (oceanMaterial.HasProperty(SunDirId)) oceanMaterial.SetVector(SunDirId, new Vector4(sunDir.x, sunDir.y, sunDir.z, 0f));
            if (oceanMaterial.HasProperty(MoonDirId)) oceanMaterial.SetVector(MoonDirId, new Vector4(moonDir.x, moonDir.y, moonDir.z, 0f));
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }
    }
}
