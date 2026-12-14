using Dffrnt.AudioKore.Notes;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // The order a ChordLfo steps through its filled chord slots.
    public enum ChordOrder : byte
    {
        Up,       // 1 -> 8, then back to 1
        Down,     // 8 -> 1, then back to 8
        PingPong, // 1 -> 8 -> 1
        Random,   // any other filled slot, never the same one twice in a row
        Markov    // a weighted walk: prefer motion by thirds and fifths between filled slots
    }

    // Steps through up to eight chords, staying on each for 'dwellSteps' steps of its clock, and hands the current one to the host (e.g. Granular).
    // The host runs the clock and tells the chord LFO on each of its steps (see GranularTexture).
    // Empty slots are skipped; with no filled slots, or when bypassed, it returns the host's own chord.
    // Grains already playing finish on their old chord.
    // A positive fadeSteps handover: new grains keep picking the old chord while it falls from 1 to 0 over fadeSteps steps (see HandoverChance).
    // A negative fadeSteps rest: after each change, no chord plays for |fadeSteps| steps (Next returns the host's own chord), so the chords sit apart.
    public partial struct ChordLfo : IDspNode
    {
        public const int Slots = 8;
        public const int MaxDwellSteps = 32;
        public const int MaxFadeSteps = 32;
        public const int MaxTranspose = 96; // the max semitones every played chord is shifted by the transpose slider (8 octaves)

        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            public Subdivision subdivision; // the grid the chord steps run on, with the same choices as the clock's subdivision
            [UnityEngine.Range(1, MaxDwellSteps)] public int dwellSteps; // how many steps each chord plays before the next
            [UnityEngine.Range(-MaxFadeSteps, MaxFadeSteps)] public int fadeSteps; // positive: steps new grains take to hand over from the old chord; negative: a rest (no chord) between changes (0 = a sudden change)
            public ChordOrder order;
            [UnityEngine.Range(-MaxTranspose, MaxTranspose)] public int transpose; // semitones every chord is shifted before it plays
            [UnityEngine.Range(0f, 1f)] public float mutationChance; // chance a chord is altered by one semitone when it changes (Markov)
            [UnityEngine.Range(0f, 1f)] public float markovStrength; // 0 = random, 1 = fully third/fifth-affinity weighted (Markov)
            public Chord chord1, chord2, chord3, chord4, chord5, chord6, chord7, chord8;

            public static Params Default => new Params
            {
                subdivision = Subdivision.Quarter,
                dwellSteps = 4,
                fadeSteps = 1,
                order = ChordOrder.Up,
                transpose = 0
            };


            public Chord ChordAt(int slot)
            {
                switch (slot)
                {
                    case 0: return chord1;
                    case 1: return chord2;
                    case 2: return chord3;
                    case 3: return chord4;
                    case 4: return chord5;
                    case 5: return chord6;
                    case 6: return chord7;
                    default: return chord8;
                }
            }

            public bool IsFilled(int slot) => ChordAt(slot).active != 0;
        }

        // The chord's highest (lowest) MIDI note, -1 for an empty chord.
        public static int TopNote(in Chord chord)
        {
            var top = -1;
            for (var i = 0; i < Chord.Capacity; i++)
                if (chord.TryGet(i, out var note, out _))
                    top = math.max(top, note);
            return top;
        }

        public static int BottomNote(in Chord chord)
        {
            var bottom = -1;
            for (var i = 0; i < Chord.Capacity; i++)
                if (chord.TryGet(i, out var note, out _) && (bottom < 0 || note < bottom))
                    bottom = note;
            return bottom;
        }

        // The standard MIDI frequency (Hz) of a note, 0 for an invalid one.
        public static float NoteHz(int note) => note < 0 ? 0f : 440f * math.pow(2f, (note - 69) / 12f);

        // The speed multiplier the note applies relative to the reference C (the clips are C-tuned,
        // see Chord.ReferenceNote); 1 for an invalid note.
        public static float PitchOf(int note) => note < 0 ? 1f : math.pow(2f, (note - Chord.ReferenceNote) / 12f);

        // How much new grains still pick the previous chord, some seconds after a change.
        // It starts at 1, eases out with a smoothstep curve, and is 0 from 'fadeSeconds' on.
        // A fade of 0 or less, or a time before the change (elapsedSeconds below 0), gives 0.
        public static float HandoverChance(float elapsedSeconds, float fadeSeconds)
        {
            if (fadeSeconds <= 0f || elapsedSeconds < 0f || elapsedSeconds >= fadeSeconds) return 0f;

            var t = elapsedSeconds / fadeSeconds;
            return 1f - t * t * (3f - 2f * t);
        }

        public Params p;

        int m_Slot;       // the slot (0-based) playing now, or -1 when none is
        int m_Steps;      // steps spent on the current slot
        int m_Rest;       // steps left in a rest (a negative fade), playing no chord
        int m_Direction;  // ping-pong direction, +1 or -1
        uint m_Rng;
        Chord m_Mutated;  // the current slot's chord with one note altered, for the Markov mutation
        bool m_HasMutation;

        // The slot (0-based) playing now, or -1 when bypassed, resting, or when every slot is empty.
        public int Slot => m_Rest > 0 ? -1 : m_Slot;

        public ChordLfo(Params p, uint seed = 0x6A09E667u)
        {
            this = default;
            this.p = p;
            m_Direction = 1;
            m_Rng = seed == 0u ? 1u : seed;
            m_Slot = -1;
        }

        // One sample: when 'stepStarted' is set (a step of the chord clock starts on this sample), it counts the step.
        // Returns the chord to play, or 'fallback' (the host's own chord) when bypassed, resting, or when every slot is empty.
        // A negative fadeSteps makes a change rest for |fadeSteps| steps on 'fallback' before the next chord begins.
        public Chord Next(in Chord fallback, bool stepStarted)
        {
            if (p.bypass)
            {
                m_Slot = -1;
                m_Rest = 0;
                return fallback;
            }

            // Resting between chords: no chord plays until the rest is over, then the next slot (already in m_Slot) begins.
            // The mutation decided at the change (m_HasMutation) is kept, so the chord that starts after the rest carries it.
            if (m_Rest > 0)
            {
                if (stepStarted && --m_Rest <= 0) m_Steps = 0;
                return m_Rest > 0 ? fallback : CurrentChord(fallback);
            }

            // Start (or restart) on the order's first slot when nothing valid is playing, e.g. after a chord was cleared.
            if (m_Slot < 0 || !p.IsFilled(m_Slot))
            {
                m_Slot = First();
                m_Steps = 0;
                m_HasMutation = false;
                if (m_Slot < 0) return fallback;
            }

            else if (stepStarted)
            {
                m_Steps++;
                if (m_Steps >= math.max(1, p.dwellSteps))
                {
                    m_Steps = 0;
                    m_Slot = Step(m_Slot);
                    m_HasMutation = false;
                    if (p.order == ChordOrder.Markov && m_Slot >= 0 && p.mutationChance > 0f && NextRandom() < p.mutationChance)
                        m_HasMutation = Mutate();
                    if (m_Slot < 0) return fallback;
                    if (p.fadeSteps < 0)
                    {
                        // A rest: the next chord (with its mutation, if any) waits |fadeSteps| steps, playing no chord meanwhile.
                        m_Rest = -p.fadeSteps;
                        return fallback;
                    }
                }
            }

            return CurrentChord(fallback);
        }

        // The chord for the slot playing now, transposed; 'fallback' when no slot is set.
        Chord CurrentChord(in Chord fallback) =>
            m_Slot < 0 ? fallback : (m_HasMutation ? m_Mutated : p.ChordAt(m_Slot)).Transposed(p.transpose);

        int First()
        {
            switch (p.order)
            {
                case ChordOrder.Down: return Find(Slots - 1, -1);
                case ChordOrder.Random: return RandomFilled(-1);
                case ChordOrder.Markov: return RandomFilled(-1);
                default: m_Direction = 1; return Find(0, 1);
            }
        }

        // The slot after 'from' in the current order (itself when it is the only filled one).
        int Step(int from)
        {
            switch (p.order)
            {
                case ChordOrder.Down: return Find(from - 1, -1);
                case ChordOrder.Random: return RandomFilled(from);
                case ChordOrder.Markov: return MarkovStep(from);
                case ChordOrder.PingPong:
                {
                    // Keep going until the last filled slot in this direction, then turn around.
                    var next = FindNoWrap(from + m_Direction, m_Direction);
                    if (next >= 0) return next;
                    m_Direction = -m_Direction;
                    next = FindNoWrap(from + m_Direction, m_Direction);
                    return next >= 0 ? next : from;
                }
                default: return Find(from + 1, 1);
            }
        }

        // First filled slot from 'start' going in 'direction', wrapping around; -1 when all are empty.
        int Find(int start, int direction)
        {
            for (var i = 0; i < Slots; i++)
            {
                var slot = ((start + direction * i) % Slots + Slots) % Slots;
                if (p.IsFilled(slot)) return slot;
            }
            return -1;
        }

        // First filled slot from 'start' going in 'direction' without wrapping; -1 when there is none before the end.
        int FindNoWrap(int start, int direction)
        {
            for (var slot = start; slot >= 0 && slot < Slots; slot += direction)
                if (p.IsFilled(slot)) return slot;
            return -1;
        }

        // A random filled slot other than 'exclude' (or 'exclude' itself when it is the only filled one); -1 when all are empty.
        int RandomFilled(int exclude)
        {
            var count = 0;
            for (var i = 0; i < Slots; i++)
                if (p.IsFilled(i) && i != exclude) count++;
            if (count == 0) return exclude >= 0 && p.IsFilled(exclude) ? exclude : -1;

            var pick = (int)(NextRandom() * count) % count;
            for (var i = 0; i < Slots; i++)
            {
                if (!p.IsFilled(i) || i == exclude) continue;
                if (pick-- == 0) return i;
            }
            return -1;
        }

        // A weighted walk from 'from': the next filled slot is picked by its harmonic affinity
        // to the current chord (see Affinity). At strength 0 every filled slot is equally likely,
        // which is the same as the Random order; at 1 the walk prefers motion by thirds and fifths.
        int MarkovStep(int from)
        {
            var strength = math.saturate(p.markovStrength);
            var fromChord = p.ChordAt(from);

            var total = 0f;
            for (var s = 0; s < Slots; s++)
            {
                if (!p.IsFilled(s) || s == from) continue;
                total += math.pow(Affinity(fromChord, p.ChordAt(s)), strength);
            }
            if (total <= 0f) return RandomFilled(from);

            var pick = NextRandom() * total;
            for (var s = 0; s < Slots; s++)
            {
                if (!p.IsFilled(s) || s == from) continue;
                pick -= math.pow(Affinity(fromChord, p.ChordAt(s)), strength);
                if (pick <= 0f) return s;
            }
            return from;
        }

        // How closely 'other' sits to 'from' by interval, 0 (no shared note) to 1 (identical chord).
        // Shared notes make the transition seamless; a clean third or fifth keeps it in key.
        static float Affinity(in Chord from, in Chord other)
        {
            var shared = 0f;
            var best = 0f;
            for (var i = 0; i < Chord.Capacity; i++)
            {
                if (!from.TryGet(i, out var note, out _)) continue;
                for (var j = 0; j < Chord.Capacity; j++)
                {
                    if (!other.TryGet(j, out var o, out _)) continue;
                    var interval = math.abs(note - o) % 12;
                    if (interval == 0) shared += 1f;
                    else if (interval == 3 || interval == 4 || interval == 7) best = math.max(best, 0.6f);
                }
            }

            // Shared notes dominate; a consonant interval is a weaker pull so the walk does not get stuck.
            return math.min(1f, shared * 0.5f + best);
        }

        // Alters one note of the current slot's chord by a semitone, used by the Markov mutation.
        // Returns false when the chord has no notes to change.
        bool Mutate()
        {
            var chord = p.ChordAt(Slot);
            var count = chord.Count;
            if (count == 0) return false;

            // Pick an occupied slot to alter.
            var pick = (int)(NextRandom() * count);
            var index = -1;
            var seen = -1;
            for (var i = 0; i < Chord.Capacity; i++)
            {
                if (!chord.TryGet(i, out _, out _)) continue;
                if (++seen == pick)
                {
                    index = i;
                    break;
                }
            }
            if (index < 0) return false;

            chord.TryGet(index, out var note, out _);
            var direction = NextRandom() < 0.5f ? -1 : 1;
            m_Mutated = chord;
            m_Mutated.Set(index, math.clamp(note + direction, 0, 127), 127);
            return true;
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
