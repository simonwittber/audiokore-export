using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Crunch for the low band: the signal is pushed by 'driveDb' into a shaping curve (the same curves as
    // Waveshaper, Fold being the gnarliest), darkened by a one-pole low-pass set by 'tone' (the growl range,
    // not fizz), level matched to the clean input so more drive adds grit and density rather than volume,
    // then dusted with a little level-keyed noise ('grit') so it breathes with the sub. Blended by 'mix'.
    public partial struct SubCrunch : IDspNode
    {
        public const float MaxDriveDb = Saturation.MaxDriveDb;

        // Tone sweeps the low-pass on the shaped signal from 200 Hz (growl) to 4 kHz (bite) on a log scale.
        const float k_MinToneHz = 200f;
        const float k_MaxToneHz = 4000f;
        const float k_FollowerMs = 50f;
        const float k_MinMakeup = 0.25f;
        const float k_MaxMakeup = 4f;

        // The grit is low-passed at a fixed point, so it reads as dust rather than hiss.
        const float k_GritHz = 3000f;
        const float k_GritLevelMs = 15f;
        const float k_GritMax = 0.05f; // at full grit and full level, the dust is at most this fraction of full scale

        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [UnityEngine.Range(0f, MaxDriveDb)] public float driveDb; // how hard the signal is pushed into the curve
            public WaveshapeMode shape;                              // the crunch curve (Fold is the crunch one)
            [UnityEngine.Range(0f, 1f)] public float tone;           // 0 = growl, 1 = bite
            [UnityEngine.Range(0f, 1f)] public float mix;            // wet/dry: 0 = clean, 1 = fully crunched
            [UnityEngine.Range(0f, 1f)] public float grit;           // level-keyed noise dust, 0 = none

            public static Params Default => new Params
            {
                bypass = true,
                driveDb = 9f,
                shape = WaveshapeMode.Fold,
                tone = 0.5f,
                mix = 0.5f,
                grit = 0.2f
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

        // The grit's noise and level follower, per channel.
        uint m_NoiseL;
        uint m_NoiseR;
        float m_GritLowL;
        float m_GritLowR;
        float m_Level;

        float m_CachedTone;
        float m_ToneCoef;
        float m_GritCoef;

        public SubCrunch(float sampleRate, Params p)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            m_Fade.Configure(this.sampleRate);
            m_Fade.Snap(p.bypass ? 0f : 1f); // most presets have it off, so do not start with a burst of crunch
            m_FollowerCoef = 1f - math.exp(-1f / (k_FollowerMs * 0.001f * this.sampleRate));
            m_GritCoef = 1f - math.exp(-2f * math.PI * k_GritHz / this.sampleRate);
            m_CachedTone = -1f; // forces the first Process to build the tone coefficient
            m_NoiseL = 0x9e3779b9u;
            m_NoiseR = 0x85ebca6bu;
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
            var shapedL = Waveshaper.Shape(inL * drive, p.shape);
            var shapedR = Waveshaper.Shape(inR * drive, p.shape);
            m_LowL += m_ToneCoef * (shapedL - m_LowL);
            m_LowR += m_ToneCoef * (shapedR - m_LowR);

            // Level matching: scale the crunched part so its power follows the clean input's.
            m_InPower += m_FollowerCoef * (inL * inL + inR * inR - m_InPower);
            m_WetPower += m_FollowerCoef * (m_LowL * m_LowL + m_LowR * m_LowR - m_WetPower);
            var makeup = m_WetPower > 1e-12f ? math.clamp(math.sqrt(m_InPower / m_WetPower), k_MinMakeup, k_MaxMakeup) : 1f;

            var wetL = m_LowL * makeup;
            var wetR = m_LowR * makeup;

            // Grit: white noise, low-passed to dust, scaled by how loud the sub is right now.
            // The level follower rides the post-crunch power, so the dust swells with the note.
            var levelCoef = 1f - math.exp(-1f / (k_GritLevelMs * 0.001f * sampleRate));
            m_Level += levelCoef * (wetL * wetL + wetR * wetR - m_Level);
            var gritAmount = math.saturate(p.grit) * math.sqrt(m_Level) * k_GritMax;
            if (gritAmount > 1e-5f)
            {
                m_NoiseL = 1664525u * m_NoiseL + 1013904223u;
                m_NoiseR = 1664525u * m_NoiseR + 1013904223u;
                var nL = (float)((int)(m_NoiseL >> 16) / 32768f); // -1 to 1
                var nR = (float)((int)(m_NoiseR >> 16) / 32768f);
                m_GritLowL += m_GritCoef * (nL - m_GritLowL);
                m_GritLowR += m_GritCoef * (nR - m_GritLowR);
                wetL += m_GritLowL * gritAmount;
                wetR += m_GritLowR * gritAmount;
            }

            var mix = math.saturate(p.mix) * m_Fade.Next(target);
            outL = math.lerp(inL, wetL, mix);
            outR = math.lerp(inR, wetR, mix);
        }
    }
}
