using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Stereo low cut (high-pass) at a fixed 24 dB/octave: a 4th-order Butterworth built from two TPT high-pass stages.
    // The stage resonances (0.541 and 1.307) are the Butterworth pair, so the passband stays flat and the cutoff sits at -3 dB.
    // Stable for any cutoff (same TPT structure as StateVariableFilter).
    public partial struct LowCut : IDspNode
    {
        // Cutoff slider limits, shared by the [LogRange] attribute and anything that modulates the cutoff.
        // The floor sits below the absolute pitch a sub grain reaches when the source's own bass is
        // pitched down (sample content at ~40 Hz lands near 10 Hz at sub rate), so the smallest level
        // passes the sub untouched.
        public const float MinCutoffHz = 5f;
        public const float MaxCutoffHz = 500f;

        const float k_Q1 = 0.5411961f;
        const float k_Q2 = 1.3065630f;

        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [LogRange(MinCutoffHz, MaxCutoffHz)] public float cutoffHz;

            public static Params Default => new Params
            {
                cutoffHz = 80f
            };

        }

        public Params p;

        float sampleRate;
        BypassFade m_Fade;

        // Coefficients, shared by both channels, recomputed only when the cutoff changes.
        float m_CachedCutoff;
        float m_K1, m_A11, m_A12, m_A13;
        float m_K2, m_A21, m_A22, m_A23;

        // Integrator states: two stages per channel.
        float m_L1a, m_L1b, m_L2a, m_L2b;
        float m_R1a, m_R1b, m_R2a, m_R2b;

        public LowCut(float sampleRate, Params p)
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

            if (p.cutoffHz != m_CachedCutoff) UpdateCoefficients();

            var wetL = HighPass(HighPass(inL, ref m_L1a, ref m_L1b, m_K1, m_A11, m_A12, m_A13), ref m_L2a, ref m_L2b, m_K2, m_A21, m_A22, m_A23);
            var wetR = HighPass(HighPass(inR, ref m_R1a, ref m_R1b, m_K1, m_A11, m_A12, m_A13), ref m_R2a, ref m_R2b, m_K2, m_A21, m_A22, m_A23);

            // Self-heal: if the state ever diverged (e.g. from a non-finite input), reset it so audio recovers.
            if (!math.isfinite(wetL) || !math.isfinite(wetR))
            {
                m_L1a = m_L1b = m_L2a = m_L2b = 0f;
                m_R1a = m_R1b = m_R2a = m_R2b = 0f;
                outL = inL;
                outR = inR;
                return;
            }

            var mix = m_Fade.Next(target);
            outL = math.lerp(inL, wetL, mix);
            outR = math.lerp(inR, wetR, mix);
        }

        // One TPT state-variable stage, returning its high-pass output.
        static float HighPass(float x, ref float ic1, ref float ic2, float k, float a1, float a2, float a3)
        {
            var v3 = x - ic2;
            var v1 = a1 * ic1 + a2 * v3;
            var v2 = ic2 + a2 * ic1 + a3 * v3;
            ic1 = 2f * v1 - ic1;
            ic2 = 2f * v2 - ic2;
            return x - k * v1 - v2;
        }

        void UpdateCoefficients()
        {
            m_CachedCutoff = p.cutoffHz;
            var cutoff = math.clamp(p.cutoffHz, MinCutoffHz, math.min(MaxCutoffHz, 0.49f * sampleRate));
            var g = math.tan(math.PI * cutoff / sampleRate);

            m_K1 = 1f / k_Q1;
            m_A11 = 1f / (1f + g * (g + m_K1));
            m_A12 = g * m_A11;
            m_A13 = g * m_A12;

            m_K2 = 1f / k_Q2;
            m_A21 = 1f / (1f + g * (g + m_K2));
            m_A22 = g * m_A21;
            m_A23 = g * m_A22;
        }
    }
}
