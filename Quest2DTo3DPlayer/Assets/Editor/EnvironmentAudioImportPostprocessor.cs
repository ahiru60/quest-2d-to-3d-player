using UnityEditor;
using UnityEngine;

namespace Quest2DTo3D.Editor
{
    /// <summary>
    /// Ensures ambient environment recordings in Assets/Resources/Audio/ import with
    /// DecompressOnLoad (allowing runtime RMS loudness normalization on Quest Android & Editor),
    /// Vorbis compression for small APK size, and mono for 3D-spatialized point sources (Campfire).
    /// </summary>
    public class EnvironmentAudioImportPostprocessor : AssetPostprocessor
    {
        private void OnPreprocessAudio()
        {
            if (string.IsNullOrEmpty(assetPath) || !assetPath.Replace('\\', '/').Contains("Assets/Resources/Audio/"))
                return;

            var importer = (AudioImporter)assetImporter;
            bool isPointSpatialSource =
                assetPath.IndexOf("Campfire", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                assetPath.IndexOf("LoungeTerraceBreeze", System.StringComparison.OrdinalIgnoreCase) >= 0;

            importer.forceToMono = isPointSpatialSource;
            importer.ambisonic = false;

            var settings = importer.defaultSampleSettings;
            settings.preloadAudioData = true;
            settings.loadType = AudioClipLoadType.DecompressOnLoad;
            settings.compressionFormat = AudioCompressionFormat.Vorbis;
            settings.quality = 0.7f;
            settings.sampleRateSetting = AudioSampleRateSetting.OptimizeSampleRate;
            importer.defaultSampleSettings = settings;
        }
    }
}
