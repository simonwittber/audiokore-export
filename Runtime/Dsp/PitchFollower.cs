using Unity.Collections;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Realtime pitch tracker built on YIN, the same time-domain autocorrelation method
    // PitchDetector uses at import time. Passes audio through unmodified and exposes the
    // detected fundamental via FrequencyHz / MidiNote / Confidence (and telemetry for the
    // editor), so it can drive other nodes from a source's pitch.
    //
    // Cost: one YIN pass is O(tauMax * window), which is far too heavy per sample. The input
    // is averaged down to an analysis domain of at most 12 kHz, and YIN re-runs only once per
    // updateMs against a ring buffer of that decimated mono signal. Between runs the output
    // holds, with a one-pole smoothing in semitone space so glides track smoothly.
    public partial struct PitchFollower : IDspNode
    {
        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;

            // Fundamental range to track. The analysis domain is sized for the full slider
            // ranges, so any value in them works at runtime without reallocation.
            [LogRange(30f, 2000f)] public float minHz;
            [LogRange(100f, 4000f)] public float maxHz;

            // How often YIN re-runs (ms). Lower tracks faster at higher CPU cost.
            [UnityEngine.Range(5f, 100f)] public float updateMs;

            // One-pole smoothing of the output frequency in semitone space (ms time
            // constant). 0 = raw per-run value with no glide.
            [UnityEngine.Range(0f, 200f)] public float smoothMs;

            public static Params Default => new Params
            {
                minHz = 60f,
                maxHz = 1000f,
                updateMs = 25f,
                smoothMs = 30f
            };

        }

        // Runtime-only telemetry for the editor.
        public struct Telemetry
        {
            public float frequencyHz;
            public int midiNote;
            public float confidence;
        }

        public Params p;
        public Telemetry telemetry;

        AudioMemory m_Memory;
        AudioMemoryPointer<float> m_Signal;     // decimated mono ring buffer (analysis domain)
        AudioMemoryPointer<float> m_Difference; // YIN d(t), sized for the worst-case tauMax
        AudioMemoryPointer<float> m_Normalised; // cumulative-mean-normalised d(t)

        float m_SampleRate;
        float m_AnalyseRate;  // analysis-domain rate (<= 12 kHz)
        int m_Factor;         // input samples per analysis sample
        int m_WorstTauMax;    // tauMax at the slider's lowest minHz, for buffer sizing

        int m_Cursor;         // next write position in m_Signal
        int m_GroupCount;     // input samples accumulated into the current average group
        float m_GroupSum;
        long m_DsWritten;     // total analysis-domain samples written (fill tracking)
        int m_UpdateCountdown; // input samples until the next YIN run

        float m_Semi;         // smoothed output, semitones relative to A4
        bool m_HasPitch;      // a trustworthy pitch has been found at least once
        float m_Confidence;   // latest clarity (0..1), decays while holding

        BypassFade m_Fade;

        public PitchFollower(float sampleRate, ref AudioMemory memory, Params p)
        {
            this = default;
            m_SampleRate = math.max(1f, sampleRate);
            this.p = p;

            // Decimate to at most 12 kHz: fundamentals top out well under a kilohertz, so most
            // of the sample rate is wasted work. Averaging (not picking) keeps the discarded
            // band from folding back in as noise.
            m_Factor = math.max(1, (int)(m_SampleRate / 12000f));
            m_AnalyseRate = m_SampleRate / m_Factor;

            // Size for the full slider range so runtime param changes never overflow buffers.
            m_WorstTauMax = (int)math.ceil(m_AnalyseRate / 30f);
            var span = 2 * m_WorstTauMax + m_WorstTauMax; // window (= 2*tauMax) plus tauMax

            m_Signal = memory.AllocateArray<float>(span);
            m_Difference = memory.AllocateArray<float>(m_WorstTauMax + 1);
            m_Normalised = memory.AllocateArray<float>(m_WorstTauMax + 1);

            m_UpdateCountdown = 1; // first run as soon as the buffer is full
            m_Fade.Configure(m_SampleRate);
        }

        // Capture the arena after all setup allocation is done (after Seal), so the stored
        // copy's buffer pointer is stable. Call before Process.
        public void Bind(AudioMemory memory) => m_Memory = memory;

        // Most recent detected fundamental in hertz, 0 when nothing pitched was found.
        public float FrequencyHz
        {
            get
            {
                if (!m_HasPitch || m_Confidence < 0.15f) return 0f;
                var f = 440f * math.pow(2f, m_Semi / 12f);
                return math.clamp(f, p.minHz, p.maxHz);
            }
        }

        public int MidiNote => FrequencyHz > 0f
            ? (int)math.round(69f + 12f * math.log2(FrequencyHz / 440f))
            : 0;

        // How periodic the material is, 0..1. Decays while holding on silence/noise so a
        // stopped source stops reporting pitch instead of freezing on its last note.
        public float Confidence => m_HasPitch ? math.saturate(m_Confidence) : 0f;

        public void Process(float inputL, float inputR, out float outputL, out float outputR)
        {
            var bypassTarget = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(bypassTarget))
            {
                outputL = inputL;
                outputR = inputR;
                return;
            }

            // Downmix and decimate into the analysis ring buffer.
            m_GroupSum += (inputL + inputR) * 0.5f;
            if (++m_GroupCount >= m_Factor)
            {
                m_GroupCount = 0;
                var buf = m_Memory.View(m_Signal);
                buf[m_Cursor] = m_GroupSum / m_Factor;
                m_GroupSum = 0f;
                m_Cursor++;
                if (m_Cursor >= buf.Length) m_Cursor = 0;
                m_DsWritten++;
            }

            // Re-run YIN on a fixed cadence, once the ring buffer holds a full span.
            if (--m_UpdateCountdown <= 0 && m_DsWritten >= m_Signal.count)
            {
                RunYin();
                var updateSamples = (int)math.max(1f, math.round(p.updateMs * 0.001f * m_SampleRate));
                m_UpdateCountdown = updateSamples;
            }

            // Smooth the output in semitone space: pitch is logarithmic, so a one-pole here
            // tracks glides without the upward bias a hertz-domain average would have.
            if (m_HasPitch)
            {
                var coeff = p.smoothMs <= 0f ? 1f : 1f - math.exp(-1f / (p.smoothMs * 0.001f * m_SampleRate));
                m_Semi += (m_TargetSemi - m_Semi) * coeff;
            }

            telemetry.frequencyHz = FrequencyHz;
            telemetry.midiNote = MidiNote;
            telemetry.confidence = Confidence;

            // Analysis node: the output is always identical to the input, so there is no
            // wet/dry difference to crossfade. The fade only drives the steady-state skip
            // in CanSkip above (Next must run for that state machine to advance).
            m_Fade.Next(bypassTarget);
            outputL = inputL;
            outputR = inputR;
        }

        float m_TargetSemi; // latest accepted YIN answer, semitones relative to A4

        void RunYin()
        {
            var lo = math.min(p.minHz, p.maxHz);
            var hi = math.max(p.minHz, p.maxHz);
            if (hi <= 0f) return;

            var tauMin = math.max(2, (int)math.floor(m_AnalyseRate / hi));
            var tauMax = math.min(m_WorstTauMax, (int)math.ceil(m_AnalyseRate / lo));
            if (tauMin >= tauMax) return; // degenerate range: hold the last answer

            var window = 2 * tauMax;
            var span = window + tauMax;
            var buf = m_Memory.View(m_Signal);
            var length = buf.Length;

            // Contiguous read of the most recent 'span' analysis samples, ending at the
            // write cursor. The ring has wrapped at least once (m_DsWritten >= length), so
            // every index below is valid history. baseIndex + k never reaches 2*length
            // (k < span <= length), so one fold-back suffices per access.
            var baseIndex = m_Cursor - span + 1;
            while (baseIndex < 0) baseIndex += length;

            // Skip near-silence: analysing it produces a confident answer about nothing.
            var rmsSum = 0f;
            for (var j = 0; j < window; j++)
            {
                var i = baseIndex + j; if (i >= length) i -= length;
                var s = buf[i];
                rmsSum += s * s;
            }
            if (math.sqrt(rmsSum / window) < 0.005f)
            {
                m_Confidence *= 0.9f; // decay while holding, so silence stops reporting pitch
                return;
            }

            var d = m_Memory.View(m_Difference);
            var n = m_Memory.View(m_Normalised);

            // Squared difference between the signal and itself delayed by tau: a period shows up as a trough.
            for (var t = 1; t <= tauMax; t++)
            {
                var sum = 0f;
                for (var j = 0; j < window; j++)
                {
                    var i = baseIndex + j; if (i >= length) i -= length;
                    var k = i + t; if (k >= length) k -= length;
                    var diff = buf[i] - buf[k];
                    sum += diff * diff;
                }
                d[t] = sum;
            }

            // Cumulative mean normalisation. Without it the trough at tau = 0 always wins and every answer is nonsense.
            n[0] = 1f;
            var running = 0f;
            for (var t = 1; t <= tauMax; t++)
            {
                running += d[t];
                n[t] = running > 0f ? d[t] * t / running : 1f;
            }

            // First trough below the threshold, rather than the deepest one. Taking the deepest is what produces octave errors,
            // because a signal that repeats every period also repeats every two periods.
            const float threshold = 0.15f;
            var best = -1;
            for (var t = tauMin; t <= tauMax; t++)
            {
                if (n[t] >= threshold) continue;
                while (t + 1 <= tauMax && n[t + 1] < n[t]) t++;
                best = t;
                break;
            }

            float clarity;
            if (best < 0)
            {
                // Nothing crossed the threshold. Fall back to the shallowest trough, and let the low clarity say so.
                var lowest = float.MaxValue;
                for (var t = tauMin; t <= tauMax; t++)
                {
                    if (n[t] >= lowest) continue;
                    lowest = n[t];
                    best = t;
                }
                if (best < 0 || lowest > 0.6f) return; // unpitched: hold the last answer
                clarity = math.clamp(1f - lowest, 0f, 1f);
            }
            else
            {
                clarity = math.clamp(1f - n[best], 0f, 1f);
            }

            // A trough at the very edge of the search range is unconfirmed: the curve was still
            // descending there (e.g. a note just below minHz), so it says "more similar toward
            // the edge", not "periodic". Without this, such a signal reports exactly
            // analyseRate/tauMax = minHz no matter what its real pitch is.
            if (best >= tauMax) return;

            var tau = Interpolate(n, best, tauMin, tauMax);
            if (tau <= 0f) return;

            m_TargetSemi = 12f * math.log2(m_AnalyseRate / tau / 440f);

            // A jump of more than a tritone is an octave/harmonic confusion or a new note:
            // snap instead of gliding across the gap.
            if (!m_HasPitch || math.abs(m_TargetSemi - m_Semi) > 6f) m_Semi = m_TargetSemi;

            m_Confidence = clarity;
            m_HasPitch = true;
        }

        // Fits a parabola through the trough and its neighbours, so the period is not limited to whole samples.
        static float Interpolate(NativeArray<float> values, int index, int min, int max)
        {
            if (index <= min || index >= max) return index;

            var a = values[index - 1];
            var b = values[index];
            var c = values[index + 1];
            var denominator = a + c - 2f * b;
            if (math.abs(denominator) < 1e-9f) return index;

            return index + 0.5f * (a - c) / denominator;
        }
    }
}
