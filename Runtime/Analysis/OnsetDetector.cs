using System.Collections.Generic;
using UnityEngine;

namespace Dffrnt.Analysis
{
    /// <summary>
    /// Finds note/attack onsets in a recording: the sample positions where a new event
    /// (a pluck, hit, or note) begins. This is timing, not pitch — the complement to
    /// <see cref="PitchDetector"/>.
    ///
    /// Method: spectral-flux-lite in the time domain. We track short-window RMS energy
    /// and look for a sharp *rise* (positive difference) past an adaptive threshold. A
    /// refractory period suppresses the multiple frames a single attack would otherwise
    /// trigger. This is deliberately simple and robust for percussive/plucked material;
    /// it is not a full spectral-flux STFT detector, which would be overkill for choosing
    /// slice boundaries.
    ///
    /// Runs at bake/import time only (main thread, managed float[]), so it can afford to
    /// scan the whole buffer.
    /// </summary>
    public static class OnsetDetector
    {
        /// <summary>Tunables for onset detection. Defaults suit plucked/percussive audio.</summary>
        [System.Serializable]
        public struct Settings
        {
            /// <summary>Analysis window length in ms (energy is measured per hop).</summary>
            public float windowMs;
            /// <summary>Hop between windows in ms (finer = more precise onsets, slower).</summary>
            public float hopMs;
            /// <summary>
            /// Sensitivity: an onset fires when a window's energy rise exceeds
            /// (mean flux over the whole buffer) * sensitivity. Higher = fewer, stronger onsets.
            /// </summary>
            public float sensitivity;
            /// <summary>Minimum gap between onsets in ms (debounce a single attack).</summary>
            public float minSeparationMs;

            public static Settings Default => new Settings
            {
                windowMs = 20f,
                hopMs = 5f,
                sensitivity = 1.5f,
                minSeparationMs = 50f
            };
        }

        /// <summary>
        /// Detect onset sample positions in a mono buffer. Returns positions in ascending
        /// order; the first element is not forced to 0 (callers that want a leading slice
        /// boundary at the start of the buffer should prepend it themselves).
        /// </summary>
        public static int[] Detect(float[] mono, int sampleRate, Settings settings)
        {
            if (mono == null || mono.Length == 0 || sampleRate <= 0) return System.Array.Empty<int>();

            var window = Mathf.Max(1, Mathf.RoundToInt(settings.windowMs * 0.001f * sampleRate));
            var hop = Mathf.Max(1, Mathf.RoundToInt(settings.hopMs * 0.001f * sampleRate));
            var minSep = Mathf.Max(1, Mathf.RoundToInt(settings.minSeparationMs * 0.001f * sampleRate));

            // 1) Per-hop RMS energy envelope.
            var hops = (mono.Length - window) / hop + 1;
            if (hops <= 2) return System.Array.Empty<int>();

            var energy = new float[hops];
            for (var h = 0; h < hops; h++)
            {
                var startSample = h * hop;
                var sum = 0f;
                for (var i = 0; i < window; i++)
                {
                    var s = mono[startSample + i];
                    sum += s * s;
                }
                energy[h] = Mathf.Sqrt(sum / window);
            }

            // 2) Half-wave-rectified flux: only rising energy counts as onset-like.
            var flux = new float[hops];
            var meanFlux = 0f;
            for (var h = 1; h < hops; h++)
            {
                var d = energy[h] - energy[h - 1];
                flux[h] = d > 0f ? d : 0f;
                meanFlux += flux[h];
            }
            meanFlux /= Mathf.Max(1, hops - 1);

            // 3) Adaptive threshold: mean flux over the whole buffer * sensitivity, floored so silence
            //    doesn't produce spurious onsets from tiny fluctuations.
            var threshold = Mathf.Max(meanFlux * settings.sensitivity, 1e-4f);

            // 4) Peak-pick: a hop is an onset if its flux is a local max above threshold
            //    and far enough from the previous onset.
            var onsets = new List<int>();
            var lastOnset = -minSep;
            for (var h = 1; h < hops - 1; h++)
            {
                if (flux[h] < threshold) continue;
                if (flux[h] < flux[h - 1] || flux[h] < flux[h + 1]) continue; // local peak
                var sample = h * hop;
                if (sample - lastOnset < minSep) continue;
                onsets.Add(sample);
                lastOnset = sample;
            }

            return onsets.ToArray();
        }

        /// <summary>
        /// Build a slice-boundary table from detected onsets: a sorted list of slice
        /// start positions covering [0, length]. Always begins at 0 and the returned array
        /// has one entry per slice start (the source length is the implicit final end).
        /// If no onsets are found, returns a single boundary at 0 (one slice = whole buffer).
        /// </summary>
        public static int[] BuildBoundaries(float[] mono, int sampleRate, Settings settings)
        {
            var onsets = Detect(mono, sampleRate, settings);
            var length = mono?.Length ?? 0;
            if (length <= 0) return new[] { 0 };

            var boundaries = new List<int>(onsets.Length + 1) { 0 };
            foreach (var o in onsets)
                if (o > 0 && o < length) boundaries.Add(o);
            return boundaries.ToArray();
        }
    }
}
