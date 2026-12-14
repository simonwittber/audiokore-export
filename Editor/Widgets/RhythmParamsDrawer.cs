using Dffrnt.AudioKore.Dsp;
using UnityEditor;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Rhythm card: the tempo the grid clocks run on. The steps are the rhythm LFO, and its divider is on its own card.
    [CustomPropertyDrawer(typeof(Rhythm.Params))]
    public class RhythmParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Amber, out var header, out _);
            ParamsCard.Fill(header, ParamsCard.Field(property, "bpm", "🥁"));
            return root;
        }
    }
}
