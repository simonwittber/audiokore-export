using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Phaser. A cascade of first-order allpass sections whose coefficient is swept by
    // an internal LFO, mixed with the dry signal. Each allpass shifts phase around a
    // moving centre frequency; summing with dry creates moving notches (the phaser
    // "whoosh"). A feedback path from the final stage back into the input deepens the
    // notches. Needs no delay buffer, only a tiny per-stage state value per channel, so
    // it is a stateless-style node (Compressor conventions) rather than arena-backed.
    public unsafe partial struct Phaser : IDspNode
    {
        public const int MaxStages = 12;

        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [LogRange(0.05f, 8f)] public float rateHz;
            [UnityEngine.Range(0f, 1f)] public float depth;
            [UnityEngine.Range(2, 12)] public int stages;
            [UnityEngine.Range(0f, 0.9f)] public float feedback;
            [UnityEngine.Range(0f, 1f)] public float mix;
            [UnityEngine.Range(200f, 2000f)] public float centerHz;
            [UnityEngine.Range(0f, 1f)] public float stereoWidth;

            public static Params Default => new Params
            {
                bypass = false,
                rateHz = 0.3f,
                depth = 0.8f,
                stages = 8,
                feedback = 0.5f,
                mix = 0.5f,
                centerHz = 1200f,
                stereoWidth = 0.5f
            };

        }

        public Params p;

        // Per-stage allpass state, one value per stage per channel. stages <= MaxStages.
        fixed float zL[MaxStages];
        fixed float zR[MaxStages];

        // Last stage output fed back into the next sample's input.
        float feedbackL;
        float feedbackR;

        Lfo m_LfoL;
        Lfo m_LfoR;

        float sampleRate;

        BypassFade m_Fade;

        public Phaser(float sampleRate, Params p)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;

            feedbackL = 0f;
            feedbackR = 0f;

            var lfoParams = new Lfo.Params
            {
                shape = LfoShape.Sine,
                rateHz = this.p.rateHz,
                depth = 1f
            };
            m_LfoL = new Lfo(this.sampleRate, lfoParams, 0x3AC10E5Du);
            m_LfoR = new Lfo(this.sampleRate, lfoParams, 0x64B7F291u);

            m_Fade.Configure(this.sampleRate);
        }

        public void Process(float inputL, float inputR, out float outputL, out float outputR)
        {
            // A mix of 0 is dry, so it skips the phaser the same click-free way a bypass does.
            var bypassTarget = p.bypass || p.mix <= 0f ? 0f : 1f;
            if (m_Fade.CanSkip(bypassTarget))
            {
                outputL = inputL;
                outputR = inputR;
                return;
            }

            m_LfoL.p.rateHz = p.rateHz;
            m_LfoR.p.rateHz = p.rateHz;

            // Even, clamped stage count.
            var stages = math.clamp(p.stages, 2, MaxStages);
            stages &= ~1;
            if (stages < 2) stages = 2;

            var depth = math.saturate(p.depth);
            var width = math.saturate(p.stereoWidth);
            var feedback = math.clamp(p.feedback, 0f, 0.9f);
            var mixAmount = math.saturate(p.mix);

            var lfoL = m_LfoL.Next();
            var lfoRaw = m_LfoR.Next();
            var lfoR = math.lerp(lfoL, lfoRaw, width);

            var aL = Coefficient(lfoL, depth);
            var aR = Coefficient(lfoR, depth);

            var wetL = ProcessChannel(inputL, aL, stages, ref feedbackL, zPtr: true);
            var wetR = ProcessChannel(inputR, aR, stages, ref feedbackR, zPtr: false);

            // Store the wet output scaled by feedback, re-injected next sample.
            feedbackL = wetL * feedback;
            feedbackR = wetR * feedback;

            // The mix blends the swept allpass signal with the dry one: that sum is what makes the notches.
            var mix = m_Fade.Next(bypassTarget) * mixAmount;
            outputL = math.lerp(inputL, wetL, mix);
            outputR = math.lerp(inputR, wetR, mix);
        }

        // Sweep the swept cutoff between centre/2 and centre*2 (in octaves) with the LFO,
        // then convert to the one-pole allpass coefficient. g = tan(pi*fc/sr), and the
        // coefficient a = (1 - g)/(1 + g) is the standard first-order allpass form.
        float Coefficient(float lfo, float depth)
        {
            var centre = math.clamp(p.centerHz, 20f, sampleRate * 0.45f);
            // +/- one octave of sweep scaled by depth.
            var octaves = lfo * depth;
            var fc = math.clamp(centre * math.pow(2f, octaves), 20f, sampleRate * 0.45f);
            var g = math.tan(math.PI * fc / sampleRate);
            return (1f - g) / (1f + g);
        }

        // Run 'stages' first-order allpass sections in series over one channel sample,
        // with the previous sample's feedback added to the input. zPtr selects which
        // per-channel state array to advance (true = left, false = right).
        float ProcessChannel(float input, float a, int stages, ref float feedback, bool zPtr)
        {
            var x = input + feedback;

            fixed (float* zLptr = zL)
            fixed (float* zRptr = zR)
            {
                var z = zPtr ? zLptr : zRptr;
                for (var i = 0; i < stages; i++)
                {
                    // One-pole allpass: y = a*x + z; z = x - a*y.
                    var y = a * x + z[i];
                    z[i] = x - a * y;
                    x = y;
                }
            }

            return x;
        }
    }
}
