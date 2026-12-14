using Dffrnt.AudioKore.Sources;
using UnityEditor;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    [CustomPropertyDrawer(typeof(PitchSet))]
    public class PitchSetDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            return new PitchSetEditor(property, null);
        }
    }
}
