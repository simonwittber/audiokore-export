using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    public enum Waveform : byte
    {
        Sine,
        Saw,
        Square,
        Triangle,
        // Appended last: the values are serialized (byte enums, append-only).
        Pulse,
        Supersaw
    }

    // Stateless waveform lookup: given a normalized phase [0,1), return the bipolar
    // sample. Use this when phase is owned elsewhere (e.g. per-voice in VoiceAllocator).
    // For a self-contained oscillator that owns its own phase, use Oscillator.
    public static class Waveshape
    {
        public static float Sample(Waveform wave, float phase)
        {
            switch (wave)
            {
                case Waveform.Saw: return 2f * phase - 1f;
                case Waveform.Square: return phase < 0.5f ? 1f : -1f;
                case Waveform.Triangle: return 4f * math.abs(phase - 0.5f) - 1f;
                case Waveform.Pulse: return Pulse(p: phase, 0.25f);
                // The supersaw needs one phase per unison saw; this phaseless lookup has only
                // the caller's one, so it degrades to a saw (the poly source's WaveOsc owns
                // unison phases and plays the real thing).
                case Waveform.Supersaw: return 2f * phase - 1f;
                default: return math.sin(phase * 2f * math.PI);
            }
        }

        // The band-limited sample of a waveform at a normalized phase [0,1): the classic
        // shapes' sharp edges (the saw's wrap, the square's two transitions, the pulse's two
        // edges) are smoothed by a polyBLEP over 'dt' — the phase's per-sample increment
        // (frequency / sample rate) — so the harmonics above Nyquist are never generated and a
        // high note's naive ramp does not fold back down as inharmonic aliasing. The sine is
        // pure and the triangle is continuous (its corners' harmonics already fall off as
        // 1/n²), so neither needs a correction. The pulse's 'width' is its high duty cycle;
        // the supersaw degrades to a saw here for the same single-phase reason as above.
        public static float SampleBandLimited(Waveform wave, double phase, float dt, float pulseWidth = 0.25f)
        {
            var p = (float)phase;
            dt = math.clamp(dt, 1e-6f, 1f);
            switch (wave)
            {
                case Waveform.Saw: return Ramp(p) - PolyBlep(p, dt);
                case Waveform.Square:
                {
                    // A square is the difference of two saws half a period apart: each edge
                    // gets its own wrap's correction.
                    var w = p + 0.5f;
                    w -= math.floor(w);
                    return (Ramp(p) - PolyBlep(p, dt)) - (Ramp(w) - PolyBlep(w, dt));
                }
                case Waveform.Pulse: return Pulse(p, math.clamp(pulseWidth, 0.05f, 0.95f), dt);
                case Waveform.Triangle: return 4f * math.abs(p - 0.5f) - 1f;
                default: return math.sin(p * 2f * math.PI);
            }
        }

        // The pulse of duty cycle 'width' (the fraction of the period spent high): the
        // difference of two saws 'width' apart, normalized so the larger excursion reaches
        // ±1 (for width <= 0.5 that is the top; above 0.5 the low level is the extreme).
        // Naive, unless 'dt' is given — then both edges get
        // their polyBLEP correction like the square's.
        static float Pulse(float p, float width, float dt = 0f)
        {
            var w = p + width;
            w -= math.floor(w);
            var raw = (Ramp(p) - (dt > 0f ? PolyBlep(p, dt) : 0f))
                    - (Ramp(w) - (dt > 0f ? PolyBlep(w, dt) : 0f));
            return raw * (0.5f / math.max(width, 1f - width));
        }

        // The naive saw ramp, [0,1) -> [-1,1]: the shape whose wrap the polyBLEP corrects.
        static float Ramp(float p) => 2f * p - 1f;

        // The polyBLEP correction at the wrap: over the dt-wide window either side of the
        // discontinuity, a piecewise-polynomial step replaces the naive jump, so the corrected
        // samples read as if the edge had been band-limited before sampling.
        static float PolyBlep(float p, float dt)
        {
            if (p < dt) { var t = p / dt; return t + t - t * t - 1f; }
            if (p > 1f - dt) { var t = (p - 1f) / dt; return t * t + t + t + 1f; }
            return 0f;
        }
    }

    // A self-contained oscillator that owns and advances its own phase. For voices
    // whose phase is managed externally, sample Waveshape directly instead.
    public partial struct Oscillator : IDspNode
    {
        [System.Serializable]
        public partial struct Params
        {
            public Waveform wave;
            public float frequencyHz;
            public float amplitude;

        }

        public Params p;
        float phase;

        float sampleRate;

        public Oscillator(float sampleRate, Params p)
        {
            this.sampleRate = sampleRate;
            this.p = p;
            phase = 0f;
        }

        public float Next()
        {
            var sample = Waveshape.Sample(p.wave, phase) * p.amplitude;
            phase += p.frequencyHz / sampleRate;
            phase -= math.floor(phase);
            return sample;
        }
    }
}
