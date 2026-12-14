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
    // Custom editor for a PatternLibrary asset. Authoring model: a compact row of step
    // buttons (one per step) + a per-step editor for the selected step. Notes are picked
    // on a circle-of-fifths (pitch class) plus an octave selector; velocity/gate/prob
    // are per-step. A step can hold up to 8 notes (a chord).
    [CustomEditor(typeof(PatternLibrary))]
    public class PatternLibraryEditor : UnityEditor.Editor
    {
        PatternLibrary m_Library;
        int m_Selected = -1; // selected pattern
        int m_Step = 0;      // focused step within the pattern
        int m_Octave = 4;    // working octave for the circle picker (C4 = MIDI 60)

        VisualElement m_Root;
        PopupField<string> m_Picker;
        VisualElement m_Body;     // rebuilt when the pattern changes
        VisualElement m_LaneHost; // step buttons
        VisualElement m_StepHost; // per-step editor

        CircleOfFifthsPicker m_Circle;
        Slider m_Velocity, m_Gate, m_Probability;

        public override VisualElement CreateInspectorGUI()
        {
            m_Library = (PatternLibrary)target;
            m_Root = new VisualElement();

            if (m_Library.patterns.Count > 0) m_Selected = 0;

            BuildPatternPicker();
            m_Body = new VisualElement { style = { marginTop = 6f } };
            m_Root.Add(m_Body);
            RebuildBody();

            return m_Root;
        }

        // ------------------------------------------------------------------ pattern picker

        void BuildPatternPicker()
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, marginBottom = 4f } };

            var names = PatternNames();
            m_Picker = new PopupField<string>("Pattern", names, ClampIndex(m_Selected, names.Count));
            m_Picker.style.flexGrow = 1f;
            m_Picker.RegisterValueChangedCallback(evt =>
            {
                m_Selected = names.IndexOf(evt.newValue);
                m_Step = 0;
                RebuildBody();
            });
            row.Add(m_Picker);

            row.Add(new Button(AddPattern) { text = "+", style = { width = 24f } });
            row.Add(new Button(RemovePattern) { text = "-", style = { width = 24f } });
            m_Root.Add(row);
        }

        List<string> PatternNames()
        {
            var names = m_Library.patterns.Select(p => p != null ? p.name : "<null>").ToList();
            if (names.Count == 0) names.Add("<none>");
            return names;
        }

        static int ClampIndex(int i, int count) => count == 0 ? 0 : Mathf.Clamp(i, 0, count - 1);

        void RefreshPicker()
        {
            var names = PatternNames();
            m_Picker.choices = names;
            m_Picker.SetValueWithoutNotify(names[ClampIndex(m_Selected, names.Count)]);
        }

        void AddPattern()
        {
            Undo.RecordObject(m_Library, "Add Pattern");
            m_Library.patterns.Add(new PatternLibrary.NamedPattern
            {
                name = $"Pattern {m_Library.patterns.Count + 1}",
                direction = StepDirection.Forward,
                steps = NewSteps(8)
            });
            m_Selected = m_Library.patterns.Count - 1;
            m_Step = 0;
            EditorUtility.SetDirty(m_Library);
            RefreshPicker();
            RebuildBody();
        }

        void RemovePattern()
        {
            if (m_Selected < 0 || m_Selected >= m_Library.patterns.Count) return;
            Undo.RecordObject(m_Library, "Remove Pattern");
            m_Library.patterns.RemoveAt(m_Selected);
            m_Selected = Mathf.Min(m_Selected, m_Library.patterns.Count - 1);
            m_Step = 0;
            EditorUtility.SetDirty(m_Library);
            RefreshPicker();
            RebuildBody();
        }

        static PatternSequencer.Step[] NewSteps(int n)
        {
            var s = new PatternSequencer.Step[n];
            for (var i = 0; i < n; i++) s[i] = PatternSequencer.Step.Rest;
            return s;
        }

        PatternLibrary.NamedPattern Current =>
            m_Selected >= 0 && m_Selected < m_Library.patterns.Count ? m_Library.patterns[m_Selected] : null;

        // ------------------------------------------------------------------ body

        void RebuildBody()
        {
            m_Body.Clear();
            var pattern = Current;
            if (pattern == null)
            {
                m_Body.Add(new Label("No pattern selected. Use + to add one."));
                return;
            }

            var nameField = new TextField("Name") { value = pattern.name };
            nameField.RegisterValueChangedCallback(evt =>
            {
                Undo.RecordObject(m_Library, "Rename Pattern");
                pattern.name = evt.newValue;
                EditorUtility.SetDirty(m_Library);
                RefreshPicker();
            });
            m_Body.Add(nameField);

            var length = Mathf.Clamp((pattern.steps ?? System.Array.Empty<PatternSequencer.Step>()).Length, 1, PatternSequencer.MaxSteps);
            var lengthSlider = new SliderInt("Length (steps)", 1, PatternSequencer.MaxSteps) { value = length };
            lengthSlider.RegisterValueChangedCallback(evt => ResizePattern(evt.newValue));
            m_Body.Add(lengthSlider);

            var dir = new EnumField("Direction", pattern.direction);
            dir.RegisterValueChangedCallback(evt =>
            {
                Undo.RecordObject(m_Library, "Change Direction");
                pattern.direction = (StepDirection)evt.newValue;
                EditorUtility.SetDirty(m_Library);
            });
            m_Body.Add(dir);

            // Key (root + scale). Editor guidance only: highlights in-scale notes and
            // the tonic on the circle. Does not transpose or constrain stored notes.
            var keyRow = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            var rootField = new PopupField<string>("Key", MusicTheory.NoteNames.ToList(), pattern.root);
            rootField.style.flexGrow = 1f;
            rootField.RegisterValueChangedCallback(evt =>
            {
                Undo.RecordObject(m_Library, "Change Root");
                pattern.root = System.Array.IndexOf(MusicTheory.NoteNames, evt.newValue);
                EditorUtility.SetDirty(m_Library);
                RefreshCircle();
            });
            keyRow.Add(rootField);

            var scaleField = new EnumField(pattern.scale) { style = { width = 90f } };
            scaleField.RegisterValueChangedCallback(evt =>
            {
                Undo.RecordObject(m_Library, "Change Scale");
                pattern.scale = (Sources.Scale)evt.newValue;
                EditorUtility.SetDirty(m_Library);
                RefreshCircle();
            });
            keyRow.Add(scaleField);
            m_Body.Add(keyRow);

            m_LaneHost = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, marginTop = 6f } };
            m_Body.Add(m_LaneHost);
            RebuildLane();

            m_StepHost = new VisualElement { style = { marginTop = 8f } };
            m_Body.Add(m_StepHost);
            RebuildStepEditor();
        }

        // ------------------------------------------------------------------ step lane

        void RebuildLane()
        {
            m_LaneHost.Clear();
            var pattern = Current;
            var steps = pattern.steps;

            for (var i = 0; i < steps.Length; i++)
            {
                var idx = i;
                var step = steps[i];
                var btn = new Button(() => { m_Step = idx; RebuildStepEditor(); RefreshLaneHighlight(); })
                {
                    text = StepSummary(step),
                    style =
                    {
                        width = 44f, height = 40f, marginRight = 2f, marginBottom = 2f,
                        whiteSpace = WhiteSpace.Normal, fontSize = 9f
                    }
                };
                StyleLaneButton(btn, i == m_Step, step.NoteCount > 0);
                m_LaneHost.Add(btn);
            }
        }

        void RefreshLaneHighlight()
        {
            var steps = Current.steps;
            for (var i = 0; i < m_LaneHost.childCount && i < steps.Length; i++)
                StyleLaneButton((Button)m_LaneHost[i], i == m_Step, steps[i].NoteCount > 0);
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

        static string StepSummary(in PatternSequencer.Step step)
        {
            var sb = new StringBuilder();
            var count = 0;
            for (var slot = 0; slot < PatternSequencer.MaxNotesPerStep; slot++)
            {
                var note = step.NoteAt(slot);
                if (note < 0) continue;
                if (count > 0) sb.Append(' ');
                sb.Append(NoteLabel(note));
                if (++count >= 3) { sb.Append('+'); break; }
            }
            return count == 0 ? "·" : sb.ToString();
        }

        static string NoteLabel(int midi) => MusicTheory.NoteNames[((midi % 12) + 12) % 12] + (midi / 12 - 1);

        // ------------------------------------------------------------------ per-step editor (circle + sliders)

        void RebuildStepEditor()
        {
            m_StepHost.Clear();
            var pattern = Current;
            if (pattern == null || m_Step < 0 || m_Step >= pattern.steps.Length) return;

            m_StepHost.Add(new Label($"Step {m_Step + 1}") { style = { unityFontStyleAndWeight = FontStyle.Bold } });

            // Octave selector for the circle (pitch-class picker needs an octave).
            var octRow = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            octRow.Add(new Label("Octave") { style = { width = 60f } });
            octRow.Add(new Button(() => ShiftOctave(-1)) { text = "<", style = { width = 24f } });
            var octLabel = new Label(m_Octave.ToString()) { style = { width = 24f, unityTextAlign = TextAnchor.MiddleCenter } };
            octRow.Add(octLabel);
            octRow.Add(new Button(() => ShiftOctave(1)) { text = ">", style = { width = 24f } });
            m_StepHost.Add(octRow);
            m_OctaveLabel = octLabel;

            m_Circle = new CircleOfFifthsPicker { style = { height = 240f } };
            m_Circle.SetNoteLabels(MusicTheory.OuterLabels());
            m_Circle.SetWedgeLabels(CircleOfFifthsPicker.OuterRing, MusicTheory.OuterLabels());
            m_Circle.SetWedgeLabels(CircleOfFifthsPicker.InnerRing, MusicTheory.InnerLabels());
            m_Circle.notePicked += TogglePitchClass;         // outer note circles
            m_Circle.wedgePicked += (ring, wedge) => TogglePitchClass(
                ring == CircleOfFifthsPicker.OuterRing ? MusicTheory.OuterPitchClass(wedge) : MusicTheory.InnerPitchClass(wedge));
            m_StepHost.Add(m_Circle);
            RefreshCircle();

            m_Velocity = new Slider("Velocity", 0f, 1f);
            m_Velocity.RegisterValueChangedCallback(evt => EditStep(s => SetAllVelocities(ref s, evt.newValue)));
            m_StepHost.Add(m_Velocity);

            m_Gate = new Slider("Gate", 0f, 1f);
            m_Gate.RegisterValueChangedCallback(evt => EditStep(s => { s.gate = evt.newValue; return s; }));
            m_StepHost.Add(m_Gate);

            m_Probability = new Slider("Probability", 0f, 1f);
            m_Probability.RegisterValueChangedCallback(evt => EditStep(s => { s.probability = evt.newValue; return s; }));
            m_StepHost.Add(m_Probability);

            SyncSliders();
        }

        Label m_OctaveLabel;

        void ShiftOctave(int delta)
        {
            m_Octave = Mathf.Clamp(m_Octave + delta, 0, 9);
            if (m_OctaveLabel != null) m_OctaveLabel.text = m_Octave.ToString();
            RefreshCircle();
        }

        int PitchClassToMidi(int pitchClass) => (m_Octave + 1) * 12 + (((pitchClass % 12) + 12) % 12);

        void TogglePitchClass(int pitchClass)
        {
            var midi = PitchClassToMidi(pitchClass);
            var pattern = Current;
            Undo.RecordObject(m_Library, "Toggle Note");
            var step = pattern.steps[m_Step];

            if (StepContainsNote(step, midi)) RemoveNote(ref step, midi);
            else AddNote(ref step, midi);

            pattern.steps[m_Step] = step;
            EditorUtility.SetDirty(m_Library);

            RefreshCircle();
            RebuildLane();
            SyncSliders();
        }

        // Reflect both the step's notes and the pattern's key on the circle:
        //  - note selected  = pitch class present in this step at the working octave
        //  - note highlighted = present in this step in another octave
        //  - wedge available (ring outline) = pitch class is in the pattern's scale
        //  - wedge selected = present this octave (fills the wedge)
        // The tonic gets both rings marked available so the key root reads at a glance.
        void RefreshCircle()
        {
            var pattern = Current;
            var step = pattern.steps[m_Step];
            m_Circle.ClearAvailable();
            m_Circle.ClearNoteHighlights();

            for (var pc = 0; pc < 12; pc++)
            {
                var wedge = MusicTheory.OuterToWedge(pc);
                var inThisOctave = StepContainsNote(step, PitchClassToMidi(pc));
                var inScale = MusicTheory.InScale(pc, pattern.root, pattern.scale);

                m_Circle.SetNoteSelected(wedge, inThisOctave);
                m_Circle.SetSelected(CircleOfFifthsPicker.OuterRing, wedge, inThisOctave);
                m_Circle.SetNoteHighlighted(wedge, !inThisOctave && StepContainsPitchClass(step, pc));

                // In-scale notes get the "available" outline on the outer ring.
                m_Circle.SetAvailable(CircleOfFifthsPicker.OuterRing, wedge, inScale);
            }

            // Mark the tonic wedge on both rings so the key root stands out.
            var tonicWedge = MusicTheory.OuterToWedge(pattern.root);
            m_Circle.SetAvailable(CircleOfFifthsPicker.InnerRing, tonicWedge, true);
        }

        static bool StepContainsNote(in PatternSequencer.Step step, int midi)
        {
            for (var slot = 0; slot < PatternSequencer.MaxNotesPerStep; slot++)
                if (step.NoteAt(slot) == midi) return true;
            return false;
        }

        static bool StepContainsPitchClass(in PatternSequencer.Step step, int pc)
        {
            for (var slot = 0; slot < PatternSequencer.MaxNotesPerStep; slot++)
            {
                var n = step.NoteAt(slot);
                if (n >= 0 && (((n % 12) + 12) % 12) == pc) return true;
            }
            return false;
        }

        static void AddNote(ref PatternSequencer.Step step, int midi)
        {
            var vel = FirstVelocity(step);
            if (step.gate <= 0f) step.gate = 0.9f;
            if (step.probability <= 0f) step.probability = 1f;
            for (var slot = 0; slot < PatternSequencer.MaxNotesPerStep; slot++)
                if (step.NoteAt(slot) < 0) { step.SetNote(slot, midi, vel); return; }
        }

        static void RemoveNote(ref PatternSequencer.Step step, int midi)
        {
            for (var slot = 0; slot < PatternSequencer.MaxNotesPerStep; slot++)
                if (step.NoteAt(slot) == midi) { step.SetNote(slot, -1); return; }
        }

        static float FirstVelocity(in PatternSequencer.Step step)
        {
            for (var slot = 0; slot < PatternSequencer.MaxNotesPerStep; slot++)
                if (step.NoteAt(slot) >= 0) return step.VelocityAt(slot);
            return 1f;
        }

        static PatternSequencer.Step SetAllVelocities(ref PatternSequencer.Step step, float velocity)
        {
            for (var slot = 0; slot < PatternSequencer.MaxNotesPerStep; slot++)
                if (step.NoteAt(slot) >= 0) step.SetNote(slot, step.NoteAt(slot), velocity);
            return step;
        }

        void SyncSliders()
        {
            var step = Current.steps[m_Step];
            m_Velocity?.SetValueWithoutNotify(FirstVelocity(step));
            m_Gate?.SetValueWithoutNotify(step.gate);
            m_Probability?.SetValueWithoutNotify(step.probability);
        }

        void EditStep(System.Func<PatternSequencer.Step, PatternSequencer.Step> edit)
        {
            var pattern = Current;
            if (pattern == null || m_Step < 0 || m_Step >= pattern.steps.Length) return;
            Undo.RecordObject(m_Library, "Edit Step");
            pattern.steps[m_Step] = edit(pattern.steps[m_Step]);
            EditorUtility.SetDirty(m_Library);
        }

        void ResizePattern(int newLength)
        {
            var pattern = Current;
            if (pattern == null) return;
            Undo.RecordObject(m_Library, "Resize Pattern");
            var old = pattern.steps ?? System.Array.Empty<PatternSequencer.Step>();
            var next = new PatternSequencer.Step[newLength];
            for (var i = 0; i < newLength; i++)
                next[i] = i < old.Length ? old[i] : PatternSequencer.Step.Rest;
            pattern.steps = next;
            m_Step = Mathf.Min(m_Step, newLength - 1);
            EditorUtility.SetDirty(m_Library);
            // Rebuild only the dependent parts: the length slider itself must survive,
            // or a drag would lose its captured pointer.
            RebuildLane();
            RefreshLaneHighlight();
            RebuildStepEditor();
            SyncSliders();
            RefreshCircle();
        }
    }
}
