using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    public partial struct Delay : IDspNode, IStatefulNode
    {
        // Delay-time slider limit, shared by the [Range] attribute and anything that modulates the delay time.
        public const float MaxDelayMs = 2000f;
        public const float MaxFeedback = 0.99f;

        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [UnityEngine.Range(0f, MaxDelayMs)] public float delayMs;
            [UnityEngine.Range(0f, 0.99f)] public float feedback;
            [UnityEngine.Range(0f, 1f)] public float damping;
            [UnityEngine.Range(0f, 1f)] public float pingPong;
            [UnityEngine.Range(0f, 1f)] public float mix;

            public static Params Default => new Params
            {
                bypass = false,
                delayMs = 250f,
                feedback = 0.5f,
                damping = 0.3f,
                pingPong = 1f,
                mix = 0.35f
            };

        }

        public Params p;

        AudioMemory m_Memory;   // captured arena (bind after seal -> pointer-stable)
        AudioMemoryPointer<float> lineL;
        AudioMemoryPointer<float> lineR;
        int cursorL;
        int cursorR;
        float dampL;
        float dampR;

        float sampleRate;

        BypassFade m_Fade;

        // The delay length in samples, smoothed toward the target. Modulating the
        // target directly (e.g. an LFO on delayMs) would jump the read position and
        // click; slewing the *actual* read distance keeps the read pointer moving
        // continuously, and the fractional read below interpolates between samples.
        float currentDelay;

        // IStatefulNode: the delay lines come from the root's shared arena. The pointer-taking
        // constructor is kept for owners that size their own lines (the voice's echo).
        public void Allocate(int sampleRate, int blockFrames, ref AudioMemory memory)
        {
            var length = (int)(MaxDelayMs * 0.001f * math.max(1f, sampleRate)) + 512;
            this = new Delay(sampleRate, memory.AllocateArray<float>(length), memory.AllocateArray<float>(length), p);
        }

        // The arena is owned by the root and freed there; the lines die with it.
        public void Release() { }

        public Delay(float sampleRate, AudioMemoryPointer<float> lineL, AudioMemoryPointer<float> lineR, Params p)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.lineL = lineL;
            this.lineR = lineR;
            this.p = p;
            cursorL = 0;
            cursorR = 0;
            dampL = 0f;
            dampR = 0f;
            currentDelay = -1f; // sentinel: snap to target on first sample
            m_Fade = default;
            m_Fade.Configure(this.sampleRate);
        }

        // Capture the arena after all setup allocation is done (after Seal), so the
        // stored copy's buffer pointer is stable. Call before Process.
        public void Bind(AudioMemory memory) => m_Memory = memory;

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

            // Click-free bypass. When fully bypassed, skip all delay processing (the
            // line goes stale, which is expected). The crossfade covers the toggle.
            var bypassTarget = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(bypassTarget))
            {
                outputL = inputL;
                outputR = inputR;
                return;
            }

            var targetDelay = math.clamp(p.delayMs * 0.001f * sampleRate, 1f, length - 2f);

            // Snap on the first sample, otherwise glide toward the target with a ~20ms
            // one-pole: fast enough to track LFO modulation, slow enough that the read
            // pointer never jumps (which is what clicks).
            const float glideMs = 20f;
            var glide = 1f - math.exp(-1f / (glideMs * 0.001f * sampleRate));
            if (currentDelay < 0f) currentDelay = targetDelay;
            else currentDelay += (targetDelay - currentDelay) * glide;

            var damping = math.min(math.saturate(p.damping), 0.999f);

            var delayedL = ReadFractional(bufL, cursorL, currentDelay, length);
            var delayedR = ReadFractional(bufR, cursorR, currentDelay, length);

            // One-pole lowpass in each feedback path, so repeats darken over time.
            dampL = math.lerp(delayedL, dampL, damping);
            dampR = math.lerp(delayedR, dampR, damping);

            // Feedback crosses channels by pingPong: 0 is straight per-channel, 1 is full L<->R bounce.
            var fbL = math.lerp(dampL, dampR, p.pingPong);
            var fbR = math.lerp(dampR, dampL, p.pingPong);

            bufL[cursorL] = inputL + fbL * p.feedback;
            bufR[cursorR] = inputR + fbR * p.feedback;

            cursorL++; if (cursorL >= length) cursorL = 0;
            cursorR++; if (cursorR >= length) cursorR = 0;

            var wetL = inputL + (delayedL - inputL) * p.mix;
            var wetR = inputR + (delayedR - inputR) * p.mix;

            // Crossfade between dry (bypassed) and the delayed signal.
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
