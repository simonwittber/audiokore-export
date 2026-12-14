using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Mid/side stereo widener with "bass mono".
    // The signal is split into mid (L+R)/2 and side (L-R)/2; the side is high-passed (bass mono) and scaled, then recombined.
    // The mid is never changed, so the mono sum stays the same at any width.
    // Width is stored as a change from normal so a zeroed (older) preset means "no change": 0 = unchanged, -1 = mono, +1 = side doubled.
    public partial struct StereoWidener : IDspNode
    {
        // Bass-mono slider limits; a cutoff below MinBassMonoHz (e.g. 0 in an older preset) turns bass mono off.
        public const float MinBassMonoHz = 20f;
        public const float MaxBassMonoHz = 500f;

        const float k_ButterworthQ = 0.70710678f;

        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [UnityEngine.Range(-1f, 1f)] public float width;                  // 0 = unchanged, -1 = mono, +1 = twice as wide
            [LogRange(MinBassMonoHz, MaxBassMonoHz)] public float bassMonoHz; // side content below this is removed

            public static Params Default => new Params
            {
                width = 0.25f,
                bassMonoHz = 120f
            };

        }

        public Params p;

        float sampleRate;
        BypassFade m_Fade;

        // High-pass on the side signal (12 dB/oct TPT stage), coefficients recomputed only when the cutoff changes.
        float m_CachedCutoff;
        float m_K, m_A1, m_A2, m_A3;
        float m_Ic1, m_Ic2;

        public StereoWidener(float sampleRate, Params p)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            m_CachedCutoff = -1f; // forces the first Process to build the coefficients
            m_Fade.Configure(this.sampleRate);
        }

        public void Process(float inL, float inR, out float outL, out float outR)
        {
            var target = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(target))
            {
                outL = inL;
                outR = inR;
                return;
            }

            var mid = 0.5f * (inL + inR);
            var side = 0.5f * (inL - inR);

            if (p.bassMonoHz >= MinBassMonoHz)
            {
                if (p.bassMonoHz != m_CachedCutoff) UpdateCoefficients();
                side = HighPass(side);
            }

            side *= math.max(0f, 1f + p.width);

            var wetL = mid + side;
            var wetR = mid - side;

            // Self-heal: if the filter state ever diverged (e.g. from a non-finite input), reset it so audio recovers.
            if (!math.isfinite(wetL) || !math.isfinite(wetR))
            {
                m_Ic1 = 0f;
                m_Ic2 = 0f;
                outL = inL;
                outR = inR;
                return;
            }

            var mix = m_Fade.Next(target);
            outL = math.lerp(inL, wetL, mix);
            outR = math.lerp(inR, wetR, mix);
        }

        float HighPass(float x)
        {
            var v3 = x - m_Ic2;
            var v1 = m_A1 * m_Ic1 + m_A2 * v3;
            var v2 = m_Ic2 + m_A2 * m_Ic1 + m_A3 * v3;
            m_Ic1 = 2f * v1 - m_Ic1;
            m_Ic2 = 2f * v2 - m_Ic2;
            return x - m_K * v1 - v2;
        }

        void UpdateCoefficients()
        {
            m_CachedCutoff = p.bassMonoHz;
            var cutoff = math.clamp(p.bassMonoHz, MinBassMonoHz, math.min(MaxBassMonoHz, 0.49f * sampleRate));
            var g = math.tan(math.PI * cutoff / sampleRate);
            m_K = 1f / k_ButterworthQ;
            m_A1 = 1f / (1f + g * (g + m_K));
            m_A2 = g * m_A1;
            m_A3 = g * m_A2;
        }
    }
}
