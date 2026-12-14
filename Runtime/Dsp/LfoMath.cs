using Dffrnt.AudioKore;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // The shared LFO engine: the periodic waveforms, the phase wrap and the smoothed random
    // walk, in one place (each swept node used to carry its own copy, drifting apart). The
    // caller owns everything the maths touches — the phase, the walk state and the xorshift
    // stream — so every node keeps its own randomness and its own call granularity (per
    // sample, per note, per clock step); only the maths itself is shared.
    public static class LfoMath
    {
        public const double Tau = 2.0 * math.PI;

        // Keep a phase in [0, tau): one conditional subtract instead of a per-sample fmod. The
        // per-sample increment is 2pi * rate / sampleRate — far below tau at any real sample
        // rate — so the loop runs at most once. Callers wrap at the increment site, so the
        // stored phase (and the float the waveforms are evaluated in) stays exact.
        public static double WrapPhase(double phase)
        {
            while (phase >= Tau) phase -= Tau;
            return phase;
        }

        // The vector form for phase banks (the engine's four points): floor-based, so any
        // magnitude lands in range in one step.
        public static double4 WrapPhase(double4 phase) => phase - Tau * math.floor(phase / Tau);

        // The xorshift uniform in [0, 1): the one white-noise source every LFO's walk (and any
        // other node randomness) draws from, ref'd so each node keeps its own stream. A zero
        // state would stay zero forever, so it reseeds — structs arrive default-constructed.
        public static float NextUniform(ref uint rng)
        {
            if (rng == 0u) rng = 0x9E3779B9u;
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return (rng & 0xFFFFFF) / (float)0x1000000;
        }

        // Smoothed random noise: white noise through a one-pole filter whose speed follows the
        // LFO rate (times stepsPerSecond — the engine's tempo-grid sync; per-sample callers pass
        // 1), so Random wanders at the chosen rate without ever jumping. The step is scaled for
        // a stationary AR(1) process (variance 1, whatever the rate), so the value keeps its
        // size over time — a plain random walk drifts without bound and a depth of 0.01 would
        // wander by half the source.
        public static float SmoothRandom(ref float state, ref uint rng, float rate, float stepsPerSecond, float sampleRate)
        {
            if (rate <= 0f) return state;
            var k = 1f - math.exp(-2f * math.PI * rate * stepsPerSecond / sampleRate);
            var a = 1f - k;
            state = state * a + (NextUniform(ref rng) * 2f - 1f) * math.sqrt(3f * (1f - a * a));
            return state;
        }

        // The waveform value (-1..1) of an LFO, from its type and phase (radians, double,
        // pre-wrapped to [0, tau) by the caller — see WrapPhase). Random keeps a smoothed random
        // walk in 'randomState', drawing from the caller's own stream. Pulse cuts at
        // 'pulseWidth' of the cycle, floored and ceiled to the same 0.01..0.99 band the UI's
        // slider keeps (a stale asset's zero-width must not pin the wave low).
        public static float Value(SpaceLfoType type, double phase, ref float randomState, ref uint rng,
            float rate, float sampleRate, float stepsPerSecond = 1f, float pulseWidth = 0.5f)
        {
            if (type == SpaceLfoType.Random)
                return SmoothRandom(ref randomState, ref rng, rate, stepsPerSecond, sampleRate);
            var f = (float)phase;
            switch (type)
            {
                case SpaceLfoType.Tri:
                {
                    var t = f / (2f * math.PI);
                    return 4f * math.abs(t - 0.5f) - 1f;
                }
                case SpaceLfoType.Saw:
                    return 2f * (f / (2f * math.PI)) - 1f;
                case SpaceLfoType.Square:
                    return math.sin(f) >= 0f ? 1f : -1f;
                case SpaceLfoType.Pulse:
                    return f / (2f * math.PI) < math.clamp(pulseWidth, 0.01f, 0.99f) ? 1f : -1f;
                case SpaceLfoType.Clipped:
                    // A sine boosted 1.5x and clamped to +-1: the shoulders flatten where |sin| > 2/3
                    // (about 27% of the cycle pinned at each rail), the rest is a 1.5x-steeper sine.
                    return math.clamp(math.sin(f) * 1.5f, -1f, 1f);
                default:
                    return math.sin(f);
            }
        }
    }
}
