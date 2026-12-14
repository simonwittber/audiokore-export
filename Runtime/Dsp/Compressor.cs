using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Feed-forward peak compressor with an external sidechain key. The key signal
    // (not the audio being compressed) drives the detector, so this can duck the
    // output from an arbitrary source: a beat-synced pump envelope, a kick bus, etc.
    // Pass the key to Process; pass the same signal as the key for normal (non-duck)
    // compression.
    public partial struct Compressor : IDspNode
    {
        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [UnityEngine.Range(-60f, 0f)] public float thresholdDb;
            [UnityEngine.Range(1f, 20f)] public float ratio;
            [UnityEngine.Range(0.1f, 100f)] public float attackMs;
            [UnityEngine.Range(1f, 500f)] public float releaseMs;
            [UnityEngine.Range(0f, 24f)] public float makeupDb;

            // How much the sidechain key ducks the signal (0 = compressor bypassed,
            // 1 = full gain reduction applied).
            [UnityEngine.Range(0f, 1f)] public float amount;

            public static Params Default => new Params
            {
                thresholdDb = -24f,
                ratio = 4f,
                attackMs = 5f,
                releaseMs = 120f,
                makeupDb = 0f,
                amount = 1f
            };

        }

        public Params p;

        float sampleRate;
        float envelope;   // detector envelope, linear
        float gain;       // smoothed gain reduction, linear

        BypassFade m_Fade;

        public Compressor(float sampleRate, Params p)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            envelope = 0f;
            gain = 1f;
            m_Fade.Configure(this.sampleRate);
        }

        // The most recent linear gain reduction applied (1 = no reduction, <1 = ducked).
        // Useful for editor telemetry / a gain-reduction meter.
        public float GainReduction => gain;

        // Compress inputL/inputR using 'key' as the sidechain detector signal.
        public void Process(float key, float inputL, float inputR, out float outputL, out float outputR)
        {
            var bypassTarget = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(bypassTarget))
            {
                outputL = inputL;
                outputR = inputR;
                return;
            }

            var attackCoeff = Coeff(p.attackMs);
            var releaseCoeff = Coeff(p.releaseMs);

            var rectified = math.abs(key);

            // Peak follower with separate attack/release.
            envelope = rectified > envelope
                ? attackCoeff * (envelope - rectified) + rectified
                : releaseCoeff * (envelope - rectified) + rectified;

            var envDb = LinearToDb(envelope);
            var over = envDb - p.thresholdDb;

            var targetReductionDb = 0f;
            if (over > 0f)
            {
                var ratio = math.max(1f, p.ratio);
                targetReductionDb = over - over / ratio; // dB to remove
            }

            var targetGain = DbToLinear(-targetReductionDb);

            // Smooth the gain toward target (attack when pulling down, release when
            // letting go), then scale by amount so ducking depth is dial-able.
            var coeff = targetGain < gain ? attackCoeff : releaseCoeff;
            gain = coeff * (gain - targetGain) + targetGain;

            var applied = math.lerp(1f, gain, math.saturate(p.amount));
            var makeup = DbToLinear(p.makeupDb);

            var wetL = inputL * applied * makeup;
            var wetR = inputR * applied * makeup;

            var mix = m_Fade.Next(bypassTarget);
            outputL = math.lerp(inputL, wetL, mix);
            outputR = math.lerp(inputR, wetR, mix);
        }

        float Coeff(float ms) => math.exp(-1f / (math.max(0.01f, ms) * 0.001f * sampleRate));

        static float LinearToDb(float x) => 20f * math.log10(math.max(1e-6f, x));

        static float DbToLinear(float db) => math.pow(10f, db / 20f);
    }
}
