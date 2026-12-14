using System;
using System.Linq;
using Dffrnt.AudioKore.Notes;
using Scale = Dffrnt.AudioKore.Sources.Scale;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Experiment: edit a Chord (8 packed MIDI notes) with a single circle-of-fifths.
    //
    // The circle is pitch-class only (12 wedges) and can't express octave, so a vertical
    // octave strip on the left carries the second dimension:
    //   - each octave toggle LIGHTS if the chord has any note in that octave (occupancy)
    //   - exactly one is the "edit" octave, where circle clicks land
    //
    // The circle is display + note-toggling: root/scale are picked via dropdowns (no
    // click conflict), and the neighbourhood (tonic / sisters / cousins / in-scale) is
    // highlighted for authoring. Clicking a note circle toggles that pitch class in the edit
    // octave; note circles show selected (this octave) vs other-octave.
    public class ChordCircleEditor : VisualElement
    {
        const int k_MinOctave = 0;
        const int k_MaxOctave = 9;

        Chord m_Chord;
        int m_EditOctave = 4;

        // Root + scale are stored in the chord itself (authoring context that persists
        // with it). These accessors keep the rest of the editor unchanged.
        int m_Root
        {
            get => m_Chord.root;
            set => m_Chord.root = (byte)((value % 12 + 12) % 12);
        }
        Scale m_Scale
        {
            get => m_Chord.scale;
            set => m_Chord.scale = value;
        }

        readonly CircleOfFifthsPicker m_Circle;
        readonly VisualElement m_OctaveStrip;
        readonly Button[] m_OctaveButtons = new Button[k_MaxOctave - k_MinOctave + 1];
        readonly Label m_Debug;
        readonly PopupField<string> m_RootField;
        readonly EnumField m_ScaleField;

        // Raised whenever the chord changes so the host can persist it.
        public event Action<Chord> changed;

        public Chord Value => m_Chord;

        public ChordCircleEditor()
        {
            style.flexDirection = FlexDirection.Column;

            // Root + scale row. These persist in the chord, so edits fire 'changed'.
            var keyRow = new VisualElement { style = { flexDirection = FlexDirection.Row, marginBottom = 4f } };
            m_RootField = new PopupField<string>("Key", MusicTheory.NoteNames.ToList(), m_Root);
            m_RootField.style.flexGrow = 1f;
            m_RootField.RegisterValueChangedCallback(evt =>
            {
                m_Root = Array.IndexOf(MusicTheory.NoteNames, evt.newValue);
                changed?.Invoke(m_Chord);
                RefreshCircle();
            });
            keyRow.Add(m_RootField);

            m_ScaleField = new EnumField(m_Scale) { style = { width = 90f } };
            m_ScaleField.RegisterValueChangedCallback(evt =>
            {
                m_Scale = (Scale)evt.newValue;
                changed?.Invoke(m_Chord);
                RefreshCircle();
            });
            keyRow.Add(m_ScaleField);
            Add(keyRow);

            // Body: octave strip (left) + circle (right).
            var body = new VisualElement { style = { flexDirection = FlexDirection.Row } };

            m_OctaveStrip = new VisualElement { style = { flexDirection = FlexDirection.ColumnReverse, marginRight = 6f, width = 54f } };
            for (var oct = k_MinOctave; oct <= k_MaxOctave; oct++)
            {
                var o = oct;
                var btn = new Button(() => { m_EditOctave = o; RefreshOctaveStrip(); RefreshCircle(); })
                {
                    text = $"C{o}",
                    style = { height = 22f, marginTop = 1f, marginBottom = 1f }
                };
                m_OctaveButtons[oct - k_MinOctave] = btn;
                m_OctaveStrip.Add(btn);
            }
            body.Add(m_OctaveStrip);

            m_Circle = new CircleOfFifthsPicker { style = { flexGrow = 1f, height = 260f } };
            // Pentatonic note circles are double-bordered; wedges keep their note-name labels.
            m_Circle.SetWedgeLabels(CircleOfFifthsPicker.OuterRing, MusicTheory.OuterLabels());
            m_Circle.SetWedgeLabels(CircleOfFifthsPicker.InnerRing, MusicTheory.InnerLabels());
            m_Circle.notePicked += TogglePitchClass;
            m_Circle.wedgePicked += ToggleWedgeChord;
            body.Add(m_Circle);

            Add(body);

            // Debug readout: the chord's notes as a string.
            m_Debug = new Label
            {
                style =
                {
                    marginTop = 4f,
                    whiteSpace = WhiteSpace.Normal,
                    unityFontStyleAndWeight = FontStyle.Italic,
                    fontSize = 10f
                }
            };
            Add(m_Debug);

            RefreshOctaveStrip();
            RefreshCircle();
            RefreshDebug();
        }

        static string NoteName(int midi) =>
            MusicTheory.NoteNames[((midi % 12) + 12) % 12] + (midi / 12 - 1);

        void RefreshDebug()
        {
            var sb = new System.Text.StringBuilder($"[{m_Chord.Count}/{Chord.Capacity}] ");
            var any = false;
            for (var i = 0; i < Chord.Capacity; i++)
            {
                if (!m_Chord.TryGet(i, out var note, out _)) continue;
                if (any) sb.Append(", ");
                sb.Append($"{NoteName(note)}={note}");
                any = true;
            }
            if (!any) sb.Append("empty");
            m_Debug.text = sb.ToString();
        }

        public void SetValue(Chord chord)
        {
            m_Chord = chord;
            // Reflect the chord's stored key context in the dropdowns.
            m_RootField?.SetValueWithoutNotify(MusicTheory.NoteNames[m_Root]);
            m_ScaleField?.SetValueWithoutNotify(m_Scale);
            RefreshOctaveStrip();
            RefreshCircle();
            RefreshDebug();
        }

        int PitchClassToMidi(int pc) => (m_EditOctave + 1) * 12 + (((pc % 12) + 12) % 12);
        static int OctaveOf(int midi) => midi / 12 - 1;
        static int PitchClassOf(int midi) => ((midi % 12) + 12) % 12;

        void TogglePitchClass(int pc)
        {
            var midi = PitchClassToMidi(pc);
            // Default velocity 100; Toggle no-ops if the chord is full.
            m_Chord.Toggle(midi, 100);
            changed?.Invoke(m_Chord);

            RefreshOctaveStrip();
            RefreshCircle();
            RefreshDebug();
        }

        // The triad a wedge represents: outer ring = major triad, inner ring = minor
        // triad, rooted at that wedge's pitch class. Returned as pitch classes.
        static int[] WedgeTriad(int ring, int wedge)
        {
            var root = ring == CircleOfFifthsPicker.OuterRing
                ? MusicTheory.OuterPitchClass(wedge)
                : MusicTheory.InnerPitchClass(wedge);
            return ring == CircleOfFifthsPicker.OuterRing
                ? MusicTheory.MajorTriad(root)
                : MusicTheory.MinorTriad(root);
        }

        bool WedgeChordPresent(int ring, int wedge)
        {
            foreach (var pcRaw in WedgeTriad(ring, wedge))
                if (!m_Chord.Contains(PitchClassToMidi(pcRaw))) return false;
            return true;
        }

        // Click a wedge to set its whole chord: add the triad's notes in the edit
        // octave, or remove them all if they're already present (toggle-per-chord).
        void ToggleWedgeChord(int ring, int wedge)
        {
            var triad = WedgeTriad(ring, wedge);
            var allPresent = WedgeChordPresent(ring, wedge);

            foreach (var pcRaw in triad)
            {
                var midi = PitchClassToMidi(pcRaw);
                var have = m_Chord.Contains(midi);
                if (allPresent && have) m_Chord.Toggle(midi, 100);        // remove
                else if (!allPresent && !have) m_Chord.Toggle(midi, 100); // add (Toggle no-ops if full)
            }

            changed?.Invoke(m_Chord);
            RefreshOctaveStrip();
            RefreshCircle();
            RefreshDebug();
        }

        void RefreshOctaveStrip()
        {
            for (var oct = k_MinOctave; oct <= k_MaxOctave; oct++)
            {
                var btn = m_OctaveButtons[oct - k_MinOctave];
                var occupied = OctaveOccupied(oct);
                var isEdit = oct == m_EditOctave;

                // Border marks the edit octave; fill marks occupancy.
                btn.style.borderTopWidth = btn.style.borderBottomWidth =
                    btn.style.borderLeftWidth = btn.style.borderRightWidth = isEdit ? 2f : 0f;
                var accent = new Color(0.55f, 0.78f, 0.95f);
                btn.style.borderTopColor = btn.style.borderBottomColor =
                    btn.style.borderLeftColor = btn.style.borderRightColor = accent;
                btn.style.backgroundColor = occupied
                    ? new Color(0.28f, 0.40f, 0.30f)
                    : new Color(0.22f, 0.22f, 0.24f);
            }
        }

        bool OctaveOccupied(int oct)
        {
            for (var i = 0; i < Chord.Capacity; i++)
                if (m_Chord.TryGet(i, out var n, out _) && OctaveOf(n) == oct) return true;
            return false;
        }

        // Paint the chord state + scale/harmony context on the circle, as distinct layers:
        //  - outer note circles: all 12 shown; the 5 pentatonic ones are double-bordered
        //  - outer wedges: in-scale notes get the green scale-tint fill (the palette)
        //  - neighbourhood outlines: the go-to chords around the tonic --
        //      tonic + sisters (IV, V) outlined on the OUTER ring,
        //      cousins (relative minors) outlined on the INNER ring
        //  - chord notes: selected (edit octave) / highlighted (another octave)
        void RefreshCircle()
        {
            m_Circle.ClearScaleTint();
            m_Circle.ClearAvailable();
            m_Circle.ClearNoteHighlights();
            m_Circle.ClearNotePentatonic();
            m_Circle.ClearNoteInAnyOctave();
            m_Circle.ShowAllNotes();

            // Pentatonic set for the current scale -> inner-border colour on those notes.
            var pentatonic = m_Scale == Scale.Minor
                ? MusicTheory.MinorPentatonic(m_Root)
                : MusicTheory.MajorPentatonic(m_Root);

            // Note fill        = selected in the edit octave.
            // Note outer border = selected in ANY octave (part of the chord somewhere).
            // Note inner border = pentatonic membership (set below).
            for (var pc = 0; pc < 12; pc++)
            {
                var wedge = MusicTheory.OuterToWedge(pc);

                var inEditOctave = m_Chord.Contains(PitchClassToMidi(pc));
                var inAnyOctave = ChordContainsPitchClass(pc);

                m_Circle.SetNoteSelected(wedge, inEditOctave);
                m_Circle.SetNoteInAnyOctave(wedge, inAnyOctave);

                // Scale context: in-scale outer wedges get the distinct tint fill.
                if (MusicTheory.InScale(pc, m_Root, m_Scale))
                    m_Circle.SetScaleTint(CircleOfFifthsPicker.OuterRing, wedge, true);
            }

            // Pentatonic notes get the coloured inner border.
            foreach (var pc in pentatonic)
                m_Circle.SetNotePentatonic(MusicTheory.OuterToWedge(pc), true);

            // Wedge Selected = its whole triad is present in the edit octave.
            for (var wedge = 0; wedge < 12; wedge++)
            {
                m_Circle.SetSelected(CircleOfFifthsPicker.OuterRing, wedge,
                    WedgeChordPresent(CircleOfFifthsPicker.OuterRing, wedge));
                m_Circle.SetSelected(CircleOfFifthsPicker.InnerRing, wedge,
                    WedgeChordPresent(CircleOfFifthsPicker.InnerRing, wedge));
            }

            // Harmonic neighbourhood: the sister/cousin chords around the tonic.
            //   outer tonic          = the key chord (I)
            //   inner tonic (middle) = the relative minor (vi)
            //   sisters (outer ±1)   = IV and V
            //   cousins (inner ±1)   = the relative minors of IV and V (ii, iii)
            var hood = MusicTheory.Neighbourhood(m_Root);
            m_Circle.SetAvailable(CircleOfFifthsPicker.OuterRing, hood.tonicWedge, true);
            m_Circle.SetAvailable(CircleOfFifthsPicker.InnerRing, hood.tonicWedge, true);
            foreach (var w in hood.sisterOuter) m_Circle.SetAvailable(CircleOfFifthsPicker.OuterRing, w, true);
            foreach (var w in hood.cousinInner) m_Circle.SetAvailable(CircleOfFifthsPicker.InnerRing, w, true);
        }

        bool ChordContainsPitchClass(int pc)
        {
            for (var i = 0; i < Chord.Capacity; i++)
                if (m_Chord.TryGet(i, out var n, out _) && PitchClassOf(n) == pc) return true;
            return false;
        }
    }
}
