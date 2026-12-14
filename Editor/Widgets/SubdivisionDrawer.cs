using System;
using System.Collections.Generic;
using Dffrnt.AudioKore.Dsp;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Every note-length (Divide) drop-down: the longest note first, down to the shortest.
    // The saved value is still the enum value, so the order here is only how the list is shown.
    // The longest three read "4x Whole", "3x Whole" and "2x Whole".
    [CustomPropertyDrawer(typeof(Subdivision))]
    public class SubdivisionDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var order = (Subdivision[])Enum.GetValues(typeof(Subdivision));
            Array.Sort(order, (a, b) => Clock.TicksFor(b).CompareTo(Clock.TicksFor(a)));

            var names = new List<string>();
            foreach (var subdivision in order) names.Add(NameOf(subdivision));

            var field = new DropdownField(preferredLabel, names, IndexOf(order, property.enumValueIndex)) { style = { flexGrow = 1f, minWidth = 0f } };
            field.RegisterValueChangedCallback(evt =>
            {
                property.enumValueIndex = (int)order[field.index];
                property.serializedObject.ApplyModifiedProperties();
            });

            // Keep in sync with external changes (Undo, another view of the same value).
            field.TrackPropertyValue(property, p => field.SetValueWithoutNotify(names[IndexOf(order, p.enumValueIndex)]));
            return field;
        }

        static int IndexOf(Subdivision[] order, int enumValueIndex)
        {
            for (var i = 0; i < order.Length; i++)
                if ((int)order[i] == enumValueIndex) return i;
            return 0;
        }

        static string NameOf(Subdivision subdivision)
        {
            switch (subdivision)
            {
                case Subdivision.DoubleWhole: return "2x Whole";
                case Subdivision.TripleWhole: return "3x Whole";
                case Subdivision.QuadrupleWhole: return "4x Whole";
                default: return ObjectNames.NicifyVariableName(subdivision.ToString());
            }
        }
    }
}
