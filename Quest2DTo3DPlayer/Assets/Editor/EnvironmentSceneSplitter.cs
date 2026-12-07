using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Quest2DTo3D.Editor
{
    /// <summary>
    /// Splits QuestCinema.unity into a clean 3-scene additive architecture:
    /// 1. Assets/Scenes/QuestCinema.unity       -> Shared core (XR Origin, CurvedCinemaScreen, HUD, BrowserHUD, Lounge Chair, EventSystem, EnvironmentManager)
    /// 2. Assets/Scenes/BeachEnvironment.unity  -> Tropical Beach environment + BeachSun_DirectionalLight + BeachSceneBindings
    /// 3. Assets/Scenes/CinemaLounge.unity      -> Fixed & polished open-air modern pavilion + Dynamic Sky + architectural lighting + CinemaLoungeSceneBindings
    /// </summary>
    public static class EnvironmentSceneSplitter
    {
        private const string CoreScenePath = "Assets/Scenes/QuestCinema.unity";
        private const string BeachScenePath = "Assets/Scenes/BeachEnvironment.unity";
        private const string LoungeScenePath = "Assets/Scenes/CinemaLounge.unity";
        private const string LoungeMatFolder = "Assets/Environment/CinemaLounge/Materials";

        [MenuItem("Stage3D/Fix Terrazzo Wall Mesh UVs")]
        public static void FixTerrazzoWallMeshUVs()
        {
            const float floorTopY = 0.91f;
            const float ceilingBottomY = 6.20f;
            const float wallHeight = ceilingBottomY - floorTopY;
            const float innerHalfWidth = 11.5f;
            const float wallThickness = 0.90f;
            const float slantDeg = 12f;
            float cosSlant = Mathf.Cos(slantDeg * Mathf.Deg2Rad);
            float wallCenterY = floorTopY + wallHeight * 0.5f;

            const float cutoutHalfW = 6.25f;
            const float cutoutBottomY = 1.25f;
            const float cutoutTopY = 5.65f;
            const float cutoutCornerRadius = 0.58f;
            const float outerHalfSpan = innerHalfWidth + wallThickness * 0.8f;

            float fullSlantedH = (wallHeight + 0.90f) / cosSlant;
            float cutoutCenterY = (cutoutBottomY + cutoutTopY) * 0.5f;
            float cutoutHeight = cutoutTopY - cutoutBottomY;
            float cutoutSlantedH = cutoutHeight / cosSlant;
            float cutoutOffsetLocalY = (cutoutCenterY - wallCenterY) / cosSlant;

            EnsureFolderExists("Assets/Environment/CinemaLounge", "Models");
            CreateOrSaveRoundedCutoutWallMesh(
                "Assets/Environment/CinemaLounge/Models/TerrazzoRoundedCutoutWall.asset",
                outerHalfWidth: outerHalfSpan,
                outerHalfHeight: fullSlantedH * 0.5f,
                holeHalfWidth: cutoutHalfW,
                holeHalfHeight: cutoutSlantedH * 0.5f,
                holeCenterY: cutoutOffsetLocalY,
                cornerRadius: cutoutCornerRadius,
                thickness: 0.90f,
                cornerSegments: 16);

            // Normalize Terrasso.mat tiling to uniform 1:1 world scale (was non-uniform 6.9 x 2.1 from an older Cube)
            Material backWallMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Beach/Materials/Terrasso.mat");
            if (backWallMat != null)
            {
                Vector2 uniformScale = new Vector2(3.8f, 3.8f);
                if (backWallMat.HasProperty("_BaseMap"))
                    backWallMat.SetTextureScale("_BaseMap", uniformScale);
                if (backWallMat.HasProperty("_MainTex"))
                    backWallMat.SetTextureScale("_MainTex", uniformScale);
                EditorUtility.SetDirty(backWallMat);
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            SceneView.RepaintAll();
            Debug.Log("[EnvironmentSceneSplitter] Fixed TerrazzoRoundedCutoutWall.asset inner jamb UVs and normalized Terrasso.mat tiling.");
        }

        [MenuItem("Stage3D/Rebuild CinemaLounge Scene Only")]
        public static void RebuildCinemaLoungeOnly()
        {
            Scene existing = SceneManager.GetSceneByPath(LoungeScenePath);
            if (existing.isLoaded)
            {
                if (SceneManager.sceneCount == 1)
                    EditorSceneManager.OpenScene(CoreScenePath, OpenSceneMode.Single);
                else
                    EditorSceneManager.CloseScene(existing, true);
            }

            Material dynamicSkyMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Beach/Materials/BeachDynamicSkyy.mat");
            BuildCinemaLoungeScene(dynamicSkyMat);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[EnvironmentSceneSplitter] Rebuilt CinemaLounge.unity with sealed walls, extended roof, auto-hiding fence, and decor!");
        }

        [MenuItem("Stage3D/Split Into Additive Environment Scenes")]
        public static void SplitScenes()
        {
            // Ensure current QuestCinema scene is saved first so no user edits (e.g. Lounge Chair) are lost
            Scene coreScene = SceneManager.GetActiveScene();
            if (coreScene.path != CoreScenePath)
            {
                coreScene = EditorSceneManager.OpenScene(CoreScenePath, OpenSceneMode.Single);
            }
            else if (coreScene.isDirty)
            {
                EditorSceneManager.SaveScene(coreScene);
            }

            // Locate existing objects in QuestCinema
            GameObject oldBeachObj = FindRootObject(coreScene, "BeachEnvironment");
            GameObject oldBeachSunObj = FindRootObject(coreScene, "BeachSun_DirectionalLight");
            GameObject oldCinemaFloorObj = FindRootObject(coreScene, "CinemaFloor");
            Camera mainCam = Camera.main;
            if (mainCam == null)
                mainCam = Object.FindFirstObjectByType<Camera>(FindObjectsInactive.Include);

            Material dynamicSkyMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Beach/Materials/BeachDynamicSkyy.mat");
            Material beachSunsetSkyMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Beach/Materials/BeachSunsetSkybox.mat");
            Material beachNightSkyMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Beach/Materials/BeachNightSkybox.mat");

            // 1. Create or reuse EnvironmentManager in QuestCinema.unity and copy controller config
            GameObject envManagerObj = FindRootObject(coreScene, "EnvironmentManager");
            if (envManagerObj == null)
            {
                envManagerObj = new GameObject("EnvironmentManager");
                SceneManager.MoveGameObjectToScene(envManagerObj, coreScene);
            }

            BeachEnvironmentController persistentController = envManagerObj.GetComponent<BeachEnvironmentController>();
            if (persistentController == null)
                persistentController = envManagerObj.AddComponent<BeachEnvironmentController>();

            BeachEnvironmentController oldBeachController = oldBeachObj != null
                ? oldBeachObj.GetComponent<BeachEnvironmentController>()
                : null;

            // Capture old beach controller serialized references before moving BeachEnvironment out
            GameObject oldBeachRoot = null;
            Light oldSunLight = oldBeachSunObj != null ? oldBeachSunObj.GetComponent<Light>() : null;
            ReflectionProbe oldProbe = null;
            Volume oldPostVolume = null;
            Light oldCampfireLight = null;
            Light[] oldLanternLights = null;
            Renderer oldCampfireEmbers = null;
            Renderer[] oldLanternCandles = null;
            Material oldOceanMat = null;
            Material oldSandMat = null;
            Material oldMountainMat = null;
            Material[] oldFoliageMats = null;
            float savedSunElev = 24f;
            float savedSunAzim = 18f;
            float savedCloudCov = 0.214f;
            float savedCloudSpeed = 0.024f;

            if (oldBeachController != null)
            {
                var oldSo = new SerializedObject(oldBeachController);
                oldBeachRoot = oldSo.FindProperty("beachRoot")?.objectReferenceValue as GameObject;
                if (oldSo.FindProperty("sunLight")?.objectReferenceValue is Light sl) oldSunLight = sl;
                oldProbe = oldSo.FindProperty("skyboxReflectionProbe")?.objectReferenceValue as ReflectionProbe;
                oldPostVolume = oldSo.FindProperty("postProcessVolume")?.objectReferenceValue as Volume;
                oldCampfireLight = oldSo.FindProperty("campfireLight")?.objectReferenceValue as Light;
                oldCampfireEmbers = oldSo.FindProperty("campfireEmberRenderer")?.objectReferenceValue as Renderer;
                oldOceanMat = oldSo.FindProperty("oceanMaterial")?.objectReferenceValue as Material;
                oldSandMat = oldSo.FindProperty("sandMaterial")?.objectReferenceValue as Material;
                oldMountainMat = oldSo.FindProperty("mountainMaterial")?.objectReferenceValue as Material;
                oldLanternLights = ReadObjectArray<Light>(oldSo.FindProperty("lanternLights"));
                oldLanternCandles = ReadObjectArray<Renderer>(oldSo.FindProperty("lanternCandleRenderers"));
                oldFoliageMats = ReadObjectArray<Material>(oldSo.FindProperty("foliageMaterials"));
                if (oldSo.FindProperty("sunElevationDegrees") != null) savedSunElev = oldSo.FindProperty("sunElevationDegrees").floatValue;
                if (oldSo.FindProperty("sunAzimuthDegrees") != null) savedSunAzim = oldSo.FindProperty("sunAzimuthDegrees").floatValue;
                if (oldSo.FindProperty("cloudCoverage") != null) savedCloudCov = oldSo.FindProperty("cloudCoverage").floatValue;
                if (oldSo.FindProperty("cloudSpeed") != null) savedCloudSpeed = oldSo.FindProperty("cloudSpeed").floatValue;
                if (oldSo.FindProperty("dynamicSkyboxMaterial")?.objectReferenceValue is Material dm) dynamicSkyMat = dm;
                if (oldSo.FindProperty("beachSkyboxMaterial")?.objectReferenceValue is Material bm) beachSunsetSkyMat = bm;
                if (oldSo.FindProperty("nightSkyboxMaterial")?.objectReferenceValue is Material nm) beachNightSkyMat = nm;
            }

            // Configure persistent BeachEnvironmentController in QuestCinema.unity
            var newSo = new SerializedObject(persistentController);
            SetBool(newSo, "useAdditiveEnvironmentScenes", true);
            SetString(newSo, "beachSceneName", "BeachEnvironment");
            SetString(newSo, "cinemaLoungeSceneName", "CinemaLounge");
            SetBool(newSo, "startInBeachEnvironment", true);
            SetFloat(newSo, "sunElevationDegrees", savedSunElev);
            SetFloat(newSo, "sunAzimuthDegrees", savedSunAzim);
            SetFloat(newSo, "cloudCoverage", savedCloudCov);
            SetFloat(newSo, "cloudSpeed", savedCloudSpeed);
            SetObj(newSo, "mainCamera", mainCam);
            SetObj(newSo, "dynamicSkyboxMaterial", dynamicSkyMat);
            SetObj(newSo, "beachSkyboxMaterial", beachSunsetSkyMat);
            SetObj(newSo, "nightSkyboxMaterial", beachNightSkyMat);
            SetObj(newSo, "beachRoot", null);
            SetObj(newSo, "darkCinemaFloor", null);
            SetObj(newSo, "sunLight", null);
            newSo.ApplyModifiedPropertiesWithoutUndo();

            // Re-wire CinemaHudController -> persistentController
            var hud = Object.FindFirstObjectByType<CinemaHudController>(FindObjectsInactive.Include);
            if (hud != null)
            {
                var hudSo = new SerializedObject(hud);
                SetObj(hudSo, "beachEnvironment", persistentController);
                hudSo.ApplyModifiedPropertiesWithoutUndo();
            }

            // 2. Create BeachEnvironment.unity and move BeachEnvironment + BeachSun_DirectionalLight there
            if (oldBeachObj != null)
            {
                Scene beachScene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                SceneManager.MoveGameObjectToScene(oldBeachObj, beachScene);
                if (oldBeachSunObj != null)
                    SceneManager.MoveGameObjectToScene(oldBeachSunObj, beachScene);

                oldBeachObj.SetActive(true);
                if (oldBeachRoot != null)
                    oldBeachRoot.SetActive(true);

                // Remove old controller from BeachEnvironment (persistent controller lives in QuestCinema)
                if (oldBeachController != null)
                    Object.DestroyImmediate(oldBeachController);

                var oldAudio = oldBeachObj.GetComponent<EnvironmentAudioController>();
                if (oldAudio != null)
                    Object.DestroyImmediate(oldAudio);

                // Attach BeachSceneBindings and populate all references
                BeachSceneBindings beachBindings = oldBeachObj.GetComponent<BeachSceneBindings>();
                if (beachBindings == null)
                    beachBindings = oldBeachObj.AddComponent<BeachSceneBindings>();

                beachBindings.beachRoot = oldBeachRoot != null ? oldBeachRoot : oldBeachObj;
                beachBindings.sunLight = oldSunLight;
                beachBindings.skyboxReflectionProbe = oldProbe;
                beachBindings.postProcessVolume = oldPostVolume;
                beachBindings.campfireLight = oldCampfireLight;
                beachBindings.lanternLights = oldLanternLights;
                beachBindings.campfireEmberRenderer = oldCampfireEmbers;
                beachBindings.lanternCandleRenderers = oldLanternCandles;
                beachBindings.oceanMaterial = oldOceanMat;
                beachBindings.sandMaterial = oldSandMat;
                beachBindings.mountainMaterial = oldMountainMat;
                beachBindings.foliageMaterials = oldFoliageMats;

                SceneManager.SetActiveScene(beachScene);
                RenderSettings.skybox = dynamicSkyMat;
                RenderSettings.ambientMode = AmbientMode.Skybox;
                RenderSettings.ambientIntensity = 1.12f;
                RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
                RenderSettings.reflectionIntensity = 0.90f;
                RenderSettings.fog = true;
                RenderSettings.fogMode = FogMode.ExponentialSquared;
                RenderSettings.fogColor = new Color(0.56f, 0.68f, 0.80f, 1f);
                RenderSettings.fogDensity = 0.00105f;
                if (oldSunLight != null)
                    RenderSettings.sun = oldSunLight;

                EditorSceneManager.SaveScene(beachScene, BeachScenePath);
                EditorSceneManager.CloseScene(beachScene, true);
                Debug.Log($"[EnvironmentSceneSplitter] Saved {BeachScenePath}");
            }

            // 3. Remove old CinemaFloor from QuestCinema.unity
            if (oldCinemaFloorObj != null)
            {
                Object.DestroyImmediate(oldCinemaFloorObj);
            }

            // Save cleaned QuestCinema.unity (shared core only!)
            SceneManager.SetActiveScene(coreScene);
            RenderSettings.skybox = dynamicSkyMat;
            EditorSceneManager.SaveScene(coreScene, CoreScenePath);
            Debug.Log($"[EnvironmentSceneSplitter] Saved cleaned core scene {CoreScenePath}");

            // 4. Build CinemaLounge.unity (fixed & polished open-air modern pavilion + Dynamic Sky + architectural lighting)
            BuildCinemaLoungeScene(dynamicSkyMat);

            // 5. Update Build Settings so all 3 scenes are included in builds
            UpdateBuildSettings();

            // Re-open QuestCinema.unity with CinemaLounge.unity loaded additively so user can immediately inspect it!
            EditorSceneManager.OpenScene(CoreScenePath, OpenSceneMode.Single);
            Scene loungePreview = EditorSceneManager.OpenScene(LoungeScenePath, OpenSceneMode.Additive);
            SceneManager.SetActiveScene(loungePreview);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[EnvironmentSceneSplitter] 3-scene additive architecture complete!");
        }

        public static void BuildCinemaLoungeScene(Material dynamicSkyMat)
        {
            EnsureFolderExists("Assets/Environment", "CinemaLounge");
            EnsureFolderExists("Assets/Environment/CinemaLounge", "Materials");

            Material floorMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Beach/Materials/New Material.mat");
            Material ceilingMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Beach/Materials/DeckPlanks Variant.mat");
            Material sideWallMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Beach/Materials/wall cladding.mat");
            Material backWallMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Beach/Materials/Terrasso.mat");

            Material darkTrimMat = CreateOrLoadTrimMaterial($"{LoungeMatFolder}/LoungeDarkTrim.mat",
                new Color(0.10f, 0.11f, 0.13f, 1f), metallic: 0.45f, smoothness: 0.55f);
            Material warmStripMat = CreateOrLoadEmissiveMaterial($"{LoungeMatFolder}/LoungeCoveStrip.mat",
                new Color(1.0f, 0.84f, 0.60f, 1f), new Color(1.0f, 0.78f, 0.48f, 1f) * 1.6f);
            Material glassMat = CreateOrLoadGlassMaterial($"{LoungeMatFolder}/LoungeGlassRailing.mat");
            Material brassGoldMat = CreateOrLoadTrimMaterial($"{LoungeMatFolder}/LoungeBrushedGold.mat",
                new Color(0.84f, 0.69f, 0.40f, 1f), metallic: 0.88f, smoothness: 0.72f);
            Material rugMat = CreateOrLoadTrimMaterial($"{LoungeMatFolder}/LoungeAreaRug.mat",
                new Color(0.18f, 0.18f, 0.20f, 1f), metallic: 0.0f, smoothness: 0.08f);
            Material walnutMat = CreateOrLoadTrimMaterial($"{LoungeMatFolder}/LoungeWalnutWood.mat",
                new Color(0.28f, 0.18f, 0.12f, 1f), metallic: 0.04f, smoothness: 0.42f);
            Material ceramicMat = CreateOrLoadTrimMaterial($"{LoungeMatFolder}/LoungeMatteCeramic.mat",
                new Color(0.88f, 0.85f, 0.80f, 1f), metallic: 0.02f, smoothness: 0.35f);
            Material artCanvasMat = CreateOrLoadTrimMaterial($"{LoungeMatFolder}/LoungeGalleryArt.mat",
                new Color(0.24f, 0.26f, 0.30f, 1f), metallic: 0.05f, smoothness: 0.20f);
            Material planterStoneMat = CreateOrLoadTrimMaterial($"{LoungeMatFolder}/LoungePlanterStone.mat",
                new Color(0.22f, 0.23f, 0.25f, 1f), metallic: 0.05f, smoothness: 0.22f);
            Material soilMat = CreateOrLoadTrimMaterial($"{LoungeMatFolder}/LoungePlanterSoil.mat",
                new Color(0.14f, 0.11f, 0.09f, 1f), metallic: 0.0f, smoothness: 0.05f);
            Material coffeeTableMat = CreateOrLoadCoffeeTablePbrMaterial($"{LoungeMatFolder}/CoffeeTableNimbusGold.mat");

            Scene loungeScene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            SceneManager.SetActiveScene(loungeScene);

            GameObject root = new GameObject("CinemaLounge_Root");
            root.transform.position = Vector3.zero;
            root.transform.rotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;

            var bindings = root.AddComponent<CinemaLoungeSceneBindings>();
            bindings.loungeRoot = root;

            GameObject archGroup = new GameObject("Architecture");
            archGroup.transform.SetParent(root.transform, false);

            // Key spatial constants aligned with shared QuestCinema core:
            // Lounge Chair at (0.08, 0.93, -10.58), XR Origin at (0.07, 1.06, -10.65), CurvedCinemaScreen at (0, 1.82, -7.50)
            const float floorTopY = 0.91f;
            const float ceilingBottomY = 6.20f;
            const float wallHeight = ceilingBottomY - floorTopY; // 5.29m
            const float innerHalfWidth = 11.5f; // 23m clear interior width
            const float wallThickness = 0.90f; // Thick walls + TwoSided shadows eliminate directional light bleed!
            const float zBack = -16.0f;
            const float zFront = -2.0f;
            const float depth = zFront - zBack; // 14.0m
            const float zCenter = (zBack + zFront) * 0.5f; // -9.0f

            // Stylish extended cantilevered roof overhang (extends 3.8m past the glass railing to z = +1.8,
            // and 3.4m past the back wall to z = -19.4 so ZERO sunlight can leak over the recessed screen cutout or side walls!)
            const float roofBackZ = zBack - 3.40f;   // -19.40
            const float roofFrontZ = zFront + 3.80f; // +1.80
            const float roofDepth = roofFrontZ - roofBackZ; // 21.20m
            const float roofCenterZ = (roofBackZ + roofFrontZ) * 0.5f;
            const float roofWidth = innerHalfWidth * 2f + wallThickness * 2f + 2.20f; // 27.0m

            // 1. Floor Slab (solid 0.50m thick, TwoSided shadows, top flush at y = 0.91)
            CreateBox("FloorSlab", archGroup.transform,
                new Vector3(0f, floorTopY - 0.25f, zCenter - 0.80f),
                Vector3.zero,
                new Vector3(innerHalfWidth * 2f + wallThickness * 2f + 0.80f, 0.50f, depth + 2.00f),
                floorMat, shadowMode: ShadowCastingMode.TwoSided);

            // Front floor edge dark fascia trim
            CreateBox("FloorFrontFascia", archGroup.transform,
                new Vector3(0f, floorTopY - 0.25f, zFront + 0.22f),
                Vector3.zero,
                new Vector3(innerHalfWidth * 2f + wallThickness * 2f + 0.88f, 0.52f, 0.10f),
                darkTrimMat);

            // 2. Stylish Extended Wood Plank Ceiling Canopy (bottom flush at y = 6.20, 0.64m thick, cantilevered 3.8m forward!)
            CreateBox("WoodCeiling", archGroup.transform,
                new Vector3(0f, ceilingBottomY + 0.32f, roofCenterZ),
                Vector3.zero,
                new Vector3(roofWidth, 0.64f, roofDepth),
                ceilingMat, shadowMode: ShadowCastingMode.TwoSided);

            // Stepped sleek dark architectural fascia wrapping the cantilevered roof perimeter
            CreateBox("CeilingFrontFascia", archGroup.transform,
                new Vector3(0f, ceilingBottomY + 0.30f, roofFrontZ + 0.06f),
                Vector3.zero,
                new Vector3(roofWidth + 0.16f, 0.68f, 0.14f),
                darkTrimMat, shadowMode: ShadowCastingMode.TwoSided);
            CreateBox("CeilingSideFascia_Left", archGroup.transform,
                new Vector3(-roofWidth * 0.5f - 0.05f, ceilingBottomY + 0.30f, roofCenterZ),
                Vector3.zero,
                new Vector3(0.12f, 0.68f, roofDepth + 0.12f),
                darkTrimMat, shadowMode: ShadowCastingMode.TwoSided);
            CreateBox("CeilingSideFascia_Right", archGroup.transform,
                new Vector3(roofWidth * 0.5f + 0.05f, ceilingBottomY + 0.30f, roofCenterZ),
                Vector3.zero,
                new Vector3(0.12f, 0.68f, roofDepth + 0.12f),
                darkTrimMat, shadowMode: ShadowCastingMode.TwoSided);

            // Stylish cantilevered dark steel soffit beams framing the extended roof overhang
            CreateBox("RoofBeam_Left", archGroup.transform,
                new Vector3(-innerHalfWidth - 0.10f, ceilingBottomY - 0.10f, zFront + 1.85f),
                Vector3.zero,
                new Vector3(0.32f, 0.22f, 3.85f),
                darkTrimMat);
            CreateBox("RoofBeam_Right", archGroup.transform,
                new Vector3(innerHalfWidth + 0.10f, ceilingBottomY - 0.10f, zFront + 1.85f),
                Vector3.zero,
                new Vector3(0.32f, 0.22f, 3.85f),
                darkTrimMat);
            CreateBox("RoofBeam_FrontEdge", archGroup.transform,
                new Vector3(0f, ceilingBottomY - 0.08f, roofFrontZ - 0.22f),
                Vector3.zero,
                new Vector3(innerHalfWidth * 2f + 0.52f, 0.18f, 0.26f),
                darkTrimMat);

            // 3. Thick Light-Sealed Left & Right Concrete Walls (overlap 0.30m into floor, 0.35m into ceiling, 0.85m past back wall!)
            float sealedWallBottom = floorTopY - 0.30f;
            float sealedWallTop = ceilingBottomY + 0.35f;
            float sealedWallHeight = sealedWallTop - sealedWallBottom;
            float sealedWallCenterY = (sealedWallBottom + sealedWallTop) * 0.5f;
            float sealedWallDepth = depth + 0.85f;
            float sealedWallCenterZ = zCenter - 0.425f;
            float wallX = innerHalfWidth + wallThickness * 0.5f;

            CreateBox("LeftWall", archGroup.transform,
                new Vector3(-wallX, sealedWallCenterY, sealedWallCenterZ),
                Vector3.zero,
                new Vector3(wallThickness, sealedWallHeight, sealedWallDepth),
                sideWallMat, shadowMode: ShadowCastingMode.TwoSided);

            CreateBox("RightWall", archGroup.transform,
                new Vector3(wallX, sealedWallCenterY, sealedWallCenterZ),
                Vector3.zero,
                new Vector3(wallThickness, sealedWallHeight, sealedWallDepth),
                sideWallMat, shadowMode: ShadowCastingMode.TwoSided);

            // 4. Slanted Terrazzo Back Wall with Smooth Mid-Size Rounded Cutout (single seamless solid mesh, 0.58m corner radius)
            float wallCenterY = floorTopY + wallHeight * 0.5f;
            float slantDeg = 12f;
            float slantRad = slantDeg * Mathf.Deg2Rad;
            float cosSlant = Mathf.Cos(slantRad);
            float tanSlant = Mathf.Tan(slantRad);
            float slantedCenterZ = zBack + tanSlant * (wallHeight * 0.5f) - 0.30f;

            // Cutout inner dimensions: 12.5m wide (generous extra side space) x 4.40m tall (full cinema screen fit),
            // strictly vertical/perpendicular (0 deg tilt) extending straight back to z = -17.65m!
            const float cutoutHalfW = 6.25f;      // 12.5m clear inner width
            const float cutoutBottomY = 1.25f;    // Low architectural sill
            const float cutoutTopY = 5.65f;       // Full height with clean top header
            const float cutoutCornerRadius = 0.58f; // Aesthetic mid-size rounded bend on all 4 Terrazzo corners
            const float cutoutRearInnerZ = -17.65f;
            const float outerHalfSpan = innerHalfWidth + wallThickness * 0.8f; // 12.22m (embeds cleanly into side walls)

            // 4a. Seamless Slanted Terrazzo Wall Mesh with smooth rounded cutout & curved inner jamb
            float fullSlantedH = (wallHeight + 0.90f) / cosSlant;
            float cutoutCenterY = (cutoutBottomY + cutoutTopY) * 0.5f;
            float cutoutHeight = cutoutTopY - cutoutBottomY;
            float cutoutSlantedH = cutoutHeight / cosSlant;
            float cutoutOffsetLocalY = (cutoutCenterY - wallCenterY) / cosSlant;

            EnsureFolderExists("Assets/Environment/CinemaLounge", "Models");
            Mesh roundedWallMesh = CreateOrSaveRoundedCutoutWallMesh(
                "Assets/Environment/CinemaLounge/Models/TerrazzoRoundedCutoutWall.asset",
                outerHalfWidth: outerHalfSpan,
                outerHalfHeight: fullSlantedH * 0.5f,
                holeHalfWidth: cutoutHalfW,
                holeHalfHeight: cutoutSlantedH * 0.5f,
                holeCenterY: cutoutOffsetLocalY,
                cornerRadius: cutoutCornerRadius,
                thickness: 0.90f,
                cornerSegments: 16);

            GameObject slantedWallGo = new GameObject("BackWall_Slanted_Terrazzo");
            slantedWallGo.transform.SetParent(archGroup.transform, false);
            slantedWallGo.transform.position = new Vector3(0f, wallCenterY, slantedCenterZ);
            slantedWallGo.transform.eulerAngles = new Vector3(-slantDeg, 0f, 0f);
            slantedWallGo.AddComponent<MeshFilter>().sharedMesh = roundedWallMesh;
            var slantedMr = slantedWallGo.AddComponent<MeshRenderer>();
            if (backWallMat != null) slantedMr.sharedMaterial = backWallMat;
            slantedMr.shadowCastingMode = ShadowCastingMode.TwoSided;
            slantedMr.receiveShadows = true;

            // Invisible BoxColliders on the 4 outer solid regions around the cutout (keeps ScreenCollisionResolver fast & convex-safe)
            float flankWidth = outerHalfSpan - cutoutHalfW;
            float flankCenterX = cutoutHalfW + flankWidth * 0.5f;
            AddInvisibleBoxCollider("BackWall_Col_Left", slantedWallGo.transform,
                new Vector3(-flankCenterX, 0f, 0f), new Vector3(flankWidth, fullSlantedH, 0.90f));
            AddInvisibleBoxCollider("BackWall_Col_Right", slantedWallGo.transform,
                new Vector3(flankCenterX, 0f, 0f), new Vector3(flankWidth, fullSlantedH, 0.90f));
            float botColH = (fullSlantedH * 0.5f) + (cutoutOffsetLocalY - cutoutSlantedH * 0.5f);
            AddInvisibleBoxCollider("BackWall_Col_Bottom", slantedWallGo.transform,
                new Vector3(0f, -fullSlantedH * 0.5f + botColH * 0.5f, 0f), new Vector3(cutoutHalfW * 2f, botColH, 0.90f));
            float topColH = (fullSlantedH * 0.5f) - (cutoutOffsetLocalY + cutoutSlantedH * 0.5f);
            AddInvisibleBoxCollider("BackWall_Col_Top", slantedWallGo.transform,
                new Vector3(0f, fullSlantedH * 0.5f - topColH * 0.5f, 0f), new Vector3(cutoutHalfW * 2f, topColH, 0.90f));

            // 4b. Strictly Perpendicular (90 deg vertical) Recessed Screen Cutout Bay behind the rounded Terrazzo opening
            GameObject cutoutGroup = new GameObject("ScreenCutout_Bay");
            cutoutGroup.transform.SetParent(archGroup.transform, false);

            Material cutoutInteriorMat = CreateOrLoadTrimMaterial($"{LoungeMatFolder}/LoungeCutoutAcoustic.mat",
                new Color(0.085f, 0.092f, 0.105f, 1f), metallic: 0.08f, smoothness: 0.18f);

            const float bayWallT = 0.60f;
            // Offset bay inner faces by 0.04m outside the Terrazzo jamb & butt all bay slabs cleanly at z = cutoutRearInnerZ
            // so ZERO coplanar faces exist anywhere (eliminates all Z-fighting / shimmering in Editor & VR!).
            const float antiZFight = 0.04f;
            float bayInnerHalfW = cutoutHalfW + antiZFight; // 6.29m (4cm outside Terrazzo jamb -> crisp shadow-gap reveal)
            float bayInnerBotY = cutoutBottomY - antiZFight; // 1.21m
            float bayInnerTopY = cutoutTopY + antiZFight;    // 5.69m
            float bayInnerH = bayInnerTopY - bayInnerBotY;
            float bayFrontHiddenZ = slantedCenterZ - (cutoutTopY - wallCenterY) * tanSlant - 0.16f;
            float baySideDepthZ = bayFrontHiddenZ - cutoutRearInnerZ;
            float baySideCenterZ = (bayFrontHiddenZ + cutoutRearInnerZ) * 0.5f;

            // Perpendicular Back Wall (0 deg vertical, spans full outer bay width/height behind z = cutoutRearInnerZ)
            CreateBox("Cutout_BackWall", cutoutGroup.transform,
                new Vector3(0f, cutoutCenterY, cutoutRearInnerZ - bayWallT * 0.5f),
                Vector3.zero,
                new Vector3(bayInnerHalfW * 2f + bayWallT * 2f + 0.08f, bayInnerH + bayWallT * 2f + 0.08f, bayWallT),
                cutoutInteriorMat, shadowMode: ShadowCastingMode.TwoSided);

            // Perpendicular Left & Right Side Return Walls (butt cleanly against BackWall, Sill, and Soffit — zero overlap!)
            CreateBox("Cutout_SideWall_Left", cutoutGroup.transform,
                new Vector3(-bayInnerHalfW - bayWallT * 0.5f, cutoutCenterY, baySideCenterZ),
                Vector3.zero,
                new Vector3(bayWallT, bayInnerH, baySideDepthZ),
                cutoutInteriorMat, shadowMode: ShadowCastingMode.TwoSided);

            CreateBox("Cutout_SideWall_Right", cutoutGroup.transform,
                new Vector3(bayInnerHalfW + bayWallT * 0.5f, cutoutCenterY, baySideCenterZ),
                Vector3.zero,
                new Vector3(bayWallT, bayInnerH, baySideDepthZ),
                cutoutInteriorMat, shadowMode: ShadowCastingMode.TwoSided);

            // Perpendicular Horizontal Bottom Sill (flush at y = 1.21, stops cleanly at z = cutoutRearInnerZ)
            float sillThickness = bayInnerBotY - floorTopY + 0.06f;
            float sillFrontZ = slantedCenterZ - (cutoutBottomY - wallCenterY) * tanSlant - 0.14f;
            float sillDepthZ = sillFrontZ - cutoutRearInnerZ;
            float sillCenterZ = (sillFrontZ + cutoutRearInnerZ) * 0.5f;
            CreateBox("Cutout_BottomSill", cutoutGroup.transform,
                new Vector3(0f, bayInnerBotY - sillThickness * 0.5f, sillCenterZ),
                Vector3.zero,
                new Vector3(bayInnerHalfW * 2f + bayWallT * 2f, sillThickness, sillDepthZ),
                darkTrimMat, shadowMode: ShadowCastingMode.TwoSided);

            // Perpendicular Horizontal Top Soffit (flush at y = 5.69, stops cleanly at z = cutoutRearInnerZ)
            float soffitThickness = (ceilingBottomY + 0.30f) - bayInnerTopY;
            CreateBox("Cutout_TopSoffit", cutoutGroup.transform,
                new Vector3(0f, bayInnerTopY + soffitThickness * 0.5f, baySideCenterZ),
                Vector3.zero,
                new Vector3(bayInnerHalfW * 2f + bayWallT * 2f, soffitThickness, baySideDepthZ),
                cutoutInteriorMat, shadowMode: ShadowCastingMode.TwoSided);

            // Solid outer Corner Seal Piers offset cleanly outside LeftWall/RightWall (zero coplanar faces!)
            CreateBox("CornerSeal_BackLeft", archGroup.transform,
                new Vector3(-innerHalfWidth - wallThickness - 0.35f, sealedWallCenterY, zBack - 0.30f),
                Vector3.zero,
                new Vector3(0.90f, sealedWallHeight - 0.08f, 2.20f),
                sideWallMat, shadowMode: ShadowCastingMode.TwoSided);
            CreateBox("CornerSeal_BackRight", archGroup.transform,
                new Vector3(innerHalfWidth + wallThickness + 0.35f, sealedWallCenterY, zBack - 0.30f),
                Vector3.zero,
                new Vector3(0.90f, sealedWallHeight - 0.08f, 2.20f),
                sideWallMat, shadowMode: ShadowCastingMode.TwoSided);

            // 5. Baseboard & Front Architectural Columns
            CreateBox("Baseboard_Left", archGroup.transform,
                new Vector3(-innerHalfWidth + 0.04f, floorTopY + 0.08f, zCenter),
                Vector3.zero,
                new Vector3(0.08f, 0.16f, depth),
                darkTrimMat);
            CreateBox("Baseboard_Right", archGroup.transform,
                new Vector3(innerHalfWidth - 0.04f, floorTopY + 0.08f, zCenter),
                Vector3.zero,
                new Vector3(0.08f, 0.16f, depth),
                darkTrimMat);

            CreateBox("FrontColumn_Left", archGroup.transform,
                new Vector3(-innerHalfWidth - 0.10f, wallCenterY, zFront + 0.15f),
                Vector3.zero,
                new Vector3(0.32f, wallHeight + 0.06f, 0.36f),
                darkTrimMat, shadowMode: ShadowCastingMode.TwoSided);
            CreateBox("FrontColumn_Right", archGroup.transform,
                new Vector3(innerHalfWidth + 0.10f, wallCenterY, zFront + 0.15f),
                Vector3.zero,
                new Vector3(0.32f, wallHeight + 0.06f, 0.36f),
                darkTrimMat, shadowMode: ShadowCastingMode.TwoSided);

            // 6. Auto-Hiding Panoramic Glass Balustrade along open front edge (z = -2.12, no colliders so screen can glide outside!)
            GameObject railingGroup = new GameObject("FrontGlassRailing");
            railingGroup.transform.SetParent(archGroup.transform, false);
            bindings.frontRailingRoot = railingGroup;

            float railHeight = 1.02f;
            float railZ = zFront - 0.12f;
            CreateBox("GlassPanel", railingGroup.transform,
                new Vector3(0f, floorTopY + railHeight * 0.5f, railZ),
                Vector3.zero,
                new Vector3(innerHalfWidth * 2f - 0.20f, railHeight - 0.08f, 0.03f),
                glassMat, shadowMode: ShadowCastingMode.Off, includeCollider: false);
            CreateBox("TopHandrail", railingGroup.transform,
                new Vector3(0f, floorTopY + railHeight, railZ),
                Vector3.zero,
                new Vector3(innerHalfWidth * 2f, 0.055f, 0.08f),
                darkTrimMat, includeCollider: false);
            CreateBox("BottomChannel", railingGroup.transform,
                new Vector3(0f, floorTopY + 0.04f, railZ),
                Vector3.zero,
                new Vector3(innerHalfWidth * 2f, 0.08f, 0.09f),
                darkTrimMat, includeCollider: false);

            float[] postXs = { -11.3f, -7.5f, -3.8f, 3.8f, 7.5f, 11.3f };
            foreach (float px in postXs)
            {
                CreateBox($"RailingPost_{px:+0.0;-0.0}", railingGroup.transform,
                    new Vector3(px, floorTopY + railHeight * 0.5f, railZ),
                    Vector3.zero,
                    new Vector3(0.055f, railHeight, 0.065f),
                    darkTrimMat, includeCollider: false);
            }

            // 7. Recessed Architectural Ceiling Light Strips & Soffit Overhang LED
            GameObject lightingGroup = new GameObject("Lighting");
            lightingGroup.transform.SetParent(root.transform, false);

            var emissiveRenderers = new List<Renderer>();
            emissiveRenderers.Add(CreateBox("CoveStrip_Left", lightingGroup.transform,
                new Vector3(-innerHalfWidth + 0.12f, ceilingBottomY - 0.05f, zCenter),
                Vector3.zero,
                new Vector3(0.10f, 0.05f, depth - 1.2f),
                warmStripMat, shadowMode: ShadowCastingMode.Off, includeCollider: false));
            emissiveRenderers.Add(CreateBox("CoveStrip_Right", lightingGroup.transform,
                new Vector3(innerHalfWidth - 0.12f, ceilingBottomY - 0.05f, zCenter),
                Vector3.zero,
                new Vector3(0.10f, 0.05f, depth - 1.2f),
                warmStripMat, shadowMode: ShadowCastingMode.Off, includeCollider: false));
            emissiveRenderers.Add(CreateBox("CeilingLightChannel_Rear", lightingGroup.transform,
                new Vector3(0f, ceilingBottomY - 0.03f, -12.6f),
                Vector3.zero,
                new Vector3(16.0f, 0.04f, 0.12f),
                warmStripMat, shadowMode: ShadowCastingMode.Off, includeCollider: false));
            emissiveRenderers.Add(CreateBox("CeilingLightChannel_FrontOverhang", lightingGroup.transform,
                new Vector3(0f, ceilingBottomY - 0.03f, roofFrontZ - 0.55f),
                Vector3.zero,
                new Vector3(20.0f, 0.04f, 0.10f),
                warmStripMat, shadowMode: ShadowCastingMode.Off, includeCollider: false));
            // Subtle warm recessed cove strips tucked inside the rear edges of the ScreenCutout_Bay
            emissiveRenderers.Add(CreateBox("CutoutCove_Top", lightingGroup.transform,
                new Vector3(0f, cutoutTopY - 0.04f, cutoutRearInnerZ + 0.14f),
                Vector3.zero,
                new Vector3(cutoutHalfW * 2f - 0.40f, 0.04f, 0.08f),
                warmStripMat, shadowMode: ShadowCastingMode.Off, includeCollider: false));
            emissiveRenderers.Add(CreateBox("CutoutCove_Bottom", lightingGroup.transform,
                new Vector3(0f, cutoutBottomY + 0.03f, cutoutRearInnerZ + 0.14f),
                Vector3.zero,
                new Vector3(cutoutHalfW * 2f - 0.40f, 0.04f, 0.08f),
                warmStripMat, shadowMode: ShadowCastingMode.Off, includeCollider: false));

            // 8. Dedicated Cinema Lounge Directional Sun/Moon Light (tightened shadow bias to prevent light bleed)
            GameObject sunObj = new GameObject("LoungeSun_DirectionalLight");
            sunObj.transform.SetParent(lightingGroup.transform, false);
            sunObj.transform.position = new Vector3(0f, 9f, -6f);
            sunObj.transform.rotation = Quaternion.Euler(28f, 160f, 0f);
            Light sunLight = sunObj.AddComponent<Light>();
            sunLight.type = LightType.Directional;
            sunLight.color = new Color(0.96f, 0.97f, 1.00f, 1f);
            sunLight.intensity = 1.45f;
            sunLight.shadows = LightShadows.Soft;
            sunLight.shadowStrength = 0.86f;
            sunLight.shadowBias = 0.015f;
            sunLight.shadowNormalBias = 0.08f;
            sunLight.shadowNearPlane = 0.1f;
            bindings.sunLight = sunLight;

            // 9. Warm Architectural Accent Point Lights (soft warm fill, zero shadow cost on Quest)
            var archLights = new List<Light>
            {
                CreateAccentLight("CoveLight_RearLeft", lightingGroup.transform, new Vector3(-6.5f, 5.55f, -12.4f), 2.8f, 13f),
                CreateAccentLight("CoveLight_RearRight", lightingGroup.transform, new Vector3(6.5f, 5.55f, -12.4f), 2.8f, 13f),
                CreateAccentLight("WallWash_Left", lightingGroup.transform, new Vector3(-9.8f, 4.2f, -7.8f), 2.2f, 11f),
                CreateAccentLight("WallWash_Right", lightingGroup.transform, new Vector3(9.8f, 4.2f, -7.8f), 2.2f, 11f)
            };
            bindings.architecturalLights = archLights.ToArray();

            // 10. Dedicated Reflection Probe for Cinema Lounge interior + Dynamic Sky
            GameObject probeObj = new GameObject("Lounge_ReflectionProbe");
            probeObj.transform.SetParent(lightingGroup.transform, false);
            probeObj.transform.position = new Vector3(0f, 3.2f, zCenter);
            ReflectionProbe probe = probeObj.AddComponent<ReflectionProbe>();
            probe.mode = ReflectionProbeMode.Realtime;
            probe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
            probe.size = new Vector3(28f, 12f, 24f);
            probe.resolution = 128;
            probe.intensity = 0.90f;
            bindings.reflectionProbe = probe;

            // 11. Stylish Modern Lounge Decor (Area Rug, Imported Coffee Table + Styling, Floor Lamps, Wood Slats, Credenzas, Planters, Wall Art)
            BuildCinemaLoungeDecor(
                root.transform,
                floorTopY,
                innerHalfWidth,
                emissiveRenderers,
                darkTrimMat,
                brassGoldMat,
                rugMat,
                walnutMat,
                ceramicMat,
                artCanvasMat,
                planterStoneMat,
                soilMat,
                warmStripMat,
                coffeeTableMat);

            bindings.accentEmissiveRenderers = emissiveRenderers.ToArray();

            // Configure CinemaLounge.unity RenderSettings with Dynamic Sky
            RenderSettings.skybox = dynamicSkyMat;
            RenderSettings.ambientMode = AmbientMode.Skybox;
            RenderSettings.ambientIntensity = 0.78f;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.reflectionIntensity = 0.85f;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = new Color(0.62f, 0.72f, 0.84f, 1f);
            RenderSettings.fogDensity = 0.00055f;
            RenderSettings.sun = sunLight;

            EditorSceneManager.SaveScene(loungeScene, LoungeScenePath);
            EditorSceneManager.CloseScene(loungeScene, true);
            Debug.Log($"[EnvironmentSceneSplitter] Built & saved {LoungeScenePath}");
        }

        private static void BuildCinemaLoungeDecor(
            Transform root,
            float floorTopY,
            float innerHalfWidth,
            List<Renderer> emissiveRenderers,
            Material darkTrimMat,
            Material brassGoldMat,
            Material rugMat,
            Material walnutMat,
            Material ceramicMat,
            Material artCanvasMat,
            Material planterStoneMat,
            Material soilMat,
            Material warmStripMat,
            Material coffeeTableMat)
        {
            GameObject decorGroup = new GameObject("Decor");
            decorGroup.transform.SetParent(root, false);

            // 1. Plush Modern Charcoal Area Rug centered under Lounge Chair & Coffee Table
            CreateBox("LoungeAreaRug", decorGroup.transform,
                new Vector3(0.08f, floorTopY + 0.008f, -9.80f),
                Vector3.zero,
                new Vector3(5.60f, 0.016f, 4.40f),
                rugMat, shadowMode: ShadowCastingMode.Off, includeCollider: false);

            // 2. Imported CoffeeTableNimbusGoldReplica001 in front of the Lounge Chair
            float tableTopY = floorTopY + 0.42f;
            Vector3 tableCenter = new Vector3(0.08f, floorTopY + 0.016f, -8.55f);
            GameObject coffeeTablePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/Environment/CinemaLounge/Models/CoffeeTableNimbusGoldReplica001/CoffeeTableNimbusGoldReplica001.fbx");

            if (coffeeTablePrefab != null)
            {
                GameObject tableInst = (GameObject)PrefabUtility.InstantiatePrefab(coffeeTablePrefab);
                tableInst.name = "CoffeeTable_NimbusGold";
                tableInst.transform.SetParent(decorGroup.transform, false);
                tableInst.transform.position = Vector3.zero;
                tableInst.transform.rotation = Quaternion.Euler(-90f, 0f, 0f);
                tableInst.transform.localScale = Vector3.one;

                // Apply 4K PBR material and normalize scale to ~1.12m diameter sitting flush on the rug
                var rends = tableInst.GetComponentsInChildren<MeshRenderer>(true);
                Bounds combined = new Bounds(Vector3.zero, Vector3.zero);
                bool hasBounds = false;
                foreach (var r in rends)
                {
                    if (coffeeTableMat != null) r.sharedMaterial = coffeeTableMat;
                    r.shadowCastingMode = ShadowCastingMode.On;
                    r.receiveShadows = true;
                    if (!hasBounds) { combined = r.bounds; hasBounds = true; }
                    else combined.Encapsulate(r.bounds);
                }

                if (hasBounds && combined.size.x > 0.001f)
                {
                    float maxHoriz = Mathf.Max(combined.size.x, combined.size.z);
                    float targetDiam = 1.12f;
                    float scaleFactor = targetDiam / maxHoriz;
                    tableInst.transform.localScale = Vector3.one * scaleFactor;

                    // Recompute bounds after scaling so bottom sits flush on rug!
                    Bounds scaledBounds = new Bounds(Vector3.zero, Vector3.zero);
                    bool initScaled = false;
                    foreach (var r in rends)
                    {
                        if (!initScaled) { scaledBounds = r.bounds; initScaled = true; }
                        else scaledBounds.Encapsulate(r.bounds);
                    }
                    Vector3 offset = new Vector3(
                        tableCenter.x - scaledBounds.center.x,
                        tableCenter.y - scaledBounds.min.y,
                        tableCenter.z - scaledBounds.center.z);
                    tableInst.transform.position += offset;
                    tableTopY = tableCenter.y + scaledBounds.size.y;
                }
                else
                {
                    tableInst.transform.position = tableCenter;
                }
            }
            else
            {
                // Clean fallback modern round gold & stone coffee table
                CreateCylinder("CoffeeTable_Top", decorGroup.transform,
                    new Vector3(tableCenter.x, floorTopY + 0.40f, tableCenter.z),
                    new Vector3(1.10f, 0.03f, 1.10f), ceramicMat, includeCollider: false);
                CreateCylinder("CoffeeTable_Base", decorGroup.transform,
                    new Vector3(tableCenter.x, floorTopY + 0.20f, tableCenter.z),
                    new Vector3(0.45f, 0.20f, 0.45f), brassGoldMat, includeCollider: false);
                tableTopY = floorTopY + 0.43f;
            }

            // Tabletop Minimalist Styling (Art Book + Sculptural Ceramic Vase + Warm Votive Candle)
            GameObject tabletopGroup = new GameObject("CoffeeTable_Styling");
            tabletopGroup.transform.SetParent(decorGroup.transform, false);
            CreateBox("ArtBook_Bottom", tabletopGroup.transform,
                new Vector3(tableCenter.x - 0.20f, tableTopY + 0.018f, tableCenter.z + 0.04f),
                new Vector3(0f, 14f, 0f),
                new Vector3(0.28f, 0.034f, 0.22f),
                darkTrimMat, includeCollider: false);
            CreateBox("ArtBook_Top", tabletopGroup.transform,
                new Vector3(tableCenter.x - 0.19f, tableTopY + 0.048f, tableCenter.z + 0.03f),
                new Vector3(0f, 8f, 0f),
                new Vector3(0.24f, 0.026f, 0.19f),
                ceramicMat, includeCollider: false);
            CreateCylinder("CeramicVase", tabletopGroup.transform,
                new Vector3(tableCenter.x + 0.16f, tableTopY + 0.10f, tableCenter.z - 0.06f),
                new Vector3(0.14f, 0.10f, 0.14f),
                ceramicMat, includeCollider: false);
            CreateCylinder("VotiveHolder", tabletopGroup.transform,
                new Vector3(tableCenter.x + 0.06f, tableTopY + 0.045f, tableCenter.z + 0.14f),
                new Vector3(0.08f, 0.045f, 0.08f),
                brassGoldMat, includeCollider: false);
            emissiveRenderers.Add(CreateCylinder("VotiveGlow", tabletopGroup.transform,
                new Vector3(tableCenter.x + 0.06f, tableTopY + 0.095f, tableCenter.z + 0.14f),
                new Vector3(0.045f, 0.025f, 0.045f),
                warmStripMat, shadowMode: ShadowCastingMode.Off, includeCollider: false));

            // 3. Two Modern Brushed-Gold Floor Lamps flanking the grand Screen Cutout Bay
            BuildFloorLamp("FloorLamp_Left", decorGroup.transform, new Vector3(-7.25f, floorTopY, -13.60f),
                darkTrimMat, brassGoldMat, warmStripMat, emissiveRenderers);
            BuildFloorLamp("FloorLamp_Right", decorGroup.transform, new Vector3(7.25f, floorTopY, -13.60f),
                darkTrimMat, brassGoldMat, warmStripMat, emissiveRenderers);

            // 4. Architectural Vertical Walnut Wood Slat Accent Features on Left & Right Concrete Walls
            BuildWoodSlatPanel("WoodSlatFeature_Left", decorGroup.transform, -innerHalfWidth + 0.05f, floorTopY, -11.6f, 1f, walnutMat, darkTrimMat);
            BuildWoodSlatPanel("WoodSlatFeature_Right", decorGroup.transform, innerHalfWidth - 0.05f, floorTopY, -11.6f, -1f, walnutMat, darkTrimMat);

            // 5. Grand AI-Generated Framed Gallery Art on Left & Right Concrete Walls (16:9 widescreen museum canvases)
            Material leftArtMat = CreateOrLoadGalleryArtMaterial(
                $"{LoungeMatFolder}/LoungeGalleryArt_Left.mat",
                "Assets/Environment/CinemaLounge/Textures/LoungeArt_Left_MountainTwilight.jpg");
            Material rightArtMat = CreateOrLoadGalleryArtMaterial(
                $"{LoungeMatFolder}/LoungeGalleryArt_Right.mat",
                "Assets/Environment/CinemaLounge/Textures/LoungeArt_Right_CoastalSeascape.jpg");

            BuildWallArt("WallArt_Left", decorGroup.transform, -innerHalfWidth + 0.05f, floorTopY + 2.55f, -6.5f, 1f, darkTrimMat, leftArtMat ?? artCanvasMat);
            BuildWallArt("WallArt_Right", decorGroup.transform, innerHalfWidth - 0.05f, floorTopY + 2.55f, -6.5f, -1f, darkTrimMat, rightArtMat ?? artCanvasMat);

            // 6. Low-Profile Modern Side Credenzas along Left & Right Walls with warm under-glow
            BuildSideCredenza("SideCredenza_Left", decorGroup.transform, -innerHalfWidth + 0.36f, floorTopY, -6.5f,
                walnutMat, darkTrimMat, brassGoldMat, ceramicMat, warmStripMat, emissiveRenderers);
            BuildSideCredenza("SideCredenza_Right", decorGroup.transform, innerHalfWidth - 0.36f, floorTopY, -6.5f,
                walnutMat, darkTrimMat, brassGoldMat, ceramicMat, warmStripMat, emissiveRenderers);

            // 7. Four Architectural Indoor Planters with Lush Potted Monstera Plants (individual meshes from trees.fbx + stem & leaf PBR materials)
            Material monsteraStemMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Beach/Materials/MI_MZRa_Monstera_B07b.001.mat");
            Material monsteraLeafMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Beach/Materials/MI_MZRa_Monstera_B07a1.001.mat");
            Material[] monsteraMats = new[] { monsteraStemMat, monsteraLeafMat };
            Mesh[] monsteraMeshes = LoadSubMeshesByPrefix("Assets/Environment/Beach/Models/trees.fbx", "Monstera");

            BuildIndoorPlanter("Planter_FrontLeft", decorGroup.transform, new Vector3(-innerHalfWidth + 0.85f, floorTopY, -3.15f),
                planterStoneMat, soilMat, darkTrimMat, monsteraMeshes.Length > 0 ? monsteraMeshes[0] : null, monsteraMats, 1.25f, 15f);
            BuildIndoorPlanter("Planter_FrontRight", decorGroup.transform, new Vector3(innerHalfWidth - 0.85f, floorTopY, -3.15f),
                planterStoneMat, soilMat, darkTrimMat, monsteraMeshes.Length > 1 ? monsteraMeshes[1] : (monsteraMeshes.Length > 0 ? monsteraMeshes[0] : null), monsteraMats, 1.25f, -35f);
            BuildIndoorPlanter("Planter_RearLeft", decorGroup.transform, new Vector3(-innerHalfWidth + 0.90f, floorTopY, -14.20f),
                planterStoneMat, soilMat, darkTrimMat, monsteraMeshes.Length > 2 ? monsteraMeshes[2] : (monsteraMeshes.Length > 0 ? monsteraMeshes[0] : null), monsteraMats, 1.45f, 65f);
            BuildIndoorPlanter("Planter_RearRight", decorGroup.transform, new Vector3(innerHalfWidth - 0.90f, floorTopY, -14.20f),
                planterStoneMat, soilMat, darkTrimMat, monsteraMeshes.Length > 3 ? monsteraMeshes[3] : (monsteraMeshes.Length > 0 ? monsteraMeshes[0] : null), monsteraMats, 1.45f, -110f);
        }

        private static void BuildFloorLamp(
            string name,
            Transform parent,
            Vector3 basePos,
            Material baseMat,
            Material stemMat,
            Material shadeGlowMat,
            List<Renderer> emissiveRenderers)
        {
            GameObject lamp = new GameObject(name);
            lamp.transform.SetParent(parent, false);
            lamp.transform.position = basePos;

            CreateCylinder("Base", lamp.transform, basePos + new Vector3(0f, 0.025f, 0f),
                new Vector3(0.34f, 0.025f, 0.34f), baseMat, includeCollider: false);
            CreateCylinder("Stem", lamp.transform, basePos + new Vector3(0f, 0.88f, 0f),
                new Vector3(0.032f, 0.85f, 0.032f), stemMat, includeCollider: false);
            CreateCylinder("Collar", lamp.transform, basePos + new Vector3(0f, 1.56f, 0f),
                new Vector3(0.07f, 0.04f, 0.07f), stemMat, includeCollider: false);
            emissiveRenderers.Add(CreateCylinder("GlowShade", lamp.transform, basePos + new Vector3(0f, 1.82f, 0f),
                new Vector3(0.32f, 0.24f, 0.32f), shadeGlowMat, shadowMode: ShadowCastingMode.Off, includeCollider: false));
            CreateCylinder("TopCap", lamp.transform, basePos + new Vector3(0f, 2.065f, 0f),
                new Vector3(0.33f, 0.012f, 0.33f), baseMat, includeCollider: false);
        }

        private static void BuildWoodSlatPanel(
            string name,
            Transform parent,
            float wallX,
            float floorTopY,
            float centerZ,
            float inwardSign,
            Material walnutMat,
            Material frameMat)
        {
            GameObject panel = new GameObject(name);
            panel.transform.SetParent(parent, false);

            float panelWidthZ = 3.20f;
            float panelHeight = 4.60f;
            float centerY = floorTopY + 0.30f + panelHeight * 0.5f;

            // Dark acoustic backing felt
            CreateBox("AcousticBacking", panel.transform,
                new Vector3(wallX, centerY, centerZ),
                Vector3.zero,
                new Vector3(0.04f, panelHeight, panelWidthZ),
                frameMat, shadowMode: ShadowCastingMode.Off, includeCollider: false);

            // 13 vertical walnut architectural slats
            int slats = 13;
            for (int i = 0; i < slats; i++)
            {
                float t = (float)i / (slats - 1) - 0.5f;
                float z = centerZ + t * (panelWidthZ - 0.24f);
                CreateBox($"Slat_{i}", panel.transform,
                    new Vector3(wallX + inwardSign * 0.045f, centerY, z),
                    Vector3.zero,
                    new Vector3(0.06f, panelHeight - 0.08f, 0.11f),
                    walnutMat, shadowMode: ShadowCastingMode.Off, includeCollider: false);
            }
        }

        private static void BuildWallArt(
            string name,
            Transform parent,
            float wallX,
            float centerY,
            float centerZ,
            float inwardSign,
            Material frameMat,
            Material canvasMat)
        {
            GameObject art = new GameObject(name);
            art.transform.SetParent(parent, false);

            // Grand 16:9 gallery frame (2.56m x 1.50m outer frame, 2.40m x 1.35m full-bleed artwork canvas)
            CreateBox("Frame", art.transform,
                new Vector3(wallX, centerY, centerZ),
                Vector3.zero,
                new Vector3(0.06f, 1.50f, 2.56f),
                frameMat, shadowMode: ShadowCastingMode.Off, includeCollider: false);

            GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "ArtworkCanvas";
            quad.transform.SetParent(art.transform, false);
            quad.transform.position = new Vector3(wallX + inwardSign * 0.036f, centerY, centerZ);
            quad.transform.eulerAngles = new Vector3(0f, inwardSign > 0f ? -90f : 90f, 0f);
            quad.transform.localScale = new Vector3(2.40f, 1.35f, 1f);
            var col = quad.GetComponent<Collider>();
            if (col != null) Object.DestroyImmediate(col);
            var r = quad.GetComponent<Renderer>();
            if (r != null)
            {
                if (canvasMat != null) r.sharedMaterial = canvasMat;
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = true;
            }
        }

        private static Material CreateOrLoadGalleryArtMaterial(string matPath, string texPath)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (mat == null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, matPath);
            }

            Texture2D tex = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
            if (tex != null)
            {
                mat.SetTexture("_BaseMap", tex);
                mat.SetColor("_BaseColor", Color.white);
            }
            mat.SetFloat("_Metallic", 0.02f);
            mat.SetFloat("_Smoothness", 0.14f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static void BuildSideCredenza(
            string name,
            Transform parent,
            float x,
            float floorTopY,
            float z,
            Material walnutMat,
            Material bodyMat,
            Material goldMat,
            Material ceramicMat,
            Material warmStripMat,
            List<Renderer> emissiveRenderers)
        {
            GameObject cred = new GameObject(name);
            cred.transform.SetParent(parent, false);

            CreateBox("CabinetBody", cred.transform,
                new Vector3(x, floorTopY + 0.44f, z),
                Vector3.zero,
                new Vector3(0.56f, 0.48f, 3.10f),
                bodyMat, includeCollider: false);
            CreateBox("WalnutTop", cred.transform,
                new Vector3(x, floorTopY + 0.70f, z),
                Vector3.zero,
                new Vector3(0.60f, 0.05f, 3.16f),
                walnutMat, includeCollider: false);

            // 4 sleek brushed-gold legs
            float[] legZs = { z - 1.35f, z + 1.35f };
            float[] legXs = { x - 0.22f, x + 0.22f };
            foreach (float lx in legXs)
                foreach (float lz in legZs)
                    CreateCylinder("Leg", cred.transform, new Vector3(lx, floorTopY + 0.10f, lz),
                        new Vector3(0.035f, 0.10f, 0.035f), goldMat, shadowMode: ShadowCastingMode.Off, includeCollider: false);

            // Warm subtle under-cabinet glow strip
            emissiveRenderers.Add(CreateBox("UnderGlow", cred.transform,
                new Vector3(x, floorTopY + 0.185f, z),
                Vector3.zero,
                new Vector3(0.06f, 0.025f, 2.75f),
                warmStripMat, shadowMode: ShadowCastingMode.Off, includeCollider: false));

            // Minimalist ceramic sculptural vase on credenza
            CreateCylinder("DecorVase", cred.transform,
                new Vector3(x, floorTopY + 0.88f, z - 0.85f),
                new Vector3(0.18f, 0.16f, 0.18f),
                ceramicMat, shadowMode: ShadowCastingMode.Off, includeCollider: false);
        }

        private static Mesh[] LoadSubMeshesByPrefix(string fbxPath, string nameContains)
        {
            var list = new List<Mesh>();
            Object[] all = AssetDatabase.LoadAllAssetsAtPath(fbxPath);
            if (all == null) return list.ToArray();
            foreach (var obj in all)
            {
                if (obj is Mesh m && m.name.Contains(nameContains))
                    list.Add(m);
            }
            return list.ToArray();
        }

        private static void BuildIndoorPlanter(
            string name,
            Transform parent,
            Vector3 pos,
            Material potMat,
            Material soilMat,
            Material rimMat,
            Mesh plantMesh,
            Material[] plantMats,
            float targetPlantHeight,
            float yawDegrees)
        {
            GameObject planter = new GameObject(name);
            planter.transform.SetParent(parent, false);
            planter.transform.position = pos;

            // Sleek architectural square stone planter with open recessed top rim (no solid lid!)
            const float potW = 0.76f;
            const float potH = 0.68f;
            const float rimT = 0.055f;
            const float rimH = 0.06f;

            CreateBox("PotBody", planter.transform, pos + new Vector3(0f, potH * 0.5f, 0f), Vector3.zero,
                new Vector3(potW, potH, potW), potMat, includeCollider: false);

            // 4 open-frame top rim bars framing the recessed soil bed
            float rimY = potH + rimH * 0.5f;
            float rimOff = (potW - rimT) * 0.5f + 0.01f;
            CreateBox("PotRim_Front", planter.transform, pos + new Vector3(0f, rimY, rimOff), Vector3.zero,
                new Vector3(potW + 0.02f, rimH, rimT), rimMat, includeCollider: false);
            CreateBox("PotRim_Back", planter.transform, pos + new Vector3(0f, rimY, -rimOff), Vector3.zero,
                new Vector3(potW + 0.02f, rimH, rimT), rimMat, includeCollider: false);
            CreateBox("PotRim_Left", planter.transform, pos + new Vector3(-rimOff, rimY, 0f), Vector3.zero,
                new Vector3(rimT, rimH, potW - rimT * 2f + 0.02f), rimMat, includeCollider: false);
            CreateBox("PotRim_Right", planter.transform, pos + new Vector3(rimOff, rimY, 0f), Vector3.zero,
                new Vector3(rimT, rimH, potW - rimT * 2f + 0.02f), rimMat, includeCollider: false);

            // Recessed dark soil bed visible inside the open top rim
            float soilTopY = potH + 0.01f;
            CreateBox("Soil", planter.transform, pos + new Vector3(0f, soilTopY - 0.02f, 0f), Vector3.zero,
                new Vector3(potW - rimT * 2f, 0.04f, potW - rimT * 2f), soilMat, shadowMode: ShadowCastingMode.Off, includeCollider: false);

            if (plantMesh != null)
            {
                GameObject plant = new GameObject("PottedMonstera");
                plant.transform.SetParent(planter.transform, false);
                var mf = plant.AddComponent<MeshFilter>();
                mf.sharedMesh = plantMesh;
                var mr = plant.AddComponent<MeshRenderer>();
                if (plantMats != null && plantMats.Length > 0) mr.sharedMaterials = plantMats;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = true;

                // Apply trees.fbx upright orientation (90 deg X) and normalize scale from rotated world bounds!
                plant.transform.localRotation = Quaternion.Euler(90f, yawDegrees, 0f);
                plant.transform.localScale = Vector3.one * 0.01f;
                float curHeight = Mathf.Max(0.01f, mr.bounds.size.y);
                float scale = 0.01f * (targetPlantHeight / curHeight);
                plant.transform.localScale = Vector3.one * scale;

                // Compute world bounds after scale/rotation and center bottom neatly into soil
                Bounds wb = mr.bounds;
                Vector3 targetBottomCenter = pos + new Vector3(0f, soilTopY - 0.08f, 0f);
                plant.transform.position += new Vector3(
                    targetBottomCenter.x - wb.center.x,
                    targetBottomCenter.y - wb.min.y,
                    targetBottomCenter.z - wb.center.z);
            }
        }

        private static Material CreateOrLoadCoffeeTablePbrMaterial(string path)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }

            string baseFolder = "Assets/Environment/CinemaLounge/Models/CoffeeTableNimbusGoldReplica001";
            Texture2D colTex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{baseFolder}/CoffeeTableNimbusGoldReplica001_COL_4K_METALNESS.jpg");
            Texture2D nrmTex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{baseFolder}/CoffeeTableNimbusGoldReplica001_NRM_4K_METALNESS.png");
            Texture2D metTex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{baseFolder}/CoffeeTableNimbusGoldReplica001_METALNESS_4K_METALNESS.png");

            if (colTex != null) mat.SetTexture("_BaseMap", colTex);
            mat.SetColor("_BaseColor", new Color(0.95f, 0.85f, 0.65f, 1f));
            if (nrmTex != null)
            {
                mat.SetTexture("_BumpMap", nrmTex);
                mat.EnableKeyword("_NORMALMAP");
            }
            mat.DisableKeyword("_METALLICSPECGLOSSMAP");
            mat.SetTexture("_MetallicGlossMap", null);
            mat.SetFloat("_Metallic", 0.52f);
            mat.SetFloat("_Smoothness", 0.74f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static void AddInvisibleBoxCollider(string name, Transform parent, Vector3 localPos, Vector3 size)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            var bc = go.AddComponent<BoxCollider>();
            bc.size = size;
        }

        /// <summary>
        /// Generates a single seamless, watertight solid architectural wall mesh with a smooth
        /// rounded-corner rectangular cutout (front face, back face, outer rim, and smooth inner jamb).
        /// Uses continuous world-scale UVs so Terrazzo texture never stretches or seams.
        /// </summary>
        private static Mesh CreateOrSaveRoundedCutoutWallMesh(
            string assetPath,
            float outerHalfWidth,
            float outerHalfHeight,
            float holeHalfWidth,
            float holeHalfHeight,
            float holeCenterY,
            float cornerRadius,
            float thickness,
            int cornerSegments)
        {
            float r = Mathf.Clamp(cornerRadius, 0.05f, Mathf.Min(holeHalfWidth, holeHalfHeight) * 0.45f);
            float halfT = thickness * 0.5f;
            const float uvScale = 0.18f;

            // Build CCW perimeter of the rounded rectangle hole (in XY plane, centered at (0, holeCenterY))
            var innerPts = new List<Vector2>();
            var innerNormals = new List<Vector2>(); // Inward-facing normals (pointing toward hole center)
            var outerPts = new List<Vector2>();     // Corresponding ray-projected points on the outer rectangle

            // 4 corner arc centers in CCW order: TopRight, TopLeft, BottomLeft, BottomRight
            Vector2[] centers =
            {
                new Vector2( holeHalfWidth - r, holeCenterY + holeHalfHeight - r),
                new Vector2(-holeHalfWidth + r, holeCenterY + holeHalfHeight - r),
                new Vector2(-holeHalfWidth + r, holeCenterY - holeHalfHeight + r),
                new Vector2( holeHalfWidth - r, holeCenterY - holeHalfHeight + r)
            };
            float[] startAngles = { 0f, 90f, 180f, 270f };

            for (int c = 0; c < 4; c++)
            {
                for (int s = 0; s <= cornerSegments; s++)
                {
                    float angDeg = startAngles[c] + 90f * ((float)s / cornerSegments);
                    float angRad = angDeg * Mathf.Deg2Rad;
                    Vector2 dir = new Vector2(Mathf.Cos(angRad), Mathf.Sin(angRad));
                    Vector2 ipt = centers[c] + dir * r;
                    innerPts.Add(ipt);
                    innerNormals.Add(-dir); // Points into the cutout opening
                    outerPts.Add(ProjectToOuterRect(ipt, new Vector2(0f, holeCenterY), outerHalfWidth, outerHalfHeight));
                }
            }

            int n = innerPts.Count;
            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            // 1. Front face (+Z, facing viewer)
            int frontBase = verts.Count;
            for (int i = 0; i < n; i++)
            {
                Vector2 ip = innerPts[i];
                Vector2 op = outerPts[i];
                verts.Add(new Vector3(ip.x, ip.y, halfT));
                norms.Add(Vector3.forward);
                uvs.Add(ip * uvScale);

                verts.Add(new Vector3(op.x, op.y, halfT));
                norms.Add(Vector3.forward);
                uvs.Add(op * uvScale);
            }
            for (int i = 0; i < n; i++)
            {
                int next = (i + 1) % n;
                int i0 = frontBase + i * 2;
                int o0 = i0 + 1;
                int i1 = frontBase + next * 2;
                int o1 = i1 + 1;
                // Winding for +Z normal in Unity LH coordinates
                tris.Add(i0); tris.Add(o1); tris.Add(i1);
                tris.Add(i0); tris.Add(o0); tris.Add(o1);
            }

            // 2. Back face (-Z)
            int backBase = verts.Count;
            for (int i = 0; i < n; i++)
            {
                Vector2 ip = innerPts[i];
                Vector2 op = outerPts[i];
                verts.Add(new Vector3(ip.x, ip.y, -halfT));
                norms.Add(Vector3.back);
                uvs.Add(ip * uvScale);

                verts.Add(new Vector3(op.x, op.y, -halfT));
                norms.Add(Vector3.back);
                uvs.Add(op * uvScale);
            }
            for (int i = 0; i < n; i++)
            {
                int next = (i + 1) % n;
                int i0 = backBase + i * 2;
                int o0 = i0 + 1;
                int i1 = backBase + next * 2;
                int o1 = i1 + 1;
                tris.Add(i0); tris.Add(i1); tris.Add(o1);
                tris.Add(i0); tris.Add(o1); tris.Add(o0);
            }

            // 3. Smooth Rounded Inner Jamb (thickness around the cutout opening, smooth curved normals!)
            // Use n + 1 rings (duplicating index 0 at the end with full perimeter arc length) so the
            // closing right-side jamb segment smoothly continues UV.x instead of wrapping back to 0!
            int jambBase = verts.Count;
            float perimU = 0f;
            for (int i = 0; i <= n; i++)
            {
                int idx = i % n;
                if (i > 0) perimU += Vector2.Distance(innerPts[idx], innerPts[(i - 1) % n]);
                Vector2 ip = innerPts[idx];
                Vector2 n2 = innerNormals[idx];
                Vector3 n3 = new Vector3(n2.x, n2.y, 0f).normalized;

                verts.Add(new Vector3(ip.x, ip.y, halfT));
                norms.Add(n3);
                uvs.Add(new Vector2(perimU * uvScale, 0f));

                verts.Add(new Vector3(ip.x, ip.y, -halfT));
                norms.Add(n3);
                uvs.Add(new Vector2(perimU * uvScale, thickness * uvScale));
            }
            for (int i = 0; i < n; i++)
            {
                int f0 = jambBase + i * 2;
                int b0 = f0 + 1;
                int f1 = jambBase + (i + 1) * 2;
                int b1 = f1 + 1;
                // Winding facing inward toward the hole center
                tris.Add(f0); tris.Add(b1); tris.Add(b0);
                tris.Add(f0); tris.Add(f1); tris.Add(b1);
            }

            Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            if (mesh == null)
            {
                mesh = new Mesh { name = "TerrazzoRoundedCutoutWall" };
                AssetDatabase.CreateAsset(mesh, assetPath);
            }
            else
            {
                mesh.Clear();
            }

            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            EditorUtility.SetDirty(mesh);
            return mesh;
        }

        private static Vector2 ProjectToOuterRect(Vector2 pt, Vector2 origin, float halfW, float halfH)
        {
            Vector2 d = pt - origin;
            float tx = Mathf.Abs(d.x) > 0.0001f ? ((d.x > 0f ? halfW : -halfW) - origin.x) / d.x : float.MaxValue;
            float ty = Mathf.Abs(d.y) > 0.0001f ? ((d.y > 0f ? halfH : -halfH) - origin.y) / d.y : float.MaxValue;
            float t = Mathf.Min(tx, ty);
            return origin + d * t;
        }

        private static Renderer CreateBox(
            string name,
            Transform parent,
            Vector3 position,
            Vector3 eulerAngles,
            Vector3 scale,
            Material mat,
            ShadowCastingMode shadowMode = ShadowCastingMode.On,
            bool includeCollider = true)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.position = position;
            go.transform.eulerAngles = eulerAngles;
            go.transform.localScale = scale;

            if (!includeCollider)
            {
                var col = go.GetComponent<Collider>();
                if (col != null) Object.DestroyImmediate(col);
            }

            Renderer r = go.GetComponent<Renderer>();
            if (r != null)
            {
                if (mat != null) r.sharedMaterial = mat;
                r.shadowCastingMode = shadowMode;
                r.receiveShadows = true;
            }
            return r;
        }

        private static Renderer CreateCylinder(
            string name,
            Transform parent,
            Vector3 position,
            Vector3 scale,
            Material mat,
            ShadowCastingMode shadowMode = ShadowCastingMode.On,
            bool includeCollider = true)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.position = position;
            go.transform.localScale = scale;

            if (!includeCollider)
            {
                var col = go.GetComponent<Collider>();
                if (col != null) Object.DestroyImmediate(col);
            }

            Renderer r = go.GetComponent<Renderer>();
            if (r != null)
            {
                if (mat != null) r.sharedMaterial = mat;
                r.shadowCastingMode = shadowMode;
                r.receiveShadows = true;
            }
            return r;
        }

        private static Light CreateAccentLight(string name, Transform parent, Vector3 pos, float intensity, float range)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            Light l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = new Color(1.0f, 0.82f, 0.58f, 1f);
            l.intensity = intensity;
            l.range = range;
            l.shadows = LightShadows.None;
            return l;
        }

        private static Material CreateOrLoadTrimMaterial(string path, Color color, float metallic, float smoothness)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat != null) return mat;

            Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            mat = new Material(shader);
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Metallic", metallic);
            mat.SetFloat("_Smoothness", smoothness);
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        private static Material CreateOrLoadEmissiveMaterial(string path, Color baseColor, Color emissionColor)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat != null) return mat;

            Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            mat = new Material(shader);
            mat.SetColor("_BaseColor", baseColor);
            mat.EnableKeyword("_EMISSION");
            mat.SetColor("_EmissionColor", emissionColor);
            mat.SetFloat("_Smoothness", 0.7f);
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        private static Material CreateOrLoadGlassMaterial(string path)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat != null) return mat;

            Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            mat = new Material(shader);
            // Configure URP Transparent surface
            mat.SetFloat("_Surface", 1f);
            mat.SetFloat("_Blend", 0f);
            mat.SetFloat("_AlphaClip", 0f);
            mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            mat.SetFloat("_ZWrite", 0f);
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.renderQueue = (int)RenderQueue.Transparent;
            mat.SetColor("_BaseColor", new Color(0.76f, 0.88f, 0.96f, 0.22f));
            mat.SetFloat("_Metallic", 0.1f);
            mat.SetFloat("_Smoothness", 0.94f);
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        private static void UpdateBuildSettings()
        {
            var scenes = new List<EditorBuildSettingsScene>
            {
                new EditorBuildSettingsScene(CoreScenePath, true),
                new EditorBuildSettingsScene(BeachScenePath, true),
                new EditorBuildSettingsScene(LoungeScenePath, true)
            };

            foreach (var existing in EditorBuildSettings.scenes)
            {
                if (existing.path != CoreScenePath && existing.path != BeachScenePath && existing.path != LoungeScenePath)
                    scenes.Add(existing);
            }

            EditorBuildSettings.scenes = scenes.ToArray();
            Debug.Log("[EnvironmentSceneSplitter] Updated Build Settings with QuestCinema, BeachEnvironment, CinemaLounge.");
        }

        private static void EnsureFolderExists(string parent, string child)
        {
            string full = $"{parent}/{child}";
            if (!AssetDatabase.IsValidFolder(full))
                AssetDatabase.CreateFolder(parent, child);
        }

        private static GameObject FindRootObject(Scene scene, string name)
        {
            foreach (var go in scene.GetRootGameObjects())
                if (go.name == name) return go;
            return null;
        }

        private static T[] ReadObjectArray<T>(SerializedProperty prop) where T : Object
        {
            if (prop == null || !prop.isArray) return null;
            T[] arr = new T[prop.arraySize];
            for (int i = 0; i < prop.arraySize; i++)
                arr[i] = prop.GetArrayElementAtIndex(i).objectReferenceValue as T;
            return arr;
        }

        private static void SetBool(SerializedObject so, string name, bool v)
        {
            var p = so.FindProperty(name);
            if (p != null) p.boolValue = v;
        }

        private static void SetFloat(SerializedObject so, string name, float v)
        {
            var p = so.FindProperty(name);
            if (p != null) p.floatValue = v;
        }

        private static void SetString(SerializedObject so, string name, string v)
        {
            var p = so.FindProperty(name);
            if (p != null) p.stringValue = v;
        }

        private static void SetObj(SerializedObject so, string name, Object v)
        {
            var p = so.FindProperty(name);
            if (p != null) p.objectReferenceValue = v;
        }
    }
}
