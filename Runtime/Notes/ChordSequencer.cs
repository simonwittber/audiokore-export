using System.Runtime.InteropServices;
using Dffrnt.AudioKore.Dsp;
using Scale = Dffrnt.AudioKore.Sources.Scale;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Notes
{
    // One chord and how long it is held, in beats. Carries the same packed data as a
    // Chord (8 x 8-bit notes + 8 x 8-bit velocities, per-slot active mask, plus the
    // editor-only key context root/scale) but lays it out with a platform-invariant
    // 24-byte stride so the whole list packs into a fixed-byte Params buffer and
    // value-copies through the params pipe identically on every platform. All
    // primitive fields, so ChordEntry[] serializes (used by ChordLibrary assets).
    //
    // Use AsChord() / SetChord(in Chord) to move in and out of the shared Chord type
    // (e.g. the ChordCircleEditor widget edits a Chord by value).
    [System.Serializable]
    [StructLayout(LayoutKind.Sequential)]
    public struct ChordEntry
    {
        public long notes;       // 8 x 8-bit MIDI note numbers (slot i is bits i*8)
        public long velocity;    // 8 x 8-bit velocities (same layout)
        public float beats;      // note length in beats at the transport
        public byte active;      // one bit per slot (slot occupied)
        public byte root;        // authoring: key root pitch class (0..11)
        public byte scale;       // authoring: key scale (Sources.Scale)

        // A rest: no notes. Beats kept at a musical default; a rest never triggers.
        public static ChordEntry Rest => new ChordEntry { beats = 1f };

        // Convenience factory: a chord from MIDI note numbers (default velocity 100).
        public static ChordEntry Of(float beats, params int[] notes)
        {
            var e = new ChordEntry { beats = math.max(0f, beats) };
            var count = notes != null ? math.min(notes.Length, Chord.Capacity) : 0;
            for (var i = 0; i < count; i++) e.SetNote(i, notes[i], 100);
            return e;
        }

        // Packed slot access (mirrors Chord).

        public bool TryGetNote(int index, out int note, out int vel)
        {
            note = 0;
            vel = 0;
            if (index < 0 || index >= Chord.Capacity) return false;

            var shift = index * 8;
            var isActive = (active & (1 << index)) != 0;

            note = (int)((notes >> shift) & 0xFF);
            vel = (int)((velocity >> shift) & 0xFF);
            return isActive;
        }

        // Write a note+velocity into a slot. note < 0 clears the slot.
        public void SetNote(int index, int noteNum, int vel)
        {
            if (index < 0 || index >= Chord.Capacity) return;
            if (noteNum < 0)
            {
                Clear(index);
                return;
            }

            var shift = index * 8;
            var byteMask = 0xFFL << shift;

            active |= (byte)(1 << index);
            notes = (notes & ~byteMask) | ((long)(noteNum & 0xFF) << shift);
            velocity = (velocity & ~byteMask) | ((long)(vel & 0xFF) << shift);
        }

        public void Clear(int index)
        {
            if (index < 0 || index >= Chord.Capacity) return;

            var shift = index * 8;
            var byteMask = 0xFFL << shift;

            active &= (byte)~(1 << index);
            notes &= ~byteMask;
            velocity &= ~byteMask;
        }

        // Number of occupied slots.
        public int NoteCount
        {
            get
            {
                var n = 0;
                for (var i = 0; i < Chord.Capacity; i++)
                    if ((active & (1 << i)) != 0) n++;
                return n;
            }
        }

        // The shared Chord for this entry (notes + key context; velocities included).
        public Chord AsChord()
        {
            return new Chord
            {
                active = active,
                notes = notes,
                velocity = velocity,
                root = root,
                scale = (Scale)scale
            };
        }

        // Copy a shared Chord's data into this entry (keeps this entry's beats).
        public void SetChord(in Chord chord)
        {
            active = chord.active;
            notes = chord.notes;
            velocity = chord.velocity;
            root = chord.root;
            scale = (byte)chord.scale;
        }
    }

    // The result of playing one entry: the chord and how many samples to hold it
    // (beats * samplesPerBeat, clamped to at least one sample). Rests (NoteCount ==
    // 0) never trigger -- the caller checks 'trigger'.
    public struct ChordStepResult
    {
        public bool trigger;
        public Chord chord;
        public int durationSamples;

        public bool TryGetNote(int index, out int note, out int vel)
            => chord.TryGet(index, out note, out vel);
    }

    // A composable chord-list generator in the spirit of PatternSequencer, but for
    // harmonic content: a fixed list of chords, each with its own note length in
    // beats, advanced one entry per clock subdivision. Playback walks the list in
    // Forward (loop), Reverse, PingPong, or Random order -- the same StepDirection
    // semantics as the pattern sequencer.
    //
    // Meant to be embedded in an instrument and driven on the audio thread from
    // Clock.StepAt boundaries:
    //
    //   if (span.StepAt(i))
    //   {
    //       var r = state.chords.OnStep(state.clock.SamplesPerBeat);
    //       if (r.trigger)
    //       {
    //           for (var slot = 0; slot < Chord.Capacity; slot++)
    //               if (r.TryGetNote(slot, out var note, out var vel))
    //                   state.voices.NoteOn(note, vel / 255f, r.durationSamples);
    //       }
    //   }
    //
    // The list lives inline in Params (MaxChords entries * 24 bytes), so the whole
    // sequencer value-copies through the params pipe.
    public unsafe partial struct ChordSequencer : IDspNode
    {
        public const int MaxChords = 16;
        const int EntryBytes = 24; // sizeof(ChordEntry): 8 + 8 + 4 + 1 + 1 + 1 (+ pad)

        [System.Serializable]
        public unsafe partial struct Params
        {
            public bool enabled;
            [UnityEngine.Range(1, MaxChords)] public int length;
            public StepDirection direction;

            // Inline array-of-struct storage: MaxChords ChordEntry values packed as
            // raw bytes, reinterpreted as ChordEntry* for indexed ergonomics.
            fixed byte data[MaxChords * EntryBytes];

            public ChordEntry* Entries
            {
                get { fixed (byte* p = data) return (ChordEntry*)p; }
            }

            public ChordEntry Get(int i) => Entries[math.clamp(i, 0, MaxChords - 1)];

            public void Set(int i, in ChordEntry entry)
            {
                if (i < 0 || i >= MaxChords) return;
                Entries[i] = entry;
            }

            // Fill this Params from a managed ChordEntry[] (e.g. baked from a
            // ChordLibrary asset). Copies up to MaxChords entries; extra slots become
            // rests. length is set to the provided entry count (minimum 1).
            public void LoadEntries(ChordEntry[] entries, StepDirection dir, bool enabled = true)
            {
                var e = Entries;
                var count = entries != null ? math.min(entries.Length, MaxChords) : 0;
                for (var i = 0; i < MaxChords; i++)
                    e[i] = i < count ? entries[i] : ChordEntry.Rest;
                length = math.max(1, count);
                direction = dir;
                this.enabled = enabled;
            }

            public static Params Default
            {
                get
                {
                    var p = new Params
                    {
                        enabled = true,
                        length = 4,
                        direction = StepDirection.Forward
                    };
                    var e = p.Entries;
                    for (var i = 0; i < MaxChords; i++) e[i] = ChordEntry.Rest;
                    e[0] = ChordEntry.Of(1f, 60, 64, 67); // C major
                    e[1] = ChordEntry.Of(1f, 55, 59, 62); // G major
                    e[2] = ChordEntry.Of(1f, 57, 60, 64); // A minor
                    e[3] = ChordEntry.Of(1f, 53, 57, 60); // F major
                    return p;
                }
            }
        }

        public Params p;

        int index;    // current entry index
        int pingDir;  // +1/-1 for ping-pong
        bool started; // first OnStep selects the starting entry rather than advancing
        uint rng;

        public ChordSequencer(Params p, uint seed = 0x9E3779B9u)
        {
            this = default;
            this.p = p;
            index = 0;
            pingDir = 1;
            started = false;
            rng = seed == 0u ? 1u : seed;
        }

        public int ActiveIndex => index; // current entry being played

        // Advance the chord list one entry and resolve what to trigger. Pass the
        // samples-per-beat (from the Clock) so the entry's beat length becomes a
        // sample duration. The first call selects the starting entry without
        // advancing. Rests (NoteCount == 0) never trigger.
        public ChordStepResult OnStep(double samplesPerBeat)
        {
            if (!p.enabled) return default;

            AdvanceIndex();

            var entry = p.Get(index);
            if (entry.NoteCount == 0) return default;

            var duration = (int)math.max(1f, entry.beats * samplesPerBeat);

            return new ChordStepResult
            {
                trigger = true,
                chord = entry.AsChord(),
                durationSamples = duration
            };
        }

        // Reset playback position (transport restart). Does not clear the list.
        public void Rewind()
        {
            started = false;
            index = 0;
            pingDir = 1;
        }

        void AdvanceIndex()
        {
            var count = math.clamp(p.length, 1, MaxChords);

            if (!started)
            {
                started = true;
                index = p.direction == StepDirection.Reverse ? count - 1 : 0;
                pingDir = 1;
                return;
            }

            switch (p.direction)
            {
                case StepDirection.Reverse:
                    index--; if (index < 0) index = count - 1;
                    break;
                case StepDirection.PingPong:
                    if (count == 1) { index = 0; break; }
                    index += pingDir;
                    if (index >= count) { index = count - 2; pingDir = -1; }
                    else if (index < 0) { index = 1; pingDir = 1; }
                    break;
                case StepDirection.Random:
                    index = (int)(NextRandom() * count);
                    if (index >= count) index = count - 1;
                    break;
                default: // Forward
                    index++; if (index >= count) index = 0;
                    break;
            }
        }

        float NextRandom()
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return (rng & 0xFFFFFF) / (float)0x1000000;
        }
    }
}
