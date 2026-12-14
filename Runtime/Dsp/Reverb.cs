using Unity.Collections;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    public unsafe partial struct Reverb : IDspNode, IStatefulNode
    {
        public const int Lines = 8;
        const int k_Diffusers = 4;
        const int k_DiffuserChannels = k_Diffusers * 2;
        public const float MinSize = 0.05f;
        public const float MaxSize = 4f;

        // The test beep the reverb's card button fires: a short tone injected into the input,
        // so the reverb's settings can be heard without a signal reaching it.
        public const float BeepHz = 440f;
        public const float BeepSeconds = 0.2f;

        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            public float size;
            public float decay;
            public float damping;
            public float modulation;
            public float shimmer;
            public float width;
            [UnityEngine.Range(0f, 1f)] public float mix; // wet/dry: 0 = dry, 1 = fully wet
            [UnityEngine.Tooltip("A trigger counter: bumping it fires a short test beep into the reverb. The reverb card's 🔔 button does this.")]
            public long beep;

            public static Params Default => new Params
            {
                bypass = false,
                size = 0.5f,
                decay = 0.75f,
                damping = 0.35f,
                modulation = 0.2f,
                shimmer = 0f,
                width = 0.8f,
                mix = 1f,
                beep = 0
            };

        }

        public Params p;

        AudioMemory m_Memory;   // captured arena (bind after seal -> pointer-stable)
        AudioMemoryPointer<float> delay;
        AudioMemoryPointer<float> diffuser;

        fixed float damped[Lines];
        fixed float modSin[Lines];
        fixed float modCos[Lines];
        fixed float modRotCos[Lines];
        fixed float modRotSin[Lines];
        fixed int write[Lines];
        fixed int diffuserWrite[k_DiffuserChannels];

        int lineStride;
        int diffuserStride;
        float sampleRate;

        float shimmerRead;
        float currentSize;

        BypassFade m_Fade;

        long m_BeepLast;     // the last 'beep' value seen (a new value fires a tone)
        int m_BeepRemaining;
        int m_BeepTotal;
        float m_BeepPhase;

        static int LengthOf(int line)
        {
            switch (line)
            {
                case 0: return 1447;
                case 1: return 1861;
                case 2: return 2053;
                case 3: return 2467;
                case 4: return 2749;
                case 5: return 3079;
                case 6: return 3413;
                default: return 3767;
            }
        }

        static int DiffuserLengthOf(int index)
        {
            switch (index)
            {
                case 0: return 149;
                case 1: return 211;
                case 2: return 263;
                default: return 331;
            }
        }

        // IStatefulNode: the reverb's tanks come from the root's shared arena. The constructor is
        // kept for standalone use (instruments that build a Reverb over their own arena).
        public void Allocate(int sampleRate, int blockFrames, ref AudioMemory memory)
        {
            this = new Reverb(sampleRate, ref memory, p);
        }

        // The arena is owned by the root and freed there; the reverb's tanks die with it.
        public void Release() { }

        public Reverb(float sampleRate, ref AudioMemory memory, Params p)
        {
            this = default;

            this.p = p;
            this.sampleRate = math.max(1f, sampleRate);

            lineStride = (int)(LengthOf(Lines - 1) * MaxSize * (this.sampleRate / 48000f)) + 512;
            diffuserStride = DiffuserLengthOf(k_Diffusers - 1) + 8;

            delay = memory.AllocateArray<float>(lineStride * Lines);
            diffuser = memory.AllocateArray<float>(diffuserStride * k_DiffuserChannels);

            for (var i = 0; i < Lines; i++)
            {
                var startAngle = (i / (float)Lines) * 2f * math.PI;
                modSin[i] = math.sin(startAngle);
                modCos[i] = math.cos(startAngle);

                var perSample = 0.07f * (i + 1) / this.sampleRate * 2f * math.PI;
                modRotCos[i] = math.cos(perSample);
                modRotSin[i] = math.sin(perSample);
            }

            m_Fade.Configure(this.sampleRate);

            // Arm the beep trigger on the incoming counter, so a preset that was saved with the
            // button already pressed does not fire a tone when the reverb is first built.
            m_BeepLast = p.beep;
        }

        // Capture the arena after all setup allocation is done (after Seal), so the
        // stored copy's buffer pointer is stable. Call before Process.
        public void Bind(AudioMemory memory) => m_Memory = memory;

        public void Process(float inputL, float inputR, out float outputL, out float outputR)
        {
            outputL = 0f;
            outputR = 0f;

            // Click-free bypass. When fully bypassed, output the dry input so any
            // downstream wet/dry mix becomes a no-op, and skip the reverb tank entirely.
            // The test beep is still heard, dry, while the reverb is off.
            var bypassTarget = p.bypass ? 0f : 1f;
            var beep = BeepTone();
            if (m_Fade.CanSkip(bypassTarget))
            {
                outputL = inputL + beep;
                outputR = inputR + beep;
                return;
            }

            // Wet/dry mix, scaled by the bypass crossfade so bypass transitions stay click-free.
            // The beep is split by it: the dry part out the dry path, the wet part into the
            // tank — so at mix 0 nothing reaches the tank (no tail is left behind) and at
            // mix 1 the beep is fully wet.
            var mix = m_Fade.Next(bypassTarget) * p.mix;
            var dry = inputL + beep * (1f - mix);
            var feed = inputL + beep * mix;
            var dryR = inputR + beep * (1f - mix);
            var feedR = inputR + beep * mix;

            Wet(feed, feedR, out var wetL, out var wetR);

            outputL = math.lerp(dry, wetL, mix);
            outputR = math.lerp(dryR, wetR, mix);
        }

        // The wet/dry form for a host that keeps its own dry signal: the tank is fed by the send,
        // and the output blends the dry with the reverb: lerp(dry, wet, mix). The test beep is
        // split by the mix (dry part out the dry path, wet part into the tank), so it follows
        // the mix — and at mix 0 nothing reaches the tank, so no tail is left behind.
        public void ProcessSend(float dryL, float dryR, float sendL, float sendR, out float outputL, out float outputR)
        {
            outputL = 0f;
            outputR = 0f;

            var bypassTarget = p.bypass ? 0f : 1f;
            var beep = BeepTone();
            if (m_Fade.CanSkip(bypassTarget))
            {
                outputL = dryL + beep;
                outputR = dryR + beep;
                return;
            }

            var mix = m_Fade.Next(bypassTarget) * p.mix;
            dryL += beep * (1f - mix);
            dryR += beep * (1f - mix);
            sendL += beep * mix;
            sendR += beep * mix;

            Wet(sendL, sendR, out var wetL, out var wetR);
            outputL = math.lerp(dryL, wetL, mix);
            outputR = math.lerp(dryR, wetR, mix);
        }

        // The test beep's tone for this sample (advancing its state), 0 while none is sounding:
        // a short Hann-windowed sine for auditioning the reverb's settings without a signal.
        float BeepTone()
        {
            if (p.beep != m_BeepLast)
            {
                m_BeepLast = p.beep;
                m_BeepTotal = (int)(BeepSeconds * sampleRate);
                m_BeepRemaining = m_BeepTotal;
                m_BeepPhase = 0f;
            }
            if (m_BeepRemaining == 0) return 0f;

            var progress = 1f - m_BeepRemaining / (float)m_BeepTotal;
            var env = 0.5f * (1f - math.cos(2f * math.PI * progress));
            // m_BeepPhase is in cycles: one cycle of the tone per step of the phase.
            var tone = math.sin(2f * math.PI * m_BeepPhase) * env * 0.25f;
            m_BeepPhase += BeepHz / sampleRate;
            m_BeepRemaining--;
            return tone;
        }

        // The reverb tank for a feed: the wet output only (no dry passthrough, no mix).
        void Wet(float feedL, float feedR, out float wetL, out float wetR)
        {
            var delayBuffer = m_Memory.View(delay);
            var diffuserBuffer = m_Memory.View(diffuser);

            var targetSize = math.clamp(p.size, MinSize, MaxSize);

            if (currentSize <= 0f) currentSize = targetSize;
            else currentSize += (targetSize - currentSize) * math.saturate(400f / sampleRate);

            var size = currentSize;
            var decay = math.clamp(p.decay, 0f, 1f);
            var damping = math.min(math.saturate(p.damping), 0.999f);
            var rateScale = sampleRate / 48000f;

            var inputGain = math.saturate((1f - decay) * 20f);

            var left = Diffuse(diffuserBuffer, feedL, 0);
            var right = Diffuse(diffuserBuffer, feedR, 1);

            var read = new float4x2();

            for (var i = 0; i < Lines; i++)
            {
                var length = LengthOf(i) * size * rateScale;

                var s0 = modSin[i];
                var c0 = modCos[i];
                modSin[i] = s0 * modRotCos[i] + c0 * modRotSin[i];
                modCos[i] = c0 * modRotCos[i] - s0 * modRotSin[i];
                var wobble = s0 * p.modulation * 24f * rateScale;

                var delayed = ReadLine(delayBuffer, i, math.clamp(length + wobble, 4f, lineStride - 4f));

                damped[i] = math.lerp(delayed, damped[i], damping);

                if (i < 4) read[0][i] = damped[i];
                else read[1][i - 4] = damped[i];
            }

            Hadamard(ref read);

            var shimmer = math.saturate(p.shimmer);
            var hasShimmer = shimmer > 0.001f;
            var shimmered = hasShimmer ? ReadShimmer(delayBuffer) : 0f;

            for (var i = 0; i < Lines; i++)
            {
                var fed = (i < 4 ? read[0][i] : read[1][i - 4]) * decay;

                var injected = (i & 1) == 0 ? left : right;

                var value = fed + injected * 0.35f * inputGain;

                if (hasShimmer && i == 3) value = math.lerp(value, shimmered, shimmer * 0.5f);

                WriteLine(delayBuffer, i, value);
            }

            var wide = math.saturate(p.width);
            var a = damped[0] + damped[2] + damped[4] + damped[6];
            var b = damped[1] + damped[3] + damped[5] + damped[7];

            var centre = (a + b) * 0.5f;

            wetL = math.lerp(centre, a, wide);
            wetR = math.lerp(centre, b, wide);
        }

        static void Hadamard(ref float4x2 v)
        {
            for (var span = 1; span < Lines; span <<= 1)
            {
                for (var i = 0; i < Lines; i++)
                {
                    if ((i & span) != 0) continue;

                    var j = i | span;

                    var x = i < 4 ? v[0][i] : v[1][i - 4];
                    var y = j < 4 ? v[0][j] : v[1][j - 4];

                    if (i < 4) v[0][i] = x + y; else v[1][i - 4] = x + y;
                    if (j < 4) v[0][j] = x - y; else v[1][j - 4] = x - y;
                }
            }

            var scale = math.rsqrt((float)Lines);
            v[0] *= scale;
            v[1] *= scale;
        }

        float ReadLine(NativeArray<float> delayBuffer, int line, float delayLength)
        {
            var baseIndex = line * lineStride;
            var position = write[line] - delayLength;

            while (position < 0f) position += lineStride;

            var floored = (int)position;
            var fraction = position - floored;

            var a = delayBuffer[baseIndex + floored % lineStride];
            var b = delayBuffer[baseIndex + (floored + 1) % lineStride];

            return math.lerp(a, b, fraction);
        }

        void WriteLine(NativeArray<float> delayBuffer, int line, float value)
        {
            var baseIndex = line * lineStride;

            write[line] = (write[line] + 1) % lineStride;
            delayBuffer[baseIndex + write[line]] = value;
        }

        float ReadShimmer(NativeArray<float> delayBuffer)
        {
            var window = lineStride * 0.25f;

            shimmerRead += 1f;
            if (shimmerRead >= window) shimmerRead -= window;

            var first = ReadLine(delayBuffer, 0, window - shimmerRead);
            var second = ReadLine(delayBuffer, 0, window - math.frac((shimmerRead + window * 0.5f) / window) * window);

            var fade = shimmerRead / window;

            return math.lerp(first, second, math.abs(fade * 2f - 1f));
        }

        float Diffuse(NativeArray<float> diffuserBuffer, float input, int channel)
        {
            var value = input;

            for (var i = 0; i < k_Diffusers; i++)
            {
                var index = channel * k_Diffusers + i;
                var baseIndex = index * diffuserStride;
                var length = DiffuserLengthOf(i);

                var read = (diffuserWrite[index] + diffuserStride - length) % diffuserStride;
                var delayed = diffuserBuffer[baseIndex + read];

                const float coefficient = 0.62f;
                var written = value + delayed * coefficient;

                diffuserWrite[index] = (diffuserWrite[index] + 1) % diffuserStride;
                diffuserBuffer[baseIndex + diffuserWrite[index]] = written;

                value = delayed - written * coefficient;
            }

            return value;
        }
    }
}
