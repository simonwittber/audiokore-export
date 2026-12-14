using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Gentle tape-style saturation for thickening.
    // The signal is pushed by 'driveDb' into a tanh soft curve, darkened by a one-pole low-pass set by 'tone', then blended
    // with the clean signal by 'mix'.
    // The saturated part is level matched to the clean input (stereo-linked, from ~50 ms power followers), so more drive adds
    // harmonics and density rather than volume.
    public partial struct Saturation : IDspNode
    {
        public const float MaxDriveDb = 24f;

        // Tone sweeps the low-pass on the saturated part from 1 kHz (dark) to 20 kHz (bright) on a log scale.
        const float k_MinToneHz = 1000f;
        const float k_MaxToneHz = 20000f;
        const float k_FollowerMs = 50f;
        const float k_MinMakeup = 0.25f;
        const float k_MaxMakeup = 4f;

        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [UnityEngine.Range(0f, MaxDriveDb)] public float driveDb; // how hard the signal is pushed into the curve
            [UnityEngine.Range(0f, 1f)] public float tone;            // 0 = dark, 1 = bright
            [UnityEngine.Range(0f, 1f)] public float mix;             // wet/dry: 0 = clean, 1 = fully saturated

            public static Params Default => new Params
            {
                bypass = true,
                driveDb = 9f,
                tone = 0.6f,
                mix = 0.5f
            };

        }

        public Params p;

        float sampleRate;
        BypassFade m_Fade;

        float m_FollowerCoef;
        float m_InPower;
        float m_WetPower;
        float m_LowL;
        float m_LowR;

        float m_CachedTone;
        float m_ToneCoef;

        public Saturation(float sampleRate, Params p)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            m_Fade.Configure(this.sampleRate);
            m_Fade.Snap(p.bypass ? 0f : 1f); // most presets have it off, so do not start with a burst of saturation
            m_FollowerCoef = 1f - math.exp(-1f / (k_FollowerMs * 0.001f * this.sampleRate));
            m_CachedTone = -1f; // forces the first Process to build the tone coefficient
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

            if (p.tone != m_CachedTone)
            {
                var hz = k_MinToneHz * math.pow(k_MaxToneHz / k_MinToneHz, math.saturate(p.tone));
                m_ToneCoef = 1f - math.exp(-2f * math.PI * math.min(hz, 0.45f * sampleRate) / sampleRate);
                m_CachedTone = p.tone;
            }

            var drive = math.pow(10f, math.clamp(p.driveDb, 0f, MaxDriveDb) / 20f);
            var shapedL = math.tanh(inL * drive);
            var shapedR = math.tanh(inR * drive);
            m_LowL += m_ToneCoef * (shapedL - m_LowL);
            m_LowR += m_ToneCoef * (shapedR - m_LowR);

            // Level matching: scale the saturated part so its power follows the clean input's.
            m_InPower += m_FollowerCoef * (inL * inL + inR * inR - m_InPower);
            m_WetPower += m_FollowerCoef * (m_LowL * m_LowL + m_LowR * m_LowR - m_WetPower);
            var makeup = m_WetPower > 1e-12f ? math.clamp(math.sqrt(m_InPower / m_WetPower), k_MinMakeup, k_MaxMakeup) : 1f;

            var mix = math.saturate(p.mix) * m_Fade.Next(target);
            outL = math.lerp(inL, m_LowL * makeup, mix);
            outR = math.lerp(inR, m_LowR * makeup, mix);
        }
    }
}
