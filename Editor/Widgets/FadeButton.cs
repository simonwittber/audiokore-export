using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // A card header's fade button: fades the layer in or out over the instrument's fade
    // length (beats). Bound to the layer's 'fade' bool (see ParamsDrawer.FadeProperty), so
    // undo, preset switches and multi-edit stay in sync — the same contract as SoloButton.
    // It lights while the layer is faded out (the flag on); the render slews the layer's
    // gain toward the flag over the configured beats.
    public static class FadeButton
    {
        public const float Width = 28f;

        public static Button Create(SerializedProperty fade)
        {
            var serializedObject = fade.serializedObject;
            var path = fade.propertyPath;

            var button = new Button
            {
                tooltip = "Fade: this layer fades in or out over the instrument's fade length (beats, set on the instrument card) instead of switching. Lights while the layer is faded out.",
                style =
                {
                    width = Width, height = 18f, flexShrink = 0f,
                    marginLeft = 8f,
                    fontSize = 10f, unityFontStyleAndWeight = FontStyle.Bold
                }
            };

            void Show(bool value)
            {
                button.text = "F";
                button.style.backgroundColor = value ? new Color(0.30f, 0.55f, 0.85f) : new Color(0.3f, 0.3f, 0.3f);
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

            Show(fade.boolValue);

            // Follow external changes too (Undo, preset switches, multi-edit).
            button.TrackPropertyValue(fade, p => Show(p.boolValue));
            return button;
        }
    }
}