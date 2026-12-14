using Dffrnt.AudioKore.Dsp;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Compact card drawers for the effect nodes, in the same style as LfoParamsDrawer (see ParamsCard).

    [CustomPropertyDrawer(typeof(LowCut.Params))]
    public class LowCutParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Olive, out var header, out _);
            ParamsCard.Fill(header, ParamsCard.Field(property, nameof(LowCut.Params.cutoffHz), "🎚"));
            return root;
        }
    }

    // Crossover: the two 3-way corner frequencies, each a log slider (see LogRangeDrawer).
    // Both corners are kept as PropertyFields (via Field) so their [LogRange] renders through LogRangeDrawer.
    [CustomPropertyDrawer(typeof(Crossover.Params))]
    public class CrossoverParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Green, out _, out var body);
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Crossover.Params.loMidHz), "L"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Crossover.Params.midHiHz), "H"));
            return root;
        }
    }

    // Chord LFO: how long each chord plays, how the change fades in, and the order it steps through them, then the eight chords (each with its circle-of-fifths editor).
    [CustomPropertyDrawer(typeof(ChordLfo.Params))]
    public class ChordLfoParamsDrawer : PropertyDrawer
    {
        // The live view looks up each chord's cell by this name plus its number (1 to 8), to highlight the one playing.
        public const string CellNamePrefix = "chord-lfo-cell-";

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Plum, out var header, out var body);
            ParamsCard.Fill(header, ParamsCard.Field(property, nameof(ChordLfo.Params.dwellSteps), "⏳"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(ChordLfo.Params.subdivision), "÷"), ParamsCard.Field(property, nameof(ChordLfo.Params.order), "🔀"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(ChordLfo.Params.fadeSteps), "🌗"), ParamsCard.Field(property, nameof(ChordLfo.Params.mutationChance), "🧬"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(ChordLfo.Params.markovStrength), "⛓"));
            ParamsCard.AddRow(body, ParamsCard.SliderField(property, nameof(ChordLfo.Params.transpose), "♪", "Semitones every chord is shifted before it plays.", -ChordLfo.MaxTranspose, ChordLfo.MaxTranspose));
            // Eight chords in a 4×2 grid. Each button shows its chord's notes.
            var chords = new VisualElement[ChordLfo.Slots];
            var buttons = new Button[ChordLfo.Slots];
            for (var i = 1; i <= ChordLfo.Slots; i++)
            {
                var cell = new VisualElement
                {
                    name = CellNamePrefix + i,
                    style =
                    {
                        flexGrow = 1f, flexShrink = 1f, flexBasis = 0f, minWidth = 0f,
                        paddingRight = 4f,
                        borderTopLeftRadius = 3f, borderTopRightRadius = 3f,
                        borderBottomLeftRadius = 3f, borderBottomRightRadius = 3f
                    }
                };
                var button = ChordDrawer.CreateButton(property.FindPropertyRelative("chord" + i));
                cell.Add(button);
                chords[i - 1] = cell;
                buttons[i - 1] = button;
            }
            // Two rows of four.
            ParamsCard.AddRow(body, chords[0], chords[1], chords[2], chords[3]);
            ParamsCard.AddRow(body, chords[4], chords[5], chords[6], chords[7]);
            // The live view: highlight the button whose chord is playing. The drawer type
            // serves every host; only the Space engines' chord LFOs have slot telemetry,
            // so the property path picks the engine and any other host gets none.
            var suffix = EngineSuffix(property);
            if (suffix != null)
                root.Add(new ChordLfoLiveHighlight(buttons, "telemetry.engine" + suffix + ".chordSlot"));
            return root;
        }

        // The chord LFO card's engine (A or B), read off the property path; null elsewhere.
        static string EngineSuffix(SerializedProperty property)
        {
            var path = property.propertyPath;
            if (path.Contains("engineA.chordLfo")) return "A";
            if (path.Contains("engineB.chordLfo")) return "B";
            return null;
        }

        // Highlights the chord grid's playing cell: polls the engine's chord slot (the
        // telemetry the engine publishes per block) and tints that slot's button. The poll
        // lives on an invisible child — schedule only runs on a panel — so the highlight
        // follows the card wherever the drawer renders (window or asset inspector), reading
        // the picked instrument driver like the card headers do.
        class ChordLfoLiveHighlight : VisualElement
        {
            readonly Button[] m_Buttons;
            readonly string m_Path;
            readonly Color m_Tint = new Color(ParamsCard.Plum.r, ParamsCard.Plum.g, ParamsCard.Plum.b, 0.45f);
            int m_Highlighted = -1;

            public ChordLfoLiveHighlight(Button[] buttons, string path)
            {
                m_Buttons = buttons;
                m_Path = path;
                schedule.Execute(Poll).Every(100);
            }

            void Poll()
            {
                if (panel == null) return;
                var slot = -1;
                var driver = InstrumentWindow.PickedDriver;
                if (driver != null && driver.IsMetering && driver.TryLive(m_Path, out var value))
                    slot = (int)value;
                if (slot >= ChordLfo.Slots) slot = -1; // a stale or foreign readout highlights nothing
                if (slot == m_Highlighted) return;
                if (m_Highlighted >= 0) m_Buttons[m_Highlighted].style.backgroundColor = StyleKeyword.Null;
                m_Highlighted = slot;
                if (m_Highlighted >= 0) m_Buttons[m_Highlighted].style.backgroundColor = m_Tint;
            }
        }
    }

    [CustomPropertyDrawer(typeof(StereoWidener.Params))]
    public class StereoWidenerParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Indigo, out var header, out var body);
            ParamsCard.Fill(header, ParamsCard.Field(property, nameof(StereoWidener.Params.width), "↔"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(StereoWidener.Params.bassMonoHz), "1"));
            return root;
        }
    }

    // Chorus: rate, depth and mix, one row each.
    [CustomPropertyDrawer(typeof(Chorus.Params))]
    public class ChorusParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Blue, out var header, out var body, compact: true);
            ParamsCard.AddRow(body, ParamsCard.LogSlider(property, nameof(Chorus.Params.rateHz), "⏱", "Chorus modulation rate.", 0f, 20f));
            ParamsCard.AddRow(body, ParamsCard.Slider(property, nameof(Chorus.Params.depth), "🌊", "Depth of the chorus.", 0f, 1f));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Chorus.Params.mix), "☯"));
            return root;
        }
    }

    // Waveshaper: the curve on its own row, then drive, level and mix, one row each.
    [CustomPropertyDrawer(typeof(Waveshaper.Params))]
    public class WaveshaperParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Warm, out var header, out var body);
            var shape = property.FindPropertyRelative(nameof(Waveshaper.Params.shape));
            var shapeField = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexShrink = 0f, width = Length.Percent(25f), paddingRight = 6f } };
            shapeField.Add(new PropertyField(shape, string.Empty) { style = { flexGrow = 1f, flexShrink = 1f, minWidth = 0f } });
            ParamsCard.AddRow(body, shapeField);
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Waveshaper.Params.drive), "🔥"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Waveshaper.Params.outputGain), "🔊"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Waveshaper.Params.mix), "☯"));
            return root;
        }
    }

    // Sub crunch: the curve on its own row, then drive, tone, grit and mix.
    [CustomPropertyDrawer(typeof(SubCrunch.Params))]
    public class SubCrunchParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Warm, out var header, out var body);
            var shape = property.FindPropertyRelative(nameof(SubCrunch.Params.shape));
            var shapeField = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexShrink = 0f, width = Length.Percent(25f), paddingRight = 6f } };
            shapeField.Add(new PropertyField(shape, string.Empty) { style = { flexGrow = 1f, flexShrink = 1f, minWidth = 0f } });
            ParamsCard.AddRow(body, shapeField);
            ParamsCard.AddRow(body, ParamsCard.Slider(property, nameof(SubCrunch.Params.driveDb), "🔥", "How hard the sub is pushed into the curve.", 0f, SubCrunch.MaxDriveDb));
            ParamsCard.AddRow(body, ParamsCard.Slider(property, nameof(SubCrunch.Params.tone), "🎨", "0 = growl, 1 = bite.", 0f, 1f));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(SubCrunch.Params.grit), "🪨"), ParamsCard.Field(property, nameof(SubCrunch.Params.mix), "☯"));
            return root;
        }
    }

    [CustomPropertyDrawer(typeof(Flanger.Params))]
    public class FlangerParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Blue, out var header, out var body);
            ParamsCard.Fill(header, ParamsCard.Field(property, nameof(Flanger.Params.rateHz), "⏱"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Flanger.Params.depthMs), "🌊"), ParamsCard.Field(property, nameof(Flanger.Params.baseDelayMs), "🕰"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Flanger.Params.feedback), "🔁"), ParamsCard.Field(property, nameof(Flanger.Params.stereoWidth), "↔"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Flanger.Params.mix), "☯"));
            return root;
        }
    }

    [CustomPropertyDrawer(typeof(Phaser.Params))]
    public class PhaserParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Blue, out var header, out var body);
            ParamsCard.Fill(header, ParamsCard.Field(property, nameof(Phaser.Params.rateHz), "⏱"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Phaser.Params.depth), "🌊"), ParamsCard.Field(property, nameof(Phaser.Params.centerHz), "🎯"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Phaser.Params.stages), "🪜"), ParamsCard.Field(property, nameof(Phaser.Params.feedback), "🔁"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Phaser.Params.stereoWidth), "↔"), ParamsCard.Field(property, nameof(Phaser.Params.mix), "☯"));
            return root;
        }
    }

    [CustomPropertyDrawer(typeof(StateVariableFilter.Params))]
    public class FilterParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Green, out var header, out var body);
            ParamsCard.Fill(header, ParamsCard.Field(property, nameof(StateVariableFilter.Params.mode), "☰"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(StateVariableFilter.Params.cutoffHz), "🎚"), ParamsCard.Field(property, nameof(StateVariableFilter.Params.resonanceQ), "Q"));
            return root;
        }
    }

    // Slicer layer: the slice count and the step grid in the header, then pitch and rate, level and how many patterns play,
    // one row per pattern (its order, and for a random one its rests and a reshuffle button), the edge fades, the playback choices,
    // and the layer's own filter (type, cutoff and resonance on one line).
    // The filter's fields are bound through its own property, so the editor finds the cutoff slider by its path (see ModLabels.TargetPath).
    [CustomPropertyDrawer(typeof(SliceLayer.Params))]
    public class SliceLayerParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var slicer = property.FindPropertyRelative(nameof(SliceLayer.Params.slicer));
            var filter = property.FindPropertyRelative(nameof(SliceLayer.Params.toneFilter));
            var root = ParamsCard.Create(property, ParamsCard.Amber, out var header, out var body);
            // The card header's CPU readout: the drawer builds outside the window's build pass,
            // so the label falls back to the window's picked driver for its live value.
            root[0].Insert(ParamsDrawer.HeaderInsertIndex(root[0], property),
                new EngineCpuLabel("S", null));
            ParamsCard.Fill(header, ParamsCard.Field(slicer, nameof(SampleSlicer.Params.sliceCount), "🍕"), ParamsCard.Field(property, nameof(SliceLayer.Params.subdivision), "÷"));
            ParamsCard.AddRow(body, ParamsCard.Field(slicer, nameof(SampleSlicer.Params.pitchSemitones), "♪"), ParamsCard.Field(slicer, nameof(SampleSlicer.Params.rate), "⚡"));
            ParamsCard.AddRow(body, ParamsCard.Field(slicer, nameof(SampleSlicer.Params.amplitude), "🔊"), ParamsCard.Field(property, nameof(SliceLayer.Params.patternCount), "#"));

            // Only as many pattern rows as the pattern count shows.
            var count = property.FindPropertyRelative(nameof(SliceLayer.Params.patternCount));
            var rows = new VisualElement[SliceLayer.MaxPatterns];
            for (var i = 0; i < rows.Length; i++)
            {
                rows[i] = PatternRow(property, i + 1);
                body.Add(rows[i]);
            }
            ShowPatterns(count, rows);
            root.TrackPropertyValue(count, _ => ShowPatterns(count, rows));

            ParamsCard.AddRow(body, ParamsCard.Field(slicer, nameof(SampleSlicer.Params.attackMs), "🚀"), ParamsCard.Field(slicer, nameof(SampleSlicer.Params.releaseMs), "🕊"));
            ParamsCard.AddRow(body, ParamsCard.Field(slicer, nameof(SampleSlicer.Params.retrigger), "↻"), ParamsCard.Field(slicer, nameof(SampleSlicer.Params.loop), "🔂"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(SliceLayer.Params.duck), "🦆"), ParamsCard.Field(property, nameof(SliceLayer.Params.duckReleaseMs), "🕊"));
            ParamsCard.AddRow(body, Bare(filter, nameof(StateVariableFilter.Params.mode), 22f), Short(filter, nameof(StateVariableFilter.Params.cutoffHz), "🎚", 39f), Short(filter, nameof(StateVariableFilter.Params.resonanceQ), "Q", 39f));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(SliceLayer.Params.reverbSend), "🏛"));
            return root;
        }

        static void ShowPatterns(SerializedProperty count, VisualElement[] rows)
        {
            var shown = Mathf.Clamp(count.intValue, 1, rows.Length); // 0 (an older preset) counts as 1
            for (var i = 0; i < rows.Length; i++) rows[i].style.display = i < shown ? DisplayStyle.Flex : DisplayStyle.None;
        }

        // One pattern: its order as a drop-down, and for a random order the number of rests and a button that picks a new shuffle.
        static VisualElement PatternRow(SerializedProperty property, int number)
        {
            var pattern = property.FindPropertyRelative("pattern" + number);
            var order = pattern.FindPropertyRelative(nameof(SliceLayer.Pattern.order));
            var seed = pattern.FindPropertyRelative(nameof(SliceLayer.Pattern.seed));

            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            row.Add(new Label(number.ToString()) { tooltip = "Pattern " + number + ": the order its slices play in.", style = { width = ParamsCard.LabelWidth, flexShrink = 0f } });
            row.Add(new PropertyField(order, string.Empty) { style = { flexGrow = 1f, flexShrink = 1f, minWidth = 0f } });

            var random = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexShrink = 0f } };
            random.Add(new Label("🔇") { tooltip = ParamsCard.LabelTooltip("Rests", "Steps that play nothing, placed among the slices by the shuffle."), style = { marginLeft = 6f, marginRight = 3f } });
            var rests = new IntegerField { style = { width = 36f } };
            rests.BindProperty(pattern.FindPropertyRelative(nameof(SliceLayer.Pattern.restCount)));
            random.Add(rests);
            random.Add(new Button(() =>
            {
                seed.intValue = UnityEngine.Random.Range(1, int.MaxValue);
                seed.serializedObject.ApplyModifiedProperties();
            })
            { text = "Reshuffle", tooltip = "Pick a new shuffle for this pattern. It keeps the same shuffle until you do.", style = { marginLeft = 4f } });
            row.Add(random);

            random.style.display = IsRandom(order);
            row.TrackPropertyValue(order, _ => random.style.display = IsRandom(order));
            return row;
        }

        static DisplayStyle IsRandom(SerializedProperty order) =>
            (StepDirection)order.enumValueIndex == StepDirection.Random ? DisplayStyle.Flex : DisplayStyle.None;

        // A field with no label, taking 'percent' of the row.
        static VisualElement Bare(SerializedProperty parent, string name, float percent)
        {
            var property = parent.FindPropertyRelative(name);
            var control = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexShrink = 0f, width = Length.Percent(percent), paddingRight = 6f } };
            control.Add(property != null
                ? new PropertyField(property, string.Empty) { style = { flexGrow = 1f, flexShrink = 1f, minWidth = 0f } }
                : new Label("missing: " + name));
            return control;
        }

        // A field with a label only as wide as its text, so three fit on one line.
        static VisualElement Short(SerializedProperty parent, string name, string label, float percent)
        {
            var property = parent.FindPropertyRelative(name);
            var control = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexShrink = 0f, width = Length.Percent(percent), paddingRight = 6f } };
            control.Add(new Label(label) { tooltip = property != null ? ParamsCard.LabelTooltip(property) : null, style = { flexShrink = 0f, marginRight = 3f } });
            control.Add(property != null
                ? new PropertyField(property, string.Empty) { style = { flexGrow = 1f, flexShrink = 1f, minWidth = 0f } }
                : new Label("missing: " + name));
            return control;
        }
    }

    [CustomPropertyDrawer(typeof(Delay.Params))]
    public class DelayParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Warm, out var header, out var body);
            ParamsCard.Fill(header, ParamsCard.Field(property, nameof(Delay.Params.delayMs), "🕰"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Delay.Params.feedback), "🔁"), ParamsCard.Field(property, nameof(Delay.Params.damping), "🧯"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Delay.Params.pingPong), "🏓"), ParamsCard.Field(property, nameof(Delay.Params.mix), "☯"));
            return root;
        }
    }

    // Mastering: the compression knobs (threshold, ratio, attack, release), then the loudness knobs (drive, ceiling, lookahead).
    [CustomPropertyDrawer(typeof(Mastering.Params))]
    public class MasteringParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Amber, out var header, out var body);
            ParamsCard.Fill(header, ParamsCard.Field(property, nameof(Mastering.Params.thresholdDb), "🚩"), ParamsCard.Field(property, nameof(Mastering.Params.ratio), "R"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Mastering.Params.attackMs), "🚀"), ParamsCard.Field(property, nameof(Mastering.Params.releaseMs), "🕊"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Mastering.Params.driveDb), "🔥"), ParamsCard.Field(property, nameof(Mastering.Params.ceilingDb), "🔝"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Mastering.Params.lookaheadMs), "👁"));
            return root;
        }
    }
}
