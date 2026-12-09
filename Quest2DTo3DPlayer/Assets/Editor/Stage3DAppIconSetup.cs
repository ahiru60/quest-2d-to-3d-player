using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build;
using UnityEngine;

namespace Quest2DTo3D.Editor
{
    /// <summary>
    /// Configures import settings for the Stage3D app icon textures and assigns them
    /// to Unity's Default Icon and Android (Adaptive, Round, Legacy) Player Settings.
    /// Runs automatically once on Editor load if the Default Icon is not yet assigned.
    /// </summary>
    [InitializeOnLoad]
    public static class Stage3DAppIconSetup
    {
        private const string MainIconPath = "Assets/Textures/Icons/Stage3D_AppIcon.png";
        private const string AdaptiveIconPath = "Assets/Textures/Icons/Stage3D_AppIcon_Adaptive.png";
        private const string BackgroundIconPath = "Assets/Textures/Icons/Stage3D_AppIcon_Background.png";

        static Stage3DAppIconSetup()
        {
            EditorApplication.delayCall += ApplyIfMissing;
        }

        private static void ApplyIfMissing()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                return;

            var currentDefault = PlayerSettings.GetIcons(NamedBuildTarget.Unknown, IconKind.Any);
            if (currentDefault != null && currentDefault.Length > 0 && currentDefault[0] != null)
                return;

            ApplyAppIcons(silent: true);
        }

        [MenuItem("Quest 2D-to-3D/Apply Stage3D App Icon")]
        public static void ApplyAppIconsMenu()
        {
            ApplyAppIcons(silent: false);
        }

        public static void ApplyAppIcons(bool silent = false)
        {
            ConfigureIconImporter(MainIconPath, alphaIsTransparency: false);
            ConfigureIconImporter(AdaptiveIconPath, alphaIsTransparency: true);
            ConfigureIconImporter(BackgroundIconPath, alphaIsTransparency: false);

            Texture2D mainIcon = AssetDatabase.LoadAssetAtPath<Texture2D>(MainIconPath);
            Texture2D adaptiveIcon = AssetDatabase.LoadAssetAtPath<Texture2D>(AdaptiveIconPath);
            Texture2D backgroundIcon = AssetDatabase.LoadAssetAtPath<Texture2D>(BackgroundIconPath);

            if (mainIcon == null)
            {
                if (!silent)
                    Debug.LogError($"[Stage3DAppIconSetup] Could not load main icon at {MainIconPath}");
                return;
            }

            // 1. Default Icon (used across platforms & fallback)
            PlayerSettings.SetIcons(NamedBuildTarget.Unknown, new[] { mainIcon }, IconKind.Any);

            // 2. Android Adaptive Icons (API 26+ / Meta Quest Horizon OS)
            if (adaptiveIcon != null && backgroundIcon != null)
            {
                PlatformIcon[] adaptiveIcons = PlayerSettings.GetPlatformIcons(NamedBuildTarget.Android, AndroidPlatformIconKind.Adaptive);
                for (int i = 0; i < adaptiveIcons.Length; i++)
                {
                    // Layer 0 = Background, Layer 1 = Foreground
                    adaptiveIcons[i].SetTextures(backgroundIcon, adaptiveIcon);
                }
                PlayerSettings.SetPlatformIcons(NamedBuildTarget.Android, AndroidPlatformIconKind.Adaptive, adaptiveIcons);
            }

            // 3. Android Round Icons
            PlatformIcon[] roundIcons = PlayerSettings.GetPlatformIcons(NamedBuildTarget.Android, AndroidPlatformIconKind.Round);
            for (int i = 0; i < roundIcons.Length; i++)
            {
                roundIcons[i].SetTexture(mainIcon);
            }
            PlayerSettings.SetPlatformIcons(NamedBuildTarget.Android, AndroidPlatformIconKind.Round, roundIcons);

            // 4. Android Legacy Icons
            PlatformIcon[] legacyIcons = PlayerSettings.GetPlatformIcons(NamedBuildTarget.Android, AndroidPlatformIconKind.Legacy);
            for (int i = 0; i < legacyIcons.Length; i++)
            {
                legacyIcons[i].SetTexture(mainIcon);
            }
            PlayerSettings.SetPlatformIcons(NamedBuildTarget.Android, AndroidPlatformIconKind.Legacy, legacyIcons);

            AssetDatabase.SaveAssets();
            Debug.Log("[Stage3DAppIconSetup] Applied Stage3D app icons to Default Icon and Android (Adaptive, Round, Legacy) Player Settings.");
        }

        private static void ConfigureIconImporter(string assetPath, bool alphaIsTransparency = false)
        {
            if (AssetImporter.GetAtPath(assetPath) is not TextureImporter importer)
                return;

            bool changed = false;

            if (importer.textureType != TextureImporterType.Default)
            {
                importer.textureType = TextureImporterType.Default;
                changed = true;
            }
            if (!importer.sRGBTexture)
            {
                importer.sRGBTexture = true;
                changed = true;
            }
            if (importer.alphaIsTransparency != alphaIsTransparency)
            {
                importer.alphaIsTransparency = alphaIsTransparency;
                changed = true;
            }
            if (importer.mipmapEnabled)
            {
                importer.mipmapEnabled = false;
                changed = true;
            }
            if (importer.npotScale != TextureImporterNPOTScale.None)
            {
                importer.npotScale = TextureImporterNPOTScale.None;
                changed = true;
            }
            if (importer.maxTextureSize < 1024)
            {
                importer.maxTextureSize = 1024;
                changed = true;
            }
            if (importer.textureCompression != TextureImporterCompression.Uncompressed)
            {
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                changed = true;
            }

            if (changed)
                importer.SaveAndReimport();
        }
    }
}
