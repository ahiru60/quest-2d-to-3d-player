using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Quest2DTo3D
{
    public enum BeachTimeOfDay
    {
        Day = 0,
        Sunset = 1,
        Night = 2,
        LateNight = 3,
        Dawn = 4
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

        [Header("Additive Environment Scenes")]
        [SerializeField] private bool useAdditiveEnvironmentScenes = true;
        [SerializeField] private string beachSceneName = "BeachEnvironment";
        [SerializeField] private string cinemaLoungeSceneName = "CinemaLounge";
        [SerializeField, Range(0.05f, 1.5f)] private float sceneFadeOutDuration = 0.28f;
        [SerializeField, Range(0.0f, 0.5f)] private float sceneFadeHoldDuration = 0.06f;
        [SerializeField, Range(0.05f, 1.5f)] private float sceneFadeInDuration = 0.34f;
        [SerializeField] private Shader vrScreenFadeShader;

        [Header("Environment Audio & Spatial Sound")]
        [SerializeField, Range(0f, 1f)] private float environmentVolume = 0.35f;
        [SerializeField] private bool spatialSoundEnabled = true;
        [SerializeField] private bool loungeMusicEnabled = true;

        [Header("Movable Sun & Moving Clouds")]
        [SerializeField, Range(-18f, 75f)] private float sunElevationDegrees = 24f;
        [SerializeField, Range(-180f, 180f)] private float sunAzimuthDegrees = 18f;
        [SerializeField, Range(0f, 1f)] private float cloudCoverage = 0.214f;
        [SerializeField, Range(0f, 0.15f)] private float cloudSpeed = 0.024f;
        [SerializeField, Range(0.2f, 8f)] private float timeTransitionDuration = 2.6f;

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
        [SerializeField] private Material shipwreckMaterial;

        [Header("Day Atmosphere Settings")]
        [SerializeField] private Color beachFogColor = new Color(0.56f, 0.65f, 0.74f, 1f);
        [SerializeField] private float beachFogDensity = 0.00105f;
        [SerializeField] private float beachAmbientIntensity = 1.12f;
        [SerializeField] private float beachReflectionIntensity = 0.90f;

        public event Action<float, float> OnSunAnglesChanged;
        public event Action<float> OnEnvironmentVolumeChanged;
        public event Action<bool> OnSpatialSoundChanged;
        public event Action<bool> OnLoungeMusicChanged;
        public event Action<bool> OnBeachActiveChanged;

        public bool IsBeachActive => _isBeachActive;
        public bool IsLoungeActive => !_isBeachActive && (useAdditiveEnvironmentScenes || _activeLoungeBindings != null);
        public BeachTimeOfDay CurrentTimeOfDay => _timeOfDay;
        public float SunElevationDegrees => sunElevationDegrees;
        public float SunAzimuthDegrees => sunAzimuthDegrees;
        public float CloudCoverage => cloudCoverage;
        public float EnvironmentVolume => environmentVolume;
        public bool IsSpatialSoundEnabled => spatialSoundEnabled;
        public bool IsLoungeMusicEnabled => loungeMusicEnabled;
        public string TimeOfDayLabel => _timeOfDay switch
        {
            BeachTimeOfDay.Dawn => "Dawn",
            BeachTimeOfDay.Sunset => "Sunset",
            BeachTimeOfDay.Night => "Night",
            BeachTimeOfDay.LateNight => "Midnight",
            _ => "Day"
        };

        private bool _isBeachActive;
        private BeachTimeOfDay _timeOfDay = BeachTimeOfDay.Day;
        private EnvironmentAudioController _envAudio;
        private BeachSceneBindings _activeBeachBindings;
        private CinemaLoungeSceneBindings _activeLoungeBindings;
        private Coroutine _sceneSwitchCoroutine;
        private bool _hasCompletedInitialSceneLoad;
        private bool _beachOptimizedForQuest;
        private CurvedCinemaScreen _cinemaScreen;
        private VRScreenFader _screenFader;
        private bool _appPaused;
        private bool _appFocused = true;
        private float _activeCampfireIntensity = 3.6f;
        private float _baseCampfireIntensity = 3.6f;
        private float[] _baseLanternIntensities;
        private float _lanternScale = 1.0f;
        private MaterialPropertyBlock _mpb;

        // Smooth time-of-day transition state
        private bool _isTransitioningTime;
        private float _timeTransitionElapsed;
        private float _transStartElev;
        private float _transStartAzim;
        private float _transStartClouds;
        private float _transTargetElev;
        private float _transTargetAzim;
        private float _transTargetClouds;

        // Throttled environment GI / ReflectionProbe refresh so dragging the sun slider never drops below 72 FPS!
        private bool _envRefreshDirty;
        private float _nextEnvRefreshTime;
        private const float MinEnvRefreshInterval = 0.22f;
        private int _startupProbeRefreshesRemaining = 2;
        private float _nextStartupProbeRefreshTime;
        private float _flickerAccumTime;
        private const float FlickerUpdateInterval = 1f / 30f;

        // Authored daytime ocean material defaults captured from BeachOceanWater.mat so the APK
        // always matches the Unity Editor look instead of overwriting it with hardcoded colors/reflections.
        private bool _hasAuthoredOceanDefaults;
        private Color _authoredOceanShallow = new Color(0.471f, 0.825f, 0.868f, 1f);
        private Color _authoredOceanDeep = new Color(0.107f, 0.306f, 0.443f, 1f);
        private Color _authoredOceanSss = new Color(0.140f, 0.440f, 0.400f, 1f);
        private Color _authoredOceanSunGlow = new Color(0.991f, 0.833f, 0.565f, 1f);
        private Color _authoredOceanMoonGlow = new Color(0.76f, 0.88f, 1.0f, 1f);
        private Color _authoredOceanHorizonFog = new Color(0.399f, 0.502f, 0.575f, 1f);
        private float _authoredOceanReflection = 0.20f;
        private Vector4 _authoredOceanSunDir = new Vector4(0.28f, 0.41f, 0.87f, 0f);
        private Vector4 _authoredOceanMoonDir = new Vector4(-0.36f, 0.32f, 0.87f, 0f);
        private float _authoredSunElevation = 24f;
        private float _authoredSunAzimuth = 18f;
        private float _authoredCloudCoverage = 0.48f;
        private bool _hasAuthoredShipwreckDefaults;
        private Color _authoredShipwreckBaseColor = new Color(0.604f, 0.575f, 0.561f, 1f);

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

#if UNITY_ANDROID && !UNITY_EDITOR
            // CRITICAL Quest Adreno GMEM optimization (preserves 1.40x SSAA + 4x MSAA clarity!):
            // Any active URP Post-Processing Volume forces an extra full-screen 4x MSAA resolve to RAM +
            // UberPost blit at 1.40x stereo resolution (halving FPS on Quest). Disable post-processing on
            // Quest so URP renders directly into the XR swapchain in a single on-chip GMEM pass.
            if (postProcessVolume != null)
                postProcessVolume.enabled = false;
            if (mainCamera != null && mainCamera.TryGetComponent<UniversalAdditionalCameraData>(out var camData))
                camData.renderPostProcessing = false;

            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
            {
                urp.shadowCascadeCount = 1;
                urp.shadowDistance = 12f;
            }

            // Cut wasteful real-time shadow casters on Quest (227 -> ~25 hero casters within 18m shadow distance!)
            if (beachRoot != null)
            {
                OptimizeBeachRenderersForQuest();
                _beachOptimizedForQuest = true;
            }
#endif

            _mpb = new MaterialPropertyBlock();
            CaptureAuthoredOceanMaterialDefaults();
            CaptureAuthoredShipwreckDefaults();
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

            // Always start from the exact values authored in the Unity Editor (clear any stale PlayerPrefs)
            _authoredSunElevation = sunElevationDegrees;
            _authoredSunAzimuth = sunAzimuthDegrees;
            _authoredCloudCoverage = cloudCoverage;

            UserPreferences.ClearBeachEnvironment();
            if (UserPreferences.TryGetEnvironmentVolume(out float savedEnvVol))
                environmentVolume = savedEnvVol;
            if (UserPreferences.TryGetSpatialSoundEnabled(out bool savedSpatial))
                spatialSoundEnabled = savedSpatial;
            if (UserPreferences.TryGetLoungeMusicEnabled(out bool savedLoungeMusic))
                loungeMusicEnabled = savedLoungeMusic;

            _timeOfDay = ClassifyTimeOfDayFromSunAngles(sunElevationDegrees, sunAzimuthDegrees);
            SetBeachEnabled(startInBeachEnvironment);

            _envAudio = GetComponent<EnvironmentAudioController>();
            if (_envAudio == null)
                _envAudio = gameObject.AddComponent<EnvironmentAudioController>();
            _envAudio.Initialize(
                campfireLight != null ? campfireLight.transform : null,
                _isBeachActive,
                _timeOfDay,
                environmentVolume,
                spatialSoundEnabled,
                IsLoungeActive,
                loungeMusicEnabled);

            _startupProbeRefreshesRemaining = 2;
            _nextStartupProbeRefreshTime = Time.unscaledTime + 0.15f;
        }

        private void CaptureAuthoredOceanMaterialDefaults()
        {
            if (_hasAuthoredOceanDefaults || oceanMaterial == null)
                return;

            if (oceanMaterial.HasProperty(ShallowColorId)) _authoredOceanShallow = oceanMaterial.GetColor(ShallowColorId);
            if (oceanMaterial.HasProperty(DeepColorId)) _authoredOceanDeep = oceanMaterial.GetColor(DeepColorId);
            if (oceanMaterial.HasProperty(SssColorId)) _authoredOceanSss = oceanMaterial.GetColor(SssColorId);
            if (oceanMaterial.HasProperty(SunGlowColorId)) _authoredOceanSunGlow = oceanMaterial.GetColor(SunGlowColorId);
            if (oceanMaterial.HasProperty(MoonGlowColorId)) _authoredOceanMoonGlow = oceanMaterial.GetColor(MoonGlowColorId);
            if (oceanMaterial.HasProperty(HorizonFogColorId)) _authoredOceanHorizonFog = oceanMaterial.GetColor(HorizonFogColorId);
            if (oceanMaterial.HasProperty(ReflectionStrengthId)) _authoredOceanReflection = oceanMaterial.GetFloat(ReflectionStrengthId);
            if (oceanMaterial.HasProperty(SunDirId)) _authoredOceanSunDir = oceanMaterial.GetVector(SunDirId);
            if (oceanMaterial.HasProperty(MoonDirId)) _authoredOceanMoonDir = oceanMaterial.GetVector(MoonDirId);
            _hasAuthoredOceanDefaults = true;
        }

        private void CaptureAuthoredShipwreckDefaults()
        {
            if (_hasAuthoredShipwreckDefaults || shipwreckMaterial == null)
                return;

            if (shipwreckMaterial.HasProperty(BaseColorId))
                _authoredShipwreckBaseColor = shipwreckMaterial.GetColor(BaseColorId);
            _hasAuthoredShipwreckDefaults = true;
        }

        private void Start()
        {
            // On Meta Quest OpenXR/Vulkan, Awake() runs before the XR session & skybox shaders finish initializing.
            // Force a clean probe + SH GI refresh in Start() so reflections are never black/stale!
            RefreshEnvironmentLightingImmediate();
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            _appPaused = pauseStatus;
            if (pauseStatus)
                UserPreferences.SaveNow();
            else if (_appFocused)
                _envAudio?.SetAppSuspended(false);
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            _appFocused = hasFocus;
            if (!hasFocus)
                UserPreferences.SaveNow();
            else if (!_appPaused)
                _envAudio?.SetAppSuspended(false);
        }

        private void OnApplicationQuit()
        {
            UserPreferences.SaveNow();
            _envAudio?.Shutdown();
        }

        private void OnDestroy()
        {
            UserPreferences.SaveNow();
            _envAudio?.Shutdown();
#if UNITY_EDITOR
            // Restore authored BeachOceanWater.mat properties when exiting Play Mode so the asset on disk stays untouched
            if (_hasAuthoredOceanDefaults && oceanMaterial != null)
            {
                ApplyOceanPalette(
                    _authoredOceanShallow,
                    _authoredOceanDeep,
                    _authoredOceanSss,
                    _authoredOceanSunGlow,
                    _authoredOceanMoonGlow,
                    _authoredOceanHorizonFog,
                    _authoredOceanReflection,
                    new Vector3(_authoredOceanSunDir.x, _authoredOceanSunDir.y, _authoredOceanSunDir.z),
                    new Vector3(_authoredOceanMoonDir.x, _authoredOceanMoonDir.y, _authoredOceanMoonDir.z));
            }
            if (_hasAuthoredShipwreckDefaults && shipwreckMaterial != null && shipwreckMaterial.HasProperty(BaseColorId))
            {
                shipwreckMaterial.SetColor(BaseColorId, _authoredShipwreckBaseColor);
            }
#endif
        }

        private static BeachTimeOfDay ClassifyTimeOfDayFromSunAngles(float elevDeg, float azimDeg)
        {
            if (elevDeg >= 14f) return BeachTimeOfDay.Day;
            if (elevDeg >= -1.5f) return azimDeg < -5f ? BeachTimeOfDay.Dawn : BeachTimeOfDay.Sunset;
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

            // Smoothly interpolate sun angles & cloud coverage when transitioning between Time-of-Day presets
            if (_isTransitioningTime)
            {
                _timeTransitionElapsed += Time.unscaledDeltaTime;
                float rawT = timeTransitionDuration > 0.05f
                    ? Mathf.Clamp01(_timeTransitionElapsed / timeTransitionDuration)
                    : 1f;
                float easeT = rawT * rawT * (3f - 2f * rawT);

                sunElevationDegrees = Mathf.Lerp(_transStartElev, _transTargetElev, easeT);
                sunAzimuthDegrees = Mathf.LerpAngle(_transStartAzim, _transTargetAzim, easeT);
                cloudCoverage = Mathf.Lerp(_transStartClouds, _transTargetClouds, easeT);

                bool finished = rawT >= 1f;
                if (finished)
                {
                    sunElevationDegrees = _transTargetElev;
                    sunAzimuthDegrees = _transTargetAzim;
                    cloudCoverage = _transTargetClouds;
                    _isTransitioningTime = false;
                }

                ApplyDynamicSunLighting(immediateProbeRefresh: finished);
                OnSunAnglesChanged?.Invoke(sunElevationDegrees, sunAzimuthDegrees);
            }

            // Guaranteed post-startup probe/GI warm refresh on Quest OpenXR once first frames have rendered
            if (_startupProbeRefreshesRemaining > 0 && Time.unscaledTime >= _nextStartupProbeRefreshTime)
            {
                _startupProbeRefreshesRemaining--;
                _nextStartupProbeRefreshTime = Time.unscaledTime + 0.45f;
                RefreshEnvironmentLightingImmediate();
            }

            // Process debounced GI / ReflectionProbe refresh cleanly without frame spikes (time-sliced!)
            if (_envRefreshDirty && Time.unscaledTime >= _nextEnvRefreshTime)
            {
                _envRefreshDirty = false;
                _nextEnvRefreshTime = Time.unscaledTime + MinEnvRefreshInterval;
                RefreshEnvironmentLightingImmediate(timeSliced: true);
            }

            if (!_isBeachActive)
                return;

            // Throttle slow organic campfire flicker to 30 Hz (saves CPU + RenderThread MPB churn at 72-90 Hz)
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
        }

        public void ToggleEnvironment()
        {
            SetBeachEnabled(!_isBeachActive);
        }

        public void CycleTimeOfDay()
        {
            BeachTimeOfDay next = _timeOfDay switch
            {
                BeachTimeOfDay.Day => BeachTimeOfDay.Sunset,
                BeachTimeOfDay.Sunset => BeachTimeOfDay.Night,
                BeachTimeOfDay.Night => BeachTimeOfDay.LateNight,
                BeachTimeOfDay.LateNight => BeachTimeOfDay.Dawn,
                BeachTimeOfDay.Dawn => BeachTimeOfDay.Day,
                _ => BeachTimeOfDay.Day
            };
            SetTimeOfDay(next, immediate: false);
        }

        private void GetTimeOfDayPreset(BeachTimeOfDay mode, out float targetElev, out float targetAzim, out float targetClouds)
        {
            if (!_isBeachActive && _activeLoungeBindings != null)
            {
                _activeLoungeBindings.GetTimeOfDayPreset(mode, out targetElev, out targetAzim, out targetClouds);
                return;
            }

            targetElev = _authoredSunElevation;
            targetAzim = _authoredSunAzimuth;
            targetClouds = _authoredCloudCoverage;

            switch (mode)
            {
                case BeachTimeOfDay.Dawn:
                    // Sun half-risen on the left ocean horizon
                    targetElev = 0.25f;
                    targetAzim = -34f;
                    targetClouds = 0.44f;
                    break;
                case BeachTimeOfDay.Day:
                    targetElev = _authoredSunElevation;
                    targetAzim = _authoredSunAzimuth;
                    targetClouds = _authoredCloudCoverage;
                    break;
                case BeachTimeOfDay.Sunset:
                    targetElev = 5.5f;
                    targetAzim = 14f;
                    targetClouds = 0.52f;
                    break;
                case BeachTimeOfDay.Night:
                    targetElev = -8.5f;
                    targetAzim = 32f;
                    targetClouds = 0.34f;
                    break;
                case BeachTimeOfDay.LateNight:
                    targetElev = -16f;
                    targetAzim = -28f;
                    targetClouds = 0.22f;
                    break;
            }
        }

        public void SetTimeOfDay(BeachTimeOfDay mode, bool immediate = false)
        {
            _timeOfDay = mode;
            GetTimeOfDayPreset(mode, out float targetElev, out float targetAzim, out float targetClouds);

            if (!immediate && Application.isPlaying && timeTransitionDuration > 0.05f)
            {
                _transStartElev = sunElevationDegrees;
                _transStartAzim = sunAzimuthDegrees;
                _transStartClouds = cloudCoverage;
                _transTargetElev = targetElev;
                _transTargetAzim = targetAzim;
                _transTargetClouds = targetClouds;
                _timeTransitionElapsed = 0f;
                _isTransitioningTime = true;
                _envAudio?.SetEnvironmentState(_isBeachActive, _timeOfDay, IsLoungeActive);
                return;
            }

            _isTransitioningTime = false;
            sunElevationDegrees = targetElev;
            sunAzimuthDegrees = targetAzim;
            cloudCoverage = targetClouds;
            ApplyDynamicSunLighting(immediateProbeRefresh: true);
            _envAudio?.SetEnvironmentState(_isBeachActive, _timeOfDay, IsLoungeActive);
            OnSunAnglesChanged?.Invoke(sunElevationDegrees, sunAzimuthDegrees);
        }

        public void SetEnvironmentVolume(float volume)
        {
            float clamped = Mathf.Clamp01(volume);
            if (Mathf.Abs(clamped - environmentVolume) < 0.0005f)
                return;

            environmentVolume = clamped;
            UserPreferences.SetEnvironmentVolume(environmentVolume);
            _envAudio?.SetVolume(environmentVolume);
            OnEnvironmentVolumeChanged?.Invoke(environmentVolume);
        }

        public void SetSpatialSoundEnabled(bool enabled)
        {
            if (spatialSoundEnabled == enabled)
                return;

            spatialSoundEnabled = enabled;
            UserPreferences.SetSpatialSoundEnabled(spatialSoundEnabled);
            _envAudio?.SetSpatialSoundEnabled(spatialSoundEnabled);
            OnSpatialSoundChanged?.Invoke(spatialSoundEnabled);
        }

        public void ToggleSpatialSound()
        {
            SetSpatialSoundEnabled(!spatialSoundEnabled);
        }

        public void SetLoungeMusicEnabled(bool enabled)
        {
            if (loungeMusicEnabled == enabled)
                return;

            loungeMusicEnabled = enabled;
            UserPreferences.SetLoungeMusicEnabled(loungeMusicEnabled);
            _envAudio?.SetLoungeMusicEnabled(loungeMusicEnabled);
            OnLoungeMusicChanged?.Invoke(loungeMusicEnabled);
        }

        public void ToggleLoungeMusic()
        {
            SetLoungeMusicEnabled(!loungeMusicEnabled);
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
            _isTransitioningTime = false;
            float clampedElev = Mathf.Clamp(elevationDegrees, -18f, 75f);
            float clampedAzim = Mathf.Clamp(azimuthDegrees, -180f, 180f);
            if (Mathf.Abs(clampedElev - sunElevationDegrees) < 0.05f &&
                Mathf.Abs(clampedAzim - sunAzimuthDegrees) < 0.05f)
                return;

            sunElevationDegrees = clampedElev;
            sunAzimuthDegrees = clampedAzim;

            // Classify nearest TimeOfDay label from live sun height
            _timeOfDay = ClassifyTimeOfDayFromSunAngles(sunElevationDegrees, sunAzimuthDegrees);
            _envAudio?.SetEnvironmentState(_isBeachActive, _timeOfDay, IsLoungeActive);

            ApplyDynamicSunLighting(immediateProbeRefresh: false);
            OnSunAnglesChanged?.Invoke(sunElevationDegrees, sunAzimuthDegrees);
        }

        public void SetCloudCoverage(float coverage)
        {
            cloudCoverage = Mathf.Clamp01(coverage);
            if (dynamicSkyboxMaterial != null)
                dynamicSkyboxMaterial.SetFloat(CloudCoverageId, cloudCoverage);
        }

        public void SetBeachEnabled(bool enabled)
        {
            _isBeachActive = enabled;

            if (useAdditiveEnvironmentScenes && Application.isPlaying &&
                !string.IsNullOrEmpty(beachSceneName) && !string.IsNullOrEmpty(cinemaLoungeSceneName))
            {
                if (_sceneSwitchCoroutine != null)
                    StopCoroutine(_sceneSwitchCoroutine);
                _sceneSwitchCoroutine = StartCoroutine(SwitchAdditiveEnvironmentSceneRoutine(enabled));
            }
            else
            {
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
                else if (_activeLoungeBindings != null)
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

            _envAudio?.SetEnvironmentState(_isBeachActive, _timeOfDay, IsLoungeActive);
            OnBeachActiveChanged?.Invoke(_isBeachActive);
        }

        private IEnumerator SwitchAdditiveEnvironmentSceneRoutine(bool loadBeach)
        {
            string targetSceneName = loadBeach ? beachSceneName : cinemaLoungeSceneName;
            string otherSceneName = loadBeach ? cinemaLoungeSceneName : beachSceneName;

            bool useFade = _hasCompletedInitialSceneLoad;
            if (useFade)
            {
                if (mainCamera == null)
                    mainCamera = Camera.main;
                if (_screenFader == null)
                    _screenFader = VRScreenFader.GetOrCreate(mainCamera, vrScreenFadeShader);
                if (_screenFader != null)
                    yield return _screenFader.FadeOut(sceneFadeOutDuration);
            }

            Scene targetScene = SceneManager.GetSceneByName(targetSceneName);
            if (!targetScene.isLoaded)
            {
                AsyncOperation loadOp = SceneManager.LoadSceneAsync(targetSceneName, LoadSceneMode.Additive);
                if (loadOp != null)
                {
                    while (!loadOp.isDone)
                        yield return null;
                }
                targetScene = SceneManager.GetSceneByName(targetSceneName);
            }

            if (targetScene.IsValid() && targetScene.isLoaded)
            {
                SceneManager.SetActiveScene(targetScene);
                BindLoadedEnvironmentScene(targetScene, loadBeach);
            }

            Scene otherScene = SceneManager.GetSceneByName(otherSceneName);
            if (otherScene.IsValid() && otherScene.isLoaded)
            {
                AsyncOperation unloadOp = SceneManager.UnloadSceneAsync(otherScene);
                if (unloadOp != null)
                {
                    while (!unloadOp.isDone)
                        yield return null;
                }
            }

            if (loadBeach)
                _activeLoungeBindings = null;
            else
                _activeBeachBindings = null;

            // Snap to the newly loaded location's tailored sun angle & cloud preset for the current time of day
            _isTransitioningTime = false;
            GetTimeOfDayPreset(_timeOfDay, out sunElevationDegrees, out sunAzimuthDegrees, out cloudCoverage);
            ApplyDynamicSunLighting(immediateProbeRefresh: true);
            OnSunAnglesChanged?.Invoke(sunElevationDegrees, sunAzimuthDegrees);
            _envAudio?.Initialize(
                campfireLight != null ? campfireLight.transform : null,
                _isBeachActive,
                _timeOfDay,
                environmentVolume,
                spatialSoundEnabled,
                IsLoungeActive,
                loungeMusicEnabled,
                _activeLoungeBindings != null && _activeLoungeBindings.frontRailingRoot != null
                    ? _activeLoungeBindings.frontRailingRoot.transform
                    : null);

            // Resolve any screen & HUD clipping against the newly loaded scene's colliders while faded to black
            Physics.SyncTransforms();
            Transform head = mainCamera != null ? mainCamera.transform : (Camera.main != null ? Camera.main.transform : null);
            if (_cinemaScreen == null)
                _cinemaScreen = FindAnyObjectByType<CurvedCinemaScreen>();
            if (_cinemaScreen != null)
            {
                _cinemaScreen.ResolveSceneCollisionAfterTransition(head);
            }
            var hudPanels = FindObjectsByType<MovableHudPanel>();
            for (int i = 0; i < hudPanels.Length; i++)
            {
                hudPanels[i]?.ResolveCollisions(head, isSceneTransition: true);
            }

            _hasCompletedInitialSceneLoad = true;

            if (useFade && _screenFader != null)
            {
                if (sceneFadeHoldDuration > 0.005f)
                    yield return new WaitForSecondsRealtime(sceneFadeHoldDuration);
                yield return _screenFader.FadeIn(sceneFadeInDuration);
            }

            _sceneSwitchCoroutine = null;
        }

        private void BindLoadedEnvironmentScene(Scene scene, bool isBeach)
        {
            var roots = scene.GetRootGameObjects();
            if (isBeach)
            {
                _activeBeachBindings = null;
                for (int i = 0; i < roots.Length; i++)
                {
                    var b = roots[i].GetComponentInChildren<BeachSceneBindings>(true);
                    if (b != null)
                    {
                        _activeBeachBindings = b;
                        break;
                    }
                }

                if (_activeBeachBindings != null)
                {
                    beachRoot = _activeBeachBindings.beachRoot;
                    sunLight = _activeBeachBindings.sunLight;
                    skyboxReflectionProbe = _activeBeachBindings.skyboxReflectionProbe;
                    postProcessVolume = _activeBeachBindings.postProcessVolume;
                    campfireLight = _activeBeachBindings.campfireLight;
                    lanternLights = _activeBeachBindings.lanternLights;
                    campfireEmberRenderer = _activeBeachBindings.campfireEmberRenderer;
                    lanternCandleRenderers = _activeBeachBindings.lanternCandleRenderers;
                    oceanMaterial = _activeBeachBindings.oceanMaterial;
                    sandMaterial = _activeBeachBindings.sandMaterial;
                    mountainMaterial = _activeBeachBindings.mountainMaterial;
                    foliageMaterials = _activeBeachBindings.foliageMaterials;
                    shipwreckMaterial = _activeBeachBindings.shipwreckMaterial;

                    if (beachRoot != null)
                        beachRoot.SetActive(true);
                    if (sunLight != null)
                        sunLight.gameObject.SetActive(true);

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

                    CaptureAuthoredOceanMaterialDefaults();
                    CaptureAuthoredShipwreckDefaults();

#if UNITY_ANDROID && !UNITY_EDITOR
                    if (postProcessVolume != null)
                        postProcessVolume.enabled = false;
                    if (!_beachOptimizedForQuest && beachRoot != null)
                    {
                        OptimizeBeachRenderersForQuest();
                        _beachOptimizedForQuest = true;
                    }
#endif
                }
            }
            else
            {
                _activeLoungeBindings = null;
                for (int i = 0; i < roots.Length; i++)
                {
                    var l = roots[i].GetComponentInChildren<CinemaLoungeSceneBindings>(true);
                    if (l != null)
                    {
                        _activeLoungeBindings = l;
                        break;
                    }
                }

                if (_activeLoungeBindings != null)
                {
                    if (_activeLoungeBindings.loungeRoot != null)
                        _activeLoungeBindings.loungeRoot.SetActive(true);
                    _activeLoungeBindings.InitializeForRuntime();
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
                float skyExp = Mathf.Lerp(Mathf.Lerp(1.05f, 1.12f, sunsetBell), 0.28f, midnightWeight);
                dynamicSkyboxMaterial.SetFloat(ExposureId, skyExp);
                dynamicSkyboxMaterial.SetFloat(StarDensityId, Mathf.Lerp(1.15f, 1.55f, SmoothStep(-8f, -16f, sunElevationDegrees)));
                dynamicSkyboxMaterial.SetFloat(MilkyWayIntensityId, Mathf.Lerp(0.60f, 0.95f, SmoothStep(-8f, -16f, sunElevationDegrees)));
            }

            // 2. If CinemaLounge is active, delegate to its distinct architectural lighting profile
            if (!_isBeachActive)
            {
                if (_activeLoungeBindings != null)
                {
                    _activeLoungeBindings.ApplyDynamicLighting(
                        sunDir,
                        moonDir,
                        sunElevationDegrees,
                        dayWeight,
                        sunsetBell,
                        nightWeight,
                        midnightWeight,
                        activeSky,
                        mainCamera);
                }
                else
                {
                    RenderSettings.skybox = activeSky;
                    RenderSettings.ambientMode = AmbientMode.Skybox;
                    RenderSettings.ambientIntensity = Mathf.Lerp(0.18f, 0.78f, dayWeight);
                    RenderSettings.reflectionIntensity = Mathf.Lerp(0.32f, 0.85f, dayWeight);
                    if (mainCamera != null)
                    {
                        mainCamera.clearFlags = activeSky != null ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
                        mainCamera.backgroundColor = DarkTheaterBg;
                    }
                }

                if (immediateProbeRefresh || !Application.isPlaying)
                {
                    _envRefreshDirty = false;
                    RefreshEnvironmentLightingImmediate();
                }
                else
                {
                    _envRefreshDirty = true;
                }
                return;
            }

            // 2b. Drive Beach Directional Light (tracks Sun by day/sunset, softly switches to Moon by night)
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
            // In bright daytime, dim & disable point lights so URP skips costly _ADDITIONAL_LIGHTS loops!
            float duskNightFactor = 1f - SmoothStep(0.18f, 0.80f, dayWeight);
            float fireBoost = Mathf.Lerp(0.0f, 1.72f, duskNightFactor) + sunsetBell * 0.45f;
            _activeCampfireIntensity = Mathf.Max(_baseCampfireIntensity * fireBoost, 3.6f * fireBoost);
            _lanternScale = Mathf.Lerp(0.0f, 1.85f, duskNightFactor) + sunsetBell * 0.35f;

            if (campfireLight != null)
            {
                bool enableCampfireLight = _activeCampfireIntensity > 0.05f;
                campfireLight.enabled = enableCampfireLight;
                if (enableCampfireLight)
                {
                    campfireLight.intensity = _activeCampfireIntensity;
                    campfireLight.range = 2.48f;
                }
            }

            if (lanternLights != null)
            {
                bool enableLanterns = _lanternScale > 0.02f;
                for (int i = 0; i < lanternLights.Length; i++)
                {
                    if (lanternLights[i] == null) continue;
                    lanternLights[i].enabled = enableLanterns;
#if UNITY_ANDROID && !UNITY_EDITOR
                    // Never cast 6-face cubemap shadows from point lights on Quest mobile
                    if (lanternLights[i].shadows != LightShadows.None)
                        lanternLights[i].shadows = LightShadows.None;
#endif
                    if (!enableLanterns) continue;
                    float baseInt = (_baseLanternIntensities != null && i < _baseLanternIntensities.Length)
                        ? _baseLanternIntensities[i] : 1.9f;
                    lanternLights[i].intensity = baseInt * _lanternScale;
                    lanternLights[i].range = Mathf.Lerp(9.0f, 12.5f, nightWeight);
                }
            }

            // Keep terrace lantern candle glows steady (no flicker/fluctuation)
            if (_lanternScale > 0.01f && lanternCandleRenderers != null)
            {
                if (_mpb == null) _mpb = new MaterialPropertyBlock();
                float nightBoost = sunElevationDegrees < 4f ? 1.45f : 1.0f;
                float glow = 0.90f * nightBoost;
                Color c = new Color(1.0f * glow, 0.74f * glow, 0.36f * glow, 1f);
                for (int i = 0; i < lanternCandleRenderers.Length; i++)
                {
                    var r = lanternCandleRenderers[i];
                    if (r == null || !r.enabled) continue;
                    r.GetPropertyBlock(_mpb);
                    _mpb.SetColor(BaseColorId, c);
                    _mpb.SetColor(ColorId, c);
                    r.SetPropertyBlock(_mpb);
                }
            }

            // 5. Dynamic Ocean Water Palette & Exact Sun + Moon Reflection Alignment
            // Preserves the exact BeachOceanWater.mat values authored in the Editor for Day,
            // and blends smoothly into Sunset/Night when the sun lowers.
            CaptureAuthoredOceanMaterialDefaults();
            Color nightShallow = new Color(
                _authoredOceanShallow.r * 0.04f,
                _authoredOceanShallow.g * 0.07f,
                _authoredOceanShallow.b * 0.11f, 1f);
            Color nightDeep = new Color(
                _authoredOceanDeep.r * 0.04f,
                _authoredOceanDeep.g * 0.05f,
                _authoredOceanDeep.b * 0.08f, 1f);
            Color nightSss = new Color(
                _authoredOceanSss.r * 0.18f,
                _authoredOceanSss.g * 0.20f,
                _authoredOceanSss.b * 0.30f, 1f);

            Color shallow = Color.Lerp(nightShallow, _authoredOceanShallow, dayWeight);
            Color deep = Color.Lerp(nightDeep, _authoredOceanDeep, dayWeight);
            Color sss = Color.Lerp(nightSss, _authoredOceanSss, dayWeight);
            Color sunGlow = Color.Lerp(new Color(1.0f, 0.52f, 0.22f, 1f), _authoredOceanSunGlow, dayWeight);
            sunGlow = Color.Lerp(sunGlow, new Color(1.0f, 0.56f, 0.24f, 1f), sunsetBell * 0.92f);
            Color moonGlow = _authoredOceanMoonGlow;

            Color oceanHorizonFog = Color.Lerp(nightFog, _authoredOceanHorizonFog, dayWeight);
            oceanHorizonFog = Color.Lerp(oceanHorizonFog, sunsetFog, sunsetBell * 0.88f);
            float oceanRefl = Mathf.Lerp(Mathf.Min(_authoredOceanReflection * 1.15f, 1.12f), _authoredOceanReflection, dayWeight);

            ApplyOceanPalette(shallow, deep, sss, sunGlow, moonGlow, oceanHorizonFog, oceanRefl, sunDir, moonDir);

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

            // 6b. Dynamic day/sunset/night/midnight shading for distant ocean shipwreck
            if (shipwreckMaterial != null && shipwreckMaterial.HasProperty(BaseColorId))
            {
                CaptureAuthoredShipwreckDefaults();
                Color shipNightTint = Color.Lerp(new Color(0.28f, 0.36f, 0.54f, 1f), new Color(0.11f, 0.15f, 0.25f, 1f), midnightWeight);
                Color shipSunsetTint = new Color(1.06f, 0.72f, 0.54f, 1f);
                Color shipTint = Color.Lerp(shipNightTint, Color.white, dayWeight);
                shipTint = Color.Lerp(shipTint, shipSunsetTint, sunsetBell * 0.85f);
                Color finalShipCol = new Color(
                    _authoredShipwreckBaseColor.r * shipTint.r,
                    _authoredShipwreckBaseColor.g * shipTint.g,
                    _authoredShipwreckBaseColor.b * shipTint.b,
                    _authoredShipwreckBaseColor.a);
                shipwreckMaterial.SetColor(BaseColorId, finalShipCol);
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

        private void RefreshEnvironmentLightingImmediate(bool timeSliced = false)
        {
            QualitySettings.realtimeReflectionProbes = true;
            DynamicGI.UpdateEnvironment();
            if (!_isBeachActive && _activeLoungeBindings != null)
            {
                _activeLoungeBindings.RefreshReflectionProbe(sunElevationDegrees, timeSliced);
                if (Application.isPlaying)
                    VisionOsGlassBackdropProvider.EnsureInstance()?.RequestEnvironmentRefresh(timeSliced);
                return;
            }
            if (skyboxReflectionProbe != null)
            {
                skyboxReflectionProbe.mode = ReflectionProbeMode.Realtime;
                skyboxReflectionProbe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
                skyboxReflectionProbe.timeSlicingMode = timeSliced && Application.isPlaying
                    ? ReflectionProbeTimeSlicingMode.IndividualFaces
                    : ReflectionProbeTimeSlicingMode.NoTimeSlicing;
                skyboxReflectionProbe.boxProjection = false;
                skyboxReflectionProbe.intensity = sunElevationDegrees < -12f ? 0.25f : (sunElevationDegrees < -6f ? 0.58f : 1.05f);
                skyboxReflectionProbe.RenderProbe();
            }
            if (Application.isPlaying)
                VisionOsGlassBackdropProvider.EnsureInstance()?.RequestEnvironmentRefresh(timeSliced);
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

        private void OptimizeBeachRenderersForQuest()
        {
            if (beachRoot == null)
                return;

            var renderers = beachRoot.GetComponentsInChildren<Renderer>(true);
            int disabledShadows = 0;
            int thinnedFoliage = 0;
            int fernCounter = 0;
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;

                string n = r.name.ToLowerInvariant();
                float distFromOrigin = r.bounds.center.magnitude;

                bool isDenseGroundFoliage = n.Contains("fern") || n.Contains("grass");
                if (isDenseGroundFoliage)
                {
                    fernCounter++;
                    // Thin redundant overlapping alpha-clipped ferns/grass on Quest (cuts ~100+ overdraw draw calls)
                    if (distFromOrigin > 22f || (fernCounter % 2 == 0))
                    {
                        r.enabled = false;
                        thinnedFoliage++;
                        continue;
                    }
                }

                bool isAnyFoliage =
                    isDenseGroundFoliage || n.Contains("monstera") || n.Contains("banana") ||
                    n.Contains("bush") || n.Contains("palm") || n.Contains("tree");

                bool neverCastShadow =
                    n.Contains("ocean") || n.Contains("water") || n.Contains("sand") ||
                    n.Contains("mountain") || n.Contains("cliff") || n.Contains("island") ||
                    n.Contains("horizon") || isAnyFoliage ||
                    n.Contains("flame") || n.Contains("ember") || n.Contains("glow") ||
                    n.Contains("candle") || n.Contains("pebble") || n.Contains("rock") ||
                    n.Contains("boulder") || distFromOrigin > 13f;

                if (neverCastShadow && r.shadowCastingMode != ShadowCastingMode.Off)
                {
                    r.shadowCastingMode = ShadowCastingMode.Off;
                    disabledShadows++;
                }

                // Skip real-time shadow receiving on foliage & distant scenery to save per-pixel shadow fetches
                if (isAnyFoliage || distFromOrigin > 15f || n.Contains("mountain") || n.Contains("island") || n.Contains("horizon") || n.Contains("ocean"))
                {
                    r.receiveShadows = false;
                }
            }

            if (disabledShadows > 0 || thinnedFoliage > 0)
                Debug.Log($"[BeachEnvironment] Quest optimization: disabled {disabledShadows} shadow casters, thinned {thinnedFoliage} redundant foliage renderers.");
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }
    }
}
