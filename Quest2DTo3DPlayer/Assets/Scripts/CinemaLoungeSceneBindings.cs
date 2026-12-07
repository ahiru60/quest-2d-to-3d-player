using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Quest2DTo3D
{
    /// <summary>
    /// Scene-local lighting & atmosphere controller placed in CinemaLounge.unity.
    /// Provides a distinct modern architectural lighting profile (directional sky/sun key,
    /// recessed warm ceiling cove & wall accent lights, architectural fog & reflections)
    /// driven by the shared Dynamic Sky and HUD Time-of-Day / Sun sliders.
    /// </summary>
    public class CinemaLoungeSceneBindings : MonoBehaviour
    {
        [Header("Scene Objects")]
        public GameObject loungeRoot;
        public GameObject cityRoot;
        public Light sunLight;
        public ReflectionProbe reflectionProbe;
        public Volume postProcessVolume;

        [Header("City Skyline Visibility")]
        [SerializeField] private float cityFarClipPlane = 12000f;

        [Header("Cinema Lounge World-Location Sun Presets (Elev, Azim, Clouds)")]
        [SerializeField] private Vector3 dawnSunPreset = new Vector3(3.5f, -22f, 0.38f);
        [SerializeField] private Vector3 daySunPreset = new Vector3(36f, -48f, 0.28f);
        [SerializeField] private Vector3 sunsetSunPreset = new Vector3(4.5f, 42f, 0.48f);
        [SerializeField] private Vector3 nightSunPreset = new Vector3(-8.5f, -64f, 0.26f);
        [SerializeField] private Vector3 midnightSunPreset = new Vector3(-16.5f, 14f, 0.16f);

        [Header("Auto-Hiding Front Glass Fence")]
        public GameObject frontRailingRoot;
        [SerializeField] private float railingZ = -2.12f;
        [SerializeField] private float fenceHideMarginInside = 0.45f;
        [SerializeField] private float fenceShowHysteresis = 0.25f;

        [Header("Architectural Accent Lighting")]
        public Light[] architecturalLights;
        public Renderer[] accentEmissiveRenderers;

        [Header("Cinema Lounge Lighting Tuning")]
        [SerializeField] private Color dayKeyColor = new Color(0.96f, 0.97f, 1.00f, 1f);
        [SerializeField] private Color sunsetKeyColor = new Color(1.00f, 0.64f, 0.38f, 1f);
        [SerializeField] private Color nightKeyColor = new Color(0.36f, 0.48f, 0.78f, 1f);
        [SerializeField] private Color warmAccentColor = new Color(1.00f, 0.76f, 0.48f, 1f);
        [SerializeField] private Color coolAccentStripColor = new Color(1.00f, 0.82f, 0.56f, 1f);

        [SerializeField] private float daySunIntensity = 1.45f;
        [SerializeField] private float nightMoonIntensity = 0.24f;
        [SerializeField] private float dayAmbientIntensity = 0.78f;
        [SerializeField] private float nightAmbientIntensity = 0.16f;
        [SerializeField] private float dayReflectionIntensity = 0.85f;
        [SerializeField] private float nightReflectionIntensity = 0.35f;

        private float[] _baseAccentIntensities;
        private MaterialPropertyBlock _mpb;
        private CurvedCinemaScreen _cachedScreen;
        private bool _fenceVisible = true;
        private struct CityBuildingOccluder
        {
            public Matrix4x4 worldToLocal;
            public Bounds localBounds;
        }

        private Camera _adjustedCamera;
        private bool _hasStoredCameraSettings;
        private float _originalFarClipPlane = 1000f;
        private bool _originalOcclusionCulling = true;
        private CityBuildingOccluder[] _cityOccluders;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static readonly int CitySunDirId = Shader.PropertyToID("_CitySunDir");
        private static readonly int CityMoonDirId = Shader.PropertyToID("_CityMoonDir");
        private static readonly int CitySunColorId = Shader.PropertyToID("_CitySunColor");
        private static readonly int CityHorizonColorId = Shader.PropertyToID("_CityHorizonColor");
        private static readonly int CityTimeWeightsId = Shader.PropertyToID("_CityTimeWeights");
        private static readonly int CitySunIntensityId = Shader.PropertyToID("_CitySunIntensity");
        private static readonly Color LoungeSkyFallbackBg = new Color(0.03f, 0.04f, 0.07f, 1f);

        public void GetTimeOfDayPreset(BeachTimeOfDay mode, out float elevationDeg, out float azimuthDeg, out float cloudCov)
        {
            Vector3 p = mode switch
            {
                BeachTimeOfDay.Dawn => dawnSunPreset,
                BeachTimeOfDay.Sunset => sunsetSunPreset,
                BeachTimeOfDay.Night => nightSunPreset,
                BeachTimeOfDay.LateNight => midnightSunPreset,
                _ => daySunPreset
            };
            elevationDeg = p.x;
            azimuthDeg = p.y;
            cloudCov = Mathf.Clamp01(p.z);
        }

        public void InitializeForRuntime()
        {
            _mpb ??= new MaterialPropertyBlock();

            EnsureCityVisibleAndOptimized();
            EnsureCameraFarClip(Camera.main);

            if (frontRailingRoot != null)
                _fenceVisible = frontRailingRoot.activeSelf;
            UpdateFenceVisibilityImmediate();

            if (architecturalLights != null && architecturalLights.Length > 0)
            {
                _baseAccentIntensities = new float[architecturalLights.Length];
                for (int i = 0; i < architecturalLights.Length; i++)
                {
                    _baseAccentIntensities[i] = architecturalLights[i] != null ? architecturalLights[i].intensity : 2.2f;
#if UNITY_ANDROID && !UNITY_EDITOR
                    if (architecturalLights[i] != null && architecturalLights[i].shadows != LightShadows.None)
                        architecturalLights[i].shadows = LightShadows.None;
#endif
                }
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            if (postProcessVolume != null)
                postProcessVolume.enabled = false;
#endif
        }

        public void ApplyDynamicLighting(
            Vector3 sunDir,
            Vector3 moonDir,
            float sunElevationDegrees,
            float dayWeight,
            float sunsetBell,
            float nightWeight,
            float midnightWeight,
            Material activeSky,
            Camera mainCamera)
        {
            _mpb ??= new MaterialPropertyBlock();
            if (_baseAccentIntensities == null && architecturalLights != null && architecturalLights.Length > 0)
                InitializeForRuntime();

            float sunElev = sunDir.y;
            bool useMoonLight = sunElev < -0.045f;
            Vector3 activeLightDir = useMoonLight ? moonDir : sunDir;

            Color keyCol = Color.Lerp(nightKeyColor, dayKeyColor, dayWeight);
            keyCol = Color.Lerp(keyCol, sunsetKeyColor, sunsetBell * 0.90f);

            float keyIntensity = useMoonLight
                ? Mathf.Lerp(nightMoonIntensity, 0.08f, SmoothStep(-5f, -16.5f, sunElevationDegrees))
                : Mathf.Lerp(0.35f, daySunIntensity, Mathf.Pow(Mathf.Clamp01((sunElev + 0.06f) / 0.55f), 0.75f));

            // Check if a tall city skyscraper blocks the direct sun from reaching the lounge tiles.
            // City skyline shader still receives the full un-occluded sun intensity, while the
            // lounge's directional sunLight smoothly fades out so blocked sun never casts specular glare on the floor tiles.
            float citySunVisibility = useMoonLight ? 1f : ComputeCitySunVisibility(sunDir);
            float loungeKeyIntensity = keyIntensity * citySunVisibility;

            if (sunLight != null)
            {
                sunLight.gameObject.SetActive(true);
                sunLight.transform.rotation = Quaternion.LookRotation(-activeLightDir, Vector3.up);
                sunLight.color = keyCol;
                sunLight.intensity = loungeKeyIntensity;
                sunLight.shadowStrength = useMoonLight ? 0.65f : Mathf.Lerp(0.75f, 0.88f, dayWeight);
                sunLight.shadowBias = 0.005f;
                sunLight.shadowNormalBias = 0.02f;
                sunLight.shadowNearPlane = 0.1f;
            }

            // Architectural recessed lights & wall sconces warm up smoothly from dusk into night.
            // On Quest mobile, turn off point lights in bright midday so URP skips per-pixel _ADDITIONAL_LIGHTS loops!
            float duskNightFactor = 1f - SmoothStep(0.15f, 0.82f, dayWeight);
#if UNITY_ANDROID && !UNITY_EDITOR
            float dayMinAccent = 0.0f;
#else
            float dayMinAccent = 0.22f;
#endif
            float accentScale = Mathf.Lerp(dayMinAccent, 1.35f, duskNightFactor) + sunsetBell * 0.30f;
            accentScale = Mathf.Lerp(accentScale, accentScale * 0.72f, midnightWeight);

            if (architecturalLights != null)
            {
                for (int i = 0; i < architecturalLights.Length; i++)
                {
                    Light l = architecturalLights[i];
                    if (l == null) continue;
                    float baseInt = (_baseAccentIntensities != null && i < _baseAccentIntensities.Length)
                        ? _baseAccentIntensities[i]
                        : 2.2f;
                    float finalInt = baseInt * accentScale;
                    bool shouldEnable = finalInt > 0.04f;
                    if (l.enabled != shouldEnable)
                        l.enabled = shouldEnable;
                    if (shouldEnable)
                    {
                        l.intensity = finalInt;
                        l.color = Color.Lerp(new Color(1.0f, 0.90f, 0.76f, 1f), warmAccentColor, duskNightFactor);
                    }
                }
            }

            if (accentEmissiveRenderers != null)
            {
                float stripGlow = Mathf.Lerp(0.65f, 2.2f, duskNightFactor) + sunsetBell * 0.35f;
                Color stripBase = coolAccentStripColor * Mathf.Clamp(stripGlow, 0.4f, 1.8f);
                stripBase.a = 1f;
                Color stripEmission = coolAccentStripColor * stripGlow;
                for (int i = 0; i < accentEmissiveRenderers.Length; i++)
                {
                    Renderer r = accentEmissiveRenderers[i];
                    if (r == null) continue;
                    r.GetPropertyBlock(_mpb);
                    _mpb.SetColor(BaseColorId, stripBase);
                    _mpb.SetColor(ColorId, stripBase);
                    _mpb.SetColor(EmissionColorId, stripEmission);
                    r.SetPropertyBlock(_mpb);
                }
            }

            // Crisp architectural horizon fog (cleaner and less humid than the beach)
            Color dayFog = new Color(0.62f, 0.72f, 0.84f, 1f);
            Color sunsetFog = new Color(0.76f, 0.50f, 0.42f, 1f);
            Color nightFog = Color.Lerp(new Color(0.025f, 0.038f, 0.075f, 1f), new Color(0.008f, 0.012f, 0.026f, 1f), midnightWeight);

            Color fogCol = Color.Lerp(nightFog, dayFog, dayWeight);
            fogCol = Color.Lerp(fogCol, sunsetFog, sunsetBell * 0.85f);
            float fogDensity = Mathf.Lerp(0.00022f, 0.00014f, dayWeight);

            // Push live sun/moon angle, shadow, and night-light state to the background city skyline shader
            Shader.SetGlobalVector(CitySunDirId, new Vector4(sunDir.x, sunDir.y, sunDir.z, 1f));
            Shader.SetGlobalVector(CityMoonDirId, new Vector4(moonDir.x, moonDir.y, moonDir.z, 0f));
            Shader.SetGlobalColor(CitySunColorId, keyCol);
            Shader.SetGlobalFloat(CitySunIntensityId, keyIntensity);
            Shader.SetGlobalColor(CityHorizonColorId, fogCol);
            Shader.SetGlobalVector(CityTimeWeightsId, new Vector4(dayWeight, sunsetBell, nightWeight, midnightWeight));

            float nightAmb = Mathf.Lerp(nightAmbientIntensity, 0.08f, midnightWeight);
            float ambInt = Mathf.Lerp(nightAmb, dayAmbientIntensity, dayWeight) + sunsetBell * 0.08f;
            float nightRefl = Mathf.Lerp(nightReflectionIntensity, 0.18f, midnightWeight);
            float reflInt = Mathf.Lerp(nightRefl, dayReflectionIntensity, dayWeight);

            RenderSettings.skybox = activeSky;
            RenderSettings.ambientMode = AmbientMode.Skybox;
            RenderSettings.ambientIntensity = ambInt;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.reflectionIntensity = reflInt;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = fogCol;
            RenderSettings.fogDensity = fogDensity;
            if (sunLight != null)
                RenderSettings.sun = sunLight;

            Camera targetCam = mainCamera != null ? mainCamera : Camera.main;
            if (targetCam != null)
            {
                targetCam.clearFlags = activeSky != null ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
                targetCam.backgroundColor = LoungeSkyFallbackBg;
                EnsureCameraFarClip(targetCam);
            }

            if (postProcessVolume != null)
            {
                VolumeProfile prof = Application.isPlaying ? postProcessVolume.profile : postProcessVolume.sharedProfile;
                if (prof != null && prof.TryGet<ColorAdjustments>(out var colorAdj))
                {
                    colorAdj.postExposure.overrideState = true;
                    colorAdj.postExposure.value = Mathf.Lerp(Mathf.Lerp(0.02f, -0.25f, midnightWeight), 0.18f, dayWeight);
                }
            }
        }

        public void RefreshReflectionProbe(float sunElevationDegrees, bool timeSliced)
        {
            if (reflectionProbe == null) return;
            reflectionProbe.mode = ReflectionProbeMode.Realtime;
            reflectionProbe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
            reflectionProbe.farClipPlane = Mathf.Max(cityFarClipPlane, 1000f);
            reflectionProbe.timeSlicingMode = timeSliced && Application.isPlaying
                ? ReflectionProbeTimeSlicingMode.IndividualFaces
                : ReflectionProbeTimeSlicingMode.NoTimeSlicing;
            reflectionProbe.intensity = sunElevationDegrees < -12f ? 0.35f : (sunElevationDegrees < -6f ? 0.62f : 0.95f);
            reflectionProbe.RenderProbe();
        }

        private void Update()
        {
            if (Application.isPlaying)
                UpdateFenceVisibilityImmediate();
        }

        private void OnDestroy()
        {
            if (_hasStoredCameraSettings && _adjustedCamera != null)
            {
                _adjustedCamera.farClipPlane = _originalFarClipPlane;
                _adjustedCamera.useOcclusionCulling = _originalOcclusionCulling;
                _hasStoredCameraSettings = false;
            }
        }

        private void EnsureCameraFarClip(Camera cam)
        {
            if (cam == null)
                return;

            float minFar = Mathf.Max(cityFarClipPlane, 1000f);
            if (!_hasStoredCameraSettings)
            {
                _adjustedCamera = cam;
                _originalFarClipPlane = cam.farClipPlane;
                _originalOcclusionCulling = cam.useOcclusionCulling;
                _hasStoredCameraSettings = true;
            }

            if (cam.farClipPlane < minFar)
                cam.farClipPlane = minFar;

            // QuestCinema.unity has baked Occlusion Culling for the inner room only,
            // which can cull distant additive city blocks 1000m-5000m away in Game View.
            if (cam.useOcclusionCulling)
                cam.useOcclusionCulling = false;
        }

        private void EnsureCityVisibleAndOptimized()
        {
            if (cityRoot == null)
            {
                Transform searchRoot = loungeRoot != null ? loungeRoot.transform : transform;
                Transform[] allChildren = searchRoot.GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < allChildren.Length; i++)
                {
                    if (string.Equals(allChildren[i].name, "City", System.StringComparison.OrdinalIgnoreCase))
                    {
                        cityRoot = allChildren[i].gameObject;
                        break;
                    }
                }
            }

            if (cityRoot == null)
                return;

            if (!cityRoot.activeSelf)
                cityRoot.SetActive(true);

            Renderer[] cityRenderers = cityRoot.GetComponentsInChildren<Renderer>(true);
            var occluderList = new System.Collections.Generic.List<CityBuildingOccluder>(cityRenderers.Length);
            for (int i = 0; i < cityRenderers.Length; i++)
            {
                Renderer r = cityRenderers[i];
                if (r == null) continue;
                if (!r.enabled) r.enabled = true;
#if UNITY_ANDROID && !UNITY_EDITOR
                // Distant city skyline is 1000m-5000m away (outside Quest's 12m URP shadow map);
                // CitySkylinePBR renders crisp directional & urban canyon shadows directly in the shader.
                r.shadowCastingMode = ShadowCastingMode.Off;
#endif
                // Pre-cache static building transforms & local bounds (zero native interop during sun slider drags on Quest)
                bool isGroundMat = r.sharedMaterial != null &&
                                   string.Equals(r.sharedMaterial.name, "ground", System.StringComparison.OrdinalIgnoreCase);
                if (!isGroundMat && r.bounds.size.y > 25f && r.TryGetComponent<MeshFilter>(out var mf) && mf.sharedMesh != null)
                {
                    occluderList.Add(new CityBuildingOccluder
                    {
                        worldToLocal = mf.transform.worldToLocalMatrix,
                        localBounds = mf.sharedMesh.bounds
                    });
                }
            }
            _cityOccluders = occluderList.ToArray();
        }

        /// <summary>
        /// Meta Quest-friendly soft 5-ray sun-disc visibility test against pre-cached local bounds of
        /// city skyscrapers (pure managed math, zero physics/colliders, zero per-frame cost).
        /// Returns 0 when the sun is fully covered by a building (preventing sun specular glare on tiles)
        /// and 1 when unobstructed.
        /// </summary>
        private float ComputeCitySunVisibility(Vector3 sunDir)
        {
            if (sunDir.y <= -0.02f)
                return 0f;

            if (_cityOccluders == null || _cityOccluders.Length == 0)
                EnsureCityVisibleAndOptimized();
            if (_cityOccluders == null || _cityOccluders.Length == 0)
                return 1f;

            Vector3 origin = reflectionProbe != null
                ? new Vector3(reflectionProbe.transform.position.x, 1.4f, Mathf.Max(reflectionProbe.transform.position.z, -5.0f))
                : new Vector3(0f, 1.4f, -4.0f);

            // Build orthonormal basis around sunDir for a 5-point soft sun-disc sample (~1.2 deg radius)
            Vector3 right = Vector3.Cross(Vector3.up, sunDir);
            if (right.sqrMagnitude < 0.0001f)
                right = Vector3.right;
            else
                right.Normalize();
            Vector3 up = Vector3.Cross(sunDir, right).normalized;

            const float discSpread = 0.021f; // ~1.2 degrees for smooth penumbra around tower edges
            Vector3 d0 = sunDir;
            Vector3 d1 = (sunDir + right * discSpread).normalized;
            Vector3 d2 = (sunDir - right * discSpread).normalized;
            Vector3 d3 = (sunDir + up * discSpread).normalized;
            Vector3 d4 = (sunDir - up * discSpread).normalized;

            int visibleSamples = 0;
            if (!IsRayOccludedByCity(origin, d0)) visibleSamples++;
            if (!IsRayOccludedByCity(origin, d1)) visibleSamples++;
            if (!IsRayOccludedByCity(origin, d2)) visibleSamples++;
            if (!IsRayOccludedByCity(origin, d3)) visibleSamples++;
            if (!IsRayOccludedByCity(origin, d4)) visibleSamples++;

            return visibleSamples * 0.2f;
        }

        private bool IsRayOccludedByCity(Vector3 worldOrigin, Vector3 worldDir)
        {
            for (int i = 0; i < _cityOccluders.Length; i++)
            {
                ref readonly CityBuildingOccluder occ = ref _cityOccluders[i];
                Vector3 localOrigin = occ.worldToLocal.MultiplyPoint3x4(worldOrigin);
                Vector3 localDir = occ.worldToLocal.MultiplyVector(worldDir);
                if (localDir.sqrMagnitude < 1e-12f) continue;

                Ray localRay = new Ray(localOrigin, localDir);
                if (occ.localBounds.IntersectRay(localRay, out float hitDist) && hitDist > 0f)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Automatically hides the front glass balustrade when the cinema screen reaches or moves
        /// outside the pavilion edge, and shows it again when the screen is brought back inside.
        /// </summary>
        public void UpdateFenceVisibilityImmediate()
        {
            if (frontRailingRoot == null)
                return;

            if (_cachedScreen == null)
                _cachedScreen = FindAnyObjectByType<CurvedCinemaScreen>();
            if (_cachedScreen == null)
                return;

            // Check the frontmost Z across left, center, and right of the screen surface
            float maxZ = float.MinValue;
            float[] us = { 0.02f, 0.50f, 0.98f };
            for (int i = 0; i < us.Length; i++)
            {
                _cachedScreen.EvaluateSurfacePointLocal(us[i], 0.5f, out Vector3 locPt, out _, out _);
                float wz = _cachedScreen.transform.TransformPoint(locPt).z;
                if (wz > maxZ) maxZ = wz;
            }

            if (_fenceVisible)
            {
                if (maxZ >= railingZ - fenceHideMarginInside)
                {
                    _fenceVisible = false;
                    frontRailingRoot.SetActive(false);
                }
            }
            else
            {
                if (maxZ < railingZ - fenceHideMarginInside - fenceShowHysteresis)
                {
                    _fenceVisible = true;
                    frontRailingRoot.SetActive(true);
                }
            }
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }
    }
}
