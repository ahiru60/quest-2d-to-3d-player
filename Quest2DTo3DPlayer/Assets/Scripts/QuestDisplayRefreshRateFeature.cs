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

        [SerializeField, Range(72f, 120f)]
        private float preferredRefreshRate = 90f;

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
                XrPerformanceSettingsFeature.SetPerformanceLevelHint(PerformanceDomain.Cpu, PerformanceLevelHint.SustainedHigh);
                XrPerformanceSettingsFeature.SetPerformanceLevelHint(PerformanceDomain.Gpu, PerformanceLevelHint.SustainedHigh);
                Debug.Log("[QuestDisplayRefreshRate] Requested OpenXR SustainedHigh CPU & GPU performance levels.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[QuestDisplayRefreshRate] Could not set OpenXR performance levels: {ex.Message}");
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
        /// Automatically matches Quest display refresh rate to a rock-steady cadence for video playback
        /// without exceeding the Adreno GPU frame budget:
        ///   - When 3D AI depth is active on Quest: prefers 72 Hz (13.9 ms GPU budget, exact 3:1 for 24p,
        ///     rock-solid with zero SpaceWarp 90↔45 Hz drops!) unless 30p video explicitly stays well under 90 Hz.
        ///   - Idle / Menu / 2D Flat -> 90 Hz for crisp UI smoothness.
        /// </summary>
        public void RequestRefreshRateForVideoFps(float videoFps, bool is3DActive = false)
        {
            float targetHz = 90f;
            if (is3DActive)
            {
                // 72 Hz gives +25% GPU headroom (13.9 ms vs 11.1 ms) so 4x MSAA + Beach + 3D AI Depth
                // stays locked with ZERO Meta SpaceWarp 90↔45 Hz judder!
                targetHz = 72f;
            }
            else if (videoFps >= 22f && videoFps <= 25.5f)
            {
                targetHz = 72f;
            }
            else if (videoFps >= 28f && videoFps <= 62f)
            {
                targetHz = 90f;
            }

            if (Mathf.Abs(ActiveTargetRefreshRate - targetHz) > 1f)
                RequestRefreshRate(targetHz);
        }

        /// <summary>
        /// Requests the closest supported Quest display refresh rate <= targetHz (e.g. 90 Hz on Quest 2/3/3S).
        /// </summary>
        public bool RequestRefreshRate(float targetHz)
        {
            preferredRefreshRate = Mathf.Clamp(targetHz, 60f, 120f);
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
