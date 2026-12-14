using System.Collections.Generic;
using Dffrnt.AudioKore.Generation;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // The pad engine's tone card: the bar-graph harmonic table (BarEditor) with a profile picker
    // and a brightness slider, plus the bandwidth sliders and the bake's seed.
    //
    // The customHarmonics flag picks the harmonic source: off (the default) the bake derives the
    // stack from the profile at the brightness — the picker and the slider are live, and the
    // bars only display the derived shape; on (a bar has been drawn) the bake reads the table.
    // Drawing a bar flips the flag on; picking a profile flips it off and re-seeds the bars.
    //
    // NodeCardBuilder hands drawer-backed struct fields a full-width PropertyField, so this
    // drawer is the tone's whole card section.
    [CustomPropertyDrawer(typeof(PadTone))]
    public class PadToneDrawer : PropertyDrawer
    {
        const string k_Custom = "Custom";

        static readonly string[] k_SlotFields =
        {
            nameof(HarmonicTable.slots0), nameof(HarmonicTable.slots1), nameof(HarmonicTable.slots2), nameof(HarmonicTable.slots3),
            nameof(HarmonicTable.slots4), nameof(HarmonicTable.slots5), nameof(HarmonicTable.slots6), nameof(HarmonicTable.slots7)
        };

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = new VisualElement();
            var tone = ReadTone(property);

            // The profile picker and brightness: live while the harmonics are not custom (the
            // bake derives the stack from them; the bars display the derived shape). A custom
            // table greys the picker's effect: it stays a seed-until-you-draw control.
            var choices = new List<string>();
            foreach (HarmonicProfile p in System.Enum.GetValues(typeof(HarmonicProfile))) choices.Add(p.ToString());
            choices.Add(k_Custom);

            var picker = new PopupField<string>("🎼", choices, tone.customHarmonics ? k_Custom : tone.profile.ToString())
            {
                tooltip = "Profile: the harmonic shape the bars seed from. Once a bar is drawn the table is custom and the picker only reseeds it."
            };
            picker.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue == k_Custom) return;
                if (System.Enum.TryParse<HarmonicProfile>(evt.newValue, out var picked))
                {
                    var current = ReadTone(property);
                    current.profile = picked;
                    current.customHarmonics = false; // the profile path again: the bake derives the stack
                    current.harmonics = HarmonicTable.FromProfile(picked, current.brightness);
                    WriteTone(property, current, root);
                }
            });
            root.Add(picker);

            var brightness = new Slider("☀", 0f, 1f) { showInputField = true, value = tone.brightness, tooltip = "Brightness: how far the harmonic stack tilts toward the upper partials (live — the bake follows it)." };
            brightness.RegisterValueChangedCallback(evt =>
            {
                var current = ReadTone(property);
                current.brightness = evt.newValue;
                // The brightness is a live sound parameter (the bake tilts the stack with it);
                // while the harmonics are not custom the bars follow the derived shape too.
                if (!current.customHarmonics)
                    current.harmonics = HarmonicTable.FromProfile(current.profile, evt.newValue);
                WriteTone(property, current, root);
            });
            root.Add(brightness);

            // The bar graph: drawing a bar makes the harmonics custom — the bake reads the
            // table from then on, and the picker falls back to Custom until a profile is picked.
            var bars = new BarEditor { LabelEvery = 4, HighlightIndex = 0 };
            bars.SetValues(TableValues(tone.harmonics));
            bars.changed += () =>
            {
                var current = ReadTone(property);
                var values = bars.Values;
                for (var i = 0; i < HarmonicTable.Capacity && i < values.Length; i++)
                    current.harmonics[i] = values[i];
                current.customHarmonics = true;
                WriteTone(property, current, root);

                picker.SetValueWithoutNotify(k_Custom);
            };
            root.Add(bars);

            // The bandwidth sliders and the bake's seed: plain bound fields, labelled (a bare
            // PropertyField draws no label of its own).
            var bandwidth = new Label("Bandwidth") { style = { unityFontStyleAndWeight = FontStyle.Bold, marginTop = 6f } };
            root.Add(bandwidth);
            AddLabelled(root, property, nameof(PadTone.bandwidthCents), "¢");
            AddLabelled(root, property, nameof(PadTone.bandwidthScale), "📐");
            AddLabelled(root, property, nameof(PadTone.stretch), "🤸");
            AddLabelled(root, property, nameof(PadTone.seed), "🌱");

            return root;
        }

        // One bound field with an explicit label (the field's own [Range] slider rides along).
        // The label leads on its own line-style row and carries the field's full name as its
        // tooltip, since the label itself is a one-glyph glyph.
        static void AddLabelled(VisualElement root, SerializedProperty property, string name, string label)
        {
            var relative = property.FindPropertyRelative(name);
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            row.Add(new Label(label) { tooltip = relative != null ? ParamsCard.LabelTooltip(relative) : null, style = { width = ParamsCard.LabelWidth, flexShrink = 0f } });
            var field = new PropertyField(relative, string.Empty);
            field.BindProperty(relative); // a bare PropertyField renders nothing without a binding
            field.style.flexGrow = 1f;
            field.style.minWidth = 0f;
            row.Add(field);
            root.Add(row);
        }

        static float[] TableValues(in HarmonicTable table)
        {
            var values = new float[HarmonicTable.Capacity];
            for (var i = 0; i < HarmonicTable.Capacity; i++) values[i] = table[i];
            return values;
        }

        // Read and write the tone through its serialized fields (no boxValue in this editor
        // version, and the struct must round-trip exactly what the sliders and bars drew).
        static PadTone ReadTone(SerializedProperty property)
        {
            var tone = new PadTone
            {
                profile = (HarmonicProfile)property.FindPropertyRelative(nameof(PadTone.profile)).enumValueIndex,
                brightness = property.FindPropertyRelative(nameof(PadTone.brightness)).floatValue,
                customHarmonics = property.FindPropertyRelative(nameof(PadTone.customHarmonics)).boolValue,
                bandwidthCents = property.FindPropertyRelative(nameof(PadTone.bandwidthCents)).floatValue,
                bandwidthScale = property.FindPropertyRelative(nameof(PadTone.bandwidthScale)).floatValue,
                stretch = property.FindPropertyRelative(nameof(PadTone.stretch)).floatValue,
                seed = property.FindPropertyRelative(nameof(PadTone.seed)).intValue
            };

            var harmonics = property.FindPropertyRelative(nameof(PadTone.harmonics));
            for (var field = 0; field < 8; field++)
            {
                var bits = harmonics.FindPropertyRelative(k_SlotFields[field]).longValue;
                for (var slot = 0; slot < HarmonicTable.SlotsPerLong; slot++)
                    tone.harmonics[field * HarmonicTable.SlotsPerLong + slot] = (bits >> (slot * 8) & 0xFF) / 255f;
            }

            return tone;
        }

        static void WriteTone(SerializedProperty property, in PadTone tone, VisualElement root)
        {
            property.FindPropertyRelative(nameof(PadTone.profile)).enumValueIndex = (int)tone.profile;
            property.FindPropertyRelative(nameof(PadTone.brightness)).floatValue = tone.brightness;
            property.FindPropertyRelative(nameof(PadTone.customHarmonics)).boolValue = tone.customHarmonics;
            property.FindPropertyRelative(nameof(PadTone.bandwidthCents)).floatValue = tone.bandwidthCents;
            property.FindPropertyRelative(nameof(PadTone.bandwidthScale)).floatValue = tone.bandwidthScale;
            property.FindPropertyRelative(nameof(PadTone.stretch)).floatValue = tone.stretch;
            property.FindPropertyRelative(nameof(PadTone.seed)).intValue = tone.seed;

            var harmonics = property.FindPropertyRelative(nameof(PadTone.harmonics));
            for (var field = 0; field < 8; field++)
            {
                var bits = 0L;
                for (var slot = 0; slot < HarmonicTable.SlotsPerLong; slot++)
                {
                    var quantised = (long)UnityEngine.Mathf.RoundToInt(Mathf.Clamp01(tone.harmonics[field * HarmonicTable.SlotsPerLong + slot]) * 255f);
                    bits |= quantised << (slot * 8);
                }
                harmonics.FindPropertyRelative(k_SlotFields[field]).longValue = bits;
            }

            property.serializedObject.ApplyModifiedProperties();

            // The bars and the brightness slider show the written state (a seeding writes
            // quantized values back, so the bars must re-read them).
            foreach (var child in root.Children())
            {
                if (child is BarEditor bars) bars.SetValues(TableValues(tone.harmonics));
                else if (child is Slider slider && slider.label == "☀") slider.SetValueWithoutNotify(tone.brightness);
            }
        }
    }
}
