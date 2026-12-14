using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Flanger. Mechanically a chorus with a much shorter delay (sub-millisecond up to
    // ~10ms) and a strong, signed feedback path. The short modulated delay produces a
    // moving comb filter; feeding the delayed signal back (positive OR negative sign)
    // sharpens the notches into the classic jet-sweep. Negative feedback inverts the
    // comb for the hollow "through-zero" character. Read is fractional (like Delay) so
    // the swept delay stays click-free, and a second LFO widens the stereo image.
    public partial struct Flanger : IDspNode
    {
        // The top of the mix slider.
        public const float MaxMix = 0.5f;

        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [LogRange(0.05f, 5f)] public float rateHz;
            [UnityEngine.Range(0f, 5f)] public float depthMs;
            [UnityEngine.Range(0.5f, 10f)] public float baseDelayMs;
            [UnityEngine.Range(-0.95f, 0.95f)] public float feedback;
            [UnityEngine.Range(0f, MaxMix)] public float mix;
            [UnityEngine.Range(0f, 1f)] public float stereoWidth;

            public static Params Default => new Params
            {
                bypass = false,
                rateHz = 0.4f,
                depthMs = 2f,
                baseDelayMs = 3f,
                feedback = 0.6f,
                mix = 0.5f,
                stereoWidth = 0.7f
            };

        }

        public Params p;

        AudioMemory m_Memory;   // captured arena (bind after seal -> pointer-stable)
        AudioMemoryPointer<float> lineL;
        AudioMemoryPointer<float> lineR;
        int cursorL;
        int cursorR;

        Lfo m_LfoL;
        Lfo m_LfoR;

        float sampleRate;

        BypassFade m_Fade;

        // The read distance in samples, smoothed toward the modulated target. Slewing
        // the actual read distance keeps the read pointer moving continuously; the
        // fractional read below interpolates between samples.
        float currentDelayL;
        float currentDelayR;

        // Up to ~20ms of base + modulation headroom, plus interpolation guard samples.
        const float k_MaxDelayMs = 20f;

        public Flanger(float sampleRate, ref AudioMemory memory, Params p)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;

            var lineLength = (int)(k_MaxDelayMs * 0.001f * this.sampleRate) + 4;
            lineL = memory.AllocateArray<float>(lineLength);
            lineR = memory.AllocateArray<float>(lineLength);

            cursorL = 0;
            cursorR = 0;
            currentDelayL = -1f; // sentinel: snap to target on first sample
            currentDelayR = -1f;

            var lfoParams = new Lfo.Params
            {
                shape = LfoShape.Triangle,
                rateHz = this.p.rateHz,
                depth = 1f // full -1..1 shape; Process maps it to a delay distance
            };
            m_LfoL = new Lfo(this.sampleRate, lfoParams, 0x2C9E77A3u);
            m_LfoR = new Lfo(this.sampleRate, lfoParams, 0x5B1D40F7u);

            m_Fade.Configure(this.sampleRate);
        }

        // Capture the arena after all setup allocation is done (after Seal), so the
        // stored copy's buffer pointer is stable. Call before Process.
        public void Bind(AudioMemory memory) => m_Memory = memory;

        public void Process(float inputL, float inputR, out float outputL, out float outputR)
        {
            // A mix of 0 is dry, so it skips the flanger the same click-free way a bypass does.
            var bypassTarget = p.bypass || p.mix <= 0f ? 0f : 1f;
            if (m_Fade.CanSkip(bypassTarget))
            {
                outputL = inputL;
                outputR = inputR;
                return;
            }

            var bufL = m_Memory.View(lineL);
            var bufR = m_Memory.View(lineR);
            var length = bufL.Length;

            if (length == 0)
            {
                outputL = inputL;
                outputR = inputR;
                return;
            }

            m_LfoL.p.rateHz = p.rateHz;
            m_LfoR.p.rateHz = p.rateHz;

            // Map each LFO's -1..1 shape to a delay distance: base + unipolar sweep of depth.
            var baseDelay = math.max(0f, p.baseDelayMs) * 0.001f * sampleRate;
            var depth = math.max(0f, p.depthMs) * 0.001f * sampleRate;
            var width = math.saturate(p.stereoWidth);
            var lfoL = baseDelay + (m_LfoL.Next() * 0.5f + 0.5f) * depth;
            var lfoRaw = baseDelay + (m_LfoR.Next() * 0.5f + 0.5f) * depth;
            var lfoR = math.lerp(lfoL, lfoRaw, width);

            var targetL = math.clamp(lfoL, 1f, length - 2f);
            var targetR = math.clamp(lfoR, 1f, length - 2f);

            // Glide the actual read distance so the read pointer never jumps.
            const float glideMs = 10f;
            var glide = 1f - math.exp(-1f / (glideMs * 0.001f * sampleRate));
            if (currentDelayL < 0f) currentDelayL = targetL;
            else currentDelayL += (targetL - currentDelayL) * glide;
            if (currentDelayR < 0f) currentDelayR = targetR;
            else currentDelayR += (targetR - currentDelayR) * glide;

            var delayedL = ReadFractional(bufL, cursorL, currentDelayL, length);
            var delayedR = ReadFractional(bufR, cursorR, currentDelayR, length);

            // Signed feedback: this is what turns the chorus-style delay into a flanger.
            var feedback = math.clamp(p.feedback, -0.95f, 0.95f);

            bufL[cursorL] = inputL + delayedL * feedback;
            bufR[cursorR] = inputR + delayedR * feedback;

            cursorL++; if (cursorL >= length) cursorL = 0;
            cursorR++; if (cursorR >= length) cursorR = 0;

            var mixAmount = math.saturate(p.mix);
            var wetL = inputL + (delayedL - inputL) * mixAmount;
            var wetR = inputR + (delayedR - inputR) * mixAmount;

            var mix = m_Fade.Next(bypassTarget);
            outputL = math.lerp(inputL, wetL, mix);
            outputR = math.lerp(inputR, wetR, mix);
        }

        // Read the line 'delay' samples behind the write cursor with linear
        // interpolation, so a continuously-moving delay length produces no zipper
        // noise / sample-jump clicks.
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
