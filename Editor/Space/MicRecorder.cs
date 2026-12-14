using System;
using UnityEngine;

namespace Dffrnt.AudioKore
{
    using Unity.Scripting.LifecycleManagement;

    // Edit-mode microphone recording for the instrument editors: the plain UnityEngine.
    // Microphone API, wrapped so a click records and the next click hands back a trimmed
    // take. Static state because the microphone itself is global — one recording at a
    // time, whichever lane started it.
    //
    // Known editor quirks handled here: each Microphone.Start creates a new AudioClip
    // (destroyed the moment its samples are copied, or it leaks until the next
    // Resources.UnloadUnusedAssets); the recording continues but captures silence when
    // the editor loses focus (Application.runInBackground off); a loop-free take stops
    // itself at the cap, and the trim threshold decides what counts as sound.
    [AutoStaticsCleanup] // the static clip/flag reset on a domain-reload-free play-mode entry
    static partial class MicRecorder
    {
        public const int MaxSeconds = 300; // the take's cap; a loop-free recording stops there on its own
        const float Threshold = 0.001f;    // -60 dB: the level a frame must reach to count as sound
        const float PadSeconds = 0.01f;    // breathing room kept on either side of the trim

        public static bool Recording { get; private set; }

        static AudioClip m_Clip;

        // Starts recording into a fresh clip at the editor's sample rate. Returns the
        // reason it refused, or null when the red light is on.
        public static string Start()
        {
            if (Recording) return null; // already running (whichever lane started it)
            if (Application.isPlaying) return "Stop play mode first — the microphone records in edit mode only.";
            if (Microphone.devices == null || Microphone.devices.Length == 0) return "No microphone connected.";
            m_Clip = Microphone.Start(null, false, MaxSeconds, AudioSettings.outputSampleRate);
            if (m_Clip == null) return "The microphone would not start (" + (Microphone.devices[0] ?? "the default device") + ").";
            Recording = true;
            return null;
        }

        // The recording head's position, and whether the take has run into its cap.
        public static int Position => Recording ? Microphone.GetPosition(null) : 0;
        public static bool AtCap => Recording && m_Clip != null && Position >= m_Clip.frequency * MaxSeconds;

        // Stops the take and hands back the trimmed audio: interleaved samples (the leading
        // and trailing silence gone, a little pad kept), the channel count and the rate.
        // false means the message says why: nothing recorded, or nothing but silence.
        public static bool Stop(out float[] interleaved, out int channels, out int rate, out string message)
        {
            interleaved = null;
            channels = 0;
            rate = 0;
            message = null;
            if (!Recording)
            {
                message = "Not recording.";
                return false;
            }
            Recording = false;

            var end = Microphone.GetPosition(null); // the real take length; the clip is padded to its cap
            Microphone.End(null);
            var clip = m_Clip;
            m_Clip = null;
            if (clip == null || end <= 0)
            {
                if (clip != null) UnityEngine.Object.DestroyImmediate(clip);
                message = "Nothing was recorded.";
                return false;
            }

            channels = clip.channels;
            rate = clip.frequency;
            var full = new float[clip.samples * channels];
            clip.GetData(full, 0);
            UnityEngine.Object.DestroyImmediate(clip); // the microphone's own clip: copied, so destroyed

            // Auto-trim: the first and last frame (any channel) above the threshold, plus
            // a little pad. The take plays out between those frames.
            var pad = Mathf.RoundToInt(PadSeconds * rate);
            var first = -1;
            var last = -1;
            for (var i = 0; i < end; i++)
            {
                var peak = 0f;
                for (var c = 0; c < channels; c++) peak = Mathf.Max(peak, Mathf.Abs(full[i * channels + c]));
                if (peak <= Threshold) continue;
                if (first < 0) first = i;
                last = i;
            }
            if (first < 0)
            {
                message = "The take is all silence — nothing kept.";
                return false;
            }
            var from = Math.Max(0, first - pad);
            var to = Math.Min(end, last + 1 + pad);
            interleaved = new float[(to - from) * channels];
            Array.Copy(full, from * channels, interleaved, 0, interleaved.Length);
            return true;
        }
    }
}
