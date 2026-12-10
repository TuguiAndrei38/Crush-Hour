using UnityEditor;
using UnityEngine;

namespace CrushHour.EditorTools
{
    /// <summary>
    /// Import settings for Assets/Resources/Audio: music streams from disk (a few MB each, one or two playing at a time),
    /// loops stay compressed in memory, short effects are decompressed on load so they start without delay.
    /// </summary>
    class AudioImportSettings : AssetPostprocessor
    {
        const string Root = "Assets/Resources/Audio/";

        void OnPreprocessAudio()
        {
            string path = assetPath.Replace('\\', '/');
            if (!path.StartsWith(Root)) return;
            var importer = (AudioImporter)assetImporter;
            var settings = importer.defaultSampleSettings;
            settings.compressionFormat = AudioCompressionFormat.Vorbis;
            bool music = path.StartsWith(Root + "Music/");
            bool loop = path.Contains("_loop");
            if (music)
            {
                settings.loadType = AudioClipLoadType.Streaming;
                settings.quality = 0.6f;
            }
            else if (loop)
            {
                settings.loadType = AudioClipLoadType.CompressedInMemory;
                settings.quality = 0.5f;
            }
            else
            {
                settings.loadType = AudioClipLoadType.DecompressOnLoad;
                settings.quality = 0.7f;
            }
            importer.defaultSampleSettings = settings;
            importer.loadInBackground = music;
            importer.forceToMono = !music && !path.EndsWith("crowd_loop.wav") && !path.Contains("rain_loop") && !path.Contains("fireworks_loop");
        }
    }
}
