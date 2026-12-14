using System;
using UnityEngine;

namespace Dffrnt.Analysis
{
    // Absolute pitch across a whole clip, measured in short steps (HopSeconds) with the same YIN core as PitchDetector.
    // Built once (e.g. at edit time, on a background thread) and then queried instantly for any time range with Estimate.
    // Plain managed code with no Unity object access, so Build is safe to run off the main thread.
    public sealed class PitchMap
    {
        public const float HopSeconds = 0.025f;

        // A range counts as pitched when its estimate is at least this confident (same threshold as PitchEstimate).
        public const float PitchedConfidence = 0.5f;

        readonly float[] m_Midi;     // fractional MIDI note per step; NaN when the step was silent or not periodic
        readonly float[] m_Clarity;  // YIN clarity per step (0..1); 0 when there is no pitch

        public int StepCount => m_Midi.Length;
        public float DurationSeconds { get; }

        PitchMap(float[] midi, float[] clarity, float durationSeconds)
        {
            m_Midi = midi;
            m_Clarity = clarity;
            DurationSeconds = durationSeconds;
        }

        public static PitchMap Build(float[] mono, int sampleRate, float minHz = 50f, float maxHz = 1000f)
        {
            if (mono == null || mono.Length == 0 || sampleRate <= 0)
                return new PitchMap(Array.Empty<float>(), Array.Empty<float>(), 0f);

            // Pitch tops out around a kilohertz, so analyse at roughly 12 kHz (as PitchDetector does).
            var signal = PitchDetector.Downsample(mono, sampleRate, out var rate);

            var tauMin = Mathf.Max(2, Mathf.FloorToInt(rate / maxHz));
            var tauMax = Mathf.CeilToInt(rate / minHz);
            var window = tauMax * 2;
            var hop = Mathf.Max(1, Mathf.RoundToInt(rate * HopSeconds));
            var steps = Mathf.Max(1, Mathf.CeilToInt(signal.Length / (float)hop));

            var midi = new float[steps];
            var clarity = new float[steps];
            var difference = new float[tauMax + 1];
            var normalised = new float[tauMax + 1];
            var lastStart = signal.Length - window - tauMax - 1;

            for (var i = 0; i < steps; i++)
            {
                midi[i] = float.NaN;

                // Centre each analysis window on its step; clamp near the ends so the window always fits.
                var start = Mathf.Clamp(i * hop + hop / 2 - window / 2, 0, Mathf.Max(0, lastStart));
                if (lastStart < 0) continue;                                     // clip shorter than one window
                if (PitchDetector.Rms(signal, start, window) < 0.005f) continue; // near-silence

                if (!PitchDetector.AnalyseWindow(signal, start, window, tauMin, tauMax, difference, normalised, out var tau, out var c)) continue;

                midi[i] = 69f + 12f * Mathf.Log(PitchDetector.CorrectOctave(signal, start, window, rate / tau, rate, tauMin) / 440f, 2f);
                clarity[i] = c;
            }

            return new PitchMap(midi, clarity, mono.Length / (float)sampleRate);
        }

        // Clarity-weighted median pitch (fractional MIDI note) over a time range.
        // Confidence is the clarity-weighted share of pitched steps in the range that agree with the median
        // (within half a semitone); silent or non-periodic steps are excluded rather than counted against it.
        // Returns false when the range has no pitched steps at all.
        public bool Estimate(float startSeconds, float endSeconds, out float midiNote, out float confidence)
        {
            midiNote = 0f;
            confidence = 0f;
            if (StepCount == 0) return false;

            if (endSeconds < startSeconds) (startSeconds, endSeconds) = (endSeconds, startSeconds);
            var first = Mathf.Clamp(Mathf.FloorToInt(startSeconds / HopSeconds), 0, StepCount - 1);
            var last = Mathf.Clamp(Mathf.CeilToInt(endSeconds / HopSeconds), first, StepCount - 1);
            var total = last - first + 1;

            var notes = new float[total];
            var weights = new float[total];
            var count = 0;
            var weightSum = 0f;
            for (var i = first; i <= last; i++)
            {
                if (float.IsNaN(m_Midi[i]) || m_Clarity[i] < PitchedConfidence) continue;
                notes[count] = m_Midi[i];
                weights[count] = m_Clarity[i];
                weightSum += m_Clarity[i];
                count++;
            }
            if (count == 0) return false;

            // Weighted median: sort by note, then walk until half the total weight is passed.
            Array.Sort(notes, weights, 0, count);
            var half = weightSum * 0.5f;
            var running = 0f;
            var median = notes[count - 1];
            for (var i = 0; i < count; i++)
            {
                running += weights[i];
                if (running >= half) { median = notes[i]; break; }
            }

            var agreeing = 0f;
            for (var i = 0; i < count; i++)
                if (Mathf.Abs(notes[i] - median) <= 0.5f) agreeing += weights[i];

            midiNote = median;
            confidence = Mathf.Clamp01(agreeing / weightSum);
            return true;
        }
    }
}
