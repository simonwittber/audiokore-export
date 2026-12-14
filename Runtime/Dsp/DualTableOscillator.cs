using Dffrnt.AudioKore.Sources;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Wavetable-morph oscillator: reads TWO sources and crossfades between them. 'mix'
    // (0 = source A, 1 = source B) is a plain per-call param, so the caller can modulate
    // it (e.g. with an LFO) to morph between the two tables over time.
    //
    // Each source is read in its OWN sample domain and advanced 1 * increment sample per
    // frame, exactly like TableOscillator. That means each baked loop plays at its native
    // pitch REGARDLESS of the other table's length: at mix = 0 the output is identical to
    // a TableOscillator on A, at mix = 1 identical to one on B. (A shared normalised phase
    // divided by max(len) would detune the shorter loop by len/max(len) — an octave down
    // when one table is twice the other.) SampleSource.Read wraps internally, so a single
    // shared sample-position phase reads each table at position mod its own length.
    //
    // The crossfade is linear (equal-power would over-boost the middle for correlated
    // tables). Pitch/rate work exactly like TableOscillator.
    public partial struct DualTableOscillator : IDspNode
    {
        [System.Serializable]
        public partial struct Params
        {
            public float pitchSemitones;
            public float rate;
            [UnityEngine.Range(0f, 1f)] public float mix;       // 0 = A, 1 = B (modulate this)
            [UnityEngine.Range(0f, 1f)] public float amplitude;

            public static Params Default => new Params
            {
                pitchSemitones = 0f,
                rate = 1f,
                mix = 0f,
                amplitude = 0.8f
            };

        }

        public Params p;

        // Phase in SAMPLES (not normalised): advances by 'increment' per frame like
        // TableOscillator, wrapped against the longest table so it never grows unbounded.
        double phase;
        float sampleRate;

        public DualTableOscillator(float sampleRate, Params p)
        {
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            phase = 0.0;
        }

        // Read both sources at the current sample position (each wraps in its own length),
        // crossfade by mix, then advance one increment. Both loops advance at the same
        // sample rate, so each plays at its own native pitch.
        public float Next(in SampleSource a, in SampleSource b)
        {
            var lenA = a.Length;
            var lenB = b.Length;
            if (lenA <= 0 && lenB <= 0) return 0f;

            var increment = p.rate * math.pow(2f, p.pitchSemitones / 12f);

            var pos = (float)phase;
            var sampleA = lenA > 0 ? a.Read(pos) : 0f;
            var sampleB = lenB > 0 ? b.Read(pos) : 0f;

            var mix = math.saturate(p.mix);
            var sample = math.lerp(sampleA, sampleB, mix) * p.amplitude;

            // Advance one sample-increment and wrap against the longer table (both loops
            // stay phase-aligned at the start of each of the longer table's cycles).
            var wrap = math.max(1, math.max(lenA, lenB));
            phase += increment;
            while (phase >= wrap) phase -= wrap;
            while (phase < 0.0) phase += wrap;

            return sample;
        }
    }
}
