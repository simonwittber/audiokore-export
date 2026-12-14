using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // A small ON/OFF button for a Params struct's bypass field, used by every drawer instead of a plain checkbox.
    // ON (green) means the section is active; OFF (gray) means it is bypassed.
    // Clicking writes through the serialized property, so Undo and multi-object editing work as usual.
    public static class BypassButton
    {
        public const float Width = 40f;

        public static Button Create(SerializedProperty bypass, bool offWhenTrue = true)
        {
            var serializedObject = bypass.serializedObject;
            var path = bypass.propertyPath;

            var button = new Button
            {
                tooltip = "Turn this card on or off",
                style =
                {
                    width = Width, height = 18f, flexShrink = 0f,
                    marginLeft = 8f, marginRight = 6f,
                    fontSize = 10f, unityFontStyleAndWeight = FontStyle.Bold
                }
            };

            void Show(bool value)
            {
                var off = value == offWhenTrue;
                button.text = off ? "OFF" : "ON";
                button.style.backgroundColor = off ? new Color(0.3f, 0.3f, 0.3f) : new Color(0.25f, 0.55f, 0.3f);
                button.style.color = off ? new Color(0.7f, 0.7f, 0.7f) : Color.white;
            }

            button.clicked += () =>
            {
                serializedObject.Update();
                var property = serializedObject.FindProperty(path);
                property.boolValue = !property.boolValue;
                serializedObject.ApplyModifiedProperties();
                Show(property.boolValue);
            };

            Show(bypass.boolValue);

            // Follow external changes too (Undo, preset switches, multi-edit).
            button.TrackPropertyValue(bypass, p => Show(p.boolValue));
            return button;
        }
    }
}
