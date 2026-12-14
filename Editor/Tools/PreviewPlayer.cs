using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Dffrnt.AudioKore.Editor.Tools
{
    // Plays audio in edit mode through the editor's internal clip preview player (UnityEditor.AudioUtil).
    // That API is internal, so it is reached by reflection; if a Unity version drops a method, preview quietly does nothing.
    // Only asset clips are audible: clips made with AudioClip.Create advance their position but stay silent.
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    public static class PreviewPlayer
    {
        static readonly Type s_AudioUtil = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.AudioUtil");
        static readonly MethodInfo s_Play = Find("PlayPreviewClip", typeof(AudioClip), typeof(int), typeof(bool));
        static readonly MethodInfo s_StopAll = Find("StopAllPreviewClips");
        static readonly MethodInfo s_IsPlaying = Find("IsPreviewClipPlaying");
        static readonly MethodInfo s_Position = Find("GetPreviewClipSamplePosition");

        public static bool Available => s_Play != null && s_StopAll != null;

        public static void Play(AudioClip clip, int startFrame = 0)
        {
            Stop();
            s_Play?.Invoke(null, new object[] { clip, startFrame, false });
        }

        public static void Stop() => s_StopAll?.Invoke(null, null);

        public static bool IsPlaying => s_IsPlaying != null && (bool)s_IsPlaying.Invoke(null, null);

        // Current playback position in frames from the start of the clip, or -1 if unknown.
        public static int Position => s_Position != null ? (int)s_Position.Invoke(null, null) : -1;

        static MethodInfo Find(string name, params Type[] parameters) =>
            s_AudioUtil?.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, parameters, null);
    }
}
