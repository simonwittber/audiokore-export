using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // One-node mastering stack for the end of a chain. A compressor pulls the loud parts down
    // toward an average level, then drive pushes the compressed signal harder into a ceiling the
    // limiter holds — the classic path from a raw mix to a mastered one: the average level rises
    // against the peak (crest factor down, LUFS up) and the output never exceeds the ceiling.
    // It hosts a Compressor (threshold/ratio/attack/release) feeding a Limiter
    // (drive/ceiling/lookahead maximiser mode). Placed last, it masters everything before it.
    public partial struct Mastering : IDspNode
    {
        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [UnityEngine.Range(-60f, 0f)] public float thresholdDb;  // where the compressor bites
            [UnityEngine.Range(1f, 20f)] public float ratio;         // dB of overshoot to remove per dB over the threshold
            [UnityEngine.Range(0.1f, 100f)] public float attackMs;   // how fast the reduction pulls in
            [UnityEngine.Range(1f, 500f)] public float releaseMs;    // how long it lets back off (both children share it)
            [UnityEngine.Range(0f, 24f)] public float driveDb;       // how hard to push into the ceiling (loudness)
            [UnityEngine.Range(-12f, 0f)] public float ceilingDb;    // the peak cap the limiter holds
            [UnityEngine.Range(0f, Limiter.MaxLookaheadMs)] public float lookaheadMs; // 0 = instant clamp, >0 = smoothed maximiser

            public static Params Default => new Params
            {
                bypass = false,
                thresholdDb = -14f,
                ratio = 3f,
                attackMs = 3f,
                releaseMs = 150f,
                driveDb = 6f,
                ceilingDb = -1f,
                lookaheadMs = 5f
            };

        }

        public Params p;

        // Runtime-only feedback for the editor's card: how hard the stack is actually working
        // right now (gains, hit share, ceiling exceedance) so over-tuned settings are visible.
        // Current values only — the editor bar accumulates its own recent swing.
        public struct Telemetry
        {
            public float compressorGain; // gain the compressor applies now, linear (1 = none)
            public float limiterGain;    // gain the limiter applies now, linear (1 = none)
            public float activity;       // 0..1 smoothed share of samples the limiter is clamping
            public float overDb;         // dB the limiter's wet output sits above the ceiling now (0 = inside)
        }

        public Telemetry telemetry;

        // SETUP: the ctor allocates the limiter's lookahead line from the owner's arena;
        // the owner seals, then calls Bind, which forwards to the children.
        Compressor m_Compressor;
        Limiter m_Limiter;

        float m_SampleRate;
        BypassFade m_Fade;

        float m_Activity; // smoothed hit share, fed to telemetry.activity
        float m_Track;    // per-sample EMA coefficient for that share

        public Mastering(float sampleRate, ref AudioMemory memory, Params p)
        {
            this = default;
            this.p = p;
            m_SampleRate = math.max(1f, sampleRate);

            // The children start on their own defaults; every Process rewrites them
            // from this node's knobs before running them.
            m_Compressor = new Compressor(sampleRate, Compressor.Params.Default);
            m_Limiter = new Limiter(sampleRate, ref memory, Limiter.Params.Default);

            m_Fade.Configure(m_SampleRate);
            m_Fade.Snap(p.bypass ? 0f : 1f); // start fully in or out, not mid-fade

            m_Track = 1f - math.exp(-1f / (0.5f * m_SampleRate)); // hit-share EMA, half-life ~0.35 s
        }

        // BIND phase: capture the sealed arena in the arena-backed child.
        public void Bind(AudioMemory memory) => m_Limiter.Bind(memory);

        // The combined linear gain the two children apply right now (1 = untouched).
        public float GainReduction => m_Compressor.GainReduction * m_Limiter.GainReduction;

        public void Process(float inL, float inR, out float outL, out float outR)
        {
            var target = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(target))
            {
                telemetry.compressorGain = 1f;
                telemetry.limiterGain = 1f;
                telemetry.activity = 0f;
                telemetry.overDb = 0f;
                outL = inL;
                outR = inR;
                return;
            }

            // The master knobs drive the children, which never bypass themselves:
            // this node's fade owns the dry/wet crossfade around the whole stack.
            m_Compressor.p.thresholdDb = p.thresholdDb;
            m_Compressor.p.ratio = p.ratio;
            m_Compressor.p.attackMs = p.attackMs;
            m_Compressor.p.releaseMs = p.releaseMs;
            m_Compressor.p.makeupDb = 0f;   // loudness comes from drive + ceiling, not from a boost
            m_Compressor.p.amount = 1f;
            m_Compressor.p.bypass = false;

            m_Limiter.p.driveDb = p.driveDb;
            m_Limiter.p.ceilingDb = p.ceilingDb;
            m_Limiter.p.releaseMs = p.releaseMs;
            m_Limiter.p.lookaheadMs = p.lookaheadMs;
            m_Limiter.p.bypass = false;

            // Self-keyed compression: the signal being mastered drives its own detector.
            var midL = 0f;
            var midR = 0f;
            m_Compressor.Process(inL, inL, inR, out midL, out midR);

            float wetL, wetR;
            m_Limiter.Process(midL, midR, out wetL, out wetR);

            // Publish how hard the stack is working (current values; the editor bar owns the swing):
            // the limiter's wet output against the ceiling, and how often it is clamping.
            telemetry.compressorGain = m_Compressor.GainReduction;
            telemetry.limiterGain = m_Limiter.GainReduction;
            var ceiling = math.pow(10f, p.ceilingDb / 20f);
            var wetPeak = math.max(math.abs(wetL), math.abs(wetR));
            telemetry.overDb = wetPeak > ceiling ? 20f * math.log10(wetPeak / ceiling) : 0f;
            var hit = telemetry.limiterGain < 0.999f ? 1f : 0f;
            m_Activity += (hit - m_Activity) * m_Track;
            telemetry.activity = m_Activity;

            var mix = m_Fade.Next(target);
            outL = math.lerp(inL, wetL, mix);
            outR = math.lerp(inR, wetR, mix);
        }
    }
}
