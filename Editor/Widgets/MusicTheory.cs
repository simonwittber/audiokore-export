using System.Collections.Generic;
using Dffrnt.AudioKore.Sources;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    public static class MusicTheory
    {
        public static readonly string[] NoteNames =
            { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

        public static readonly int[] CircleOfFifths = { 0, 7, 2, 9, 4, 11, 6, 1, 8, 3, 10, 5 };

        public static int OuterPitchClass(int wedge) => CircleOfFifths[Wrap12(wedge)];

        public static int InnerPitchClass(int wedge) => Wrap12(OuterPitchClass(wedge) - 3);

        public static int OuterToWedge(int pitchClass)
        {
            pitchClass = Wrap12(pitchClass);
            for (var i = 0; i < 12; i++)
                if (CircleOfFifths[i] == pitchClass) return i;
            return 0;
        }

        public static string[] OuterLabels()
        {
            var labels = new string[12];
            for (var i = 0; i < 12; i++) labels[i] = NoteNames[OuterPitchClass(i)];
            return labels;
        }

        public static string[] InnerLabels()
        {
            var labels = new string[12];
            for (var i = 0; i < 12; i++) labels[i] = NoteNames[InnerPitchClass(i)] + "m";
            return labels;
        }

        // Semitone offsets from the root for the diatonic scales.
        static readonly int[] MajorSteps = { 0, 2, 4, 5, 7, 9, 11 };
        static readonly int[] MinorSteps = { 0, 2, 3, 5, 7, 8, 10 }; // natural minor

        // Is the given pitch class in the scale rooted at 'root'?
        public static bool InScale(int pitchClass, int root, Sources.Scale scale)
        {
            var degree = Wrap12(pitchClass - root);
            var steps = scale == Sources.Scale.Minor ? MinorSteps : MajorSteps;
            for (var i = 0; i < steps.Length; i++)
                if (steps[i] == degree) return true;
            return false;
        }

        public static int[] MajorTriad(int root) => new[] { root, root + 4, root + 7 };

        public static int[] MinorTriad(int root) => new[] { root, root + 3, root + 7 };

        public static int[] MajorPentatonic(int root) => new[]
        {
            Wrap12(root), Wrap12(root + 2), Wrap12(root + 4), Wrap12(root + 7), Wrap12(root + 9)
        };

        public static int[] MinorPentatonic(int root) => new[]
        {
            Wrap12(root), Wrap12(root + 3), Wrap12(root + 5), Wrap12(root + 7), Wrap12(root + 10)
        };

        // Mode step patterns: semitone intervals between consecutive scale degrees.
        // A seven-note mode has 7 steps (the last lands an octave above the root); a
        // pentatonic has 5. Declared in source order so the derived modes can rotate Ionian.
        public static readonly int[] Ionian = { 2, 2, 1, 2, 2, 2, 1 };
        public static readonly int[] Dorian = Rotate(Ionian, 1);
        public static readonly int[] Phrygian = Rotate(Ionian, 2);
        public static readonly int[] Lydian = Rotate(Ionian, 3);
        public static readonly int[] Mixolydian = Rotate(Ionian, 4);
        public static readonly int[] Locrian = { 1, 2, 2, 1, 2, 2, 2 };
        public static readonly int[] MajorPentatonicSteps = { 2, 2, 3, 2, 3 };
        public static readonly int[] MinorPentatonicSteps = { 3, 2, 2, 3, 2 };

        // The step pattern of a picker scale (the runtime's ScaleMode, which mirrors the
        // editor's Music.Scale by ordinal).
        public static int[] StepsOf(Dffrnt.AudioKore.Notes.ScaleMode mode)
        {
            switch ((Music.Scale)mode)
            {
                case Music.Scale.Dorian: return Dorian;
                case Music.Scale.Phrygian: return Phrygian;
                case Music.Scale.Lydian: return Lydian;
                case Music.Scale.Mixolydian: return Mixolydian;
                case Music.Scale.Locrian: return Locrian;
                case Music.Scale.MajorPentatonic: return MajorPentatonicSteps;
                case Music.Scale.MinorPentatonic: return MinorPentatonicSteps;
                default: return Ionian;
            }
        }

        // The scale's degrees as semitone offsets from its root (the steps' cumulative sums,
        // degree 0 at the root itself).
        public static int[] DegreeOffsets(int[] steps)
        {
            var offsets = new int[steps.Length];
            for (var i = 1; i < steps.Length; i++) offsets[i] = offsets[i - 1] + steps[i - 1];
            return offsets;
        }

        // Re-spells a chord from one key to another by scale degree: each note's degree
        // position in the old scale is kept and re-voiced onto the new scale's pitch for that
        // degree, in the same octave — a key change transposes, a scale change re-voices. A
        // note off the old scale follows the nearest scale degree below its interval from the
        // root (so a chromatic passing tone lands on the scale). A pentatonic target folds
        // degrees past its length onto its highest degree.
        public static Dffrnt.AudioKore.Notes.Chord Respell(Dffrnt.AudioKore.Notes.Chord chord,
            int oldRoot, int[] oldSteps, int newRoot, int[] newSteps)
        {
            var oldDegrees = DegreeOffsets(oldSteps);
            var newDegrees = DegreeOffsets(newSteps);
            var c = chord;
            for (var i = 0; i < Dffrnt.AudioKore.Notes.Chord.Capacity; i++)
            {
                if (!c.TryGet(i, out var note, out var vel)) continue;
                var pc = Wrap12(note);
                var iv = Wrap12(pc - oldRoot);
                var degree = 0;
                for (var d = 0; d < oldDegrees.Length; d++)
                    if (oldDegrees[d] <= iv) degree = d;
                var newIv = newDegrees[degree < newDegrees.Length ? degree : newDegrees.Length - 1];
                var newPc = Wrap12(newRoot + newIv);
                c.Set(i, UnityEngine.Mathf.Clamp(note - pc + newPc, 0, 127), vel);
            }
            return c;
        }


        // Scale degree indices (into a scale) of the primary (I, IV, V) and secondary
        // (ii, iii, vi) triads of a major key.
        public static readonly int[] PrimaryChordDegrees = { 0, 3, 4 };
        public static readonly int[] SecondaryChordDegrees = { 1, 2, 5 };

        // "C4" -- the standard chromatic name for a MIDI note number.
        public static string NoteName(int midi) => NoteNames[Wrap12(midi)] + (midi / 12 - 1);

        // Rotate a pattern by n positions (e.g. the modes are rotations of Ionian).
        public static int[] Rotate(int[] list, int n)
        {
            var len = list.Length;
            if (len == 0) return (int[])list.Clone();
            n %= len;
            var result = new int[len];
            for (var i = 0; i < len; i++)
                result[i] = list[(i + n) % len];
            return result;
        }

        // The MIDI notes of a scale: the root at the given octave, then each step applied in
        // turn (the final step, which lands an octave above the root, is elided).
        public static int[] GetScaleNotes(int rootNote, int[] scaleIntervals, int octave)
        {
            var notes = new int[scaleIntervals.Length];
            var current = rootNote + (octave + 1) * 12;
            notes[0] = current;
            for (var i = 1; i < notes.Length; i++)
            {
                current += scaleIntervals[i - 1];
                notes[i] = current;
            }
            return notes;
        }

        // The triads built on the given scale degrees (stride-2: the 1st, 3rd and 5th).
        public static int[][] GetChordNotes(int rootNote, int[] chordDegrees, int[] scaleIntervals, int octave)
        {
            var scaleNotes = GetScaleNotes(rootNote, scaleIntervals, octave);
            var chords = new int[chordDegrees.Length][];
            for (var i = 0; i < chords.Length; i++)
                chords[i] = GetTriadNotes(chordDegrees[i], scaleNotes);
            return chords;
        }

        // A three-note chord from a scale degree, taking the 1st, 3rd and 5th notes above it
        // (stride-2), wrapping around the scale and rising an octave when it does.
        public static int[] GetTriadNotes(int degree, int[] scaleNotes)
        {
            var size = scaleNotes.Length;
            var triad = new int[3];
            for (var i = 0; i < 3; i++)
            {
                var pos = degree + i * 2;
                triad[i] = scaleNotes[pos % size] + 12 * (pos / size);
            }
            return triad;
        }

        // Pick 'size' notes from a scale that avoid clashing with its own triad: a note is
        // rejected only if it sits a half step above a chosen chord tone. Returns the
        // semitone steps of the resulting ascending line (a ring, closing on itself).
        public static int[] GetMelodyNotes(int[] scaleIntervals, int size = 5)
        {
            var count = scaleIntervals.Length;
            var offsets = new int[count];
            for (var i = 1; i < count; i++)
                offsets[i] = offsets[i - 1] + scaleIntervals[i - 1];

            var chosen = new List<int> { offsets[0], offsets[2], offsets[4] }; // root, 3rd, 5th
            var candidateIndices = new[] { 1, 3, 5, 6 };                     // 2nd, 4th, 6th, 7th
            foreach (var c in candidateIndices)
            {
                if (chosen.Count >= size) break;
                var note = offsets[c];
                if (!IsAvoidNote(note, chosen))
                    chosen.Add(note);
            }

            chosen.Sort();
            var ring = new List<int>(chosen) { chosen[0] + 12 };
            var steps = new int[ring.Count - 1];
            for (var i = 0; i < steps.Length; i++)
                steps[i] = ring[i + 1] - ring[i];
            return steps;
        }

        // A note is an avoid note only if it is a half step ABOVE a chord tone (a half step
        // below is a fine approach tone).
        static bool IsAvoidNote(int note, List<int> chordTones)
        {
            foreach (var tone in chordTones)
                if (Wrap12(note - tone) == 1) return true;
            return false;
        }

        public struct KeyNeighbourhood
        {
            public int tonicWedge;
            public HashSet<int> sisterOuter;
            public HashSet<int> cousinInner;
        }

        public static KeyNeighbourhood Neighbourhood(int keyRoot)
        {
            var tonic = OuterToWedge(keyRoot);

            var sister = new HashSet<int> { Wrap12(tonic - 1), Wrap12(tonic + 1) };
            var cousin = new HashSet<int> { Wrap12(tonic - 1), Wrap12(tonic + 1) };

            return new KeyNeighbourhood
            {
                tonicWedge = tonic,
                sisterOuter = sister,
                cousinInner = cousin
            };
        }

        static int Wrap12(int value) => ((value % 12) + 12) % 12;
    }
}
