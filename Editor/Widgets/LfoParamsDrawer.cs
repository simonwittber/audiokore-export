using System;
using Dffrnt.AudioKore.Dsp;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Compact LFO card (see ParamsCard). The first line holds the title, shape, the clock toggle and the rate (or the note length when it follows the clock), with the bypass toggle at the far right.
    // The second line holds the range readout (with the pulse width for the Pulse shape) on the left, and the depth on the right.
    // The title and shape have fixed widths, and the readout column is the same width, so the rate and depth sliders line up.
    // The title's tooltip comes from the field, and says which slider the depth moves for that target.
    [CustomPropertyDrawer(typeof(Lfo.Params))]
    public class LfoParamsDrawer : PropertyDrawer
    {
        // Names the live view looks up to place the range readout (second line) and the pulsing dot (first line).
        public const string HeaderName = "lfo-header";
        public const string InfoName = "lfo-info";

        const float k_ShapeWidth = 90f;

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Gray, out var header, out var body, compact: true);
            header.name = HeaderName;

            var shape = property.FindPropertyRelative(nameof(Lfo.Params.shape));
            var pulse = ParamsCard.Field(property, nameof(Lfo.Params.pulseWidth), "◧", 100f);
            var info = new VisualElement
            {
                name = InfoName,
                style = { flexShrink = 1f, minWidth = 0f, flexDirection = FlexDirection.Column }
            };
            info.Add(pulse);

            // The rate slider and the divide dropdown share one spot: the toggle picks which one is shown.
            var sync = property.FindPropertyRelative(nameof(Lfo.Params.clockSync));
            var rate = RateSlider(property);
            var divide = DivideDropdown(property);
            rate.style.flexGrow = 1f;
            divide.style.flexGrow = 1f;
            var rateOrDivide = new VisualElement { style = { flexDirection = FlexDirection.Row, flexGrow = 1f, flexShrink = 1f, minWidth = 0f } };
            rateOrDivide.Add(rate);
            rateOrDivide.Add(divide);

            ParamsCard.Fill(header, ShapeDropdown(property), SyncToggle(sync), rateOrDivide);
            ParamsCard.AddRow(body, info, DepthSlider(property));

            // The pulse width only applies to the Pulse shape, so its control is shown only for that shape.
            pulse.style.display = PulseDisplay(shape);
            root.TrackPropertyValue(shape, _ => pulse.style.display = PulseDisplay(shape));

            ShowRateOrDivide(sync, rate, divide);
            root.TrackPropertyValue(sync, _ => ShowRateOrDivide(sync, rate, divide));
            return root;
        }

        static void ShowRateOrDivide(SerializedProperty sync, VisualElement rate, VisualElement divide)
        {
            rate.style.display = sync.boolValue ? DisplayStyle.None : DisplayStyle.Flex;
            divide.style.display = sync.boolValue ? DisplayStyle.Flex : DisplayStyle.None;
        }

        // The toggle that makes the LFO follow the clock instead of free-running.
        static VisualElement SyncToggle(SerializedProperty sync)
        {
            var control = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexShrink = 0f, paddingRight = 6f } };
            control.Add(new Label("🔗") { tooltip = ParamsCard.LabelTooltip("Sync", sync.tooltip), style = { marginRight = 3f } });
            var toggle = new Toggle { tooltip = "Follow the clock: one cycle lasts one step of the chosen note length, at the rhythm's tempo." };
            toggle.BindProperty(sync);
            control.Add(toggle);
            return control;
        }

        // The note length of one cycle when the LFO follows the clock.
        static VisualElement DivideDropdown(SerializedProperty property)
        {
            var subdivision = property.FindPropertyRelative(nameof(Lfo.Params.subdivision));
            var control = new VisualElement
            {
                style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexShrink = 1f, minWidth = 0f, paddingRight = 6f }
            };
            control.Add(new Label("÷") { tooltip = ParamsCard.LabelTooltip("Divide", subdivision.tooltip), style = { width = ParamsCard.LabelWidth, flexShrink = 0f } });
            control.Add(new PropertyField(subdivision, string.Empty) { style = { flexGrow = 1f, flexShrink = 1f, minWidth = 0f } });
            return control;
        }

        // The shape as a bare drop-down, with no label, at a fixed width.
        static VisualElement ShapeDropdown(SerializedProperty property)
        {
            var control = new VisualElement { style = { minWidth = k_ShapeWidth, flexShrink = 1f } };
            control.Add(new PropertyField(property.FindPropertyRelative(nameof(Lfo.Params.shape)), string.Empty) { style = { flexGrow = 1f, minWidth = 0f } });
            return control;
        }

        // The rate as a log slider with no numeric field. Its range is the [LogRange] on Lfo.Params.rateHz.
        static VisualElement RateSlider(SerializedProperty property)
        {
            var rate = property.FindPropertyRelative(nameof(Lfo.Params.rateHz));
            var attr = (LogRangeAttribute)Attribute.GetCustomAttribute(typeof(Lfo.Params).GetField(nameof(Lfo.Params.rateHz)), typeof(LogRangeAttribute));
            return new ParamSlider(rate, attr.min, attr.max, "⏱", ParamsCard.LabelTooltip("Rate", rate.tooltip), log: true);
        }

        // The depth as a linear slider with no numeric field. Its range is the [Range] on Lfo.Params.depth.
        static VisualElement DepthSlider(SerializedProperty property)
        {
            var depth = property.FindPropertyRelative(nameof(Lfo.Params.depth));
            var attr = (RangeAttribute)Attribute.GetCustomAttribute(typeof(Lfo.Params).GetField(nameof(Lfo.Params.depth)), typeof(RangeAttribute));
            return new ParamSlider(depth, attr.min, attr.max, "🌊", ParamsCard.LabelTooltip("Depth", depth.tooltip));
        }

        static DisplayStyle PulseDisplay(SerializedProperty shape) =>
            (LfoShape)shape.enumValueIndex == LfoShape.Pulse ? DisplayStyle.Flex : DisplayStyle.None;
    }
}
