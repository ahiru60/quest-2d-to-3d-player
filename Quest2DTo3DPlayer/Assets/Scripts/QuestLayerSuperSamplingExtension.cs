using System;
using System.Runtime.InteropServices;
using UnityEngine;
#if XR_COMPOSITION_LAYERS
using Unity.XR.CompositionLayers;
#endif

namespace Quest2DTo3D
{
    /// <summary>
    /// Attaches Meta Quest's XrCompositionLayerSettingsFB struct to an OpenXR CompositionLayer's
    /// native Next pointer chain, activating hardware compositor SuperSampling & Sharpening
    /// during TimeWarp lens distortion (single-pass hardware AA with zero head-motion shimmer).
    /// </summary>
#if XR_COMPOSITION_LAYERS
    [DisallowMultipleComponent]
    public class QuestLayerSuperSamplingExtension : CompositionLayerExtension
    {
        // OpenXR XR_FB_composition_layer_settings specification constants
        private const uint XR_TYPE_COMPOSITION_LAYER_SETTINGS_FB = 1000167000u;

        [Flags]
        public enum LayerSettingsFlags : ulong
        {
            None = 0UL,
            NormalSuperSampling = 0x00000001UL,
            QualitySuperSampling = 0x00000002UL,
            NormalSharpening = 0x00000004UL,
            QualitySharpening = 0x00000008UL,
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XrCompositionLayerSettingsFB
        {
            public uint Type;
            public IntPtr Next;
            public ulong LayerFlags;
        }

        [SerializeField] private bool enableSuperSampling = true;
        [SerializeField] private bool useQualitySuperSampling = true;
        [SerializeField] private bool enableSharpening = true;
        [SerializeField] private bool useQualitySharpening = false;

        private IntPtr _nativeStructPtr = IntPtr.Zero;

        public override ExtensionTarget Target => ExtensionTarget.Layer;

        public bool EnableSuperSampling
        {
            get => enableSuperSampling;
            set
            {
                if (enableSuperSampling == value) return;
                enableSuperSampling = value;
                SyncNativeStruct();
                ReportStateChange?.Invoke();
            }
        }

        public bool EnableSharpening
        {
            get => enableSharpening;
            set
            {
                if (enableSharpening == value) return;
                enableSharpening = value;
                SyncNativeStruct();
                ReportStateChange?.Invoke();
            }
        }

        public override void Awake()
        {
            base.Awake();
            AllocateAndSyncNativeStruct();
        }

        public override void OnEnable()
        {
            AllocateAndSyncNativeStruct();
            base.OnEnable();
        }

        public override void OnDestroy()
        {
            base.OnDestroy();
            FreeNativeStruct();
        }

        public override unsafe void* GetNativeStructPtr()
        {
            if (!QuestCompositionLayerSettingsFeature.IsExtensionAvailable)
                return null;

            AllocateAndSyncNativeStruct();
            if (_nativeStructPtr == IntPtr.Zero)
                return null;

            // Reset Next pointer before OpenXRLayerUtility chains subsequent extensions
            var data = BuildStruct();
            Marshal.StructureToPtr(data, _nativeStructPtr, fDeleteOld: false);
            return (void*)_nativeStructPtr;
        }

        private XrCompositionLayerSettingsFB BuildStruct()
        {
            LayerSettingsFlags flags = LayerSettingsFlags.None;
            if (enableSuperSampling)
                flags |= useQualitySuperSampling ? LayerSettingsFlags.QualitySuperSampling : LayerSettingsFlags.NormalSuperSampling;
            if (enableSharpening)
                flags |= useQualitySharpening ? LayerSettingsFlags.QualitySharpening : LayerSettingsFlags.NormalSharpening;

            return new XrCompositionLayerSettingsFB
            {
                Type = XR_TYPE_COMPOSITION_LAYER_SETTINGS_FB,
                Next = IntPtr.Zero,
                LayerFlags = (ulong)flags
            };
        }

        private void AllocateAndSyncNativeStruct()
        {
            if (_nativeStructPtr == IntPtr.Zero)
                _nativeStructPtr = Marshal.AllocHGlobal(Marshal.SizeOf<XrCompositionLayerSettingsFB>());
            SyncNativeStruct();
        }

        private void SyncNativeStruct()
        {
            if (_nativeStructPtr == IntPtr.Zero)
                return;
            Marshal.StructureToPtr(BuildStruct(), _nativeStructPtr, fDeleteOld: false);
        }

        private void FreeNativeStruct()
        {
            if (_nativeStructPtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_nativeStructPtr);
                _nativeStructPtr = IntPtr.Zero;
            }
        }
    }
#else
    public class QuestLayerSuperSamplingExtension : MonoBehaviour
    {
    }
#endif
}
