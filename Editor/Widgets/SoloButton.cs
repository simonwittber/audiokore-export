using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // A card header's solo button: lights the layer up alone. Bound to the layer's 'solo' bool
    // (see ParamsDrawer.SoloProperty), so undo, preset switches and multi-edit stay in sync —
    // the same contract as BypassButton.
    public static class SoloButton
    {
        public const float Width = 28f;

        public static Button Create(SerializedProperty solo)
        {
            var serializedObject = solo.serializedObject;
            var path = solo.propertyPath;

            var button = new Button
            {
                tooltip = "Solo: this layer's raw output alone feeds the limiter and crossover, and every other layer falls silent",
                style =
                {
                    width = Width, height = 18f, flexShrink = 0f,
                    marginLeft = 8f,
                    fontSize = 10f, unityFontStyleAndWeight = FontStyle.Bold
                }
            };

            void Show(bool value)
            {
                button.text = "S";
                button.style.backgroundColor = value ? new Color(0.85f, 0.72f, 0.15f) : new Color(0.3f, 0.3f, 0.3f);
                button.style.color = value ? Color.black : new Color(0.7f, 0.7f, 0.7f);
            }

            button.clicked += () =>
            {
                serializedObject.Update();
                var property = serializedObject.FindProperty(path);
                property.boolValue = !property.boolValue;
                serializedObject.ApplyModifiedProperties();
                Show(property.boolValue);
            };

            Show(solo.boolValue);

            // Follow external changes too (Undo, preset switches, multi-edit).
            button.TrackPropertyValue(solo, p => Show(p.boolValue));
            return button;
        }
    }
}
