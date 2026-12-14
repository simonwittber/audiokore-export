using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    public enum FormantVoice : byte
    {
        Soprano,
        Alto,
        Tenor,
        Bass
    }

    // Vowel filter. Five resonant peaks (formants) shape the sound like a mouth, after the vowels of a sung voice.
    // 'vowel' morphs smoothly through A, E, I, O, U, 'voice' picks the singer's range, 'shift' moves every peak up or down together,
    // and 'resonance' sharpens or widens the peaks.
    // The filtered sound is level matched to the dry input (stereo-linked, from ~50 ms power followers), like Saturation,
    // so changing the vowel changes the colour rather than the volume.
    public unsafe partial struct Formant : IDspNode
    {
        public const int Peaks = 5;
        public const int Vowels = 5;
        public const int Voices = 4;
        public const float MaxShiftOctaves = 1f;

        // The peaks are retuned on one sample in this many. The vowel can be modulated every sample, and a tan() per peak per sample is dear.
        const int k_ControlInterval = 16;
        const float k_FollowerMs = 50f;
        const float k_MinMakeup = 0.25f;
        const float k_MaxMakeup = 8f; // low enough that a tone far from every peak stays well below one on a peak
        const float k_MinQ = 0.05f;
        const float k_MinHz = 20f;

        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            public FormantVoice voice;
            [UnityEngine.Range(0f, 1f)] public float vowel;                           // 0 = A, 0.25 = E, 0.5 = I, 0.75 = O, 1 = U
            [UnityEngine.Range(-MaxShiftOctaves, MaxShiftOctaves)] public float shift; // octaves: every peak moves up or down together
            [UnityEngine.Range(0f, 1f)] public float resonance;                       // 0 = wide, soft peaks, 0.5 = as sung, 1 = narrow, sharp peaks
            [UnityEngine.Range(0f, 1f)] public float mix;                             // wet/dry: 0 = clean, 1 = fully filtered

            public static Params Default => new Params
            {
                bypass = true,
                voice = FormantVoice.Tenor,
                vowel = 0f,
                shift = 0f,
                resonance = 0.5f,
                mix = 1f
            };

            // The vowel, shift, resonance and mix slide. The voice is a whole choice, so it snaps to 'b'.
        }

        // Each vowel of each voice is 15 numbers: the five peaks' centres in Hz, their levels in dB, then their widths in Hz.
        // The voices run soprano, alto, tenor, bass, and the vowels A, E, I, O, U (the usual singing-voice formant tables).
        const int k_Numbers = Peaks * 3;
        static readonly float[] s_Table =
        {
            // Soprano
            800f, 1150f, 2900f, 3900f, 4950f,   0f, -6f, -32f, -20f, -50f,   80f, 90f, 120f, 130f, 140f,   // A
            350f, 2000f, 2800f, 3600f, 4950f,   0f, -20f, -15f, -40f, -56f,  60f, 100f, 120f, 150f, 200f,  // E
            270f, 2140f, 2950f, 3900f, 4950f,   0f, -12f, -26f, -26f, -44f,  60f, 90f, 100f, 120f, 120f,   // I
            450f, 800f, 2830f, 3800f, 4950f,    0f, -11f, -22f, -22f, -50f,  40f, 80f, 100f, 120f, 120f,   // O
            325f, 700f, 2700f, 3800f, 4950f,    0f, -16f, -35f, -40f, -60f,  50f, 60f, 170f, 180f, 200f,   // U
            // Alto
            800f, 1150f, 2800f, 3500f, 4950f,   0f, -4f, -20f, -36f, -60f,   80f, 90f, 120f, 130f, 140f,   // A
            400f, 1600f, 2700f, 3300f, 4950f,   0f, -24f, -30f, -35f, -60f,  60f, 80f, 120f, 150f, 200f,   // E
            350f, 1700f, 2700f, 3700f, 4950f,   0f, -20f, -30f, -36f, -60f,  50f, 100f, 120f, 150f, 200f,  // I
            450f, 800f, 2830f, 3500f, 4950f,    0f, -9f, -16f, -28f, -55f,   70f, 80f, 100f, 130f, 135f,   // O
            325f, 700f, 2530f, 3500f, 4950f,    0f, -12f, -30f, -40f, -64f,  50f, 60f, 170f, 180f, 200f,   // U
            // Tenor
            650f, 1080f, 2650f, 2900f, 3250f,   0f, -6f, -7f, -8f, -22f,     80f, 90f, 120f, 130f, 140f,   // A
            400f, 1700f, 2600f, 3200f, 3580f,   0f, -14f, -12f, -14f, -20f,  70f, 80f, 100f, 120f, 120f,   // E
            290f, 1870f, 2800f, 3250f, 3540f,   0f, -15f, -18f, -20f, -30f,  40f, 90f, 100f, 120f, 120f,   // I
            400f, 800f, 2600f, 2800f, 3000f,    0f, -10f, -12f, -12f, -26f,  40f, 80f, 100f, 120f, 120f,   // O
            350f, 600f, 2700f, 2900f, 3300f,    0f, -20f, -17f, -14f, -26f,  40f, 80f, 100f, 120f, 120f,   // U
            // Bass
            600f, 1040f, 2250f, 2450f, 2750f,   0f, -7f, -9f, -9f, -20f,     60f, 70f, 110f, 120f, 130f,   // A
            400f, 1620f, 2400f, 2800f, 3100f,   0f, -12f, -9f, -12f, -18f,   40f, 80f, 100f, 120f, 120f,   // E
            250f, 1750f, 2600f, 3050f, 3340f,   0f, -30f, -16f, -22f, -28f,  60f, 90f, 100f, 120f, 120f,   // I
            400f, 750f, 2400f, 2600f, 2900f,    0f, -11f, -21f, -20f, -40f,  40f, 80f, 100f, 120f, 120f,   // O
            350f, 600f, 2400f, 2675f, 2950f,    0f, -20f, -32f, -28f, -36f,  40f, 80f, 100f, 120f, 120f,   // U
        };

        public Params p;

        float m_SampleRate;
        BypassFade m_Fade;
        int m_Tick;

        // Per peak: the filter's coefficients and level, retuned every k_ControlInterval samples.
        fixed float m_A1[Peaks];
        fixed float m_A2[Peaks];
        fixed float m_A3[Peaks];
        fixed float m_K[Peaks];
        fixed float m_Level[Peaks];

        // Per channel and peak: the two integrator states of the state-variable filter.
        fixed float m_Ic1[2 * Peaks];
        fixed float m_Ic2[2 * Peaks];

        float m_FollowerCoef;
        float m_InPower;
        float m_WetPower;

        public Formant(float sampleRate, Params p)
        {
            this = default;
            m_SampleRate = math.max(1f, sampleRate);
            this.p = p;
            m_Fade.Configure(m_SampleRate);
            m_Fade.Snap(Target(p)); // most presets have it off, so do not start with a burst of filtering
            m_FollowerCoef = 1f - math.exp(-1f / (k_FollowerMs * 0.001f * m_SampleRate));
        }

        // A bypassed filter, or one with nothing mixed in, does no work.
        static float Target(in Params p) => p.bypass || p.mix <= 0f ? 0f : 1f;

        public void Process(float inL, float inR, out float outL, out float outR)
        {
            var target = Target(p);
            if (m_Fade.CanSkip(target))
            {
                m_Tick = 0; // retune at once when it comes back on
                outL = inL;
                outR = inR;
                return;
            }

            if ((m_Tick++ & (k_ControlInterval - 1)) == 0) Retune();

            float wetL = 0f, wetR = 0f;
            for (var i = 0; i < Peaks; i++)
            {
                var a1 = m_A1[i];
                var a2 = m_A2[i];
                var a3 = m_A3[i];
                var k = m_K[i];
                var level = m_Level[i] * k; // k times the band output is a peak of exactly 1, so level is the peak's gain

                var vl = inL - m_Ic2[i];
                var b1l = a1 * m_Ic1[i] + a2 * vl;
                var b2l = m_Ic2[i] + a2 * m_Ic1[i] + a3 * vl;
                m_Ic1[i] = 2f * b1l - m_Ic1[i];
                m_Ic2[i] = 2f * b2l - m_Ic2[i];
                wetL += level * b1l;

                var vr = inR - m_Ic2[Peaks + i];
                var b1r = a1 * m_Ic1[Peaks + i] + a2 * vr;
                var b2r = m_Ic2[Peaks + i] + a2 * m_Ic1[Peaks + i] + a3 * vr;
                m_Ic1[Peaks + i] = 2f * b1r - m_Ic1[Peaks + i];
                m_Ic2[Peaks + i] = 2f * b2r - m_Ic2[Peaks + i];
                wetR += level * b1r;
            }

            // Self-heal: if the state ever diverged (e.g. from a non-finite input), reset it so audio recovers instead of staying dead.
            if (!math.isfinite(wetL) || !math.isfinite(wetR))
            {
                for (var i = 0; i < 2 * Peaks; i++)
                {
                    m_Ic1[i] = 0f;
                    m_Ic2[i] = 0f;
                }
                m_InPower = 0f;
                m_WetPower = 0f;
                outL = inL;
                outR = inR;
                return;
            }

            // Level matching: scale the filtered part so its power follows the clean input's.
            m_InPower += m_FollowerCoef * (inL * inL + inR * inR - m_InPower);
            m_WetPower += m_FollowerCoef * (wetL * wetL + wetR * wetR - m_WetPower);
            var makeup = m_WetPower > 1e-12f ? math.clamp(math.sqrt(m_InPower / m_WetPower), k_MinMakeup, k_MaxMakeup) : 1f;

            var mix = math.saturate(p.mix) * m_Fade.Next(target);
            outL = math.lerp(inL, wetL * makeup, mix);
            outR = math.lerp(inR, wetR * makeup, mix);
        }

        // Works out each peak's filter from the voice, the vowel's place between two vowels, the shift and the resonance.
        void Retune()
        {
            var voice = math.clamp((int)p.voice, 0, Voices - 1);
            var position = math.saturate(p.vowel) * (Vowels - 1);
            var lower = math.min((int)position, Vowels - 2);
            var along = position - lower;

            var from = (voice * Vowels + lower) * k_Numbers;
            var to = from + k_Numbers;

            var shift = math.exp2(math.clamp(p.shift, -MaxShiftOctaves, MaxShiftOctaves));
            var qScale = 0.25f * math.pow(16f, math.saturate(p.resonance)); // 0.25 to 4, and 1 at the middle
            var topHz = 0.45f * m_SampleRate;

            for (var i = 0; i < Peaks; i++)
            {
                var hz = math.clamp(math.lerp(s_Table[from + i], s_Table[to + i], along) * shift, k_MinHz, topHz);
                var db = math.lerp(s_Table[from + Peaks + i], s_Table[to + Peaks + i], along);
                var width = math.lerp(s_Table[from + 2 * Peaks + i], s_Table[to + 2 * Peaks + i], along);

                var q = math.max(k_MinQ, hz / math.max(1f, width) * qScale);
                var g = math.tan(math.PI * hz / m_SampleRate);
                var k = 1f / q;
                var a1 = 1f / (1f + g * (g + k));

                m_A1[i] = a1;
                m_A2[i] = g * a1;
                m_A3[i] = g * g * a1;
                m_K[i] = k;
                m_Level[i] = math.pow(10f, db / 20f);
            }
        }
    }
}
