using Unity.Mathematics;

namespace Dffrnt.AudioKore.Notes
{
    // Up to 8 notes packed into fixed-width fields:
    //   active   - one bit per slot (slot occupied)
    //   notes    - 8 x 8-bit MIDI note numbers   (slot i occupies bits [i*8 .. i*8+7])
    //   velocity - 8 x 8-bit velocities          (same layout)
    // Each slot is a full byte, so slot i is shifted by i*8 bits (not i).
    //
    // root + scale are editor authoring context: they let the widget restore its key
    // highlighting (pentatonic / neighbourhood / tint) for this chord. They do NOT
    // affect the sound -- the audio path only reads the notes.
    [System.Serializable]
    public struct Chord
    {
        public const int Capacity = 8;

        // The reference note a chord's tonic C maps to 1x. The clips are tuned to C, so a chord's
        // C plays the clip at its natural speed; each octave up/down doubles/halves it (see
        // SpaceEngine's pitch path, the only consumer of GetPitchMultiplier).
        public const int ReferenceNote = 60; // C4, the chord editor's default tonic

        public byte active;
        public long notes;    // 8 x 8-bit MIDI note numbers
        public long velocity; // 8 x 8-bit velocities

        [UnityEngine.Range(0, 11)] public byte root; // authoring: key root pitch class
        public Sources.Scale scale;                  // authoring: key scale

        public bool IsEmpty => active == 0;
        public bool IsFull => active == 0xFF;

        public float GetPitchMultiplier(int index)
        {
            if(TryGet(index, out var note, out var vel))
                return math.pow(2f, (note - ReferenceNote) / 12f);
            return 1f;
        }

        public void Set(int index, int noteNum, int vel)
        {
            if (index < 0 || index >= Capacity) return;

            var shift = index * 8;
            var byteMask = 0xFFL << shift;

            active |= (byte)(1 << index);
            notes = (notes & ~byteMask) | ((long)(noteNum & 0xFF) << shift);
            velocity = (velocity & ~byteMask) | ((long)(vel & 0xFF) << shift);
        }

        public void Clear(int index)
        {
            if (index < 0 || index >= Capacity) return;

            var shift = index * 8;
            var byteMask = 0xFFL << shift;

            active &= (byte)~(1 << index);
            notes &= ~byteMask;
            velocity &= ~byteMask;
        }

        public bool TryGet(int index, out int noteNum, out int vel)
        {
            noteNum = 0;
            vel = 0;
            if (index < 0 || index >= Capacity) return false;

            var shift = index * 8;
            var isActive = (active & (1 << index)) != 0;

            noteNum = (int)((notes >> shift) & 0xFF);
            vel = (int)((velocity >> shift) & 0xFF);
            return isActive;
        }

        // Number of occupied slots.
        public int Count
        {
            get
            {
                var n = 0;
                for (var i = 0; i < Capacity; i++)
                    if ((active & (1 << i)) != 0) n++;
                return n;
            }
        }

        // First occupied slot holding the given MIDI note, or -1.
        public int IndexOfNote(int noteNum)
        {
            for (var i = 0; i < Capacity; i++)
                if (TryGet(i, out var n, out _) && n == noteNum) return i;
            return -1;
        }

        // First free slot, or -1 if the chord is full.
        public int FirstFreeSlot()
        {
            for (var i = 0; i < Capacity; i++)
                if ((active & (1 << i)) == 0) return i;
            return -1;
        }

        // Toggle a MIDI note: remove it if present, otherwise add it in the first free
        // slot. Returns true if the note is present after the call. Does nothing (returns
        // false) when adding to a full chord.
        public bool Toggle(int noteNum, int vel)
        {
            var existing = IndexOfNote(noteNum);
            if (existing >= 0) { Clear(existing); return false; }

            var slot = FirstFreeSlot();
            if (slot < 0) return false;
            Set(slot, noteNum, vel);
            return true;
        }

        public bool Contains(int noteNum) => IndexOfNote(noteNum) >= 0;

        // A copy of this chord with every note shifted by 'semitones', clamped to 0..127.
        public Chord Transposed(int semitones)
        {
            var c = this;
            for (var i = 0; i < Capacity; i++)
            {
                if (!c.TryGet(i, out var note, out var vel)) continue;
                var n = note + semitones;
                c.Set(i, n < 0 ? 0 : (n > 127 ? 127 : n), vel);
            }
            return c;
        }
    }
}
