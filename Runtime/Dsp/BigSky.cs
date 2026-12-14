using Unity.Collections;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // A BigSky-style multi-machine reverb: one tank, six characters. Each machine is a
    // different way of driving and tuning the same delay network, the way a hardware
    // multi-reverb shares its engine across its presets:
    //
    //   Room      short lines, heavy damping, fast-attacking input
    //   Hall      the reference tuning of the tank: long primes, wide stereo
    //   Plate     bright, dense, double-diffused; the classic metallic sheen
    //   Spring    its own tank: driven, band-limited delays with "boing" pitch bends
    //   Shimmer   the hall tank plus an octave-up voice fed back into it
    //   Cloud     the longest tuning, extra diffusion and modulation: a dense wash
    //
    // The engine is the same FDN as Reverb (8 pitch-locked lines, 4 allpass diffusers,
    // a Hadamard feedback matrix), so the machines are per-machine constants — line
    // scale, decay curve, damping bias, modulation depth, diffusion passes, input gain —
    // rather than separate algorithms. Only Spring leaves the network entirely: a
    // spring tank does not behave like a room, so it gets its own driven, filtered loop.
    //
    // Every parameter is smoothed where a jump would click (size and machine glide the
    // tank lengths, pre-delay slews its read position), so machines can be switched
    // and presets morphed mid-stream.
    public unsafe partial struct BigSky : IDspNode, IStatefulNode
    {
        // The machines, in BigSky's order. Serialized as a byte, so it is blittable and
        // lerpable like the rest of Params.
        public enum Machine : byte { Room, Hall, Plate, Spring, Shimmer, Cloud }

        public const int Lines = 8;
        const int k_Diffusers = 4;
        const int k_DiffuserChannels = k_Diffusers * 2;
        public const float MinSize = 0.05f;
        public const float MaxSize = 4f;
        public const float MaxPreDelayMs = 250f;

        // The test beep the reverb's card button fires: a short tone injected into the input,
        // so the reverb's settings can be heard without a signal reaching it.
        public const float BeepHz = 440f;
        public const float BeepSeconds = 0.2f;

        [System.Serializable]
        public partial struct Params
        {
            [UnityEngine.Tooltip("Mute the reverb and pass the dry signal through unchanged. The switch fades over ~15ms, so it never clicks.")]
            public bool bypass;
            [UnityEngine.Tooltip("The reverb character. Room is small and close, Hall is a large concert space, Plate is bright and dense, Spring is a driven mechanical tank, Shimmer adds an octave-up glow to a hall, and Cloud is the longest, most smeared wash.")]
            public Machine machine;
            [UnityEngine.Tooltip("Scales every delay line in the tank, so the whole space grows or shrinks together — like moving the walls. Changing it glides smoothly rather than jumping.")]
            public float size;
            [UnityEngine.Tooltip("How long the tail rings after a sound stops. The curve is shaped per machine: a short sweep on Room is still a much longer sweep on Cloud.")]
            public float decay;
            [UnityEngine.Tooltip("How quickly high frequencies die out inside the reverb. Low keeps the tail bright and glassy; high darkens it toward a natural, muffled space.")]
            public float damping;
            [UnityEngine.Tooltip("A slow drift of the tank's delay lengths that detunes the wash and blurs echoes into a smooth bed. On Spring it bends the pitch — the boing of a shaken tank.")]
            public float modulation;
            [UnityEngine.Tooltip("Spring only: how hard the input is driven into the spring tank. Higher settings add grit and compression, like pushing a real driver harder.")]
            public float drive;
            [UnityEngine.Tooltip("Shimmer and Cloud only: how much of the octave-up voice folds back into the tank — a choir-like glow an octave above the input, building as it recirculates.")]
            public float shimmer;
            [UnityEngine.Tooltip("Stereo spread of the tail. 0 collapses it to mono; 1 sends the left and right halves of the tank to their own channels for the widest wash.")]
            public float width;
            [UnityEngine.Range(0f, 1f)]
            [UnityEngine.Tooltip("Wet/dry blend: 0 = dry signal only, 1 = fully wet. At 0 nothing reaches the tank, so no tail is left behind.")]
            public float mix; // wet/dry: 0 = dry, 1 = fully wet
            [UnityEngine.Range(0f, MaxPreDelayMs)]
            [UnityEngine.Tooltip("A short silence before the reverb starts. It separates the dry sound from the tail, keeping attacks clear in a big space without shortening the decay.")]
            public float preDelayMs;
            [UnityEngine.Tooltip("Sustain the tail indefinitely: the input is muted and whatever is in the tank rings on, slowly darkening forever. Freeze an empty tank and it stays silent.")]
            public bool freeze;
            [UnityEngine.Tooltip("A trigger counter: bumping it fires a short test beep into the reverb. The reverb card's 🔔 button does this.")]
            public long beep;

            public static Params Default => new Params
            {
                bypass = false,
                machine = Machine.Hall,
                size = 1f,
                decay = 0.8f,
                damping = 0.3f,
                modulation = 0.25f,
                drive = 0.3f,
                shimmer = 0.3f,
                width = 0.9f,
                mix = 1f,
                preDelayMs = 0f,
                freeze = false,
                beep = 0
            };
        }

        public Params p;

        AudioMemory m_Memory;   // captured arena (bind after seal -> pointer-stable)
        AudioMemoryPointer<float> delay;
        AudioMemoryPointer<float> diffuser;
        AudioMemoryPointer<float> predelay;

        fixed float damped[Lines];
        fixed float lfo[Lines];         // this sample's wobble in samples, per line
        fixed float modSin[Lines];
        fixed float modCos[Lines];
        fixed float modRotCos[Lines];
        fixed float modRotSin[Lines];
        fixed int write[Lines];
        fixed int diffuserWrite[k_DiffuserChannels];

        // The spring tank's filter states, per channel: the driver bandpass that shapes
        // what enters the spring, and the tail lowpass on what it returns.
        fixed float springInLow[2];
        fixed float springInHp[2];
        fixed float springTailLow[2];

        int lineStride;
        int diffuserStride;
        int predelayStride;
        int predelayWrite;
        float sampleRate;

        float currentScale;       // size x machine multiplier, slewed so machine changes glide
        float currentPreDelay;    // ms, slewed so moving the read position never steps
        float shimmerRead;

        BypassFade m_Fade;

        long m_BeepLast;     // the last 'beep' value seen (a new value fires a tone)
        int m_BeepRemaining;
        int m_BeepTotal;
        float m_BeepPhase;

        // Prime delay lengths in samples at 48 kHz (cheap-to-mutually-prime), scaled
        // per machine and sample rate.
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

        // How much of the tank each machine uses: a room is the same network, tuned
        // down to a quarter of the line lengths.
        static float SizeMulOf(Machine m)
        {
            switch (m)
            {
                case Machine.Room: return 0.25f;
                case Machine.Plate: return 0.5f;
                case Machine.Cloud: return 2f;
                default: return 1f;
            }
        }

        // Decay is a curve, not a gain: the same knob reads as a much shorter tail on
        // a room than a hall. The exponent shapes feedback = decay^power per machine.
        static float DecayPowerOf(Machine m)
        {
            switch (m)
            {
                case Machine.Room: return 1.4f;
                case Machine.Plate: return 0.9f;
                case Machine.Spring: return 0.6f;
                case Machine.Cloud: return 0.85f;
                default: return 1f;
            }
        }

        // Machines sit at different points on the brightness dial even with the same
        // damping knob: plates are glassy, rooms absorb.
        static float DampingBiasOf(Machine m)
        {
            switch (m)
            {
                case Machine.Room: return 0.08f;
                case Machine.Plate: return -0.12f;
                case Machine.Cloud: return -0.05f;
                default: return 0f;
            }
        }

        // LFO depth in samples at modulation 1: clouds wobble far more than rooms, and
        // the spring wobbles most of all — its depth is the "boing" of a shaken tank.
        static float ModDepthOf(Machine m)
        {
            switch (m)
            {
                case Machine.Room: return 6f;
                case Machine.Hall: return 18f;
                case Machine.Plate: return 10f;
                case Machine.Spring: return 60f;
                case Machine.Shimmer: return 16f;
                case Machine.Cloud: return 40f;
                default: return 0f;
            }
        }

        // How many times the input runs through the allpass diffuser: bright, dense
        // machines (plate, cloud) smear the input twice.
        static int DiffusePassesOf(Machine m)
        {
            switch (m)
            {
                case Machine.Plate: return 2;
                case Machine.Cloud: return 2;
                default: return 1;
            }
        }

        // Rooms attack harder than halls: a short tank can take more drive before it
        // booms, and room presets are heard close-up.
        static float InputGainMulOf(Machine m)
        {
            switch (m)
            {
                case Machine.Room: return 1.6f;
                case Machine.Plate: return 1.3f;
                case Machine.Cloud: return 1.2f;
                default: return 1f;
            }
        }

        // The two spring lengths in samples at 48 kHz: a real tank's two springs are
        // deliberately mismatched, so the two channels do not ring in unison.
        static float SpringLengthOf(int channel) => channel == 0 ? 1700f : 1930f;

        // IStatefulNode: the tanks come from the root's shared arena. The constructor is
        // kept for standalone use (instruments that build a BigSky over their own arena).
        public void Allocate(int sampleRate, int blockFrames, ref AudioMemory memory)
        {
            this = new BigSky(sampleRate, ref memory, p);
        }

        // The arena is owned by the root and freed there; the tanks die with it.
        public void Release() { }

        public BigSky(float sampleRate, ref AudioMemory memory, Params p)
        {
            this = default;

            this.p = p;
            this.sampleRate = math.max(1f, sampleRate);

            // Cloud doubles the tank, so the stride must hold it at max size and rate.
            lineStride = (int)(LengthOf(Lines - 1) * MaxSize * 2f * (this.sampleRate / 48000f)) + 512;
            diffuserStride = DiffuserLengthOf(k_Diffusers - 1) + 8;
            predelayStride = (int)(MaxPreDelayMs * 0.001f * this.sampleRate) + 16;

            delay = memory.AllocateArray<float>(lineStride * Lines);
            diffuser = memory.AllocateArray<float>(diffuserStride * k_DiffuserChannels);
            predelay = memory.AllocateArray<float>(predelayStride * 2);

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
            // downstream wet/dry mix becomes a no-op, and skip the tank entirely.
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

        // The reverb engine for a feed: the wet output only (no dry passthrough, no mix).
        void Wet(float feedL, float feedR, out float wetL, out float wetR)
        {
            var delayBuffer = m_Memory.View(delay);
            var diffuserBuffer = m_Memory.View(diffuser);

            RunPreDelay(ref feedL, ref feedR);

            // Size and the machine's tank multiplier slew together, so switching machines
            // glides the line lengths instead of jumping them (a jump in a delay length is
            // a click). The glide is a one-pole with a ~17 ms time constant (~80 ms to settle),
            // fast enough that the longest lines' many samples per unit of scale stay inaudible.
            var targetScale = math.clamp(p.size, MinSize, MaxSize) * SizeMulOf(p.machine);
            if (currentScale <= 0f) currentScale = targetScale;
            else currentScale += (targetScale - currentScale) * math.saturate(60f / sampleRate);
            var scale = currentScale;

            var rateScale = sampleRate / 48000f;
            var decay = math.pow(math.clamp(p.decay, 0f, 1f), DecayPowerOf(p.machine));
            var damping = math.clamp(p.damping + DampingBiasOf(p.machine), 0f, 0.999f);

            // Every line's LFO advances every sample, whichever machine is reading it —
            // the spring borrows the first two when it is active.
            for (var i = 0; i < Lines; i++)
            {
                var s0 = modSin[i];
                var c0 = modCos[i];
                modSin[i] = s0 * modRotCos[i] + c0 * modRotSin[i];
                modCos[i] = c0 * modRotCos[i] - s0 * modRotSin[i];
                lfo[i] = s0 * p.modulation * ModDepthOf(p.machine) * rateScale;
            }

            if (p.machine == Machine.Spring)
            {
                SpringWet(delayBuffer, feedL, feedR, scale, rateScale, decay, damping, out wetL, out wetR);
                return;
            }

            var inputGain = math.saturate((1f - decay) * 20f) * InputGainMulOf(p.machine);
            if (p.freeze)
            {
                // Freeze: mute the input and hold the feedback near the rail. The tank
                // rings on; damping keeps darkening it, like a wash fading into itself.
                inputGain = 0f;
                decay = 0.995f;
            }

            var left = Diffuse(diffuserBuffer, feedL, 0, DiffusePassesOf(p.machine));
            var right = Diffuse(diffuserBuffer, feedR, 1, DiffusePassesOf(p.machine));

            var read = new float4x2();

            for (var i = 0; i < Lines; i++)
            {
                var length = LengthOf(i) * scale * rateScale;

                var delayed = ReadLine(delayBuffer, i, math.clamp(length + lfo[i], 4f, lineStride - 4f));

                damped[i] = math.lerp(delayed, damped[i], damping);

                if (i < 4) read[0][i] = damped[i];
                else read[1][i - 4] = damped[i];
            }

            Hadamard(ref read);

            // The octave-up voice: the shimmer machine runs it at full level, the cloud
            // machine keeps a whisper of it so its wash can sparkle.
            var shimmerAmount = p.machine == Machine.Shimmer ? math.saturate(p.shimmer)
                : p.machine == Machine.Cloud ? math.saturate(p.shimmer) * 0.5f
                : 0f;
            var hasShimmer = shimmerAmount > 0.001f;
            var shimmered = hasShimmer ? ReadShimmer(delayBuffer) : 0f;

            for (var i = 0; i < Lines; i++)
            {
                var fed = (i < 4 ? read[0][i] : read[1][i - 4]) * decay;

                var injected = (i & 1) == 0 ? left : right;

                var value = fed + injected * 0.35f * inputGain;

                if (hasShimmer && i == 3) value = math.lerp(value, shimmered * 0.8f, shimmerAmount * 0.5f);

                // Frozen tanks recirculate for minutes; the soft clip is the safety rail
                // that keeps a sustained wash bounded instead of slowly ballooning.
                if (p.freeze) value = math.tanh(value);

                WriteLine(delayBuffer, i, value);
            }

            var wide = math.saturate(p.width);
            var a = damped[0] + damped[2] + damped[4] + damped[6];
            var b = damped[1] + damped[3] + damped[5] + damped[7];

            var centre = (a + b) * 0.5f;

            wetL = math.lerp(centre, a, wide);
            wetR = math.lerp(centre, b, wide);
        }

        // The spring machine: its own two-line tank, because a spring does not behave
        // like a room. The input is driven hard into a bandpass (a spring only responds
        // in its mechanical band, roughly 150 Hz – 5 kHz), the two mismatched spring
        // delays ring back through a darkened return filter, and the modulation knob
        // bends the read position — the "boing" of shaking the tank.
        void SpringWet(NativeArray<float> delayBuffer, float feedL, float feedR, float scale, float rateScale, float decay, float damping, out float wetL, out float wetR)
        {
            var drive = math.saturate(p.drive);

            // The return feedback tops out below the rail: a spring's resonant buildup is
            // strong (the return filter barely attenuates in-band), so the loop is kept
            // deliberately short of ringing up into distortion.
            var feedback = p.freeze ? 0.995f : math.min(0.15f + decay * 0.7f, 0.85f);

            var cutoff = math.lerp(5200f, 700f, damping);
            var lowCoef = OnePole(cutoff);
            var highCoef = OnePole(160f);
            var tailCoef = OnePole(cutoff * 0.6f);

            var inputGain = p.freeze ? 0f : 1f;

            var a = 0f;
            var b = 0f;

            for (var c = 0; c < 2; c++)
            {
                var input = c == 0 ? feedL : feedR;

                // The driver: pushed into the spring, then band-limited to the spring's
                // response — this is what makes a spring sound like a spring and not a room.
                var driven = math.tanh(input * (1f + drive * 6f) * inputGain) * 0.5f;

                // The bandpass, in the right order: the spring only responds in its
                // mechanical band, so the driven signal is lowpassed to its top edge
                // first, then highpassed to its bottom edge.
                var low = springInLow[c] + (driven - springInLow[c]) * lowCoef;
                springInLow[c] = low;
                var highLow = springInHp[c] + (low - springInHp[c]) * highCoef;
                springInHp[c] = highLow;
                var bandpassed = low - highLow;

                // The boing: the spring's LFO depth is far deeper than the tank's, so the
                // pitch bend is audible — the sound of the spring being stretched.
                var boing = lfo[c];
                var length = math.clamp(SpringLengthOf(c) * scale * rateScale + boing, 4f, lineStride - 4f);
                var read = ReadLine(delayBuffer, c, length);

                // The transducer return: darkened, then recirculated. The mismatched
                // spring lengths keep the two channels from ringing in unison.
                var tail = springTailLow[c] + (read - springTailLow[c]) * tailCoef;
                springTailLow[c] = tail;

                var value = bandpassed * 0.45f + tail * feedback;

                if (p.freeze) value = math.tanh(value);

                WriteLine(delayBuffer, c, value);

                // The output sits a little under the input level: a spring tank is
                // resonant, and the mix knob expects a wash, not a runaway.
                var wet = (tail + bandpassed * 0.15f) * 0.7f;
                if (c == 0) a = wet; else b = wet;
            }

            var wide = math.saturate(p.width);
            var centre = (a + b) * 0.5f;

            wetL = math.lerp(centre, a, wide);
            wetR = math.lerp(centre, b, wide);
        }

        // One-pole smoothing coefficient for a lowpass at 'hz' at this sample rate.
        float OnePole(float hz) => 1f - math.exp(-2f * math.PI * math.max(20f, hz) / sampleRate);

        // The stereo pre-delay: both channels wait in their own line before the tank,
        // slewing so moving the knob slides the read position instead of stepping it.
        void RunPreDelay(ref float feedL, ref float feedR)
        {
            var target = math.clamp(p.preDelayMs, 0f, MaxPreDelayMs);
            if (target <= 0f && currentPreDelay <= 0f) return;

            if (target != currentPreDelay)
                currentPreDelay += (target - currentPreDelay) * math.saturate(200f / sampleRate);

            var buffer = m_Memory.View(predelay);

            predelayWrite = (predelayWrite + 1) % predelayStride;
            buffer[predelayWrite] = feedL;
            buffer[predelayStride + predelayWrite] = feedR;

            var samples = currentPreDelay * 0.001f * sampleRate;
            if (samples < 1f) return;

            var position = predelayWrite - samples;
            while (position < 0f) position += predelayStride;

            var floored = (int)position;
            var fraction = position - floored;
            var next = (floored + 1) % predelayStride;

            feedL = math.lerp(buffer[floored], buffer[next], fraction);
            feedR = math.lerp(buffer[predelayStride + floored], buffer[predelayStride + next], fraction);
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

        // The octave-up voice: two taps crawl backwards through line 0 at double speed
        // (a read position moving one sample further back per sample plays the line
        // twice as fast), crossfading where they meet so the splice is inaudible.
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

        float Diffuse(NativeArray<float> diffuserBuffer, float input, int channel, int passes)
        {
            for (var pass = 0; pass < passes; pass++)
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

                input = value;
            }

            return input;
        }
    }
}
