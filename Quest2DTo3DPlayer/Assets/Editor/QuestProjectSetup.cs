using System;
using System.IO;
using Unity.InferenceEngine;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.Video;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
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
            PlayerSettings.productName = "Quest 2D-to-3D Player";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "com.quest2dto3d.player");

            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.stereoRenderingPath = StereoRenderingPath.Instancing;
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevelAuto;

            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan, GraphicsDeviceType.OpenGLES3 });
            PlayerSettings.Android.forceSDCardPermission = true;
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

            OpenXRSettings openXrAndroid = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
            if (openXrAndroid != null)
            {
                openXrAndroid.renderMode = OpenXRSettings.RenderMode.SinglePassInstanced;

                var questFeature = openXrAndroid.GetFeature<MetaQuestFeature>();
                if (questFeature != null)
                {
                    questFeature.enabled = true;
                    EditorUtility.SetDirty(questFeature);
                }

                var touchPlus = openXrAndroid.GetFeature<MetaQuestTouchPlusControllerProfile>();
                if (touchPlus != null)
                {
                    touchPlus.enabled = true;
                    EditorUtility.SetDirty(touchPlus);
                }

                var oculusTouch = openXrAndroid.GetFeature<OculusTouchControllerProfile>();
                if (oculusTouch != null)
                {
                    oculusTouch.enabled = true;
                    EditorUtility.SetDirty(oculusTouch);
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
            eventSysGo.AddComponent<StandaloneInputModule>();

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
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.02f, 0.025f, 0.04f, 1f);
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 100f;
            camGo.AddComponent<AudioListener>();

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

            // Curved VR Cinema Screen + 2D-to-3D Pipeline
            var screenGo = new GameObject("CurvedCinemaScreen");
            screenGo.transform.position = new Vector3(0f, 1.85f, 0f);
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

            // World-Space VR Cinema HUD with crisp LegacyRuntime.ttf Text + BoxColliders for Quest controller laser raycasts!
            BuildWorldSpaceHud(controller, depthEstimator, cam);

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
            ModelAsset m160x96 = EnsureFloat16SentisAsset("midas_160x96");
            ModelAsset m224x128 = EnsureFloat16SentisAsset("midas_224x128");
            ModelAsset dav2 = EnsureFloat16SentisAsset("dav2_224x126");

            var so = new SerializedObject(estimator);
            if (m160x96 != null) so.FindProperty("midas160x96Model").objectReferenceValue = m160x96;
            if (m224x128 != null) so.FindProperty("midas224x128Model").objectReferenceValue = m224x128;
            if (dav2 != null) so.FindProperty("dav2_224x126Model").objectReferenceValue = dav2;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void BuildWorldSpaceHud(
            Quest2DTo3DPlayerController playerController,
            DepthEstimator depthEstimator,
            Camera worldCamera)
        {
            Font uiFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            var canvasGo = new GameObject("CinemaHUD_Canvas");
            canvasGo.transform.position = new Vector3(0f, 0.88f, 2.35f);
            canvasGo.transform.rotation = Quaternion.Euler(16f, 0f, 0f);
            canvasGo.transform.localScale = Vector3.one * 0.0018f;

            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = worldCamera;
            canvasGo.AddComponent<CanvasScaler>();
            canvasGo.AddComponent<GraphicRaycaster>();

            var canvasRt = canvasGo.GetComponent<RectTransform>();
            canvasRt.sizeDelta = new Vector2(960f, 300f);

            var bg = canvasGo.AddComponent<Image>();
            bg.color = new Color(0.08f, 0.10f, 0.14f, 0.92f);

            var hud = canvasGo.AddComponent<CinemaHudController>();

            // Status bar
            var statusLabel = CreateText("StatusLabel", canvasGo.transform, uiFont,
                "Quest 2D-to-3D  |  Live 2D Demo  |  MiDaS Small", 24,
                new Vector2(0f, 118f), new Vector2(900f, 38f), TextAnchor.MiddleCenter);

            // Top row buttons (with BoxColliders so Quest laser rays hit them!)
            var playBtn = CreateButton("PlayPauseButton", canvasGo.transform, uiFont, "Play / Pause",
                new Vector2(-340f, 56f), new Vector2(205f, 52f), out _);
            var nextBtn = CreateButton("NextVideoButton", canvasGo.transform, uiFont, "Source: Demo",
                new Vector2(-115f, 56f), new Vector2(215f, 52f), out var sourceLabel);
            var modeBtn = CreateButton("ViewModeButton", canvasGo.transform, uiFont, "Mode: VR 3D",
                new Vector2(115f, 56f), new Vector2(215f, 52f), out var modeLabel);
            var modelBtn = CreateButton("ModelSwitchButton", canvasGo.transform, uiFont, "Model: MiDaS",
                new Vector2(340f, 56f), new Vector2(215f, 52f), out var modelLabel);

            // Sliders (with BoxColliders for smooth trigger drag!)
            var depthSlider = CreateLabeledSlider("DepthStrengthSlider", canvasGo.transform, uiFont, "3D Depth Strength",
                new Vector2(0f, -12f), 0f, 0.06f, 0.032f, out var depthValLabel);
            var convSlider = CreateLabeledSlider("ConvergenceSlider", canvasGo.transform, uiFont, "Convergence",
                new Vector2(0f, -66f), 0f, 1f, 0.5f, out var convValLabel);
            var smoothSlider = CreateLabeledSlider("SmoothingSlider", canvasGo.transform, uiFont, "Temporal Smoothing",
                new Vector2(0f, -120f), 0.05f, 1f, 0.25f, out var smoothValLabel);

            var hudSo = new SerializedObject(hud);
            hudSo.FindProperty("playerController").objectReferenceValue = playerController;
            hudSo.FindProperty("depthEstimator").objectReferenceValue = depthEstimator;
            hudSo.FindProperty("playPauseButton").objectReferenceValue = playBtn;
            hudSo.FindProperty("nextVideoButton").objectReferenceValue = nextBtn;
            hudSo.FindProperty("viewModeButton").objectReferenceValue = modeBtn;
            hudSo.FindProperty("modelSwitchButton").objectReferenceValue = modelBtn;
            hudSo.FindProperty("depthStrengthSlider").objectReferenceValue = depthSlider;
            hudSo.FindProperty("convergenceSlider").objectReferenceValue = convSlider;
            hudSo.FindProperty("smoothingSlider").objectReferenceValue = smoothSlider;
            hudSo.FindProperty("statusLabel").objectReferenceValue = statusLabel;
            hudSo.FindProperty("depthValueLabel").objectReferenceValue = depthValLabel;
            hudSo.FindProperty("convergenceValueLabel").objectReferenceValue = convValLabel;
            hudSo.FindProperty("smoothingValueLabel").objectReferenceValue = smoothValLabel;
            hudSo.FindProperty("viewModeLabel").objectReferenceValue = modeLabel;
            hudSo.FindProperty("modelSwitchLabel").objectReferenceValue = modelLabel;
            hudSo.FindProperty("sourceLabel").objectReferenceValue = sourceLabel;
            hudSo.ApplyModifiedPropertiesWithoutUndo();
        }

        private static Text CreateText(string name, Transform parent, Font font, string text, int fontSize,
            Vector2 anchoredPos, Vector2 size, TextAnchor align)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;
            var uiText = go.AddComponent<Text>();
            uiText.font = font;
            uiText.text = text;
            uiText.fontSize = fontSize;
            uiText.alignment = align;
            uiText.color = new Color(0.95f, 0.97f, 1.0f, 1f);
            uiText.horizontalOverflow = HorizontalWrapMode.Overflow;
            uiText.verticalOverflow = VerticalWrapMode.Overflow;
            return uiText;
        }

        private static Button CreateButton(string name, Transform parent, Font font, string label,
            Vector2 anchoredPos, Vector2 size, out Text labelText)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            var img = go.AddComponent<Image>();
            img.color = new Color(0.18f, 0.28f, 0.44f, 1f);

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;

            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(size.x, size.y, 6f);

            labelText = CreateText("Label", go.transform, font, label, 20, Vector2.zero, size, TextAnchor.MiddleCenter);
            return btn;
        }

        private static Slider CreateLabeledSlider(string name, Transform parent, Font font, string title,
            Vector2 anchoredPos, float min, float max, float initial, out Text valueText)
        {
            var row = new GameObject(name + "_Row");
            row.transform.SetParent(parent, false);
            var rowRt = row.AddComponent<RectTransform>();
            rowRt.anchoredPosition = anchoredPos;
            rowRt.sizeDelta = new Vector2(880f, 44f);

            CreateText("Title", row.transform, font, title, 21, new Vector2(-300f, 0f), new Vector2(250f, 38f), TextAnchor.MiddleLeft);

            var sliderGo = new GameObject(name);
            sliderGo.transform.SetParent(row.transform, false);
            var sliderRt = sliderGo.AddComponent<RectTransform>();
            sliderRt.anchoredPosition = new Vector2(30f, 0f);
            sliderRt.sizeDelta = new Vector2(460f, 34f);

            // Collider for Quest VR controller ray drag
            var col = sliderGo.AddComponent<BoxCollider>();
            col.size = new Vector3(460f, 38f, 8f);

            var bgGo = new GameObject("Background");
            bgGo.transform.SetParent(sliderGo.transform, false);
            var bgRt = bgGo.AddComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0f, 0.3f);
            bgRt.anchorMax = new Vector2(1f, 0.7f);
            bgRt.sizeDelta = Vector2.zero;
            bgGo.AddComponent<Image>().color = new Color(0.24f, 0.28f, 0.36f, 1f);

            var fillArea = new GameObject("Fill Area");
            fillArea.transform.SetParent(sliderGo.transform, false);
            var fillAreaRt = fillArea.AddComponent<RectTransform>();
            fillAreaRt.anchorMin = new Vector2(0f, 0.3f);
            fillAreaRt.anchorMax = new Vector2(1f, 0.7f);
            fillAreaRt.sizeDelta = Vector2.zero;

            var fill = new GameObject("Fill");
            fill.transform.SetParent(fillArea.transform, false);
            var fillRt = fill.AddComponent<RectTransform>();
            fillRt.sizeDelta = Vector2.zero;
            fill.AddComponent<Image>().color = new Color(0.24f, 0.66f, 1.0f, 1f);

            var handleArea = new GameObject("Handle Slide Area");
            handleArea.transform.SetParent(sliderGo.transform, false);
            var handleAreaRt = handleArea.AddComponent<RectTransform>();
            handleAreaRt.anchorMin = Vector2.zero;
            handleAreaRt.anchorMax = Vector2.one;
            handleAreaRt.sizeDelta = Vector2.zero;

            var handle = new GameObject("Handle");
            handle.transform.SetParent(handleArea.transform, false);
            var handleRt = handle.AddComponent<RectTransform>();
            handleRt.sizeDelta = new Vector2(24f, 28f);
            var handleImg = handle.AddComponent<Image>();
            handleImg.color = Color.white;

            var slider = sliderGo.AddComponent<Slider>();
            slider.fillRect = fillRt;
            slider.handleRect = handleRt;
            slider.targetGraphic = handleImg;
            slider.minValue = min;
            slider.maxValue = max;
            slider.value = initial;

            valueText = CreateText("Value", row.transform, font, $"{initial:F2}", 21,
                new Vector2(355f, 0f), new Vector2(110f, 38f), TextAnchor.MiddleRight);

            return slider;
        }
    }
}
