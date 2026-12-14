using System;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Generation
{
    // The harmonic amplitudes of a PADSynth tone as an editable bar table: 64 slots, one 8-bit
    // amplitude each (0..255 -> 0..1), packed into 8 longs — the same packing precedent as
    // Chord's 8-bit notes and velocities. Unmanaged and Unity-serializable, so it can live in
    // the params tree (a managed float[] could not), while the editor's BarEditor reads and
    // writes it as plain 0..1 floats.
    [Serializable]
    public struct HarmonicTable : IEquatable<HarmonicTable>
    {
        public const int Capacity = 64;
        public const int SlotsPerLong = 8; // eight 8-bit amplitudes per long

        // Slot i lives in field i / 8, byte i % 8.
        public long slots0;
        public long slots1;
        public long slots2;
        public long slots3;
        public long slots4;
        public long slots5;
        public long slots6;
        public long slots7;

        public float this[int i]
        {
            get
            {
                if (i < 0 || i >= Capacity) return 0f;
                var bits = SlotBits(i >> 3, i & 7);
                return bits / 255f;
            }
            set
            {
                if (i < 0 || i >= Capacity) return;
                var quantised = (long)math.clamp((int)math.round(math.saturate(value) * 255f), 0, 255);
                var shift = (i & 7) * 8;
                var mask = 0xFFL << shift;
                var field = i >> 3;
                var bits = (SlotField(field) & ~mask) | (quantised << shift);
                SetSlotField(field, bits);
            }
        }

        // The highest non-zero slot + 1: how many harmonics the bake walks.
        public int Count
        {
            get
            {
                for (var i = Capacity - 1; i >= 0; i--)
                    if (this[i] > 0f) return i + 1;
                return 0;
            }
        }

        long SlotBits(int field, int slot) => (SlotField(field) >> (slot * 8)) & 0xFF;

        long SlotField(int field)
        {
            switch (field)
            {
                case 0: return slots0;
                case 1: return slots1;
                case 2: return slots2;
                case 3: return slots3;
                case 4: return slots4;
                case 5: return slots5;
                case 6: return slots6;
                default: return slots7;
            }
        }

        void SetSlotField(int field, long bits)
        {
            switch (field)
            {
                case 0: slots0 = bits; break;
                case 1: slots1 = bits; break;
                case 2: slots2 = bits; break;
                case 3: slots3 = bits; break;
                case 4: slots4 = bits; break;
                case 5: slots5 = bits; break;
                case 6: slots6 = bits; break;
                default: slots7 = bits; break;
            }
        }

        // The table seeded from a harmonic profile at a brightness: what the tone drawer's
        // picker and brightness slider write into the bars for display while the harmonics are
        // not custom (the bake derives the same stack itself — the table is only the truth
        // while customHarmonics is on).
        public static HarmonicTable FromProfile(HarmonicProfile profile, float brightness)
        {
            var values = new float[Capacity];
            HarmonicProfiles.Fill(profile, brightness, values);

            var table = new HarmonicTable();
            for (var i = 0; i < Capacity; i++) table[i] = values[i];
            return table;
        }

        public bool Equals(HarmonicTable other)
        {
            return slots0 == other.slots0 && slots1 == other.slots1 && slots2 == other.slots2 && slots3 == other.slots3
                && slots4 == other.slots4 && slots5 == other.slots5 && slots6 == other.slots6 && slots7 == other.slots7;
        }

        public override bool Equals(object obj) => obj is HarmonicTable other && Equals(other);

        // The rebake hash folds the packed slots whole (plain longs, Burst-callable).
        public int Hash()
        {
            var hash = (int)slots0;
            hash = hash * 397 ^ (int)slots1;
            hash = hash * 397 ^ (int)slots2;
            hash = hash * 397 ^ (int)slots3;
            hash = hash * 397 ^ (int)slots4;
            hash = hash * 397 ^ (int)slots5;
            hash = hash * 397 ^ (int)slots6;
            hash = hash * 397 ^ (int)slots7;
            return hash;
        }

        public override int GetHashCode() => Hash();

        public static bool operator ==(HarmonicTable a, HarmonicTable b) => a.Equals(b);
        public static bool operator !=(HarmonicTable a, HarmonicTable b) => !a.Equals(b);
    }
}
