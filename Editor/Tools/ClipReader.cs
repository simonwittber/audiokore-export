using System;
using UnityEditor;
using UnityEngine;

namespace Dffrnt.AudioKore.Editor.Tools
{
    // Reads the decoded samples of an AudioClip asset.
    // AudioClip.GetData only works reliably for Decompress On Load clips that load in the foreground.
    // When a clip is set up differently, its importer is switched for the read and always restored afterwards.
    public static class ClipReader
    {
        public static ClipConcatenator.Source Read(AudioClip clip)
        {
            var path = AssetDatabase.GetAssetPath(clip);
            var importer = string.IsNullOrEmpty(path) ? null : AssetImporter.GetAtPath(path) as AudioImporter;
            if (importer == null || IsReadable(importer))
                return ReadLoaded(clip);

            var platform = BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget).ToString();
            var hasOverride = importer.ContainsSampleSettingsOverride(platform);
            var originalDefault = importer.defaultSampleSettings;
            var originalOverride = hasOverride ? importer.GetOverrideSampleSettings(platform) : default;
            var originalBackground = importer.loadInBackground;
            try
            {
                importer.defaultSampleSettings = MakeReadable(originalDefault);
                if (hasOverride) importer.SetOverrideSampleSettings(platform, MakeReadable(originalOverride));
                importer.loadInBackground = false;
                importer.SaveAndReimport();
                return ReadLoaded(AssetDatabase.LoadAssetAtPath<AudioClip>(path));
            }
            finally
            {
                importer.defaultSampleSettings = originalDefault;
                if (hasOverride) importer.SetOverrideSampleSettings(platform, originalOverride);
                importer.loadInBackground = originalBackground;
                importer.SaveAndReimport();
            }
        }

        static bool IsReadable(AudioImporter importer)
        {
            if (importer.loadInBackground) return false;
            var platform = BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget).ToString();
            if (importer.ContainsSampleSettingsOverride(platform) &&
                importer.GetOverrideSampleSettings(platform).loadType != AudioClipLoadType.DecompressOnLoad)
                return false;
            return importer.defaultSampleSettings.loadType == AudioClipLoadType.DecompressOnLoad;
        }

        static AudioImporterSampleSettings MakeReadable(AudioImporterSampleSettings settings)
        {
            settings.loadType = AudioClipLoadType.DecompressOnLoad;
            return settings;
        }

        static ClipConcatenator.Source ReadLoaded(AudioClip clip)
        {
            if (clip.loadState != AudioDataLoadState.Loaded) clip.LoadAudioData();

            var samples = new float[clip.samples * clip.channels];
            if (!clip.GetData(samples, 0))
                throw new InvalidOperationException("Could not read samples from '" + clip.name + "'.");

            return new ClipConcatenator.Source { samples = samples, channels = clip.channels, sampleRate = clip.frequency };
        }
    }
}
