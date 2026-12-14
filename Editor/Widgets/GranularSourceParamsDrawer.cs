using Dffrnt.AudioKore.Dsp;
using UnityEditor;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Card for the sources' reference notes. The source slider and its height are on the waveform view.
    // Each source's alignment is the slider under its waveform. Same style as the other cards (see ParamsCard).
    [CustomPropertyDrawer(typeof(Granular.SourceParams))]
    public class GranularSourceParamsDrawer : PropertyDrawer
    {
        static readonly string[] k_Components = { "x", "y", "z", "w" };

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Amber, out var header, out var body);
            root.Q<Label>().text = "Sources";
            for (var i = 0; i < Granular.Sources; i++)
            {
                var row = ParamsCard.Field(property, "referenceNotes." + k_Components[i], "🎼");
                row.Q<Label>().tooltip = "Reference note " + (i + 1) + ": the MIDI note this source sounds at.";
                ParamsCard.AddRow(body, row);
            }
            return root;
        }
    }
}
