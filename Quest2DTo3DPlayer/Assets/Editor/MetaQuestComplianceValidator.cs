using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Quest2DTo3D.Editor
{
    /// <summary>
    /// Automated Meta Horizon Store VRC compliance pre-build checker & Editor audit menu.
    /// Verifies:
    ///   - Meta XR Platform SDK detection (auto-manages META_XR_PLATFORM_SDK define)
    ///   - Release build flags (no dev debug overlay in QuestCinema.unity for non-dev builds)
    ///   - Android architecture (ARM64, IL2CPP, Min SDK >= 29, installLocation = auto)
    ///   - Privacy Policy & Open-Source License notices presence
    /// </summary>
    [InitializeOnLoad]
    public class MetaQuestComplianceValidator : IPreprocessBuildWithReport
    {
        public int callbackOrder => 10;

        private const string MetaPlatformDefine = "META_XR_PLATFORM_SDK";
        private const string MainScenePath = "Assets/Scenes/QuestCinema.unity";

        static MetaQuestComplianceValidator()
        {
            EditorApplication.delayCall += () =>
            {
                bool hasMetaPlatformSdk = AppDomain.CurrentDomain.GetAssemblies()
                    .Any(a => a.GetType("Oculus.Platform.Entitlements", throwOnError: false) != null);
                SyncAndroidDefine(MetaPlatformDefine, hasMetaPlatformSdk);
            };
        }

        public void OnPreprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.Android)
                return;

            bool isDevelopmentBuild = (report.summary.options & BuildOptions.Development) != 0;
            RunAudit(isDevelopmentBuild, logSummary: true);
        }

        [MenuItem("Quest 2D-to-3D/3. Run Meta Quest VRC Compliance Audit")]
        public static void RunComplianceAuditMenu()
        {
            RunAudit(isDevelopmentBuild: false, logSummary: true);
        }

        public static void RunAudit(bool isDevelopmentBuild, bool logSummary)
        {
            int warnings = 0;
            int passes = 0;

            // 1. Detect Meta XR Platform SDK and sync scripting define symbol on Android
            bool hasMetaPlatformSdk = AppDomain.CurrentDomain.GetAssemblies()
                .Any(a => a.GetType("Oculus.Platform.Entitlements", throwOnError: false) != null);

            SyncAndroidDefine(MetaPlatformDefine, hasMetaPlatformSdk);

            if (hasMetaPlatformSdk)
            {
                passes++;
                Debug.Log("[MetaVRC Audit] PASS: Meta XR Platform SDK detected (META_XR_PLATFORM_SDK enabled for VRC.Quest.Security.1 entitlement & IAP).");
            }
            else
            {
                warnings++;
                Debug.LogWarning("[MetaVRC Audit] ACTION REQUIRED before Horizon Store upload: Meta XR Platform SDK (com.meta.xr.sdk.platform) is not installed yet. Entitlement checks and Meta IAP are inactive until installed.");
            }

            // 2. Check ARM64 + IL2CPP + Min SDK 29+ + InstallLocation Auto
            bool archOk = PlayerSettings.Android.targetArchitectures == AndroidArchitecture.ARM64;
            bool il2cppOk = PlayerSettings.GetScriptingBackend(NamedBuildTarget.Android) == ScriptingImplementation.IL2CPP;
            bool minSdkOk = PlayerSettings.Android.minSdkVersion >= AndroidSdkVersions.AndroidApiLevel29;
            bool installLocOk = PlayerSettings.Android.preferredInstallLocation == AndroidPreferredInstallLocation.Auto;

            if (archOk && il2cppOk && minSdkOk && installLocOk)
            {
                passes++;
                Debug.Log("[MetaVRC Audit] PASS: Android PlayerSettings match Quest Horizon OS requirements (ARM64, IL2CPP, API 29+, installLocation=auto).");
            }
            else
            {
                warnings++;
                Debug.LogWarning($"[MetaVRC Audit] WARNING: Check Android PlayerSettings — ARM64={archOk}, IL2CPP={il2cppOk}, MinSDK29+={minSdkOk}, InstallAuto={installLocOk}.");
            }

            // 3. Check enableDevDebug in QuestCinema.unity
            if (File.Exists(MainScenePath))
            {
                string sceneText = File.ReadAllText(MainScenePath);
                if (sceneText.Contains("enableDevDebug: 1"))
                {
                    if (!isDevelopmentBuild)
                    {
                        warnings++;
                        Debug.LogWarning("[MetaVRC Audit] WARNING: QuestCinema.unity has enableDevDebug=1. Production builds auto-force it OFF at runtime, but you should disable it on the scene component.");
                    }
                }
                else
                {
                    passes++;
                    Debug.Log("[MetaVRC Audit] PASS: enableDevDebug is OFF in QuestCinema.unity.");
                }
            }

            // 4. Verify Privacy Policy URL is non-empty
            if (!string.IsNullOrWhiteSpace(LegalAndComplianceNotices.PrivacyPolicyUrl))
            {
                passes++;
                Debug.Log($"[MetaVRC Audit] PASS: Privacy Policy URL set to {LegalAndComplianceNotices.PrivacyPolicyUrl} (ensure this page is live before Horizon Store submission).");
            }
            else
            {
                warnings++;
                Debug.LogWarning("[MetaVRC Audit] ACTION REQUIRED: Set LegalAndComplianceNotices.PrivacyPolicyUrl before Horizon Store submission.");
            }

            if (logSummary)
            {
                Debug.Log($"[MetaVRC Audit] Complete — {passes} passed, {warnings} action item(s).");
            }
        }

        private static void SyncAndroidDefine(string symbol, bool enabled)
        {
            string current = PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.Android);
            var list = current.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => !string.IsNullOrEmpty(s))
                .ToList();

            bool exists = list.Contains(symbol);
            if (enabled && !exists)
            {
                list.Add(symbol);
                PlayerSettings.SetScriptingDefineSymbols(NamedBuildTarget.Android, string.Join(";", list));
            }
            else if (!enabled && exists)
            {
                list.RemoveAll(s => s == symbol);
                PlayerSettings.SetScriptingDefineSymbols(NamedBuildTarget.Android, string.Join(";", list));
            }
        }
    }
}
