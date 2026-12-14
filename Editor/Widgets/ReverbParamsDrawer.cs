using Dffrnt.AudioKore.Dsp;
using UnityEditor;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Compact card drawer in the same style as the other effect cards (see ParamsCard).
    [CustomPropertyDrawer(typeof(Reverb.Params))]
    public class ReverbParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Purple, out var header, out var body);
            ParamsCard.Fill(header, ParamsCard.Field(property, "size", "🏠"));
            header.Add(BeepButton(property));
            ParamsCard.AddRow(body, ParamsCard.Field(property, "decay", "🍂"), ParamsCard.Field(property, "damping", "🧯"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, "modulation", "🌊"), ParamsCard.Field(property, "shimmer", "✨"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, "width", "↔"), ParamsCard.Field(property, "mix", "☯"));
            return root;
        }

        // The 🔔 button: it bumps the params' beep counter, which the reverb watches and answers
        // with a short test tone, so the reverb's settings can be heard without a signal.
        static VisualElement BeepButton(SerializedProperty reverb)
        {
            var serializedObject = reverb.serializedObject;
            var path = reverb.propertyPath;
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
