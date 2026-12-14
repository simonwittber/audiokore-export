using Dffrnt.AudioKore.Dsp;
using UnityEditor;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Compact card drawer in the same style as the other effect cards (see ParamsCard).
    // The machine popup lives in the header next to the beep button; every knob is a slider
    // (the tooltips come from the params' own [Tooltip] attributes, which ParamSlider falls
    // back to), and the machine-specific knobs (Drive for the spring, Shimmer for
    // shimmer/cloud) sit on their own row.
    [CustomPropertyDrawer(typeof(BigSky.Params))]
    public class BigSkyParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Indigo, out var header, out var body);
            ParamsCard.Fill(header, ParamsCard.Field(property, nameof(BigSky.Params.machine), "☰"));
            header.Add(BeepButton(property));
            ParamsCard.AddRow(body,
                ParamsCard.Slider(property, nameof(BigSky.Params.size), "🏠", null, BigSky.MinSize, BigSky.MaxSize),
                ParamsCard.Slider(property, nameof(BigSky.Params.preDelayMs), "🕰", null, 0f, BigSky.MaxPreDelayMs));
            ParamsCard.AddRow(body,
                ParamsCard.Slider(property, nameof(BigSky.Params.decay), "🍂", null, 0f, 1f),
                ParamsCard.Slider(property, nameof(BigSky.Params.damping), "🧯", null, 0f, 1f));
            ParamsCard.AddRow(body,
                ParamsCard.Slider(property, nameof(BigSky.Params.modulation), "🌊", null, 0f, 1f),
                ParamsCard.Slider(property, nameof(BigSky.Params.width), "↔", null, 0f, 1f));
            ParamsCard.AddRow(body,
                ParamsCard.Slider(property, nameof(BigSky.Params.drive), "🔥", null, 0f, 1f),
                ParamsCard.Slider(property, nameof(BigSky.Params.shimmer), "✨", null, 0f, 1f));
            ParamsCard.AddRow(body,
                ParamsCard.Field(property, nameof(BigSky.Params.freeze), "🧊"),
                ParamsCard.Slider(property, nameof(BigSky.Params.mix), "☯", null, 0f, 1f));
            return root;
        }

        // The 🔔 button: it bumps the params' beep counter, which the reverb watches and answers
        // with a short test tone, so the reverb's settings can be heard without a signal.
        static VisualElement BeepButton(SerializedProperty node)
        {
            var serializedObject = node.serializedObject;
            var path = node.propertyPath;
            var button = new Button
            {
                text = "🔔",
                tooltip = "Fire a short test beep into the reverb, so its settings can be heard without a signal.",
                style =
                {
                    width = 26f, height = 18f, flexShrink = 0f, marginLeft = 8f,
                    paddingLeft = 0f, paddingRight = 0f, paddingTop = 0f, paddingBottom = 0f,
                    fontSize = 10f
                }
            };
            button.clicked += () =>
            {
                serializedObject.Update();
                var beep = serializedObject.FindProperty(path).FindPropertyRelative("beep");
                if (beep != null) beep.longValue++;
                serializedObject.ApplyModifiedProperties();
            };
            return button;
        }
    }
}
