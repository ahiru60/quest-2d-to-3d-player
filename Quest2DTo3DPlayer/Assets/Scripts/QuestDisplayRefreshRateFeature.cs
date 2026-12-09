using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
using UnityEngine.XR.OpenXR.Features.Extensions.PerformanceSettings;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.XR.OpenXR.Features;
#endif

namespace Quest2DTo3D
{
    /// <summary>
    /// Lightweight OpenXR feature requesting XR_FB_display_refresh_rate on Meta Quest
    /// so the headset runs at a calm, flicker-free 90 Hz (falling back gracefully to the
    /// highest supported refresh rate <= targetRefreshRate on Quest 1 / unsupported runtimes).
    /// </summary>
#if UNITY_EDITOR
    [OpenXRFeature(
        UiName = "Quest Display Refresh Rate (90 Hz)",
        BuildTargetGroups = new[] { BuildTargetGroup.Android },
        Company = "Quest2DTo3D",
        Desc = "Requests 90 Hz display refresh rate via XR_FB_display_refresh_rate to reduce flicker and eye fatigue on Meta Quest.",
        OpenxrExtensionStrings = ExtensionName,
        Version = "1.0.0",
        FeatureId = FeatureId)]
#endif
    public class QuestDisplayRefreshRateFeature : OpenXRFeature
    {
        public const string FeatureId = "com.quest2dto3d.openxr.displayrefreshrate";
        public const string ExtensionName = "XR_FB_display_refresh_rate";

        public static QuestDisplayRefreshRateFeature Instance { get; private set; }

        [SerializeField, Range(60f, 90f)]
        private float preferredRefreshRate = 72f;

        public float ActiveTargetRefreshRate { get; private set; } = 72f;
        public bool IsExtensionAvailable { get; private set; }

        private ulong _xrInstance;
        private ulong _xrSession;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int XrGetInstanceProcAddrDelegate(ulong instance, [MarshalAs(UnmanagedType.LPStr)] string name, out IntPtr function);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int XrEnumerateDisplayRefreshRatesFBDelegate(ulong session, uint rateCapacityInput, out uint rateCountOutput, [Out] float[] rates);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int XrRequestDisplayRefreshRateFBDelegate(ulong session, float displayRefreshRate);

        private XrEnumerateDisplayRefreshRatesFBDelegate _enumerateRates;
        private XrRequestDisplayRefreshRateFBDelegate _requestRate;

        protected override bool OnInstanceCreate(ulong xrInstance)
        {
            Instance = this;
            _xrInstance = xrInstance;
            IsExtensionAvailable = OpenXRRuntime.IsExtensionEnabled(ExtensionName);
            if (!IsExtensionAvailable)
                return true;

            try
            {
                IntPtr getProcPtr = xrGetInstanceProcAddr;
                if (getProcPtr == IntPtr.Zero)
                    return true;

                var getProc = Marshal.GetDelegateForFunctionPointer<XrGetInstanceProcAddrDelegate>(getProcPtr);

                if (getProc(xrInstance, "xrEnumerateDisplayRefreshRatesFB", out IntPtr enumPtr) == 0 && enumPtr != IntPtr.Zero)
                    _enumerateRates = Marshal.GetDelegateForFunctionPointer<XrEnumerateDisplayRefreshRatesFBDelegate>(enumPtr);

                if (getProc(xrInstance, "xrRequestDisplayRefreshRateFB", out IntPtr reqPtr) == 0 && reqPtr != IntPtr.Zero)
                    _requestRate = Marshal.GetDelegateForFunctionPointer<XrRequestDisplayRefreshRateFBDelegate>(reqPtr);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[QuestDisplayRefreshRate] Could not bind XR_FB_display_refresh_rate functions: {ex.Message}");
                IsExtensionAvailable = false;
            }

            return true;
        }

        protected override void OnSessionBegin(ulong xrSession)
        {
            _xrSession = xrSession;
            RequestRefreshRate(preferredRefreshRate);
            RequestHighPerformanceLevels();
        }

        private void RequestHighPerformanceLevels()
        {
            try
            {
                XrPerformanceSettingsFeature.SetPerformanceLevelHint(PerformanceDomain.Cpu, PerformanceLevelHint.Boost);
                XrPerformanceSettingsFeature.SetPerformanceLevelHint(PerformanceDomain.Gpu, PerformanceLevelHint.Boost);
                Debug.Log("[QuestDisplayRefreshRate] Requested OpenXR Boost CPU & GPU performance levels.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[QuestDisplayRefreshRate] Boost performance hint failed ({ex.Message}); falling back to SustainedHigh.");
                try
                {
                    XrPerformanceSettingsFeature.SetPerformanceLevelHint(PerformanceDomain.Cpu, PerformanceLevelHint.SustainedHigh);
                    XrPerformanceSettingsFeature.SetPerformanceLevelHint(PerformanceDomain.Gpu, PerformanceLevelHint.SustainedHigh);
                }
                catch { }
            }
        }

        protected override void OnSessionEnd(ulong xrSession)
        {
            _xrSession = 0;
        }

        protected override void OnInstanceDestroy(ulong xrInstance)
        {
            if (Instance == this)
                Instance = null;
            _xrInstance = 0;
            _xrSession = 0;
            _enumerateRates = null;
            _requestRate = null;
            IsExtensionAvailable = false;
        }

        /// <summary>
        /// Targets a steady 72 Hz (13.88 ms GPU budget) on Meta Quest for Cinema Lounge, Beach, and video playback.
        /// Running 90 Hz (11.11 ms) alongside 1.37x 4x MSAA + dual OpenXR underlay layers + AI depth causes
        /// GPU deadline misses that trigger Quest ASW reprojection artifacts on the theater walls/floor.
        /// 72 Hz gives +25% GPU headroom, exact 3:1 cadence for 24 fps films, and silky-locked 72 FPS!
        /// </summary>
        public void RequestRefreshRateForVideoFps(float videoFps, bool is3DActive = false)
        {
            const float targetHz = 72f;

            if (Mathf.Abs(ActiveTargetRefreshRate - targetHz) > 1f)
                RequestRefreshRate(targetHz);
        }

        /// <summary>
        /// Requests the closest supported Quest display refresh rate <= targetHz (capped at 90 Hz max).
        /// </summary>
        public bool RequestRefreshRate(float targetHz)
        {
            preferredRefreshRate = Mathf.Clamp(targetHz, 60f, 90f);
            if (!IsExtensionAvailable || _xrSession == 0 || _requestRate == null)
                return false;

            try
            {
                float chosenHz = preferredRefreshRate;

                if (_enumerateRates != null && _enumerateRates(_xrSession, 0, out uint count, null) == 0 && count > 0)
                {
                    float[] supported = new float[count];
                    if (_enumerateRates(_xrSession, count, out count, supported) == 0 && count > 0)
                    {
                        float bestUnderOrEqual = 0f;
                        float closestOverall = supported[0];
                        float bestDiff = Mathf.Abs(supported[0] - preferredRefreshRate);

                        for (int i = 0; i < count; i++)
                        {
                            float r = supported[i];
                            if (r <= preferredRefreshRate + 0.5f && r > bestUnderOrEqual)
                                bestUnderOrEqual = r;

                            float diff = Mathf.Abs(r - preferredRefreshRate);
                            if (diff < bestDiff)
                            {
                                bestDiff = diff;
                                closestOverall = r;
                            }
                        }

                        chosenHz = bestUnderOrEqual > 1f ? bestUnderOrEqual : closestOverall;
                    }
                }

                int res = _requestRate(_xrSession, chosenHz);
                if (res >= 0)
                {
                    ActiveTargetRefreshRate = chosenHz;
                    Application.targetFrameRate = Mathf.RoundToInt(chosenHz);
                    Debug.Log($"[QuestDisplayRefreshRate] Requested Meta Quest display refresh rate: {chosenHz:F0} Hz.");
                    return true;
                }

                Debug.LogWarning($"[QuestDisplayRefreshRate] xrRequestDisplayRefreshRateFB({chosenHz:F0}) returned {res}.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[QuestDisplayRefreshRate] Failed to request refresh rate: {ex.Message}");
            }

            return false;
        }
    }
}
