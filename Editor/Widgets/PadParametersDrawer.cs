using Dffrnt.AudioKore.Generation;
using UnityEditor;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    [CustomPropertyDrawer(typeof(PadParameters))]
    public class PadParametersDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            return new PadParametersEditor(property, null);
        }
    }
}
