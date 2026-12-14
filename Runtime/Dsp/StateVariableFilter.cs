using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    public enum FilterMode : byte
    {
        Lowpass,
        Highpass,
        Bandpass,
        Notch
    }

    // Topology-preserving-transform (TPT) state-variable filter, after Zavalishin / Simper.
    // Stable for any resonance above zero and any cutoff below Nyquist, unlike the older Chamberlin form it replaced.
    public partial struct StateVariableFilter : IDspNode
    {
        // Cutoff slider limits, shared by the [LogRange] attribute and anything that modulates the cutoff.
        public const float MinCutoffHz = 20f;
        public const float MaxCutoffHz = 20000f;

        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            public FilterMode mode;
            [LogRange(MinCutoffHz, MaxCutoffHz)] public float cutoffHz;
            public float resonanceQ;

        }

        // Lowest resonance the filter uses; below this it is clamped (0 would mean infinite damping).
        public const float MinResonanceQ = 0.05f;
        public const float MaxResonanceQ = 20f;

        public Params p;

        // Integrator states.
        float ic1eq;
        float ic2eq;

        // Coefficients, recomputed only when cutoff, resonance or sample rate change.
        float m_A1, m_A2, m_A3, m_K;
        float m_CachedCutoff, m_CachedQ;

        float sampleRate;

        BypassFade m_Fade;

        public StateVariableFilter(float sampleRate, Params p)
        {
            this = default;
            this.sampleRate = sampleRate;
            this.p = p;
            m_CachedCutoff = -1f; // forces the first Process to build the coefficients
            m_Fade.Configure(math.max(1f, sampleRate));
        }

        public float Process(float input)
        {
            var bypassTarget = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(bypassTarget)) return input;

            if (p.cutoffHz != m_CachedCutoff || p.resonanceQ != m_CachedQ) UpdateCoefficients();

            var v3 = input - ic2eq;
            var v1 = m_A1 * ic1eq + m_A2 * v3;
            var v2 = ic2eq + m_A2 * ic1eq + m_A3 * v3;
            ic1eq = 2f * v1 - ic1eq;
            ic2eq = 2f * v2 - ic2eq;

            var low = v2;
            var band = v1;
            var high = input - m_K * v1 - v2;
            var notch = input - m_K * v1;

            // Self-heal: if the state ever diverged (e.g. from a non-finite input), reset it so audio recovers instead of staying dead.
            if (!math.isfinite(ic1eq) || !math.isfinite(ic2eq))
            {
                ic1eq = 0f;
                ic2eq = 0f;
                return input;
            }

            float wet;
            switch (p.mode)
            {
                case FilterMode.Highpass: wet = high; break;
                case FilterMode.Bandpass: wet = band; break;
                case FilterMode.Notch: wet = notch; break;
                default: wet = low; break;
            }

            var mix = m_Fade.Next(bypassTarget);
            return math.lerp(input, wet, mix);
        }

        void UpdateCoefficients()
        {
            m_CachedCutoff = p.cutoffHz;
            m_CachedQ = p.resonanceQ;

            var rate = math.max(1f, sampleRate);
            var cutoff = math.clamp(p.cutoffHz, 1f, 0.49f * rate); // keep tan() finite below Nyquist
            var g = math.tan(math.PI * cutoff / rate);
            m_K = 1f / math.max(MinResonanceQ, p.resonanceQ);
            m_A1 = 1f / (1f + g * (g + m_K));
            m_A2 = g * m_A1;
            m_A3 = g * m_A2;
        }

        // Copy the cached coefficients from another filter configured identically (an L/R pair
        // running the same cutoff and Q). A swept cutoff makes both filters recompute on every
        // sample; sharing one computation halves it — one tan() instead of two.
        public void CopyCoefficientsFrom(in StateVariableFilter src)
        {
            m_A1 = src.m_A1;
            m_A2 = src.m_A2;
            m_A3 = src.m_A3;
            m_K = src.m_K;
            m_CachedCutoff = src.m_CachedCutoff;
            m_CachedQ = src.m_CachedQ;
        }

        // Zero the integrator state (a voice restart reuses the slot): the next note starts
        // its ring from silence. The coefficients stay cached.
        public void Reset()
        {
            ic1eq = 0f;
            ic2eq = 0f;
        }
    }
}
