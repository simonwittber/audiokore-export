using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Generation;
using Dffrnt.AudioKore.Notes;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Space
{
    // Engine F: the pad drone. A pool of chord voices, each a pair of PADSynth wavetables — one
    // per tone — baked from the chord it plays, read at the same position and equal-power
    // crossfaded (the swept crossfade), summed, filtered and panned.
    //
    // The chord comes from the engine's own chord or its chord LFO (the same eight-slot stepper
    // the granular engines run). A chord change bakes the new chord into its own table pair and
    // starts a new voice (the envelope's attack) while the old chord's voices release — the
    // chords move smoothly between each other, and a rebake can never clobber a table a voice is
    // still reading. The bake itself is one synchronous pass (PadSynthBake) on the audio thread
    // into arena memory reserved at Allocate: a chord or tone change stalls the instrument for
    // its duration, accepted by design.
    //
    // A baked table loops at its native rate: one sample of advance per output sample rings
    // every baked partial at exactly the frequency it was baked at (the chord's real note
    // frequencies), so the transpose knob is a plain playback-rate ratio and nothing else.
    [GenerateLfos]
    public unsafe partial struct PadEngine : IDspNode, IStatefulNode
    {
        // The loop length's bounds: the bake needs a power of two at least PadGenerator's
        // minimum, and the arena slices are sized for the maximum.
        public const int MaxTableSize = PadSynthBake.MaxTableSize;
        public const int MinTableSize = PadSynthBake.MinTableSize;
        public const int MaxTranspose = 24;

        // The chord-voice pool: how many chord instances can overlap (one attacking plus the
        // ones still releasing). A change when all are busy steals the round-robin slot's voice.
        public const int Voices = 4;

        const uint k_ChordLfoSeed = 0x6A09E667u;

        // Published for the editor: the live (LFO-swept) values, paired with the same-named
        // params fields by the generated TryLive resolver, plus the bake bookkeeping.
        public struct Telemetry
        {
            public float crossfade;
            public float cutoff;
            public float pan;
            public int bakeCount;    // how many bakes have run (a chord, tone or size change retriggers)
            public int tableLength;  // the baked loops' length in samples
            public int activeVoices; // chord instances sounding now (one attacking, the rest releasing)
        }

        // One chord instance: its own envelope and read phase. Voice v always plays slot v (its
        // table pair lives at a fixed place in the arena), so a change retires exactly the voice
        // whose tables it overwrites.
        struct PadVoice
        {
            public Adsr env;
            public double phase;
            public byte active;
        }

        public Telemetry telemetry;
        public Params p;

        // The chord the tables bake (the chord LFO's pick, or p.chord) — what the instrument's
        // arp reads when the engine mix's dominant corner lands on this engine.
        public Chord CurrentChord => m_Chord;

        float sampleRate;
        AudioMemory m_Memory;

        // The voice pool's table pairs and states, plus the bake's scratch — all arena slices
        // reserved once at Allocate: the bake runs on the audio thread, where nothing may be
        // allocated. The scratch is sized for the maximum table length whatever the params use.
        AudioMemoryPointer<float> slotTables;   // Voices x 2 x MaxTableSize: voice v's tone A, then tone B
        AudioMemoryPointer<PadVoice> voiceStates;
        AudioMemoryPointer<float> bakeAmplitudes;
        AudioMemoryPointer<float> bakeHarmonics;
        AudioMemoryPointer<float> bakeSpectrum;
        AudioMemoryPointer<float> bakeReal;
        AudioMemoryPointer<float> bakeImaginary;
        AudioMemoryPointer<float> bakeTwiddles;
        float* m_Tables;
        PadVoice* m_Voices;
        float* m_Amplitudes;
        float* m_Harmonics;
        float* m_Spectrum;
        float* m_Real;
        float* m_Imaginary;
        float* m_Twiddles;

        int tableLength;  // the loop length the tables were baked for
        int m_BakedHash;  // the (chord, tones, length, rate) the tables were baked for
        bool m_HasBake;   // nothing has been baked yet: silence until the first block's bake
        int m_Bakes;
        int m_NextSlot;   // round-robin: the slot the next chord change bakes into

        StateVariableFilter m_Filter;
        ChordLfo m_ChordLfo;   // picks the chord the next voice bakes
        Clock m_ChordClock;    // runs the chord LFO on its own subdivision, at the instrument's tempo
        Chord m_Chord;         // the chord the tables bake (the LFO's pick, or p.chord)
        BypassFade m_Fade;
        uint m_Rng;

        // IStatefulNode: the engine's slices come from the root's shared arena. The constructor
        // is kept for standalone use (the tests build an engine over their own arena).
        public void Allocate(int sampleRate, int blockFrames, ref AudioMemory memory)
        {
            this = new PadEngine(sampleRate, ref memory, p);
        }

        // The arena is owned by the root and freed there; the engine's slices die with it.
        public void Release() { }

        // Frees the engine's arena. Idempotent, so it is safe to call alongside the owner's own
        // release (the two copies share the same underlying buffer, which disposes only once).
        public void Dispose()
        {
            if (m_Memory.IsCreated) m_Memory.Dispose();
        }

        public PadEngine(float sampleRate, ref AudioMemory memory, Params p)
        {
            this = default;

            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            m_Rng = 0x9E3779B9u;
            m_Filter = new StateVariableFilter(this.sampleRate,
                new StateVariableFilter.Params { mode = p.mode, cutoffHz = p.cutoff.value, resonanceQ = p.resonanceQ });
            m_ChordLfo = new ChordLfo(p.chordLfo, k_ChordLfoSeed);
            m_ChordClock = new Clock(this.sampleRate, GridClock(120f, p.chordLfo.subdivision));
            m_Chord = p.chord;
            m_Fade.Configure(this.sampleRate);
            if (p.bypass) m_Fade.Snap(0f); // an engine built bypassed starts silent, not fading out

            slotTables = memory.AllocateArray<float>(Voices * 2 * MaxTableSize);
            voiceStates = memory.AllocateArray<PadVoice>(Voices);
            bakeAmplitudes = memory.AllocateArray<float>(PadSynthBake.AmplitudesSize);
            bakeHarmonics = memory.AllocateArray<float>(MaxTableSize >> 1);
            bakeSpectrum = memory.AllocateArray<float>(MaxTableSize >> 1);
            bakeReal = memory.AllocateArray<float>(MaxTableSize);
            bakeImaginary = memory.AllocateArray<float>(MaxTableSize);
            bakeTwiddles = memory.AllocateArray<float>(MaxTableSize);

            m_Memory = memory;
        }

        // Capture the arena after all setup allocation is done (after Seal), so the stored
        // pointers are stable, and build the voices' envelopes. Call before Next.
        public void Bind(AudioMemory memory)
        {
            m_Memory = memory;
            m_Tables = (float*)memory.View(slotTables).GetUnsafePtr();
            m_Voices = (PadVoice*)memory.View(voiceStates).GetUnsafePtr();
            m_Amplitudes = (float*)memory.View(bakeAmplitudes).GetUnsafePtr();
            m_Harmonics = (float*)memory.View(bakeHarmonics).GetUnsafePtr();
            m_Spectrum = (float*)memory.View(bakeSpectrum).GetUnsafePtr();
            m_Real = (float*)memory.View(bakeReal).GetUnsafePtr();
            m_Imaginary = (float*)memory.View(bakeImaginary).GetUnsafePtr();
            m_Twiddles = (float*)memory.View(bakeTwiddles).GetUnsafePtr();

            for (var v = 0; v < Voices; v++) m_Voices[v].env = new Adsr(sampleRate, p.envelope);
        }

        // A clock on the instrument's tempo, on the chord LFO's own subdivision (as in the
        // granular engines).
        static Clock.Params GridClock(float bpm, Subdivision subdivision) => new Clock.Params
        {
            bpm = bpm,
            beatsPerBar = 4,
            subdivision = subdivision,
            playing = true,
        };

        // The loop length the params ask for: clamped into bounds, then snapped down to the
        // power of two at or below (the bake needs a power of two, and the snap keeps every
        // slider position meaningful rather than rounding some up).
        public int RequestedLength
        {
            get
            {
                var size = math.clamp(p.tableSize, MinTableSize, MaxTableSize);
                var pow2 = 1 << (31 - math.lzcnt((uint)size));
                return math.clamp(pow2, MinTableSize, MaxTableSize);
            }
        }

        // One block's setup, before the per-sample walk: the chord LFO's live settings (a
        // transpose drag acts on the next pick without resetting the slot, as in the granular
        // engines), the chord clock's tempo, the voices' live envelope params, and the rebake
        // check. The bake is synchronous — a changed chord, tone or table length stalls this
        // block, by design — so the check runs once per block, never per sample.
        public void OnNewBlock(float bpm)
        {
            m_ChordLfo.p = p.chordLfo;
            m_ChordClock.p = GridClock(bpm, p.chordLfo.subdivision);
            for (var v = 0; v < Voices; v++) m_Voices[v].env.p = p.envelope;

            var hash = BakeHash();
            if (!m_HasBake || hash != m_BakedHash) ChangeChord(hash);
        }

        // What the tables were baked from: the live chord (the chord LFO's pick from the last
        // block's walk, or p.chord), both tones, the loop length and the rate. A change in any
        // of them retriggers the bake.
        int BakeHash()
        {
            var hash = RequestedLength;
            hash = hash * 397 ^ math.asint(sampleRate);
            hash = hash * 397 ^ m_Chord.active;
            hash = hash * 397 ^ (int)m_Chord.notes;
            hash = hash * 397 ^ (int)(m_Chord.notes >> 32);
            hash = hash * 397 ^ (int)m_Chord.velocity;
            hash = hash * 397 ^ (int)(m_Chord.velocity >> 32);
            hash = hash * 397 ^ p.toneA.Hash();
            hash = hash * 397 ^ p.toneB.Hash();
            return hash;
        }

        // Move to the changed chord: bake it into the round-robin slot (stealing that slot's
        // voice if it still sounds — its tables are about to be overwritten), release every
        // other sounding voice, and attack one new voice on the fresh tables. The old chords
        // fade out over the envelope's release while the new one fades in over its attack.
        void ChangeChord(int hash)
        {
            var slot = m_NextSlot;
            m_NextSlot = (m_NextSlot + 1) % Voices;

            ref var voice = ref m_Voices[slot];
            voice.env.Reset();
            voice.active = 0;

            Bake(slot, hash);

            for (var v = 0; v < Voices; v++)
                if (v != slot && m_Voices[v].active != 0)
                    m_Voices[v].env.NoteOff();

            voice.active = 1;
            voice.phase = 0;
            voice.env.NoteOn();
        }

        // Bake both tones of the current chord into a slot's table pair.
        void Bake(int slot, int hash)
        {
            var length = RequestedLength;
            var tableA = m_Tables + slot * (2 * MaxTableSize);

            PadSynthBake.Generate(p.toneA, m_Chord, sampleRate, length,
                tableA, m_Amplitudes, m_Harmonics, m_Spectrum, m_Real, m_Imaginary, m_Twiddles);
            PadSynthBake.Generate(p.toneB, m_Chord, sampleRate, length,
                tableA + MaxTableSize, m_Amplitudes, m_Harmonics, m_Spectrum, m_Real, m_Imaginary, m_Twiddles);

            tableLength = length;
            m_BakedHash = hash;
            m_HasBake = true;
            m_Bakes++;
            telemetry.bakeCount = m_Bakes;
            telemetry.tableLength = length;
        }

        // One stereo sample: every voice reads its own table pair at its own phase (each pair
        // was baked from the same chord at the same length), equal-power mixed on the live
        // crossfade and scaled by its envelope; the sum goes through the filter, out to the
        // constant-power pan.
        public void Next(out float left, out float right)
        {
            var target = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(target))
            {
                left = 0f;
                right = 0f;
                return;
            }
            var fade = m_Fade.Next(target);

            // The chord LFO runs on its own clock at the instrument's tempo: it hands over the
            // chord the next voice bakes, falling back to p.chord when resting or all empty. A
            // change bakes at the next block start (OnNewBlock's check), at most one block
            // late — inaudible.
            m_Chord = m_ChordLfo.Next(p.chord, m_ChordClock.Advance(1).StepAt(0));

            // The swept crossfade, cutoff and pan: each Sweep's base swung by its LFO's value,
            // as the fields' [Modulated] declare. One generated step advances every route's
            // phase, evaluates its waveform and writes the telemetry.
            var live = StepLfos(p, ref telemetry, ref m_Rng, LfoTime.PerSample(sampleRate));

            var mono = 0f;
            var sounding = 0;

            if (m_HasBake && tableLength > 0)
            {
                var t = math.clamp(live.crossfade, 0f, 1f);
                var gainA = math.sqrt(1f - t);
                var gainB = math.sqrt(t);
                var increment = math.pow(2f, p.transpose / 12f);

                for (var v = 0; v < Voices; v++)
                {
                    ref var voice = ref m_Voices[v];
                    if (voice.active == 0) continue;

                    var gain = voice.env.Next();
                    if (voice.env.Stage == AdsrStage.Idle)
                    {
                        voice.active = 0;
                        continue;
                    }
                    sounding++;

                    var tableA = m_Tables + v * (2 * MaxTableSize);
                    mono += (ReadTable(tableA, tableLength, voice.phase) * gainA
                          + ReadTable(tableA + MaxTableSize, tableLength, voice.phase) * gainB) * gain;

                    voice.phase += increment;
                    while (voice.phase >= tableLength) voice.phase -= tableLength;
                }
            }
            telemetry.activeVoices = sounding;

            m_Filter.p.mode = p.mode;
            m_Filter.p.cutoffHz = live.cutoff;
            m_Filter.p.resonanceQ = p.resonanceQ;
            mono = m_Filter.Process(mono * fade * p.amplitude);

            // The constant-power pan split (the same maths the granular voice applies).
            var theta = (live.pan * 0.5f + 0.5f) * (0.5f * math.PI);
            left = mono * math.cos(theta);
            right = mono * math.sin(theta);
        }

        // One linear-interpolated read of a looping table at a fractional position.
        static float ReadTable(float* table, int length, double position)
        {
            var i0 = (int)position;
            var frac = (float)(position - i0);
            var i1 = i0 + 1 >= length ? 0 : i0 + 1;
            return table[i0] + (table[i1] - table[i0]) * frac;
        }
    }
}
