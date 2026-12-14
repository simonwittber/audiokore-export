using Dffrnt.AudioKore.Dsp;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Draws any serialized StepPattern field as a card: the title and ON/OFF button, the grid and amount, then the 16-step bar editor.
    [CustomPropertyDrawer(typeof(StepPattern))]
    public class StepPatternDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Amber, out var header, out var body);

            // The grid the steps run on (bare drop-down, no label), the amount that scales the pattern's whole output,
            // and how long the output takes to slide from one step's level to the next (0 jumps, 1 slides across the whole step).
            ParamsCard.Fill(header, BareDropdown(property, nameof(StepPattern.subdivision)), AmountSlider(property), GlideSlider(property));

            var editor = new StepPatternEditor { Pattern = Read(property) };

            // Writes go back to the field. Undo and multi-edit come back through TrackPropertyValue.
            editor.changed += () => Write(property, editor.Pattern);
            editor.TrackPropertyValue(property, p => editor.Pattern = Read(p));
            body.Add(editor);
            return root;
        }

        // A bare drop-down (no label) for the named child property.
        static VisualElement BareDropdown(SerializedProperty property, string name)
        {
            var control = new VisualElement { style = { flexShrink = 1f, minWidth = 0f, paddingRight = 6f } };
            control.Add(new PropertyField(property.FindPropertyRelative(name), string.Empty) { style = { flexGrow = 1f, flexShrink = 1f, minWidth = 0f } });
            return control;
        }

        // The glide as a bare slider (no label, no text box): 0 jumps, 1 slides across the whole step.
        static VisualElement GlideSlider(SerializedProperty property)
        {
            var glide = property.FindPropertyRelative(nameof(StepPattern.glide));
            var slider = new Slider(0f, 1f) { tooltip = glide.tooltip ?? "How long the output takes to slide from one step's level to the next.", style = { flexGrow = 1f, flexShrink = 1f, minWidth = 40f } };
            slider.SetValueWithoutNotify(glide.floatValue);
            slider.RegisterValueChangedCallback(evt =>
            {
                glide.floatValue = evt.newValue;
                property.serializedObject.ApplyModifiedProperties();
            });
            slider.TrackPropertyValue(glide, p => slider.SetValueWithoutNotify(p.floatValue));
            return slider;
        }

        // The amount as a slider: 1 is full output, 0 is none, -1 is full output inverted.
        // The field stores the cut (1 minus the amount) so old presets keep full output.
        static VisualElement AmountSlider(SerializedProperty property)
        {
            var fade = property.FindPropertyRelative(nameof(StepPattern.fade));

            var slider = new Slider(-1f, 1f)
            {
                tooltip = "Scales the whole output of the rhythm LFO. Turn it down to fade out the effect of every route it feeds, below 0 to run it upside down.",
                style = { flexGrow = 1f, flexShrink = 1f, minWidth = 40f }
            };
            slider.SetValueWithoutNotify(1f - fade.floatValue);
            slider.RegisterValueChangedCallback(evt =>
            {
                fade.floatValue = 1f - evt.newValue;
                property.serializedObject.ApplyModifiedProperties();
            });
            slider.TrackPropertyValue(fade, p => slider.SetValueWithoutNotify(1f - p.floatValue));

            var control = new VisualElement
            {
                style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexShrink = 1f, minWidth = 0f, paddingRight = 6f, width = Length.Percent(50f) }
            };
            control.Add(new Label("Amount") { tooltip = slider.tooltip, style = { width = ParamsCard.LabelWidth, flexShrink = 0f } });
            control.Add(slider);
            return control;
        }

        static StepPattern Read(SerializedProperty property) => new StepPattern
        {
            low = property.FindPropertyRelative(nameof(StepPattern.low)).longValue,
            high = property.FindPropertyRelative(nameof(StepPattern.high)).longValue,
        };

        static void Write(SerializedProperty property, StepPattern pattern)
        {
            property.serializedObject.Update();
            property.FindPropertyRelative(nameof(StepPattern.low)).longValue = pattern.low;
            property.FindPropertyRelative(nameof(StepPattern.high)).longValue = pattern.high;
            property.serializedObject.ApplyModifiedProperties();
        }
    }
}
