using System;
using System.Text;
using Dffrnt.AudioKore.Notes;
using UnityEngine;
using UnityEngine.UIElements;
using ScaleMode = Dffrnt.AudioKore.Notes.ScaleMode;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // A chord picker built around a scale, trialled alongside the circle-of-fifths editor.
    //
    // The key and scale are the instrument's global ones (the MusicKey card; the host hands
    // them in with SetKey). Every octave (0 to 8) is its own row of the scale's notes, and
    // each note button toggles that MIDI note into the chord; the row's leftmost label
    // chooses that octave as the picker's active one (the roman-numeral row's triads and the
    // tinted row follow it). Above the rows, a row of roman-numeral buttons (I..VII) toggles
    // each diatonic triad on and off in the active octave (hidden for a pentatonic, which
    // has no triads). The active octave is remembered per chord field for the session (see
    // ChordPickerStore); the chord's notes are the only thing handed back.
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    public class ChordScalePicker : VisualElement
    {
        const int k_MinOctave = 0;
        const int k_MaxOctave = 8;
        const int k_RowCount = k_MaxOctave - k_MinOctave + 1; // every octave, one row each
        const int k_DegreeCount = 7;   // I..VII

        static readonly string[] k_ScaleNames =
        {
            "Ionian", "Dorian", "Phrygian", "Lydian", "Mixolydian", "Locrian",
            "Major Pentatonic", "Minor Pentatonic"
        };
        // Single-glyph unicode roman numerals: uppercase for major/augmented, lowercase for
        // minor/diminished, so chord quality survives the compact label.
        static readonly string[] k_RomanUpper = { "Ⅰ", "Ⅱ", "Ⅲ", "Ⅳ", "Ⅴ", "Ⅵ", "Ⅶ" };
        static readonly string[] k_RomanLower = { "ⅰ", "ⅱ", "ⅲ", "ⅳ", "ⅴ", "ⅵ", "ⅶ" };

        // The harmonic function a chord plays in a key. Common practice groups the tonic area as
        // I/iii/vi, the predominant area as ii/IV, and the dominant area as V/vii.
        enum ChordFunction { None = 0, Tonic, Predominant, Dominant }

        static readonly ChordFunction[] k_DegreeFunction =
        {
            ChordFunction.Tonic,        // I
            ChordFunction.Predominant,  // ii
            ChordFunction.Tonic,        // iii
            ChordFunction.Predominant,  // IV
            ChordFunction.Dominant,     // V
            ChordFunction.Tonic,        // vi
            ChordFunction.Dominant      // vii
        };

        static readonly string[] k_FunctionNames = { "", "Tonic", "Predominant", "Dominant" };

        // The function's underline colour (the button's fill stays the lit/unlit state).
        static readonly Color[] k_FunctionColors =
        {
            Color.clear,                    // None
            new Color(0.45f, 0.68f, 0.95f), // Tonic — blue
            new Color(0.95f, 0.78f, 0.40f), // Predominant — amber
            new Color(0.95f, 0.50f, 0.45f)  // Dominant — red
        };

        // An optional color chord: a fixed-quality triad rooted on a scale degree. Shown only when
        // the diatonic triad on that degree has the gating quality, so an extra always adds something
        // the scale does not already have (a major V over a minor v, a minor iv over a major IV,
        // an augmented I or V).
        struct ExtraChord
        {
            public string label;       // bracketed, e.g. "[V]"
            public string tooltip;
            public int degree;         // scale degree: the chord's root, and the diatonic triad that gates it
            public int third;          // target triad's third, semitones above the root
            public int fifth;          // target triad's fifth, semitones above the root
            public int gateThird;      // show when the diatonic triad on 'degree' has this third...
            public int gateFifth;      // ...and this fifth
            public ChordFunction function;
        }

        static readonly ExtraChord[] k_Extras =
        {
            new ExtraChord
            {
                label = "[Ⅴ]", degree = 4, third = 4, fifth = 7, gateThird = 3, gateFifth = 7,
                function = ChordFunction.Dominant,
                tooltip = "Dominant. Major V — raise the minor v's third for a stronger pull home (harmonic-minor dominant)."
            },
            new ExtraChord
            {
                label = "[ⅳ]", degree = 3, third = 3, fifth = 7, gateThird = 4, gateFifth = 7,
                function = ChordFunction.Predominant,
                tooltip = "Predominant. Minor iv — borrow the parallel minor's subdominant (lower IV's third) for a bittersweet color."
            },
            new ExtraChord
            {
                label = "[Ⅰ+]", degree = 0, third = 4, fifth = 8, gateThird = 4, gateFifth = 7,
                function = ChordFunction.Tonic,
                tooltip = "Tonic. Augmented I — raise the tonic major's fifth."
            },
            new ExtraChord
            {
                label = "[Ⅴ+]", degree = 4, third = 4, fifth = 8, gateThird = 4, gateFifth = 7,
                function = ChordFunction.Dominant,
                tooltip = "Dominant. Augmented V — raise the dominant's fifth."
            },
        };

        static readonly Color k_Lit = new Color(0.30f, 0.52f, 0.36f);
        static readonly Color k_Unlit = new Color(0.22f, 0.22f, 0.24f);
        static readonly Color k_Accent = new Color(0.55f, 0.78f, 0.95f);
        static readonly Color k_RowTint = new Color(0.25f, 0.28f, 0.33f);

        Chord m_Chord;
        int m_Root;
        ScaleMode m_Scale = ScaleMode.Ionian;
        int m_Octave = 4;
        string m_StateKey; // store key (the chord field's path); null = no persistence

        // Raised whenever the chord's notes change, so the host can persist it.
        public event Action<Chord> changed;

        public Chord Value => m_Chord;

        readonly Button[] m_RomanButtons = new Button[k_DegreeCount];
        readonly Button[] m_ExtraButtons; // optional color chords (bracketed); shown/hidden by RefreshRoman
        readonly VisualElement m_RomanRow;
        readonly Button[] m_RowLabels = new Button[k_RowCount]; // each row's leftmost label: clicking chooses the row's octave
        readonly Button[][] m_RowButtons = new Button[k_RowCount][];
        readonly VisualElement[] m_RowContainers = new VisualElement[k_RowCount];
        readonly Label m_Readout;

        public ChordScalePicker()
        {
            style.flexDirection = FlexDirection.Column;

            // --- roman-numeral row: one toggle per diatonic triad (pentatonics: hidden), then the
            // optional color-chord extras. Each button's underline marks its harmonic function. ---
            m_RomanRow = new VisualElement { style = { flexDirection = FlexDirection.Row, marginBottom = 4f } };
            for (var d = 0; d < k_DegreeCount; d++)
            {
                var degree = d;
                var fn = k_DegreeFunction[d];
                var btn = new Button(() => ToggleRoman(degree))
                {
                    tooltip = $"{k_FunctionNames[(int)fn]} chord. Toggle this diatonic triad in the active octave (the tinted row's label chose it).",
                    style =
                    {
                        flexGrow = 1f, flexShrink = 1f, flexBasis = 0f, minWidth = 0f,
                        marginRight = 2f, height = 22f, fontSize = 10f, unityFontStyleAndWeight = FontStyle.Bold
                    }
                };
                StyleFunction(btn, fn);
                m_RomanButtons[d] = btn;
                m_RomanRow.Add(btn);
            }

            m_ExtraButtons = new Button[k_Extras.Length];
            for (var e = 0; e < k_Extras.Length; e++)
            {
                var index = e;
                var extra = k_Extras[e];
                var btn = new Button(() => ToggleExtra(index))
                {
                    text = extra.label,
                    tooltip = extra.tooltip,
                    style =
                    {
                        flexGrow = 1f, flexShrink = 1f, flexBasis = 0f, minWidth = 0f,
                        marginRight = 2f, height = 22f, fontSize = 10f, unityFontStyleAndWeight = FontStyle.Bold
                    }
                };
                StyleFunction(btn, extra.function);
                m_ExtraButtons[e] = btn;
                m_RomanRow.Add(btn);
            }
            Add(m_RomanRow);

            // --- one note row per octave, ascending: each row's leftmost label is a button
            // that chooses that octave (the tinted row, the roman-numeral triads' octave) ---
            for (var r = 0; r < k_RowCount; r++)
            {
                var row = new VisualElement { style = { flexDirection = FlexDirection.Row, marginBottom = 2f, alignItems = Align.Center } };

                // The for-loop variable is shared across iterations, so the closure gets its own copy.
                var octave = OctaveOfRow(r);
                var label = new Button(() => ChooseOctave(octave))
                {
                    tooltip = "Click to make this octave the chord's octave: the roman-numeral row above and this row's tint follow it",
                    style =
                    {
                        width = 22f, flexShrink = 0f, height = 18f,
                        marginRight = 2f, paddingLeft = 2f, marginLeft = 0f,
                        unityFontStyleAndWeight = FontStyle.Bold, fontSize = 9f,
                        backgroundColor = Color.clear,
                        borderTopWidth = 0f, borderBottomWidth = 0f,
                        borderLeftWidth = 0f, borderRightWidth = 0f,
                        unityTextAlign = TextAnchor.MiddleLeft
                    }
                };
                m_RowLabels[r] = label;
                row.Add(label);

                m_RowButtons[r] = new Button[k_DegreeCount];
                for (var d = 0; d < k_DegreeCount; d++)
                {
                    var rowIndex = r;
                    var degree = d;
                    var btn = new Button(() => ToggleRowNote(rowIndex, degree))
                    {
                        style =
                        {
                            flexGrow = 1f, flexShrink = 1f, flexBasis = 0f, minWidth = 0f,
                            marginRight = 2f, height = 18f, fontSize = 9f
                        }
                    };
                    m_RowButtons[r][d] = btn;
                    row.Add(btn);
                }

                m_RowContainers[r] = row;
                Add(row);
            }

            // --- readout ---
            m_Readout = new Label
            {
                style =
                {
                    marginTop = 6f,
                    whiteSpace = WhiteSpace.Normal,
                    unityFontStyleAndWeight = FontStyle.Italic,
                    fontSize = 9f
                }
            };
            Add(m_Readout);

            RefreshRoman();
            RefreshRows();
            RefreshReadout();
        }

        // The instrument's global key, handed in by the host (the picker window re-reads it as
        // the key card changes).
        public void SetKey(int root, ScaleMode scale)
        {
            root = Mathf.Clamp(root, 0, 11);
            if (root == m_Root && scale == m_Scale) return;
            m_Root = root;
            m_Scale = scale;
            RefreshRoman();
            RefreshRows();
        }

        // Seed the picker's octave context and remember it under 'stateKey' (the chord field's path).
        public void SetState(int octave, string stateKey)
        {
            m_Octave = Mathf.Clamp(octave, k_MinOctave, k_MaxOctave);
            m_StateKey = stateKey;

            RefreshRoman();
            RefreshRows();
            RefreshReadout();
        }

        public void SetValue(Chord chord)
        {
            m_Chord = chord;
            RefreshRoman();
            RefreshRows();
            RefreshReadout();
        }

        void PersistState()
        {
            ChordPickerStore.Set(m_StateKey, new ChordPickerStore.State { root = m_Root, scale = m_Scale, octave = m_Octave });
        }

        // The row's octave: row 0 is the lowest octave (0), the last row the highest (8).
        int OctaveOfRow(int row) => k_MinOctave + row;

        // A row label's click: that octave becomes the picker's active one.
        void ChooseOctave(int octave)
        {
            if (octave < k_MinOctave || octave > k_MaxOctave) return;
            m_Octave = octave;
            PersistState();
            RefreshRoman();
            RefreshRows();
        }

        void ToggleRowNote(int row, int degree)
        {
            var notes = MusicTheory.GetScaleNotes(m_Root, MusicTheory.StepsOf(m_Scale), OctaveOfRow(row));
            if (degree >= notes.Length) return;
            var midi = notes[degree];
            if (midi < 0 || midi > 127) return; // outside the MIDI range: the button is hidden anyway
            ToggleNote(midi);
        }

        void ToggleNote(int midi)
        {
            m_Chord.Toggle(midi, 100);
            changed?.Invoke(m_Chord);
            RefreshRoman();
            RefreshRows();
            RefreshReadout();
        }

        // Toggle a whole triad: remove all three if they are present, otherwise add the missing ones.
        void ToggleTriad(int[] triad)
        {
            var allPresent = true;
            foreach (var n in triad)
                if (!m_Chord.Contains(n)) { allPresent = false; break; }

            foreach (var n in triad)
            {
                if (n < 0 || n > 127) continue; // above the MIDI range (the top octave's edges)
                var have = m_Chord.Contains(n);
                if (allPresent && have) m_Chord.Toggle(n, 100);        // remove
                else if (!allPresent && !have) m_Chord.Toggle(n, 100); // add (no-ops when full)
            }

            changed?.Invoke(m_Chord);
            RefreshRoman();
            RefreshRows();
            RefreshReadout();
        }

        void ToggleRoman(int degree)
        {
            var notes = MusicTheory.GetScaleNotes(m_Root, MusicTheory.StepsOf(m_Scale), m_Octave);
            ToggleTriad(MusicTheory.GetTriadNotes(degree, notes));
        }

        // An optional color chord: a fixed-quality triad rooted on its degree's scale note.
        void ToggleExtra(int index)
        {
            var extra = k_Extras[index];
            var notes = MusicTheory.GetScaleNotes(m_Root, MusicTheory.StepsOf(m_Scale), m_Octave);
            var root = notes[extra.degree];
            ToggleTriad(new[] { root, root + extra.third, root + extra.fifth });
        }

        void RefreshRoman()
        {
            var diatonic = (int)m_Scale < 6; // the six modes have seven notes; the pentatonics have five
            m_RomanRow.style.display = diatonic ? DisplayStyle.Flex : DisplayStyle.None;
            if (!diatonic) return;

            var notes = MusicTheory.GetScaleNotes(m_Root, MusicTheory.StepsOf(m_Scale), m_Octave);
            for (var d = 0; d < k_DegreeCount; d++)
            {
                var triad = MusicTheory.GetTriadNotes(d, notes);
                var btn = m_RomanButtons[d];
                btn.text = RomanLabel(d, triad);
                SetLit(btn, m_Chord.Contains(triad[0]) && m_Chord.Contains(triad[1]) && m_Chord.Contains(triad[2]));
            }

            // An extra shows only while its gate matches the diatonic triad on its degree, so it
            // always offers a quality the scale does not already have.
            for (var e = 0; e < k_Extras.Length; e++)
            {
                var extra = k_Extras[e];
                var btn = m_ExtraButtons[e];
                var gate = MusicTheory.GetTriadNotes(extra.degree, notes);
                var show = (gate[1] - gate[0]) == extra.gateThird && (gate[2] - gate[0]) == extra.gateFifth;
                btn.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
                if (!show) continue;
                var root = notes[extra.degree];
                SetLit(btn, m_Chord.Contains(root) && m_Chord.Contains(root + extra.third) && m_Chord.Contains(root + extra.fifth));
            }
        }

        void RefreshRows()
        {
            var steps = MusicTheory.StepsOf(m_Scale);
            for (var r = 0; r < k_RowCount; r++)
            {
                var octave = OctaveOfRow(r);
                var notes = MusicTheory.GetScaleNotes(m_Root, steps, octave);
                var chosen = octave == m_Octave;

                m_RowLabels[r].text = MusicTheory.NoteNames[m_Root] + octave;
                m_RowLabels[r].style.color = chosen ? k_Accent : Color.white;
                m_RowContainers[r].style.backgroundColor = chosen ? k_RowTint : Color.clear;
                for (var d = 0; d < k_DegreeCount; d++)
                {
                    var btn = m_RowButtons[r][d];
                    // A pentatonic's row shows its five notes and blanks the last two slots
                    // (the grid stays aligned across scales): notes.Length is 5 there.
                    if (d < notes.Length && notes[d] <= 127)
                    {
                        var midi = notes[d];
                        btn.style.display = DisplayStyle.Flex;
                        btn.text = ShortName(midi);
                        btn.tooltip = MusicTheory.NoteName(midi);
                        SetLit(btn, m_Chord.Contains(midi));
                    }
                    else
                    {
                        btn.style.display = DisplayStyle.None; // above the MIDI range, or a pentatonic's blank slot
                    }
                }
            }
        }

        void RefreshReadout()
        {
            var sb = new StringBuilder($"Chord ({m_Chord.Count}/{Chord.Capacity}):  ");
            var any = false;
            for (var i = 0; i < Chord.Capacity; i++)
            {
                if (!m_Chord.TryGet(i, out var note, out _)) continue;
                if (any) sb.Append(", ");
                sb.Append(MusicTheory.NoteName(note));
                any = true;
            }
            if (!any) sb.Append("empty");
            m_Readout.text = sb.ToString();
        }

        static void SetLit(Button btn, bool lit) => btn.style.backgroundColor = lit ? k_Lit : k_Unlit;

        // The chord's harmonic function: a coloured underline (the fill stays the lit/unlit state).
        static void StyleFunction(Button btn, ChordFunction fn)
        {
            btn.style.borderTopWidth = btn.style.borderLeftWidth = btn.style.borderRightWidth = 0f;
            btn.style.borderBottomWidth = 3f;
            btn.style.borderBottomColor = k_FunctionColors[(int)fn];
        }

        // The triad's roman numeral as a single unicode glyph, marked by its quality: major
        // uppercase, minor lowercase, diminished lowercase + degree sign, augmented uppercase + plus.
        static string RomanLabel(int degree, int[] triad)
        {
            var third = triad[1] - triad[0];
            var fifth = triad[2] - triad[0];
            if (third == 3 && fifth == 6) return k_RomanLower[degree] + "\u00B0"; // diminished
            if (third == 4 && fifth == 8) return k_RomanUpper[degree] + "+";       // augmented
            if (third == 3) return k_RomanLower[degree];                           // minor
            return k_RomanUpper[degree];                                           // major
        }

        static string ShortName(int midi) => MusicTheory.NoteNames[((midi % 12) + 12) % 12];
    }
}
