using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Dffrnt.Analysis
{
    /// <summary>What analysis concluded about a source recording.</summary>
    public struct PitchEstimate
    {
        /// <summary>Detected fundamental in hertz, or 0 when nothing periodic was found.</summary>
        public float frequencyHz;

        /// <summary>
        /// How periodic the material is, from 0 to 1.
        /// This matters as much as the pitch: it decides whether a source can be tagged with a key at all, and it predicts what the
        /// source is good for. Low confidence makes a fine ambience or noise bed and a poor pad.
        /// </summary>
        public float confidence;

        /// <summary>The share (0..1) of the analysed windows that agreed with the final answer.</summary>
        public float agreement;

        public bool IsPitched => confidence >= 0.5f && frequencyHz > 0f;

        public int MidiNote => frequencyHz > 0f ? Mathf.RoundToInt(69f + 12f * Mathf.Log(frequencyHz / 440f, 2f)) : 0;

        public string NoteName => frequencyHz > 0f ? PitchDetector.NameOf(MidiNote) : "unpitched";

        public override string ToString() =>
            frequencyHz > 0f
                ? $"{NoteName} ({frequencyHz:F1} Hz, confidence {confidence:F2}, agreement {agreement:F2})"
                : "unpitched";
    }

    /// <summary>
    /// Finds the fundamental of a recording using YIN, a time-domain autocorrelation method.
    ///
    /// Deliberately not an FFT. The strongest bin in a spectrum is often a harmonic rather than the note a listener would name,
    /// which puts the answer an octave or a fifth out on plenty of real instruments, and bin spacing is coarser than a semitone
    /// exactly where we care about it, down in the bass. YIN measures periodicity directly, which is what pitch is, and it hands
    /// back a confidence value as a by-product rather than needing one invented.
    ///
    /// Runs at import time only, so it can afford to be thorough.
    /// </summary>
    public static class PitchDetector
    {
        /// <summary>
        /// Where a section of a recording counts as "pitched": a clear, stable tone, good for sitting under chords.
        /// Same threshold as <see cref="PitchEstimate.IsPitched"/>.
        /// </summary>
        public const float Pitched = 0.5f;

        static readonly string[] k_Names = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

        public static string NameOf(int midiNote) => k_Names[((midiNote % 12) + 12) % 12] + (midiNote / 12 - 1);

        /// <summary>
        /// Reads a clip, downmixes it and analyses it.
        /// Returns nothing when the clip cannot be read, which happens when its samples are not
        /// available in raw form (e.g. Compressed or Streaming import Load Types).
        /// </summary>
        public static PitchEstimate AnalyseClip(AudioClip clip)
        {
            if (clip == null || clip.samples == 0) return default;

            var interleaved = new float[clip.samples * clip.channels];
            if (!clip.GetData(interleaved, 0)) return default;

            var mono = new float[clip.samples];
            for (var i = 0; i < clip.samples; i++)
            {
                var sum = 0f;
                for (var c = 0; c < clip.channels; c++) sum += interleaved[i * clip.channels + c];
                mono[i] = sum / clip.channels;
            }

            return Analyse(mono, clip.frequency);
        }

        /// <summary>
        /// How much to trust the estimate, in words rather than a number.
        /// The number is the useful thing for the engine; the words are the useful thing for a person deciding what a source is for.
        /// </summary>
        public static string Describe(in PitchEstimate estimate)
        {
            if (estimate.frequencyHz <= 0f) return "silent or unreadable";
            if (estimate.confidence >= 0.8f) return "a clear note";
            if (estimate.confidence >= 0.5f) return "roughly this note";
            return "no clear note, good for texture";
        }

        /// <summary>
        /// How far a source has to move to land on the nearest C, in semitones.
        /// Nearest rather than a fixed C so nothing is shifted more than six semitones, which would change its character.
        /// A source with no clear note is left alone: there is no pitch to correct.
        /// </summary>
        public static int ShiftToNearestC(in PitchEstimate estimate)
        {
            if (!estimate.IsPitched) return 0;
            var pitchClass = ((estimate.MidiNote % 12) + 12) % 12;
            return pitchClass <= 6 ? -pitchClass : 12 - pitchClass;
        }

        /// <summary>
        /// Analyses windows spread through the recording and takes the median of the ones that looked periodic.
        /// One window can be fooled by a transient or a gap; the median of two dozen is not.
        /// </summary>
        public static PitchEstimate Analyse(float[] samples, int sampleRate, float minHz = 50f, float maxHz = 1000f, int windowCount = 24)
        {
            if (samples == null || samples.Length == 0 || sampleRate <= 0) return default;

            // Pitch we care about tops out around a kilohertz, so most of the sample rate is wasted work.
            // Dropping to roughly 12 kHz cuts the cost by an order of magnitude, and parabolic interpolation recovers the accuracy.
            var signal = Downsample(samples, sampleRate, out var rate);

            var tauMin = Mathf.Max(2, Mathf.FloorToInt(rate / maxHz));
            var tauMax = Mathf.CeilToInt(rate / minHz);
            var window = tauMax * 2;
            if (signal.Length < window + tauMax + 1) return default;

            var difference = new float[tauMax + 1];
            var normalised = new float[tauMax + 1];

            var frequencies = new float[windowCount];
            var clarities = new float[windowCount];
            var found = 0;

            var span = signal.Length - window - tauMax - 1;
            for (var w = 0; w < windowCount; w++)
            {
                var start = windowCount > 1 ? (int)((long)span * w / (windowCount - 1)) : 0;

                // Skip near-silence. Analysing it produces a confident answer about nothing.
                if (Rms(signal, start, window) < 0.005f) continue;

                if (!AnalyseWindow(signal, start, window, tauMin, tauMax, difference, normalised, out var tau, out var clarity)) continue;

                frequencies[found] = CorrectOctave(signal, start, window, rate / tau, rate, tauMin);
                clarities[found] = clarity;
                found++;
            }

            if (found == 0) return default;

            // Median in semitones rather than hertz, because pitch is logarithmic and a mean in hertz is biased upwards.
            var semitones = new float[found];
            for (var i = 0; i < found; i++) semitones[i] = 12f * Mathf.Log(frequencies[i] / 440f, 2f);

            // The median comes from a sorted copy, so the semitones array keeps its window order and each entry stays paired with
            // its clarity. Sorting the semitones in place while leaving the clarities unsorted mismatched the two below, which
            // summed clarities from unrelated windows and could move an estimate across the pitched threshold.
            var sorted = new float[found];
            Array.Copy(semitones, sorted, found);
            Array.Sort(sorted);
            var median = sorted[found / 2];

            var agreeing = 0;
            var claritySum = 0f;
            for (var i = 0; i < found; i++)
            {
                if (Mathf.Abs(semitones[i] - median) > 0.5f) continue;
                agreeing++;
                claritySum += clarities[i];
            }

            // Out of the windows that had signal, not out of the windows attempted.
            // Dividing by the attempts punished any recording with gaps in it: six windows of audio that all agreed scored 0.25,
            // which dragged confidence under the pitched threshold, so the source was never retuned to C and was described as
            // texture rather than as the clear note YIN had actually found.
            var agreement = agreeing / (float)found;
            var meanClarity = agreeing > 0 ? claritySum / agreeing : 0f;

            return new PitchEstimate
            {
                frequencyHz = 440f * Mathf.Pow(2f, median / 12f),
                confidence = Mathf.Clamp01(meanClarity * Mathf.Clamp01(agreement * 1.5f)),
                agreement = agreement
            };
        }

        /// <summary>One analysed section of a clip: how clear the note is (0..1) and its detected pitch (0 when none).</summary>
        public struct PitchSection
        {
            public float clarity;
            public int midiNote;
        }

        [BurstCompile]
        struct YinJob : IJob
        {
            [ReadOnly] public NativeArray<float> signal;
            public NativeArray<float> scratch;
            public NativeArray<float> clarity;
            public NativeArray<float> frequency;
            public int sections;
            public int window;
            public int tauMin;
            public int tauMax;
            public int span;
            public float rate;

            public void Execute()
            {
                for (var s = 0; s < sections; s++)
                {
                    var start = (int)((long)span * s / (sections - 1));

                    var rms = 0f;
                    for (var j = 0; j < window; j++)
                    {
                        var v = signal[start + j];
                        rms += v * v;
                    }
                    if (math.sqrt(rms / window) < 0.005f) continue;

                    var row = s * ((tauMax + 1) * 2);
                    var diffBase = row;
                    var normBase = row + tauMax + 1;

                    for (var t = 1; t <= tauMax; t++)
                    {
                        var sum = 0f;
                        for (var j = 0; j < window; j++)
                        {
                            var d = signal[start + j] - signal[start + j + t];
                            sum += d * d;
                        }
                        scratch[diffBase + t] = sum;
                    }

                    scratch[normBase] = 1f;
                    var running = 0f;
                    for (var t = 1; t <= tauMax; t++)
                    {
                        running += scratch[diffBase + t];
                        scratch[normBase + t] = running > 0f ? scratch[diffBase + t] * t / running : 1f;
                    }

                    const float threshold = 0.15f;
                    var best = -1;
                    for (var t = tauMin; t <= tauMax; t++)
                    {
                        if (scratch[normBase + t] >= threshold) continue;
                        while (t + 1 <= tauMax && scratch[normBase + t + 1] < scratch[normBase + t]) t++;
                        best = t;
                        break;
                    }

                    if (best < 0)
                    {
                        var lowest = float.MaxValue;
                        for (var t = tauMin; t <= tauMax; t++)
                        {
                            if (scratch[normBase + t] >= lowest) continue;
                            lowest = scratch[normBase + t];
                            best = t;
                        }
                        if (best < 0 || lowest > 0.6f) continue;
                    }

                    var a = scratch[normBase + math.max(1, best - 1)];
                    var b = scratch[normBase + best];
                    var c = scratch[normBase + math.min(tauMax, best + 1)];
                    var denom = a + c - 2f * b;
                    var tau = math.abs(denom) < 1e-9f || best <= tauMin || best >= tauMax
                        ? (float)best
                        : best + 0.5f * (a - c) / denom;

                    var cl = math.clamp(1f - b, 0f, 1f);

                    if (tau > 0f)
                    {
                        clarity[s] = cl;
                        frequency[s] = CorrectOctave(signal, start, window, rate / tau, rate, tauMin);
                    }
                }
            }

            /// <summary>
            /// AnalyseWindow picks the first trough below threshold scanning upward, so the chosen period is the
            /// shortest one that qualifies. For signals with a dominant 2nd or 3rd harmonic (plucked strings,
            /// bells, granular clouds) the fundamental's trough is shallow and never crosses the threshold, so the
            /// first qualifying trough sits at a multiple of the true period — YIN reports a note one or two
            /// octaves below what a listener hears.
            ///
            /// This checks, via Goertzel, whether a harmonic at 2×, 4×, … the YIN frequency carries more in-band
            /// energy than the fundamental itself. If so, the spectral peak is the true perceptual pitch and we
            /// return that instead.
            /// </summary>
            static float CorrectOctave(NativeArray<float> signal, int start, int window, float freq, float rate, int tauMin)
            {
                var f = freq;
                for (var octave = 0; octave < 4; octave++)
                {
                    var candidate = f * 2f;
                    if (candidate > 1000f) break;
                    var tauCandidate = rate / candidate;
                    if (tauCandidate < (float)tauMin) break;
                    var pCurrent = Goertzel(signal, start, window, f, (int)rate);
                    var pCandidate = Goertzel(signal, start, window, candidate, (int)rate);
                    if (pCandidate > pCurrent * 1.4f)
                        f = candidate;
                    else
                        break;
                }
                return f;
            }

            static float Goertzel(NativeArray<float> sig, int start, int n, float freq, int sr)
            {
                var k = 2f * math.PI * freq / sr;
                var coeff = 2f * math.cos(k);
                var s0 = 0f;
                var s1 = 0f;
                var s2 = 0f;
                for (var i = 0; i < n; i++)
                {
                    s0 = sig[start + i] + coeff * s1 - s2;
                    s2 = s1;
                    s1 = s0;
                }
                return s1 * s1 + s2 * s2 - coeff * s1 * s2;
            }
        }

        [BurstCompile]
        struct YinStabilityJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float> clarity;
            [ReadOnly] public NativeArray<float> frequency;
            public NativeArray<PitchSection> result;
            public int sections;
            public float threshold;

            public void Execute(int s)
            {
                if (clarity[s] < threshold) return;

                var semitones = 12f * math.log2(frequency[s] / 440f);
                var matched = 1;
                var total = 1;

                const int depth = 3;
                for (var d = -depth; d <= depth; d++)
                {
                    if (d == 0) continue;
                    var n = s + d;
                    if (n < 0 || n >= sections) continue;
                    if (clarity[n] < threshold) continue;
                    total++;
                    if (math.abs(12f * math.log2(frequency[n] / 440f) - semitones) <= 0.5f) matched++;
                }

                result[s] = new PitchSection
                {
                    clarity = clarity[s] * (matched / (float)total),
                    midiNote = 69 + (int)math.round(12f * math.log2(frequency[s] / 440f))
                };
            }
        }

        /// <summary>
        /// Per-section pitch for the whole clip, a sliding window of YIN, run as Burst jobs.
        /// A section's clarity is YIN clarity times stability: the window must look like a clear note and the neighbouring
        /// sections must carry the same pitch, so a region sounds like a held note rather than a blip. Only material that
        /// clears <see cref="Pitched"/> is chord material.
        /// YIN runs in a downsampled domain, so the cost is bounded by 'sections', not the clip length or sample rate.
        /// </summary>
        public static PitchSection[] Periodicity(float[] samples, int sampleRate, int sections = 96)
        {
            sections = Mathf.Max(4, sections);
            var result = new PitchSection[sections];
            if (samples == null || samples.Length < 64 || sampleRate <= 0) return result;

            var signal = Downsample(samples, sampleRate, out var rate);

            const float minHz = 40f, maxHz = 1000f;
            var tauMin = Mathf.Max(2, Mathf.FloorToInt(rate / maxHz));
            var tauMax = Mathf.CeilToInt(rate / minHz);
            var window = tauMax * 2;
            if (signal.Length < window + tauMax + 1) return result;

            var span = signal.Length - window - tauMax - 1;

            using var nativeSignal = new NativeArray<float>(signal, Allocator.TempJob);
            using var clarity = new NativeArray<float>(sections, Allocator.TempJob);
            using var frequency = new NativeArray<float>(sections, Allocator.TempJob);
            using var sectionsResult = new NativeArray<PitchSection>(sections, Allocator.TempJob);
            using var scratch = new NativeArray<float>(sections * 2 * (tauMax + 1), Allocator.TempJob);

            new YinJob
            {
                signal = nativeSignal,
                scratch = scratch,
                clarity = clarity,
                frequency = frequency,
                sections = sections,
                window = window,
                tauMin = tauMin,
                tauMax = tauMax,
                span = span,
                rate = rate
            }.Run();

            new YinStabilityJob
            {
                clarity = clarity,
                frequency = frequency,
                result = sectionsResult,
                sections = sections,
                threshold = Pitched
            }.Schedule(sections, 8).Complete();

            sectionsResult.CopyTo(result);
            return result;
        }

        /// <summary>One window of YIN. Returns false when nothing in the window looked periodic enough to trust.</summary>
        internal static bool AnalyseWindow(float[] x, int start, int window, int tauMin, int tauMax,
            float[] difference, float[] normalised, out float tau, out float clarity)
        {
            tau = 0f;
            clarity = 0f;

            // Squared difference between the signal and itself delayed by tau. A period shows up as a trough.
            for (var t = 1; t <= tauMax; t++)
            {
                var sum = 0f;
                for (var j = 0; j < window; j++)
                {
                    var d = x[start + j] - x[start + j + t];
                    sum += d * d;
                }
                difference[t] = sum;
            }

            // Cumulative mean normalisation. Without it the trough at tau = 0 always wins and every answer is nonsense.
            normalised[0] = 1f;
            var running = 0f;
            for (var t = 1; t <= tauMax; t++)
            {
                running += difference[t];
                normalised[t] = running > 0f ? difference[t] * t / running : 1f;
            }

            // First trough below the threshold, rather than the deepest one. Taking the deepest is what produces octave errors,
            // because a signal that repeats every period also repeats every two periods.
            const float threshold = 0.15f;
            var best = -1;
            for (var t = tauMin; t <= tauMax; t++)
            {
                if (normalised[t] >= threshold) continue;
                while (t + 1 <= tauMax && normalised[t + 1] < normalised[t]) t++;
                best = t;
                break;
            }

            if (best < 0)
            {
                // Nothing crossed the threshold. Fall back to the shallowest trough, and let the low clarity say so.
                var lowest = float.MaxValue;
                for (var t = tauMin; t <= tauMax; t++)
                {
                    if (normalised[t] >= lowest) continue;
                    lowest = normalised[t];
                    best = t;
                }
                if (best < 0 || lowest > 0.6f) return false;
            }

            tau = Interpolate(normalised, best, tauMin, tauMax);
            clarity = Mathf.Clamp01(1f - normalised[best]);
            return tau > 0f;
        }

        /// <summary>Fits a parabola through the trough and its neighbours, so the period is not limited to whole samples.</summary>
        static float Interpolate(float[] values, int index, int min, int max)
        {
            if (index <= min || index >= max) return index;

            var a = values[index - 1];
            var b = values[index];
            var c = values[index + 1];
            var denominator = a + c - 2f * b;
            if (Mathf.Abs(denominator) < 1e-9f) return index;

            return index + 0.5f * (a - c) / denominator;
        }

        /// <summary>
        /// YIN tends to lock onto a subharmonic when the fundamental's trough is shallow relative to a strong
        /// 2nd or 3rd harmonic. Goertzel confirms which octave is spectrally dominant and returns that frequency.
        /// </summary>
        internal static float CorrectOctave(float[] signal, int start, int window, float freq, float rate, int tauMin)
        {
            var f = freq;
            for (var octave = 0; octave < 4; octave++)
            {
                var candidate = f * 2f;
                if (candidate > 1000f) break;
                var tauCandidate = rate / candidate;
                if (tauCandidate < (float)tauMin) break;
                var pCurrent = Goertzel(signal, start, window, f, (int)rate);
                var pCandidate = Goertzel(signal, start, window, candidate, (int)rate);
                if (pCandidate > pCurrent * 1.4f)
                    f = candidate;
                else
                    break;
            }
            return f;
        }

        static float Goertzel(float[] sig, int start, int n, float freq, int sr)
        {
            var k = 2f * Mathf.PI * freq / sr;
            var coeff = 2f * Mathf.Cos(k);
            var s0 = 0f;
            var s1 = 0f;
            var s2 = 0f;
            for (var i = 0; i < n; i++)
            {
                s0 = sig[start + i] + coeff * s1 - s2;
                s2 = s1;
                s1 = s0;
            }
            return s1 * s1 + s2 * s2 - coeff * s1 * s2;
        }

        internal static float[] Downsample(float[] input, int sampleRate, out int newRate)
        {
            var factor = Mathf.Max(1, sampleRate / 12000);
            newRate = sampleRate / factor;
            if (factor == 1) return input;

            var length = input.Length / factor;
            var output = new float[length];
            for (var i = 0; i < length; i++)
            {
                // Averaging rather than picking every nth sample, so the discarded band does not fold back in as noise.
                var sum = 0f;
                for (var k = 0; k < factor; k++) sum += input[i * factor + k];
                output[i] = sum / factor;
            }

            return output;
        }

        internal static float Rms(float[] x, int start, int count)
        {
            var sum = 0.0;
            for (var i = 0; i < count; i++) sum += x[start + i] * (double)x[start + i];
            return Mathf.Sqrt((float)(sum / count));
        }
    }
}
