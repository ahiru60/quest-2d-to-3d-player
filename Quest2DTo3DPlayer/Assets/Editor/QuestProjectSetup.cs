using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.Video;

namespace Quest2DTo3D.Editor
{
    /// <summary>
    /// Configures Unity 6 Android/Meta Quest Standalone Player Settings (ARM64, IL2CPP, Vulkan,
    /// Single-Pass Instanced Stereo, Min API 29, Linear Color Space) and builds the VR Cinema scene.
    /// </summary>
    public static class QuestProjectSetup
    {
        private const string ScenePath = "Assets/Scenes/QuestCinema.unity";
        private const string MaterialPath = "Assets/Materials/StereoCinemaScreen.mat";

        [MenuItem("Quest 2D-to-3D/Configure Meta Quest & Build VR Cinema Scene")]
        public static void ConfigureAll()
        {
            ConfigureAndroidQuestSettings();
            BuildQuestCinemaScene();
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[QuestProjectSetup] Meta Quest Standalone settings and QuestCinema scene configured successfully!");
        }

        public static void ConfigureAndroidQuestSettings()
        {
            PlayerSettings.companyName = "Quest2DTo3D";
            PlayerSettings.productName = "Quest 2D-to-3D Player";
            PlayerSettings.SetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.Android, "com.quest2dto3d.player");

            // Meta Quest requires Linear color space, IL2CPP, ARM64, Min API 29+, and Single-Pass Instanced Stereo
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.stereoRenderingPath = StereoRenderingPath.Instancing;
            PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevelAuto;

            // Prefer Vulkan on Quest 2/3 for GPUCompute Inference Engine + URP performance
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan, GraphicsDeviceType.OpenGLES3 });

            // Allow reading local video files from Quest /sdcard/Movies
            PlayerSettings.Android.forceSDCardPermission = true;

            Debug.Log("[QuestProjectSetup] Configured Android PlayerSettings for Meta Quest (ARM64, IL2CPP, Vulkan, Linear, Single-Pass Instanced).");
        }

        public static void BuildQuestCinemaScene()
        {
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Scenes"));
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Materials"));
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Models"));

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Dark theater environment
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.06f, 0.06f, 0.08f, 1f);
            RenderSettings.skybox = null;

            // XR Origin / Viewer Rig
            var xrOrigin = new GameObject("XR Origin (Quest)");
            var cameraOffset = new GameObject("Camera Offset");
            cameraOffset.transform.SetParent(xrOrigin.transform, false);
            cameraOffset.transform.localPosition = new Vector3(0f, 1.35f, 0f); // Seated cinema height

            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(cameraOffset.transform, false);
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.02f, 0.02f, 0.03f, 1f);
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 100f;
            camGo.AddComponent<AudioListener>();

            // Add InputSystem TrackedPoseDriver for 6DoF Quest head tracking if available
            var tpdType = System.Type.GetType("UnityEngine.InputSystem.XR.TrackedPoseDriver, Unity.InputSystem");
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
            screenGo.transform.position = new Vector3(0f, 1.55f, 0f);
            var screenMesh = screenGo.AddComponent<CurvedCinemaScreen>();
            screenMesh.RebuildMesh();

            var renderer = screenGo.GetComponent<MeshRenderer>();
            if (stereoMat != null)
                renderer.sharedMaterial = stereoMat;

            var videoPlayer = screenGo.AddComponent<VideoPlayer>();
            videoPlayer.audioOutputMode = VideoAudioOutputMode.Direct;
            screenGo.AddComponent<DepthEstimator>();
            screenGo.AddComponent<TemporalDepthFilter>();
            var controller = screenGo.AddComponent<Quest2DTo3DPlayerController>();

            // Wire serialized fields cleanly
            var so = new SerializedObject(controller);
            so.FindProperty("screenRenderer").objectReferenceValue = renderer;
            so.FindProperty("stereoMaterial").objectReferenceValue = stereoMat;
            so.ApplyModifiedPropertiesWithoutUndo();

            EditorSceneManager.SaveScene(scene, ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };

            Debug.Log($"[QuestProjectSetup] Saved VR Cinema scene to {ScenePath} and added to Build Settings.");
        }
    }
}
