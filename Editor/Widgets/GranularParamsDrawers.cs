using Dffrnt.AudioKore.Dsp;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Compact card drawer for the granular source, in the same style as the effect cards (see ParamsCard).
    // The spawn points are not here: they are the three draggable points on the waveform view.
    [CustomPropertyDrawer(typeof(Granular.Params))]
    public class GranularGrainParamsDrawer : PropertyDrawer
    {
        // The name of the gate's LED in the card, so the live view can find it.
        public const string GateLedName = "gate-led";

        // The name of the card's title, so the live view can show the number of grains sounding in it.
        public const string TitleName = "granular-title";

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Amber, out var header, out var body);
            root.Q<Label>().name = TitleName;
            // The title row holds the title, then the bypass toggle at its right. The buttons go on that row, just before the toggle.
            var titleRow = root[0];
            var at = titleRow.childCount > 1 ? titleRow.childCount - 1 : titleRow.childCount;
            // The gate's LED: lit while grains may respawn, dark while the gate is closed. A route to the gate overrides it.
            var gate = property.FindPropertyRelative(nameof(Granular.Params.gateClosed));
            var led = new Button(() => ToggleGate(property))
            {
                name = GateLedName,
                tooltip = "Gate: lit when grains may respawn, dark when they go silent as they finish. A route to Granular Gate overrides this.",
                style =
                {
                    width = 12f, height = 12f, flexShrink = 0f, marginLeft = 6f, paddingLeft = 0f, paddingRight = 0f, paddingTop = 0f, paddingBottom = 0f,
                    borderTopLeftRadius = 6f, borderTopRightRadius = 6f, borderBottomLeftRadius = 6f, borderBottomRightRadius = 6f,
                    backgroundColor = GateColour(!gate.boolValue)
                }
            };
            root.TrackPropertyValue(gate, p => led.style.backgroundColor = GateColour(!p.boolValue));
            titleRow.Insert(at++, led);
            titleRow.Insert(at++, new Button(() => Mutate(property))
            {
                text = "Mutate",
                tooltip = "Nudge the grain settings by a small random amount. Spawn points, rate, level, reference note, sub ceiling, pan and chord stay fixed.",
                style = { flexShrink = 0f, marginLeft = 4f }
            });
            titleRow.Insert(at, new Button(() => Scramble(property))
            {
                text = "Scramble",
                tooltip = "Replace the grain settings with fresh random ones. Spawn points, rate, level, reference note, sub ceiling, pan and chord stay fixed.",
                style = { flexShrink = 0f, marginLeft = 2f }
            });
            // The granular grid, as a bare drop-down in the header (the same presentation as the rhythm LFO and slicer grids).
            ParamsCard.Fill(header, BareDropdown(property));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Granular.Params.grainsPerStep), "#"), ParamsCard.Field(property, nameof(Granular.Params.spreadMs), "🎯"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Granular.Params.grainMs), "📏"), ParamsCard.Field(property, nameof(Granular.Params.grainMsSpreadOctaves), "🎲"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Granular.Params.amplitude), "🔊"), ParamsCard.Field(property, nameof(Granular.Params.amplitudeSpreadDb), "🎲"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Granular.Params.rate), "⚡"), ParamsCard.Field(property, nameof(Granular.Params.windowShape), "🌊"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Granular.Params.subProbability), "⬇"), ParamsCard.Field(property, nameof(Granular.Params.subCeilingNote), "⏬"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Granular.Params.thickenProbability), "💪", 40f), ThickenChoice(property));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Granular.Params.reverseProbability), "◀"), ParamsCard.Field(property, nameof(Granular.Params.referenceNote), "🎼"));
            // The points as one table: a heading row names the columns, then one bare slider row per point
            // (point 1, 2, 3 from top to bottom), so the sliders take up the whole cell with no labels of their own.
            // The whole table sits in a thin border.
            var table = new VisualElement
            {
                style =
                {
                    borderTopWidth = 1f, borderBottomWidth = 1f, borderLeftWidth = 1f, borderRightWidth = 1f,
                    borderTopColor = new Color(0f, 0f, 0f, 0.15f), borderBottomColor = new Color(0f, 0f, 0f, 0.15f),
                    borderLeftColor = new Color(0f, 0f, 0f, 0.15f), borderRightColor = new Color(0f, 0f, 0f, 0.15f),
                    borderTopLeftRadius = 4f, borderTopRightRadius = 4f, borderBottomLeftRadius = 4f, borderBottomRightRadius = 4f,
                    paddingTop = 2f, paddingBottom = 2f, paddingLeft = 2f, paddingRight = 2f
                }
            };
            var heading = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            var tips = new[] { "Level", "Pan", "Pan rate", "Pan depth" };
            var headers = new[] { "🔊", "⚖", "⏱", "D" };
            for (var i = 0; i < headers.Length; i++)
                heading.Add(new Label(headers[i]) { tooltip = tips[i], style = { flexGrow = 1f, flexShrink = 1f, flexBasis = 0f, minWidth = 0f, paddingRight = 6f } });
            table.Add(heading);
            for (var i = 0; i < 3; i++)
            {
                var axis = new[] { "x", "y", "z" }[i];
                var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
                row.Add(ParamsCard.SliderBare(property, "sources.pointLevels." + axis, "The level the grains of this point take (0..1).", 0f, 1f));
                row.Add(ParamsCard.SliderBare(property, "sources.pointPanCenters." + axis, "The pan this point's grains oscillate around (-1 left .. +1 right).", -1f, 1f));
                row.Add(ParamsCard.SliderBare(property, "sources.pointPanRates." + axis, "How fast this point's grains swing left and right (Hz).", 0f, Granular.MaxAutoPanRate));
                row.Add(ParamsCard.SliderBare(property, "sources.pointPanDepths." + axis, "How far this point's grains swing from the centre (0..1).", 0f, 1f));
                table.Add(row);
            }
            body.Add(table);
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Granular.Params.sparkleRate), "✨"), ParamsCard.Field(property, nameof(Granular.Params.stingRate), "🦂"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, nameof(Granular.Params.chord), "🎹"));
            return root;
        }

        // A bare drop-down (no label) for the named child property, in the header like the other grids.
        static VisualElement BareDropdown(SerializedProperty property)
        {
            var control = new VisualElement { style = { flexShrink = 1f, minWidth = 0f, paddingRight = 6f } };
            control.Add(new PropertyField(property.FindPropertyRelative(nameof(Granular.Params.subdivision)), string.Empty) { style = { flexGrow = 1f, flexShrink = 1f, minWidth = 0f } });
            return control;
        }

        // The thicken shift as one drop-down: the interval (octave, fifth or both) and how many octaves out (1 or 2).
        // It writes the two stored fields (thickenInterval and thickenOctaves), so the card needs no separate octave field.
        static readonly string[] k_ThickenChoices = { "Octave ±1", "Octave ±2", "Fifth ±1", "Fifth ±2", "Octave & fifth ±1", "Octave & fifth ±2" };

        // The interval and octave count as one drop-down, with no label.
        static VisualElement ThickenChoice(SerializedProperty property)
        {
            var interval = property.FindPropertyRelative(nameof(Granular.Params.thickenInterval));
            var control = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexShrink = 1f, minWidth = 0f, paddingRight = 6f } };

            var choices = new System.Collections.Generic.List<int>();
            for (var i = 0; i < k_ThickenChoices.Length; i++) choices.Add(i);
            var popup = new PopupField<int>(choices, ThickenIndex(property))
            {
                tooltip = "The interval the thicken grains shift by, and how many octaves out.",
                formatListItemCallback = i => k_ThickenChoices[i],
                formatSelectedValueCallback = i => k_ThickenChoices[i],
                style = { flexGrow = 1f, flexShrink = 1f, minWidth = 0f }
            };
            popup.RegisterValueChangedCallback(evt => WriteThicken(property, evt.newValue));
            popup.TrackPropertyValue(interval, _ => popup.SetValueWithoutNotify(ThickenIndex(property)));
            popup.TrackPropertyValue(property.FindPropertyRelative(nameof(Granular.Params.thickenOctaves)), _ => popup.SetValueWithoutNotify(ThickenIndex(property)));
            control.Add(popup);
            return control;
        }

        // The popup index of the stored interval and octave count: interval * MaxThickenOctaves + (octaves - 1).
        static int ThickenIndex(SerializedProperty granular)
        {
            var interval = granular.FindPropertyRelative(nameof(Granular.Params.thickenInterval)).enumValueIndex;
            var octaves = Mathf.Clamp(granular.FindPropertyRelative(nameof(Granular.Params.thickenOctaves)).intValue, 1, Granular.MaxThickenOctaves);
            return interval * Granular.MaxThickenOctaves + octaves - 1;
        }

        // Stores the interval and octave count of a popup index (the inverse of ThickenIndex), in one Undo step.
        static void WriteThicken(SerializedProperty granular, int index)
        {
            var so = granular.serializedObject;
            so.Update();
            granular.FindPropertyRelative(nameof(Granular.Params.thickenInterval)).enumValueIndex = index / Granular.MaxThickenOctaves;
            granular.FindPropertyRelative(nameof(Granular.Params.thickenOctaves)).intValue = index % Granular.MaxThickenOctaves + 1;
            so.ApplyModifiedProperties();
        }

        // The LED colour for a gate: green while it is open (new grains may start), dark while it is closed.
        public static Color GateColour(bool open) => open ? new Color(0.25f, 0.9f, 0.35f) : new Color(0.2f, 0.2f, 0.2f);

        // Flips the gate's toggle in one Undo step.
        static void ToggleGate(SerializedProperty granular)
        {
            var so = granular.serializedObject;
            so.Update();
            var closed = granular.FindPropertyRelative(nameof(Granular.Params.gateClosed));
            closed.boolValue = !closed.boolValue;
            so.ApplyModifiedProperties();
        }

        // Nudges the settings that shape the grain texture by a small random amount, in one Undo step.
        // Spawn points, rate, level, reference note, sub ceiling, pan mode and chord stay fixed, so the pitch, loudness and place in
        // the clip do not move. Sub and thicken are only nudged when already on, so Mutate never switches them on by itself.
        static void Mutate(SerializedProperty granular)
        {
            var so = granular.serializedObject;
            so.Update();

            Set(granular, nameof(Granular.Params.grainsPerStep), v => Mathf.Clamp(v * Mathf.Pow(1.2f, Spread(1f)), Granular.MinGrainsPerStep, Granular.MaxGrainsPerStep));

            Set(granular, nameof(Granular.Params.grainMs), v => Mathf.Clamp(v * Mathf.Pow(1.2f, Spread(1f)), Granular.MinGrainMs, Granular.MaxGrainMs));
            Set(granular, nameof(Granular.Params.grainMsSpreadOctaves), v => Mathf.Clamp(v + Spread(0.1f), 0f, Granular.MaxLengthSpreadOctaves));
            Set(granular, nameof(Granular.Params.spreadMs), v => Mathf.Clamp(v * Mathf.Pow(1.25f, Spread(1f)) + Spread(5f), 0f, 500f));
            Set(granular, nameof(Granular.Params.windowShape), v => Mathf.Clamp(v + Spread(0.1f), -1f, 1f));
            Set(granular, nameof(Granular.Params.reverseProbability), v => Mathf.Clamp01(v + Spread(0.05f)));
            Set(granular, nameof(Granular.Params.amplitudeSpreadDb), v => Mathf.Clamp(v + Spread(1f), 0f, Granular.MaxLevelSpreadDb));
            Set(granular, nameof(Granular.Params.subProbability), v => v > 0f ? Mathf.Clamp(v + Spread(0.05f), 0.01f, 1f) : 0f);
            Set(granular, nameof(Granular.Params.thickenProbability), v => v > 0f ? Mathf.Clamp(v + Spread(0.05f), 0.01f, 1f) : 0f);

            so.ApplyModifiedProperties();
        }

        // Replaces the same settings Mutate nudges with fresh random ones, in one Undo step, for finding new textures.
        // Lengths, rates and spreads are picked evenly on a log scale; the spreads, reverse, sub and thicken are left off part of the time.
        static void Scramble(SerializedProperty granular)
        {
            var so = granular.serializedObject;
            so.Update();

            Set(granular, nameof(Granular.Params.grainsPerStep), _ => LogRandom(Granular.MinGrainsPerStep, Granular.MaxGrainsPerStep));
            granular.FindPropertyRelative(nameof(Granular.Params.subdivision)).enumValueIndex = Random.Range(0, (int)Subdivision.QuadrupleWhole + 1);
            Set(granular, nameof(Granular.Params.grainMs), _ => LogRandom(15f, 600f));
            Set(granular, nameof(Granular.Params.grainMsSpreadOctaves), _ => Sometimes(0.4f, Random.Range(0.1f, 1.5f)));
            Set(granular, nameof(Granular.Params.spreadMs), _ => LogRandom(2f, 300f));
            Set(granular, nameof(Granular.Params.windowShape), _ => Random.Range(-1f, 1f));
            Set(granular, nameof(Granular.Params.reverseProbability), _ => Sometimes(0.5f, Random.Range(0.05f, 0.6f)));
            Set(granular, nameof(Granular.Params.amplitudeSpreadDb), _ => Sometimes(0.5f, Random.Range(1f, 9f)));
            Set(granular, nameof(Granular.Params.subProbability), _ => Sometimes(0.4f, Random.Range(0.05f, 0.4f)));
            Set(granular, nameof(Granular.Params.thickenProbability), _ => Sometimes(0.4f, Random.Range(0.1f, 0.5f)));
            granular.FindPropertyRelative(nameof(Granular.Params.thickenOctaves)).intValue = Random.Range(1, Granular.MaxThickenOctaves + 1);
            granular.FindPropertyRelative(nameof(Granular.Params.thickenInterval)).enumValueIndex = Random.Range(0, 3);

            so.ApplyModifiedProperties();
        }

        // Even across the log range, so short and long values are equally likely.
        static float LogRandom(float min, float max) => Mathf.Exp(Random.Range(Mathf.Log(min), Mathf.Log(max)));

        // 'value' with the given chance, otherwise 0 (off).
        static float Sometimes(float chance, float value) => Random.value < chance ? value : 0f;

        static void Set(SerializedProperty parent, string name, System.Func<float, float> change)
        {
            var property = parent.FindPropertyRelative(name);
            property.floatValue = change(property.floatValue);
        }

        // A random value between -amount and amount.
        static float Spread(float amount) => Random.Range(-amount, amount);
    }
}
