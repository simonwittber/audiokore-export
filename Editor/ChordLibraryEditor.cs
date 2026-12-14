using System.Collections.Generic;
using System.Linq;
using System.Text;
using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Editor.Widgets;
using Dffrnt.AudioKore.Notes;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor
{
    // Custom editor for a ChordLibrary asset. Authoring model: a row of entry
    // buttons (one per chord) + a per-entry editor. The entry's chord is edited with
    // the shared ChordCircleEditor widget (notes, octave, key, root/scale -- which
    // persist in the chord itself); the note length in beats is a slider per entry.
    [CustomEditor(typeof(ChordLibrary))]
    public class ChordLibraryEditor : UnityEditor.Editor
    {
        ChordLibrary m_Library;
        int m_Selected = -1; // selected progression
        int m_Entry = 0;     // focused entry within the progression

        VisualElement m_Root;
        PopupField<string> m_Picker;
        VisualElement m_Body;     // rebuilt when the progression changes
        VisualElement m_LaneHost; // entry buttons
        VisualElement m_EntryHost;// per-entry editor

        ChordCircleEditor m_CircleEditor;
        Slider m_BeatsSlider;
        Button m_ClrButton;

        public override VisualElement CreateInspectorGUI()
        {
            m_Library = (ChordLibrary)target;
            m_Root = new VisualElement();

            if (m_Library.progressions.Count > 0) m_Selected = 0;

            BuildProgressionPicker();
            m_Body = new VisualElement { style = { marginTop = 6f } };
            m_Root.Add(m_Body);
            RebuildBody();

            return m_Root;
        }

        // ------------------------------------------------------------ progression picker

        void BuildProgressionPicker()
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, marginBottom = 4f } };

            var names = ProgressionNames();
            m_Picker = new PopupField<string>("Progression", names, ClampIndex(m_Selected, names.Count));
            m_Picker.style.flexGrow = 1f;
            m_Picker.RegisterValueChangedCallback(evt =>
            {
                m_Selected = names.IndexOf(evt.newValue);
                m_Entry = 0;
                RebuildBody();
            });
            row.Add(m_Picker);

            row.Add(new Button(AddProgression) { text = "+", style = { width = 24f } });
            row.Add(new Button(RemoveProgression) { text = "-", style = { width = 24f } });
            m_Root.Add(row);
        }

        List<string> ProgressionNames()
        {
            var names = m_Library.progressions.Select(p => p != null ? p.name : "<null>").ToList();
            if (names.Count == 0) names.Add("<none>");
            return names;
        }

        static int ClampIndex(int i, int count) => count == 0 ? 0 : Mathf.Clamp(i, 0, count - 1);

        void RefreshPicker()
        {
            var names = ProgressionNames();
            m_Picker.choices = names;
            m_Picker.SetValueWithoutNotify(names[ClampIndex(m_Selected, names.Count)]);
        }

        void AddProgression()
        {
            Undo.RecordObject(m_Library, "Add Progression");
            var entries = new ChordEntry[4];
            for (var i = 0; i < entries.Length; i++)
            {
                var notes = new[] { 60, 64, 67 }; // C major, one beat
                entries[i] = ChordEntry.Of(1f, notes);
                if (i > 0) entries[i] = ChordEntry.Rest;
            }
            m_Library.progressions.Add(new ChordLibrary.NamedProgression
            {
                name = $"Progression {m_Library.progressions.Count + 1}",
                direction = StepDirection.Forward,
                entries = entries
            });
            m_Selected = m_Library.progressions.Count - 1;
            m_Entry = 0;
            EditorUtility.SetDirty(m_Library);
            RefreshPicker();
            RebuildBody();
        }

        void RemoveProgression()
        {
            if (m_Selected < 0 || m_Selected >= m_Library.progressions.Count) return;
            Undo.RecordObject(m_Library, "Remove Progression");
            m_Library.progressions.RemoveAt(m_Selected);
            m_Selected = Mathf.Min(m_Selected, m_Library.progressions.Count - 1);
            m_Entry = 0;
            EditorUtility.SetDirty(m_Library);
            RefreshPicker();
            RebuildBody();
        }

        ChordLibrary.NamedProgression Current =>
            m_Selected >= 0 && m_Selected < m_Library.progressions.Count ? m_Library.progressions[m_Selected] : null;

        // ------------------------------------------------------------------ body

        void RebuildBody()
        {
            m_Body.Clear();
            var progression = Current;
            if (progression == null)
            {
                m_Body.Add(new Label("No progression selected. Use + to add one."));
                return;
            }

            var nameField = new TextField("Name") { value = progression.name };
            nameField.RegisterValueChangedCallback(evt =>
            {
                Undo.RecordObject(m_Library, "Rename Progression");
                progression.name = evt.newValue;
                EditorUtility.SetDirty(m_Library);
                RefreshPicker();
            });
            m_Body.Add(nameField);

            var entries = progression.entries ?? System.Array.Empty<ChordEntry>();
            var length = Mathf.Clamp(entries.Length, 1, ChordSequencer.MaxChords);
            var lengthSlider = new SliderInt("Length (chords)", 1, ChordSequencer.MaxChords) { value = length };
            lengthSlider.RegisterValueChangedCallback(evt => ResizeProgression(evt.newValue));
            m_Body.Add(lengthSlider);

            var dir = new EnumField("Direction", progression.direction);
            dir.RegisterValueChangedCallback(evt =>
            {
                Undo.RecordObject(m_Library, "Change Direction");
                progression.direction = (StepDirection)evt.newValue;
                EditorUtility.SetDirty(m_Library);
                RebuildLane();
            });
            m_Body.Add(dir);

            m_LaneHost = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, marginTop = 6f } };
            m_Body.Add(m_LaneHost);
            RebuildLane();

            m_EntryHost = new VisualElement { style = { marginTop = 8f } };
            m_Body.Add(m_EntryHost);
            RebuildEntryEditor();
        }

        // ------------------------------------------------------------------ entry lane

        void RebuildLane()
        {
            m_LaneHost.Clear();
            var progression = Current;
            var entries = progression.entries;
            if (entries == null) return;

            for (var i = 0; i < entries.Length; i++)
            {
                var idx = i;
                var entry = entries[i];
                var btn = new Button(() => { m_Entry = idx; RebuildEntryEditor(); RefreshLaneHighlight(); })
                {
                    text = EntrySummary(entry),
                    style =
                    {
                        width = 64f, height = 44f, marginRight = 2f, marginBottom = 2f,
                        whiteSpace = WhiteSpace.Normal, fontSize = 9f
                    }
                };
                StyleLaneButton(btn, i == m_Entry, entry.NoteCount > 0);
                m_LaneHost.Add(btn);
            }
        }

        void RefreshLaneHighlight()
        {
            var entries = Current.entries;
            if (entries == null) return;
            for (var i = 0; i < m_LaneHost.childCount && i < entries.Length; i++)
                StyleLaneButton((Button)m_LaneHost[i], i == m_Entry, entries[i].NoteCount > 0);
        }

        static void StyleLaneButton(Button btn, bool focused, bool hasNotes)
        {
            btn.style.borderTopWidth = btn.style.borderBottomWidth =
                btn.style.borderLeftWidth = btn.style.borderRightWidth = focused ? 2f : 0f;
            var accent = new Color(0.55f, 0.78f, 0.95f);
            btn.style.borderTopColor = btn.style.borderBottomColor =
                btn.style.borderLeftColor = btn.style.borderRightColor = accent;
            btn.style.backgroundColor = hasNotes ? new Color(0.28f, 0.36f, 0.44f) : new Color(0.22f, 0.22f, 0.24f);
        }

        static string EntrySummary(in ChordEntry entry)
        {
            var sb = new StringBuilder();
            var count = 0;
            for (var slot = 0; slot < Chord.Capacity; slot++)
            {
                if (!entry.TryGetNote(slot, out var note, out _)) continue;
                if (count > 0) sb.Append(' ');
                sb.Append(NoteLabel(note));
                if (++count >= 3) { sb.Append('+'); break; }
            }
            sb.Append(count == 0 ? " \u00b7" : $" \u00b7{entry.beats:0.##}");
            return sb.ToString();
        }

        static string NoteLabel(int midi) => MusicTheory.NoteNames[((midi % 12) + 12) % 12] + (midi / 12 - 1);

        // ------------------------------------------------------------------ per-entry editor

        void RebuildEntryEditor()
        {
            m_EntryHost.Clear();
            var progression = Current;
            if (progression == null || m_Entry < 0 || m_Entry >= progression.entries.Length) return;

            m_EntryHost.Add(new Label($"Entry {m_Entry + 1}") { style = { unityFontStyleAndWeight = FontStyle.Bold } });

            m_CircleEditor = new ChordCircleEditor { style = { marginTop = 4f } };
            m_CircleEditor.changed += OnCircleChanged;
            m_CircleEditor.SetValue(progression.entries[m_Entry].AsChord());
            m_EntryHost.Add(m_CircleEditor);

            m_BeatsSlider = new Slider("Beats", 0.25f, 8f) { value = progression.entries[m_Entry].beats };
            m_BeatsSlider.RegisterValueChangedCallback(evt => CommitEntry(entry =>
            {
                entry.beats = evt.newValue;
                return entry;
            }));
            m_EntryHost.Add(m_BeatsSlider);

            m_ClrButton = new Button(() => CommitEntry(entry =>
            {
                var cleared = new ChordEntry { beats = entry.beats };
                return cleared;
            }))
            {
                text = "Clear chord (rest)"
            };
            m_EntryHost.Add(m_ClrButton);
        }

        void OnCircleChanged(Chord chord)
        {
            var progression = Current;
            if (progression == null || m_Entry < 0 || m_Entry >= progression.entries.Length) return;
            Undo.RecordObject(m_Library, "Edit Chord");
            progression.entries[m_Entry].SetChord(chord);
            EditorUtility.SetDirty(m_Library);
            RebuildLane();
            RefreshLaneHighlight();
        }

        void CommitEntry(System.Func<ChordEntry, ChordEntry> edit)
        {
            var progression = Current;
            if (progression == null || m_Entry < 0 || m_Entry >= progression.entries.Length) return;
            Undo.RecordObject(m_Library, "Edit Entry");
            progression.entries[m_Entry] = edit(progression.entries[m_Entry]);
            EditorUtility.SetDirty(m_Library);
            RebuildLane();
            RefreshLaneHighlight();
        }

        void ResizeProgression(int newLength)
        {
            var progression = Current;
            if (progression == null) return;
            Undo.RecordObject(m_Library, "Resize Progression");
            var old = progression.entries ?? System.Array.Empty<ChordEntry>();
            var next = new ChordEntry[newLength];
            for (var i = 0; i < newLength; i++)
                next[i] = i < old.Length ? old[i] : ChordEntry.Rest;
            progression.entries = next;
            m_Entry = Mathf.Min(m_Entry, newLength - 1);
            EditorUtility.SetDirty(m_Library);
            // Rebuild only the dependent parts: the length slider itself must survive,
            // or a drag would lose its captured pointer.
            RebuildLane();
            RefreshLaneHighlight();
            RebuildEntryEditor();
        }
    }
}
