using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Peak limiter for the end of a chain: the output never exceeds the ceiling.
    // With no lookahead (the default) the gain is computed per sample with no attack smoothing, so even the
    // first sample of a peak is caught instantly; after a peak the gain recovers toward 1 over releaseMs.
    //
    // Loudness maximiser mode (lookaheadMs > 0): driveDb pushes the input harder into the ceiling for extra
    // loudness, the signal is delayed by lookaheadMs, and the gain reduction is smoothed in over roughly that
    // same time so it is mostly settled by the time the delayed peak reaches the output, instead of snapping.
    // This is an approximation (the gain follows the undelayed signal, not an exact scan-ahead peak), so a
    // transient much shorter than the lookahead time can still nudge slightly past the ceiling.
    public partial struct Limiter : IDspNode, IStatefulNode
    {
        public const float MaxLookaheadMs = 10f;

        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [UnityEngine.Range(-12f, 0f)] public float ceilingDb;
            [UnityEngine.Range(1f, 500f)] public float releaseMs;
            [UnityEngine.Range(0f, 24f)] public float driveDb;              // pushes the input harder into the ceiling (loudness)
            [UnityEngine.Range(0f, MaxLookaheadMs)] public float lookaheadMs; // 0 = instant; >0 is the loudness-maximiser mode

            public static Params Default => new Params
            {
                ceilingDb = -2f,
                releaseMs = 50f,
                driveDb = 0f,
                lookaheadMs = 0f
            };

        }

        public Params p;

        float sampleRate;
        float gain; // current gain, linear (1 = untouched)

        AudioMemory m_Memory;   // captured arena (bind after seal -> pointer-stable)
        AudioMemoryPointer<float> m_LineL;
        AudioMemoryPointer<float> m_LineR;
        int m_Cursor;
        float m_CurrentLookahead; // smoothed read distance in samples (see Delay.cs for why this glides, not jumps)

        BypassFade m_Fade;

        // IStatefulNode: the limiter's lookahead lines come from the root's shared arena. The
        // constructor is kept for standalone use (instruments that build a Limiter over their own arena).
        public void Allocate(int sampleRate, int blockFrames, ref AudioMemory memory)
        {
            this = new Limiter(sampleRate, ref memory, p);
        }

        // The arena is owned by the root and freed there; the limiter's lines die with it.
        public void Release() { }

        public Limiter(float sampleRate, ref AudioMemory memory, Params p)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            gain = 1f;
            m_CurrentLookahead = -1f; // sentinel: snap to target on first sample
            var lineLen = (int)(MaxLookaheadMs * 0.001f * this.sampleRate) + 2;
            m_LineL = memory.AllocateArray<float>(lineLen);
            m_LineR = memory.AllocateArray<float>(lineLen);
            m_Fade.Configure(this.sampleRate);
        }

        // Capture the arena after Seal(), so the stored copy's buffer pointer is stable. Call before Process.
        public void Bind(AudioMemory memory) => m_Memory = memory;

        // The current linear gain (1 = no limiting). Useful for a gain-reduction meter.
        public float GainReduction => gain;

        public void Process(float inL, float inR, out float outL, out float outR)
        {
            var target = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(target))
            {
                gain = 1f;
                outL = inL;
                outR = inR;
                return;
            }

            var ceiling = math.pow(10f, p.ceilingDb / 20f);
            var drive = math.pow(10f, p.driveDb / 20f);
            var drivenL = inL * drive;
            var drivenR = inR * drive;
            var peak = math.max(math.abs(drivenL), math.abs(drivenR));
            var needed = peak > ceiling ? ceiling / peak : 1f;

            var release = math.exp(-1f / (math.max(0.01f, p.releaseMs) * 0.001f * sampleRate));

            float sigL, sigR;
            if (p.lookaheadMs <= 0f)
            {
                // Zero latency: clamp this sample's gain immediately, recover toward 1 over release.
                gain = math.min(1f + (gain - 1f) * release, needed);
                sigL = drivenL;
                sigR = drivenR;
            }
            else
            {
                var bufL = m_Memory.View(m_LineL);
                var bufR = m_Memory.View(m_LineR);
                var length = bufL.Length;

                var targetLookahead = math.clamp(p.lookaheadMs * 0.001f * sampleRate, 1f, length - 2f);
                const float glideMs = 20f;
                var glide = 1f - math.exp(-1f / (glideMs * 0.001f * sampleRate));
                if (m_CurrentLookahead < 0f) m_CurrentLookahead = targetLookahead;
                else m_CurrentLookahead += (targetLookahead - m_CurrentLookahead) * glide;

                sigL = ReadFractional(bufL, m_Cursor, m_CurrentLookahead, length);
                sigR = ReadFractional(bufR, m_Cursor, m_CurrentLookahead, length);

                bufL[m_Cursor] = drivenL;
                bufR[m_Cursor] = drivenR;
                m_Cursor++; if (m_Cursor >= length) m_Cursor = 0;

                // Attack settles within roughly the lookahead window, so the reduction is in place by the
                // time the delayed peak above arrives at the output (the gain is driven by the undelayed signal).
                var attackTau = math.max(0.1f, p.lookaheadMs) * 0.25f;
                var attack = math.exp(-1f / (attackTau * 0.001f * sampleRate));
                var coeff = needed < gain ? attack : release;
                gain = coeff * (gain - needed) + needed;
            }

            var wetL = sigL * gain;
            var wetR = sigR * gain;

            var mix = m_Fade.Next(target);
            outL = math.lerp(inL, wetL, mix);
            outR = math.lerp(inR, wetR, mix);
        }

        // Read the line 'delay' samples behind the write cursor with linear interpolation (see Delay.cs).
        static float ReadFractional(Unity.Collections.NativeArray<float> buffer, int cursor, float delay, int length)
        {
            var position = cursor - delay;
            while (position < 0f) position += length;

            var floored = (int)position;
            var fraction = position - floored;

            var a = buffer[floored % length];
            var b = buffer[(floored + 1) % length];

            return math.lerp(a, b, fraction);
        }
    }
}
