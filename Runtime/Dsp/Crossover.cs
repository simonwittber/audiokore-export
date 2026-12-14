using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // A 3-way summing crossover: splits a stereo signal into low / mid / high bands that recombine
    // to the input exactly (a flat unity sum with zero phase error at the corners).
    //
    // Two 2nd-order (12 dB/oct) TPT low-pass filters at the corners, at Butterworth Q (1/sqrt2):
    //   L1 = LP2(loMid)   L2 = LP2(midHi)
    // The bands come from differences, which guarantees the sum:
    //   low  = L1
    //   mid  = L2 - L1
    //   high = in - L2
    //   low + mid + high = in   (exactly, for all frequencies)
    // mid is a 2nd-order (12 dB/oct) band-pass and high a 2nd-order (12 dB/oct) high-pass, both falling out of the two LPs.
    //
    // Stateless-per-channel (coefficients cached when the corners move); no arena, like LowCut.
    public partial struct Crossover : IDspNode
    {
        // Slider limits, shared by the [LogRange] attributes and anything that modulates the corners.
        public const float MinLoMidHz = 20f;
        public const float MaxLoMidHz = 2000f;
        public const float MinMidHiHz = 1000f;
        public const float MaxMidHiHz = 12000f;

        const float k_Q = 0.70710678f; // 1/sqrt2, 2nd-order Butterworth

        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [Row]
            [LogRange(MinLoMidHz, MaxLoMidHz)] public float loMidHz;
            [LogRange(MinMidHiHz, MaxMidHiHz)] public float midHiHz;

            public static Params Default => new Params
            {
                loMidHz = 250f,
                midHiHz = 4000f
            };

        }

        public Params p;

        float sampleRate;
        float m_Fc1, m_Fc2, m_SampleRate;
        float m_K, m_A11_1, m_A12_1, m_A13_1;
        float m_A11_2, m_A12_2, m_A13_2;

        // Two LP integrator states each, per channel.
        float m_L1La, m_L1Lb, m_L2La, m_L2Lb;
        float m_L1Ra, m_L1Rb, m_L2Ra, m_L2Rb;

        BypassFade m_Fade;

        public Crossover(float sampleRate, Params p)
        {
            this = default;
            p.loMidHz = math.clamp(p.loMidHz, MinLoMidHz, MaxLoMidHz);
            p.midHiHz = math.clamp(p.midHiHz, math.max(MinMidHiHz, p.loMidHz), MaxMidHiHz);
            this.p = p;
            this.sampleRate = math.max(1f, sampleRate);
            m_Fade.Configure(this.sampleRate);
        }

        // Splits one stereo sample into the three bands. When bypassed the whole signal goes to the
        // low band (full range) and the mid/high bands are silent.
        public void Process(float inL, float inR, out float lowL, out float lowR, out float midL, out float midR, out float highL, out float highR)
        {
            var target = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(target))
            {
                lowL = inL; lowR = inR;
                midL = 0f; midR = 0f;
                highL = 0f; highR = 0f;
                return;
            }

            UpdateCoefficients();

            var l1L = LowPass(inL, ref m_L1La, ref m_L1Lb, m_A11_1, m_A12_1, m_A13_1);
            var l1R = LowPass(inR, ref m_L1Ra, ref m_L1Rb, m_A11_1, m_A12_1, m_A13_1);
            var l2L = LowPass(inL, ref m_L2La, ref m_L2Lb, m_A11_2, m_A12_2, m_A13_2);
            var l2R = LowPass(inR, ref m_L2Ra, ref m_L2Rb, m_A11_2, m_A12_2, m_A13_2);

            var lowWetL = l1L;
            var lowWetR = l1R;
            var midWetL = l2L - l1L;
            var midWetR = l2R - l1R;
            var highWetL = inL - l2L;
            var highWetR = inR - l2R;

            // Self-heal: reset if the state diverged (e.g. a non-finite input) so audio recovers.
            if (!math.isfinite(lowWetL) || !math.isfinite(lowWetR) || !math.isfinite(midWetL) || !math.isfinite(midWetR) || !math.isfinite(highWetL) || !math.isfinite(highWetR))
            {
                Clear();
                m_Fade.Next(target);
                lowL = inL; lowR = inR;
                midL = 0f; midR = 0f;
                highL = 0f; highR = 0f;
                return;
            }

            var mix = m_Fade.Next(target);
            lowL = math.lerp(inL, lowWetL, mix);
            lowR = math.lerp(inR, lowWetR, mix);
            midL = math.lerp(0f, midWetL, mix);
            midR = math.lerp(0f, midWetR, mix);
            highL = math.lerp(0f, highWetL, mix);
            highR = math.lerp(0f, highWetR, mix);
        }

        public void Clear()
        {
            m_L1La = m_L1Lb = m_L2La = m_L2Lb = 0f;
            m_L1Ra = m_L1Rb = m_L2Ra = m_L2Rb = 0f;
        }

        // One 2nd-order TPT low-pass stage, returning its 2nd-order (low-pass) output v2.
        // v1 is the 1st-order output (−20 dB/dec); v2 is the 2nd-order (−40 dB/dec) which we need.
        static float LowPass(float x, ref float ic1, ref float ic2, float a11, float a12, float a13)
        {
            var v3 = x - ic2;
            var v1 = a11 * ic1 + a12 * v3;
            var v2 = ic2 + a12 * ic1 + a13 * v3;
            ic1 = 2f * v1 - ic1;
            ic2 = 2f * v2 - ic2;
            return v2;
        }

        void UpdateCoefficients()
        {
            var fc1 = math.clamp(p.loMidHz, MinLoMidHz, 0.49f * sampleRate);
            var fc2 = math.clamp(p.midHiHz, math.max(MinMidHiHz, fc1), 0.49f * sampleRate);

            if (fc1 == m_Fc1 && fc2 == m_Fc2 && sampleRate == m_SampleRate) return;
            m_Fc1 = fc1;
            m_Fc2 = fc2;
            m_SampleRate = sampleRate;
            m_K = 1f / k_Q;

            var g1 = math.tan(math.PI * fc1 / sampleRate);
            m_A11_1 = 1f / (1f + g1 * (g1 + m_K));
            m_A12_1 = g1 * m_A11_1;
            m_A13_1 = g1 * m_A12_1;

            var g2 = math.tan(math.PI * fc2 / sampleRate);
            m_A11_2 = 1f / (1f + g2 * (g2 + m_K));
            m_A12_2 = g2 * m_A11_2;
            m_A13_2 = g2 * m_A12_2;
        }
    }
}
