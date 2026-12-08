using System.IO;
using System.Text.RegularExpressions;
using System.Xml;
using UnityEditor.Android;
using UnityEngine;

namespace Quest2DTo3D.Editor
{
    /// <summary>
    /// Injects Android 13+ (Meta Quest Horizon OS) video storage + network permissions into AndroidManifest.xml
    /// and adds AndroidX Media3 (ExoPlayer) + NextLib FFmpeg/dav1d universal codec dependencies into build.gradle.
    /// </summary>
    public class QuestAndroidManifestHook : IPostGenerateGradleAndroidProject
    {
        public int callbackOrder => 99;

        private const int RequiredCompileSdk = 36;
        private const string Media3Version = "1.11.1";
        private const string NextLibVersion = "1.11.1-0.19.0";
        private const string WebKitVersion = "1.12.1";
        private const string LiteRtVersion = "1.4.2";

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            PatchAndroidManifest(path);
            PatchLauncherManifest(path);
            PatchUnityLibraryBuildGradle(path);
            PatchLauncherNoCompress(path);
            PatchCompileSdk(path);
        }

        private static void PatchAndroidManifest(string unityLibraryPath)
        {
            string manifestPath = Path.Combine(unityLibraryPath, "src", "main", "AndroidManifest.xml");
            if (!File.Exists(manifestPath))
                return;

            var doc = new XmlDocument();
            doc.Load(manifestPath);

            var manifestNode = doc.SelectSingleNode("/manifest");
            if (manifestNode == null)
                return;

            const string androidNs = "http://schemas.android.com/apk/res/android";
            EnsurePermission(doc, manifestNode, androidNs, "android.permission.READ_MEDIA_VIDEO");
            // Meta Horizon OS (Android 13+): scope legacy READ_EXTERNAL_STORAGE to API <= 32 so store scans don't flag deprecated broad storage permissions
            EnsurePermission(doc, manifestNode, androidNs, "android.permission.READ_EXTERNAL_STORAGE", maxSdkVersion: 32);
            EnsurePermission(doc, manifestNode, androidNs, "android.permission.INTERNET");
            EnsurePermission(doc, manifestNode, androidNs, "android.permission.ACCESS_NETWORK_STATE");

            // Controller-required VR app: strip any hand-tracking permissions, features, or metadata
            RemoveElementsByName(manifestNode, "uses-permission", "com.oculus.permission.HAND_TRACKING");
            RemoveElementsByName(manifestNode, "uses-feature", "oculus.software.handtracking");
            RemoveElementsByName(manifestNode, "uses-feature", "com.oculus.feature.HANDTRACKING");
            EnsureFeature(doc, manifestNode, androidNs, "android.hardware.vr.headtracking", required: true);

            // Enforce HTTPS-only (no cleartext HTTP), hardware-accelerated WebView, and disable ADB backup for Meta VRC security
            if (doc.SelectSingleNode("/manifest/application") is XmlElement appNode)
            {
                SetApplicationAttribute(doc, appNode, androidNs, "allowBackup", "false");
                SetApplicationAttribute(doc, appNode, androidNs, "usesCleartextTraffic", "false");
                EnsureApplicationAttribute(doc, appNode, androidNs, "hardwareAccelerated", "true");
                RemoveElementsByName(appNode, "meta-data", "com.oculus.handtracking.frequency");
                RemoveElementsByName(appNode, "meta-data", "com.oculus.handtracking.version");
                // Let OpenXR's xrmanifest.androidlib provide com.oculus.supportedDevices to avoid Gradle manifest merger collisions
                RemoveElementsByName(appNode, "meta-data", "com.oculus.supportedDevices");
            }

            doc.Save(manifestPath);
            Debug.Log("[QuestAndroidManifestHook] Injected controller-required VR manifest (hand tracking disabled) + storage/network/WebView attributes.");
        }

        private static void PatchLauncherManifest(string unityLibraryPath)
        {
            string launcherManifest = Path.Combine(Path.GetDirectoryName(unityLibraryPath) ?? "", "launcher", "src", "main", "AndroidManifest.xml");
            if (!File.Exists(launcherManifest))
                return;

            var doc = new XmlDocument();
            doc.Load(launcherManifest);

            if (doc.SelectSingleNode("/manifest") is not XmlElement manifestElem)
                return;

            const string androidNs = "http://schemas.android.com/apk/res/android";
            if (manifestElem.GetAttribute("installLocation", androidNs) != "auto")
            {
                manifestElem.SetAttribute("installLocation", androidNs, "auto");
                doc.Save(launcherManifest);
                Debug.Log("[QuestAndroidManifestHook] Enforced android:installLocation=\"auto\" in launcher/src/main/AndroidManifest.xml.");
            }
        }

        private static void PatchUnityLibraryBuildGradle(string unityLibraryPath)
        {
            string gradlePath = Path.Combine(unityLibraryPath, "build.gradle");
            if (!File.Exists(gradlePath))
                return;

            string gradle = File.ReadAllText(gradlePath);
            const string marker = "// [Quest2DTo3D Universal Media3 + FFmpeg Decoders]";
            if (gradle.Contains(marker))
                return;

            string media3Deps =
                $"\n    {marker}\n" +
                $"    implementation 'androidx.media3:media3-exoplayer:{Media3Version}'\n" +
                $"    implementation 'androidx.media3:media3-exoplayer-dash:{Media3Version}'\n" +
                $"    implementation 'androidx.media3:media3-exoplayer-hls:{Media3Version}'\n" +
                $"    implementation 'androidx.media3:media3-exoplayer-rtsp:{Media3Version}'\n" +
                $"    implementation 'androidx.media3:media3-exoplayer-smoothstreaming:{Media3Version}'\n" +
                $"    implementation 'androidx.media3:media3-extractor:{Media3Version}'\n" +
                $"    implementation 'androidx.media3:media3-common:{Media3Version}'\n" +
                $"    implementation 'io.github.anilbeesetti:nextlib-media3ext:{NextLibVersion}'\n" +
                $"    implementation 'androidx.webkit:webkit:{WebKitVersion}'\n" +
                $"    // Real-time Adreno OpenCL GPU FP16 depth inference (LiteRT)\n" +
                $"    implementation 'com.google.ai.edge.litert:litert:{LiteRtVersion}'\n" +
                $"    implementation 'com.google.ai.edge.litert:litert-gpu:{LiteRtVersion}'\n" +
                $"    implementation 'com.google.ai.edge.litert:litert-gpu-api:{LiteRtVersion}'\n";

            int depIdx = gradle.IndexOf("dependencies {");
            if (depIdx >= 0)
            {
                int insertPos = gradle.IndexOf('{', depIdx) + 1;
                gradle = gradle.Insert(insertPos, media3Deps);
            }
            else
            {
                gradle += "\ndependencies {" + media3Deps + "}\n";
            }

            // Ensure no duplicate .so conflicts between Unity, OpenXR, NextLib FFmpeg, and LiteRT
            if (!gradle.Contains("pickFirsts"))
            {
                int jniLibsIdx = gradle.IndexOf("jniLibs {");
                if (jniLibsIdx >= 0)
                {
                    int insertPos = gradle.IndexOf('{', jniLibsIdx) + 1;
                    gradle = gradle.Insert(insertPos, "\n            pickFirsts += ['**/libc++_shared.so', '**/libswresample.so', '**/libavutil.so', '**/libtensorflowlite_jni.so', '**/libtensorflowlite_gpu_jni.so']");
                }
            }

            // Keep .tflite models uncompressed in APK assets for zero-copy mmap via AssetFileDescriptor.openFd()
            if (!gradle.Contains("'.tflite'") && !gradle.Contains("\".tflite\""))
            {
                int noCompIdx = gradle.IndexOf("noCompress");
                if (noCompIdx >= 0)
                {
                    int lineEnd = gradle.IndexOf('\n', noCompIdx);
                    if (lineEnd > noCompIdx)
                    {
                        gradle = gradle.Insert(lineEnd, "\n        noCompress += ['.tflite', 'tflite', '.lite']");
                    }
                }
            }

            File.WriteAllText(gradlePath, gradle);
            Debug.Log($"[QuestAndroidManifestHook] Injected Media3 {Media3Version} + NextLib FFmpeg {NextLibVersion} + LiteRT GPU {LiteRtVersion} into unityLibrary/build.gradle.");
        }

        private static void PatchLauncherNoCompress(string unityLibraryPath)
        {
            string launcherGradle = Path.Combine(Path.GetDirectoryName(unityLibraryPath) ?? "", "launcher", "build.gradle");
            if (!File.Exists(launcherGradle))
                return;

            string gradle = File.ReadAllText(launcherGradle);
            if (gradle.Contains("'.tflite'") || gradle.Contains("\".tflite\""))
                return;

            int noCompIdx = gradle.IndexOf("noCompress");
            if (noCompIdx >= 0)
            {
                int lineEnd = gradle.IndexOf('\n', noCompIdx);
                if (lineEnd > noCompIdx)
                {
                    gradle = gradle.Insert(lineEnd, "\n        noCompress += ['.tflite', 'tflite', '.lite']");
                    File.WriteAllText(launcherGradle, gradle);
                    Debug.Log("[QuestAndroidManifestHook] Enabled uncompressed .tflite packaging in launcher/build.gradle.");
                }
            }
        }

        private static void PatchCompileSdk(string unityLibraryPath)
        {
            string gradleRoot = Path.GetDirectoryName(unityLibraryPath) ?? "";
            EnsureCompileSdk(Path.Combine(unityLibraryPath, "build.gradle"), RequiredCompileSdk);
            EnsureCompileSdk(Path.Combine(gradleRoot, "launcher", "build.gradle"), RequiredCompileSdk);
            EnsureCompileSdk(Path.Combine(unityLibraryPath, "xrmanifest.androidlib", "build.gradle"), RequiredCompileSdk);
        }

        private static void EnsureCompileSdk(string gradlePath, int minCompileSdk)
        {
            if (!File.Exists(gradlePath))
                return;

            string gradle = File.ReadAllText(gradlePath);
            bool modified = false;

            string updated = Regex.Replace(
                gradle,
                @"^(\s*compileSdk(?:Version)?(?:\s*=\s*|\s+))(\d+)\b",
                m =>
                {
                    if (int.TryParse(m.Groups[2].Value, out int current) && current < minCompileSdk)
                    {
                        modified = true;
                        return m.Groups[1].Value + minCompileSdk;
                    }
                    return m.Value;
                },
                RegexOptions.Multiline);

            if (modified)
            {
                File.WriteAllText(gradlePath, updated);
                Debug.Log($"[QuestAndroidManifestHook] Set compileSdk {minCompileSdk} (preserving targetSdk) in {gradlePath}.");
            }
        }

        private static void EnsurePermission(XmlDocument doc, XmlNode manifestNode, string androidNs, string permName, int maxSdkVersion = 0)
        {
            foreach (XmlNode child in manifestNode.ChildNodes)
            {
                if (child.Name == "uses-permission" &&
                    child.Attributes?["android:name"]?.Value == permName)
                {
                    if (maxSdkVersion > 0 && child is XmlElement existingElem && !existingElem.HasAttribute("maxSdkVersion", androidNs))
                    {
                        XmlAttribute maxAttr = doc.CreateAttribute("android", "maxSdkVersion", androidNs);
                        maxAttr.Value = maxSdkVersion.ToString();
                        existingElem.Attributes.Append(maxAttr);
                    }
                    return;
                }
            }

            XmlElement elem = doc.CreateElement("uses-permission");
            XmlAttribute attr = doc.CreateAttribute("android", "name", androidNs);
            attr.Value = permName;
            elem.Attributes.Append(attr);
            if (maxSdkVersion > 0)
            {
                XmlAttribute maxAttr = doc.CreateAttribute("android", "maxSdkVersion", androidNs);
                maxAttr.Value = maxSdkVersion.ToString();
                elem.Attributes.Append(maxAttr);
            }
            manifestNode.AppendChild(elem);
        }

        private static void SetApplicationAttribute(XmlDocument doc, XmlElement appNode, string androidNs, string attrName, string value)
        {
            if (appNode.HasAttribute(attrName, androidNs))
            {
                appNode.SetAttribute(attrName, androidNs, value);
                return;
            }

            XmlAttribute attr = doc.CreateAttribute("android", attrName, androidNs);
            attr.Value = value;
            appNode.Attributes.Append(attr);
        }

        private static void EnsureApplicationAttribute(XmlDocument doc, XmlElement appNode, string androidNs, string attrName, string value)
        {
            if (appNode.HasAttribute(attrName, androidNs))
                return;

            XmlAttribute attr = doc.CreateAttribute("android", attrName, androidNs);
            attr.Value = value;
            appNode.Attributes.Append(attr);
        }

        private static void RemoveElementsByName(XmlNode parentNode, string tagName, string androidNameValue)
        {
            if (parentNode == null)
                return;

            for (int i = parentNode.ChildNodes.Count - 1; i >= 0; i--)
            {
                XmlNode child = parentNode.ChildNodes[i];
                if (child.Name == tagName &&
                    child.Attributes?["android:name"]?.Value == androidNameValue)
                {
                    parentNode.RemoveChild(child);
                }
            }
        }

        private static void EnsureFeature(XmlDocument doc, XmlNode manifestNode, string androidNs, string featureName, bool required)
        {
            foreach (XmlNode child in manifestNode.ChildNodes)
            {
                if (child.Name == "uses-feature" &&
                    child.Attributes?["android:name"]?.Value == featureName)
                {
                    if (child.Attributes["android:required"] != null)
                        child.Attributes["android:required"].Value = required ? "true" : "false";
                    return;
                }
            }

            XmlElement elem = doc.CreateElement("uses-feature");
            XmlAttribute nameAttr = doc.CreateAttribute("android", "name", androidNs);
            nameAttr.Value = featureName;
            elem.Attributes.Append(nameAttr);

            XmlAttribute reqAttr = doc.CreateAttribute("android", "required", androidNs);
            reqAttr.Value = required ? "true" : "false";
            elem.Attributes.Append(reqAttr);

            manifestNode.AppendChild(elem);
        }

        private static void EnsureMetaData(XmlDocument doc, XmlElement appNode, string androidNs, string metaName, string metaValue)
        {
            foreach (XmlNode child in appNode.ChildNodes)
            {
                if (child.Name == "meta-data" &&
                    child.Attributes?["android:name"]?.Value == metaName)
                {
                    if (child.Attributes["android:value"] != null)
                        child.Attributes["android:value"].Value = metaValue;
                    return;
                }
            }

            XmlElement elem = doc.CreateElement("meta-data");
            XmlAttribute nameAttr = doc.CreateAttribute("android", "name", androidNs);
            nameAttr.Value = metaName;
            elem.Attributes.Append(nameAttr);

            XmlAttribute valAttr = doc.CreateAttribute("android", "value", androidNs);
            valAttr.Value = metaValue;
            elem.Attributes.Append(valAttr);

            appNode.AppendChild(elem);
        }
    }
}
