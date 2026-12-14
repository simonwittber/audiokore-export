using Dffrnt.AudioKore.Notes;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;
using ScaleMode = Dffrnt.AudioKore.Notes.ScaleMode;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // The instrument's global key card: the root and scale every chord field picks from.
    // Changing either re-spells every stored chord of the instrument by scale degree (see
    // MusicTheory.Respell) in the same undoable apply, so the music follows the key.
    [CustomPropertyDrawer(typeof(MusicKey))]
    public class MusicKeyDrawer : PropertyDrawer
    {
        static readonly string[] k_ScaleNames =
        {
            "Ionian", "Dorian", "Phrygian", "Lydian", "Mixolydian", "Locrian",
            "Major Pentatonic", "Minor Pentatonic"
        };

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var row = new VisualElement { style = { flexDirection = UnityEngine.UIElements.FlexDirection.Row, marginBottom = 4f } };

            var rootProp = property.FindPropertyRelative(nameof(MusicKey.root));
            var scaleProp = property.FindPropertyRelative(nameof(MusicKey.scale));

            var key = new PopupField<string>("🔑", new System.Collections.Generic.List<string>(MusicTheory.NoteNames), ReadRoot(rootProp))
            {
                style = { flexGrow = 1f, marginRight = 6f },
                tooltip = "Key: the key's root pitch class. Changing it (or the scale) re-spells every stored chord by scale degree, so the music follows."
            };
            key.RegisterValueChangedCallback(evt =>
            {
                var newRoot = System.Math.Max(0, System.Array.IndexOf(MusicTheory.NoteNames, evt.newValue));
                Apply(property, new MusicKey { root = newRoot, scale = ReadScale(scaleProp) });
            });
            row.Add(key);

            var scale = new PopupField<string>("🎼", new System.Collections.Generic.List<string>(k_ScaleNames), (int)ReadScale(scaleProp))
            {
                style = { flexGrow = 1f },
                tooltip = "Scale: the scale every chord is picked from. Changing it re-voices every stored chord onto the new mode, degree for degree."
            };
            scale.RegisterValueChangedCallback(evt =>
            {
                var idx = System.Array.IndexOf(k_ScaleNames, evt.newValue);
                if (idx < 0) return;
                Apply(property, new MusicKey { root = ReadRoot(rootProp), scale = (ScaleMode)idx });
            });
            row.Add(scale);

            // External changes (undo, preset apply, another editor's card): re-sync the popups.
            row.TrackPropertyValue(property, _ =>
            {
                key.SetValueWithoutNotify(MusicTheory.NoteNames[ReadRoot(rootProp)]);
                scale.SetValueWithoutNotify(k_ScaleNames[(int)ReadScale(scaleProp)]);
            });

            return row;
        }

        // Rebase-and-write through the shared path, then re-sync (the apply may have coalesced
        // or the value may be unchanged).
        static void Apply(SerializedProperty property, MusicKey value)
        {
            MusicKeyEditor.Set(property.serializedObject, value);
            // The TrackPropertyValue callback fires on the apply and re-syncs the popups.
        }

        static int ReadRoot(SerializedProperty prop) => prop != null ? prop.intValue : 0;

        static ScaleMode ReadScale(SerializedProperty prop) =>
            prop != null ? (ScaleMode)prop.intValue : ScaleMode.Ionian;
    }

    // The global key's read/write path, shared by the key card and the chord picker window:
    // reads the instrument's key off a settings' serialized object, and writes it — rebasing
    // every Chord under 'parameters' from the old key to the new one in the same undoable
    // apply. An object without a parameters.key (a foreign host) reads defaults and cannot be
    // written.
    public static class MusicKeyEditor
    {
        public static bool TryGet(SerializedObject so, out MusicKey key)
        {
            key = MusicKey.Default;
            var p = so?.FindProperty("parameters")?.FindPropertyRelative("key");
            if (p == null) return false;
            key = new MusicKey
            {
                root = p.FindPropertyRelative(nameof(MusicKey.root)).intValue,
                scale = (ScaleMode)p.FindPropertyRelative(nameof(MusicKey.scale)).intValue
            };
            return true;
        }

        // Writes the new key, rebasing every stored chord from the previous key to it. False
        // when the object carries no parameters.key (nothing to write into).
        public static bool Set(SerializedObject so, MusicKey value)
        {
            var p = so?.FindProperty("parameters")?.FindPropertyRelative("key");
            if (p == null) return false;

            var old = new MusicKey
            {
                root = p.FindPropertyRelative(nameof(MusicKey.root)).intValue,
                scale = (ScaleMode)p.FindPropertyRelative(nameof(MusicKey.scale)).intValue
            };

            so.Update();
            if (old.root != value.root || old.scale != value.scale)
                RebaseChords(so.FindProperty("parameters"), old, value);
            p.FindPropertyRelative(nameof(MusicKey.root)).intValue = value.root;
            p.FindPropertyRelative(nameof(MusicKey.scale)).intValue = (int)value.scale;
            so.ApplyModifiedProperties();
            return true;
        }

        // Every Chord under 'root' (the parameters tree), depth-first, re-spelled in place.
        // One flat walk: Next(true) already descends through every nesting level, so each
        // Chord is visited (and re-spelled) exactly once — recursing into containers here
        // would re-spell a chord once per level it sits below.
        static void RebaseChords(SerializedProperty root, MusicKey oldKey, MusicKey newKey)
        {
            if (root == null) return;
            var end = root.GetEndProperty();
            var it = root.Copy();
            while (it.Next(true) && it.propertyPath != end.propertyPath)
                if (IsChord(it))
                    WriteChord(it, MusicTheory.Respell(ReadChord(it),
                        oldKey.root, MusicTheory.StepsOf(oldKey.scale),
                        newKey.root, MusicTheory.StepsOf(newKey.scale)));
        }

        // A Chord serializes as a Generic property carrying the notes/velocity bitmasks.
        static bool IsChord(SerializedProperty prop) =>
            prop.propertyType == SerializedPropertyType.Generic &&
            prop.FindPropertyRelative(nameof(Dffrnt.AudioKore.Notes.Chord.notes)) != null &&
            prop.FindPropertyRelative(nameof(Dffrnt.AudioKore.Notes.Chord.velocity)) != null;

        static Dffrnt.AudioKore.Notes.Chord ReadChord(SerializedProperty prop) => new Dffrnt.AudioKore.Notes.Chord
        {
            active = (byte)prop.FindPropertyRelative(nameof(Dffrnt.AudioKore.Notes.Chord.active)).intValue,
            notes = prop.FindPropertyRelative(nameof(Dffrnt.AudioKore.Notes.Chord.notes)).longValue,
            velocity = prop.FindPropertyRelative(nameof(Dffrnt.AudioKore.Notes.Chord.velocity)).longValue
        };

        static void WriteChord(SerializedProperty prop, Dffrnt.AudioKore.Notes.Chord chord)
        {
            prop.FindPropertyRelative(nameof(Dffrnt.AudioKore.Notes.Chord.active)).intValue = chord.active;
            prop.FindPropertyRelative(nameof(Dffrnt.AudioKore.Notes.Chord.notes)).longValue = chord.notes;
            prop.FindPropertyRelative(nameof(Dffrnt.AudioKore.Notes.Chord.velocity)).longValue = chord.velocity;
        }
    }
}
