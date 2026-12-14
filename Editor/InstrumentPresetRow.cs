using UnityEditor;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor
{
    // The preset row shared by the settings inspector and the instrument window: one line per
    // stored preset (apply / delete) plus a button that stores a copy of the live settings.
    // Presets are full copies of the settings' parameters tree; applying one copies it straight
    // into the live settings (there is no blending).
    public static class InstrumentPresetRow
    {
        public static VisualElement Create(SerializedObject settings, SerializedProperty presets)
        {
            var root = new VisualElement { style = { flexDirection = FlexDirection.Column, marginTop = 6f } };
            for (var i = 0; i < presets.arraySize; i++)
            {
                var index = i;
                var line = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
                line.Add(new Label("Preset " + (index + 1)) { style = { width = 70f, flexShrink = 0f } });
                line.Add(new Button(() => Apply(settings, presets, index)) { text = "Apply", style = { marginRight = 4f } });
                line.Add(new Button(() => Delete(settings, presets, index)) { text = "Delete" });
                root.Add(line);
            }
            root.Add(new Button(() => Save(settings, presets)) { text = "Save current settings", style = { marginTop = 4f } });
            return root;
        }

        // Stores a copy of the live settings as a new preset.
        static void Save(SerializedObject settings, SerializedProperty presets)
        {
            var parameters = settings.FindProperty("parameters");
            if (parameters == null) return;
            presets.arraySize++;
            Copy(presets.GetArrayElementAtIndex(presets.arraySize - 1), parameters);
            settings.ApplyModifiedProperties();
        }

        // Copies a stored preset straight into the live settings.
        static void Apply(SerializedObject settings, SerializedProperty presets, int index)
        {
            var parameters = settings.FindProperty("parameters");
            if (parameters == null) return;
            Copy(parameters, presets.GetArrayElementAtIndex(index));
            settings.ApplyModifiedProperties();
        }

        static void Delete(SerializedObject settings, SerializedProperty presets, int index)
        {
            presets.DeleteArrayElementAtIndex(index);
            settings.ApplyModifiedProperties();
        }

        // Copies the value of 'src' into 'dst': scalars directly, structs and arrays field by field.
        static void Copy(SerializedProperty dst, SerializedProperty src)
        {
            if (dst.isArray)
            {
                dst.arraySize = src.arraySize;
                for (var i = 0; i < src.arraySize; i++)
                    Copy(dst.GetArrayElementAtIndex(i), src.GetArrayElementAtIndex(i));
                return;
            }

            if (!dst.hasVisibleChildren) // a leaf (a scalar): copy its value
            {
                switch (dst.propertyType)
                {
                    case SerializedPropertyType.String: dst.stringValue = src.stringValue; break;
                    case SerializedPropertyType.Integer: dst.intValue = src.intValue; break;
                    case SerializedPropertyType.Float: dst.floatValue = src.floatValue; break;
                    case SerializedPropertyType.Boolean: dst.boolValue = src.boolValue; break;
                    case SerializedPropertyType.Enum: dst.enumValueIndex = src.enumValueIndex; break;
                    case SerializedPropertyType.ObjectReference: dst.objectReferenceValue = src.objectReferenceValue; break;
                    default: break;
                }
                return;
            }

            // A struct (or vector): walk the source's direct children and address each one on the
            // destination by relative path (walking both sides with GetEndProperty desyncs, because
            // an array element's end property is not the end of its fields' subtrees).
            var srcEnd = src.GetEndProperty();
            var it = src.Copy();
            if (it.NextVisible(true))
            {
                while (true)
                {
                    var child = it;
                    Copy(dst.FindPropertyRelative(child.name), child);
                    var next = child.GetEndProperty();
                    if (next.propertyPath == srcEnd.propertyPath) break;
                    it = next;
                }
            }
        }
    }
}
