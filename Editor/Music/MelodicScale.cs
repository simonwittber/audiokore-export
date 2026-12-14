using Dffrnt.AudioKore.Editor.Widgets;

namespace Dffrnt.AudioKore.Music
{
    // Selectable scales: the diatonic modes plus the two pentatonics. Each maps to a
    // step-interval pattern (see MusicTheory).
    public enum Scale : byte
    {
        Ionian,
        Dorian,
        Phrygian,
        Lydian,
        Mixolydian,
        Locrian,
        MajorPentatonic,
        MinorPentatonic
    }

    // A chord is a reference, not a snapshot: it stores only a scale-degree index and a
    // relative octave offset. Resolving it against a MelodicScale yields the actual MIDI
    // notes, so a chord keeps its identity (which degree it is) while its pitch tracks
    // the key -- and the offset lets one voice sit a register up or down (e.g. a bass
    // I chord at octave -2).
    [System.Serializable]
    public struct Chord
    {
        public int index;
        public short octave;
    }

    // A serializable key. Choose a scale and root; query it for the scale notes, a
    // chord's notes (by Chord), and the melody line.
    [System.Serializable]
    public class MelodicScale
    {
        public Scale scale = Scale.Ionian;
        [UnityEngine.Range(0, 11)] public int root;
        [UnityEngine.Range(0, 8)] public int octave = 4;

        // The step-interval pattern for the chosen scale (a shared, immutable array).
        public int[] Intervals
        {
            get
            {
                switch (scale)
                {
                    case Scale.Dorian: return MusicTheory.Dorian;
                    case Scale.Phrygian: return MusicTheory.Phrygian;
                    case Scale.Lydian: return MusicTheory.Lydian;
                    case Scale.Mixolydian: return MusicTheory.Mixolydian;
                    case Scale.Locrian: return MusicTheory.Locrian;
                    case Scale.MajorPentatonic: return MusicTheory.MajorPentatonicSteps;
                    case Scale.MinorPentatonic: return MusicTheory.MinorPentatonicSteps;
                    default: return MusicTheory.Ionian;
                }
            }
        }

        // Number of scale degrees.
        public int Count => Intervals.Length;

        // The full scale as MIDI notes, rooted at (root, octave).
        public int[] ScaleNotes => MusicTheory.GetScaleNotes(root, Intervals, octave);

        // The triad built on the chord's scale degree (stride-2: 1st, 3rd, 5th), shifted
        // by the chord's relative octave offset.
        public int[] ChordNotes(Chord chord)
        {
            var notes = MusicTheory.GetTriadNotes(chord.index, ScaleNotes);
            var shift = 12 * chord.octave;
            for (var i = 0; i < notes.Length; i++) notes[i] += shift;
            return notes;
        }

        // The 'size' diatonic notes that avoid clashing with their own triad, as MIDI
        // notes. A pentatonic has no
        // approach notes, so the whole scale is returned.
        public int[] MelodyNotes(int size = 5)
        {
            if (Count < 7) return ScaleNotes;

            var steps = MusicTheory.GetMelodyNotes(Intervals, size);
            var notes = new int[size];
            var current = root + (octave + 1) * 12;
            notes[0] = current;
            for (var i = 1; i < notes.Length; i++)
            {
                current += steps[i - 1];
                notes[i] = current;
            }
            return notes;
        }
    }
}
