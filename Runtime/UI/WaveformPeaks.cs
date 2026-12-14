using System;
using Unity.Collections;
using UnityEngine;

namespace Dffrnt.AudioKore.UI
{
    // A sample buffer reduced to a fixed number of peak columns, for drawing a waveform.
    // The O(n) reduction runs only when the buffer changes (cheap fingerprint check), so calling Set every frame is cheap.
    // Shared by the editor waveform widgets and the runtime performance view.
    public sealed class WaveformPeaks
    {
        public const int Columns = 512;

        readonly float[] m_Peaks = new float[Columns];

        int m_CachedLength = -1;
        int m_CachedChannels;
        float m_CachedFingerprint;

        public bool HasWave { get; private set; }

        // Number of frames (samples per channel) in the current waveform, or 0 when there is none.
        public int FrameCount { get; private set; }

        public float this[int column] => m_Peaks[column];

        // Mono buffer, as published by instrument drivers. Returns true when the peaks changed.
        public bool Set(NativeArray<float> samples) => samples.IsCreated ? Set(samples.AsReadOnlySpan(), 1) : Clear();

        // Interleaved buffer; each column holds the largest absolute sample across all channels. Returns true when the peaks changed.
        public bool Set(ReadOnlySpan<float> interleaved, int channels)
        {
            channels = Mathf.Max(1, channels);
            var length = interleaved.Length;
            var frames = length / channels;
            if (frames == 0) return Clear();

            var fingerprint = interleaved[0] + interleaved[length / 2] + interleaved[length - 1];
            if (HasWave && length == m_CachedLength && channels == m_CachedChannels && fingerprint == m_CachedFingerprint)
                return false;

            for (var c = 0; c < Columns; c++)
            {
                var start = (int)((long)c * frames / Columns);
                var end = Mathf.Min(frames, (int)((long)(c + 1) * frames / Columns));
                if (end <= start) end = Mathf.Min(frames, start + 1);

                var peak = 0f;
                for (var i = start * channels; i < end * channels; i++)
                {
                    var a = Mathf.Abs(interleaved[i]);
                    if (a > peak) peak = a;
                }
                m_Peaks[c] = peak;
            }

            m_CachedLength = length;
            m_CachedChannels = channels;
            m_CachedFingerprint = fingerprint;
            FrameCount = frames;
            HasWave = true;
            return true;
        }

        // Returns true when there was a waveform to clear.
        public bool Clear()
        {
            m_CachedLength = -1;
            FrameCount = 0;
            if (!HasWave) return false;
            HasWave = false;
            return true;
        }
    }
}
