using System;
using System.Collections.Generic;
using System.Linq;
using Dffrnt.AudioKore.Sources;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    public class PitchSetEditor : VisualElement
    {
        const int k_BaseNote = 60;

        readonly SerializedProperty m_PitchSet;
        readonly SerializedProperty m_Root;
        readonly SerializedProperty m_Notes;
        readonly Action m_OnChanged;

        CircleOfFifthsPicker m_Picker;
        Label m_Readout;

        public PitchSetEditor(SerializedProperty pitchSet, Action onChanged)
        {
            m_PitchSet = pitchSet;
            m_OnChanged = onChanged;
            m_Root = pitchSet.FindPropertyRelative(nameof(PitchSet.root));
            m_Notes = pitchSet.FindPropertyRelative(nameof(PitchSet.notes));

            Build();
        }

        void Build()
        {
            Add(new Label("Key & Pitches") { style = { unityFontStyleAndWeight = FontStyle.Bold } });

            var noteNames = MusicTheory.NoteNames.ToList();
            var key = new PopupField<string>("Key", noteNames, Mathf.Clamp(m_Root.intValue, 0, 11));
            key.RegisterValueChangedCallback(evt =>
            {
                Apply(() => m_Root.intValue = noteNames.IndexOf(evt.newValue));
                Refresh();
            });
            Add(key);

            m_Picker = new CircleOfFifthsPicker();
            m_Picker.SetWedgeLabels(CircleOfFifthsPicker.OuterRing, MusicTheory.OuterLabels());
            m_Picker.SetWedgeLabels(CircleOfFifthsPicker.InnerRing, MusicTheory.InnerLabels());
            m_Picker.SetNoteLabels(MusicTheory.OuterLabels());
            m_Picker.wedgePicked += OnWedge;
            m_Picker.notePicked += OnNote;
            Add(m_Picker);

            m_Readout = new Label { style = { unityFontStyleAndWeight = FontStyle.Italic, marginTop = 2f } };
            Add(m_Readout);

            Refresh();
        }

        void OnWedge(int ring, int wedge)
        {
            var pitchClass = ring == CircleOfFifthsPicker.OuterRing
                ? MusicTheory.OuterPitchClass(wedge)
                : MusicTheory.InnerPitchClass(wedge);

            var triad = ring == CircleOfFifthsPicker.OuterRing
                ? MusicTheory.MajorTriad(k_BaseNote + pitchClass)
                : MusicTheory.MinorTriad(k_BaseNote + pitchClass);

            var notes = ReadNotes();
            var existing = FindChordSequence(notes, triad);

            if (existing >= 0)
                notes.RemoveAll(n => n.sequence == existing);
            else
            {
                var seq = NextSequence(notes);
                foreach (var midi in triad) notes.Add(new NoteOn(midi, 1f, seq));
            }

            WriteNotes(notes);
            Refresh();
        }

        void OnNote(int pitchClass)
        {
            var midi = k_BaseNote + pitchClass;
            var notes = ReadNotes();

            var existing = notes.FindIndex(n => IsSingle(notes, n) && n.noteNumber == midi);
            if (existing >= 0)
                notes.RemoveAt(existing);
            else
                notes.Add(new NoteOn(midi, 1f, NextSequence(notes)));

            WriteNotes(notes);
            Refresh();
        }

        void Refresh()
        {
            var key = Mathf.Clamp(m_Root.intValue, 0, 11);
            var hood = MusicTheory.Neighbourhood(key);
            var pentatonic = MusicTheory.MajorPentatonic(key);
            var notes = ReadNotes();

            m_Picker.ClearAvailable();
            m_Picker.ClearNoteHighlights();

            m_Picker.SetAvailable(CircleOfFifthsPicker.OuterRing, hood.tonicWedge, true);
            m_Picker.SetAvailable(CircleOfFifthsPicker.InnerRing, hood.tonicWedge, true);
            foreach (var w in hood.sisterOuter) m_Picker.SetAvailable(CircleOfFifthsPicker.OuterRing, w, true);
            foreach (var w in hood.cousinInner) m_Picker.SetAvailable(CircleOfFifthsPicker.InnerRing, w, true);

            for (var wedge = 0; wedge < 12; wedge++)
            {
                var outerPc = MusicTheory.OuterPitchClass(wedge);
                var innerPc = MusicTheory.InnerPitchClass(wedge);

                m_Picker.SetSelected(CircleOfFifthsPicker.OuterRing, wedge,
                    FindChordSequence(notes, MusicTheory.MajorTriad(k_BaseNote + outerPc)) >= 0);
                m_Picker.SetSelected(CircleOfFifthsPicker.InnerRing, wedge,
                    FindChordSequence(notes, MusicTheory.MinorTriad(k_BaseNote + innerPc)) >= 0);

                var notePc = MusicTheory.OuterPitchClass(wedge);
                m_Picker.SetNoteHighlighted(wedge, pentatonic.Contains(notePc));
                m_Picker.SetNoteSelected(wedge, notes.Any(n => IsSingle(notes, n) && Pc(n.noteNumber) == notePc));
            }

            var chords = notes.Select(n => n.sequence).Distinct().Count(seq => notes.Count(n => n.sequence == seq) >= 3);
            var singles = notes.Count(n => IsSingle(notes, n));
            m_Readout.text = notes.Count == 0
                ? "Click a wedge for a chord, an outer note circle for a single note."
                : $"{chords} chord(s), {singles} note(s), {notes.Count} events";
        }

        static bool IsSingle(List<NoteOn> notes, NoteOn note) => notes.Count(n => n.sequence == note.sequence) == 1;

        static int Pc(int midi) => ((midi % 12) + 12) % 12;

        static int FindChordSequence(List<NoteOn> notes, int[] triad)
        {
            foreach (var seq in notes.Select(n => n.sequence).Distinct())
            {
                var group = notes.Where(n => n.sequence == seq).Select(n => n.noteNumber).OrderBy(x => x).ToArray();
                if (group.Length != triad.Length) continue;

                var sorted = triad.OrderBy(x => x).ToArray();
                if (group.SequenceEqual(sorted)) return seq;
            }
            return -1;
        }

        static int NextSequence(List<NoteOn> notes)
        {
            var max = -1;
            foreach (var n in notes) if (n.sequence > max) max = n.sequence;
            return max + 1;
        }

        List<NoteOn> ReadNotes()
        {
            var list = new List<NoteOn>(m_Notes.arraySize);
            for (var i = 0; i < m_Notes.arraySize; i++)
            {
                var e = m_Notes.GetArrayElementAtIndex(i);
                list.Add(new NoteOn(
                    e.FindPropertyRelative(nameof(NoteOn.noteNumber)).intValue,
                    e.FindPropertyRelative(nameof(NoteOn.velocity)).floatValue,
                    e.FindPropertyRelative(nameof(NoteOn.sequence)).intValue));
            }
            return list;
        }

        void WriteNotes(List<NoteOn> notes)
        {
            Apply(() =>
            {
                m_Notes.arraySize = notes.Count;
                for (var i = 0; i < notes.Count; i++)
                {
                    var e = m_Notes.GetArrayElementAtIndex(i);
                    e.FindPropertyRelative(nameof(NoteOn.noteNumber)).intValue = notes[i].noteNumber;
                    e.FindPropertyRelative(nameof(NoteOn.velocity)).floatValue = notes[i].velocity;
                    e.FindPropertyRelative(nameof(NoteOn.sequence)).intValue = notes[i].sequence;
                }
            });
        }

        void Apply(Action mutate)
        {
            m_PitchSet.serializedObject.Update();
            mutate();
            m_PitchSet.serializedObject.ApplyModifiedProperties();
            m_OnChanged?.Invoke();
        }
    }
}
