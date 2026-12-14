using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Renders a [LogRange] float as a logarithmic slider plus a numeric field.
    // The slider works in normalized 0..1 log space; the float field shows/accepts the
    // real value. Both stay in sync and write back to the serialized property.
    [CustomPropertyDrawer(typeof(LogRangeAttribute))]
    public class LogRangeDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var attr = (LogRangeAttribute)attribute;

            if (property.propertyType != SerializedPropertyType.Float)
                return new PropertyField(property); // fall back for non-float

            // A zero minimum (e.g. [LogRange(0f, 20f)]) is floored inside LogScale, so the slider never takes log(0).
            var scale = new LogScale(attr.min, attr.max);

            float ToNorm(float v) => scale.ToNormal(v);
            float FromNorm(float t) => scale.FromNormal(t);

            var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };

            var slider = new Slider(preferredLabel, 0f, 1f) { style = { flexGrow = 1f }, tooltip = ParamsCard.LabelTooltip(property) };
            slider.SetValueWithoutNotify(ToNorm(property.floatValue));

            var field = new FloatField { style = { width = 70f } };
            field.SetValueWithoutNotify(property.floatValue);

            slider.RegisterValueChangedCallback(evt =>
            {
                var v = FromNorm(evt.newValue);
                property.floatValue = v;
                property.serializedObject.ApplyModifiedProperties();
                field.SetValueWithoutNotify(v);
            });

            field.RegisterValueChangedCallback(evt =>
            {
                var v = Mathf.Clamp(evt.newValue, attr.min, attr.max);
                property.floatValue = v;
                property.serializedObject.ApplyModifiedProperties();
                field.SetValueWithoutNotify(v);
                slider.SetValueWithoutNotify(ToNorm(v));
            });

            // Keep in sync with external changes (Undo, animation, multi-edit).
            row.TrackPropertyValue(property, p =>
            {
                slider.SetValueWithoutNotify(ToNorm(p.floatValue));
                field.SetValueWithoutNotify(p.floatValue);
            });

            row.Add(slider);
            row.Add(field);
            return row;
        }
    }
}
