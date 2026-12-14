using Dffrnt.AudioKore.Dsp;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Space
{
    // Engine D: a polyphonic Karplus-Strong plucked string, voiced through the shared note
    // allocator (VoiceAllocator). The arp triggers it exactly like the granular note voice
    // (engine C) — a note is a fresh pluck at the note's pitch, levelled by the velocity — and
    // overlapping notes each get their own string, the oldest stolen when all are busy. The
    // instrument's voiceEngine choice picks between C, D and E; an idle engine keeps its
    // state but its level rides the crossfade down, and the switch crossfades, so a change never clicks.
    //
    // A string: a ring buffer one period long, filled with a pick burst when its note starts.
    // Each sample reads the buffer through a first-order allpass (fractional tuning plus the
    // stiffness stretch — a stiffer string's upper partials sit sharp, like a real piano
    // string), low-passes the result (the string's damping — the swept brightness) and writes
    // it back scaled by the loop gain (the swept decay), so the tone darkens and fades like a
    // real string. Each note is a unison pair: two strings detuned around the note's pitch, a
    // to the left and b to the right (only run when the detune is set), for width and slow
    // beating. The summed strings then go through the voice's own filter (its cutoff tracks the
    // last plucked note when 🎵 is on, and its LFO sweeps it), and out to the instrument's
    // shared delay -> distortion tail.
    //
    // Two humanising passes sit on the pluck: per-pluck jitter randomly retunes every pluck by a
    // few cents (repeated notes never land identically), and sympathetic resonance lets each
    // pluck excite the other sounding strings, scaled by pitch proximity, so overlapping notes
    // ring into each other like strings on a real instrument's body.
    //
    // The pluck rings past its gate — the decay is the release — so each string outlives its
    // allocator voice: the envelope holds the slot for about one decay (so a busy slot is only
    // stolen once its string has faded), and the string itself keeps sounding until its own
    // level dies away.
    [GenerateLfos]
    public unsafe partial struct KarplusVoice : IDspNode, IStatefulNode
    {
        // The lowest pitch a string can hold (the buffers are sized for it). Notes are clamped
        // up to this, so a sub-audio note cannot ask for an impossible string.
        public const float MinFrequency = 20f;

        // What hits the string when a note starts: a white-noise burst (the classic pluck), a
        // smooth raised-cosine pulse (a soft mallet, sine-like), a heavily pre-filtered burst
        // (a thumb's flesh damping the string), a near-impulse (the brightest), a front-loaded
        // thwack (a piano hammer), a rectangular pulse (a reed's odd harmonics), a sawtooth
        // ramp (a stringy 1/n series), a decaying sine (a pure, breathy tone), or a tuned
        // partial stack (a glassy bell).
        public enum ExciteMode { Noise, Mallet, Thumb, Pick, Hammer, Pulse, Ramp, Sine, Bell }

        // One string of the unison pair: the loop's state. 'gBase' holds -ln(1000) / frequency,
        // so the per-pass loop gain is exp(gBase / decay) and follows the swept decay live.
        internal struct SubString
        {
            public int length;   // the loop's period, in samples
            public int pos;      // the ring cursor
            public float gBase;  // -ln(1000) / freq: per-pass gain = exp(gBase / decay)
            public float lp;     // the loop low-pass's state
            public float apc;    // the loop allpass's coefficient
            public float apx;    // the loop allpass's input state
            public float apy;    // the loop allpass's output state
        }

        // One note's playing state, per allocator voice slot: the unison pair.
        internal struct StringVoice
        {
            public byte active;
            public float velocity; // the pluck's level, captured at NoteOn (the amplitude rides live)
            public SubString a;
            public SubString b;
            public byte bLive;   // set when b was plucked (b is only plucked when the detune is on)
        }

        // Published for the editor: the live (LFO-swept) values, paired with the same-named
        // params fields by the generated TryLive resolver (the sliders' markers and swing bands).
        public struct Telemetry
        {
            public float cutoff;
            public float decaySeconds;
            public float brightness;
        }

        public Telemetry telemetry;

        [System.Serializable]
        public struct Params
        {
            public const float MinCutoff = 40f;
            public const float MaxCutoff = 20000f;
            public const float MinQ = 0.05f;
            public const float MaxQ = 20f;
            public const float MinBrightness = 200f;
            public const float MaxBrightness = 12000f;
            public const float MinDecay = 0.05f;
            public const float MaxDecay = 12f;

            public bool bypass;
            [UnityEngine.Tooltip("Solo: the strings' raw output alone feeds the limiter and crossover — skipping the echo and distortion — and every other layer falls silent.")]
            public bool solo;
            [UnityEngine.Tooltip("Fade: the strings fade in or out over the instrument's fade length (in beats, set on the instrument card) instead of switching. The card's F button lights while the strings are faded out.")]
            public bool fade;
            [Row]
            [Label("♪"), LabelWidth(18)]
            [UnityEngine.Range(-24, 24)]
            [UnityEngine.Tooltip("The semitones the strings shift every note they play by (on top of the arp's own transpose), clamped to the MIDI range.")]
            public int transpose;
            [Row]
            [Label("🔊")]
            [UnityEngine.Range(0f, 1f)]
            [UnityEngine.Tooltip("The plucks' level.")]
            public float amplitude;
            [Label("🍂"), LabelWidth(18)]
            [Modulated(ModKind.Octaves, MinDecay, MaxDecay, true, 2f)]
            [UnityEngine.Tooltip("How long a pluck takes to fade to silence — the string's ringing time, swept by its decay LFO.")]
            [Telemetry]
            public Sweep decaySeconds;
            [Row, HorizontalLine(padding: 5f)]
            [Label("🌫"), LabelWidth(18)]
            [UnityEngine.Tooltip("The type of the voice's filter: low-pass, high-pass, band-pass or notch.")]
            public FilterMode mode;
            [Label("Q")]
            [UnityEngine.Range(MinQ, MaxQ)]
            [UnityEngine.Tooltip("The resonance of the voice's filter.")]
            public float resonanceQ;
            [Label("🎵")]
            [UnityEngine.Tooltip("The note the arpeggiator last plucked adds its frequency to the voice's cutoff instead of replacing it, so higher notes sound brighter.")]
            public bool cutoffFromNote;
            [Row]
            [Label("🎚"), LabelWidth(18)]
            [Modulated(ModKind.Octaves, MinCutoff, MaxCutoff, true, SpaceEngine.MaxCutoffLfoOctaves)]
            [UnityEngine.Tooltip("The cutoff of the voice's filter (Hz), swept by its cutoff LFO. The last plucked note is added to it when '🎵' is on.")]
            [Telemetry]
            public Sweep cutoff;
            [Row, HorizontalLine(padding: 5f)]
            [Label("☀"), LabelWidth(18)]
            [Modulated(ModKind.Octaves, MinBrightness, MaxBrightness, true, 2f)]
            [UnityEngine.Tooltip("The string's damping: the low-pass cutoff in the loop, which sets how fast the pluck darkens — swept by its brightness LFO while it rings.")]
            [Telemetry]
            public Sweep brightness;
            [Label("📍"), LabelWidth(18)]
            [UnityEngine.Range(0f, 0.5f)]
            [UnityEngine.Tooltip("Where along the string the pick sits (0 = at the bridge). 0 is the brightest pluck, 0.5 the softest.")]
            public float pluckPosition;
            [Row, HorizontalLine(padding: 5f)]
            [Label("🔨"), LabelWidth(18)]
            [UnityEngine.Tooltip("What hits the string: a white-noise burst (the classic pluck), a smooth raised-cosine pulse (a soft mallet), a heavily pre-filtered burst (a thumb), a near-impulse (the brightest), a front-loaded thwack (a piano hammer), a rectangular pulse (a reed), a sawtooth ramp (stringy), a decaying sine (a pure, breathy tone), or a tuned partial stack (a bell).")]
            public ExciteMode excitation;
            [Label("🦴"), LabelWidth(18)]
            [UnityEngine.Range(0f, 1f)]
            [UnityEngine.Tooltip("The string's inharmonicity: how much its upper partials sit sharp of the pure harmonic series, like a stiff piano string. High settings go bell- or kalimba-like.")]
            public float inharmonicity;
            [Label("🥴"), LabelWidth(18)]
            [UnityEngine.Range(0f, 50f)]
            [UnityEngine.Tooltip("The unison pair's detune in cents: every note is two strings, one to each side, tuned either side of the pitch. 0 is a single centred string.")]
            public float unisonDetune;
            [Label("🤪"), LabelWidth(18)]
            [UnityEngine.Range(0f, 25f)]
            [UnityEngine.Tooltip("Per-pluck pitch jitter in cents: every pluck (and each string of its pair) is randomly retuned by up to this much, so repeated notes never land on the exact same pitch — like a player's hands, not a machine.")]
            public float jitter;
            [Label("🔔"), LabelWidth(18)]
            [UnityEngine.Range(0f, 1f)]
            [UnityEngine.Tooltip("Sympathetic resonance: a pluck also excites the other sounding strings, strongest at nearby pitches — the strings answer each other like a real instrument's body.")]
            public float sympathy;

            public static Params Default => new Params
            {
                amplitude = 0.8f,
                decaySeconds = new Sweep { value = 2.5f, rate = 1f, type = SpaceLfoType.Sin },
                mode = FilterMode.Lowpass,
                resonanceQ = 0.707f,
                cutoffFromNote = false,
                cutoff = new Sweep { value = 8000f, rate = 1f, type = SpaceLfoType.Sin },
                brightness = new Sweep { value = 4000f, rate = 1f, type = SpaceLfoType.Sin },
                pluckPosition = 0.15f,
                excitation = ExciteMode.Noise,
                inharmonicity = 0f,
                unisonDetune = 0f,
                jitter = 2f,
                sympathy = 0.5f
            };

            // Floats blend; the choices (bypass, fade, mode, note tracking, exciter) snap to 'b'.
            public static Params Lerp(in Params a, in Params b, float k) => new Params
            {
                bypass = b.bypass,
                fade = b.fade, // a choice snaps, like bypass
                amplitude = math.lerp(a.amplitude, b.amplitude, k),
                decaySeconds = Sweep.Lerp(a.decaySeconds, b.decaySeconds, k),
                mode = b.mode,
                resonanceQ = math.lerp(a.resonanceQ, b.resonanceQ, k),
                cutoffFromNote = b.cutoffFromNote,
                cutoff = Sweep.Lerp(a.cutoff, b.cutoff, k),
                brightness = Sweep.Lerp(a.brightness, b.brightness, k),
                pluckPosition = math.lerp(a.pluckPosition, b.pluckPosition, k),
                excitation = b.excitation,
                inharmonicity = math.lerp(a.inharmonicity, b.inharmonicity, k),
                unisonDetune = math.lerp(a.unisonDetune, b.unisonDetune, k),
                jitter = math.lerp(a.jitter, b.jitter, k),
                sympathy = math.lerp(a.sympathy, b.sympathy, k)
            };
        }

        public Params p;

        float sampleRate;
        AudioMemory m_Memory;
        VoiceAllocator m_Voices;                 // the note allocator: slots, stealing, gate lengths
        AudioMemoryPointer<float> strings;       // every slot's unison pair, MaxLength apart
        AudioMemoryPointer<StringVoice> m_States;
        // The sounding-pair count lives in the arena, not in the struct: copies of a voice (the
        // tests pass one by value) share it, so the idle fast path sees every pluck.
        AudioMemoryPointer<int> m_ActiveCountMem;
        int* m_ActiveCount;
        float* m_Buf;
        StringVoice* m_Strings;
        int m_MaxLength;
        int m_Note;          // the note most recently plucked: the filter's cutoff tracks it while p.cutoffFromNote is on
        float m_NoteHz;      // that note's frequency in Hz, captured at the pluck: the per-sample cutoff track is a field load, not a pow()
        StateVariableFilter m_FilterL, m_FilterR;
        BypassFade m_Fade;
        uint m_Rng;

        // The allocator's envelope is only a slot lease, not a sound shape: attack straight in,
        // hold while the note's gate runs, then hold the slot for about one decay so a string is
        // never stolen while it still rings audibly.
        Adsr.Params LeaseEnvelope() => new Adsr.Params
        {
            attackSeconds = 0.001f,
            decaySeconds = 0f,
            sustainLevel = 1f,
            releaseSeconds = math.clamp(p.decaySeconds.value, 0.05f, 10f),
            curve = 0.5f
        };

        // IStatefulNode: the strings and the allocator's voices come from the root's shared
        // arena. The constructor is kept for standalone use (the tests build a voice over their
        // own arena).
        public void Allocate(int sampleRate, int blockFrames, ref AudioMemory memory)
        {
            this = new KarplusVoice(sampleRate, ref memory, p);
        }

        // The arena is owned by the root and freed there; the strings die with it.
        public void Release() { }

        public KarplusVoice(float sampleRate, ref AudioMemory memory, Params p)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            m_Rng = 0x9E3779B9u;
            m_Note = -1; // no note yet: a note-tracking cutoff keeps the own until the first pluck
            m_Fade.Configure(this.sampleRate);
            if (p.bypass) m_Fade.Snap(0f); // a voice built bypassed starts silent, not fading out

            var lp = new StateVariableFilter.Params { mode = p.mode, cutoffHz = p.cutoff.value, resonanceQ = p.resonanceQ };
            m_FilterL = new StateVariableFilter(this.sampleRate, lp);
            m_FilterR = new StateVariableFilter(this.sampleRate, lp);

            m_MaxLength = (int)(this.sampleRate / MinFrequency) + 1;
            strings = memory.AllocateArray<float>(VoiceAllocator.MaxVoices * 2 * m_MaxLength);
            m_States = memory.AllocateArray<StringVoice>(VoiceAllocator.MaxVoices);
            m_ActiveCountMem = memory.AllocateArray<int>(1);
            m_Voices = new VoiceAllocator(this.sampleRate, ref memory, LeaseEnvelope());
            m_Memory = memory;
        }

        // Capture the sealed arena (after Seal), so the stored pointers are stable. Call before Next.
        public void Bind(AudioMemory memory)
        {
            m_Memory = memory;
            m_Buf = (float*)memory.View(strings).GetUnsafePtr();
            m_Strings = (StringVoice*)memory.View(m_States).GetUnsafePtr();
            m_ActiveCount = (int*)memory.View(m_ActiveCountMem).GetUnsafePtr();
            *m_ActiveCount = 0;
            m_Voices.Bind(memory);
        }

        // A note is a fresh pluck: the allocator picks its slot (free slots first, the oldest
        // voice stolen when all are busy), and that slot's string pair is retuned to the note's
        // pitch and refilled with the exciter's burst levelled by the velocity. The duration is
        // the gate — the allocator releases the slot after it, while the strings keep ringing
        // past it. Replucking a busy slot restarts that pair.
        public void NoteOn(int note, float velocity, int durationSamples)
        {
            if (p.bypass) return;

            // The strings' own transpose rides on the incoming note (the arp's transpose is its
            // own knob): the pluck, the allocator's note and the cutoff's note tracking all see
            // the shifted pitch, clamped to the MIDI range.
            note = math.clamp(note + p.transpose, 0, 127);

            m_Voices.SetEnvelope(LeaseEnvelope()); // the lease follows the live decay's base
            m_Voices.NoteOn(note, math.saturate(velocity), durationSamples);
            // The allocator reports the slot it wrote (a free slot filled, or a voice stolen —
            // possibly the voice that already played this note, which is a repluck: the string
            // re-excites). Every hit lands; a dropped hit would let a repeating note stream decay
            // to silence whenever every lease is held and the walk keeps aiming at the one voice
            // that already holds the note.
            m_Note = note; // the shared filter's cutoff follows the latest pluck
            m_NoteHz = ChordLfo.NoteHz(note); // captured once: the per-sample cutoff track reads the field
            Pluck(m_Voices.LastSlot, note, velocity);
        }

        // One stereo sample: every sounding pair takes its KS step (a to the left, b to the
        // right), the sums go through the voice's filter pair. With no string sounding, a sample
        // costs only the bypass fade — the allocator tick, the LFO evaluations, the string scan
        // and the filter pair are all skipped.
        public void Next(out float left, out float right)
        {
            var target = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(target))
            {
                left = 0f;
                right = 0f;
                return;
            }
            if (*m_ActiveCount == 0)
            {
                // Nothing sounding: keep the bypass fade current (so a re-enabled voice does not
                // swell in) and skip the rest.
                m_Fade.Next(target);
                left = 0f;
                right = 0f;
                return;
            }
            var fade = m_Fade.Next(target);

            m_Voices.Advance(); // gates, stealing, freeing finished voices

            // The swept decay, brightness and cutoff: each Sweep's base swung by its LFO's value,
            // in octaves, as the fields' [Modulated] declare. One generated step advances every
            // route's phase, evaluates its waveform and writes the telemetry; the decay and
            // brightness apply to the strings live, so a sweep is audible while they ring.
            var live = StepLfos(p, ref telemetry, ref m_Rng, LfoTime.PerSample(sampleRate));
            var decay = live.decaySeconds;
            var invDecay = 1f / decay; // hoisted out of the slot loop; decay is clamped >= MinDecay
            var bright = math.min(live.brightness, sampleRate * 0.45f); // the Nyquist clamp rides on the attribute's
            var damp = math.exp(-2f * math.PI * bright / sampleRate);

            var mixL = 0f;
            var mixR = 0f;
            for (var slot = 0; slot < VoiceAllocator.MaxVoices; slot++)
            {
                ref var s = ref m_Strings[slot];
                if (s.active == 0) continue;

                var baseA = slot * (2 * m_MaxLength);
                var yA = StepSub(ref s.a, m_Buf + baseA, math.exp(s.a.gBase * invDecay), damp);
                var deadA = math.abs(yA) < 1e-6f && math.abs(s.a.lp) < 1e-6f;

                var deadB = true;
                if (s.bLive != 0)
                {
                    var baseB = baseA + m_MaxLength;
                    var yB = StepSub(ref s.b, m_Buf + baseB, math.exp(s.b.gBase * invDecay), damp);
                    deadB = math.abs(yB) < 1e-6f && math.abs(s.b.lp) < 1e-6f;
                    mixL += yA * s.velocity;
                    mixR += yB * s.velocity;
                }
                else
                {
                    mixL += yA * s.velocity;
                    mixR += yA * s.velocity; // a single centred string feeds both sides
                }

                // The pair died: stop looping it until its slot is plucked again.
                if (deadA && deadB) { s.active = 0; (*m_ActiveCount)--; }
            }

            // The live cutoff: the set cutoff plus the tracked note's contribution (nothing
            // while it doesn't track), swung in octaves by the generated LFO, like the
            // granular voice's. The note-tracked base is this route's own, so the raw LFO is
            // applied here and the telemetry slot overwritten with the tracked value.
            var cutoffBase = p.cutoff.value + (p.cutoffFromNote ? m_NoteHz : 0f);
            var cutoff = ApplyCutoff(cutoffBase, p, live.cutoffLfo);
            m_FilterL.p.mode = p.mode;
            m_FilterL.p.cutoffHz = cutoff;
            m_FilterL.p.resonanceQ = p.resonanceQ;
            m_FilterR.p.mode = p.mode;
            m_FilterR.p.cutoffHz = cutoff;
            m_FilterR.p.resonanceQ = p.resonanceQ;

            var v = fade * p.amplitude;
            left = m_FilterL.Process(mixL * v);
            m_FilterR.CopyCoefficientsFrom(m_FilterL); // the pair shares cutoff and Q: one tan(), not two
            right = m_FilterR.Process(mixR * v);
            telemetry.cutoff = cutoff; // the note-tracked value, over the generated declared-value write
        }

        // One KS step of a string: read the ring, through the loop allpass (the fractional
        // tuning + stiffness), through the loop low-pass (the damping), write back scaled by
        // the loop gain (the decay). Returns the sample as it was read (the string's output).
        static float StepSub(ref SubString s, float* buf, float gain, float damp)
        {
            var y = buf[s.pos];
            var ap = s.apc * y + s.apx - s.apc * s.apy;
            s.apx = y;
            s.apy = ap;
            s.lp += (1f - damp) * (ap - s.lp);
            buf[s.pos] = s.lp * gain;
            s.pos++;
            if (s.pos >= s.length) s.pos = 0;
            return y;
        }

        // Fills one string of the pair with its exciter's burst at the pluck's level, retunes
        // the loop to 'freq' (the allpass takes the fractional period, the stiffness sharpens
        // the upper partials), and sets its per-pass gain base from the note's frequency.
        void PluckSub(ref SubString s, float* buf, float freq, float level)
        {
            var period = sampleRate / math.max(MinFrequency, freq);
            var (length, c) = LoopFor(period, p.inharmonicity);

            s.length = length;
            s.pos = 0;
            s.apc = c;
            s.apx = 0f;
            s.apy = 0f;
            s.lp = 0f;
            // -ln(1000)/freq per pass, and the string makes freq passes per second: the loop
            // fades -60 dB over exactly 'decay' seconds at any pitch. (Dividing by the loop
            // length in samples instead would scale the fade with freq² — high notes dying
            // orders of magnitude faster than low ones.)
            s.gBase = -6.9078f * period / sampleRate; // ln(1000) = 6.9078: -60 dB over the decay

            // The exciter's burst. Every fill covers the whole loop (the buffer is recycled
            // between plucks) and is softened once by the brightness one-pole; the pick-position
            // comb below then shapes every mode's spectrum the same way.
            var a = DampCoefficient(p.brightness.value);
            switch (p.excitation)
            {
                case ExciteMode.Mallet:
                {
                    // A full sine cycle across the loop: smooth, zero-mean, no grit.
                    // Filled by an incremental rotation (4 muls + 2 adds a sample) stepping the angle
                    // by 2pi/length, instead of a sin() per sample.
                    var dTheta = 2f * math.PI / length;
                    var cosD = math.cos(dTheta);
                    var sinD = math.sin(dTheta);
                    var sinT = math.sin(0.5f * dTheta); // the first sample's angle is half a step in
                    var cosT = math.cos(0.5f * dTheta);
                    for (var i = 0; i < length; i++)
                    {
                        buf[i] = level * sinT;
                        var nextSin = sinT * cosD + cosT * sinD;
                        cosT = cosT * cosD - sinT * sinD;
                        sinT = nextSin;
                    }
                    Soften(buf, length, a, 1);
                    break;
                }
                case ExciteMode.Pick:
                {
                    // A one-sample impulse: the flattest spectrum of the set, the brightest — a
                    // harpsichord's quill. The softening pass turns it into an exponential fall
                    // whose width follows the brightness.
                    buf[0] = level;
                    for (var i = 1; i < length; i++) buf[i] = 0f;
                    Soften(buf, length, a, 1);
                    break;
                }
                case ExciteMode.Hammer:
                {
                    // Noise under a fast exponential envelope that falls -60 dB across the loop's
                    // first third, silence after: a piano hammer's thwack — the energy is
                    // front-loaded, so the attack reads as a strike rather than a pluck.
                    var fall = math.exp(-20.723f / length); // ln(1000)·3: -60 dB over the third
                    var env = 1f;
                    var third = math.max(1, length / 3);
                    for (var i = 0; i < third; i++)
                    {
                        buf[i] = NextNoise() * level * env;
                        env *= fall;
                    }
                    for (var i = third; i < length; i++) buf[i] = 0f;
                    Soften(buf, length, a, 1);
                    break;
                }
                case ExciteMode.Pulse:
                {
                    // A rectangular burst whose width is the pick position: at 0.5 the loop holds a
                    // full square wave — odd harmonics only, reed-like; narrower is brighter, with
                    // nulls every 1/width-th harmonic. The tail is the pulse's negative mean, so
                    // the burst stays zero-mean like the others.
                    var w = math.max(1, (int)(math.clamp(p.pluckPosition, 0f, 0.5f) * length));
                    var lo = -level * w / (length - w);
                    for (var i = 0; i < w; i++) buf[i] = level;
                    for (var i = w; i < length; i++) buf[i] = lo;
                    Soften(buf, length, a, 1);
                    break;
                }
                case ExciteMode.Ramp:
                {
                    // A sawtooth across the loop: every harmonic at 1/n, the stringy, bow-like
                    // onset of a real ramp. The series runs -level to +level, so it is zero-mean
                    // by construction; the jump at the wrap is the sawtooth's own edge.
                    var span = 2f * level / (length - 1);
                    var v = -level;
                    for (var i = 0; i < length; i++)
                    {
                        buf[i] = v;
                        v += span;
                    }
                    Soften(buf, length, a, 1);
                    break;
                }
                case ExciteMode.Sine:
                {
                    // A sine across the loop with its amplitude falling e^-4 over the period: nearly
                    // fundamental only, a breathy, plucked-taper tone — the mallet's steady sine,
                    // windowed. The window breaks the zero mean, so it is taken back out.
                    var dTheta = 2f * math.PI / length;
                    var cosD = math.cos(dTheta);
                    var sinD = math.sin(dTheta);
                    var sinT = 0f;
                    var cosT = 1f;
                    var fall = math.exp(-4f / length);
                    var env = 1f;
                    var sum = 0f;
                    for (var i = 0; i < length; i++)
                    {
                        buf[i] = level * env * sinT;
                        sum += buf[i];
                        var nextSin = sinT * cosD + cosT * sinD;
                        cosT = cosT * cosD - sinT * sinD;
                        sinT = nextSin;
                        env *= fall;
                    }
                    var mean = sum / length;
                    for (var i = 0; i < length; i++) buf[i] -= mean;
                    Soften(buf, length, a, 1);
                    break;
                }
                case ExciteMode.Bell:
                {
                    // A tuned stack: five partials at whole-number ratios of the loop, random phase
                    // each, amplitudes halving per partial — a glassy, chime-like attack that
                    // shimmers pluck to pluck. Whole ratios keep every partial's wrap seamless.
                    // Filled by incremental rotations, one per partial.
                    var dTheta = 2f * math.PI / length;
                    for (var i = 0; i < length; i++) buf[i] = 0f;
                    var amp = level;
                    for (var k = 1; k <= 5; k++)
                    {
                        var step = k * dTheta;
                        var cosD = math.cos(step);
                        var sinD = math.sin(step);
                        var phase = (NextNoise() + 1f) * math.PI;
                        var sinT = math.sin(phase);
                        var cosT = math.cos(phase);
                        for (var i = 0; i < length; i++)
                        {
                            buf[i] += amp * sinT;
                            var nextSin = sinT * cosD + cosT * sinD;
                            cosT = cosT * cosD - sinT * sinD;
                            sinT = nextSin;
                        }
                        amp *= 0.5f;
                    }
                    Soften(buf, length, a, 1);
                    break;
                }
                default: // Noise, Thumb
                {
                    for (var i = 0; i < length; i++) buf[i] = NextNoise() * level;
                    // Noise softens once by the loop's own low-pass; a thumb's flesh damps the
                    // string much harder, so its burst is pre-filtered two extra passes, dark.
                    Soften(buf, length, a, 1);
                    if (p.excitation == ExciteMode.Thumb)
                        Soften(buf, length, DampCoefficient(math.max(60f, p.brightness.value * 0.12f)), 2);
                    break;
                }
            }

            // Level-match the exciters: scale the burst to a common RMS so the selector changes
            // timbre, not loudness. Without this the impulse's (1 - a) peak, the hammer's
            // front-loaded envelope and the thumb's triple low-pass sit 25-45 dB under the others.
            var target = 0.25f * level;
            if (target > 0f)
            {
                var energy = 0f;
                for (var i = 0; i < length; i++) energy += buf[i] * buf[i];
                var rms = math.sqrt(energy / length);
                if (rms > 1e-9f)
                {
                    var gain = target / rms;
                    for (var i = 0; i < length; i++) buf[i] *= gain;
                }
            }

            // Combed by the pick position: the harmonic the pick would cancel.
            var pick = (int)(math.clamp(p.pluckPosition, 0f, 0.5f) * length);
            for (var i = pick; i < length; i++)
                buf[i] -= buf[i - pick] * 0.5f;
        }

        // The loop's integer length and allpass coefficient for a period (samples) at a
        // stiffness. The allpass: at stiffness 0 it makes up exactly the period's fraction (the
        // fundamental tuned dead on); stiffness pushes the coefficient toward -1, whose group
        // delay falls with frequency — the upper partials sit sharp, like a stiff string's.
        // The loop's integer length is re-centred so the fundamental keeps its pitch while the
        // top end stretches.
        internal static (int length, float apc) LoopFor(float period, float stiffness)
        {
            var frac = period - math.floor(period);
            var c0 = (1f - frac) / (1f + frac);
            var c = math.lerp(c0, -0.9f, math.saturate(stiffness) * 0.8f);
            var tauDc = (1f - c) / (1f + c);
            tauDc = math.min(tauDc, math.max(0f, period - 3f)); // keep at least a 3-sample loop
            c = (1f - tauDc) / (1f + tauDc);
            var length = math.clamp((int)math.round(period - tauDc), 2, 1 << 20);
            return (length, c);
        }

        // Passes 'count' one-pole low-passes over the burst: y += (1 - a)(x - y).
        static void Soften(float* buf, int length, float a, int count)
        {
            for (var pass = 0; pass < count; pass++)
            {
                float lp = 0f;
                for (var i = 0; i < length; i++)
                {
                    lp += (1f - a) * (buf[i] - lp);
                    buf[i] = lp;
                }
            }
        }

        void Pluck(int slot, int note, float velocity)
        {
            var freq = 440f * math.pow(2f, (note - 69) / 12f);
            var level = math.saturate(velocity);

            // Per-pluck jitter: every pluck is randomly retuned by up to ±Jitter cents (a fresh
            // draw each time), so repeated notes never land on the exact same pitch — the pair
            // keeps its unison detune on top of the wander.
            var tune = p.jitter > 0.001f ? math.exp2(NextNoise() * p.jitter / 2400f) : 1f;

            ref var s = ref m_Strings[slot];
            var baseA = slot * (2 * m_MaxLength);
            PluckSub(ref s.a, m_Buf + baseA, freq * tune * math.exp2(-p.unisonDetune / 2400f), level);
            if (p.unisonDetune > 0.01f)
            {
                PluckSub(ref s.b, m_Buf + baseA + m_MaxLength, freq * tune * math.exp2(p.unisonDetune / 2400f), level);
                s.bLive = 1;
            }
            else
            {
                s.bLive = 0;
            }
            s.velocity = level;
            if (s.active == 0) (*m_ActiveCount)++; // the idle fast path's gate: count sounding pairs
            s.active = 1;

            if (p.sympathy > 0.001f) Sympathise(slot, freq, level);
        }

        // Sympathetic resonance: a pluck also excites the other sounding strings, like the bridge
        // feeding a real instrument's body. Each active string gets a noise burst added to its
        // ring, scaled by how close its own pitch sits to the plucked note's (a gaussian in cents,
        // ~600 cents wide) — so nearby strings answer loudest and distant ones barely stir. The
        // injected energy decays at the excited string's own rate, ringing it at its own pitch.
        void Sympathise(int pluckedSlot, float freq, float level)
        {
            freq = math.max(MinFrequency, freq);
            const float spreadCents = 600f;
            var invSpread = 1f / spreadCents;
            for (var slot = 0; slot < VoiceAllocator.MaxVoices; slot++)
            {
                if (slot == pluckedSlot) continue;
                ref var s = ref m_Strings[slot];
                if (s.active == 0) continue;
                var len = s.a.length;
                if (len <= 0) continue;

                // The excited string's pitch, read back from its loop length. Cents from a
                // frequency ratio are 1200*log2 — math.log is the natural log, so it needs the
                // 1200/ln(2) = 1731 multiplier (or log2 with 1200, which is what this is).
                var cents = math.abs(1200f * math.log2((sampleRate / len) / freq));
                var x = cents * invSpread;
                var amount = p.sympathy * level * 0.25f * math.exp(-0.5f * x * x);
                if (amount <= 1e-6f) continue;

                var buf = m_Buf + slot * (2 * m_MaxLength);
                for (var i = 0; i < len; i++) buf[i] += NextNoise() * amount;
                if (s.bLive != 0)
                {
                    // The unison pair's detuned string answers too — it sits only a few cents
                    // off 'a', so the same weight applies (the pair is one voice to the ear).
                    var bufB = buf + m_MaxLength;
                    var lenB = s.b.length;
                    for (var i = 0; i < lenB; i++) bufB[i] += NextNoise() * amount;
                }
            }
        }

        // The loop low-pass's one-pole coefficient for a cutoff: y += (1 - a)(x - y),
        // where a = exp(-2π·fc/sr).
        float DampCoefficient(float cutoff)
        {
            cutoff = math.clamp(cutoff, 20f, sampleRate * 0.45f);
            return math.exp(-2f * math.PI * cutoff / sampleRate);
        }

        // The engine's xorshift white noise in [-1, 1): one generator shared by every exciter
        // fill and the LFO's smoothing (the generated StepLfos walks it too), so all randomness
        // draws from the same stream.
        float NextNoise() => LfoMath.NextUniform(ref m_Rng) * 2f - 1f;
    }
}
