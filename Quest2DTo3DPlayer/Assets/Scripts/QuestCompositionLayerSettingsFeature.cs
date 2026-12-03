using UnityEngine;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.XR.OpenXR.Features;
#endif

namespace Quest2DTo3D
{
    /// <summary>
    /// OpenXR Feature requesting XR_FB_composition_layer_settings on Meta Quest.
    /// Enables hardware compositor SuperSampling & Sharpening on Quad/Cylinder video layers
    /// for zero-flicker, single-pass TimeWarp video clarity (matching NEX 3D / 4XVR / Skybox).
    /// </summary>
#if UNITY_EDITOR
    [OpenXRFeature(
        UiName = "Quest Composition Layer Settings (SuperSampling & Sharpening)",
        BuildTargetGroups = new[] { BuildTargetGroup.Android },
        Company = "Quest2DTo3D",
        Desc = "Requests XR_FB_composition_layer_settings on Meta Quest so video/UI composition layers use hardware SuperSampling and Sharpening with zero shimmer.",
        OpenxrExtensionStrings = ExtensionName,
        Version = "1.0.0",
        FeatureId = FeatureId)]
#endif
    public class QuestCompositionLayerSettingsFeature : OpenXRFeature
    {
        public const string FeatureId = "com.quest2dto3d.openxr.compositionlayersettings";
        public const string ExtensionName = "XR_FB_composition_layer_settings";

        public static QuestCompositionLayerSettingsFeature Instance { get; private set; }
        public static bool IsExtensionAvailable { get; private set; }

        protected override bool OnInstanceCreate(ulong xrInstance)
        {
            Instance = this;
            IsExtensionAvailable = OpenXRRuntime.IsExtensionEnabled(ExtensionName);
            Debug.Log($"[QuestLayerSettings] {ExtensionName} enabled={IsExtensionAvailable}");
            return true;
        }

        protected override void OnInstanceDestroy(ulong xrInstance)
        {
            if (Instance == this)
                Instance = null;
            IsExtensionAvailable = false;
        }
    }
}
