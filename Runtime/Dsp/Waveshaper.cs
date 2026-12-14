using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    public enum WaveshapeMode : byte
    {
        Tanh,
        Sine,
        Hard,
        Fold,
        Cubic
    }

    // Stateless waveshaping distortion. The input is scaled by 'drive' and passed
    // through the selected shaping function, then attenuated by 'outputGain' to tame
    // the level. Distinct from Distortion in that it applies the raw shaping curve
    // with no tone/bias/DC stage: pick 'shape' for the harmonic character (Tanh soft
    // clip, Sine folding, Hard clip, Fold triangle wavefold, Cubic soft curve).
    public partial struct Waveshaper : IDspNode
    {
        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [UnityEngine.Range(1f, 50f)] public float drive;
            public WaveshapeMode shape;
            [UnityEngine.Range(0f, 1f)] public float outputGain;
            [UnityEngine.Range(0f, 1f)] public float mix; // wet/dry: 0 = dry, 1 = fully shaped

            public static Params Default => new Params
            {
                bypass = false,
                drive = 1f,
                shape = WaveshapeMode.Tanh,
                outputGain = 1f,
                mix = 1f
            };

        }

        public Params p;

        float sampleRate;

        BypassFade m_Fade;

        public Waveshaper(float sampleRate, Params p)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            m_Fade.Configure(this.sampleRate);
        }

        public void Process(float inputL, float inputR, out float outputL, out float outputR)
        {
            // A mix of 0 is dry, so it skips the shaping the same click-free way a bypass does.
            var bypassTarget = p.bypass || p.mix <= 0f ? 0f : 1f;
            if (m_Fade.CanSkip(bypassTarget))
            {
                outputL = inputL;
                outputR = inputR;
                return;
            }

            var drive = math.max(1f, p.drive);
            var outGain = math.saturate(p.outputGain);

            var wetL = Shape(inputL * drive, p.shape) * outGain;
            var wetR = Shape(inputR * drive, p.shape) * outGain;

            var mix = m_Fade.Next(bypassTarget) * math.saturate(p.mix);
            outputL = math.lerp(inputL, wetL, mix);
            outputR = math.lerp(inputR, wetR, mix);
        }

        // The shaping curves, shared by any node that wants raw waveshaping (SubCrunch reuses them).
        public static float Shape(float x, WaveshapeMode mode)
        {
            switch (mode)
            {
                case WaveshapeMode.Sine:
                    return math.sin(x);
                case WaveshapeMode.Hard:
                    return math.clamp(x, -1f, 1f);
                case WaveshapeMode.Fold:
                    // Triangle wavefold into [-1, 1]. Odd-symmetric (zero at the origin) so a silent
                    // input maps to 0: an even triangle would rest at its trough and leak a DC offset.
                    return 2f * (0.25f * x - math.round(0.25f * x));
                case WaveshapeMode.Cubic:
                    return math.clamp(x - (x * x * x) / 3f, -1f, 1f);
                default:
                    return math.tanh(x);
            }
        }
    }
}
