using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Musical, amp-style drive distortion. Signal is boosted by 'drive', offset by
    // 'bias' (asymmetry for even harmonics), soft-clipped with tanh, then tone-shaped
    // by blending a one-pole lowpassed copy with the clipped signal ('tone': 0 = dark,
    // 1 = bright). A slow one-pole highpass removes the DC that 'bias' would otherwise
    // introduce. Per-channel lp/hp state gives it a rounder character than the raw
    // Waveshaper.
    public partial struct Distortion : IDspNode
    {
        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [UnityEngine.Range(1f, 50f)] public float drive;
            [UnityEngine.Range(0f, 1f)] public float tone;
            [UnityEngine.Range(-0.5f, 0.5f)] public float bias;
            [UnityEngine.Range(0f, 1f)] public float outputGain;

            public static Params Default => new Params
            {
                bypass = false,
                drive = 1f,
                tone = 0.5f,
                bias = 0f,
                outputGain = 1f
            };

        }

        public Params p;

        float sampleRate;

        float lpL;
        float lpR;
        float hpL;
        float hpR;

        BypassFade m_Fade;

        public Distortion(float sampleRate, Params p)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            lpL = 0f;
            lpR = 0f;
            hpL = 0f;
            hpR = 0f;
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

            var drive = math.max(1f, p.drive);
            var tone = math.saturate(p.tone);
            var outGain = math.saturate(p.outputGain);

            // tone 0 -> heavy lowpass (dark), tone 1 -> near passthrough (bright).
            var toneCoeff = math.lerp(0.02f, 1f, tone);

            var wetL = ProcessChannel(inputL, drive, p.bias, tone, toneCoeff, outGain, ref lpL, ref hpL);
            var wetR = ProcessChannel(inputR, drive, p.bias, tone, toneCoeff, outGain, ref lpR, ref hpR);

            var mix = m_Fade.Next(bypassTarget);
            outputL = math.lerp(inputL, wetL, mix);
            outputR = math.lerp(inputR, wetR, mix);
        }

        static float ProcessChannel(float input, float drive, float bias, float tone,
            float toneCoeff, float outGain, ref float lp, ref float hp)
        {
            var x = input * drive + bias;
            var clipped = math.tanh(x);

            // One-pole lowpass toward the clipped signal.
            lp += toneCoeff * (clipped - lp);

            // Blend dark (lp) and bright (clipped) by tone.
            var shaped = math.lerp(lp, clipped, tone);

            // Slow one-pole highpass to strip the DC offset that bias injects.
            hp += 0.0005f * (shaped - hp);
            var dcFree = shaped - hp;

            return dcFree * outGain;
        }
    }
}
