using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    public enum LfoShape : byte
    {
        Sine,
        Triangle,
        Saw,
        Square,
        SmoothRandom,
        Pulse // like Square, but the high/low split is set by pulseWidth instead of fixed at 50/50
    }

    public partial struct Lfo : IDspNode
    {
        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            public LfoShape shape;
            [LogRange(0.0001f, 40f)] public float rateHz;

            // When on, one cycle lasts one step of 'subdivision' at the rhythm's tempo, and the phase follows the clock (the owner feeds it to NextAt).
            // When off, the LFO free-runs at rateHz.
            public bool clockSync;
            public Subdivision subdivision;

            // How far the LFO swings, as a fraction of the target slider's travel (0.2 = +/-20% of the slider).
            // Next() returns the shape scaled by depth; the host applies it to its target (see SliderTravel).
            [UnityEngine.Range(0f, 1f)] public float depth;

            // Pulse only: the fraction of each cycle spent high (0.5 = the same as Square).
            [UnityEngine.Range(0.01f, 0.99f)] public float pulseWidth;

            public static Params Default => new Params
            {
                bypass = false,
                shape = LfoShape.Sine,
                rateHz = 0.5f,
                clockSync = false,
                subdivision = Subdivision.Quarter,
                depth = 1f,
                pulseWidth = 0.5f
            };

        }

        public Params p;

        float phase;
        float randomFrom;
        float randomTo;
        uint rng;

        float sampleRate;

        public Lfo(float sampleRate, Params p, uint seed = 0x9E3779B9u)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            rng = seed == 0u ? 1u : seed;
            randomTo = NextRandomBipolar();
        }

        // One output sample in [-depth, depth]; 0 when bypassed.
        public float Next()
        {
            if (p.bypass) return 0f;
            var value = Shape(phase);
            Advance(p.rateHz / sampleRate);
            return Map(value);
        }

        // One output sample with the phase (0..1) set from outside, so the LFO stays locked to the clock.
        // A new random target is picked each time the phase wraps round.
        public float NextAt(float phase01)
        {
            if (p.bypass) return 0f;
            if (phase01 < phase)
            {
                randomFrom = randomTo;
                randomTo = NextRandomBipolar();
            }
            phase = phase01;
            return Map(Shape(phase));
        }

        // Advance 'frames' at once, returning the value at the start of the run.
        public float NextBlock(int frames)
        {
            if (p.bypass) return 0f;
            var value = Shape(phase);
            Advance(p.rateHz / sampleRate * math.max(1, frames));
            return Map(value);
        }

        void Advance(float increment)
        {
            phase += increment;
            while (phase >= 1f)
            {
                phase -= 1f;
                randomFrom = randomTo;
                randomTo = NextRandomBipolar();
            }
        }

        float Shape(float phase01)
        {
            switch (p.shape)
            {
                case LfoShape.Triangle: return 4f * math.abs(phase01 - 0.5f) - 1f;
                case LfoShape.Saw: return 2f * phase01 - 1f;
                case LfoShape.Square: return phase01 < 0.5f ? 1f : -1f;
                case LfoShape.Pulse: return phase01 < p.pulseWidth ? 1f : -1f;
                case LfoShape.SmoothRandom:
                    var t = phase01 * phase01 * (3f - 2f * phase01);
                    return math.lerp(randomFrom, randomTo, t);
                default: return math.sin(2f * math.PI * phase01);
            }
        }

        // Scale a bipolar shape value (-1..1) by depth.
        float Map(float value)
        {
            return value * p.depth;
        }

        float NextRandomBipolar()
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return (rng & 0xFFFFFF) / (float)0x1000000 * 2f - 1f;
        }
    }
}
