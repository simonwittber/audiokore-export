using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Ring modulation. Multiplies both channels by an internal bipolar sine carrier
    // running at 'frequencyHz'. 'depth' morphs the carrier from unity (0 = passthrough)
    // to the full sine (1 = classic ring mod), so it can be dialled from clean to
    // metallic. A single shared oscillator phase advances per Process call.
    public partial struct RingMod : IDspNode
    {
        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [UnityEngine.Range(0f, 5000f)] public float frequencyHz;
            [UnityEngine.Range(0f, 1f)] public float depth;

            public static Params Default => new Params
            {
                bypass = false,
                frequencyHz = 440f,
                depth = 1f
            };

        }

        public Params p;

        float sampleRate;
        float phase;

        BypassFade m_Fade;

        public RingMod(float sampleRate, Params p)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            phase = 0f;
            m_Fade.Configure(this.sampleRate);
        }

        public void Process(float inputL, float inputR, out float outputL, out float outputR)
        {
            var bypassTarget = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(bypassTarget))
            {
                outputL = inputL;
                outputR = inputR;
                return;
            }

            var depth = math.saturate(p.depth);

            var sinCarrier = math.sin(phase * 2f * math.PI);
            var carrier = math.lerp(1f, sinCarrier, depth);

            var wetL = inputL * carrier;
            var wetR = inputR * carrier;

            // Advance the shared oscillator phase, wrapped to [0, 1).
            var increment = math.max(0f, p.frequencyHz) / sampleRate;
            phase += increment;
            phase -= math.floor(phase);

            var mix = m_Fade.Next(bypassTarget);
            outputL = math.lerp(inputL, wetL, mix);
            outputR = math.lerp(inputR, wetR, mix);
        }
    }
}
