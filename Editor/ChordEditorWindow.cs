using System;
using System.Text;
using Dffrnt.AudioKore.Editor.Widgets;
using Dffrnt.AudioKore.Notes;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor
{
    // Host for the circle-of-fifths + octave-strip chord editor. Can run standalone
    // (menu) or bound to an external Chord field via Open(initial, onChanged).
    public class ChordEditorWindow : EditorWindow
    {
        Chord m_Chord;
        Label m_Readout;
        Action<Chord> m_OnChanged;

        // The property this window is bound to (when opened from a Chord drawer). Used to
        // detect when the binding is lost (object destroyed / property gone) so the window
        // closes instead of silently editing nothing.
        SerializedProperty m_BoundProperty;

        [MenuItem("Dffrnt/AudioKore/Chord Editor Experiment")]
        static void Open() => GetWindow<ChordEditorWindow>("Chord Editor").Show();

        // Open the editor bound to an external chord: seeded with 'initial', and
        // 'onChanged' is invoked on every edit so the owner can persist it. If 'binding'
        // is supplied, the window closes automatically when that property becomes invalid.
        public static void Open(Chord initial, Action<Chord> onChanged, SerializedProperty binding = null)
        {
            var window = GetWindow<ChordEditorWindow>("Chord Editor");
            window.m_Chord = initial;
            window.m_OnChanged = onChanged;
            window.m_BoundProperty = binding;
            window.RebuildGUI();
            window.Show();
        }

        void CreateGUI() => RebuildGUI();

        void OnEnable()
        {
            // Poll the binding; close if it can no longer be resolved.
            rootVisualElement.schedule.Execute(CheckBinding).Every(250);
        }

        void CheckBinding()
        {
            if (m_BoundProperty == null) return; // standalone / callback-only: nothing to lose

            if (!BindingValid())
            {
                m_BoundProperty = null;
                Close();
            }
        }

        bool BindingValid()
        {
            // A destroyed target makes the whole SerializedObject/SerializedProperty
            // invalid, and accessing serializedObject.targetObject then THROWS rather than
            // returning null. So guard the entire access in a try/catch.
            try
            {
                var so = m_BoundProperty.serializedObject;
                if (so == null) return false;
                if (so.targetObject == null) return false; // Unity null-check: destroyed object
                return m_BoundProperty.FindPropertyRelative(nameof(Chord.active)) != null;
            }
            catch
            {
                return false;
            }
        }

        void RebuildGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight =
                root.style.paddingTop = root.style.paddingBottom = 8f;

            var editor = new ChordCircleEditor();
            editor.changed += chord =>
            {
                m_Chord = chord;
                m_OnChanged?.Invoke(chord);
                RefreshReadout();
            };
            root.Add(editor);

            m_Readout = new Label { style = { marginTop = 8f, whiteSpace = WhiteSpace.Normal } };
            m_Readout.style.unityFontStyleAndWeight = FontStyle.Italic;
            root.Add(m_Readout);

            editor.SetValue(m_Chord);
            RefreshReadout();
        }

        void RefreshReadout()
        {
            var sb = new StringBuilder($"Chord ({m_Chord.Count}/{Chord.Capacity}):  ");
            var any = false;
            for (var i = 0; i < Chord.Capacity; i++)
            {
                if (!m_Chord.TryGet(i, out var note, out _)) continue;
                if (any) sb.Append(", ");
                sb.Append(NoteName(note));
                any = true;
            }
            if (!any) sb.Append("empty");
            m_Readout.text = sb.ToString();
        }

        static string NoteName(int midi) => MusicTheory.NoteNames[((midi % 12) + 12) % 12] + (midi / 12 - 1);
    }
}
