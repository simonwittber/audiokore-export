using System.Text;
using Dffrnt.AudioKore.Notes;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Draws any serialized Chord field as a compact note-list label (e.g. "C6 E4 A4")
    // plus an Edit button that opens the scale-based chord picker bound to the
    // field. Works for any Chord field anywhere, no per-editor wiring.
    [CustomPropertyDrawer(typeof(Chord))]
    public class ChordDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };

            // preferredLabel is the label the caller asked for; empty when a card already shows its own label.
            if (!string.IsNullOrEmpty(preferredLabel)) row.Add(new Label(preferredLabel) { style = { minWidth = 60f } });

            var summary = new Label { style = { flexGrow = 1f, unityFontStyleAndWeight = UnityEngine.FontStyle.Bold } };
            row.Add(summary);

            // No fixed width, so the whole "Edit…" label shows; flexShrink 0 stops the row from squeezing it.
            var edit = new Button { text = "Edit…", style = { flexShrink = 0f } };
            row.Add(edit);

            void Refresh() => summary.text = Summary(ReadChord(property));
            Refresh();

            edit.clicked += () =>
            {
                // Pass the property as the binding so the window self-closes if the field
                // (or its object) goes away while the window is open.
                ChordScalePickerWindow.Open(ReadChord(property), chord =>
                {
                    WriteChord(property, chord);
                    Refresh();
                }, property);
            };

            // Keep the label in sync with external changes (Undo, multi-edit).
            row.TrackPropertyValue(property, _ => Refresh());

            return row;
        }

        // The chord as one button: its note list is the label, and a click opens the chord editor for the field.
        public static Button CreateButton(SerializedProperty property)
        {
            var button = new Button { style = { flexGrow = 1f, flexShrink = 1f, minWidth = 0f } };
            button.tooltip = "Right-click to clear";

            void Refresh() => button.text = Summary(ReadChord(property));
            Refresh();

            button.clicked += () => ChordScalePickerWindow.Open(ReadChord(property), chord =>
            {
                WriteChord(property, chord);
                Refresh();
            }, property);

            // A right click clears the chord (a single right press, so a double-click never clears).
            button.RegisterCallback<MouseDownEvent>(e =>
            {
                if (e.button != 1 || e.clickCount != 1) return;
                WriteChord(property, default);
                Refresh();
            });

            button.TrackPropertyValue(property, _ => Refresh());
            return button;
        }

        static Chord ReadChord(SerializedProperty property)
        {
            return new Chord
            {
                active = (byte)property.FindPropertyRelative(nameof(Chord.active)).intValue,
                notes = property.FindPropertyRelative(nameof(Chord.notes)).longValue,
                velocity = property.FindPropertyRelative(nameof(Chord.velocity)).longValue
            };
        }

        static void WriteChord(SerializedProperty property, Chord chord)
        {
            property.serializedObject.Update();
            property.FindPropertyRelative(nameof(Chord.active)).intValue = chord.active;
            property.FindPropertyRelative(nameof(Chord.notes)).longValue = chord.notes;
            property.FindPropertyRelative(nameof(Chord.velocity)).longValue = chord.velocity;
            property.serializedObject.ApplyModifiedProperties();
        }

        // "C6 E4 A4" in slot order, or "(empty)".
        static string Summary(Chord chord)
        {
            var sb = new StringBuilder();
            var any = false;
            for (var i = 0; i < Chord.Capacity; i++)
            {
                if (!chord.TryGet(i, out var note, out _)) continue;
                if (any) sb.Append(' ');
                sb.Append(NoteName(note));
                any = true;
            }
            return any ? sb.ToString() : "(empty)";
        }

        static string NoteName(int midi) =>
            MusicTheory.NoteNames[((midi % 12) + 12) % 12] + (midi / 12 - 1);
    }
}
