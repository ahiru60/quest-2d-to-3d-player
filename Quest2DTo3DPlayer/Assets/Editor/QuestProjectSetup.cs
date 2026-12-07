using System;
using System.IO;
using TMPro;
using Unity.InferenceEngine;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.Video;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
using UnityEngine.XR.OpenXR.Features.Interactions;
using UnityEngine.XR.OpenXR.Features.MetaQuestSupport;

namespace Quest2DTo3D.Editor
{
    /// <summary>
    /// Configures Unity 6 Android/Meta Quest Standalone Player Settings (ARM64, IL2CPP, Vulkan,
    /// OpenXR + Meta Quest Support, Single-Pass Instanced Stereo, Min API 29, Linear Color Space),
    /// builds the VR Cinema scene with 6DoF Head + Quest Touch Controller Rays & World-Space HUD,
    /// wires ONNX depth models, and builds the Quest APK.
    /// </summary>
    public static class QuestProjectSetup
    {
        private const string ScenePath = "Assets/Scenes/QuestCinema.unity";
        private const string MaterialPath = "Assets/Materials/StereoCinemaScreen.mat";
        private const string GlassMaterialDir = "Assets/Materials/GlassUI";
        private const string SourceOnnxDir = "Assets/Models/SourceOnnx";
        private const string SentisDir = "Assets/Models/Sentis";
        private const string ApkOutputPath = "Builds/Quest2DTo3DPlayer.apk";

        [MenuItem("Quest 2D-to-3D/1. Configure Meta Quest & Build VR Cinema Scene")]
        public static void ConfigureAll()
        {
            ConfigureAndroidQuestSettings();
            ConfigureAndroidOpenXR();
            BuildQuestCinemaScene();
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[QuestProjectSetup] Meta Quest Standalone settings, OpenXR, and QuestCinema scene configured!");
        }

        [MenuItem("Quest 2D-to-3D/2. Build Meta Quest APK (ARM64)")]
        public static void BuildQuestApk()
        {
            ConfigureAll();

            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
                EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);

            Directory.CreateDirectory(Path.GetDirectoryName(ApkOutputPath) ?? "Builds");

            var options = new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = ApkOutputPath,
                target = BuildTarget.Android,
                options = BuildOptions.None
            };

            Debug.Log($"[QuestProjectSetup] Starting Meta Quest ARM64 APK build -> {ApkOutputPath}");
            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;

            if (summary.result == BuildResult.Succeeded)
            {
                Debug.Log($"[QuestProjectSetup] APK Build SUCCEEDED: {summary.outputPath} ({summary.totalSize / (1024f * 1024f):F2} MB) in {summary.totalTime.TotalSeconds:F1}s");
            }
            else
            {
                Debug.LogError($"[QuestProjectSetup] APK Build FAILED: {summary.result} (Errors: {summary.totalErrors})");
                if (Application.isBatchMode)
                    EditorApplication.Exit(1);
            }
        }

        public static void ConfigureAndroidQuestSettings()
        {
            PlayerSettings.companyName = "Quest2DTo3D";
            PlayerSettings.productName = "Stage3D";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "com.quest2dto3d.player");

            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.stereoRenderingPath = StereoRenderingPath.Instancing;
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetIl2CppCompilerConfiguration(NamedBuildTarget.Android, Il2CppCompilerConfiguration.Master);
            PlayerSettings.SetIl2CppCodeGeneration(NamedBuildTarget.Android, UnityEditor.Build.Il2CppCodeGeneration.OptimizeSpeed);
            PlayerSettings.graphicsJobs = true;
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.Android.targetSdkVersion = (AndroidSdkVersions)34;
            PlayerSettings.Android.preferredInstallLocation = AndroidPreferredInstallLocation.Auto;

            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan, GraphicsDeviceType.OpenGLES3 });
            PlayerSettings.Android.forceSDCardPermission = true;
            PlayerSettings.allowUnsafeCode = true;

            // Ensure XR_COMPOSITION_LAYERS is defined on Android so CinemaCompositionLayerController
            // activates the native OpenXR Hardware Underlay Layer + XR_FB_composition_layer_settings!
            string defines = PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.Android);
            if (!defines.Contains("XR_COMPOSITION_LAYERS"))
            {
                defines = string.IsNullOrEmpty(defines) ? "XR_COMPOSITION_LAYERS" : defines + ";XR_COMPOSITION_LAYERS";
                PlayerSettings.SetScriptingDefineSymbols(NamedBuildTarget.Android, defines);
            }

            EnsureAlwaysIncludedShader("Quest2DTo3D/UnderlayPunchHole");
            Stage3DAppIconSetup.ApplyAppIcons(silent: true);
        }

        private static void EnsureAlwaysIncludedShader(string shaderName)
        {
            Shader shader = Shader.Find(shaderName);
            if (shader == null)
                return;

            var graphicsSettings = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>("ProjectSettings/GraphicsSettings.asset");
            if (graphicsSettings == null)
                return;

            var so = new SerializedObject(graphicsSettings);
            var prop = so.FindProperty("m_AlwaysIncludedShaders");
            if (prop == null || !prop.isArray)
                return;

            for (int i = 0; i < prop.arraySize; i++)
            {
                if (prop.GetArrayElementAtIndex(i).objectReferenceValue == shader)
                    return;
            }

            int newIdx = prop.arraySize;
            prop.InsertArrayElementAtIndex(newIdx);
            prop.GetArrayElementAtIndex(newIdx).objectReferenceValue = shader;
            so.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();
        }

        public static void ConfigureAndroidOpenXR()
        {
            var buildTargetSettings = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildTargetGroup.Android);
            if (buildTargetSettings == null)
            {
                EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey, out XRGeneralSettingsPerBuildTarget perTarget);
                if (perTarget == null)
                {
                    Directory.CreateDirectory(Path.Combine(Application.dataPath, "XR"));
                    perTarget = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                    AssetDatabase.CreateAsset(perTarget, "Assets/XR/XRGeneralSettingsPerBuildTarget.asset");
                    EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, perTarget, true);
                }

                if (!perTarget.HasSettingsForBuildTarget(BuildTargetGroup.Android))
                    perTarget.CreateDefaultManagerSettingsForBuildTarget(BuildTargetGroup.Android);
                buildTargetSettings = perTarget.SettingsForBuildTarget(BuildTargetGroup.Android);
            }

            if (buildTargetSettings != null && buildTargetSettings.AssignedSettings != null)
            {
                buildTargetSettings.InitManagerOnStart = true;
                XRPackageMetadataStore.AssignLoader(
                    buildTargetSettings.AssignedSettings,
                    typeof(OpenXRLoader).FullName,
                    BuildTargetGroup.Android);
                EditorUtility.SetDirty(buildTargetSettings);
            }

            FeatureHelpers.RefreshFeatures(BuildTargetGroup.Android);

            OpenXRSettings openXrAndroid = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
            if (openXrAndroid != null)
            {
                openXrAndroid.renderMode = OpenXRSettings.RenderMode.SinglePassInstanced;
                // Disable depth submission to avoid extra stereo depth resolve bandwidth on Quest mobile GPU
                openXrAndroid.depthSubmissionMode = OpenXRSettings.DepthSubmissionMode.None;

                var perfFeature = openXrAndroid.GetFeature<UnityEngine.XR.OpenXR.Features.Extensions.PerformanceSettings.XrPerformanceSettingsFeature>();
                if (perfFeature != null)
                {
                    perfFeature.enabled = true;
                    EditorUtility.SetDirty(perfFeature);
                }

                var questFeature = openXrAndroid.GetFeature<MetaQuestFeature>();
                if (questFeature != null)
                {
                    questFeature.enabled = true;
                    // Quest 1 is no longer supported on Meta Horizon Store
                    var questSo = new SerializedObject(questFeature);
                    var devicesProp = questSo.FindProperty("targetDevices");
                    if (devicesProp != null && devicesProp.isArray)
                    {
                        for (int i = 0; i < devicesProp.arraySize; i++)
                        {
                            var devProp = devicesProp.GetArrayElementAtIndex(i);
                            var manifestNameProp = devProp.FindPropertyRelative("manifestName");
                            var enabledProp = devProp.FindPropertyRelative("enabled");
                            if (manifestNameProp != null && enabledProp != null && manifestNameProp.stringValue == "quest")
                            {
                                enabledProp.boolValue = false;
                            }
                        }
                        questSo.ApplyModifiedPropertiesWithoutUndo();
                    }
                    EditorUtility.SetDirty(questFeature);
                }

                // Enable Foveated Rendering so Beach mode can use Fixed Foveated Rendering (Dark Theater sets level=0)
                var foveatedFeature = openXrAndroid.GetFeature<FoveatedRenderingFeature>();
                if (foveatedFeature != null)
                {
                    foveatedFeature.enabled = true;
                    var fovSo = new SerializedObject(foveatedFeature);
                    var subsampledProp = fovSo.FindProperty("enableSubsampledLayout");
                    if (subsampledProp != null) subsampledProp.boolValue = false;
                    var eyeTrackProp = fovSo.FindProperty("useEyeTracking");
                    if (eyeTrackProp != null) eyeTrackProp.boolValue = false;
                    var dynProp = fovSo.FindProperty("m_EnableDynamicFoveation");
                    if (dynProp != null) dynProp.boolValue = false;
                    fovSo.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(foveatedFeature);
                }

                // Enable Meta Quest Application SpaceWarp (XR_FB_space_warp, left-handed NDC)
                var spaceWarpFeature = openXrAndroid.GetFeature<SpaceWarpFeature>();
                if (spaceWarpFeature != null)
                {
                    spaceWarpFeature.enabled = true;
                    var swSo = new SerializedObject(spaceWarpFeature);
                    var rhNdcProp = swSo.FindProperty("m_UseRightHandedNDC");
                    if (rhNdcProp != null) rhNdcProp.boolValue = false;
                    swSo.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(spaceWarpFeature);
                }

                // Enable 90 Hz display refresh rate request via XR_FB_display_refresh_rate
                var refreshFeature = openXrAndroid.GetFeature<QuestDisplayRefreshRateFeature>();
                if (refreshFeature != null)
                {
                    refreshFeature.enabled = true;
                    EditorUtility.SetDirty(refreshFeature);
                }

                // Enable Native OpenXR Composition Layers (Quad/Cylinder Underlay) + Meta Quest Hardware SuperSampling & Sharpening
#if XR_COMPOSITION_LAYERS
                var compLayersFeature = openXrAndroid.GetFeature<UnityEngine.XR.OpenXR.Features.CompositionLayers.OpenXRCompositionLayersFeature>();
                if (compLayersFeature != null)
                {
                    compLayersFeature.enabled = true;
                    EditorUtility.SetDirty(compLayersFeature);
                }
#endif
                var layerSettingsFeature = openXrAndroid.GetFeature<QuestCompositionLayerSettingsFeature>();
                if (layerSettingsFeature != null)
                {
                    layerSettingsFeature.enabled = true;
                    EditorUtility.SetDirty(layerSettingsFeature);
                }

                var touchPlus = openXrAndroid.GetFeature<MetaQuestTouchPlusControllerProfile>();
                if (touchPlus != null)
                {
                    touchPlus.enabled = true;
                    EditorUtility.SetDirty(touchPlus);
                }

                var touchPro = openXrAndroid.GetFeature<MetaQuestTouchProControllerProfile>();
                if (touchPro != null)
                {
                    touchPro.enabled = true;
                    EditorUtility.SetDirty(touchPro);
                }

                var oculusTouch = openXrAndroid.GetFeature<OculusTouchControllerProfile>();
                if (oculusTouch != null)
                {
                    oculusTouch.enabled = true;
                    EditorUtility.SetDirty(oculusTouch);
                }

                // Controller-required app: disable all OpenXR Hand Tracking interaction profiles
                var handInteraction = openXrAndroid.GetFeature<HandInteractionProfile>();
                if (handInteraction != null)
                {
                    handInteraction.enabled = false;
                    EditorUtility.SetDirty(handInteraction);
                }

                var handPoses = openXrAndroid.GetFeature<HandCommonPosesInteraction>();
                if (handPoses != null)
                {
                    handPoses.enabled = false;
                    EditorUtility.SetDirty(handPoses);
                }

                var palmPose = openXrAndroid.GetFeature<PalmPoseInteraction>();
                if (palmPose != null)
                {
                    palmPose.enabled = false;
                    EditorUtility.SetDirty(palmPose);
                }

                EditorUtility.SetDirty(openXrAndroid);
            }
        }

        public static void BuildQuestCinemaScene()
        {
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Scenes"));
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Materials"));
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Models"));

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Subtle cinema ambient environment
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.08f, 0.09f, 0.12f, 1f);
            RenderSettings.skybox = null;

            var eventSysGo = new GameObject("EventSystem");
            eventSysGo.AddComponent<EventSystem>();
            var inputModType = Type.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem");
            if (inputModType != null) eventSysGo.AddComponent(inputModType);
            else eventSysGo.AddComponent<StandaloneInputModule>();

            // Subtle dark theater floor so spatial 6DoF movement is immediately felt
            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "CinemaFloor";
            floor.transform.position = new Vector3(0f, 0f, 2f);
            floor.transform.localScale = new Vector3(2f, 1f, 2f);
            var floorMat = new Material(Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Standard"));
            floorMat.color = new Color(0.05f, 0.055f, 0.075f, 1f);
            floor.GetComponent<MeshRenderer>().sharedMaterial = floorMat;

            // XR Origin with direct 6DoF Head + Left/Right Quest Controller Laser Rig
            var xrOrigin = new GameObject("XR Origin (Quest)");
            var cameraOffset = new GameObject("Camera Offset");
            cameraOffset.transform.SetParent(xrOrigin.transform, false);
            cameraOffset.transform.localPosition = new Vector3(0f, 1.35f, 0f);

            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(cameraOffset.transform, false);
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.backgroundColor = new Color(0.02f, 0.025f, 0.04f, 1f);
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 709.68f;
            cam.allowMSAA = true;
            cam.allowHDR = true;
            camGo.AddComponent<AudioListener>();

            // Photorealistic Tropical Sunset Beach VR Cinema Environment (togglable Beach <-> Dark Theater)
            var beachEnvGo = new GameObject("BeachEnvironment");
            var beachEnv = beachEnvGo.AddComponent<BeachEnvironmentController>();
            BeachEnvironmentBuilder.BuildBeachInScene(beachEnvGo, beachEnv, floor, cam);

            // Direct OpenXR 6DoF head + controller ray rig
            var rig = cameraOffset.AddComponent<QuestHeadAndControllerRig>();
            var rigSo = new SerializedObject(rig);
            rigSo.FindProperty("headCameraTransform").objectReferenceValue = camGo.transform;
            rigSo.ApplyModifiedPropertiesWithoutUndo();

            // Stereo Material
            Shader stereoShader = Shader.Find("Quest2DTo3D/StereoViewSynthesis");
            Material stereoMat = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (stereoMat == null && stereoShader != null)
            {
                stereoMat = new Material(stereoShader);
                AssetDatabase.CreateAsset(stereoMat, MaterialPath);
            }
            if (stereoMat != null)
            {
                stereoMat.SetFloat("_RaymarchSteps", 6f);
                stereoMat.SetFloat("_Sharpness", 0.35f);
                EditorUtility.SetDirty(stereoMat);
            }

            // Curved VR Cinema Screen + 2D-to-3D Pipeline (seated eye-level ergonomics: y = 1.68m reduces upward neck strain)
            var screenGo = new GameObject("CurvedCinemaScreen");
            screenGo.transform.position = new Vector3(0f, 1.68f, 0f);
            screenGo.AddComponent<MeshCollider>();
            var screenMesh = screenGo.AddComponent<CurvedCinemaScreen>();
            screenMesh.RebuildMesh();

            var renderer = screenGo.GetComponent<MeshRenderer>();
            if (stereoMat != null)
                renderer.sharedMaterial = stereoMat;

            var videoPlayer = screenGo.AddComponent<VideoPlayer>();
            videoPlayer.audioOutputMode = VideoAudioOutputMode.Direct;

            var depthEstimator = screenGo.AddComponent<DepthEstimator>();
            WireOnnxModels(depthEstimator);

            var temporalFilter = screenGo.AddComponent<TemporalDepthFilter>();
            var tfSo = new SerializedObject(temporalFilter);
            tfSo.FindProperty("temporalSmoothingShader").objectReferenceValue = Shader.Find("Quest2DTo3D/TemporalDepthSmoothing");
            tfSo.ApplyModifiedPropertiesWithoutUndo();

            var controller = screenGo.AddComponent<Quest2DTo3DPlayerController>();

            var so = new SerializedObject(controller);
            so.FindProperty("screenRenderer").objectReferenceValue = renderer;
            so.FindProperty("stereoMaterial").objectReferenceValue = stereoMat;
            so.FindProperty("demoSceneShader").objectReferenceValue = Shader.Find("Quest2DTo3D/Demo2DScene");
            so.ApplyModifiedPropertiesWithoutUndo();

            // Wire playerController into VR controller rig for browser ray clicks & scrolling
            var rigPlayerSo = new SerializedObject(rig);
            rigPlayerSo.FindProperty("playerController").objectReferenceValue = controller;
            rigPlayerSo.ApplyModifiedPropertiesWithoutUndo();

            // World-Space VR Cinema HUD with visionOS Glass UI + TextMeshPro SDF + BoxColliders for Quest controller rays!
            TMP_FontAsset sdfFont = EnsureTmpSdfFont();
            BuildWorldSpaceHud(controller, depthEstimator, beachEnv, cam, sdfFont);

            // World-Space In-App Browser Toolbar + VR QWERTY Keyboard (shown when Browser Mode is active)
            var browserHudGo = new GameObject("BrowserHUD_Root");
            var browserHud = browserHudGo.AddComponent<BrowserHudController>();
            var browserHudSo = new SerializedObject(browserHud);
            browserHudSo.FindProperty("playerController").objectReferenceValue = controller;
            browserHudSo.FindProperty("worldCamera").objectReferenceValue = cam;
            browserHudSo.FindProperty("visionOsGlassShader").objectReferenceValue = Shader.Find(VisionOsGlassStyle.ShaderName);
            browserHudSo.FindProperty("uiFontAsset").objectReferenceValue = sdfFont;
            browserHudSo.ApplyModifiedPropertiesWithoutUndo();

            EditorSceneManager.SaveScene(scene, ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };

            Debug.Log($"[QuestProjectSetup] Saved VR Cinema scene (6DoF Head + Quest Controller Rays + Visible HUD + Live Demo) to {ScenePath}.");
        }

        private static ModelAsset EnsureFloat16SentisAsset(string baseName)
        {
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Models", "Sentis"));
            string sentisAssetPath = $"{SentisDir}/{baseName}_fp16.sentis";
            string onnxAssetPath = $"{SourceOnnxDir}/{baseName}.onnx";

            ModelAsset existing = AssetDatabase.LoadAssetAtPath<ModelAsset>(sentisAssetPath);
            if (existing != null)
                return existing;

            ModelAsset onnxAsset = AssetDatabase.LoadAssetAtPath<ModelAsset>(onnxAssetPath);
            if (onnxAsset == null)
            {
                Debug.LogWarning($"[QuestProjectSetup] Missing source ONNX: {onnxAssetPath}");
                return null;
            }

            Debug.Log($"[QuestProjectSetup] Pre-quantizing {onnxAssetPath} -> Float16 .sentis ({sentisAssetPath})...");
            Model runtimeModel = ModelLoader.Load(onnxAsset);
            ModelQuantizer.QuantizeWeights(QuantizationType.Float16, ref runtimeModel);
            ModelWriter.Save(sentisAssetPath, runtimeModel);
            AssetDatabase.ImportAsset(sentisAssetPath, ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<ModelAsset>(sentisAssetPath);
        }

        private static void WireOnnxModels(DepthEstimator estimator)
        {
            ModelAsset m128x64 = EnsureFloat16SentisAsset("midas_128x64");
            ModelAsset m160x96 = EnsureFloat16SentisAsset("midas_160x96");
            ModelAsset m224x128 = EnsureFloat16SentisAsset("midas_224x128");

            var so = new SerializedObject(estimator);
            if (m128x64 != null) so.FindProperty("midas128x64Model").objectReferenceValue = m128x64;
            if (m160x96 != null) so.FindProperty("midas160x96Model").objectReferenceValue = m160x96;
            if (m224x128 != null) so.FindProperty("midas224x128Model").objectReferenceValue = m224x128;
            so.FindProperty("backendMode").enumValueIndex = (int)DepthBackendMode.NativeLiteRT_WithFallback;
            so.FindProperty("activePreset").enumValueIndex = (int)DepthModelPreset.MiDaS224x128_Balanced;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static Material EnsureGlassMaterialAsset(
            string fileName,
            Shader glassShader,
            float width,
            float height,
            float cornerRadius,
            float borderPx = 1.6f,
            float rimIntensity = 0.58f,
            float sheenIntensity = 0.22f,
            float frostAmount = 0.018f,
            float innerGlow = 0.14f)
        {
            if (glassShader == null)
                return null;

            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Materials", "GlassUI"));
            string assetPath = $"{GlassMaterialDir}/{fileName}.mat";
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            if (mat == null)
            {
                mat = new Material(glassShader);
                AssetDatabase.CreateAsset(mat, assetPath);
            }
            else if (mat.shader != glassShader)
            {
                mat.shader = glassShader;
            }

            VisionOsGlassStyle.ConfigureMaterial(mat, width, height, cornerRadius, borderPx, rimIntensity, sheenIntensity, frostAmount, innerGlow);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static TMP_FontAsset EnsureTmpSdfFont()
        {
            const string tmpSettingsPath = "Assets/TextMesh Pro/Resources/TMP Settings.asset";
            const string tmpFontPath = "Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset";

            if (!File.Exists(Path.Combine(Directory.GetCurrentDirectory(), tmpSettingsPath)) ||
                !File.Exists(Path.Combine(Directory.GetCurrentDirectory(), tmpFontPath)))
            {
                string pkgPath = Path.GetFullPath("Packages/com.unity.ugui/Package Resources/TMP Essential Resources.unitypackage");
                if (File.Exists(pkgPath))
                {
                    Debug.Log($"[QuestProjectSetup] Importing TMP Essential Resources for crisp SDF VR text: {pkgPath}");
                    AssetDatabase.ImportPackage(pkgPath, interactive: false);
                    AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                }
                else
                {
                    Debug.LogWarning($"[QuestProjectSetup] TMP Essential Resources package not found at: {pkgPath}");
                }
            }

            TMP_FontAsset font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(tmpFontPath);
            if (font == null)
                font = Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");
            if (font == null && TMP_Settings.instance != null)
                font = TMP_Settings.defaultFontAsset;
            return font;
        }

        private static void BuildWorldSpaceHud(
            Quest2DTo3DPlayerController playerController,
            DepthEstimator depthEstimator,
            BeachEnvironmentController beachEnvironment,
            Camera worldCamera,
            TMP_FontAsset uiFont)
        {
            Shader glassShader = Shader.Find(VisionOsGlassStyle.ShaderName);

            Material deckMat = EnsureGlassMaterialAsset("GlassDeck", glassShader, 1180f, 414f, 34f, 2.0f, 0.65f, 0.24f, 0.018f, 0.16f);
            Material statusCapsuleMat = EnsureGlassMaterialAsset("GlassStatusCapsule", glassShader, 1116f, 40f, 20f, 1.3f, 0.42f, 0.14f, 0.012f, 0.09f);
            Material pillButtonMat = EnsureGlassMaterialAsset("GlassPillButton", glassShader, 136f, 50f, 25f, 1.6f, 0.60f, 0.22f, 0.016f, 0.14f);
            Material compactPillMat = EnsureGlassMaterialAsset("GlassCompactPill", glassShader, 104f, 36f, 18f, 1.5f, 0.58f, 0.20f, 0.014f, 0.12f);
            Material sliderTrackMat = EnsureGlassMaterialAsset("GlassSliderTrack", glassShader, 460f, 14f, 7f, 1.1f, 0.38f, 0.10f, 0.008f, 0.06f);
            Material sliderFillMat = EnsureGlassMaterialAsset("GlassSliderFill", glassShader, 460f, 14f, 7f, 0.9f, 0.55f, 0.25f, 0.006f, 0.18f);
            Material sliderKnobMat = EnsureGlassMaterialAsset("GlassSliderKnob", glassShader, 28f, 28f, 14f, 1.4f, 0.80f, 0.30f, 0.005f, 0.22f);

            var canvasGo = new GameObject("CinemaHUD_Canvas");
            canvasGo.transform.position = new Vector3(0f, 0.70f, 2.12f);
            canvasGo.transform.rotation = Quaternion.Euler(18f, 0f, 0f);
            canvasGo.transform.localScale = Vector3.one * 0.00165f;

            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = worldCamera;
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.dynamicPixelsPerUnit = 1f;
            scaler.referencePixelsPerUnit = 100f;
            canvasGo.AddComponent<GraphicRaycaster>();

            var canvasRt = canvasGo.GetComponent<RectTransform>();
            canvasRt.sizeDelta = new Vector2(1180f, 414f);

            var bg = canvasGo.AddComponent<Image>();
            bg.color = VisionOsGlassStyle.PanelGlassBg;
            bg.material = deckMat;

            var hud = canvasGo.AddComponent<CinemaHudController>();

            // Recessed visionOS translucent status capsule
            var statusCapsule = new GameObject("StatusCapsule");
            statusCapsule.transform.SetParent(canvasGo.transform, false);
            var statusCapRt = statusCapsule.AddComponent<RectTransform>();
            statusCapRt.anchoredPosition = new Vector2(0f, 166f);
            statusCapRt.sizeDelta = new Vector2(1116f, 40f);
            var statusCapImg = statusCapsule.AddComponent<Image>();
            statusCapImg.color = VisionOsGlassStyle.StatusCapsuleBg;
            statusCapImg.material = statusCapsuleMat;

            var statusLabel = CreateText("StatusLabel", statusCapsule.transform, uiFont,
                "Quest 2D-to-3D  |  1440p Spatial Cinema  |  MiDaS HD", 22f,
                Vector2.zero, new Vector2(1080f, 36f), TextAlignmentOptions.Center);

            // Top row visionOS glass pill buttons (8 evenly spaced capsules with BoxColliders)
            var playBtn = CreateButton("PlayPauseButton", canvasGo.transform, uiFont, "Play / Pause",
                new Vector2(-497f, 102f), new Vector2(136f, 50f), pillButtonMat, VisionOsGlassStyle.PillNeutralBg, out _);
            var nextBtn = CreateButton("NextVideoButton", canvasGo.transform, uiFont, "Source: Demo",
                new Vector2(-355f, 102f), new Vector2(136f, 50f), pillButtonMat, VisionOsGlassStyle.PillNeutralBg, out var sourceLabel);
            var browserBtn = CreateButton("BrowserButton", canvasGo.transform, uiFont, "Web Browser",
                new Vector2(-213f, 102f), new Vector2(136f, 50f), pillButtonMat, VisionOsGlassStyle.PillActiveBlueBg, out var browserLabel);
            var modeBtn = CreateButton("ViewModeButton", canvasGo.transform, uiFont, "Mode: VR 3D",
                new Vector2(-71f, 102f), new Vector2(136f, 50f), pillButtonMat, VisionOsGlassStyle.PillNeutralBg, out var modeLabel);
            var modelBtn = CreateButton("ModelSwitchButton", canvasGo.transform, uiFont, "Model: MiDaS",
                new Vector2(71f, 102f), new Vector2(136f, 50f), pillButtonMat, VisionOsGlassStyle.PillNeutralBg, out var modelLabel);
            var autoConvBtn = CreateButton("AutoConvergenceButton", canvasGo.transform, uiFont, "Auto Conv: ON",
                new Vector2(213f, 102f), new Vector2(136f, 50f), pillButtonMat, VisionOsGlassStyle.PillActiveTealBg, out var autoConvLabel);
            var autoDepthBtn = CreateButton("AutoDepthButton", canvasGo.transform, uiFont, "Auto Depth: ON",
                new Vector2(355f, 102f), new Vector2(136f, 50f), pillButtonMat, VisionOsGlassStyle.PillActiveTealBg, out var autoDepthLabel);
            var handheldBtn = CreateButton("HandheldSmoothingButton", canvasGo.transform, uiFont, "Handheld: ON",
                new Vector2(497f, 102f), new Vector2(136f, 50f), pillButtonMat, VisionOsGlassStyle.PillActiveTealBg, out var handheldLabel);

            // Subtle frosted hairline divider separating action pills from precision sliders
            var divider = new GameObject("GlassDivider");
            divider.transform.SetParent(canvasGo.transform, false);
            var divRt = divider.AddComponent<RectTransform>();
            divRt.anchoredPosition = new Vector2(0f, 64f);
            divRt.sizeDelta = new Vector2(1108f, 2f);
            divider.AddComponent<Image>().color = VisionOsGlassStyle.DividerLineColor;

            // Sliders (5 sleek visionOS glass rows with BoxColliders for smooth trigger drag!)
            var depthSlider = CreateLabeledSlider("DepthStrengthSlider", canvasGo.transform, uiFont, "3D Depth Strength",
                new Vector2(0f, 32f), 0f, 0.06f, 0.032f, sliderTrackMat, sliderFillMat, sliderKnobMat, out var depthValLabel);
            var convSlider = CreateLabeledSlider("ConvergenceSlider", canvasGo.transform, uiFont, "Convergence",
                new Vector2(0f, -12f), 0f, 1f, 0.5f, sliderTrackMat, sliderFillMat, sliderKnobMat, out var convValLabel);
            var smoothSlider = CreateLabeledSlider("SmoothingSlider", canvasGo.transform, uiFont, "Temporal Smoothing",
                new Vector2(0f, -56f), 0.05f, 1f, 0.25f, sliderTrackMat, sliderFillMat, sliderKnobMat, out var smoothValLabel);
            var curveSlider = CreateLabeledSlider("ScreenCurveSlider", canvasGo.transform, uiFont, "Screen Curve",
                new Vector2(0f, -100f), 0f, 1f, 0.0f, sliderTrackMat, sliderFillMat, sliderKnobMat, out var curveValLabel);
            var distSlider = CreateLabeledSlider("ScreenDistanceSlider", canvasGo.transform, uiFont, "Screen Distance",
                new Vector2(0f, -144f), 1.5f, 40.0f, 4.5f, sliderTrackMat, sliderFillMat, sliderKnobMat, out var distValLabel);

            // Right-side visionOS quick-toggle pills (Time of Day, Beach/Dark, Curved/Flat, Reset Distance/Pose)
            var timeOfDayBtn = CreateButton("TimeOfDayButton", canvasGo.transform, uiFont, "Day",
                new Vector2(506f, -12f), new Vector2(104f, 36f), compactPillMat, VisionOsGlassStyle.PillAmberBg, out var timeOfDayLabel);
            var envToggleBtn = CreateButton("EnvironmentToggleButton", canvasGo.transform, uiFont, "Beach",
                new Vector2(506f, -56f), new Vector2(104f, 36f), compactPillMat, VisionOsGlassStyle.PillActiveTealBg, out var envToggleLabel);
            var flatToggleBtn = CreateButton("ScreenFlatToggleButton", canvasGo.transform, uiFont, "Curved",
                new Vector2(506f, -100f), new Vector2(104f, 36f), compactPillMat, VisionOsGlassStyle.PillNeutralBg, out var flatToggleLabel);
            var screenResetBtn = CreateButton("ScreenResetButton", canvasGo.transform, uiFont, "Reset",
                new Vector2(506f, -144f), new Vector2(104f, 36f), compactPillMat, VisionOsGlassStyle.PillInactiveDarkBg, out _);

            var hudSo = new SerializedObject(hud);
            hudSo.FindProperty("playerController").objectReferenceValue = playerController;
            hudSo.FindProperty("depthEstimator").objectReferenceValue = depthEstimator;
            hudSo.FindProperty("beachEnvironment").objectReferenceValue = beachEnvironment;
            hudSo.FindProperty("playPauseButton").objectReferenceValue = playBtn;
            hudSo.FindProperty("nextVideoButton").objectReferenceValue = nextBtn;
            hudSo.FindProperty("browserButton").objectReferenceValue = browserBtn;
            hudSo.FindProperty("viewModeButton").objectReferenceValue = modeBtn;
            hudSo.FindProperty("modelSwitchButton").objectReferenceValue = modelBtn;
            hudSo.FindProperty("autoConvergenceButton").objectReferenceValue = autoConvBtn;
            hudSo.FindProperty("autoDepthButton").objectReferenceValue = autoDepthBtn;
            hudSo.FindProperty("handheldSmoothingButton").objectReferenceValue = handheldBtn;
            hudSo.FindProperty("timeOfDayButton").objectReferenceValue = timeOfDayBtn;
            hudSo.FindProperty("environmentToggleButton").objectReferenceValue = envToggleBtn;
            hudSo.FindProperty("screenFlatToggleButton").objectReferenceValue = flatToggleBtn;
            hudSo.FindProperty("screenResetButton").objectReferenceValue = screenResetBtn;
            hudSo.FindProperty("depthStrengthSlider").objectReferenceValue = depthSlider;
            hudSo.FindProperty("convergenceSlider").objectReferenceValue = convSlider;
            hudSo.FindProperty("smoothingSlider").objectReferenceValue = smoothSlider;
            hudSo.FindProperty("screenCurveSlider").objectReferenceValue = curveSlider;
            hudSo.FindProperty("screenDistanceSlider").objectReferenceValue = distSlider;
            hudSo.FindProperty("statusLabel").objectReferenceValue = statusLabel;
            hudSo.FindProperty("depthValueLabel").objectReferenceValue = depthValLabel;
            hudSo.FindProperty("convergenceValueLabel").objectReferenceValue = convValLabel;
            hudSo.FindProperty("smoothingValueLabel").objectReferenceValue = smoothValLabel;
            hudSo.FindProperty("screenCurveValueLabel").objectReferenceValue = curveValLabel;
            hudSo.FindProperty("screenDistanceValueLabel").objectReferenceValue = distValLabel;
            hudSo.FindProperty("viewModeLabel").objectReferenceValue = modeLabel;
            hudSo.FindProperty("modelSwitchLabel").objectReferenceValue = modelLabel;
            hudSo.FindProperty("sourceLabel").objectReferenceValue = sourceLabel;
            hudSo.FindProperty("browserButtonLabel").objectReferenceValue = browserLabel;
            hudSo.FindProperty("autoConvergenceLabel").objectReferenceValue = autoConvLabel;
            hudSo.FindProperty("autoDepthLabel").objectReferenceValue = autoDepthLabel;
            hudSo.FindProperty("handheldSmoothingLabel").objectReferenceValue = handheldLabel;
            hudSo.FindProperty("timeOfDayLabel").objectReferenceValue = timeOfDayLabel;
            hudSo.FindProperty("environmentToggleLabel").objectReferenceValue = envToggleLabel;
            hudSo.FindProperty("screenFlatToggleLabel").objectReferenceValue = flatToggleLabel;
            hudSo.ApplyModifiedPropertiesWithoutUndo();
        }

        private static TMP_Text CreateText(string name, Transform parent, TMP_FontAsset font, string text, float fontSize,
            Vector2 anchoredPos, Vector2 size, TextAlignmentOptions align)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;
            var uiText = go.AddComponent<TextMeshProUGUI>();
            if (font != null)
                uiText.font = font;
            uiText.text = text;
            uiText.fontSize = fontSize;
            uiText.alignment = align;
            uiText.color = VisionOsGlassStyle.PrimaryTextColor;
            uiText.textWrappingMode = TextWrappingModes.NoWrap;
            uiText.overflowMode = TextOverflowModes.Overflow;
            uiText.extraPadding = true;
            uiText.raycastTarget = false;
            return uiText;
        }

        private static Button CreateButton(string name, Transform parent, TMP_FontAsset font, string label,
            Vector2 anchoredPos, Vector2 size, Material glassMaterial, Color bgColor, out TMP_Text labelText)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            var img = go.AddComponent<Image>();
            img.color = bgColor;
            img.material = glassMaterial;

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;

            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(size.x, size.y, 6f);

            labelText = CreateText("Label", go.transform, font, label, 18f, Vector2.zero, size, TextAlignmentOptions.Center);
            return btn;
        }

        private static Slider CreateLabeledSlider(string name, Transform parent, TMP_FontAsset font, string title,
            Vector2 anchoredPos, float min, float max, float initial,
            Material trackMat, Material fillMat, Material knobMat, out TMP_Text valueText)
        {
            var row = new GameObject(name + "_Row");
            row.transform.SetParent(parent, false);
            var rowRt = row.AddComponent<RectTransform>();
            rowRt.anchoredPosition = anchoredPos;
            rowRt.sizeDelta = new Vector2(880f, 42f);

            var titleText = CreateText("Title", row.transform, font, title, 20f, new Vector2(-315f, 0f), new Vector2(240f, 36f), TextAlignmentOptions.MidlineLeft);
            titleText.color = VisionOsGlassStyle.SecondaryTextColor;

            var sliderGo = new GameObject(name);
            sliderGo.transform.SetParent(row.transform, false);
            var sliderRt = sliderGo.AddComponent<RectTransform>();
            sliderRt.anchoredPosition = new Vector2(20f, 0f);
            sliderRt.sizeDelta = new Vector2(460f, 34f);

            // Collider for Quest VR controller ray drag
            var col = sliderGo.AddComponent<BoxCollider>();
            col.size = new Vector3(460f, 38f, 8f);

            var bgGo = new GameObject("Background");
            bgGo.transform.SetParent(sliderGo.transform, false);
            var bgRt = bgGo.AddComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0f, 0.29f);
            bgRt.anchorMax = new Vector2(1f, 0.71f);
            bgRt.sizeDelta = Vector2.zero;
            var bgImg = bgGo.AddComponent<Image>();
            bgImg.color = VisionOsGlassStyle.SliderTrackBg;
            bgImg.material = trackMat;

            var fillArea = new GameObject("Fill Area");
            fillArea.transform.SetParent(sliderGo.transform, false);
            var fillAreaRt = fillArea.AddComponent<RectTransform>();
            fillAreaRt.anchorMin = new Vector2(0f, 0.29f);
            fillAreaRt.anchorMax = new Vector2(1f, 0.71f);
            fillAreaRt.sizeDelta = Vector2.zero;

            var fill = new GameObject("Fill");
            fill.transform.SetParent(fillArea.transform, false);
            var fillRt = fill.AddComponent<RectTransform>();
            fillRt.sizeDelta = Vector2.zero;
            var fillImg = fill.AddComponent<Image>();
            fillImg.color = VisionOsGlassStyle.SliderFillBg;
            fillImg.material = fillMat;

            var handleArea = new GameObject("Handle Slide Area");
            handleArea.transform.SetParent(sliderGo.transform, false);
            var handleAreaRt = handleArea.AddComponent<RectTransform>();
            handleAreaRt.anchorMin = Vector2.zero;
            handleAreaRt.anchorMax = Vector2.one;
            handleAreaRt.sizeDelta = Vector2.zero;

            var handle = new GameObject("Handle");
            handle.transform.SetParent(handleArea.transform, false);
            var handleRt = handle.AddComponent<RectTransform>();
            handleRt.sizeDelta = new Vector2(28f, 28f);
            var handleImg = handle.AddComponent<Image>();
            handleImg.color = VisionOsGlassStyle.SliderKnobBg;
            handleImg.material = knobMat;

            var slider = sliderGo.AddComponent<Slider>();
            slider.fillRect = fillRt;
            slider.handleRect = handleRt;
            slider.targetGraphic = handleImg;
            slider.minValue = min;
            slider.maxValue = max;
            slider.value = initial;

            valueText = CreateText("Value", row.transform, font, $"{initial:F2}", 20f,
                new Vector2(362f, 0f), new Vector2(140f, 36f), TextAlignmentOptions.MidlineRight);

            return slider;
        }
    }
}
