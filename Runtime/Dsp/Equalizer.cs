using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    public enum EqBandType : byte
    {
        Off = 0,
        Bell = 1,
        LowShelf = 2,
        HighShelf = 3
    }

    [System.Serializable]
    public struct EqBand
    {
        public EqBandType type;
        public float frequencyHz;
        public float gainDb;
        public float q;

        public static EqBand Bell(float frequencyHz, float gainDb, float q = 0.7f) => new EqBand
        {
            type = EqBandType.Bell,
            frequencyHz = frequencyHz,
            gainDb = gainDb,
            q = q
        };

        public static EqBand Shelf(EqBandType type, float frequencyHz, float gainDb, float q = 0.7f) => new EqBand
        {
            type = type,
            frequencyHz = frequencyHz,
            gainDb = gainDb,
            q = q
        };

        public bool IsAudible => type != EqBandType.Off && math.abs(gainDb) > 1e-3f;

        public static EqBand Lerp(in EqBand a, in EqBand b, float k)
        {
            var t = b;
            t.frequencyHz = math.lerp(a.frequencyHz, b.frequencyHz, k);
            t.gainDb = math.lerp(a.gainDb, b.gainDb, k);
            t.q = math.lerp(a.q, b.q, k);
            return t;
        }
    }

    public struct Biquad
    {
        float m_S1;
        float m_S2;

        float m_B0;
        float m_B1;
        float m_B2;
        float m_A1;
        float m_A2;

        float m_CachedFrequency;
        float m_CachedGain;
        float m_CachedQ;
        EqBandType m_CachedType;
        float m_CachedSampleRate;

        public float Process(float input, in EqBand band, float sampleRate)
        {
            if (!band.IsAudible) return input;

            if (band.frequencyHz != m_CachedFrequency || band.gainDb != m_CachedGain
                || band.q != m_CachedQ || band.type != m_CachedType || sampleRate != m_CachedSampleRate)
                Rebuild(band, sampleRate);

            var output = m_B0 * input + m_S1;

            m_S1 = m_B1 * input - m_A1 * output + m_S2;
            m_S2 = m_B2 * input - m_A2 * output;

            return output;
        }

        void Rebuild(in EqBand band, float sampleRate)
        {
            var rate = math.max(1f, sampleRate);

            var frequency = math.clamp(band.frequencyHz, 10f, rate * 0.45f);
            var q = math.max(0.05f, band.q);

            var a = math.pow(10f, band.gainDb / 40f);

            var w0 = 2f * math.PI * frequency / rate;
            var cos = math.cos(w0);
            var sin = math.sin(w0);
            var alpha = sin / (2f * q);

            float b0, b1, b2, a0, a1, a2;

            if (band.type == EqBandType.Bell)
            {
                b0 = 1f + alpha * a;
                b1 = -2f * cos;
                b2 = 1f - alpha * a;
                a0 = 1f + alpha / a;
                a1 = -2f * cos;
                a2 = 1f - alpha / a;
            }
            else
            {
                var root = 2f * math.sqrt(a) * alpha;

                if (band.type == EqBandType.LowShelf)
                {
                    b0 = a * ((a + 1f) - (a - 1f) * cos + root);
                    b1 = 2f * a * ((a - 1f) - (a + 1f) * cos);
                    b2 = a * ((a + 1f) - (a - 1f) * cos - root);
                    a0 = (a + 1f) + (a - 1f) * cos + root;
                    a1 = -2f * ((a - 1f) + (a + 1f) * cos);
                    a2 = (a + 1f) + (a - 1f) * cos - root;
                }
                else
                {
                    b0 = a * ((a + 1f) + (a - 1f) * cos + root);
                    b1 = -2f * a * ((a - 1f) + (a + 1f) * cos);
                    b2 = a * ((a + 1f) + (a - 1f) * cos - root);
                    a0 = (a + 1f) - (a - 1f) * cos + root;
                    a1 = 2f * ((a - 1f) - (a + 1f) * cos);
                    a2 = (a + 1f) - (a - 1f) * cos - root;
                }
            }

            var inverse = 1f / a0;

            m_B0 = b0 * inverse;
            m_B1 = b1 * inverse;
            m_B2 = b2 * inverse;
            m_A1 = a1 * inverse;
            m_A2 = a2 * inverse;

            m_CachedFrequency = band.frequencyHz;
            m_CachedGain = band.gainDb;
            m_CachedQ = band.q;
            m_CachedType = band.type;
            m_CachedSampleRate = sampleRate;
        }

        public void Clear()
        {
            m_S1 = 0f;
            m_S2 = 0f;
        }
    }

    public partial struct Equalizer : IDspNode
    {
        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            public EqBand low;
            public EqBand lowMid;
            public EqBand highMid;
            public EqBand high;

            public static Params Default => new Params
            {
                bypass = false,
                low = EqBand.Shelf(EqBandType.LowShelf, 120f, 0f),
                lowMid = EqBand.Bell(400f, 0f),
                highMid = EqBand.Bell(2500f, 0f),
                high = EqBand.Shelf(EqBandType.HighShelf, 8000f, 0f)
            };

        }

        public Params p;

        Biquad m_Low;
        Biquad m_LowMid;
        Biquad m_HighMid;
        Biquad m_High;

        // The right channel's twin chain (the stereo overload below). The bands' coefficients
        // are identical on both sides — only the filter state is separate — so it is dual-mono,
        // like every other stereo node here.
        Biquad m_LowR;
        Biquad m_LowMidR;
        Biquad m_HighMidR;
        Biquad m_HighR;

        float sampleRate;

        BypassFade m_Fade;

        public Equalizer(float sampleRate, Params p)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            m_Fade.Configure(this.sampleRate);
        }

        public float Process(float input)
        {
            var bypassTarget = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(bypassTarget)) return input;

            var value = m_Low.Process(input, p.low, sampleRate);
            value = m_LowMid.Process(value, p.lowMid, sampleRate);
            value = m_HighMid.Process(value, p.highMid, sampleRate);
            var wet = m_High.Process(value, p.high, sampleRate);

            var mix = m_Fade.Next(bypassTarget);
            return math.lerp(input, wet, mix);
        }

        // Both channels of a stereo pair: each side runs the same four bands through its own
        // state (dual-mono), with one shared bypass fade so the two sides never crossfade apart.
        public void Process(float inL, float inR, out float outL, out float outR)
        {
            var bypassTarget = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(bypassTarget))
            {
                outL = inL;
                outR = inR;
                return;
            }

            outL = m_Low.Process(inL, p.low, sampleRate);
            outL = m_LowMid.Process(outL, p.lowMid, sampleRate);
            outL = m_HighMid.Process(outL, p.highMid, sampleRate);
            outL = m_High.Process(outL, p.high, sampleRate);

            outR = m_LowR.Process(inR, p.low, sampleRate);
            outR = m_LowMidR.Process(outR, p.lowMid, sampleRate);
            outR = m_HighMidR.Process(outR, p.highMid, sampleRate);
            outR = m_HighR.Process(outR, p.high, sampleRate);

            var mix = m_Fade.Next(bypassTarget);
            outL = math.lerp(inL, outL, mix);
            outR = math.lerp(inR, outR, mix);
        }

        public void Clear()
        {
            m_Low.Clear();
            m_LowMid.Clear();
            m_HighMid.Clear();
            m_High.Clear();
            m_LowR.Clear();
            m_LowMidR.Clear();
            m_HighMidR.Clear();
            m_HighR.Clear();
        }
    }

    public struct StereoEqualizer
    {
        public Equalizer.Params p;

        Equalizer m_Left;
        Equalizer m_Right;

        public StereoEqualizer(float sampleRate, Equalizer.Params p)
        {
            this = default;
            this.p = p;
            m_Left = new Equalizer(sampleRate, p);
            m_Right = new Equalizer(sampleRate, p);
        }

        public void Process(float inL, float inR, out float outL, out float outR)
        {
            m_Left.p = p;
            m_Right.p = p;
            outL = m_Left.Process(inL);
            outR = m_Right.Process(inR);
        }

        public void Clear()
        {
            m_Left.Clear();
            m_Right.Clear();
        }
    }
}
