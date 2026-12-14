using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{

    
    public partial struct Chorus : IDspNode
    {
        // The rate's slider range. The bottom is a small floor, since a log slider cannot start at zero.
        public const float MinRateHz = 1e-4f;
        public const float MaxRateHz = 20f;

        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [UnityEngine.Range(0f, 1f)] public float depth;
            [LogRange(0f, 20f)] public float rateHz;
            [UnityEngine.Range(0f, 1f)] public float mix;

            public static Params Default => new Params
            {
                bypass = false,
                depth = 0.3f,
                rateHz = 0.8f,
                mix = 0.5f
            };

        }

        public Params p;

        AudioMemory m_Memory;   // captured arena (bind after seal -> pointer-stable)
        AudioMemoryPointer<float> lineL;
        AudioMemoryPointer<float> lineR;
        int cursorL;
        int cursorR;
        float sampleRate;

        // LFO phase, 0..1, advanced per sample. Deriving time from the cursors instead
        // would reset it every time they wrap (every lineLength samples — 0.04 s worth,
        // ~1920 at 48 kHz), jerking the delay and producing zipper noise at the wrap rate.
        float lfoPhase;

        // depth/mix are slewed toward their targets (like Delay does with its length), so
        // dragging a slider never jumps the read position or the dry/wet balance — both
        // would click if applied instantly.
        float currentDepth;
        float currentMix;

        BypassFade m_Fade;

        public Chorus(float sampleRate, ref AudioMemory memory, Params p)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;

            // ~40ms at 48k: classic chorus territory (10-40ms). A shorter line caps the max
            // modulated delay, so depth has little audible effect.
            var lineLength = math.max(256, (int)(0.04f * this.sampleRate));
            lineL = memory.AllocateArray<float>(lineLength);
            lineR = memory.AllocateArray<float>(lineLength);

            cursorL = 0;
            cursorR = 0;
            currentDepth = p.depth;   // snap at startup: the line is empty anyway
            currentMix = p.mix;
            m_Fade.Configure(this.sampleRate);
        }

        // Capture the arena after all setup allocation is done (after Seal), so the
        // stored copy's buffer pointer is stable. Call before Process.
        public void Bind(AudioMemory memory) => m_Memory = memory;

        // Kept out of line. Inlined through the effects chain into Render, Burst
        // miscompiles the View pointer-to-NativeArray conversion and raises a
        // NullReferenceException on every block (the same failure a chain
        // consumer's crossfade call had).
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void Process(float inputL, float inputR, out float outputL, out float outputR)
        {
            var bufL = m_Memory.View(lineL);
            var bufR = m_Memory.View(lineR);
            var length = bufL.Length;

            if (length == 0)
            {
                outputL = inputL;
                outputR = inputR;
                return;
            }

            // Click-free bypass. When fully bypassed, skip all chorus processing (the
            // lines go stale, which is expected). The crossfade covers the toggle.
            var target = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(target))
            {
                outputL = inputL;
                outputR = inputR;
                return;
            }

            // LFO delay per channel, phase-offset by a quarter cycle so the two
            // channels decorrelate. The modulated delay is read continuously (the
            // fractional read interpolates), so no zipper noise as it sweeps.
            var lfoL = math.sin(2f * math.PI * lfoPhase);
            var lfoR = math.cos(2f * math.PI * lfoPhase);

            // Slew depth and mix toward their targets with a ~20ms one-pole, so a param
            // change moves the read position / dry-wet balance continuously (no clicks).
            const float glideMs = 20f;
            var glide = 1f - math.exp(-1f / (glideMs * 0.001f * sampleRate));
            currentDepth += (p.depth - currentDepth) * glide;
            currentMix += (p.mix - currentMix) * glide;

            var maxDelaySamples = length - 2f;
            var delayL = (0.5f + 0.5f * lfoL) * currentDepth * maxDelaySamples;
            var delayR = (0.5f + 0.5f * lfoR) * currentDepth * maxDelaySamples;

            bufL[cursorL] = inputL;
            bufR[cursorR] = inputR;

            cursorL++; if (cursorL >= length) cursorL = 0;
            cursorR++; if (cursorR >= length) cursorR = 0;

            // Advance the LFO phase one sample, like Lfo does.
            lfoPhase += p.rateHz / sampleRate;
            while (lfoPhase >= 1f) lfoPhase -= 1f;

            var wetL = ReadFractional(bufL, cursorL, delayL, length);
            var wetR = ReadFractional(bufR, cursorR, delayR, length);

            // Crossfade between dry and the delayed signal.
            var fadeMix = m_Fade.Next(target);
            outputL = math.lerp(inputL, wetL, currentMix * fadeMix);
            outputR = math.lerp(inputR, wetR, currentMix * fadeMix);
        }

        // Read the line 'delay' samples behind the write cursor with linear
        // interpolation, so a continuously-sweeping delay produces no zipper noise.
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
