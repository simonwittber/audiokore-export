using Dffrnt.AudioKore;
using Dffrnt.AudioKore.Notes;
using Dffrnt.AudioKore.Sources;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // The poly source family: a polyphonic note-allocating source driven by a chord. The node
    // holds a VoiceAllocator (one voice per sounding note, each riding its own Adsr), watches
    // its chord param, starts a voice for every note the chord gains, releases the voice of
    // every note it loses, and runs each voice through its own state-variable filter keyed to
    // that voice's note — so a voice's cutoff is decided at its birth (the swept base plus its
    // frequency, swung by the LFO and a per-note filter envelope) and never steps mid-sound.
    // The filtered voices sum mono into a stereo sample (both channels carry the same signal),
    // with a sine sub-octave — one octave below the note — mixed in at its own level.
    //
    // The waveform is a plug: any unmanaged struct implementing IOscillator<TParams> with its
    // own params struct. The plug contract is generic — but a *node* cannot be, because the
    // params tree must stay Unity-serializable (a generic field is not), so the shared engine
    // lives in PolySourceCore<TOsc, TParams> and each plug gets a thin concrete node (like
    // WavePolySource below) whose hand-written Params embeds the plug's own params struct.
    // A concrete node is ~60 lines: its Params, a Default, and delegation to the core.

    // The sub oscillator's waveform: a sine is pure weight — the fundamental alone, felt
    // more than heard on small speakers. A square carries odd harmonics at 1.5, 2.5 … times
    // the note (between the main wave's own harmonics), so the sub reads as a distinct low
    // voice anywhere.
    public enum SubWave : byte
    {
        Sine,
        Square
    }

    // The plug contract: a waveform struct the poly source's voices play. One instance per
    // voice slot (allocated in the arena), so a plug may carry per-voice state; stateless
    // plugs simply ignore Start. TParams is the plug's own params struct — an unmanaged,
    // [Serializable] struct embedded in the concrete node's Params, so it serializes and
    // renders on the node's card like any other field.
    public interface IOscillator<TParams> where TParams : unmanaged
    {
        // A voice started on 'freqHz' (freshly allocated or stolen into): (re)initialize the
        // instance's per-voice state. 'source' is the host's clip, for plugs that read one.
        void Start(float sampleRate, float freqHz, in TParams p, in SampleSource source);

        // One sample at the allocator's normalized phase [0, 1) for the note at 'freqHz'.
        // 'sampleRate' is the stream's rate (a band-limited plug derives its transition width
        // from it); 'source' is the host's clip, current as of this block (a table swap takes
        // hold without a re-trigger).
        float Sample(double phase, float freqHz, float sampleRate, in TParams p, in SampleSource source);
    }

    // The shared poly engine behind every concrete poly source node. One instance per arena:
    // the voices and the plug instances live in the root's arena (bound after Seal), while
    // the block-rate knobs (params copies, the held chord) live in the struct — so a node
    // struct must not be copied between its BeginBlock and its Next calls.
    public unsafe struct PolySourceCore<TOsc, TP>
        where TOsc : unmanaged, IOscillator<TP>
        where TP : unmanaged
    {
        VoiceAllocator m_Voices;          // slots, note-off matching, stealing, per-voice Adsr + phase
        AudioMemoryPointer<TOsc> m_OscMem;
        TOsc* m_Osc;                      // one plug instance per voice slot
        AudioMemoryPointer<StateVariableFilter> m_FilterMem;
        StateVariableFilter* m_Filters;   // one filter per voice slot, keyed to its own note
        AudioMemoryPointer<Adsr> m_FilterEnvMem;
        Adsr* m_FilterEnvs;               // one filter envelope per voice slot
        AudioMemoryPointer<double> m_SubPhaseMem;
        double* m_SubPhases;              // one sub-sine phase per voice slot (free-running at f/2)
        StateVariableFilter.Params m_FilterShape; // the filters' type and resonance (cutoffs are per voice)
        BypassFade m_Fade;
        float sampleRate;
        SampleSource m_Source;            // the host's clip, current as of this block
        TP m_OscParams;                   // this block's plug params (a copy, passed to Sample by in)
        Chord m_Held;                     // the notes held by the chord param (the diff's own bookkeeping)
        bool m_Bypass;
        bool m_CutoffFromNote;
        float m_Amplitude;
        float m_SubGain;                  // the sub sine's gain: the level slider ×2 — at full it drives twice the wave's amplitude, so the low end dominates
        Waveform m_SubShape;              // the sub's waveform: the sine is pure weight, the square cuts through
        Adsr.Params m_FilterEnv;          // the filter envelope's shape, captured per block
        float m_FilterEnvOctaves;         // how far the envelope swings the cutoff, in octaves
        float m_SlewBase;                 // the cutoff base's slew state (0 = unprimed: first value snaps)
        float m_LiveCutoff;               // telemetry: the brightest sounding voice's applied cutoff

        // The cutoff base's slew corner: a slider move glides instead of stepping every
        // sounding voice's coefficients. A voice's own note never steps anything — its
        // keytrack contribution is fixed at its birth, inside its own filter.
        public const float CutoffSlewHz = 30f;

        Sweep m_Cutoff;                   // this block's cutoff sweep: the base slews here, and
                                          // the depth scales the raw LFO the node steps

        public PolySourceCore(float sampleRate, ref AudioMemory memory)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            m_Voices = new VoiceAllocator(this.sampleRate, ref memory, Adsr.Params.Default);
            m_OscMem = memory.AllocateArray<TOsc>(VoiceAllocator.MaxVoices);
            m_FilterMem = memory.AllocateArray<StateVariableFilter>(VoiceAllocator.MaxVoices);
            m_FilterEnvMem = memory.AllocateArray<Adsr>(VoiceAllocator.MaxVoices);
            m_SubPhaseMem = memory.AllocateArray<double>(VoiceAllocator.MaxVoices);
            m_Fade.Configure(this.sampleRate);
        }

        // Capture the sealed arena (after Seal), so the stored pointers are stable. Call
        // before any BeginBlock/Next.
        public void Bind(AudioMemory memory)
        {
            m_Osc = (TOsc*)memory.View(m_OscMem).GetUnsafePtr();
            m_Filters = (StateVariableFilter*)memory.View(m_FilterMem).GetUnsafePtr();
            m_FilterEnvs = (Adsr*)memory.View(m_FilterEnvMem).GetUnsafePtr();
            m_SubPhases = (double*)memory.View(m_SubPhaseMem).GetUnsafePtr();
            m_Voices.Bind(memory);
            for (var i = 0; i < VoiceAllocator.MaxVoices; i++)
            {
                m_Filters[i] = new StateVariableFilter(sampleRate, default);
                m_FilterEnvs[i] = new Adsr(sampleRate, default);
                m_SubPhases[i] = 0.0;
            }
        }

        // Per block: take the block's params and source, run the chord diff (a note the chord
        // gains starts a voice, a note it loses releases its voice), and refresh the envelope
        // shape applied to newly started voices (already-sounding voices keep their captured
        // shape). The filters' shape rides in as type and resonance; the cutoff is a swept
        // value, evaluated per sample per voice in Next, alongside the filter envelope and the
        // sub level. Call once per block, before the block's Next calls.
        public void BeginBlock(bool bypass, in Chord chord, in TP osc, in Adsr.Params env,
            FilterMode mode, in Sweep cutoff, float resonanceQ, bool cutoffFromNote, float amplitude,
            in Adsr.Params filterEnv, float filterEnvOctaves, float subLevel, SubWave subWave, in SampleSource source)
        {
            m_Bypass = bypass;
            m_OscParams = osc;
            m_FilterShape = new StateVariableFilter.Params { bypass = false, mode = mode, resonanceQ = resonanceQ };
            m_Cutoff = cutoff;
            m_CutoffFromNote = cutoffFromNote;
            m_Amplitude = amplitude;
            m_FilterEnv = filterEnv;
            m_FilterEnvOctaves = filterEnvOctaves;
            m_SubGain = subLevel * 2f;
            m_SubShape = subWave == SubWave.Square ? Waveform.Square : Waveform.Sine;
            m_Source = source;
            m_Voices.SetEnvelope(env);

            if (bypass)
            {
                // Bypassed: nothing new starts, everything rings out through its release while
                // silent, and the held bookkeeping clears — so un-bypassing diffs against an
                // empty held chord and every note the chord holds starts fresh.
                if (!m_Held.IsEmpty)
                {
                    m_Voices.AllNotesOff();
                    m_Held = default;
                }
            }
            else
            {
                // The chord diff. A note only triggers from its first slot, so a duplicated
                // note in the chord plays one voice (and its removal releases exactly that
                // one). A note the chord keeps keeps sounding: editing a held note's velocity
                // does not re-attack it.
                for (var i = 0; i < Chord.Capacity; i++)
                {
                    if (!chord.TryGet(i, out var note, out var velocity)) continue;
                    if (m_Held.Contains(note) || chord.IndexOfNote(note) != i) continue;
                    StartVoice(note, velocity / 127f, 0, in osc, source);
                }
                for (var i = 0; i < Chord.Capacity; i++)
                {
                    if (!m_Held.TryGet(i, out var note, out _)) continue;
                    if (!chord.Contains(note)) m_Voices.NoteOff(note);
                }
                m_Held = chord;
            }
        }

        // Direct note triggers, for hosts that drive notes themselves (an arpeggiator) on top
        // of the chord. The host's notes are independent of the chord param: the chord diff
        // neither releases them (an empty chord must not cut the arp's notes at the next
        // block) nor double-triggers over them — a note both sources hold simply sounds
        // twice, as two voices.
        public void NoteOn(int note, float velocity, int durationSamples = 0)
        {
            if (m_Bypass) return;
            StartVoice(note, math.saturate(velocity), durationSamples, in m_OscParams, m_Source);
        }

        public void NoteOff(int note) => m_Voices.NoteOff(note);

        public void AllNotesOff() => m_Voices.AllNotesOff();

        // One voice's birth: its allocator slot, its plug state, and its own filter — state
        // zeroed, keyed from now on to this note alone, riding its own filter envelope. The
        // sub's phase starts at zero with it.
        void StartVoice(int note, float velocity, int durationSamples, in TP osc, in SampleSource source)
        {
            m_Voices.NoteOn(note, velocity, durationSamples);
            m_Osc[m_Voices.LastSlot].Start(sampleRate, ChordLfo.NoteHz(note), in osc, source);
            m_Filters[m_Voices.LastSlot].Reset();
            m_FilterEnvs[m_Voices.LastSlot] = new Adsr(sampleRate, m_FilterEnv);
            m_FilterEnvs[m_Voices.LastSlot].NoteOn();
            m_SubPhases[m_Voices.LastSlot] = 0.0;
        }

        // One stereo sample (both channels carry the same signal). With nothing sounding this
        // only ticks the bypass fade — the allocator tick, the voice loop and the filter are
        // all skipped. While bypassed the sounding voices still tick through their releases
        // (silently), so they are gone when the node is re-enabled. The cutoff LFO's raw
        // value (-1..1) comes from the node's generated step; its sweepGain swings every
        // voice's cutoff in octaves.
        public void Next(float cutoffLfo, out float left, out float right)
        {
            var target = m_Bypass ? 0f : 1f;
            if (m_Voices.ActiveCount() == 0)
            {
                m_Fade.Next(target);
                left = 0f;
                right = 0f;
                return;
            }

            var fade = m_Fade.Next(target);
            m_Voices.Advance(); // envelope stages, auto-offs, freeing finished voices

            var sweepGain = math.exp2(m_Cutoff.depth * cutoffLfo);

            // The base slews (a slider move must not step every sounding voice's coefficients).
            // A voice's own note never steps anything: its keytrack contribution is fixed at
            // its birth, inside its own filter, so note changes cannot click the way a shared
            // filter's stepped cutoff did.
            if (m_SlewBase == 0f)
                m_SlewBase = m_Cutoff.value; // first computation: no glide up from zero
            else
                m_SlewBase += (m_Cutoff.value - m_SlewBase) * (1f - math.exp(-2f * math.PI * CutoffSlewHz / sampleRate));

            // Each voice through its own filter, keyed to its own note: the slewn base plus
            // the voice's frequency while 🎵 is on, swung by the LFO and the voice's filter
            // envelope. The telemetry reports the brightest sounding voice's applied cutoff.
            var mix = 0f;
            var top = 0f;
            foreach (var v in m_Voices.Active())
            {
                // The filter envelope rides the voice's gate: it releases when the amp does
                // (the amp env's stage is the gate's truth, whatever set it — a duration's
                // auto note-off or the host's own NoteOff).
                ref var fe = ref m_FilterEnvs[v.slot];
                if (v.env.Stage == AdsrStage.Release && fe.Stage != AdsrStage.Release) fe.NoteOff();
                var envGain = math.exp2(m_FilterEnvOctaves * fe.Next());

                var cutoff = math.clamp((m_SlewBase + (m_CutoffFromNote ? v.freq : 0f)) * sweepGain * envGain,
                    StateVariableFilter.MinCutoffHz, StateVariableFilter.MaxCutoffHz);
                ref var f = ref m_Filters[v.slot];
                f.p = m_FilterShape;
                f.p.cutoffHz = cutoff;
                if (cutoff > top) top = cutoff;

                // The wave, plus the sub: a sine one octave below the note — the classic sub
                // oscillator, voiced where ordinary speakers can actually speak. The sub's
                // phase is its own free-running accumulator at f/2 — a half of the voice's
                // wrapped phase would be a repeated half-sine segment, not a tone. The
                // level slider scales ×2, so full drives the sub at twice the wave's
                // amplitude: the low end dominates instead of hiding under the bright wave
                // above it.
                m_SubPhases[v.slot] += v.freq * 0.5 / sampleRate;
                m_SubPhases[v.slot] -= math.floor(m_SubPhases[v.slot]);
                var y = m_Osc[v.slot].Sample(v.phase, v.freq, sampleRate, in m_OscParams, m_Source)
                    + m_SubGain * Waveshape.SampleBandLimited(m_SubShape, m_SubPhases[v.slot],
                        v.freq * 0.5f / sampleRate);
                mix += f.Process(y * v.amp);
            }
            if (top > 0f) m_LiveCutoff = top; // hold the last value while nothing sounds (the marker rests)

            var o = mix * fade * m_Amplitude;
            left = o;
            right = o;
        }

        // Readouts for the concrete node's telemetry: the voices sounding now (live, including
        // ones mid-release) and the brightest sounding voice's applied cutoff (the keytracked,
        // swept, enveloped one — what you hear at the top).
        public int VoiceCount => m_Voices.ActiveCount();
        public float LiveCutoff => m_LiveCutoff;
    }

    // The classic-waveform plug: every voice is a seven-voice unison fan — the wave each
    // unison copy plays is band-limited (a polyBLEP smooths the saw's wrap and the square's
    // and pulse's edges, so high notes do not alias), detuned symmetrically around the note
    // by the params' spread in cents, and the fan sums hot: the power-sum normalization
    // (detuned signals add as energy, not amplitude) times a fattening factor, because a
    // supersaw sitting at a single saw's loudness reads as thin. The supersaw is the fan's
    // classic saw setting. At zero spread the copies stack on the note and sum coherently —
    // louder still — so the fast path there skips the fan's phases and plays one shape
    // straight, scaled the same.
    public unsafe partial struct WaveOsc : IOscillator<WaveOsc.Params>
    {
        public const int Unison = 7;

        // The fan's fattening factor over the power sum: 1.0 would land the detuned fan at a
        // single saw's RMS (thin); 1.45 rides it about +3 dB hotter, which is the supersaw's
        // character. The fan's normalization is this over √voices.
        public const float FatFactor = 1.45f;

        // √voices: the power-sum normalization the fat factor rides on.
        const float UnisonPower = 2.6457525f;

        // The fan's per-sum normalization: FatFactor over the power sum.
        const float UnisonNorm = FatFactor / UnisonPower;

        [System.Serializable]
        public partial struct Params
        {
            [UnityEngine.Tooltip("The waveform every unison voice plays: sine, saw, square, triangle, pulse or supersaw (a saw).")]
            public Waveform wave;
            [Label("🥴"), LabelWidth(18)]
            [UnityEngine.Range(0f, 100f)]
            [UnityEngine.Tooltip("The unison spread, in cents: seven voices of the wave fan out symmetrically around the note's pitch, chorus-thick. Zero stacks them on the note — the copies sum coherently, √7 louder.")]
            public float detuneCents;
            [Label("◧"), LabelWidth(18)]
            [UnityEngine.Range(0.05f, 0.95f)]
            [UnityEngine.Tooltip("The pulse wave's duty cycle: the fraction of each period spent high.")]
            public float pulseWidth;
        }

        fixed double m_Phases[Unison];  // the unison copies' phases (this voice's own)
        fixed float m_Ratios[Unison];   // each copy's frequency ratio (2 ^ cents/1200)
        float m_CachedDetune;           // the spread the ratios were computed at (-1 = never)

        public void Start(float sampleRate, float freqHz, in Params p, in SampleSource source)
        {
            for (var i = 0; i < Unison; i++) m_Phases[i] = 0.0;
            m_CachedDetune = -1f; // the ratios recompute at the first sample (the spread may have changed)
        }

        public float Sample(double phase, float freqHz, float sampleRate, in Params p, in SampleSource source)
        {
            var dt = freqHz / math.max(1f, sampleRate);
            // The supersaw is the fan's classic name: a saw through the unison. Every shape
            // rides the same fan now, so the entry just picks the saw.
            var wave = p.wave == Waveform.Supersaw ? Waveform.Saw : p.wave;

            if (p.detuneCents == 0f)
                return UnisonPower * FatFactor * Waveshape.SampleBandLimited(wave, phase, dt, p.pulseWidth);

            if (m_CachedDetune != p.detuneCents)
            {
                for (var i = 0; i < Unison; i++)
                    m_Ratios[i] = math.exp2((i - Unison / 2) * (p.detuneCents / (Unison / 2)) / 1200f);
                m_CachedDetune = p.detuneCents;
            }
            var mix = 0f;
            for (var i = 0; i < Unison; i++)
            {
                m_Phases[i] += dt * m_Ratios[i];
                m_Phases[i] -= math.floor(m_Phases[i]);
                mix += Waveshape.SampleBandLimited(wave, m_Phases[i], dt * m_Ratios[i], p.pulseWidth);
            }
            return mix * UnisonNorm;
        }
    }

    // A table plug: every voice reads the host's clip as a single-cycle wavetable — one
    // table loop per note period, so the clip's pitch follows the note, shifted by the
    // plug's own transpose. The live source is read per sample, so a table swap takes hold
    // without a re-trigger.
    public partial struct ClipOsc : IOscillator<ClipOsc.Params>
    {
        [System.Serializable]
        public partial struct Params
        {
            [UnityEngine.Range(-48f, 48f)]
            [UnityEngine.Tooltip("How far the table's read speed shifts off the note's pitch, in semitones.")]
            public float pitchSemitones;
        }

        public void Start(float sampleRate, float freqHz, in Params p, in SampleSource source) { }

        public float Sample(double phase, float freqHz, float sampleRate, in Params p, in SampleSource source)
        {
            var length = source.Length;
            if (length <= 0) return 0f;
            return source.Read((float)phase * length * math.exp2(p.pitchSemitones / 12f));
        }
    }

    // The poly source over the classic waveform shapes. A chord's notes allocate voices, each
    // riding its own ADSR and its own filter keyed to the voice's note; with cutoff-from-note
    // on, each voice's own frequency is added to its filter's cutoff.
    [GenerateLfos]
    public partial struct WavePolySource : IDspNode, IStatefulNode
    {
        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [UnityEngine.Tooltip("Solo: the voices' raw output alone feeds the mix, and every other layer falls silent. An instrument host reads this flag; the node itself ignores it.")]
            public bool solo;
            [UnityEngine.Tooltip("Fade: the voices fade in or out over the host instrument's fade length instead of switching. An instrument host reads this flag; the node itself ignores it.")]
            public bool fade;
            [UnityEngine.Tooltip("The waveform every voice plays: sine, saw, square, triangle, pulse or supersaw.")]
            public Waveform wave;
            [Row]
            [Label("🥴"), LabelWidth(18)]
            [UnityEngine.Range(0f, 100f)]
            [UnityEngine.Tooltip("The supersaw's unison spread, in cents: seven saws fan out symmetrically around the note's pitch.")]
            public float detuneCents;
            [Label("◧"), LabelWidth(18)]
            [UnityEngine.Range(0.05f, 0.95f)]
            [UnityEngine.Tooltip("The pulse wave's duty cycle: the fraction of each period spent high.")]
            public float pulseWidth;
            [Row]
            [UnityEngine.Tooltip("The sub oscillator's waveform: a sine is pure weight, a square carries harmonics that cut through on small speakers.")]
            public SubWave subWave;
            [Label("⬇"), LabelWidth(18)]
            [UnityEngine.Range(0f, 1f)]
            [UnityEngine.Tooltip("A sine wave one octave below the note, mixed into every voice: 1.0 drives the sub at twice the wave's amplitude, so the low end dominates.")]
            public float subLevel;
            [Row]
            [UnityEngine.Tooltip("The chord the voices play: a note the chord gains starts a voice, a note it loses releases its voice.")]
            public Chord chord;
            [Row]
            [Label("🔊"), LabelWidth(18)]
            [UnityEngine.Range(0f, 1f)]
            [UnityEngine.Tooltip("The voices' level.")]
            public float amplitude;
            [UnityEngine.Tooltip("The ADSR every note's voice plays: attack, decay and release in seconds, sustain a level, shaped by the curve.")]
            public Adsr.Params env;
            [Row, HorizontalLine(padding: 5f)]
            [Label("🌫"), LabelWidth(18)]
            [UnityEngine.Tooltip("The type of every voice's own filter: low-pass, high-pass, band-pass or notch.")]
            public FilterMode mode;
            [Label("Q")]
            [UnityEngine.Range(StateVariableFilter.MinResonanceQ, StateVariableFilter.MaxResonanceQ)]
            [UnityEngine.Tooltip("The resonance of the voices' filters: about 0.7 is flat, higher rings at the cutoff.")]
            public float resonanceQ;
            [Label("🎵")]
            [UnityEngine.Tooltip("Each voice's own note adds its frequency to its filter's cutoff, so higher notes sound brighter.")]
            public bool cutoffFromNote;
            [Row]
            [Label("🎚"), LabelWidth(18)]
            [Modulated(ModKind.Octaves, StateVariableFilter.MinCutoffHz, StateVariableFilter.MaxCutoffHz, true, MaxCutoffLfoOctaves)]
            [UnityEngine.Tooltip("The voices' filter cutoff (Hz) base, swept by its LFO. Each voice's own note is added to it when 🎵 is on.")]
            [Telemetry]
            public Sweep cutoff;
            [Row]
            [Label("✉"), LabelWidth(18)]
            [UnityEngine.Range(-4f, 4f)]
            [UnityEngine.Tooltip("How far the filter envelope swings each voice's cutoff, in octaves: positive opens past the base at the envelope's peak, negative closes below it. Zero leaves the envelope out.")]
            public float filterEnvOctaves;
            [UnityEngine.Tooltip("The filter envelope every note's cutoff rides: attack, decay and release in seconds, sustain a level, shaped by the curve. It releases with the note's gate.")]
            public Adsr.Params filterEnv;
            [Row, HorizontalLine(padding: 5f)]
            [Label("⚖"), LabelWidth(18)]
            [Modulated(ModKind.Absolute, -1f, 1f, false, 1f)]
            [UnityEngine.Tooltip("The pan of the voices' output (-1 left .. +1 right, 0 centre), swept by its pan LFO.")]
            [Telemetry]
            public Sweep pan;

            // The cutoff LFO depth's ceiling, in octaves (the Space voices' own limit).
            public const float MaxCutoffLfoOctaves = 2f;

            public static Params Default => new Params
            {
                wave = Waveform.Saw,
                detuneCents = 30f,
                pulseWidth = 0.25f,
                subWave = SubWave.Sine,
                subLevel = 0f,
                amplitude = 0.8f,
                env = Adsr.Params.Default,
                cutoff = 12000f,
                resonanceQ = 0.707f,
                cutoffFromNote = false,
                filterEnvOctaves = 0f,
                filterEnv = Adsr.Params.Default,
                pan = new Sweep { depth = 0f, rate = 0.1f, type = SpaceLfoType.Sin }
            };
        }

        public Params p;

        PolySourceCore<WaveOsc, WaveOsc.Params> m_Core;
        float sampleRate;   // the LFO step's clock (captured at Allocate)
        uint rng;           // the cutoff LFO's walk stream (reseeded from zero)

        // Published for the editor: the voices sounding now (live, including ones mid-release),
        // the filter's live cutoff (keytracked and swept) and the live pan (swept) — the
        // [Telemetry] cutoff and pan pair the card's live markers and swing bands.
        public struct Telemetry
        {
            public int voices;
            public float cutoff;
            public float pan;
        }

        public Telemetry telemetry;

        // IStatefulNode: the voices and the plug instances come from the root's shared arena.
        public void Allocate(int sampleRate, int blockFrames, ref AudioMemory memory)
        {
            this.sampleRate = sampleRate;
            m_Core = new PolySourceCore<WaveOsc, WaveOsc.Params>(sampleRate, ref memory);
        }

        // The arena is owned by the root and freed there.
        public void Release() { }

        public void Bind(AudioMemory memory) => m_Core.Bind(memory);

        // Per block: hand the block's params and source to the core — the chord diff, the
        // envelope update and the filter's shape all happen there. The wave settings live
        // flat on the node's params (the card's top section) and ride to the plug as one
        // struct. Call once per block, before the block's first Next.
        public void OnBlockStart(in SampleSource source)
        {
            m_Core.BeginBlock(p.bypass, p.chord,
                new WaveOsc.Params { wave = p.wave, detuneCents = p.detuneCents, pulseWidth = p.pulseWidth },
                p.env, p.mode, p.cutoff, p.resonanceQ, p.cutoffFromNote, p.amplitude,
                p.filterEnv, p.filterEnvOctaves, p.subLevel, p.subWave, source);
            telemetry.voices = m_Core.VoiceCount;
        }

        // Hosts that drive notes directly (an arpeggiator) instead of the chord.
        public void NoteOn(int note, float velocity, int durationSamples = 0) => m_Core.NoteOn(note, velocity, durationSamples);
        public void NoteOff(int note) => m_Core.NoteOff(note);
        public void AllNotesOff() => m_Core.AllNotesOff();

        // One stereo sample (both channels carry the same signal). The LFOs step only while
        // either sweep is live and something sounds — at depth 0 the phases and walks freeze
        // (flat sweeps are the common case), matching the core's idle path. The raw cutoff LFO
        // feeds the core, where the slewn base, the note track and the filter envelope ride
        // with it; the pan applies equal-power here, splitting the voices' shared signal the
        // way the Space voices and the engine points split theirs.
        public void Next(out float left, out float right)
        {
            var cutoffLfo = 0f;
            var pan = p.pan.value;
            if ((p.cutoff.depth != 0f || p.pan.depth != 0f) && m_Core.VoiceCount > 0)
            {
                var live = StepLfos(p, ref telemetry, ref rng, LfoTime.PerSample(sampleRate));
                cutoffLfo = live.cutoffLfo;
                pan = live.pan;
            }
            else
            {
                telemetry.pan = pan; // frozen: the slider's base, so the card's marker stays live
            }
            var theta = (pan * 0.5f + 0.5f) * (0.5f * math.PI);
            var gl = math.cos(theta);
            var gr = math.sin(theta);
            m_Core.Next(cutoffLfo, out left, out right);
            left *= gl;
            right *= gr;
            telemetry.voices = m_Core.VoiceCount;
            telemetry.cutoff = m_Core.LiveCutoff;
        }
    }

    // The poly source over a clip table: every voice reads the host's [Source] clip as a
    // single-cycle wavetable, one loop per note period (shifted by the plug's transpose).
    // The chord, ADSR and filter behaviour are the wave variant's — see there.
    [GenerateLfos]
    public partial struct ClipPolySource : IDspNode, IStatefulNode
    {
        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [UnityEngine.Tooltip("Solo: the voices' raw output alone feeds the mix, and every other layer falls silent. An instrument host reads this flag; the node itself ignores it.")]
            public bool solo;
            [UnityEngine.Tooltip("Fade: the voices fade in or out over the host instrument's fade length instead of switching. An instrument host reads this flag; the node itself ignores it.")]
            public bool fade;
            [Row]
            [UnityEngine.Tooltip("The chord the voices play: a note the chord gains starts a voice, a note it loses releases its voice.")]
            public Chord chord;
            [Row]
            [Label("🔊"), LabelWidth(18)]
            [UnityEngine.Range(0f, 1f)]
            [UnityEngine.Tooltip("The voices' level.")]
            public float amplitude;
            [UnityEngine.Tooltip("The ADSR every note's voice plays: attack, decay and release in seconds, sustain a level, shaped by the curve.")]
            public Adsr.Params env;
            [UnityEngine.Tooltip("How far the table's read speed shifts off each note's pitch, in semitones.")]
            public ClipOsc.Params osc;
            [UnityEngine.Tooltip("The sub oscillator's waveform: a sine is pure weight, a square carries harmonics that cut through on small speakers.")]
            public SubWave subWave;
            [Label("⬇"), LabelWidth(18)]
            [UnityEngine.Range(0f, 1f)]
            [UnityEngine.Tooltip("A sine wave one octave below the note, mixed into every voice: 1.0 drives the sub at twice the table's amplitude, so the low end dominates.")]
            public float subLevel;
            [Row, HorizontalLine(padding: 5f)]
            [Label("🌫"), LabelWidth(18)]
            [UnityEngine.Tooltip("The type of every voice's own filter: low-pass, high-pass, band-pass or notch.")]
            public FilterMode mode;
            [Label("Q")]
            [UnityEngine.Range(StateVariableFilter.MinResonanceQ, StateVariableFilter.MaxResonanceQ)]
            [UnityEngine.Tooltip("The resonance of the voices' filters: about 0.7 is flat, higher rings at the cutoff.")]
            public float resonanceQ;
            [Label("🎵")]
            [UnityEngine.Tooltip("Each voice's own note adds its frequency to its filter's cutoff, so higher notes sound brighter.")]
            public bool cutoffFromNote;
            [Row]
            [Label("🎚"), LabelWidth(18)]
            [Modulated(ModKind.Octaves, StateVariableFilter.MinCutoffHz, StateVariableFilter.MaxCutoffHz, true, MaxCutoffLfoOctaves)]
            [UnityEngine.Tooltip("The voices' filter cutoff (Hz) base, swept by its LFO. Each voice's own note is added to it when 🎵 is on.")]
            [Telemetry]
            public Sweep cutoff;
            [Row]
            [Label("✉"), LabelWidth(18)]
            [UnityEngine.Range(-4f, 4f)]
            [UnityEngine.Tooltip("How far the filter envelope swings each voice's cutoff, in octaves: positive opens past the base at the envelope's peak, negative closes below it. Zero leaves the envelope out.")]
            public float filterEnvOctaves;
            [UnityEngine.Tooltip("The filter envelope every note's cutoff rides: attack, decay and release in seconds, sustain a level, shaped by the curve. It releases with the note's gate.")]
            public Adsr.Params filterEnv;

            // The cutoff LFO depth's ceiling, in octaves (the Space voices' own limit).
            public const float MaxCutoffLfoOctaves = 2f;

            public static Params Default => new Params
            {
                amplitude = 0.8f,
                env = Adsr.Params.Default,
                osc = new ClipOsc.Params { pitchSemitones = 0f },
                subWave = SubWave.Sine,
                subLevel = 0f,
                cutoff = 12000f,
                resonanceQ = 0.707f,
                cutoffFromNote = false,
                filterEnvOctaves = 0f,
                filterEnv = Adsr.Params.Default
            };
        }

        public Params p;

        PolySourceCore<ClipOsc, ClipOsc.Params> m_Core;
        float sampleRate;   // the LFO step's clock (captured at Allocate)
        uint rng;           // the cutoff LFO's walk stream (reseeded from zero)

        public struct Telemetry
        {
            public int voices;
            public float cutoff;
        }

        public Telemetry telemetry;

        public void Allocate(int sampleRate, int blockFrames, ref AudioMemory memory)
        {
            this.sampleRate = sampleRate;
            m_Core = new PolySourceCore<ClipOsc, ClipOsc.Params>(sampleRate, ref memory);
        }

        public void Release() { }

        public void Bind(AudioMemory memory) => m_Core.Bind(memory);

        public void OnBlockStart(in SampleSource source)
        {
            m_Core.BeginBlock(p.bypass, p.chord, p.osc, p.env, p.mode, p.cutoff, p.resonanceQ,
                p.cutoffFromNote, p.amplitude, p.filterEnv, p.filterEnvOctaves, p.subLevel, p.subWave, source);
            telemetry.voices = m_Core.VoiceCount;
        }

        public void NoteOn(int note, float velocity, int durationSamples = 0) => m_Core.NoteOn(note, velocity, durationSamples);
        public void NoteOff(int note) => m_Core.NoteOff(note);
        public void AllNotesOff() => m_Core.AllNotesOff();

        // One stereo sample (both channels carry the same signal). The cutoff LFO steps only
        // while it sweeps and something sounds — at depth 0 the phase and walk freeze (a flat
        // sweep is the common case), matching the core's idle path — and the raw signal feeds
        // the core, where the slewn base, the note track and the filter envelope ride with it.
        public void Next(out float left, out float right)
        {
            var lfo = 0f;
            if (p.cutoff.depth != 0f && m_Core.VoiceCount > 0)
                lfo = StepLfos(p, ref telemetry, ref rng, LfoTime.PerSample(sampleRate)).cutoffLfo;
            m_Core.Next(lfo, out left, out right);
            telemetry.voices = m_Core.VoiceCount;
            telemetry.cutoff = m_Core.LiveCutoff;
        }
    }
}
