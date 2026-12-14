using System;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // The contract the LfoStateGenerator codes against: a node marked [GenerateLfos] gets its
    // Sweep routes' state, advance/evaluate/apply and telemetry writes emitted (one Lfos slot,
    // one LfoLive value and one Apply<Name> per [Modulated] Sweep field in its Params), so a
    // swept route costs only its Params declaration and the line that reads its live value.

    // Opts a DSP node into the generated LFO machinery. The node's own xorshift stream stays
    // hand-written (it is shared with the node's other randomness — pluck noise, say) and is
    // handed to StepLfos by ref, per LfoMath's rule that the caller owns everything the maths
    // touches. Routes the generator cannot carry (banked phases, arrays of Sweeps) simply stay
    // hand-written: only the opted-in node's walkable routes are emitted.
    [AttributeUsage(AttributeTargets.Struct)]
    public class GenerateLfosAttribute : Attribute
    {
    }

    // The clock one generated LFO step advances by: the sample rate the random walks filter
    // against, the seconds this call spans (one sample, one block, one clock step — whatever
    // granularity the caller runs at) and the clock grid's steps per second (1 when the route
    // is unsynced; see LfoMath.SmoothRandom). One struct, so the per-sample, per-block and
    // per-step callers share one generated signature.
    public readonly struct LfoTime
    {
        public readonly float sampleRate;
        public readonly float dt;             // the seconds this call advances
        public readonly float stepsPerSecond; // the clock grid's steps per second (1 when unsynced)

        LfoTime(float sampleRate, float dt, float stepsPerSecond)
        {
            this.sampleRate = sampleRate;
            this.dt = dt;
            this.stepsPerSecond = stepsPerSecond;
        }

        // One sample at the given rate: the voices' per-sample routes.
        public static LfoTime PerSample(float sampleRate) =>
            new LfoTime(sampleRate, 1f / math.max(1f, sampleRate), 1f);

        // Any span: a block (frames / rate) or a clock-synced step.
        public static LfoTime Span(float sampleRate, float dt, float stepsPerSecond = 1f) =>
            new LfoTime(sampleRate, dt, stepsPerSecond);
    }
}
