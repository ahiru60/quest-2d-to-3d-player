using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace Quest2DTo3D.Editor
{
    /// <summary>
    /// Non-destructive in-place visual upgrader for QuestCinema.unity:
    /// 1. Enables URP Opaque Texture + HDR + Soft Shadows on PC & Mobile RP Assets for true visionOS glass refraction & PBR realism.
    /// 2. Upgrades all VisionOsGlassUI materials & HUD tints to optical Snell's-law refraction + frosted blur + dispersion.
    /// 3. Removes dry sand reflection, wires Poly Haven AO/Roughness maps, reduces atmospheric density, and enables ACES + subtle Bloom.
    /// 4. Applies triplanar mossy cliff PBR shader to all custom Mountains & Horizon Islands and places GPU-instanced 3D bushes, grass, and moss.
    /// </summary>
    public static class BeachVisualUpgrader
    {
        private const string BeachRootDir = "Assets/Environment/Beach";
        private const string MatDir = "Assets/Environment/Beach/Materials";
        private const string TexDir = "Assets/Environment/Beach/Textures";
        private const string DownDir = "Assets/Environment/Beach/Models/Downloaded";
        private const string GlassMatDir = "Assets/Materials/GlassUI";
        private const string BakedFoliageMeshDir = "Assets/Environment/Beach/Models/MountainFoliageMeshes";
        private const string VolumeProfilePath = "Assets/Settings/BeachCinematicVolumeProfile.asset";

        private static readonly Color CrispHorizonFogColor = new Color(0.56f, 0.65f, 0.74f, 1f);
        private const float ReducedFogDensity = 0.00115f;

        [MenuItem("Quest 2D-to-3D/4. Apply VisionOS Glass, PBR Beach & Mountain Foliage Upgrades")]
        public static void ApplyAllUpgrades()
        {
            ConfigureNewAssetImporters();
            ApplyFastUpgrades();
        }

        public static void ApplyFastUpgrades()
        {
            UpgradeUrpPipelineAssets();
            UpgradeGlassUiMaterialsAndHud();
            UpgradeBeachPbrMaterialsAndAtmosphere();
            SetupPostProcessingAndCamera();
            UpgradeMountainsAndScatterFoliage();

            // Refresh GI and skybox reflection probe
            DynamicGI.UpdateEnvironment();
            var probe = UnityEngine.Object.FindAnyObjectByType<ReflectionProbe>();
            if (probe != null)
            {
                probe.intensity = 1.0f;
                probe.RenderProbe();
                EditorUtility.SetDirty(probe);
            }

            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            AssetDatabase.SaveAssets();
            EditorSceneManager.SaveOpenScenes();
            Debug.Log("[BeachVisualUpgrader] Applied visionOS refracting glass, matte dry sand, reduced atmosphere, full PBR maps, ACES post-processing, mossy mountain PBR, and 3D mountain foliage!");
        }

        private static void ConfigureNewAssetImporters()
        {
            string[] texGuids = AssetDatabase.FindAssets("t:Texture2D", new[] { BeachRootDir });
            foreach (string guid in texGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.EndsWith(".hdr", StringComparison.OrdinalIgnoreCase) || path.Contains("/HDRI/"))
                    continue;
                if (!(AssetImporter.GetAtPath(path) is TextureImporter ti))
                    continue;

                string lower = Path.GetFileName(path).ToLowerInvariant();
                bool isNormal = lower.Contains("_nor") || lower.Contains("normal");
                bool isMetSmooth = lower.Contains("metsmooth");
                bool isData = isMetSmooth || lower.Contains("_rough") || lower.Contains("_ao")
                           || lower.Contains("_metal") || lower.Contains("_mask")
                           || lower.Contains("_opacity") || lower.Contains("_alpha")
                           || lower.Contains("_disp") || lower.Contains("_height")
                           || lower.Contains("_orh");

                bool changed = false;
                if (isNormal)
                {
                    if (ti.textureType != TextureImporterType.NormalMap) { ti.textureType = TextureImporterType.NormalMap; changed = true; }
                    if (ti.sRGBTexture) { ti.sRGBTexture = false; changed = true; }
                }
                else if (isData)
                {
                    if (ti.textureType != TextureImporterType.Default) { ti.textureType = TextureImporterType.Default; changed = true; }
                    if (ti.sRGBTexture) { ti.sRGBTexture = false; changed = true; }
                    if (isMetSmooth && ti.alphaIsTransparency) { ti.alphaIsTransparency = false; changed = true; }
                    if (isMetSmooth && ti.textureCompression != TextureImporterCompression.Uncompressed)
                    {
                        ti.textureCompression = TextureImporterCompression.CompressedHQ;
                        changed = true;
                    }
                }
                else
                {
                    if (ti.textureType != TextureImporterType.Default) { ti.textureType = TextureImporterType.Default; changed = true; }
                    if (!ti.sRGBTexture) { ti.sRGBTexture = true; changed = true; }
                    if (lower.Contains("_diff_rgba") && !ti.alphaIsTransparency) { ti.alphaIsTransparency = true; changed = true; }
                }

                if (ti.maxTextureSize > 1024) { ti.maxTextureSize = 1024; changed = true; }
                if (ti.anisoLevel < 4) { ti.anisoLevel = 4; changed = true; }
                if (changed) ti.SaveAndReimport();
            }

            // Ensure newly downloaded foliage FBXs have no colliders/cameras/lights
            string[] modelDirs =
            {
                $"{DownDir}/shrub_01",
                $"{DownDir}/shrub_02",
                $"{DownDir}/grass_medium_01",
                $"{DownDir}/moss_01"
            };
            foreach (string dir in modelDirs)
            {
                if (!AssetDatabase.IsValidFolder(dir)) continue;
                foreach (string guid in AssetDatabase.FindAssets("t:Model", new[] { dir }))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (!(AssetImporter.GetAtPath(path) is ModelImporter mi)) continue;
                    bool changed = false;
                    if (mi.importCameras) { mi.importCameras = false; changed = true; }
                    if (mi.importLights) { mi.importLights = false; changed = true; }
                    if (mi.addCollider) { mi.addCollider = false; changed = true; }
                    if (mi.importAnimation) { mi.importAnimation = false; changed = true; }
                    if (!mi.isReadable) { mi.isReadable = true; changed = true; }
                    if (changed) mi.SaveAndReimport();
                }
            }
        }

        private static void UpgradeUrpPipelineAssets()
        {
            ConfigureRpAsset("Assets/Settings/PC_RPAsset.asset", isMobile: false);
            ConfigureRpAsset("Assets/Settings/Mobile_RPAsset.asset", isMobile: true);
        }

        private static void ConfigureRpAsset(string assetPath, bool isMobile)
        {
            var rp = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(assetPath);
            if (rp == null) return;

            var so = new SerializedObject(rp);
            // Enable Opaque Texture with 2x bilinear downsampling so VisionOsGlassUI refracts & pre-blurs smoothly!
            SetIntProp(so, "m_RequireOpaqueTexture", 1);
            SetIntProp(so, "m_OpaqueDownsampling", 1); // 1 = _2xBilinear (fast on Quest + natural pre-frost!)
            SetIntProp(so, "m_SupportsHDR", 1);
            SetIntProp(so, "m_MainLightShadowsSupported", 1);
            SetIntProp(so, "m_AnyShadowsSupported", 1);
            SetIntProp(so, "m_SoftShadowsSupported", 1);
            if (isMobile)
            {
                SetIntProp(so, "m_MainLightShadowmapResolution", 1024);
                SetIntProp(so, "m_ShadowCascadeCount", 2);
                SetFloatProp(so, "m_ShadowDistance", 55f);
                SetIntProp(so, "m_SoftShadowQuality", 1); // Low soft shadow filter for crisp Quest 90Hz
            }
            else
            {
                SetIntProp(so, "m_MainLightShadowmapResolution", 2048);
                SetFloatProp(so, "m_ShadowDistance", 75f);
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(rp);
        }

        private static void SetIntProp(SerializedObject so, string name, int val)
        {
            var p = so.FindProperty(name);
            if (p != null)
            {
                if (p.propertyType == SerializedPropertyType.Boolean) p.boolValue = val != 0;
                else p.intValue = val;
            }
        }

        private static void SetFloatProp(SerializedObject so, string name, float val)
        {
            var p = so.FindProperty(name);
            if (p != null) p.floatValue = val;
        }

        private static void UpgradeGlassUiMaterialsAndHud()
        {
            Shader glassShader = Shader.Find(VisionOsGlassStyle.ShaderName);
            if (glassShader == null)
            {
                Debug.LogError("[BeachVisualUpgrader] Missing Quest2DTo3D/VisionOsGlassUI shader!");
                return;
            }

            UpdateGlassMat("GlassDeck", glassShader, 1180f, 414f, 34f, 2.2f,
                rimIntensity: 0.94f, sheenIntensity: 0.32f, frostAmount: 0.008f, innerGlow: 0.32f,
                refractThickness: 0.52f, bevelSlope: 2.65f, blurRadius: 0.0058f, dispersion: 0.52f,
                ior: 1.56f, envReflect: 0.62f, vibrancy: 1.26f, backdropBlend: 0.96f);

            UpdateGlassMat("GlassStatusCapsule", glassShader, 1116f, 40f, 20f, 1.5f,
                rimIntensity: 0.65f, sheenIntensity: 0.18f, frostAmount: 0.008f, innerGlow: 0.16f,
                refractThickness: 0.24f, bevelSlope: 1.85f, blurRadius: 0.0055f, dispersion: 0.32f,
                ior: 1.52f, envReflect: 0.42f, vibrancy: 1.18f, backdropBlend: 0.88f);

            UpdateGlassMat("GlassPillButton", glassShader, 136f, 50f, 25f, 1.8f,
                rimIntensity: 0.86f, sheenIntensity: 0.28f, frostAmount: 0.008f, innerGlow: 0.24f,
                refractThickness: 0.28f, bevelSlope: 2.15f, blurRadius: 0.0038f, dispersion: 0.38f,
                ior: 1.55f, envReflect: 0.58f, vibrancy: 1.22f, backdropBlend: 0.86f);

            UpdateGlassMat("GlassCompactPill", glassShader, 104f, 36f, 18f, 1.6f,
                rimIntensity: 0.82f, sheenIntensity: 0.26f, frostAmount: 0.008f, innerGlow: 0.22f,
                refractThickness: 0.24f, bevelSlope: 2.05f, blurRadius: 0.0035f, dispersion: 0.36f,
                ior: 1.54f, envReflect: 0.56f, vibrancy: 1.22f, backdropBlend: 0.84f);

            UpdateGlassMat("GlassSliderTrack", glassShader, 460f, 14f, 7f, 1.1f,
                rimIntensity: 0.46f, sheenIntensity: 0.12f, frostAmount: 0.006f, innerGlow: 0.08f,
                refractThickness: 0.08f, bevelSlope: 1.15f, blurRadius: 0.0045f, dispersion: 0.14f,
                ior: 1.48f, envReflect: 0.26f, vibrancy: 1.10f, backdropBlend: 0.72f);

            UpdateGlassMat("GlassSliderFill", glassShader, 460f, 14f, 7f, 1.0f,
                rimIntensity: 0.65f, sheenIntensity: 0.26f, frostAmount: 0.005f, innerGlow: 0.22f,
                refractThickness: 0.10f, bevelSlope: 1.25f, blurRadius: 0.0020f, dispersion: 0.18f,
                ior: 1.50f, envReflect: 0.40f, vibrancy: 1.15f, backdropBlend: 0.42f);

            UpdateGlassMat("GlassSliderKnob", glassShader, 28f, 28f, 14f, 1.5f,
                rimIntensity: 0.90f, sheenIntensity: 0.34f, frostAmount: 0.004f, innerGlow: 0.28f,
                refractThickness: 0.14f, bevelSlope: 1.75f, blurRadius: 0.0018f, dispersion: 0.32f,
                ior: 1.56f, envReflect: 0.62f, vibrancy: 1.12f, backdropBlend: 0.28f);

            // Update existing CinemaHUD_Canvas UI Image tints in the live scene so refracted glass shines through!
            var hudGo = GameObject.Find("CinemaHUD_Canvas");
            if (hudGo != null)
            {
                var panelCol = new Color(0.18f, 0.24f, 0.34f, 0.38f);
                var statusCol = new Color(0.16f, 0.22f, 0.32f, 0.36f);
                var pillNeutral = new Color(0.26f, 0.34f, 0.46f, 0.44f);
                var pillTeal = new Color(0.12f, 0.58f, 0.52f, 0.72f);
                var pillBlue = new Color(0.16f, 0.46f, 0.78f, 0.72f);
                var pillDark = new Color(0.14f, 0.18f, 0.26f, 0.48f);

                var bgImg = hudGo.GetComponent<Image>();
                if (bgImg != null)
                {
                    bgImg.color = panelCol;
                    EditorUtility.SetDirty(bgImg);
                }
                var statusCap = hudGo.transform.Find("StatusCapsule");
                if (statusCap != null && statusCap.TryGetComponent<Image>(out var capImg))
                {
                    capImg.color = statusCol;
                    EditorUtility.SetDirty(capImg);
                }

                // Update neutral / active pill button base tints
                foreach (var btn in hudGo.GetComponentsInChildren<Button>(true))
                {
                    if (btn.targetGraphic is Image img)
                    {
                        string n = btn.name;
                        if (n.Contains("Auto") || n.Contains("Handheld") || n.Contains("Environment"))
                            img.color = pillTeal;
                        else if (n.Contains("Browser"))
                            img.color = pillBlue;
                        else if (n.Contains("Reset"))
                            img.color = pillDark;
                        else
                            img.color = pillNeutral;
                        EditorUtility.SetDirty(img);
                    }
                }
            }
        }

        private static void UpdateGlassMat(
            string fileName, Shader shader,
            float w, float h, float r, float b,
            float rimIntensity, float sheenIntensity, float frostAmount, float innerGlow,
            float refractThickness, float bevelSlope, float blurRadius, float dispersion,
            float ior, float envReflect, float vibrancy, float backdropBlend)
        {
            string path = $"{GlassMatDir}/{fileName}.mat";
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null) return;
            mat.shader = shader;
            mat.SetVector("_RectParams", new Vector4(w, h, r, b));
            mat.SetVector("_GlassParams", new Vector4(rimIntensity, sheenIntensity, frostAmount, innerGlow));
            mat.SetColor("_RimColor", new Color(0.94f, 0.97f, 1.0f, 1.0f));
            mat.SetVector("_RefractParams", new Vector4(refractThickness, bevelSlope, blurRadius, dispersion));
            mat.SetVector("_GlassOptics", new Vector4(ior, envReflect, vibrancy, backdropBlend));
            EditorUtility.SetDirty(mat);
        }

        private static void UpgradeBeachPbrMaterialsAndAtmosphere()
        {
            // 1. BeachSand.mat: Quest + PC Dual-Tier URP Cook-Torrance GGX PBR + Packed ORH + Grazing Reflections!
            Material sandMat = AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/BeachSand.mat");
            if (sandMat != null)
            {
                sandMat.shader = Shader.Find("Quest2DTo3D/BeachSand");
                sandMat.SetTexture("_DryORH", LoadTex($"{TexDir}/aerial_beach_01/aerial_beach_01_orh_1k.png"));
                sandMat.SetTexture("_WetORH", LoadTex($"{TexDir}/damp_beach_sand_02/damp_beach_sand_02_orh_1k.png"));
                sandMat.SetTexture("_GrainNormal", LoadTex($"{TexDir}/Generated/BeachSand_GrainNormal.png"));
                sandMat.SetColor("_DryTint", new Color(1.06f, 0.96f, 0.84f, 1f));
                sandMat.SetColor("_WetTint", new Color(0.58f, 0.52f, 0.46f, 1f));
                sandMat.SetColor("_HorizonFogColor", CrispHorizonFogColor);
                sandMat.SetFloat("_TileScale", 0.34f);
                sandMat.SetFloat("_NormalStrength", 1.15f);
                sandMat.SetFloat("_ParallaxHeight", 0.011f);
                sandMat.SetFloat("_ParallaxShadow", 0.28f);
                sandMat.SetFloat("_GrainScale", 3.8f);
                sandMat.SetFloat("_GrainStrength", 0.58f);
                sandMat.SetFloat("_SparkleStrength", 0.18f);
                sandMat.SetFloat("_DryRoughnessMin", 0.76f);
                sandMat.SetFloat("_DryRoughnessMax", 0.95f);
                sandMat.SetFloat("_AOStrength", 0.78f);
                sandMat.SetFloat("_WetPorosity", 1.55f);
                sandMat.SetFloat("_WetGloss", 1.05f);
                sandMat.SetFloat("_GrazingReflStrength", 0.72f);
                sandMat.SetFloat("_GrazingReflPower", 3.4f);
                sandMat.SetFloat("_GrazingReflRoughness", 0.26f);
                sandMat.SetFloat("_AtmosphereDensity", 0.16f);
                EditorUtility.SetDirty(sandMat);
            }

            // 2. BeachOceanWater.mat: Reduced atmospheric haze + crisp coastal horizon color!
            Material oceanMat = AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/BeachOceanWater.mat");
            if (oceanMat != null)
            {
                oceanMat.shader = Shader.Find("Quest2DTo3D/BeachOceanWater");
                oceanMat.SetColor("_HorizonFogColor", CrispHorizonFogColor);
                oceanMat.SetFloat("_AtmosphereDensity", 0.22f);
                oceanMat.SetFloat("_ReflectionStrength", 1.05f);
                EditorUtility.SetDirty(oceanMat);
            }

            // 3. Foliage materials: reduced haze + crisp horizon color + GPU instancing
            string[] existingFoliageMats = { "PalmFrond", "BeachGrass", "CoastalFern" };
            foreach (string fn in existingFoliageMats)
            {
                Material fm = AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/{fn}.mat");
                if (fm == null) continue;
                fm.SetColor("_HorizonFogColor", CrispHorizonFogColor);
                fm.SetFloat("_AtmosphereDensity", 0.12f);
                fm.SetColor("_VariationTint", new Color(0.88f, 0.96f, 0.78f, 1f));
                fm.enableInstancing = true;
                EditorUtility.SetDirty(fm);
            }

            // 4. Wire full PBR MetallicSmoothness & Ambient Occlusion maps into URP Lit Beach materials!
            WireUrpPbrMaps($"{MatDir}/DeckPlanks.mat",
                $"{TexDir}/weathered_brown_planks/weathered_brown_planks_metsmooth_1k.png",
                $"{TexDir}/weathered_brown_planks/weathered_brown_planks_ao_1k.jpg",
                smoothness: 0.72f, occlusionStrength: 0.85f, bumpScale: 1.15f);

            WireUrpPbrMaps($"{MatDir}/DeckTrim.mat",
                $"{TexDir}/weathered_brown_planks/weathered_brown_planks_metsmooth_1k.png",
                $"{TexDir}/weathered_brown_planks/weathered_brown_planks_ao_1k.jpg",
                smoothness: 0.62f, occlusionStrength: 0.85f, bumpScale: 1.20f);

            WireUrpPbrMaps($"{MatDir}/TeakWood.mat",
                $"{TexDir}/weathered_brown_planks/weathered_brown_planks_metsmooth_1k.png",
                $"{TexDir}/weathered_brown_planks/weathered_brown_planks_ao_1k.jpg",
                smoothness: 0.78f, occlusionStrength: 0.75f, bumpScale: 0.85f);

            WireUrpPbrMaps($"{MatDir}/PalmTrunk.mat",
                $"{TexDir}/palm_tree_bark/palm_tree_bark_metsmooth_1k.png",
                $"{TexDir}/palm_tree_bark/palm_tree_bark_ao_1k.jpg",
                smoothness: 0.55f, occlusionStrength: 0.90f, bumpScale: 1.40f);

            WireUrpPbrMaps($"{MatDir}/PalmCoconuts.mat",
                $"{TexDir}/palm_tree_bark/palm_tree_bark_metsmooth_1k.png",
                $"{TexDir}/palm_tree_bark/palm_tree_bark_ao_1k.jpg",
                smoothness: 0.60f, occlusionStrength: 0.85f, bumpScale: 0.75f);

            WireUrpPbrMaps($"{MatDir}/CampfireStones.mat",
                $"{TexDir}/seaside_rock/seaside_rock_metsmooth_1k.png",
                $"{TexDir}/seaside_rock/seaside_rock_ao_1k.jpg",
                smoothness: 0.62f, occlusionStrength: 0.90f, bumpScale: 1.25f);

            // Bake EXR roughness maps -> MetallicSmoothness PNGs inside Unity for Poly Haven photogrammetry models!
            BakeExrRoughnessToMetSmooth($"{DownDir}/boulder_01/textures/boulder_01_rough_1k.exr", null,
                $"{DownDir}/boulder_01/textures/boulder_01_metsmooth_1k.png", 0.75f);
            BakeExrRoughnessToMetSmooth($"{DownDir}/coast_rocks_05/textures/coast_rocks_05_rough_1k.exr", null,
                $"{DownDir}/coast_rocks_05/textures/coast_rocks_05_metsmooth_1k.png", 0.75f);
            BakeExrRoughnessToMetSmooth($"{DownDir}/dead_tree_trunk/textures/dead_tree_trunk_rough_1k.exr", null,
                $"{DownDir}/dead_tree_trunk/textures/dead_tree_trunk_metsmooth_1k.png", 0.62f);
            BakeExrRoughnessToMetSmooth($"{DownDir}/wooden_lantern_01/textures/wooden_lantern_01_rough_1k.exr",
                $"{DownDir}/wooden_lantern_01/textures/wooden_lantern_01_metal_1k.exr",
                $"{DownDir}/wooden_lantern_01/textures/wooden_lantern_01_metsmooth_1k.png", 0.85f);

            WireUrpPbrMaps($"{MatDir}/Boulder01.mat",
                $"{DownDir}/boulder_01/textures/boulder_01_metsmooth_1k.png", null,
                smoothness: 0.65f, occlusionStrength: 0.80f, bumpScale: 1.25f);

            WireUrpPbrMaps($"{MatDir}/CoastRocks05.mat",
                $"{DownDir}/coast_rocks_05/textures/coast_rocks_05_metsmooth_1k.png", null,
                smoothness: 0.65f, occlusionStrength: 0.80f, bumpScale: 1.25f);

            WireUrpPbrMaps($"{MatDir}/Driftwood.mat",
                $"{DownDir}/dead_tree_trunk/textures/dead_tree_trunk_metsmooth_1k.png", null,
                smoothness: 0.55f, occlusionStrength: 0.80f, bumpScale: 1.25f);

            WireUrpPbrMaps($"{MatDir}/WoodenLanternWood.mat",
                $"{DownDir}/wooden_lantern_01/textures/wooden_lantern_01_metsmooth_1k.png", null,
                smoothness: 0.82f, occlusionStrength: 0.80f, bumpScale: 1.05f, metallicOverride: 1.0f);

            // 5. Reduce Scene & BeachEnvironmentController Atmospheric Fog Density!
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = CrispHorizonFogColor;
            RenderSettings.fogDensity = ReducedFogDensity;
            RenderSettings.ambientIntensity = 1.15f;
            RenderSettings.reflectionIntensity = 0.88f;

            var beachCtrl = UnityEngine.Object.FindAnyObjectByType<BeachEnvironmentController>();
            if (beachCtrl != null)
            {
                var so = new SerializedObject(beachCtrl);
                so.FindProperty("beachFogColor").colorValue = CrispHorizonFogColor;
                so.FindProperty("beachFogDensity").floatValue = ReducedFogDensity;
                so.FindProperty("beachAmbientIntensity").floatValue = 1.15f;
                so.FindProperty("beachReflectionIntensity").floatValue = 0.88f;
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(beachCtrl);
            }

            // Ensure sun light casts soft shadows cleanly
            var sunGo = GameObject.Find("BeachSun_DirectionalLight");
            if (sunGo != null && sunGo.TryGetComponent<Light>(out var sunLight))
            {
                sunLight.shadows = LightShadows.Soft;
                sunLight.shadowStrength = 0.62f;
                sunLight.shadowBias = 0.05f;
                sunLight.shadowNormalBias = 0.35f;
                EditorUtility.SetDirty(sunLight);
            }
        }

        private static void WireUrpPbrMaps(
            string matPath, string metSmoothPath, string aoPath,
            float smoothness, float occlusionStrength, float bumpScale, float metallicOverride = 0f)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (mat == null) return;

            if (!string.IsNullOrEmpty(metSmoothPath))
            {
                Texture2D ms = LoadTex(metSmoothPath);
                if (ms != null)
                {
                    mat.SetTexture("_MetallicGlossMap", ms);
                    mat.SetFloat("_SmoothnessTextureChannel", 0f); // Metallic Alpha
                    mat.SetFloat("_Smoothness", smoothness);
                    mat.SetFloat("_Metallic", metallicOverride);
                    mat.EnableKeyword("_METALLICSPECGLOSSMAP");
                }
            }

            if (!string.IsNullOrEmpty(aoPath))
            {
                Texture2D ao = LoadTex(aoPath);
                if (ao != null)
                {
                    mat.SetTexture("_OcclusionMap", ao);
                    mat.SetFloat("_OcclusionStrength", occlusionStrength);
                    mat.EnableKeyword("_OCCLUSIONMAP");
                }
            }

            mat.SetFloat("_BumpScale", bumpScale);
            mat.SetFloat("_EnvironmentReflections", 1f);
            mat.SetFloat("_SpecularHighlights", 1f);
            mat.enableInstancing = true;
            EditorUtility.SetDirty(mat);
        }

        private static void BakeExrRoughnessToMetSmooth(string roughAssetPath, string metalAssetPath, string outAssetPath, float smoothScale)
        {
            if (File.Exists(Path.GetFullPath(outAssetPath)))
                return;

            Texture2D roughTex = AssetDatabase.LoadAssetAtPath<Texture2D>(roughAssetPath);
            if (roughTex == null) return;
            Texture2D metalTex = !string.IsNullOrEmpty(metalAssetPath) ? AssetDatabase.LoadAssetAtPath<Texture2D>(metalAssetPath) : null;

            int w = Mathf.Min(roughTex.width, 1024);
            int h = Mathf.Min(roughTex.height, 1024);

            Color[] rPixels = ReadPixelsViaRt(roughTex, w, h);
            Color[] mPixels = metalTex != null ? ReadPixelsViaRt(metalTex, w, h) : null;

            var outTex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
            var outPixels = new Color32[w * h];
            for (int i = 0; i < outPixels.Length; i++)
            {
                float r = Mathf.Clamp01(rPixels[i].r);
                float sm = Mathf.Clamp01((1f - r) * smoothScale);
                float met = mPixels != null ? Mathf.Clamp01(mPixels[i].r) : 0f;
                byte m8 = (byte)Mathf.RoundToInt(met * 255f);
                byte s8 = (byte)Mathf.RoundToInt(sm * 255f);
                outPixels[i] = new Color32(m8, m8, m8, s8);
            }
            outTex.SetPixels32(outPixels);
            outTex.Apply();

            File.WriteAllBytes(Path.GetFullPath(outAssetPath), outTex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(outTex);
            AssetDatabase.ImportAsset(outAssetPath, ImportAssetOptions.ForceSynchronousImport);

            if (AssetImporter.GetAtPath(outAssetPath) is TextureImporter ti)
            {
                ti.sRGBTexture = false;
                ti.alphaIsTransparency = false;
                ti.maxTextureSize = 1024;
                ti.anisoLevel = 4;
                ti.SaveAndReimport();
            }
        }

        private static Color[] ReadPixelsViaRt(Texture2D src, int w, int h)
        {
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            Graphics.Blit(src, rt);
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tmp = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true);
            tmp.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tmp.Apply();
            Color[] px = tmp.GetPixels();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            UnityEngine.Object.DestroyImmediate(tmp);
            return px;
        }

        public static void FixVolumeProfileOnly()
        {
            SetupPostProcessingAndCamera();
            AssetDatabase.SaveAssets();
            Debug.Log("[BeachVisualUpgrader] Persisted VolumeProfile sub-assets cleanly!");
        }

        [MenuItem("Quest 2D-to-3D/5. Enable Surface Cache GI & Day-Night Sky + HUD")]
        public static void EnableSurfaceCacheGiAndDayNight()
        {
            ConfigureSurfaceCacheGiPrerequisites();
            AttachSurfaceCacheGiRendererFeature();
            SetupNightSkyAndTimeOfDayHud();

            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            AssetDatabase.SaveAssets();
            EditorSceneManager.SaveOpenScenes();
            Debug.Log("[BeachVisualUpgrader] Configured Atrio Surface Cache GI, starry moonlit Night Skybox, and Day/Night/Late Night visionOS Glass UI!");
        }

        public static void ConfigureSurfaceCacheGiPrerequisites()
        {
            // 1. Disable Static Batching (required by Unity Surface Cache GI)
            PlayerSettings.SetStaticBatchingForPlatform(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetStaticBatchingForPlatform(BuildTarget.Android, false);

            // 2. Set Default Mesh Buffer Target to Raw (required by Surface Cache GI compute raytracing)
            var gfxAsset = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset");
            if (gfxAsset != null && gfxAsset.Length > 0)
            {
                var gfxSo = new SerializedObject(gfxAsset[0]);
                var mbProp = gfxSo.FindProperty("m_DefaultMeshBufferTarget");
                if (mbProp != null)
                {
                    // GraphicsBuffer.Target.Raw = 32 (enum bitmask Raw)
                    mbProp.intValue = (int)GraphicsBuffer.Target.Raw;
                    gfxSo.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(gfxAsset[0]);
                }
            }

            // 3. Ensure SURFACE_CACHE scripting define is enabled for Standalone only (UnityEngine.PathTracing is Desktop/Editor only; Android fails to compile with SURFACE_CACHE!)
            AddDefineIfMissing(NamedBuildTarget.Standalone, "SURFACE_CACHE");
        }

        private static void AddDefineIfMissing(NamedBuildTarget target, string symbol)
        {
            string current = PlayerSettings.GetScriptingDefineSymbols(target);
            var parts = new List<string>(current.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries));
            if (!parts.Contains(symbol))
            {
                parts.Add(symbol);
                PlayerSettings.SetScriptingDefineSymbols(target, string.Join(";", parts));
            }
        }

        public static void AttachSurfaceCacheGiRendererFeature()
        {
            // Attach SurfaceCacheGIRendererFeature to PC_Renderer.asset (real-time Atrio Surface Cache GI!)
            // Mobile_Renderer.asset stays without SurfaceCacheGIRendererFeature because Unity 6000.4 SCGI
            // compute shaders use mono Texture2D (incompatible with Quest Single-Pass Instanced Stereo Texture2DArray).
            Type scgiType = Type.GetType("UnityEngine.Rendering.Universal.SurfaceCacheGIRendererFeature, Unity.RenderPipelines.Universal.Runtime");
            if (scgiType == null)
            {
                Debug.LogWarning("[BeachVisualUpgrader] SurfaceCacheGIRendererFeature not compiled yet (waiting for SURFACE_CACHE define reload).");
                return;
            }

            var pcRenderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>("Assets/Settings/PC_Renderer.asset");
            if (pcRenderer == null)
            {
                Debug.LogWarning("[BeachVisualUpgrader] Assets/Settings/PC_Renderer.asset not found!");
                return;
            }

            ScriptableRendererFeature existing = null;
            foreach (var f in pcRenderer.rendererFeatures)
            {
                if (f != null && f.GetType() == scgiType)
                {
                    existing = f;
                    break;
                }
            }

            if (existing == null)
            {
                existing = (ScriptableRendererFeature)ScriptableObject.CreateInstance(scgiType);
                existing.name = "SurfaceCacheGIRendererFeature";
                existing.SetActive(true);
                AssetDatabase.AddObjectToAsset(existing, pcRenderer);

                var rSo = new SerializedObject(pcRenderer);
                var featuresProp = rSo.FindProperty("m_RendererFeatures");
                int idx = featuresProp.arraySize;
                featuresProp.InsertArrayElementAtIndex(idx);
                featuresProp.GetArrayElementAtIndex(idx).objectReferenceValue = existing;
                var mapProp = rSo.FindProperty("m_RendererFeatureMap");
                if (mapProp != null)
                {
                    mapProp.InsertArrayElementAtIndex(mapProp.arraySize);
                    mapProp.GetArrayElementAtIndex(mapProp.arraySize - 1).longValue = (long)existing.GetEntityId();
                }
                rSo.ApplyModifiedPropertiesWithoutUndo();
            }

            // Tune Atrio Surface Cache GI parameters for smooth outdoor beach + campfire multi-bounce GI!
            var fSo = new SerializedObject(existing);
            var paramSet = fSo.FindProperty("_parameterSet");
            if (paramSet != null)
            {
                var mb = paramSet.FindPropertyRelative("MultiBounce");
                if (mb != null) mb.boolValue = true;

                var uniform = paramSet.FindPropertyRelative("UniformEstimationParams");
                if (uniform != null)
                {
                    var sc = uniform.FindPropertyRelative("SampleCount");
                    if (sc != null) sc.uintValue = 4;
                }

                var patch = paramSet.FindPropertyRelative("PatchFilteringParams");
                if (patch != null)
                {
                    var ts = patch.FindPropertyRelative("TemporalSmoothing");
                    if (ts != null) ts.floatValue = 0.85f;
                    var sf = patch.FindPropertyRelative("SpatialFilterEnabled");
                    if (sf != null) sf.boolValue = true;
                    var tp = patch.FindPropertyRelative("TemporalPostFilterEnabled");
                    if (tp != null) tp.boolValue = true;
                }

                var grid = paramSet.FindPropertyRelative("GridParams");
                if (grid != null)
                {
                    var gs = grid.FindPropertyRelative("GridSize");
                    if (gs != null) gs.uintValue = 32;
                    var vs = grid.FindPropertyRelative("VoxelMinSize");
                    if (vs != null) vs.floatValue = 0.85f;
                    var cc = grid.FindPropertyRelative("CascadeCount");
                    if (cc != null) cc.uintValue = 4;
                    var cm = grid.FindPropertyRelative("CascadeMovement");
                    if (cm != null) cm.boolValue = true;
                }
            }
            fSo.ApplyModifiedPropertiesWithoutUndo();
            existing.SetActive(true);
            EditorUtility.SetDirty(existing);
            pcRenderer.SetDirty();
            EditorUtility.SetDirty(pcRenderer);
            Debug.Log("[BeachVisualUpgrader] Attached & tuned SurfaceCacheGIRendererFeature on Assets/Settings/PC_Renderer.asset!");
        }

        public static void SetupNightSkyAndTimeOfDayHud()
        {
            // 1. Create / update starry moonlit Night Skybox Material
            Shader nightShader = Shader.Find("Quest2DTo3D/BeachNightSky");
            if (nightShader == null)
            {
                Debug.LogError("[BeachVisualUpgrader] Missing Quest2DTo3D/BeachNightSky shader!");
                return;
            }
            Material nightSkyMat = CreateOrUpdateMaterial("BeachNightSkybox", nightShader);
            EditorUtility.SetDirty(nightSkyMat);

            // 2. Wire Night Skybox, ReflectionProbe, Volume & dynamic materials into BeachEnvironmentController
            var beachCtrl = UnityEngine.Object.FindAnyObjectByType<BeachEnvironmentController>();
            if (beachCtrl != null)
            {
                var so = new SerializedObject(beachCtrl);
                var nightProp = so.FindProperty("nightSkyboxMaterial");
                if (nightProp != null) nightProp.objectReferenceValue = nightSkyMat;

                var probeProp = so.FindProperty("skyboxReflectionProbe");
                if (probeProp != null) probeProp.objectReferenceValue = UnityEngine.Object.FindAnyObjectByType<ReflectionProbe>();

                var volProp = so.FindProperty("postProcessVolume");
                if (volProp != null) volProp.objectReferenceValue = UnityEngine.Object.FindAnyObjectByType<Volume>();

                var oceanProp = so.FindProperty("oceanMaterial");
                if (oceanProp != null) oceanProp.objectReferenceValue = AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/BeachOceanWater.mat");

                var sandProp = so.FindProperty("sandMaterial");
                if (sandProp != null) sandProp.objectReferenceValue = AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/BeachSand.mat");

                var mtnProp = so.FindProperty("mountainMaterial");
                if (mtnProp != null) mtnProp.objectReferenceValue = AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/MountainCliffMoss.mat");

                var folProp = so.FindProperty("foliageMaterials");
                if (folProp != null)
                {
                    string[] folMatNames = { "PalmFrond", "BeachGrass", "CoastalFern", "MountainShrubA", "MountainShrubB", "MountainGrass", "MountainMossClump" };
                    var loaded = new List<Material>();
                    foreach (string fn in folMatNames)
                    {
                        var m = AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/{fn}.mat");
                        if (m != null) loaded.Add(m);
                    }
                    folProp.arraySize = loaded.Count;
                    for (int i = 0; i < loaded.Count; i++)
                        folProp.GetArrayElementAtIndex(i).objectReferenceValue = loaded[i];
                }

                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(beachCtrl);
            }

            // 3. Add sleek visionOS Glass Time-of-Day Button (Day / Night / Late Night) to CinemaHUD_Canvas!
            var hudGo = GameObject.Find("CinemaHUD_Canvas");
            if (hudGo != null)
            {
                Transform existingBtn = hudGo.transform.Find("TimeOfDayButton");
                GameObject btnGo;
                Button btn;
                TMP_Text labelText;

                Material compactPillMat = AssetDatabase.LoadAssetAtPath<Material>($"{GlassMatDir}/GlassCompactPill.mat");
                TMP_FontAsset uiFont = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset");
                if (uiFont == null) uiFont = Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");

                if (existingBtn == null)
                {
                    btnGo = new GameObject("TimeOfDayButton");
                    btnGo.transform.SetParent(hudGo.transform, false);
                    var rt = btnGo.AddComponent<RectTransform>();
                    rt.anchoredPosition = new Vector2(506f, -12f);
                    rt.sizeDelta = new Vector2(104f, 36f);

                    var img = btnGo.AddComponent<Image>();
                    img.color = VisionOsGlassStyle.PillAmberBg;
                    if (compactPillMat != null) img.material = compactPillMat;

                    btn = btnGo.AddComponent<Button>();
                    btn.targetGraphic = img;

                    var col = btnGo.AddComponent<BoxCollider>();
                    col.size = new Vector3(104f, 36f, 6f);

                    var lblGo = new GameObject("Label");
                    lblGo.transform.SetParent(btnGo.transform, false);
                    var lblRt = lblGo.AddComponent<RectTransform>();
                    lblRt.anchoredPosition = Vector2.zero;
                    lblRt.sizeDelta = new Vector2(104f, 36f);
                    var tmp = lblGo.AddComponent<TextMeshProUGUI>();
                    if (uiFont != null) tmp.font = uiFont;
                    tmp.text = "Day";
                    tmp.fontSize = 17f;
                    tmp.alignment = TextAlignmentOptions.Center;
                    tmp.color = VisionOsGlassStyle.PrimaryTextColor;
                    tmp.textWrappingMode = TextWrappingModes.NoWrap;
                    tmp.overflowMode = TextOverflowModes.Overflow;
                    tmp.extraPadding = true;
                    tmp.raycastTarget = false;
                    labelText = tmp;
                }
                else
                {
                    btnGo = existingBtn.gameObject;
                    btn = btnGo.GetComponent<Button>();
                    labelText = btnGo.GetComponentInChildren<TMP_Text>(true);
                    if (btnGo.TryGetComponent<Image>(out var img))
                    {
                        img.color = VisionOsGlassStyle.PillAmberBg;
                        if (compactPillMat != null) img.material = compactPillMat;
                        EditorUtility.SetDirty(img);
                    }
                }

                // Wire into CinemaHudController
                var hudCtrl = hudGo.GetComponent<CinemaHudController>();
                if (hudCtrl != null)
                {
                    var hudSo = new SerializedObject(hudCtrl);
                    var bProp = hudSo.FindProperty("timeOfDayButton");
                    if (bProp != null) bProp.objectReferenceValue = btn;
                    var lProp = hudSo.FindProperty("timeOfDayLabel");
                    if (lProp != null) lProp.objectReferenceValue = labelText;
                    hudSo.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(hudCtrl);
                }
                EditorUtility.SetDirty(btnGo);
            }
        }

        public static void VerifyAndFixAllBatch()
        {
            EditorSceneManager.OpenScene("Assets/Scenes/QuestCinema.unity", OpenSceneMode.Single);

            // Re-persist VolumeProfile with proper AddObjectToAsset sub-assets!
            SetupPostProcessingAndCamera();
            AssetDatabase.SaveAssets();
            EditorSceneManager.SaveOpenScenes();

            // Verify all 5 custom shaders compile with zero errors
            string[] shaders =
            {
                "Quest2DTo3D/VisionOsGlassUI",
                "Quest2DTo3D/BeachSand",
                "Quest2DTo3D/BeachOceanWater",
                "Quest2DTo3D/BeachFoliageWind",
                "Quest2DTo3D/BeachMountainPBR"
            };
            bool allShadersOk = true;
            foreach (string sn in shaders)
            {
                var sh = Shader.Find(sn);
                bool ok = sh != null && !ShaderUtil.ShaderHasError(sh);
                Debug.Log($"[VerifyBatch] Shader {sn}: ok={ok}");
                if (!ok)
                {
                    allShadersOk = false;
                    if (sh != null)
                    {
                        foreach (var m in ShaderUtil.GetShaderMessages(sh))
                            Debug.LogError($"[VerifyBatch]   {sn} L{m.line}: {m.message}");
                    }
                }
            }

            // Verify persisted VolumeProfile sub-assets
            var vp = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);
            int validComps = 0;
            if (vp != null)
            {
                foreach (var c in vp.components)
                    if (c != null && AssetDatabase.Contains(c)) validComps++;
            }
            Debug.Log($"[VerifyBatch] VolumeProfile persisted sub-assets: {validComps}/4");

            // Verify mountain foliage has zero colliders
            var fRoot = GameObject.Find("MountainFoliage_Root");
            int foliageCount = fRoot != null ? fRoot.transform.childCount : 0;
            int foliageColliders = fRoot != null ? fRoot.GetComponentsInChildren<Collider>(true).Length : -1;
            Debug.Log($"[VerifyBatch] MountainFoliage_Root: count={foliageCount}, colliders={foliageColliders}");
            Debug.Log($"[VerifyBatch] FogDensity={RenderSettings.fogDensity}, FogColor={RenderSettings.fogColor}, AllShadersOk={allShadersOk}");
        }

        private static T EnsureVolumeComponent<T>(VolumeProfile profile) where T : VolumeComponent
        {
            profile.components.RemoveAll(c => c == null);
            if (!profile.TryGet<T>(out var comp) || comp == null)
                comp = profile.Add<T>(true);
            comp.hideFlags = HideFlags.HideInHierarchy;
            if (!AssetDatabase.Contains(comp))
                AssetDatabase.AddObjectToAsset(comp, profile);
            EditorUtility.SetDirty(comp);
            return comp;
        }

        private static void SetupPostProcessingAndCamera()
        {
            Camera cam = Camera.main;
            if (cam != null)
            {
                cam.allowHDR = true;
                cam.allowMSAA = true;
                cam.farClipPlane = 709.68f;
                var camData = cam.GetComponent<UniversalAdditionalCameraData>();
                if (camData == null)
                    camData = cam.gameObject.AddComponent<UniversalAdditionalCameraData>();
                camData.renderPostProcessing = true;
                camData.requiresColorOption = CameraOverrideOption.On;
                camData.volumeLayerMask = ~0;
                EditorUtility.SetDirty(cam);
                EditorUtility.SetDirty(camData);
            }

            // Create / update cinematic PBR VolumeProfile (ACES Tonemapping + Subtle Bloom + Balanced Contrast)
            VolumeProfile profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<VolumeProfile>();
                AssetDatabase.CreateAsset(profile, VolumeProfilePath);
            }

            profile.components.RemoveAll(c => c == null);

            var tonemap = EnsureVolumeComponent<Tonemapping>(profile);
            tonemap.active = true;
            tonemap.mode.overrideState = true;
            tonemap.mode.value = TonemappingMode.ACES;
            EditorUtility.SetDirty(tonemap);

            var bloom = EnsureVolumeComponent<Bloom>(profile);
            bloom.active = true;
            bloom.threshold.overrideState = true;
            bloom.threshold.value = 1.08f;
            bloom.intensity.overrideState = true;
            bloom.intensity.value = 0.24f;
            bloom.scatter.overrideState = true;
            bloom.scatter.value = 0.65f;
            EditorUtility.SetDirty(bloom);

            var colorAdj = EnsureVolumeComponent<ColorAdjustments>(profile);
            colorAdj.active = true;
            colorAdj.postExposure.overrideState = true;
            colorAdj.postExposure.value = 0.36f;
            colorAdj.contrast.overrideState = true;
            colorAdj.contrast.value = 6f;
            colorAdj.saturation.overrideState = true;
            colorAdj.saturation.value = 5f;
            EditorUtility.SetDirty(colorAdj);

            var smh = EnsureVolumeComponent<ShadowsMidtonesHighlights>(profile);
            smh.active = true;
            smh.shadows.overrideState = true;
            smh.shadows.value = new Vector4(1.06f, 1.08f, 1.12f, 0.04f);
            smh.midtones.overrideState = true;
            smh.midtones.value = new Vector4(1.02f, 1.01f, 1.00f, 0.0f);
            smh.highlights.overrideState = true;
            smh.highlights.value = new Vector4(1.00f, 0.99f, 0.98f, 0.0f);
            EditorUtility.SetDirty(smh);

            EditorUtility.SetDirty(profile);

            // Attach Global Volume to RealisticBeach_Root (or scene root)
            GameObject beachRoot = GameObject.Find("RealisticBeach_Root");
            GameObject volGo = GameObject.Find("BeachPostProcessVolume");
            if (volGo == null)
            {
                volGo = new GameObject("BeachPostProcessVolume");
                if (beachRoot != null)
                    volGo.transform.SetParent(beachRoot.transform, false);
            }
            volGo.layer = 0;
            var vol = volGo.GetComponent<Volume>();
            if (vol == null) vol = volGo.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.priority = 1f;
            vol.weight = 1f;
            vol.sharedProfile = profile;
            EditorUtility.SetDirty(vol);
        }

        private static void UpgradeMountainsAndScatterFoliage()
        {
            // 1. Create Triplanar Mossy Mountain Cliff PBR Material (STRICTLY seamless tileable textures — zero UV-atlas black seams!)
            Shader mtnShader = Shader.Find("Quest2DTo3D/BeachMountainPBR");
            Material mtnMat = CreateOrUpdateMaterial("MountainCliffMoss", mtnShader);
            mtnMat.SetTexture("_RockAlbedo", LoadTex($"{TexDir}/seaside_rock/seaside_rock_diff_1k.jpg"));
            mtnMat.SetTexture("_RockNormal", LoadTex($"{TexDir}/seaside_rock/seaside_rock_nor_gl_1k.jpg"));
            mtnMat.SetTexture("_RockRough", LoadTex($"{TexDir}/seaside_rock/seaside_rock_rough_1k.jpg"));
            mtnMat.SetTexture("_RockAO", LoadTex($"{TexDir}/seaside_rock/seaside_rock_ao_1k.jpg"));

            mtnMat.SetTexture("_LichenAlbedo", LoadTex($"{TexDir}/mossy_rock/mossy_rock_diff_1k.jpg"));
            mtnMat.SetTexture("_LichenNormal", LoadTex($"{TexDir}/mossy_rock/mossy_rock_nor_gl_1k.jpg"));

            mtnMat.SetTexture("_MossAlbedo", LoadTex($"{TexDir}/leafy_grass/leafy_grass_diff_1k.jpg"));
            mtnMat.SetTexture("_MossNormal", LoadTex($"{TexDir}/leafy_grass/leafy_grass_nor_gl_1k.jpg"));
            mtnMat.SetTexture("_MossRough", LoadTex($"{TexDir}/leafy_grass/leafy_grass_rough_1k.jpg"));
            mtnMat.SetTexture("_MossAO", LoadTex($"{TexDir}/leafy_grass/leafy_grass_ao_1k.jpg"));

            mtnMat.SetColor("_RockTint", new Color(1.06f, 1.00f, 0.94f, 1f));
            mtnMat.SetColor("_LichenTint", new Color(0.88f, 0.86f, 0.80f, 1f));
            mtnMat.SetColor("_MossTint", new Color(0.56f, 0.72f, 0.42f, 1f));
            mtnMat.SetColor("_DeepMossTint", new Color(0.28f, 0.44f, 0.24f, 1f));
            mtnMat.SetFloat("_RockScale", 0.055f);
            mtnMat.SetFloat("_DetailScale", 0.021f);
            mtnMat.SetFloat("_MossScale", 0.095f);
            mtnMat.SetFloat("_RockNormalStrength", 1.22f);
            mtnMat.SetFloat("_MossNormalStrength", 1.05f);
            mtnMat.SetFloat("_MossCoverage", 1.02f);
            mtnMat.SetFloat("_MossSlopeMin", 0.28f);
            mtnMat.SetFloat("_MossSlopeSharpness", 0.20f);
            mtnMat.SetFloat("_MossMinHeight", 0.8f);
            mtnMat.SetColor("_HorizonFogColor", CrispHorizonFogColor);
            mtnMat.SetFloat("_AtmosphereDensity", 0.12f);
            mtnMat.enableInstancing = true;
            EditorUtility.SetDirty(mtnMat);

            // Collect all Mountain & HorizonIsland MeshRenderers
            var mountainObjects = new List<MeshFilter>();
            GameObject mountainsGroup = GameObject.Find("Mountains");
            if (mountainsGroup != null)
            {
                foreach (var mf in mountainsGroup.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.gameObject.name.StartsWith("Mountain", StringComparison.OrdinalIgnoreCase) &&
                        !mf.gameObject.name.Contains("Foliage") &&
                        !mf.gameObject.name.Contains("Shrub") &&
                        !mf.gameObject.name.Contains("Grass") &&
                        !mf.gameObject.name.Contains("Moss"))
                    {
                        var mr = mf.GetComponent<MeshRenderer>();
                        if (mr != null)
                        {
                            mr.sharedMaterial = mtnMat;
                            mr.shadowCastingMode = ShadowCastingMode.On;
                            mr.receiveShadows = true;
                            EditorUtility.SetDirty(mr);
                            mountainObjects.Add(mf);
                        }
                    }
                }
            }

            // Also upgrade HorizonIsland_Left & HorizonIsland_Right with mossy cliff PBR!
            string[] islandNames = { "HorizonIsland_Left", "HorizonIsland_Right" };
            foreach (string iname in islandNames)
            {
                var islGo = GameObject.Find(iname);
                if (islGo != null)
                {
                    foreach (var mf in islGo.GetComponentsInChildren<MeshFilter>(true))
                    {
                        var mr = mf.GetComponent<MeshRenderer>();
                        if (mr != null)
                        {
                            mr.sharedMaterial = mtnMat;
                            EditorUtility.SetDirty(mr);
                            mountainObjects.Add(mf);
                        }
                    }
                }
            }

            // 2. Create 4 GPU-Instanced Wind-Swaying Foliage Materials for Mountain Bushes, Grass & Moss!
            Shader foliageShader = Shader.Find("Quest2DTo3D/BeachFoliageWind");

            Material shrubAMat = CreateFoliageMat("MountainShrubA", foliageShader,
                $"{DownDir}/shrub_01/textures/shrub_01_diff_rgba.png",
                $"{DownDir}/shrub_01/textures/shrub_01_nor_gl_1k.jpg",
                new Color(0.50f, 0.64f, 0.40f, 1f), new Color(0.76f, 0.86f, 0.60f, 1f),
                cutoff: 0.36f, windStrength: 0.07f, flutter: 0.018f);

            Material shrubBMat = CreateFoliageMat("MountainShrubB", foliageShader,
                $"{DownDir}/shrub_02/textures/shrub_02_diff_rgba.png",
                $"{DownDir}/shrub_02/textures/shrub_02_nor_gl_1k.jpg",
                new Color(0.44f, 0.58f, 0.34f, 1f), new Color(0.80f, 0.88f, 0.62f, 1f),
                cutoff: 0.38f, windStrength: 0.06f, flutter: 0.016f);

            Material grassMat = CreateFoliageMat("MountainGrass", foliageShader,
                $"{DownDir}/grass_medium_01/textures/grass_medium_01_diff_rgba.png",
                $"{DownDir}/grass_medium_01/textures/grass_medium_01_nor_gl_1k.jpg",
                new Color(0.54f, 0.66f, 0.36f, 1f), new Color(0.88f, 0.84f, 0.50f, 1f),
                cutoff: 0.35f, windStrength: 0.10f, flutter: 0.025f);

            Material mossMat = CreateFoliageMat("MountainMossClump", foliageShader,
                $"{DownDir}/moss_01/textures/moss_01_diff_rgba.png",
                $"{DownDir}/moss_01/textures/moss_01_nor_gl_1k.jpg",
                new Color(0.42f, 0.60f, 0.30f, 1f), new Color(0.72f, 0.82f, 0.48f, 1f),
                cutoff: 0.32f, windStrength: 0.015f, flutter: 0.006f);

            // 3. Bake Clean Bottom-Centered 1m-Normalized Meshes from Downloaded Poly Haven FBXs!
            Directory.CreateDirectory(BakedFoliageMeshDir);
            var bushMeshesA = new List<Mesh>();
            var bushMeshesB = new List<Mesh>();
            var grassMeshes = new List<Mesh>();
            var mossMeshes = new List<Mesh>();

            AddNormalizedFbxMesh($"{DownDir}/shrub_01/shrub_01_1k.fbx", "shrub_01_d_LOD0", "MtnShrubA_0", bushMeshesA);
            AddNormalizedFbxMesh($"{DownDir}/shrub_01/shrub_01_1k.fbx", "shrub_01_e_LOD0", "MtnShrubA_1", bushMeshesA);
            AddNormalizedFbxMesh($"{DownDir}/shrub_01/shrub_01_1k.fbx", "shrub_01_f_LOD0", "MtnShrubA_2", bushMeshesA);

            AddNormalizedFbxMesh($"{DownDir}/shrub_02/shrub_02_1k.fbx", "shrub_02_b_LOD0", "MtnShrubB_0", bushMeshesB);
            AddNormalizedFbxMesh($"{DownDir}/shrub_02/shrub_02_1k.fbx", "shrub_02_d_LOD0", "MtnShrubB_1", bushMeshesB);

            AddNormalizedFbxMesh($"{DownDir}/grass_medium_01/grass_medium_01_1k.fbx", "grass_medium_01_small_a_LOD0", "MtnGrass_0", grassMeshes);
            AddNormalizedFbxMesh($"{DownDir}/grass_medium_01/grass_medium_01_1k.fbx", "grass_medium_01_small_b_LOD0", "MtnGrass_1", grassMeshes);
            AddNormalizedFbxMesh($"{DownDir}/grass_medium_01/grass_medium_01_1k.fbx", "grass_medium_01_tall_a_LOD0", "MtnGrass_2", grassMeshes);
            AddNormalizedFbxMesh($"{DownDir}/grass_medium_01/grass_medium_01_1k.fbx", "grass_medium_01_tall_b_LOD0", "MtnGrass_3", grassMeshes);

            AddNormalizedFbxMesh($"{DownDir}/moss_01/moss_01_1k.fbx", "moss_01_a_LOD0", "MtnMoss_0", mossMeshes);
            AddNormalizedFbxMesh($"{DownDir}/moss_01/moss_01_1k.fbx", "moss_01_c_LOD0", "MtnMoss_1", mossMeshes);
            AddNormalizedFbxMesh($"{DownDir}/moss_01/moss_01_1k.fbx", "moss_01_tall_a_LOD0", "MtnMoss_2", mossMeshes);

            // 4. Rebuild MountainFoliage_Root cleanly under RealisticBeach_Root (scale 1,1,1 so foliage is never multiplied by Mountains' 20-30x scale!)
            GameObject beachRoot = GameObject.Find("RealisticBeach_Root");
            Transform parentTransform = beachRoot != null ? beachRoot.transform : null;
            if (parentTransform == null) return;

            // Remove any mistakenly scaled old MountainFoliage_Root under Mountains or RealisticBeach_Root
            if (mountainsGroup != null)
            {
                Transform badOld = mountainsGroup.transform.Find("MountainFoliage_Root");
                if (badOld != null) UnityEngine.Object.DestroyImmediate(badOld.gameObject);
            }
            Transform oldFoliage = parentTransform.Find("MountainFoliage_Root");
            if (oldFoliage != null)
                UnityEngine.Object.DestroyImmediate(oldFoliage.gameObject);

            var foliageRoot = new GameObject("MountainFoliage_Root");
            foliageRoot.transform.SetParent(parentTransform, false);
            foliageRoot.transform.localPosition = Vector3.zero;
            foliageRoot.transform.localRotation = Quaternion.identity;
            foliageRoot.transform.localScale = Vector3.one;

            var rng = new System.Random(20261128);
            Vector3 viewerRef = new Vector3(0f, 1.5f, 0f);
            int totalPlaced = 0;

            foreach (var mf in mountainObjects)
            {
                Mesh mesh = mf.sharedMesh;
                if (mesh == null) continue;
                Transform mt = mf.transform;
                bool isHorizonIsland = mf.gameObject.name.Contains("HorizonIsland");

                // Ensure mesh is readable for surface triangle sampling
                string meshPath = AssetDatabase.GetAssetPath(mesh);
                if (!mesh.isReadable && !string.IsNullOrEmpty(meshPath) && AssetImporter.GetAtPath(meshPath) is ModelImporter mi)
                {
                    mi.isReadable = true;
                    mi.SaveAndReimport();
                    mesh = mf.sharedMesh;
                }
                if (!mesh.isReadable) continue;

                Vector3[] verts = mesh.vertices;
                int[] tris = mesh.triangles;
                Matrix4x4 l2w = mt.localToWorldMatrix;

                // Collect valid upward-facing cliff ledges & beach-facing slopes
                var candidates = new List<(Vector3 pos, Vector3 normal, float weight)>();
                float totalWeight = 0f;

                for (int i = 0; i < tris.Length; i += 3)
                {
                    Vector3 v0 = l2w.MultiplyPoint3x4(verts[tris[i]]);
                    Vector3 v1 = l2w.MultiplyPoint3x4(verts[tris[i + 1]]);
                    Vector3 v2 = l2w.MultiplyPoint3x4(verts[tris[i + 2]]);

                    Vector3 center = (v0 + v1 + v2) / 3f;
                    // Skip triangles buried underground or way below water
                    if (center.y < -0.6f) continue;

                    Vector3 cross = Vector3.Cross(v1 - v0, v2 - v0);
                    float area = cross.magnitude * 0.5f;
                    if (area < 0.08f) continue;

                    Vector3 n = cross.normalized;
                    // Must be somewhat upward-facing so bushes/grass/moss grow on ledges, ridges & slopes
                    if (n.y < 0.30f) continue;

                    // Prioritize sides facing toward the beach cove viewer (keep backside clean for Quest perf!)
                    Vector3 toViewer = (viewerRef - center).normalized;
                    float facingViewer = Vector3.Dot(n, toViewer);
                    if (!isHorizonIsland && facingViewer < -0.18f && n.y < 0.72f) continue;

                    float distToViewer = Vector3.Distance(viewerRef, center);
                    if (distToViewer > 260f) continue;

                    float w = area * Mathf.Clamp01(n.y + 0.25f) * (facingViewer > 0f ? 1.6f : 0.7f);
                    totalWeight += w;
                    candidates.Add((center, n, totalWeight));
                }

                if (candidates.Count == 0 || totalWeight <= 0f)
                    continue;

                // Scale foliage density based on mountain size & distance to beach
                var bounds = mf.GetComponent<Renderer>().bounds;
                float mtnDist = Vector3.Distance(viewerRef, bounds.center);
                float mtnSize = bounds.size.magnitude;

                int bushCount = isHorizonIsland ? 14 : Mathf.Clamp(Mathf.RoundToInt(mtnSize * 0.095f), 5, 16);
                int grassCount = isHorizonIsland ? 10 : Mathf.Clamp(Mathf.RoundToInt(mtnSize * 0.11f), 6, 18);
                int mossCount = isHorizonIsland ? 8 : Mathf.Clamp(Mathf.RoundToInt(mtnSize * 0.09f), 5, 14);

                // Keep far-away giant mountains lush without blowing Quest triangle budget
                if (mtnDist > 165f && !isHorizonIsland)
                {
                    bushCount = Mathf.Min(bushCount, 10);
                    grassCount = Mathf.Min(grassCount, 8);
                    mossCount = Mathf.Min(mossCount, 6);
                }

                // Distance-proportional scale so bushes on 80m cliffs look like real coastal shrubs & hillside greenery!
                float distScaleBoost = Mathf.Lerp(1.0f, 2.35f, Mathf.InverseLerp(30f, 185f, mtnDist));

                // Place Shrubs / Bushes (mix of shrub_01 and shrub_02)
                for (int b = 0; b < bushCount; b++)
                {
                    var sample = PickWeightedCandidate(candidates, totalWeight, rng);
                    bool useB = rng.NextDouble() < 0.55;
                    var list = (useB && bushMeshesB.Count > 0) ? bushMeshesB : bushMeshesA;
                    Material mat = (useB && bushMeshesB.Count > 0) ? shrubBMat : shrubAMat;
                    if (list.Count == 0) continue;

                    Mesh chosenMesh = list[rng.Next(list.Count)];
                    float scale = (float)(2.4 + rng.NextDouble() * 3.4) * distScaleBoost;
                    Vector3 nonUniform = new Vector3(
                        scale * (float)(0.88 + rng.NextDouble() * 0.30),
                        scale * (float)(0.82 + rng.NextDouble() * 0.34),
                        scale * (float)(0.88 + rng.NextDouble() * 0.30));

                    Vector3 up = Vector3.Slerp(Vector3.up, sample.normal, 0.28f).normalized;
                    Quaternion rot = Quaternion.FromToRotation(Vector3.up, up) * Quaternion.Euler(0f, (float)(rng.NextDouble() * 360.0), 0f);
                    Vector3 pos = sample.pos - sample.normal * (0.22f * scale);

                    SpawnFoliageInstance(foliageRoot.transform, $"MtnBush_{totalPlaced++}", chosenMesh, mat, pos, rot, nonUniform, castShadows: mtnDist < 120f);
                }

                // Place Grass Clumps
                for (int g = 0; g < grassCount; g++)
                {
                    if (grassMeshes.Count == 0) break;
                    var sample = PickWeightedCandidate(candidates, totalWeight, rng);
                    Mesh chosenMesh = grassMeshes[rng.Next(grassMeshes.Count)];
                    float scale = (float)(1.8 + rng.NextDouble() * 2.6) * distScaleBoost;
                    Vector3 nonUniform = new Vector3(
                        scale * (float)(0.9 + rng.NextDouble() * 0.35),
                        scale * (float)(0.75 + rng.NextDouble() * 0.40),
                        scale * (float)(0.9 + rng.NextDouble() * 0.35));

                    Vector3 up = Vector3.Slerp(Vector3.up, sample.normal, 0.42f).normalized;
                    Quaternion rot = Quaternion.FromToRotation(Vector3.up, up) * Quaternion.Euler(0f, (float)(rng.NextDouble() * 360.0), 0f);
                    Vector3 pos = sample.pos - sample.normal * (0.14f * scale);

                    SpawnFoliageInstance(foliageRoot.transform, $"MtnGrass_{totalPlaced++}", chosenMesh, grassMat, pos, rot, nonUniform, castShadows: false);
                }

                // Place 3D Moss Clumps clinging tightly to ledges & rock crevices
                for (int m = 0; m < mossCount; m++)
                {
                    if (mossMeshes.Count == 0) break;
                    var sample = PickWeightedCandidate(candidates, totalWeight, rng);
                    Mesh chosenMesh = mossMeshes[rng.Next(mossMeshes.Count)];
                    float scale = (float)(1.9 + rng.NextDouble() * 2.8) * distScaleBoost;
                    Vector3 nonUniform = new Vector3(
                        scale * (float)(1.1 + rng.NextDouble() * 0.50),
                        scale * (float)(0.55 + rng.NextDouble() * 0.30),
                        scale * (float)(1.1 + rng.NextDouble() * 0.50));

                    Vector3 up = Vector3.Slerp(Vector3.up, sample.normal, 0.80f).normalized;
                    Quaternion rot = Quaternion.FromToRotation(Vector3.up, up) * Quaternion.Euler(0f, (float)(rng.NextDouble() * 360.0), 0f);
                    Vector3 pos = sample.pos - sample.normal * (0.10f * scale);

                    SpawnFoliageInstance(foliageRoot.transform, $"MtnMoss_{totalPlaced++}", chosenMesh, mossMat, pos, rot, nonUniform, castShadows: false);
                }
            }

            Debug.Log($"[BeachVisualUpgrader] Upgraded {mountainObjects.Count} mountains with triplanar mossy cliff PBR and scattered {totalPlaced} GPU-instanced 3D bushes, grass clumps, and moss patches!");
        }

        private static (Vector3 pos, Vector3 normal, float weight) PickWeightedCandidate(
            List<(Vector3 pos, Vector3 normal, float weight)> list, float totalWeight, System.Random rng)
        {
            float target = (float)(rng.NextDouble() * totalWeight);
            int lo = 0, hi = list.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (list[mid].weight < target) lo = mid + 1;
                else hi = mid;
            }
            return list[lo];
        }

        private static void SpawnFoliageInstance(
            Transform parent, string name, Mesh mesh, Material mat,
            Vector3 worldPos, Quaternion worldRot, Vector3 scale, bool castShadows)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = worldPos;
            go.transform.rotation = worldRot;
            go.transform.localScale = scale;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            mr.receiveShadows = true;
        }

        private static void AddNormalizedFbxMesh(string fbxPath, string childName, string outName, List<Mesh> targetList)
        {
            string outAssetPath = $"{BakedFoliageMeshDir}/{outName}.asset";
            Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(outAssetPath);
            if (existing != null)
            {
                targetList.Add(existing);
                return;
            }

            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            if (prefab == null) return;

            GameObject inst = UnityEngine.Object.Instantiate(prefab);
            try
            {
                MeshFilter found = null;
                foreach (var mf in inst.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.gameObject.name.Equals(childName, StringComparison.OrdinalIgnoreCase))
                    {
                        found = mf;
                        break;
                    }
                }
                if (found == null || found.sharedMesh == null) return;

                Mesh src = found.sharedMesh;
                Matrix4x4 mat = found.transform.localToWorldMatrix;

                Vector3[] srcVerts = src.vertices;
                Vector3[] srcNorms = src.normals;
                Vector2[] srcUvs = src.uv;
                int[] srcTris = src.triangles;

                Vector3[] worldVerts = new Vector3[srcVerts.Length];
                Bounds b = new Bounds();
                bool first = true;
                for (int i = 0; i < srcVerts.Length; i++)
                {
                    Vector3 v = mat.MultiplyPoint3x4(srcVerts[i]);
                    worldVerts[i] = v;
                    if (first) { b = new Bounds(v, Vector3.zero); first = false; }
                    else b.Encapsulate(v);
                }

                float maxDim = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z), 0.0001f);
                float invScale = 1.0f / maxDim;
                Vector3 pivot = new Vector3(b.center.x, b.min.y, b.center.z);

                var normVerts = new Vector3[srcVerts.Length];
                var normNormals = new Vector3[srcVerts.Length];
                var colors = new Color[srcVerts.Length];
                Matrix4x4 nMat = mat.inverse.transpose;

                for (int i = 0; i < srcVerts.Length; i++)
                {
                    Vector3 nv = (worldVerts[i] - pivot) * invScale;
                    normVerts[i] = nv;
                    Vector3 nn = (srcNorms != null && srcNorms.Length == srcVerts.Length)
                        ? nMat.MultiplyVector(srcNorms[i]).normalized
                        : Vector3.up;
                    normNormals[i] = nn;

                    // Encode wind sway weight (R), SSS translucency (G), and base-to-tip AO (B) into vertex color!
                    float hFrac = Mathf.Clamp01(nv.y / Mathf.Max(b.size.y * invScale, 0.01f));
                    colors[i] = new Color(hFrac * hFrac, 0.35f + 0.65f * hFrac, 0.45f + 0.55f * hFrac, 1f);
                }

                var baked = new Mesh { name = outName };
                if (normVerts.Length > 65000)
                    baked.indexFormat = IndexFormat.UInt32;
                baked.vertices = normVerts;
                baked.normals = normNormals;
                if (srcUvs != null && srcUvs.Length == srcVerts.Length)
                    baked.uv = srcUvs;
                baked.colors = colors;
                baked.triangles = srcTris;
                baked.RecalculateBounds();

                AssetDatabase.CreateAsset(baked, outAssetPath);
                EditorUtility.SetDirty(baked);
                targetList.Add(baked);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(inst);
            }
        }

        private static Material CreateFoliageMat(
            string matName, Shader shader, string rgbaPath, string normalPath,
            Color baseColor, Color variationTint, float cutoff, float windStrength, float flutter)
        {
            Material mat = CreateOrUpdateMaterial(matName, shader);
            mat.SetTexture("_BaseMap", LoadTex(rgbaPath));
            mat.SetTexture("_BumpMap", LoadTex(normalPath));
            mat.SetColor("_BaseColor", baseColor);
            mat.SetColor("_VariationTint", variationTint);
            mat.SetColor("_SSSColor", new Color(0.58f, 0.72f, 0.24f, 1f));
            mat.SetFloat("_SSSStrength", 0.34f);
            mat.SetFloat("_SpecStrength", 0.10f);
            mat.SetFloat("_WindSpeed", 1.55f);
            mat.SetFloat("_WindStrength", windStrength);
            mat.SetFloat("_FlutterStrength", flutter);
            mat.SetFloat("_AlphaClip", 1f);
            mat.SetFloat("_Cutoff", cutoff);
            mat.SetColor("_HorizonFogColor", CrispHorizonFogColor);
            mat.SetFloat("_AtmosphereDensity", 0.12f);
            mat.enableInstancing = true;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateOrUpdateMaterial(string fileName, Shader shader)
        {
            Directory.CreateDirectory(MatDir);
            string path = $"{MatDir}/{fileName}.mat";
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }
            else if (mat.shader != shader)
            {
                mat.shader = shader;
            }
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Texture2D LoadTex(string assetPath)
        {
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            if (tex == null)
                Debug.LogWarning($"[BeachVisualUpgrader] Texture not found: {assetPath}");
            return tex;
        }
    }
}
