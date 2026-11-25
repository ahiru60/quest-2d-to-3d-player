using System;
using System.IO;
using System.Linq;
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
using UnityEngine.XR.OpenXR.Features.Interactions;
using UnityEngine.XR.OpenXR.Features.MetaQuestSupport;

namespace Quest2DTo3D.Editor
{
    /// <summary>
    /// Configures Unity 6 Android/Meta Quest Standalone Player Settings (ARM64, IL2CPP, Vulkan,
    /// OpenXR + Meta Quest Support, Single-Pass Instanced Stereo, Min API 29, Linear Color Space),
    /// builds the VR Cinema scene with World-Space HUD, wires ONNX depth models, and builds the Quest APK.
    /// </summary>
    public static class QuestProjectSetup
    {
        private const string ScenePath = "Assets/Scenes/QuestCinema.unity";
        private const string MaterialPath = "Assets/Materials/StereoCinemaScreen.mat";
        private const string MidasFp16Path = "Assets/Models/midas_small_256_fp16.onnx";
        private const string MidasFp32Path = "Assets/Models/midas_small_256.onnx";
        private const string Da2Fp16Path = "Assets/Models/depth_anything_v2_small_280_fp16.onnx";
        private const string Da2Fp32Path = "Assets/Models/depth_anything_v2_small_280.onnx";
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

            // Ensure Android is active build target
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
            {
                EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);
            }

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

            // Meta Quest Standalone requirements
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.stereoRenderingPath = StereoRenderingPath.Instancing;
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevelAuto;

            // Vulkan preferred for Quest GPUCompute Inference + URP Single-Pass Instanced
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan, GraphicsDeviceType.OpenGLES3 });

            // Allow reading local video files from /sdcard/Movies
            PlayerSettings.Android.forceSDCardPermission = true;

            Debug.Log("[QuestProjectSetup] Configured Android PlayerSettings for Meta Quest (ARM64, IL2CPP, Vulkan, Linear, Single-Pass Instanced).");
        }

        public static void ConfigureAndroidOpenXR()
        {
            // 1. Ensure XRGeneralSettingsPerBuildTarget exists and enable OpenXRLoader for Android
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
                {
                    perTarget.CreateDefaultManagerSettingsForBuildTarget(BuildTargetGroup.Android);
                }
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

            // 2. Configure OpenXR Android render mode + Meta Quest Support + Touch Controller profiles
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

            Debug.Log("[QuestProjectSetup] Enabled Android OpenXR Loader, Single-Pass Instanced Stereo, Meta Quest Support, and Quest Touch controller profiles.");
        }

        public static void BuildQuestCinemaScene()
        {
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Scenes"));
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Materials"));
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Models"));

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Dark cinema ambient lighting
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.06f, 0.06f, 0.08f, 1f);
            RenderSettings.skybox = null;

            // EventSystem for VR / Editor UI interaction
            var eventSysGo = new GameObject("EventSystem");
            eventSysGo.AddComponent<EventSystem>();
            var inputUiType = Type.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem");
            if (inputUiType != null)
                eventSysGo.AddComponent(inputUiType);
            else
                eventSysGo.AddComponent<StandaloneInputModule>();

            // XR Origin / Viewer Rig
            var xrOrigin = new GameObject("XR Origin (Quest)");
            var cameraOffset = new GameObject("Camera Offset");
            cameraOffset.transform.SetParent(xrOrigin.transform, false);
            cameraOffset.transform.localPosition = new Vector3(0f, 1.35f, 0f);

            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(cameraOffset.transform, false);
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.02f, 0.02f, 0.03f, 1f);
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 100f;
            camGo.AddComponent<AudioListener>();

            var tpdType = Type.GetType("UnityEngine.InputSystem.XR.TrackedPoseDriver, Unity.InputSystem");
            if (tpdType != null)
                camGo.AddComponent(tpdType);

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
            screenGo.transform.position = new Vector3(0f, 1.65f, 0f);
            var screenMesh = screenGo.AddComponent<CurvedCinemaScreen>();
            screenMesh.RebuildMesh();

            var renderer = screenGo.GetComponent<MeshRenderer>();
            if (stereoMat != null)
                renderer.sharedMaterial = stereoMat;

            var videoPlayer = screenGo.AddComponent<VideoPlayer>();
            videoPlayer.audioOutputMode = VideoAudioOutputMode.Direct;

            var depthEstimator = screenGo.AddComponent<DepthEstimator>();
            WireOnnxModels(depthEstimator);

            screenGo.AddComponent<TemporalDepthFilter>();
            var controller = screenGo.AddComponent<Quest2DTo3DPlayerController>();

            var so = new SerializedObject(controller);
            so.FindProperty("screenRenderer").objectReferenceValue = renderer;
            so.FindProperty("stereoMaterial").objectReferenceValue = stereoMat;
            so.ApplyModifiedPropertiesWithoutUndo();

            // World-Space VR Cinema HUD positioned comfortably below the screen
            BuildWorldSpaceHud(controller, depthEstimator, cam);

            EditorSceneManager.SaveScene(scene, ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };

            Debug.Log($"[QuestProjectSetup] Saved VR Cinema scene (with HUD & ONNX wiring) to {ScenePath}.");
        }

        private static void WireOnnxModels(DepthEstimator estimator)
        {
            ModelAsset midas = AssetDatabase.LoadAssetAtPath<ModelAsset>(MidasFp16Path)
                               ?? AssetDatabase.LoadAssetAtPath<ModelAsset>(MidasFp32Path);
            ModelAsset da2 = AssetDatabase.LoadAssetAtPath<ModelAsset>(Da2Fp16Path)
                             ?? AssetDatabase.LoadAssetAtPath<ModelAsset>(Da2Fp32Path);

            var so = new SerializedObject(estimator);
            if (midas != null)
            {
                so.FindProperty("midasSmallModel").objectReferenceValue = midas;
                Debug.Log($"[QuestProjectSetup] Wired MiDaS Small ONNX model: {AssetDatabase.GetAssetPath(midas)}");
            }
            if (da2 != null)
            {
                so.FindProperty("depthAnythingV2SmallModel").objectReferenceValue = da2;
                Debug.Log($"[QuestProjectSetup] Wired Depth Anything V2 Small ONNX model: {AssetDatabase.GetAssetPath(da2)}");
            }
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void BuildWorldSpaceHud(
            Quest2DTo3DPlayerController playerController,
            DepthEstimator depthEstimator,
            Camera worldCamera)
        {
            var canvasGo = new GameObject("CinemaHUD_Canvas");
            canvasGo.transform.position = new Vector3(0f, 0.72f, 2.4f);
            canvasGo.transform.rotation = Quaternion.Euler(14f, 0f, 0f);
            canvasGo.transform.localScale = Vector3.one * 0.0018f;

            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = worldCamera;
            canvasGo.AddComponent<CanvasScaler>();
            canvasGo.AddComponent<GraphicRaycaster>();

            var canvasRt = canvasGo.GetComponent<RectTransform>();
            canvasRt.sizeDelta = new Vector2(880f, 280f);

            // Translucent dark glass background
            var bg = canvasGo.AddComponent<Image>();
            bg.color = new Color(0.07f, 0.08f, 0.11f, 0.88f);

            var hud = canvasGo.AddComponent<CinemaHudController>();

            // Status bar
            var statusLabel = CreateText("StatusLabel", canvasGo.transform, "Quest 2D-to-3D  |  Ready", 24,
                new Vector2(0f, 108f), new Vector2(820f, 36f), TextAlignmentOptions.Center);

            // Top row buttons: Play/Pause, View Mode, Model Switcher
            var playBtn = CreateButton("PlayPauseButton", canvasGo.transform, "Play / Pause",
                new Vector2(-270f, 52f), new Vector2(230f, 48f), out _);
            var modeBtn = CreateButton("ViewModeButton", canvasGo.transform, "Mode: VR Stereo",
                new Vector2(0f, 52f), new Vector2(250f, 48f), out var modeLabel);
            var modelBtn = CreateButton("ModelSwitchButton", canvasGo.transform, "Model: MiDaS Small",
                new Vector2(275f, 52f), new Vector2(250f, 48f), out var modelLabel);

            // Sliders: 3D Depth Strength, Convergence, Temporal Smoothing
            var depthSlider = CreateLabeledSlider("DepthStrengthSlider", canvasGo.transform, "3D Depth Strength",
                new Vector2(0f, -12f), 0f, 0.06f, 0.025f, out var depthValLabel);
            var convSlider = CreateLabeledSlider("ConvergenceSlider", canvasGo.transform, "Convergence",
                new Vector2(0f, -62f), 0f, 1f, 0.5f, out var convValLabel);
            var smoothSlider = CreateLabeledSlider("SmoothingSlider", canvasGo.transform, "Temporal Smoothing",
                new Vector2(0f, -112f), 0.05f, 1f, 0.25f, out var smoothValLabel);

            var hudSo = new SerializedObject(hud);
            hudSo.FindProperty("playerController").objectReferenceValue = playerController;
            hudSo.FindProperty("depthEstimator").objectReferenceValue = depthEstimator;
            hudSo.FindProperty("playPauseButton").objectReferenceValue = playBtn;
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
            hudSo.ApplyModifiedPropertiesWithoutUndo();
        }

        private static TMP_Text CreateText(string name, Transform parent, string text, float fontSize,
            Vector2 anchoredPos, Vector2 size, TextAlignmentOptions align)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;
            var tmp = go.AddComponent<TextMeshProUGUI>();
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.alignment = align;
            tmp.color = new Color(0.92f, 0.94f, 0.98f, 1f);
            return tmp;
        }

        private static Button CreateButton(string name, Transform parent, string label,
            Vector2 anchoredPos, Vector2 size, out TMP_Text labelTmp)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            var img = go.AddComponent<Image>();
            img.color = new Color(0.18f, 0.24f, 0.36f, 1f);

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;

            labelTmp = CreateText("Label", go.transform, label, 20, Vector2.zero, size, TextAlignmentOptions.Center);
            return btn;
        }

        private static Slider CreateLabeledSlider(string name, Transform parent, string title,
            Vector2 anchoredPos, float min, float max, float initial, out TMP_Text valueTmp)
        {
            var row = new GameObject(name + "_Row");
            row.transform.SetParent(parent, false);
            var rowRt = row.AddComponent<RectTransform>();
            rowRt.anchoredPosition = anchoredPos;
            rowRt.sizeDelta = new Vector2(820f, 38f);

            CreateText("Title", row.transform, title, 20, new Vector2(-280f, 0f), new Vector2(240f, 34f), TextAlignmentOptions.Left);

            var sliderGo = new GameObject(name);
            sliderGo.transform.SetParent(row.transform, false);
            var sliderRt = sliderGo.AddComponent<RectTransform>();
            sliderRt.anchoredPosition = new Vector2(30f, 0f);
            sliderRt.sizeDelta = new Vector2(440f, 24f);

            var bgGo = new GameObject("Background");
            bgGo.transform.SetParent(sliderGo.transform, false);
            var bgRt = bgGo.AddComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0f, 0.25f);
            bgRt.anchorMax = new Vector2(1f, 0.75f);
            bgRt.sizeDelta = Vector2.zero;
            bgGo.AddComponent<Image>().color = new Color(0.22f, 0.25f, 0.32f, 1f);

            var fillArea = new GameObject("Fill Area");
            fillArea.transform.SetParent(sliderGo.transform, false);
            var fillAreaRt = fillArea.AddComponent<RectTransform>();
            fillAreaRt.anchorMin = new Vector2(0f, 0.25f);
            fillAreaRt.anchorMax = new Vector2(1f, 0.75f);
            fillAreaRt.sizeDelta = Vector2.zero;

            var fill = new GameObject("Fill");
            fill.transform.SetParent(fillArea.transform, false);
            var fillRt = fill.AddComponent<RectTransform>();
            fillRt.sizeDelta = Vector2.zero;
            fill.AddComponent<Image>().color = new Color(0.24f, 0.62f, 0.98f, 1f);

            var handleArea = new GameObject("Handle Slide Area");
            handleArea.transform.SetParent(sliderGo.transform, false);
            var handleAreaRt = handleArea.AddComponent<RectTransform>();
            handleAreaRt.anchorMin = Vector2.zero;
            handleAreaRt.anchorMax = Vector2.one;
            handleAreaRt.sizeDelta = Vector2.zero;

            var handle = new GameObject("Handle");
            handle.transform.SetParent(handleArea.transform, false);
            var handleRt = handle.AddComponent<RectTransform>();
            handleRt.sizeDelta = new Vector2(22f, 22f);
            var handleImg = handle.AddComponent<Image>();
            handleImg.color = Color.white;

            var slider = sliderGo.AddComponent<Slider>();
            slider.fillRect = fillRt;
            slider.handleRect = handleRt;
            slider.targetGraphic = handleImg;
            slider.minValue = min;
            slider.maxValue = max;
            slider.value = initial;

            valueTmp = CreateText("Value", row.transform, $"{initial:F2}", 20,
                new Vector2(330f, 0f), new Vector2(110f, 34f), TextAlignmentOptions.Right);

            return slider;
        }
    }
}
