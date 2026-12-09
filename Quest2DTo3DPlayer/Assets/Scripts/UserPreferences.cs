using UnityEngine;

namespace Quest2DTo3D
{
    /// <summary>
    /// Lightweight persistent user preferences store backed by Unity PlayerPrefs (Android SharedPreferences on Quest).
    /// Saves sun height, sun angle, cloud coverage, environment mode, 3D stereo settings, and screen geometry
    /// with debounced disk flushes so dragging VR sliders never drops frames.
    /// </summary>
    public static class UserPreferences
    {
        private const string Prefix = "Q2D3D_";

        private const string KeySunElevation = Prefix + "SunElevation";
        private const string KeySunAzimuth = Prefix + "SunAzimuth";
        private const string KeyCloudCoverage = Prefix + "CloudCoverage";
        private const string KeyBeachEnabled = Prefix + "BeachEnabled";

        private const string KeyDepthStrength = Prefix + "DepthStrength";
        private const string KeyConvergence = Prefix + "Convergence";
        private const string KeyAutoDepthStrength = Prefix + "AutoDepthStrength";
        private const string KeyAutoConvergence = Prefix + "AutoConvergence";
        private const string KeyHandheldSmoothing = Prefix + "HandheldSmoothing";
        private const string KeyPrefer3D = Prefix + "Prefer3D";

        private const string KeyScreenCurvature = Prefix + "ScreenCurvature";
        private const string KeyScreenScale = Prefix + "ScreenScale";
        private const string KeyScreenDistance = Prefix + "ScreenDistance";

        private const string KeyEnvironmentVolume = Prefix + "EnvironmentVolume";
        private const string KeySpatialSoundEnabled = Prefix + "SpatialSoundEnabled";
        private const string KeyLoungeMusicEnabled = Prefix + "LoungeMusicEnabled";
        private const string KeyVrEyeResolutionScale = Prefix + "VrEyeResolutionScale";

        private const float FlushDelaySeconds = 0.45f;

        private static bool _dirty;
        private static float _nextFlushUnscaledTime;

        // ==================== Beach / Sun Environment ====================

        public static bool TryGetSunElevation(out float value) => TryGetFloat(KeySunElevation, -18f, 75f, out value);
        public static void SetSunElevation(float value) => SetFloat(KeySunElevation, Mathf.Clamp(value, -18f, 75f));

        public static bool TryGetSunAzimuth(out float value) => TryGetFloat(KeySunAzimuth, -180f, 180f, out value);
        public static void SetSunAzimuth(float value) => SetFloat(KeySunAzimuth, Mathf.Clamp(value, -180f, 180f));

        public static bool TryGetCloudCoverage(out float value) => TryGetFloat(KeyCloudCoverage, 0f, 1f, out value);
        public static void SetCloudCoverage(float value) => SetFloat(KeyCloudCoverage, Mathf.Clamp01(value));

        public static bool TryGetBeachEnabled(out bool value) => TryGetBool(KeyBeachEnabled, out value);
        public static void SetBeachEnabled(bool value) => SetBool(KeyBeachEnabled, value);

        public static void ClearBeachEnvironment()
        {
            bool changed = false;
            if (PlayerPrefs.HasKey(KeySunElevation)) { PlayerPrefs.DeleteKey(KeySunElevation); changed = true; }
            if (PlayerPrefs.HasKey(KeySunAzimuth)) { PlayerPrefs.DeleteKey(KeySunAzimuth); changed = true; }
            if (PlayerPrefs.HasKey(KeyCloudCoverage)) { PlayerPrefs.DeleteKey(KeyCloudCoverage); changed = true; }
            if (PlayerPrefs.HasKey(KeyBeachEnabled)) { PlayerPrefs.DeleteKey(KeyBeachEnabled); changed = true; }
            if (changed)
                MarkDirty();
        }

        // ==================== 3D Stereo Settings ====================

        public static bool TryGetDepthStrength(out float value) => TryGetFloat(KeyDepthStrength, 0f, 0.08f, out value);
        public static void SetDepthStrength(float value) => SetFloat(KeyDepthStrength, Mathf.Clamp(value, 0f, 0.08f));

        public static bool TryGetConvergence(out float value) => TryGetFloat(KeyConvergence, 0f, 1f, out value);
        public static void SetConvergence(float value) => SetFloat(KeyConvergence, Mathf.Clamp01(value));

        public static bool TryGetAutoDepthStrength(out bool value) => TryGetBool(KeyAutoDepthStrength, out value);
        public static void SetAutoDepthStrength(bool value) => SetBool(KeyAutoDepthStrength, value);

        public static bool TryGetAutoConvergence(out bool value) => TryGetBool(KeyAutoConvergence, out value);
        public static void SetAutoConvergence(bool value) => SetBool(KeyAutoConvergence, value);

        public static bool TryGetHandheldSmoothing(out bool value) => TryGetBool(KeyHandheldSmoothing, out value);
        public static void SetHandheldSmoothing(bool value) => SetBool(KeyHandheldSmoothing, value);

        public static bool TryGetPrefer3D(out bool value) => TryGetBool(KeyPrefer3D, out value);
        public static void SetPrefer3D(bool value) => SetBool(KeyPrefer3D, value);

        // ==================== Screen Geometry ====================

        public static bool TryGetScreenCurvature(out float value) => TryGetFloat(KeyScreenCurvature, 0f, 1f, out value);
        public static void SetScreenCurvature(float value) => SetFloat(KeyScreenCurvature, Mathf.Clamp01(value));

        public static bool TryGetScreenScale(out float value) => TryGetFloat(KeyScreenScale, 0.3f, 10f, out value);
        public static void SetScreenScale(float value) => SetFloat(KeyScreenScale, Mathf.Clamp(value, 0.3f, 10f));

        public static bool TryGetScreenDistance(out float value) => TryGetFloat(KeyScreenDistance, 1.0f, 80f, out value);
        public static void SetScreenDistance(float value) => SetFloat(KeyScreenDistance, Mathf.Clamp(value, 1.0f, 80f));

        // ==================== Audio & Spatial Sound ====================

        public static bool TryGetEnvironmentVolume(out float value) => TryGetFloat(KeyEnvironmentVolume, 0f, 1f, out value);
        public static void SetEnvironmentVolume(float value) => SetFloat(KeyEnvironmentVolume, Mathf.Clamp01(value));

        public static bool TryGetSpatialSoundEnabled(out bool value) => TryGetBool(KeySpatialSoundEnabled, out value);
        public static void SetSpatialSoundEnabled(bool value) => SetBool(KeySpatialSoundEnabled, value);

        public static bool TryGetLoungeMusicEnabled(out bool value) => TryGetBool(KeyLoungeMusicEnabled, out value);
        public static void SetLoungeMusicEnabled(bool value) => SetBool(KeyLoungeMusicEnabled, value);

        // ==================== VR Display Upscaling ====================

        public static bool TryGetVrEyeResolutionScale(out float value) => TryGetFloat(KeyVrEyeResolutionScale, 0.85f, 1.50f, out value);
        public static void SetVrEyeResolutionScale(float value) => SetFloat(KeyVrEyeResolutionScale, Mathf.Clamp(value, 0.85f, 1.50f));

        // ==================== Custom Browser Bookmarks (9 Persistent Slots) ====================

        public const int CustomBookmarkSlotCount = 9;
        private const string KeyCustomBookmarkLabelPrefix = Prefix + "CustomBmLabel_";
        private const string KeyCustomBookmarkUrlPrefix = Prefix + "CustomBmUrl_";

        public static bool TryGetCustomBookmark(int slotIndex, out string label, out string url)
        {
            label = null;
            url = null;
            if (slotIndex < 0 || slotIndex >= CustomBookmarkSlotCount)
                return false;

            string urlKey = KeyCustomBookmarkUrlPrefix + slotIndex;
            if (!PlayerPrefs.HasKey(urlKey))
                return false;

            url = PlayerPrefs.GetString(urlKey, "");
            if (string.IsNullOrWhiteSpace(url))
                return false;

            string labelKey = KeyCustomBookmarkLabelPrefix + slotIndex;
            label = PlayerPrefs.GetString(labelKey, "");
            return true;
        }

        public static void SetCustomBookmark(int slotIndex, string label, string url)
        {
            if (slotIndex < 0 || slotIndex >= CustomBookmarkSlotCount)
                return;
            if (string.IsNullOrWhiteSpace(url))
            {
                ClearCustomBookmark(slotIndex);
                return;
            }

            PlayerPrefs.SetString(KeyCustomBookmarkLabelPrefix + slotIndex, label ?? "");
            PlayerPrefs.SetString(KeyCustomBookmarkUrlPrefix + slotIndex, url.Trim());
            MarkDirty();
            PlayerPrefs.Save();
        }

        public static void ClearCustomBookmark(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= CustomBookmarkSlotCount)
                return;

            string labelKey = KeyCustomBookmarkLabelPrefix + slotIndex;
            string urlKey = KeyCustomBookmarkUrlPrefix + slotIndex;
            bool changed = false;
            if (PlayerPrefs.HasKey(labelKey)) { PlayerPrefs.DeleteKey(labelKey); changed = true; }
            if (PlayerPrefs.HasKey(urlKey)) { PlayerPrefs.DeleteKey(urlKey); changed = true; }
            if (changed)
            {
                MarkDirty();
                PlayerPrefs.Save();
            }
        }

        public static void ClearScreenGeometry()
        {
            bool changed = false;
            if (PlayerPrefs.HasKey(KeyScreenCurvature)) { PlayerPrefs.DeleteKey(KeyScreenCurvature); changed = true; }
            if (PlayerPrefs.HasKey(KeyScreenScale)) { PlayerPrefs.DeleteKey(KeyScreenScale); changed = true; }
            if (PlayerPrefs.HasKey(KeyScreenDistance)) { PlayerPrefs.DeleteKey(KeyScreenDistance); changed = true; }
            if (changed)
                MarkDirty();
        }

        // ==================== Debounced Persistence ====================

        public static void FlushIfDue(float unscaledTime)
        {
            if (!_dirty)
                return;
            if (unscaledTime < _nextFlushUnscaledTime)
                return;

            SaveNow();
        }

        public static void SaveNow()
        {
            if (!_dirty)
                return;

            _dirty = false;
            PlayerPrefs.Save();
        }

        private static bool TryGetFloat(string key, float min, float max, out float value)
        {
            if (!PlayerPrefs.HasKey(key))
            {
                value = 0f;
                return false;
            }

            float raw = PlayerPrefs.GetFloat(key, 0f);
            if (float.IsNaN(raw) || float.IsInfinity(raw))
            {
                value = 0f;
                return false;
            }

            value = Mathf.Clamp(raw, min, max);
            return true;
        }

        private static void SetFloat(string key, float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
                return;

            if (PlayerPrefs.HasKey(key) && Mathf.Abs(PlayerPrefs.GetFloat(key, value) - value) < 0.0005f)
                return;

            PlayerPrefs.SetFloat(key, value);
            MarkDirty();
        }

        private static bool TryGetBool(string key, out bool value)
        {
            if (!PlayerPrefs.HasKey(key))
            {
                value = false;
                return false;
            }

            value = PlayerPrefs.GetInt(key, 0) != 0;
            return true;
        }

        private static void SetBool(string key, bool value)
        {
            int intVal = value ? 1 : 0;
            if (PlayerPrefs.HasKey(key) && PlayerPrefs.GetInt(key, intVal) == intVal)
                return;

            PlayerPrefs.SetInt(key, intVal);
            MarkDirty();
        }

        private static void MarkDirty()
        {
            _dirty = true;
            _nextFlushUnscaledTime = Time.unscaledTime + FlushDelaySeconds;
        }
    }
}
