using System.IO;
using System.Xml;
using UnityEditor.Android;
using UnityEngine;

namespace Quest2DTo3D.Editor
{
    /// <summary>
    /// Injects Android 13+ (Meta Quest Horizon OS) video storage permissions into AndroidManifest.xml
    /// so the app can browse and play .mp4/.mkv videos from /sdcard/Movies, /sdcard/Download, etc.
    /// </summary>
    public class QuestAndroidManifestHook : IPostGenerateGradleAndroidProject
    {
        public int callbackOrder => 99;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            string manifestPath = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            if (!File.Exists(manifestPath))
                return;

            var doc = new XmlDocument();
            doc.Load(manifestPath);

            var manifestNode = doc.SelectSingleNode("/manifest");
            if (manifestNode == null)
                return;

            const string androidNs = "http://schemas.android.com/apk/res/android";
            EnsurePermission(doc, manifestNode, androidNs, "android.permission.READ_MEDIA_VIDEO");
            EnsurePermission(doc, manifestNode, androidNs, "android.permission.READ_EXTERNAL_STORAGE");

            doc.Save(manifestPath);
            Debug.Log("[QuestAndroidManifestHook] Injected READ_MEDIA_VIDEO & READ_EXTERNAL_STORAGE into AndroidManifest.xml.");
        }

        private static void EnsurePermission(XmlDocument doc, XmlNode manifestNode, string androidNs, string permName)
        {
            foreach (XmlNode child in manifestNode.ChildNodes)
            {
                if (child.Name == "uses-permission" &&
                    child.Attributes?["android:name"]?.Value == permName)
                    return;
            }

            XmlElement elem = doc.CreateElement("uses-permission");
            XmlAttribute attr = doc.CreateAttribute("android", "name", androidNs);
            attr.Value = permName;
            elem.Attributes.Append(attr);
            manifestNode.AppendChild(elem);
        }
    }
}
