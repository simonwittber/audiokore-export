using Dffrnt.AudioKore.Notes;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // The gate arpeggiator patterns, transcribed from the Korg KAOSSILATOR's GATE ARP PATTERN
    // LIST (all fifty, G.00–G.49). On the card each pattern is a row of black bars on a white
    // pill: a black bar is a gate — the note sounds for the bar's length — and the white pill
    // behind them marks the pattern's full length (its loop point). Each pattern is 3–16 cells
    // on a 1/16-note grid — one cell per arp step — where each cell either sounds the next
    // chord note for a fraction of the step or stays silent. The pattern loops at its own
    // length (the card's LENGTH column: 1, 3/4, 5/4, 6/4, 2 or 4 beats), so the
    // shorter-than-a-beat lengths drift against the bar, like the device. G.18–20, 27 and
    // 39–41 are swing feels on the card; they are straightened to the 1/16 grid here. Set the
    // arp's subdivision to 1/16 to hear the patterns exactly as charted.
    public enum ArpGateSequence : byte
    {
        [UnityEngine.InspectorName("G.00")] G00 = 0,
        [UnityEngine.InspectorName("G.01")] G01,
        [UnityEngine.InspectorName("G.02")] G02,
        [UnityEngine.InspectorName("G.03")] G03,
        [UnityEngine.InspectorName("G.04")] G04,
        [UnityEngine.InspectorName("G.05")] G05,
        [UnityEngine.InspectorName("G.06")] G06,
        [UnityEngine.InspectorName("G.07")] G07,
        [UnityEngine.InspectorName("G.08")] G08,
        [UnityEngine.InspectorName("G.09")] G09,
        [UnityEngine.InspectorName("G.10")] G10,
        [UnityEngine.InspectorName("G.11")] G11,
        [UnityEngine.InspectorName("G.12")] G12,
        [UnityEngine.InspectorName("G.13")] G13,
        [UnityEngine.InspectorName("G.14")] G14,
        [UnityEngine.InspectorName("G.15")] G15,
        [UnityEngine.InspectorName("G.16")] G16,
        [UnityEngine.InspectorName("G.17")] G17,
        [UnityEngine.InspectorName("G.18")] G18,
        [UnityEngine.InspectorName("G.19")] G19,
        [UnityEngine.InspectorName("G.20")] G20,
        [UnityEngine.InspectorName("G.21")] G21,
        [UnityEngine.InspectorName("G.22")] G22,
        [UnityEngine.InspectorName("G.23")] G23,
        [UnityEngine.InspectorName("G.24")] G24,
        [UnityEngine.InspectorName("G.25")] G25,
        [UnityEngine.InspectorName("G.26")] G26,
        [UnityEngine.InspectorName("G.27")] G27,
        [UnityEngine.InspectorName("G.28")] G28,
        [UnityEngine.InspectorName("G.29")] G29,
        [UnityEngine.InspectorName("G.30")] G30,
        [UnityEngine.InspectorName("G.31")] G31,
        [UnityEngine.InspectorName("G.32")] G32,
        [UnityEngine.InspectorName("G.33")] G33,
        [UnityEngine.InspectorName("G.34")] G34,
        [UnityEngine.InspectorName("G.35")] G35,
        [UnityEngine.InspectorName("G.36")] G36,
        [UnityEngine.InspectorName("G.37")] G37,
        [UnityEngine.InspectorName("G.38")] G38,
        [UnityEngine.InspectorName("G.39")] G39,
        [UnityEngine.InspectorName("G.40")] G40,
        [UnityEngine.InspectorName("G.41")] G41,
        [UnityEngine.InspectorName("G.42")] G42,
        [UnityEngine.InspectorName("G.43")] G43,
        [UnityEngine.InspectorName("G.44")] G44,
        [UnityEngine.InspectorName("G.45")] G45,
        [UnityEngine.InspectorName("G.46")] G46,
        [UnityEngine.InspectorName("G.47")] G47,
        [UnityEngine.InspectorName("G.48")] G48,
        [UnityEngine.InspectorName("G.49")] G49,
    }

    // One note to trigger, with its level and how long it lasts (in samples).
    // 'trigger' is false when this step produces nothing (a bypassed arp, an empty chord,
    // a rest in the gate sequence).
    public struct ArpStepResult
    {
        public bool trigger;
        public int note;          // MIDI note number
        public float velocity;    // 0..1
        public int durationSamples;
    }

    public partial struct Arpeggiator
    {
        // The live state the editor reads (published through the instrument's Telemetry). 'gate'
        // mirrors the params field's name so the generated resolver pairs them: it holds the
        // playhead — the cell of the gate pattern the arp last stepped (wrapping at the
        // pattern's own length; -1 before the first step and while bypassed) — which the
        // settings UI's pattern strip lights up.
        public struct Telemetry
        {
            public int gate;
        }
    }

    // A note arpeggiator fed from an external chord (it has no chord of its own): on each step of
    // its own subdivision grid it walks the chord's occupied notes in its direction and hands the
    // next one to the host, which triggers a voice with it. The host drives it from the audio thread
    // at the grid's boundaries (see SpaceInstrument's render loop):
    //
    //   arp.OnNewBlock(bpm);              // point the arp clock at the instrument's tempo
    //   var span = arp.Span(frames);       // advance the clock, get the block's boundary cursor
    //   for (var i = 0; i < frames; i++)
    //   {
    //       if (span.StepAt(i))
    //       {
    //           var r = arp.OnStep(chord, arp.StepSamples());
    //           if (r.trigger) voice.NoteOn(r.note, r.velocity, r.durationSamples);
    //       }
    //   }
    //
    // The arp runs on its own subdivision at the instrument's tempo (its own Clock, like a
    // ChordLfo's), so its step rate is independent of the instrument clock's subdivision.
    public partial struct Arpeggiator : IDspNode
    {
        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [Row]
            public Subdivision subdivision; // the grid the arp steps run on
            [Label("")]
            public StepDirection direction; // the order the arp walks the chord's notes
            [Row]
            [Label("🔊"), LabelWidth(18)]
            [UnityEngine.Range(0f, 1f)]
            [UnityEngine.Tooltip("The level the arp's notes are triggered at.")]

            public float velocity;
            [Label("♪"), LabelWidth(18)]
            [UnityEngine.Range(-24, 24)]
            [UnityEngine.Tooltip("The semitones the arp's notes are shifted by (clamped to the MIDI range).")]
            public int transpose;
            [Row]
            [Label("🚪"), LabelWidth(18)]
            [GatePattern]
            [UnityEngine.Tooltip("The gate arp pattern from the Korg KAOSSILATOR's list (G.00–G.49): a repeating row of cells on a 1/16 grid — one cell per arp step — each sounding the next chord note for a fraction of the step, or silent. The pattern loops at its own length (1 to 4 beats), so short patterns drift against the bar like the device. Set the subdivision to 1/16 for the charted rhythm.")]
            [Telemetry]
            public ArpGateSequence gate;

            [Row]
            [Label("🦆"), LabelWidth(18)]
            [UnityEngine.Range(0f, 1f)]
            [UnityEngine.Tooltip("How far the grain engines duck while an arp note holds its gate: 0 = no ducking, 1 = the engines go silent under the arp (the note voice plays on top, unducked). The engines release back after the gate closes.")]
            public float duck;
            [Row]
            [Label("8"), LabelWidth(18)]
            [UnityEngine.Range(0, 3)]
            [UnityEngine.Tooltip("How many octaves above and below the chord the arp reaches: 0 plays the chord as charted; 1 extends the walk one octave up and one octave down, and so on. The walk's direction orders the whole span.")]
            public int octaves;

            public static Params Default => new Params
            {
                subdivision = Subdivision.Eighth,
                direction = StepDirection.Forward,
                velocity = 1f,
                transpose = 0,
                duck = 0f,
                octaves = 0
            };

            // The grid, order, velocity and duck are the only things that blend; the rest snaps.
        }

        public Params p;

        public Telemetry telemetry;

        readonly float m_SampleRate;
        Clock m_Clock;   // the arp's own grid, on p.subdivision at the instrument's tempo
        int m_Next;      // the next note-set index to play (-1 before the first step)
        int m_Dir;       // ping-pong direction, +1 or -1
        int m_Step;      // the pattern step (wraps at the pattern's own GateLength: 3/4/5/6/8/16 steps)
        uint m_Rng;

        public Arpeggiator(float sampleRate, Params p)
        {
            this = default;
            this.p = p;
            m_SampleRate = math.max(1f, sampleRate);
            m_Clock = new Clock(m_SampleRate, GridClock(120f, p.subdivision));
            m_Next = -1;
            m_Dir = 1;
            m_Rng = 0x9E3779B9u;
            telemetry.gate = -1; // no step played yet: the playhead stays dark
        }

        // Point the arp clock at the instrument's tempo, on the arp's own subdivision.
        public void OnNewBlock(float bpm)
        {
            m_Clock.p = GridClock(bpm, p.subdivision);
        }

        // Advance the arp clock one block and return the cursor for sample-accurate step detection.
        public Clock.BlockSpan Span(int frames) => m_Clock.Advance(frames);

        // How many samples one step of the arp's grid spans at the current tempo.
        public double StepSamples() => m_Clock.SamplesPerStep;

        // One step: play the pattern's cell for this step. A rest triggers nothing (but the grid
        // and the pattern advance); a hit picks the next note of the arp's note set in the arp's
        // direction and sounds it for the bar's fraction of the step — so the note stream never
        // skips over a rest, it just waits for the gate to reopen. The note set is the chord's
        // occupied notes, repeated 'octaves' octaves above and below the chord as charted
        // (octave first, lowest to highest; the chord's own note order within each octave), so
        // the walk's direction orders the whole span. The level is the arp's velocity scaled by
        // the chord's per-note velocity.
        public ArpStepResult OnStep(in Chord chord, double samplesPerStep)
        {
            var result = default(ArpStepResult);
            if (p.bypass)
            {
                telemetry.gate = -1; // the playhead goes dark while the arp is bypassed
                return result;
            }

            var count = chord.Count;
            if (count == 0) return result;

            var octaves = math.max(0, p.octaves);
            var span = count * (octaves * 2 + 1);

            var length = GateLength(p.gate);
            var index = m_Step++ % length;
            telemetry.gate = index;

            var gate = GateCell(p.gate, index) * 0.25f;
            if (gate <= 0f) return result;

            var pick = PickNext(span);
            if (pick < 0) return result;

            // The set index decodes to its octave (below the chord first) and the chord note to
            // play there; the transpose rides on top, clamped to the MIDI range.
            var slot = SlotOfOccupied(chord, pick % count);
            if (slot < 0) return result;
            chord.TryGet(slot, out var note, out var vel);
            note = math.clamp(note + (pick / count - octaves) * 12 + p.transpose, 0, 127);

            return new ArpStepResult
            {
                trigger = true,
                note = note,
                velocity = math.saturate(p.velocity) * (vel / 255f),
                durationSamples = (int)math.max(1f, samplesPerStep * gate)
            };
        }

        // The pattern's cells, packed 7 bits each — the low 6 bits are the gate in quarter-cells
        // (0 = a rest; a bar's length as drawn on the card), bit 6 is unused (the card's white
        // pill behind the bars marks the pattern's length, not an event). Cells 0–8 live in Lo,
        // 9–15 in Hi; the pattern's length is GateLength. Packed switches rather than managed
        // tables: OnStep runs inside the Burst-compiled render path, which cannot touch managed
        // arrays. Transcribed from the KAOSSILATOR's GATE ARP PATTERN LIST (see the enum's
        // comment). GateCell / GateLength are public: the editor's pattern strip (the
        // [GatePattern] slider's display) decodes the same packed data the render path plays.
        public static int GateCell(ArpGateSequence sequence, int step) => (int)(step < 9
            ? (GateLo(sequence) >> (step * 7)) & 0x7F
            : (GateHi(sequence) >> ((step - 9) * 7)) & 0x7F);

        public static int GateLength(ArpGateSequence sequence)
        {
            switch (sequence)
            {
                case ArpGateSequence.G02:
                case ArpGateSequence.G07:
                case ArpGateSequence.G08:
                case ArpGateSequence.G09:
                case ArpGateSequence.G10:
                    return 3;              // 3/4 beat
                case ArpGateSequence.G04:
                case ArpGateSequence.G24:
                case ArpGateSequence.G25:
                case ArpGateSequence.G26:
                case ArpGateSequence.G27:
                    return 6;              // 6/4 beat
                case ArpGateSequence.G05:
                case ArpGateSequence.G28:
                case ArpGateSequence.G29:
                case ArpGateSequence.G30:
                case ArpGateSequence.G31:
                case ArpGateSequence.G32:
                case ArpGateSequence.G33:
                case ArpGateSequence.G34:
                case ArpGateSequence.G35:
                case ArpGateSequence.G36:
                case ArpGateSequence.G37:
                case ArpGateSequence.G38:
                case ArpGateSequence.G39:
                case ArpGateSequence.G40:
                case ArpGateSequence.G41:
                    return 8;              // 2 beats
                case ArpGateSequence.G06:
                case ArpGateSequence.G42:
                case ArpGateSequence.G43:
                case ArpGateSequence.G44:
                case ArpGateSequence.G45:
                case ArpGateSequence.G46:
                case ArpGateSequence.G47:
                case ArpGateSequence.G48:
                case ArpGateSequence.G49:
                    return 16;             // 4 beats
                case ArpGateSequence.G21:
                case ArpGateSequence.G22:
                case ArpGateSequence.G23:
                    return 5;              // 5/4 beat
                default:                   // G.00, 01, 03, 11–20
                    return 4;              // 1 beat
            }
        }

        static ulong GateLo(ArpGateSequence sequence)
        {
            switch (sequence)
            {
                case ArpGateSequence.G00: return 0x000000000060C183ul;
                case ArpGateSequence.G01: return 0x0000000000018006ul;
                case ArpGateSequence.G02: return 0x000000000000000Aul;
                case ArpGateSequence.G03: return 0x000000000000000Dul;
                case ArpGateSequence.G04: return 0x0000000000000013ul;
                case ArpGateSequence.G05: return 0x000000000000001Bul;
                case ArpGateSequence.G06: return 0x000000000000003Aul;
                case ArpGateSequence.G07: return 0x0000000000000183ul;
                case ArpGateSequence.G08: return 0x0000000000000008ul;
                case ArpGateSequence.G09: return 0x000000000000C004ul;
                case ArpGateSequence.G10: return 0x0000000000000281ul;
                case ArpGateSequence.G11: return 0x000000000060C007ul;
                case ArpGateSequence.G12: return 0x000000000001C183ul;
                case ArpGateSequence.G13: return 0x0000000000600183ul;
                case ArpGateSequence.G14: return 0x0000000000200301ul;
                case ArpGateSequence.G15: return 0x000000000001C001ul;
                case ArpGateSequence.G16: return 0x000000000060C003ul;
                case ArpGateSequence.G17: return 0x0000000000018081ul;
                case ArpGateSequence.G18: return 0x0000000000210082ul;
                case ArpGateSequence.G19: return 0x0000000000210002ul;
                case ArpGateSequence.G20: return 0x0000000000410081ul;
                case ArpGateSequence.G21: return 0x0000000010014007ul;
                case ArpGateSequence.G22: return 0x0000000000800008ul;
                case ArpGateSequence.G23: return 0x000000003000C003ul;
                case ArpGateSequence.G24: return 0x000000183060C007ul;
                case ArpGateSequence.G25: return 0x000000007001C183ul;
                case ArpGateSequence.G26: return 0x0000000001000004ul;
                case ArpGateSequence.G27: return 0x0000001040400104ul;
                case ArpGateSequence.G28: return 0x00060C0030600183ul;
                case ArpGateSequence.G29: return 0x00060C181001C183ul;
                case ArpGateSequence.G30: return 0x000600381001C007ul;
                case ArpGateSequence.G31: return 0x0000000002000004ul;
                case ArpGateSequence.G32: return 0x0000080000400002ul;
                case ArpGateSequence.G33: return 0x0000140800A04183ul;
                case ArpGateSequence.G34: return 0x0002003800E04007ul;
                case ArpGateSequence.G35: return 0x0000140800A00281ul;
                case ArpGateSequence.G36: return 0x0000003010018001ul;
                case ArpGateSequence.G37: return 0x0000180800C04001ul;
                case ArpGateSequence.G38: return 0x000204000080000Aul;
                case ArpGateSequence.G39: return 0x0000180800804104ul;
                case ArpGateSequence.G40: return 0x0000100800C10081ul;
                case ArpGateSequence.G41: return 0x0000140001000008ul;
                case ArpGateSequence.G42: return 0x08000000C000000Bul;
                case ArpGateSequence.G43: return 0x0000200001000008ul;
                case ArpGateSequence.G44: return 0x0010000080000008ul;
                case ArpGateSequence.G45: return 0x0200001000008002ul;
                case ArpGateSequence.G46: return 0x0008002000020004ul;
                case ArpGateSequence.G47: return 0x00060C0030408103ul;
                case ArpGateSequence.G48: return 0x000800201000000Bul;
                case ArpGateSequence.G49: return 0x0204080000000012ul;
                default:                  return 0; // unreachable: the enum ends at G.49
            }
        }

        // Cells 9–15: only the 4-beat patterns (G.06's bar ends by cell 15, G.42–G.49) reach them.
        static ulong GateHi(ArpGateSequence sequence)
        {
            switch (sequence)
            {
                case ArpGateSequence.G42: return 0x0000080050014000ul;
                case ArpGateSequence.G43: return 0x0000003000E00008ul;
                case ArpGateSequence.G44: return 0x0000000080000400ul;
                case ArpGateSequence.G45: return 0x0000001000008000ul;
                case ArpGateSequence.G46: return 0x0000002000800008ul;
                case ArpGateSequence.G47: return 0x0000001820600183ul;
                case ArpGateSequence.G48: return 0x0000002000800007ul;
                case ArpGateSequence.G49: return 0x0000003020018102ul;
                default:                  return 0;
            }
        }

        // A clock on the instrument's tempo, on the arp's own subdivision.
        static Clock.Params GridClock(float bpm, Subdivision subdivision) => new Clock.Params
        {
            bpm = bpm,
            beatsPerBar = 4,
            subdivision = subdivision,
            playing = true
        };

        // The chord's slot (0..7) holding the 'index'th occupied note, or -1.
        static int SlotOfOccupied(in Chord chord, int index)
        {
            var seen = -1;
            for (var i = 0; i < Chord.Capacity; i++)
            {
                if (!chord.TryGet(i, out _, out _)) continue;
                if (++seen == index) return i;
            }
            return -1;
        }

        // Advance the note-set cursor one step in the arp's direction and return it; the caller
        // decodes the set index into its octave and chord note.
        int PickNext(int count)
        {
            switch (p.direction)
            {
                case StepDirection.Reverse:
                    m_Next--;
                    if (m_Next < 0) m_Next = count - 1;
                    break;
                case StepDirection.PingPong:
                    if (count == 1) { m_Next = 0; break; }
                    m_Next += m_Dir;
                    if (m_Next >= count) { m_Next = count - 2; m_Dir = -1; }
                    else if (m_Next < 0) { m_Next = 1; m_Dir = 1; }
                    break;
                case StepDirection.Random:
                    m_Next = (int)(NextRandom() * count);
                    if (m_Next >= count) m_Next = count - 1;
                    break;
                default: // Forward
                    m_Next++;
                    if (m_Next >= count) m_Next = 0;
                    break;
            }
            return m_Next;
        }

        float NextRandom()
        {
            m_Rng ^= m_Rng << 13;
            m_Rng ^= m_Rng >> 17;
            m_Rng ^= m_Rng << 5;
            return (m_Rng & 0xFFFFFF) / (float)0x1000000;
        }
    }
}
