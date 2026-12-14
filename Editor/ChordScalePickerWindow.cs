using System;
using Dffrnt.AudioKore.Editor.Widgets;
using Dffrnt.AudioKore.Notes;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;
using ScaleMode = Dffrnt.AudioKore.Notes.ScaleMode;

namespace Dffrnt.AudioKore.Editor
{
    // Host for the scale-based chord picker (ChordScalePicker). Can run standalone (menu) or
    // bound to an external Chord field via Open(initial, onChanged, binding). The Key / Scale
    // shown are the bound instrument's global MusicKey (the key card's value) — changing them
    // here writes that key and rebases every stored chord of the instrument, exactly like
    // editing the card; the picker re-reads the re-spelled chord as it changes. Standalone,
    // the Key / Scale / Octave choices are remembered for the session (ChordPickerStore) and
    // the scratch chord re-spells with them. Only the chord's notes are handed back through
    // 'onChanged'.
    public class ChordScalePickerWindow : EditorWindow
    {
        const string k_StandaloneKey = "standalone";

        static readonly string[] k_ScaleNames =
        {
            "Ionian", "Dorian", "Phrygian", "Lydian", "Mixolydian", "Locrian",
            "Major Pentatonic", "Minor Pentatonic"
        };

        Chord m_Chord;
        Action<Chord> m_OnChanged;
        ChordScalePicker m_Picker;

        // The key/scale popups: bound to the instrument's global key when this window has a
        // binding to one of its chord fields, else to the session store (standalone). The
        // window's own key state leads the popups (the callbacks read it as the OLD value).
        PopupField<string> m_KeyField;
        PopupField<string> m_ScaleField;
        int m_Root;
        ScaleMode m_Scale = ScaleMode.Ionian;
        bool m_BoundToInstrument;
        string m_StoreKey = k_StandaloneKey;

        // The property this window is bound to (when opened from a chord button). Used to
        // detect when the binding is lost (object destroyed / property gone) so the window
        // closes instead of silently editing nothing.
        SerializedProperty m_BoundProperty;

        [MenuItem("Dffrnt/AudioKore/Chord Picker")]
        static void OpenStandalone()
        {
            var window = GetWindow<ChordScalePickerWindow>("Chord Picker");
            window.m_Chord = default;
            window.m_OnChanged = null;
            window.m_BoundProperty = null;
            window.RebuildGUI();
            window.Show();
        }

        // Open the picker bound to an external chord: seeded with 'initial', and 'onChanged' is
        // invoked on every edit so the owner can persist it. If 'binding' is supplied, the window
        // closes automatically when that property becomes invalid.
        public static void Open(Chord initial, Action<Chord> onChanged, SerializedProperty binding = null)
        {
            var window = GetWindow<ChordScalePickerWindow>("Chord Picker");
            window.m_Chord = initial;
            window.m_OnChanged = onChanged;
            window.m_BoundProperty = binding;
            window.RebuildGUI();
            window.Show();
        }

        void CreateGUI() => RebuildGUI();

        void OnEnable()
        {
            // Poll the binding: close if it can no longer be resolved, and re-sync the picker
            // when the instrument's key card changes the global key behind this window.
            rootVisualElement.schedule.Execute(Poll).Every(250);
        }

        void Poll()
        {
            if (m_BoundProperty == null) return; // standalone: nothing to lose or re-sync

            if (!BindingValid())
            {
                m_BoundProperty = null;
                Close();
                return;
            }

            // The global key moved elsewhere (the instrument card, undo, a preset): re-read
            // it, and re-read the chord too — the rebase re-spelled it under this window.
            if (m_BoundToInstrument && MusicKeyEditor.TryGet(m_BoundProperty.serializedObject, out var key))
            {
                var changed = key.root != m_Root || key.scale != m_Scale;
                if (changed)
                {
                    m_Root = key.root;
                    m_Scale = key.scale;
                    SyncPopups();
                    m_Picker.SetKey(key.root, key.scale);
                    m_Chord = ReadChord(m_BoundProperty);
                    m_Picker.SetValue(m_Chord);
                }
            }
        }

        bool BindingValid()
        {
            // A destroyed target makes the whole SerializedObject/SerializedProperty invalid, and
            // accessing serializedObject.targetObject then THROWS rather than returning null. So
            // guard the entire access in a try/catch.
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

            // --- key/scale row: the bound instrument's global key, or the session's ---
            m_StoreKey = m_BoundProperty != null ? m_BoundProperty.propertyPath : k_StandaloneKey;
            var boundKey = default(MusicKey);
            m_BoundToInstrument = m_BoundProperty != null && MusicKeyEditor.TryGet(m_BoundProperty.serializedObject, out boundKey);
            m_Root = m_BoundToInstrument ? boundKey.root : ChordPickerStore.Get(m_StoreKey).root;
            m_Scale = m_BoundToInstrument ? boundKey.scale : ChordPickerStore.Get(m_StoreKey).scale;

            var keyRow = new VisualElement { style = { flexDirection = FlexDirection.Row, marginBottom = 6f, alignItems = Align.Center } };
            m_KeyField = new PopupField<string>("Key", new System.Collections.Generic.List<string>(MusicTheory.NoteNames), m_Root)
            {
                style = { flexGrow = 1f, marginRight = 6f },
                tooltip = m_BoundToInstrument
                    ? "The instrument's global key (the key card's value). Changing it re-spells every stored chord by scale degree."
                    : "The scratch chord's key (remembered for the session)."
            };
            m_KeyField.RegisterValueChangedCallback(evt =>
            {
                var newRoot = Math.Max(0, Array.IndexOf(MusicTheory.NoteNames, evt.newValue));
                ChangeKey(newRoot, m_Scale);
            });
            keyRow.Add(m_KeyField);

            m_ScaleField = new PopupField<string>("Scale", new System.Collections.Generic.List<string>(k_ScaleNames), (int)m_Scale)
            {
                style = { flexGrow = 1f },
                tooltip = m_BoundToInstrument
                    ? "The instrument's global scale (the key card's value). Changing it re-voices every stored chord, degree for degree."
                    : "The scratch chord's scale (remembered for the session)."
            };
            m_ScaleField.RegisterValueChangedCallback(evt =>
            {
                var idx = Array.IndexOf(k_ScaleNames, evt.newValue);
                if (idx >= 0) ChangeKey(m_Root, (ScaleMode)idx);
            });
            keyRow.Add(m_ScaleField);
            root.Add(keyRow);

            m_Picker = new ChordScalePicker();
            m_Picker.changed += chord =>
            {
                m_Chord = chord;
                m_OnChanged?.Invoke(chord);
            };

            // Remembered octave for this chord field (a fixed key when standalone).
            var stored = ChordPickerStore.Get(m_StoreKey);
            m_Picker.SetKey(m_Root, m_Scale);
            m_Picker.SetState(stored.octave, m_StoreKey);
            m_Picker.SetValue(m_Chord);

            root.Add(m_Picker);
        }

        // A key or scale change from this window's popups (m_Root/m_Scale still hold the OLD
        // values): bound — write the instrument's global key (the shared path rebases every
        // stored chord); standalone — re-spell the scratch chord and remember the choice.
        void ChangeKey(int newRoot, ScaleMode newScale)
        {
            if (newRoot == m_Root && newScale == m_Scale) return;

            if (m_BoundToInstrument)
            {
                MusicKeyEditor.Set(m_BoundProperty.serializedObject, new MusicKey { root = newRoot, scale = newScale });
                // Sync now rather than waiting for Poll, so the picker does not flash the
                // old notes for a quarter second. The rebase re-spelled the bound chord.
                m_Chord = ReadChord(m_BoundProperty);
            }
            else
            {
                m_Chord = MusicTheory.Respell(m_Chord, m_Root, MusicTheory.StepsOf(m_Scale),
                    newRoot, MusicTheory.StepsOf(newScale));
                ChordPickerStore.Set(m_StoreKey, new ChordPickerStore.State { root = newRoot, scale = newScale, octave = ChordPickerStore.Get(m_StoreKey).octave });
                m_OnChanged?.Invoke(m_Chord);
            }

            m_Root = newRoot;
            m_Scale = newScale;
            SyncPopups();
            m_Picker.SetKey(newRoot, newScale);
            m_Picker.SetValue(m_Chord);
        }

        void SyncPopups()
        {
            m_KeyField.SetValueWithoutNotify(MusicTheory.NoteNames[m_Root]);
            m_ScaleField.SetValueWithoutNotify(k_ScaleNames[(int)m_Scale]);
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
    }
}
