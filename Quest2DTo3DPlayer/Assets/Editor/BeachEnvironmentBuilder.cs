using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Quest2DTo3D.Editor
{
    /// <summary>
    /// Configures all downloaded CC0 Poly Haven HDRIs, PBR textures, and Blender 4.5 hero 3D models,
    /// generates persistent URP materials, and assembles the realistic Tropical Sunset Beach VR Cinema
    /// environment directly into the active scene with zero colliders for unobstructed VR laser input.
    /// </summary>
    public static class BeachEnvironmentBuilder
    {
        private const string BeachRootDir = "Assets/Environment/Beach";
        private const string MatDir = "Assets/Environment/Beach/Materials";
        private const string HdriPath = "Assets/Environment/Beach/HDRI/belfast_sunset_puresky_4k.hdr";
        private const string TexDir = "Assets/Environment/Beach/Textures";
        private const string BlenderDir = "Assets/Environment/Beach/Models/Blender";
        private const string DownDir = "Assets/Environment/Beach/Models/Downloaded";

        // Sun placement in Belfast Sunset Pure Sky:
        // _Rotation = 122 deg places the molten golden sunset glow right over the ocean bay (+10 deg right of center)!
        private const float SkyboxRotationDegrees = 122f;
        private static readonly Vector3 SunDirectionWorld = new Vector3(0.18f, 0.13f, 0.97f).normalized;
        private static readonly Color HorizonMistColor = new Color(0.62f, 0.51f, 0.50f, 1f);

        public static void ConfigureAllBeachImporters()
        {
            // 1. Configure 4K Panoramic HDRI Skybox Texture
            if (AssetImporter.GetAtPath(HdriPath) is TextureImporter hdriImp)
            {
                bool changed = false;
                if (hdriImp.textureType != TextureImporterType.Default) { hdriImp.textureType = TextureImporterType.Default; changed = true; }
                if (hdriImp.textureShape != TextureImporterShape.Texture2D) { hdriImp.textureShape = TextureImporterShape.Texture2D; changed = true; }
                if (hdriImp.sRGBTexture) { hdriImp.sRGBTexture = false; changed = true; }
                if (hdriImp.wrapModeU != TextureWrapMode.Repeat) { hdriImp.wrapModeU = TextureWrapMode.Repeat; changed = true; }
                if (hdriImp.wrapModeV != TextureWrapMode.Clamp) { hdriImp.wrapModeV = TextureWrapMode.Clamp; changed = true; }
                if (hdriImp.maxTextureSize != 4096) { hdriImp.maxTextureSize = 4096; changed = true; }
                if (hdriImp.mipmapEnabled) { hdriImp.mipmapEnabled = false; changed = true; }
                if (changed) hdriImp.SaveAndReimport();
            }

            // 2. Configure all PBR textures under Assets/Environment/Beach
            string[] guids = AssetDatabase.FindAssets("t:Texture2D", new[] { BeachRootDir });
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.EndsWith(".hdr") || path.EndsWith(".exr") && path.Contains("/HDRI/"))
                    continue;

                if (!(AssetImporter.GetAtPath(path) is TextureImporter ti))
                    continue;

                string lower = Path.GetFileName(path).ToLowerInvariant();
                bool isNormal = lower.Contains("_nor") || lower.Contains("normal");
                bool isData = lower.Contains("_rough") || lower.Contains("_ao") || lower.Contains("_metal")
                           || lower.Contains("_mask") || lower.Contains("_opacity") || lower.Contains("_alpha");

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
                }
                else
                {
                    if (ti.textureType != TextureImporterType.Default) { ti.textureType = TextureImporterType.Default; changed = true; }
                    if (!ti.sRGBTexture) { ti.sRGBTexture = true; changed = true; }
                }

                if (ti.maxTextureSize > 1024) { ti.maxTextureSize = 1024; changed = true; }
                if (ti.anisoLevel < 4) { ti.anisoLevel = 4; changed = true; }
                if (changed) ti.SaveAndReimport();
            }

            // 3. Configure FBX importers (disable unnecessary colliders/cameras/lights, keep normals & tangents clean)
            string[] modelGuids = AssetDatabase.FindAssets("t:Model", new[] { BeachRootDir });
            foreach (string guid in modelGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!(AssetImporter.GetAtPath(path) is ModelImporter mi))
                    continue;

                bool changed = false;
                if (mi.importCameras) { mi.importCameras = false; changed = true; }
                if (mi.importLights) { mi.importLights = false; changed = true; }
                if (mi.addCollider) { mi.addCollider = false; changed = true; }
                if (mi.importAnimation) { mi.importAnimation = false; changed = true; }
                if (mi.animationType != ModelImporterAnimationType.None) { mi.animationType = ModelImporterAnimationType.None; changed = true; }
                if (changed) mi.SaveAndReimport();
            }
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

        private static Texture2D LoadTex(string relativePath)
        {
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(relativePath);
            if (tex == null)
                Debug.LogWarning($"[BeachEnvironmentBuilder] Missing texture: {relativePath}");
            return tex;
        }

        private static Material BuildUrpLitMat(
            string matName,
            string albedoPath,
            string normalPath,
            Color baseColor,
            float smoothness = 0.25f,
            float metallic = 0f,
            float bumpScale = 1.0f,
            Vector2? tiling = null,
            bool transparent = false)
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Material mat = CreateOrUpdateMaterial(matName, urpLit);

            mat.SetColor("_BaseColor", baseColor);
            mat.SetFloat("_Smoothness", smoothness);
            mat.SetFloat("_Metallic", metallic);

            if (!string.IsNullOrEmpty(albedoPath))
            {
                var diff = LoadTex(albedoPath);
                if (diff != null) mat.SetTexture("_BaseMap", diff);
            }

            if (!string.IsNullOrEmpty(normalPath))
            {
                var nor = LoadTex(normalPath);
                if (nor != null)
                {
                    mat.SetTexture("_BumpMap", nor);
                    mat.SetFloat("_BumpScale", bumpScale);
                    mat.EnableKeyword("_NORMALMAP");
                }
            }

            if (tiling.HasValue)
            {
                mat.SetTextureScale("_BaseMap", tiling.Value);
                mat.SetTextureScale("_BumpMap", tiling.Value);
            }

            if (transparent)
            {
                mat.SetFloat("_Surface", 1f);
                mat.SetFloat("_Blend", 0f);
                mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                mat.SetInt("_ZWrite", 0);
                mat.renderQueue = (int)RenderQueue.Transparent;
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            }

            EditorUtility.SetDirty(mat);
            return mat;
        }

        public static void BuildBeachInScene(
            GameObject beachControllerGo,
            BeachEnvironmentController controller,
            GameObject darkCinemaFloor,
            Camera mainCamera)
        {
            ConfigureAllBeachImporters();
            AssetDatabase.Refresh();

            // Clean any previous child root
            Transform existing = beachControllerGo.transform.Find("RealisticBeach_Root");
            if (existing != null)
                Object.DestroyImmediate(existing.gameObject);

            var root = new GameObject("RealisticBeach_Root");
            root.transform.SetParent(beachControllerGo.transform, false);

            // ================================================================
            // 1. CREATE ALL PERSISTENT PBR & CUSTOM MATERIALS
            // ================================================================
            Shader skyShader = Shader.Find("Skybox/Panoramic");
            Material skyMat = CreateOrUpdateMaterial("BeachSunsetSkybox", skyShader);
            Texture2D hdriTex = LoadTex(HdriPath);
            if (hdriTex != null) skyMat.SetTexture("_MainTex", hdriTex);
            skyMat.SetColor("_Tint", new Color(0.58f, 0.49f, 0.52f, 1f));
            skyMat.SetFloat("_Exposure", 0.50f);
            skyMat.SetFloat("_Rotation", SkyboxRotationDegrees);
            skyMat.SetFloat("_Mapping", 1f); // Latitude Longitude Layout
            skyMat.SetFloat("_ImageType", 0f); // 360 Degrees
            EditorUtility.SetDirty(skyMat);

            // Ocean Water Material (Gerstner + HDRI Cubemap Reflection + Lacy Foam)
            Shader oceanShader = Shader.Find("Quest2DTo3D/BeachOceanWater");
            Material oceanMat = CreateOrUpdateMaterial("BeachOceanWater", oceanShader);
            oceanMat.SetTexture("_NormalMap", LoadTex($"{TexDir}/Generated/OceanWater_Normal.png"));
            oceanMat.SetTexture("_FoamTex", LoadTex($"{TexDir}/Generated/OceanFoam_Mask.png"));
            oceanMat.SetColor("_ShallowColor", new Color(0.035f, 0.25f, 0.28f, 1f));
            oceanMat.SetColor("_DeepColor", new Color(0.010f, 0.038f, 0.095f, 1f));
            oceanMat.SetColor("_SSSColor", new Color(0.14f, 0.42f, 0.38f, 1f));
            oceanMat.SetColor("_HorizonFogColor", HorizonMistColor);
            oceanMat.SetColor("_SunGlowColor", new Color(1.0f, 0.72f, 0.42f, 1f));
            oceanMat.SetColor("_FoamColor", new Color(0.95f, 0.90f, 0.87f, 1f));
            oceanMat.SetVector("_SunDir", new Vector4(SunDirectionWorld.x, SunDirectionWorld.y, SunDirectionWorld.z, 0f));
            oceanMat.SetFloat("_ShoreBaseZ", 7.4f);
            oceanMat.SetFloat("_CoveCurvature", 0.0058f);
            oceanMat.SetFloat("_NormalStrength", 0.82f);
            oceanMat.SetFloat("_ReflectionStrength", 1.15f);
            oceanMat.SetFloat("_WaveScale", 0.95f);
            EditorUtility.SetDirty(oceanMat);

            // Beach Sand Material (Dual-scale Poly Haven Dry + Wet Tidal Sand PBR!)
            Shader sandShader = Shader.Find("Quest2DTo3D/BeachSand");
            Material sandMat = CreateOrUpdateMaterial("BeachSand", sandShader);
            sandMat.SetTexture("_DryAlbedo", LoadTex($"{TexDir}/aerial_beach_01/aerial_beach_01_diff_1k.jpg"));
            sandMat.SetTexture("_DryNormal", LoadTex($"{TexDir}/aerial_beach_01/aerial_beach_01_nor_gl_1k.jpg"));
            sandMat.SetTexture("_WetAlbedo", LoadTex($"{TexDir}/damp_beach_sand_02/damp_beach_sand_02_diff_1k.jpg"));
            sandMat.SetTexture("_WetNormal", LoadTex($"{TexDir}/damp_beach_sand_02/damp_beach_sand_02_nor_gl_1k.jpg"));
            sandMat.SetColor("_DryTint", new Color(1.04f, 0.93f, 0.80f, 1f));
            sandMat.SetColor("_WetTint", new Color(0.46f, 0.41f, 0.36f, 1f));
            sandMat.SetColor("_HorizonFogColor", HorizonMistColor);
            sandMat.SetFloat("_ShoreBaseZ", 7.4f);
            sandMat.SetFloat("_CoveCurvature", 0.0058f);
            sandMat.SetFloat("_TileScale", 0.25f);
            sandMat.SetFloat("_NormalStrength", 0.95f);
            sandMat.SetFloat("_WetGloss", 1.15f);
            EditorUtility.SetDirty(sandMat);

            // Foliage Materials (Custom Wind + Sunset Subsurface Translucency!)
            Shader foliageShader = Shader.Find("Quest2DTo3D/BeachFoliageWind");
            Material palmFrondMat = CreateOrUpdateMaterial("PalmFrond", foliageShader);
            palmFrondMat.SetTexture("_BaseMap", LoadTex($"{TexDir}/Generated/PalmFrond_Diff.png"));
            palmFrondMat.SetTexture("_BumpMap", LoadTex($"{TexDir}/Generated/PalmFrond_Nor.png"));
            palmFrondMat.SetColor("_BaseColor", new Color(0.74f, 0.86f, 0.66f, 1f));
            palmFrondMat.SetColor("_SSSColor", new Color(0.82f, 0.78f, 0.28f, 1f));
            palmFrondMat.SetFloat("_SSSStrength", 0.78f);
            palmFrondMat.SetFloat("_WindSpeed", 1.55f);
            palmFrondMat.SetFloat("_WindStrength", 0.16f);
            palmFrondMat.SetFloat("_FlutterStrength", 0.032f);
            palmFrondMat.SetFloat("_AlphaClip", 0f);
            palmFrondMat.SetColor("_HorizonFogColor", HorizonMistColor);
            EditorUtility.SetDirty(palmFrondMat);

            Material beachGrassMat = CreateOrUpdateMaterial("BeachGrass", foliageShader);
            beachGrassMat.SetTexture("_BaseMap", LoadTex($"{TexDir}/Generated/PalmFrond_Diff.png"));
            beachGrassMat.SetTexture("_BumpMap", LoadTex($"{TexDir}/Generated/PalmFrond_Nor.png"));
            beachGrassMat.SetColor("_BaseColor", new Color(0.76f, 0.74f, 0.42f, 1f)); // sun-kissed golden sea oats!
            beachGrassMat.SetColor("_SSSColor", new Color(0.95f, 0.78f, 0.34f, 1f));
            beachGrassMat.SetFloat("_SSSStrength", 0.65f);
            beachGrassMat.SetFloat("_WindSpeed", 2.0f);
            beachGrassMat.SetFloat("_WindStrength", 0.09f);
            beachGrassMat.SetFloat("_FlutterStrength", 0.025f);
            beachGrassMat.SetFloat("_AlphaClip", 0f);
            beachGrassMat.SetColor("_HorizonFogColor", HorizonMistColor);
            EditorUtility.SetDirty(beachGrassMat);

            Material fernMat = CreateOrUpdateMaterial("CoastalFern", foliageShader);
            fernMat.SetTexture("_BaseMap", LoadTex($"{DownDir}/fern_02/textures/fern_02_diff_rgba.png"));
            fernMat.SetTexture("_BumpMap", LoadTex($"{DownDir}/fern_02/textures/fern_02_nor_gl_1k.exr"));
            fernMat.SetColor("_BaseColor", new Color(0.78f, 0.86f, 0.70f, 1f));
            fernMat.SetColor("_SSSColor", new Color(0.68f, 0.74f, 0.22f, 1f));
            fernMat.SetFloat("_SSSStrength", 0.55f);
            fernMat.SetFloat("_WindSpeed", 1.75f);
            fernMat.SetFloat("_WindStrength", 0.04f);
            fernMat.SetFloat("_FlutterStrength", 0.015f);
            fernMat.SetFloat("_AlphaClip", 1f);
            fernMat.SetFloat("_Cutoff", 0.38f);
            fernMat.SetColor("_HorizonFogColor", HorizonMistColor);
            EditorUtility.SetDirty(fernMat);

            // Standard URP Lit PBR Materials backed by real Poly Haven scans!
            Material palmTrunkMat = BuildUrpLitMat("PalmTrunk",
                $"{TexDir}/palm_tree_bark/palm_tree_bark_diff_1k.jpg",
                $"{TexDir}/palm_tree_bark/palm_tree_bark_nor_gl_1k.jpg",
                new Color(0.56f, 0.50f, 0.44f, 1f), smoothness: 0.14f, bumpScale: 1.35f);

            Material palmCocoMat = BuildUrpLitMat("PalmCoconuts",
                $"{TexDir}/palm_tree_bark/palm_tree_bark_diff_1k.jpg",
                $"{TexDir}/palm_tree_bark/palm_tree_bark_nor_gl_1k.jpg",
                new Color(0.38f, 0.29f, 0.16f, 1f), smoothness: 0.25f, bumpScale: 0.6f);

            Material deckPlanksMat = BuildUrpLitMat("DeckPlanks",
                $"{TexDir}/weathered_brown_planks/weathered_brown_planks_diff_1k.jpg",
                $"{TexDir}/weathered_brown_planks/weathered_brown_planks_nor_gl_1k.jpg",
                new Color(0.88f, 0.78f, 0.68f, 1f), smoothness: 0.26f, bumpScale: 1.1f);

            Material deckTrimMat = BuildUrpLitMat("DeckTrim",
                $"{TexDir}/weathered_brown_planks/weathered_brown_planks_diff_1k.jpg",
                $"{TexDir}/weathered_brown_planks/weathered_brown_planks_nor_gl_1k.jpg",
                new Color(0.60f, 0.50f, 0.42f, 1f), smoothness: 0.20f, bumpScale: 1.15f);

            Material teakWoodMat = BuildUrpLitMat("TeakWood",
                $"{TexDir}/weathered_brown_planks/weathered_brown_planks_diff_1k.jpg",
                $"{TexDir}/weathered_brown_planks/weathered_brown_planks_nor_gl_1k.jpg",
                new Color(0.82f, 0.60f, 0.42f, 1f), smoothness: 0.36f, bumpScale: 0.75f);

            Material linenMat = BuildUrpLitMat("LinenFabric",
                $"{TexDir}/Generated/ResortLinen_Diff.png",
                $"{TexDir}/Generated/ResortLinen_Nor.png",
                new Color(0.95f, 0.90f, 0.82f, 1f), smoothness: 0.12f, bumpScale: 0.8f);

            Material ropeMat = BuildUrpLitMat("NauticalRope",
                $"{TexDir}/Generated/ResortLinen_Diff.png",
                $"{TexDir}/Generated/ResortLinen_Nor.png",
                new Color(0.68f, 0.56f, 0.40f, 1f), smoothness: 0.08f, bumpScale: 1.35f, tiling: new Vector2(2f, 6f));

            Material boulderMat = BuildUrpLitMat("Boulder01",
                $"{DownDir}/boulder_01/textures/boulder_01_diff_1k.jpg",
                $"{DownDir}/boulder_01/textures/boulder_01_nor_gl_1k.exr",
                new Color(0.88f, 0.84f, 0.80f, 1f), smoothness: 0.22f, bumpScale: 1.15f);

            Material coastRocksMat = BuildUrpLitMat("CoastRocks05",
                $"{DownDir}/coast_rocks_05/textures/coast_rocks_05_diff_1k.jpg",
                $"{DownDir}/coast_rocks_05/textures/coast_rocks_05_nor_gl_1k.exr",
                new Color(0.86f, 0.82f, 0.78f, 1f), smoothness: 0.24f, bumpScale: 1.15f);

            Material driftwoodMat = BuildUrpLitMat("Driftwood",
                $"{DownDir}/dead_tree_trunk/textures/dead_tree_trunk_diff_1k.jpg",
                $"{DownDir}/dead_tree_trunk/textures/dead_tree_trunk_nor_gl_1k.exr",
                new Color(0.84f, 0.78f, 0.70f, 1f), smoothness: 0.16f, bumpScale: 1.2f);

            Material lanternWoodMat = BuildUrpLitMat("WoodenLanternWood",
                $"{DownDir}/wooden_lantern_01/textures/wooden_lantern_01_diff_1k.jpg",
                $"{DownDir}/wooden_lantern_01/textures/wooden_lantern_01_nor_gl_1k.exr",
                new Color(0.92f, 0.85f, 0.78f, 1f), smoothness: 0.30f, metallic: 0.15f, bumpScale: 1.0f);

            Material lanternGlassMat = BuildUrpLitMat("WoodenLanternGlass",
                null, null,
                new Color(1.0f, 0.86f, 0.62f, 0.26f), smoothness: 0.88f, metallic: 0.05f, transparent: true);

            Shader unlitShader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            Material candleGlowMat = CreateOrUpdateMaterial("LanternCandleGlow", unlitShader);
            candleGlowMat.SetColor("_BaseColor", new Color(1.0f, 0.78f, 0.40f, 1f));
            EditorUtility.SetDirty(candleGlowMat);

            Material campfireStonesMat = BuildUrpLitMat("CampfireStones",
                $"{TexDir}/seaside_rock/seaside_rock_diff_1k.jpg",
                $"{TexDir}/seaside_rock/seaside_rock_nor_gl_1k.jpg",
                new Color(0.68f, 0.64f, 0.60f, 1f), smoothness: 0.20f, bumpScale: 1.15f);

            Material campfireWoodMat = BuildUrpLitMat("CampfireWood",
                $"{DownDir}/dead_tree_trunk/textures/dead_tree_trunk_diff_1k.jpg",
                $"{DownDir}/dead_tree_trunk/textures/dead_tree_trunk_nor_gl_1k.exr",
                new Color(0.22f, 0.16f, 0.13f, 1f), smoothness: 0.10f, bumpScale: 1.1f);

            Material campfireEmbersMat = CreateOrUpdateMaterial("CampfireEmbers", unlitShader);
            campfireEmbersMat.SetColor("_BaseColor", new Color(1.0f, 0.36f, 0.05f, 1f));
            EditorUtility.SetDirty(campfireEmbersMat);

            Shader flameShader = Shader.Find("Quest2DTo3D/BeachCampfireFlame");
            Material flameMat = CreateOrUpdateMaterial("CampfireFlame", flameShader);
            flameMat.SetColor("_InnerColor", new Color(1.0f, 0.94f, 0.62f, 1f));
            flameMat.SetColor("_OuterColor", new Color(1.0f, 0.36f, 0.04f, 1f));
            flameMat.SetFloat("_Intensity", 1.75f);
            flameMat.SetFloat("_Speed", 4.4f);
            EditorUtility.SetDirty(flameMat);

            Shader islandShader = Shader.Find("Quest2DTo3D/BeachHorizonIsland");
            Material islandMat = CreateOrUpdateMaterial("HorizonIsland", islandShader);
            islandMat.SetColor("_BaseColor", new Color(0.14f, 0.14f, 0.19f, 1f));
            islandMat.SetColor("_RimColor", new Color(0.95f, 0.65f, 0.46f, 1f));
            islandMat.SetColor("_HorizonFogColor", HorizonMistColor);
            islandMat.SetVector("_SunDir", new Vector4(SunDirectionWorld.x, SunDirectionWorld.y, SunDirectionWorld.z, 0f));
            islandMat.SetFloat("_HazeAmount", 0.68f);
            EditorUtility.SetDirty(islandMat);

            // ================================================================
            // 2. SUNSET DIRECTIONAL LIGHT & SKYBOX REFLECTION PROBE
            // ================================================================
            var sunGo = new GameObject("BeachSun_DirectionalLight");
            sunGo.transform.SetParent(beachControllerGo.transform, false);
            // Light shines FROM SunDirectionWorld toward the beach!
            sunGo.transform.rotation = Quaternion.LookRotation(-SunDirectionWorld, Vector3.up);
            var sunLight = sunGo.AddComponent<Light>();
            sunLight.type = LightType.Directional;
            sunLight.color = new Color(1.0f, 0.74f, 0.50f, 1f);
            sunLight.intensity = 1.70f;
            sunLight.shadows = LightShadows.Soft;
            sunLight.shadowStrength = 0.65f;

            // Instant skybox-only ReflectionProbe (0 geometry cost!) so Ocean & Wet Sand reflect the 4K Sunset HDRI from Frame 1!
            var probeGo = new GameObject("BeachSkybox_ReflectionProbe");
            probeGo.transform.SetParent(root.transform, false);
            probeGo.transform.localPosition = new Vector3(0f, 4f, 12f);
            var probe = probeGo.AddComponent<ReflectionProbe>();
            probe.mode = ReflectionProbeMode.Realtime;
            probe.refreshMode = ReflectionProbeRefreshMode.OnAwake;
            probe.timeSlicingMode = ReflectionProbeTimeSlicingMode.NoTimeSlicing;
            probe.clearFlags = ReflectionProbeClearFlags.Skybox;
            probe.cullingMask = 0; // Skybox only -> crisp clouds & golden sunset reflection in <1ms!
            probe.resolution = 256;
            probe.hdr = true;
            probe.size = new Vector3(360f, 120f, 360f);
            probe.intensity = 1.15f;

            // ================================================================
            // 3. BEACH COVE SAND TERRAIN & ANIMATED GERSTNER OCEAN
            // ================================================================
            var sandGo = InstantiateModel($"{BlenderDir}/BeachSandTerrain.fbx", "BeachSandTerrain", root.transform,
                Vector3.zero, Vector3.zero, Vector3.one);
            ApplyMaterialMap(sandGo, new Dictionary<string, Material> { { "BeachSandMat", sandMat } }, sandMat);

            // High-resolution near-shore ocean mesh asset saved cleanly
            Mesh oceanMesh = CreateOrUpdateOceanMeshAsset();
            var oceanGo = new GameObject("BeachOceanWater");
            oceanGo.transform.SetParent(root.transform, false);
            oceanGo.AddComponent<MeshFilter>().sharedMesh = oceanMesh;
            oceanGo.AddComponent<MeshRenderer>().sharedMaterial = oceanMat;

            // ================================================================
            // 4. COZY RESORT WOODEN BOARDWALK DECK, LOUNGERS & SIDE TABLES
            // ================================================================
            // Rotate 180 deg so the rope-bollard rail wraps neatly BEHIND & BESIDE the viewer, keeping the front ocean view 100% open!
            var deckGo = InstantiateModel($"{BlenderDir}/BeachDeck_Terrace.fbx", "BeachDeck_Terrace", root.transform,
                new Vector3(0f, 0.0f, 0f), new Vector3(0f, 180f, 0f), Vector3.one);
            ApplyMaterialMap(deckGo, new Dictionary<string, Material>
            {
                { "DeckPlanks", deckPlanksMat },
                { "DeckTrim", deckTrimMat },
                { "NauticalRope", ropeMat }
            }, deckPlanksMat);

            // Left & Right Resort Teak Beach Loungers facing forward (+Z) toward the sunset ocean & 3D screen!
            var loungerMatMap = new Dictionary<string, Material>
            {
                { "TeakWood", teakWoodMat },
                { "LinenFabric", linenMat }
            };
            var loungerL = InstantiateModel($"{BlenderDir}/BeachLounger.fbx", "BeachLounger_Left", root.transform,
                new Vector3(-1.88f, 0.065f, -0.35f), new Vector3(0f, 162f, 0f), Vector3.one);
            ApplyMaterialMap(loungerL, loungerMatMap, teakWoodMat);

            var loungerR = InstantiateModel($"{BlenderDir}/BeachLounger.fbx", "BeachLounger_Right", root.transform,
                new Vector3(1.88f, 0.065f, -0.35f), new Vector3(0f, 198f, 0f), Vector3.one);
            ApplyMaterialMap(loungerR, loungerMatMap, teakWoodMat);

            // Matching Teak Side Tables flanking front deck corners
            var tableL = InstantiateModel($"{BlenderDir}/BeachSideTable.fbx", "BeachSideTable_Left", root.transform,
                new Vector3(-2.32f, 0.065f, 1.38f), new Vector3(0f, 12f, 0f), Vector3.one);
            ApplyMaterialMap(tableL, new Dictionary<string, Material> { { "TeakWood", teakWoodMat } }, teakWoodMat);

            var tableR = InstantiateModel($"{BlenderDir}/BeachSideTable.fbx", "BeachSideTable_Right", root.transform,
                new Vector3(2.32f, 0.065f, 1.38f), new Vector3(0f, -14f, 0f), Vector3.one);
            ApplyMaterialMap(tableR, new Dictionary<string, Material> { { "TeakWood", teakWoodMat } }, teakWoodMat);

            // ================================================================
            // 5. PHOTOREALISTIC WOODEN COASTAL LANTERNS (Poly Haven) + CANDLE GLOW
            // ================================================================
            var lanternMatMap = new Dictionary<string, Material>
            {
                { "wooden_lantern_01", lanternWoodMat },
                { "wooden_lantern_01_glass", lanternGlassMat }
            };
            var lanternCandleRenderers = new List<Renderer>();
            var lanternLights = new List<Light>();

            Vector3[] lanternPositions =
            {
                new Vector3(-2.32f, 0.51f, 1.38f),   // On left side table
                new Vector3( 2.32f, 0.51f, 1.38f),   // On right side table
                new Vector3(-2.82f, 0.61f, 1.88f),   // On front-left deck bollard
                new Vector3( 2.82f, 0.61f, 1.88f),   // On front-right deck bollard
            };
            float[] lanternYaws = { 24f, -28f, -15f, 19f };

            for (int i = 0; i < lanternPositions.Length; i++)
            {
                var lan = InstantiateModel($"{DownDir}/wooden_lantern_01/wooden_lantern_01_vr.fbx",
                    $"WoodenLantern_{i}", root.transform, lanternPositions[i], new Vector3(0f, lanternYaws[i], 0f), Vector3.one * 0.92f);
                ApplyMaterialMap(lan, lanternMatMap, lanternWoodMat);

                // Warm glowing candle flame orb tucked cleanly inside the glass lantern
                var bulb = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                bulb.name = "CandleFlameGlow";
                Object.DestroyImmediate(bulb.GetComponent<Collider>());
                bulb.transform.SetParent(lan.transform, false);
                bulb.transform.localPosition = new Vector3(0f, 0.16f, 0f);
                bulb.transform.localScale = new Vector3(0.055f, 0.085f, 0.055f);
                var bulbRend = bulb.GetComponent<MeshRenderer>();
                bulbRend.sharedMaterial = candleGlowMat;
                lanternCandleRenderers.Add(bulbRend);
            }

            // Two warm balanced URP Point Lights for the left & right terrace lantern clusters (within Quest 4-light budget!)
            lanternLights.Add(CreatePointLight("TerraceLanternLight_Left", root.transform,
                new Vector3(-2.55f, 0.92f, 1.75f), new Color(1.0f, 0.70f, 0.34f, 1f), 1.9f, 9.0f));
            lanternLights.Add(CreatePointLight("TerraceLanternLight_Right", root.transform,
                new Vector3(2.55f, 0.92f, 1.75f), new Color(1.0f, 0.70f, 0.34f, 1f), 1.9f, 9.0f));

            // ================================================================
            // 6. STONE-RING BEACH CAMPFIRE (Front-Left on Sand, Clear of Screen!)
            // ================================================================
            Vector3 firePos = new Vector3(-4.95f, -0.02f, 4.35f);
            var fireGo = InstantiateModel($"{BlenderDir}/BeachCampfire.fbx", "BeachCampfire", root.transform,
                firePos, new Vector3(0f, 18f, 0f), Vector3.one * 1.08f);
            ApplyMaterialMap(fireGo, new Dictionary<string, Material>
            {
                { "CampfireStones", campfireStonesMat },
                { "CharredWood", campfireWoodMat },
                { "CampfireEmbers", campfireEmbersMat }
            }, campfireStonesMat);

            Renderer emberRenderer = null;
            foreach (var r in fireGo.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.name.Contains("Ember"))
                    emberRenderer = r;
            }

            // 3 crossed flame quads for volumetric-looking flickering campfire flames from all 360° VR angles
            var flamesParent = new GameObject("CampfireFlames");
            flamesParent.transform.SetParent(fireGo.transform, false);
            flamesParent.transform.localPosition = new Vector3(0f, 0.14f, 0f);
            for (int f = 0; f < 3; f++)
            {
                var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
                q.name = $"FlameCard_{f}";
                Object.DestroyImmediate(q.GetComponent<Collider>());
                q.transform.SetParent(flamesParent.transform, false);
                q.transform.localPosition = new Vector3(0f, 0.28f, 0f);
                q.transform.localRotation = Quaternion.Euler(0f, f * 60f, 0f);
                q.transform.localScale = new Vector3(0.58f, 0.72f, 1f);
                q.GetComponent<MeshRenderer>().sharedMaterial = flameMat;
            }

            Light campfireLight = CreatePointLight("CampfirePointLight", root.transform,
                firePos + new Vector3(0f, 0.62f, 0f), new Color(1.0f, 0.48f, 0.14f, 1f), 3.6f, 2.48f);

            // ================================================================
            // 7. HERO SCULPTED COCONUT PALM GROVE (10 Palms Framing the Cove!)
            // ================================================================
            var palmMatMap = new Dictionary<string, Material>
            {
                { "PalmTrunk", palmTrunkMat },
                { "PalmCoconuts", palmCocoMat },
                { "PalmFrond", palmFrondMat }
            };

            var palmPlacements = new (string fbx, Vector3 pos, float yaw, float scale)[]
            {
                // Left Cove Framing Palms (gracefully leaning toward water, firmly rooted on dry dunes, center corridor 100% open!)
                ("CoconutPalm_HeroA.fbx", new Vector3(-8.6f,  -0.04f,  4.8f),   15f, 1.00f),
                ("CoconutPalm_HeroB.fbx", new Vector3(-12.8f,  0.15f,  7.4f),  165f, 1.06f),
                ("CoconutPalm_HeroC.fbx", new Vector3(-18.2f,  0.30f,  9.8f),   35f, 1.12f),
                ("CoconutPalm_HeroC.fbx", new Vector3(-7.4f,   0.04f, -2.8f),  -25f, 0.96f),
                ("CoconutPalm_HeroA.fbx", new Vector3(-14.2f,  0.65f,  1.2f),   48f, 1.14f),
                // Right Cove Framing Palms
                ("CoconutPalm_HeroB.fbx", new Vector3( 8.8f,  -0.04f,  5.0f),  -12f, 1.02f),
                ("CoconutPalm_HeroA.fbx", new Vector3(13.2f,   0.16f,  7.6f), -160f, 1.08f),
                ("CoconutPalm_HeroC.fbx", new Vector3(18.6f,   0.30f, 10.2f), -145f, 1.10f),
                ("CoconutPalm_HeroC.fbx", new Vector3( 7.6f,   0.04f, -3.0f),  155f, 0.94f),
                ("CoconutPalm_HeroB.fbx", new Vector3(14.8f,   0.70f,  1.6f),  -42f, 1.15f),
            };

            var palmsParent = new GameObject("CoconutPalmGrove");
            palmsParent.transform.SetParent(root.transform, false);
            for (int i = 0; i < palmPlacements.Length; i++)
            {
                var p = palmPlacements[i];
                var palm = InstantiateModel($"{BlenderDir}/{p.fbx}", $"CoconutPalm_{i}", palmsParent.transform,
                    p.pos, new Vector3(0f, p.yaw, 0f), Vector3.one * p.scale);
                ApplyMaterialMap(palm, palmMatMap, palmTrunkMat);
            }

            // ================================================================
            // 8. PHOTOGRAMMETRY COASTAL ROCKS, BOULDERS & DRIFTWOOD (Poly Haven)
            // ================================================================
            var rocksParent = new GameObject("CoastalRocksAndDriftwood");
            rocksParent.transform.SetParent(root.transform, false);

            var coastRockPlacements = new (Vector3 pos, Vector3 rot, Vector3 scale)[]
            {
                (new Vector3(-12.2f, -0.48f,  9.8f), new Vector3(0f,  28f, 0f), new Vector3(1.55f, 1.35f, 1.55f)),
                (new Vector3(-19.5f, -0.52f, 13.8f), new Vector3(0f,  72f, 0f), new Vector3(2.25f, 1.95f, 2.10f)),
                (new Vector3( 12.8f, -0.48f, 10.2f), new Vector3(0f, -38f, 0f), new Vector3(1.65f, 1.40f, 1.65f)),
                (new Vector3( 20.0f, -0.52f, 14.2f), new Vector3(0f, -84f, 0f), new Vector3(2.30f, 2.00f, 2.15f)),
            };
            for (int i = 0; i < coastRockPlacements.Length; i++)
            {
                var r = coastRockPlacements[i];
                var go = InstantiateModel($"{DownDir}/coast_rocks_05/coast_rocks_05_vr.fbx", $"CoastRocks_{i}",
                    rocksParent.transform, r.pos, r.rot, r.scale);
                ApplyMaterialMap(go, null, coastRocksMat);
            }

            var boulderPlacements = new (Vector3 pos, Vector3 rot, Vector3 scale)[]
            {
                (new Vector3(-9.4f,  -0.24f,  8.6f), new Vector3(4f,   18f, -5f), new Vector3(1.30f, 1.10f, 1.25f)),
                (new Vector3(-14.6f,  0.02f,  6.4f), new Vector3(-3f,  85f,  4f), new Vector3(1.65f, 1.35f, 1.50f)),
                (new Vector3( 9.8f,  -0.25f,  8.9f), new Vector3(-5f, -24f,  3f), new Vector3(1.35f, 1.15f, 1.30f)),
                (new Vector3( 15.0f,  0.04f,  6.8f), new Vector3(2f,  112f, -4f), new Vector3(1.75f, 1.40f, 1.55f)),
                (new Vector3(-6.8f,  -0.16f,  6.9f), new Vector3(8f,   44f,  2f), new Vector3(0.68f, 0.52f, 0.65f)),
                (new Vector3( 7.2f,  -0.18f,  7.1f), new Vector3(-6f, -58f,  4f), new Vector3(0.75f, 0.56f, 0.70f)),
            };
            for (int i = 0; i < boulderPlacements.Length; i++)
            {
                var b = boulderPlacements[i];
                var go = InstantiateModel($"{DownDir}/boulder_01/boulder_01_vr.fbx", $"CoastalBoulder_{i}",
                    rocksParent.transform, b.pos, b.rot, b.scale);
                ApplyMaterialMap(go, null, boulderMat);
            }

            // Weathered Driftwood Logs resting naturally on the sand
            var drift1 = InstantiateModel($"{DownDir}/dead_tree_trunk/dead_tree_trunk_vr.fbx", "DriftwoodLog_Right",
                rocksParent.transform, new Vector3(5.6f, -0.04f, 4.7f), new Vector3(2f, -34f, -3f), Vector3.one * 0.95f);
            ApplyMaterialMap(drift1, null, driftwoodMat);

            var drift2 = InstantiateModel($"{DownDir}/dead_tree_trunk/dead_tree_trunk_vr.fbx", "DriftwoodLog_Left",
                rocksParent.transform, new Vector3(-7.6f, 0.02f, 2.9f), new Vector3(-2f, 52f, 2f), Vector3.one * 0.82f);
            ApplyMaterialMap(drift2, null, driftwoodMat);

            // ================================================================
            // 9. COASTAL FERNS (Poly Haven) & SWAYING DUNE BEACH GRASS
            // ================================================================
            var foliageParent = new GameObject("CoastalFernsAndDuneGrass");
            foliageParent.transform.SetParent(root.transform, false);

            Vector3[] fernPositions =
            {
                new Vector3(-7.8f,  0.00f,  4.4f),
                new Vector3(-9.2f,  0.00f,  5.2f),
                new Vector3(-12.0f, 0.14f,  6.8f),
                new Vector3(-6.8f,  0.04f, -2.2f),
                new Vector3(-4.2f,  0.02f, -2.5f),
                new Vector3( 8.2f,  0.00f,  4.6f),
                new Vector3( 9.5f,  0.00f,  5.4f),
                new Vector3( 12.4f, 0.14f,  7.0f),
                new Vector3( 7.0f,  0.04f, -2.4f),
                new Vector3( 4.4f,  0.02f, -2.6f),
                new Vector3(-10.2f, 0.12f,  2.2f),
                new Vector3( 10.6f, 0.12f,  2.4f),
            };
            for (int i = 0; i < fernPositions.Length; i++)
            {
                float sc = 1.05f + (i % 3) * 0.22f;
                var fern = InstantiateModel($"{DownDir}/fern_02/fern_02_vr.fbx", $"CoastalFern_{i}",
                    foliageParent.transform, fernPositions[i], new Vector3(0f, i * 47f, 0f), Vector3.one * sc);
                ApplyMaterialMap(fern, null, fernMat);
            }

            Vector3[] grassPositions =
            {
                // Framing deck edges softly
                new Vector3(-3.35f, -0.01f,  1.6f), new Vector3(-3.55f, -0.01f, -0.6f), new Vector3(-3.40f, 0.00f, -2.2f),
                new Vector3( 3.35f, -0.01f,  1.5f), new Vector3( 3.55f, -0.01f, -0.7f), new Vector3( 3.45f, 0.00f, -2.1f),
                // Left dunes & palm bases
                new Vector3(-6.4f,  -0.01f,  4.8f), new Vector3(-8.0f,  -0.02f,  5.4f), new Vector3(-9.4f,  0.02f,  4.2f),
                new Vector3(-10.8f,  0.16f,  7.2f), new Vector3(-12.8f,  0.34f,  5.0f), new Vector3(-8.4f,  0.05f,  0.8f),
                new Vector3(-6.6f,   0.04f, -1.6f), new Vector3(-11.4f,  0.42f, -1.2f),
                // Right dunes & palm bases
                new Vector3( 6.6f,  -0.01f,  5.1f), new Vector3( 8.4f,  -0.02f,  5.8f), new Vector3( 9.8f,  0.02f,  4.4f),
                new Vector3( 11.2f,  0.16f,  7.6f), new Vector3( 13.2f,  0.35f,  5.2f), new Vector3( 8.8f,  0.05f,  1.0f),
                new Vector3( 6.8f,   0.04f, -1.8f), new Vector3( 11.8f,  0.44f, -1.0f),
            };
            for (int i = 0; i < grassPositions.Length; i++)
            {
                float sc = 0.90f + (i % 4) * 0.16f;
                var g = InstantiateModel($"{BlenderDir}/BeachGrassClump.fbx", $"DuneGrass_{i}",
                    foliageParent.transform, grassPositions[i], new Vector3(0f, i * 63f, 0f), Vector3.one * sc);
                ApplyMaterialMap(g, null, beachGrassMat);
            }

            // ================================================================
            // 10. DISTANT SCULPTED VOLCANIC TROPICAL HORIZON ISLANDS
            // ================================================================
            var islLeft = InstantiateModel($"{BlenderDir}/HorizonIsland_Left.fbx", "HorizonIsland_Left", root.transform,
                new Vector3(-48f, -0.4f, 94f), new Vector3(0f, 14f, 0f), Vector3.one * 1.15f);
            ApplyMaterialMap(islLeft, null, islandMat);

            var islRight = InstantiateModel($"{BlenderDir}/HorizonIsland_Right.fbx", "HorizonIsland_Right", root.transform,
                new Vector3(56f, -0.4f, 108f), new Vector3(0f, -18f, 0f), Vector3.one * 1.25f);
            ApplyMaterialMap(islRight, null, islandMat);

            // ================================================================
            // 11. STRIP ALL COLLIDERS (GUARANTEE UNOBSTRUCTED VR LASER INPUT!)
            // ================================================================
            foreach (var col in root.GetComponentsInChildren<Collider>(true))
                Object.DestroyImmediate(col);

            // ================================================================
            // 12. WIRE SERIALIZED REFERENCES INTO BeachEnvironmentController
            // ================================================================
            var so = new SerializedObject(controller);
            so.FindProperty("startInBeachEnvironment").boolValue = true;
            so.FindProperty("beachRoot").objectReferenceValue = root;
            so.FindProperty("darkCinemaFloor").objectReferenceValue = darkCinemaFloor;
            so.FindProperty("mainCamera").objectReferenceValue = mainCamera;
            so.FindProperty("beachSkyboxMaterial").objectReferenceValue = skyMat;
            so.FindProperty("sunLight").objectReferenceValue = sunLight;
            so.FindProperty("campfireLight").objectReferenceValue = campfireLight;
            so.FindProperty("campfireEmberRenderer").objectReferenceValue = emberRenderer;
            so.FindProperty("beachFogColor").colorValue = HorizonMistColor;
            so.FindProperty("beachFogDensity").floatValue = 0.0042f;
            so.FindProperty("beachAmbientIntensity").floatValue = 0.88f;
            so.FindProperty("beachReflectionIntensity").floatValue = 1.05f;

            var llProp = so.FindProperty("lanternLights");
            llProp.arraySize = lanternLights.Count;
            for (int i = 0; i < lanternLights.Count; i++)
                llProp.GetArrayElementAtIndex(i).objectReferenceValue = lanternLights[i];

            var lcProp = so.FindProperty("lanternCandleRenderers");
            lcProp.arraySize = lanternCandleRenderers.Count;
            for (int i = 0; i < lanternCandleRenderers.Count; i++)
                lcProp.GetArrayElementAtIndex(i).objectReferenceValue = lanternCandleRenderers[i];

            so.ApplyModifiedPropertiesWithoutUndo();

            // Apply initial Beach RenderSettings right into the saved scene so Editor preview matches runtime!
            RenderSettings.skybox = skyMat;
            RenderSettings.sun = sunLight;
            RenderSettings.ambientMode = AmbientMode.Skybox;
            RenderSettings.ambientIntensity = 0.88f;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.reflectionIntensity = 1.05f;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = HorizonMistColor;
            RenderSettings.fogDensity = 0.0042f;
            if (mainCamera != null)
            {
                mainCamera.clearFlags = CameraClearFlags.Skybox;
                mainCamera.farClipPlane = 709.68f;
            }
            if (darkCinemaFloor != null)
                darkCinemaFloor.SetActive(false);

            DynamicGI.UpdateEnvironment();
            Debug.Log("[BeachEnvironmentBuilder] Realistic Sunset Cove Beach environment assembled with 4K HDRI, PBR Gerstner ocean, Blender palms/deck/loungers/campfire, and Poly Haven photogrammetry assets!");
        }

        private static GameObject InstantiateModel(string assetPath, string objName, Transform parent, Vector3 pos, Vector3 euler, Vector3 scale)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
            if (prefab == null)
            {
                Debug.LogError($"[BeachEnvironmentBuilder] Failed to load FBX model at {assetPath}");
                var fallback = new GameObject(objName + "_MISSING");
                fallback.transform.SetParent(parent, false);
                return fallback;
            }
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
            go.name = objName;
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(euler);
            go.transform.localScale = scale;
            return go;
        }

        private static void ApplyMaterialMap(GameObject go, Dictionary<string, Material> map, Material fallback)
        {
            if (go == null) return;
            foreach (var rend in go.GetComponentsInChildren<MeshRenderer>(true))
            {
                var orig = rend.sharedMaterials;
                var next = new Material[orig.Length];
                for (int i = 0; i < orig.Length; i++)
                {
                    Material chosen = fallback;
                    if (map != null && orig[i] != null)
                    {
                        string mName = orig[i].name;
                        foreach (var kv in map)
                        {
                            if (mName.Contains(kv.Key))
                            {
                                chosen = kv.Value;
                                break;
                            }
                        }
                    }
                    next[i] = chosen;
                }
                rend.sharedMaterials = next;
                rend.shadowCastingMode = ShadowCastingMode.On;
                rend.receiveShadows = true;
            }
        }

        private static Light CreatePointLight(string name, Transform parent, Vector3 pos, Color color, float intensity, float range)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            var l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = color;
            l.intensity = intensity;
            l.range = range;
            l.shadows = LightShadows.None; // fast on Meta Quest!
            return l;
        }

        private static Mesh CreateOrUpdateOceanMeshAsset()
        {
            Directory.CreateDirectory(MatDir);
            string meshPath = $"{BeachRootDir}/BeachOceanMesh.asset";
            Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
            if (mesh == null)
            {
                mesh = new Mesh { name = "BeachOceanMesh" };
                AssetDatabase.CreateAsset(mesh, meshPath);
            }
            else
            {
                mesh.Clear();
            }

            const int segX = 88;
            const int segZ = 68;
            const float width = 320f;
            const float startZ = 4.6f; // tucked cleanly under sloping beach sand!
            const float endZ = 165f;
            const float waterY = -0.32f;

            int cols = segX + 1;
            int rows = segZ + 1;
            var verts = new Vector3[cols * rows];
            var uvs = new Vector2[cols * rows];
            var tris = new int[segX * segZ * 6];

            for (int z = 0; z < rows; z++)
            {
                float vz = (float)z / segZ;
                // Concentrate fine vertex resolution near the shoreline for crisp Gerstner swells!
                float wz = Mathf.Lerp(startZ, endZ, vz * vz);
                for (int x = 0; x < cols; x++)
                {
                    float vx = (float)x / segX;
                    float wx = (vx - 0.5f) * width;
                    int idx = z * cols + x;
                    verts[idx] = new Vector3(wx, waterY, wz);
                    uvs[idx] = new Vector2(vx, vz);
                }
            }

            int ti = 0;
            for (int z = 0; z < segZ; z++)
            {
                for (int x = 0; x < segX; x++)
                {
                    int bl = z * cols + x;
                    int br = bl + 1;
                    int tl = bl + cols;
                    int tr = tl + 1;
                    tris[ti++] = bl; tris[ti++] = tl; tris[ti++] = br;
                    tris[ti++] = br; tris[ti++] = tl; tris[ti++] = tr;
                }
            }

            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            EditorUtility.SetDirty(mesh);
            return mesh;
        }

        [MenuItem("Quest 2D-to-3D/3. Capture Realistic Beach Previews")]
        public static void RebuildAndCapturePreviews()
        {
            QuestProjectSetup.ConfigureAll();

            string outDir = @"C:\Users\Adithya\.gemini\antigravity\brain\7b5444a1-90a5-4e1b-b888-61bb8505aede\scratch\unity_previews";
            Directory.CreateDirectory(outDir);

            // Force reflection probe & skybox GI update before capturing!
            DynamicGI.UpdateEnvironment();
            var probe = Object.FindFirstObjectByType<ReflectionProbe>();
            if (probe != null) probe.RenderProbe();

            var camGo = new GameObject("PreviewCaptureCamera");
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.fieldOfView = 72f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 709.68f;
            cam.allowMSAA = true;
            cam.allowHDR = false;

            var screenGo = GameObject.Find("CurvedCinemaScreen");
            var hudGo = GameObject.Find("CinemaHUD_Canvas");

            // Shot 1: VR Viewer POV WITH Cinema Screen & HUD
            camGo.transform.position = new Vector3(0f, 1.35f, 0f);
            camGo.transform.rotation = Quaternion.Euler(2f, 0f, 0f);
            CaptureCameraToPng(cam, Path.Combine(outDir, "preview_01_vr_cinema.png"), 1280, 720);

            // Temporarily hide Screen & HUD to inspect pure Beach Environment composition
            if (screenGo != null) screenGo.SetActive(false);
            if (hudGo != null) hudGo.SetActive(false);

            // Shot 2: VR Viewer POV Pure Beach Horizon & Cove
            camGo.transform.position = new Vector3(0f, 1.45f, -0.4f);
            camGo.transform.rotation = Quaternion.Euler(4f, 0f, 0f);
            CaptureCameraToPng(cam, Path.Combine(outDir, "preview_02_beach_pov.png"), 1280, 720);

            // Shot 3: Wide Resort Deck, Loungers, Lanterns, Campfire & Palms Overview
            camGo.transform.position = new Vector3(4.6f, 2.55f, -4.4f);
            camGo.transform.LookAt(new Vector3(-1.8f, 1.0f, 5.5f));
            CaptureCameraToPng(cam, Path.Combine(outDir, "preview_03_deck_campfire.png"), 1280, 720);

            // Shot 4: Low Shoreline Angle (Wet Sand Reflections, Driftwood, Rocks, Surf & Sunset)
            camGo.transform.position = new Vector3(-3.8f, 1.55f, 2.2f);
            camGo.transform.LookAt(new Vector3(4.5f, 0.8f, 11.5f));
            CaptureCameraToPng(cam, Path.Combine(outDir, "preview_04_shoreline.png"), 1280, 720);

            if (screenGo != null) screenGo.SetActive(true);
            if (hudGo != null) hudGo.SetActive(true);
            Object.DestroyImmediate(camGo);
            Debug.Log($"[BeachEnvironmentBuilder] Saved 4 realistic beach preview screenshots to {outDir}");
        }

        private static void CaptureCameraToPng(Camera cam, string filePath, int width, int height)
        {
            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            rt.antiAliasing = 4;
            cam.targetTexture = rt;
            cam.Render();

            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            tex.Apply();
            File.WriteAllBytes(filePath, tex.EncodeToPNG());

            RenderTexture.active = prev;
            cam.targetTexture = null;
            Object.DestroyImmediate(rt);
            Object.DestroyImmediate(tex);
        }
    }
}
