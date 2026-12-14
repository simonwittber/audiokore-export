using Dffrnt.AudioKore.Dsp;
using UnityEditor;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Compact card drawer in the same style as the other effect cards (see ParamsCard).
    [CustomPropertyDrawer(typeof(Compressor.Params))]
    public class CompressorParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            // One row of plain number boxes (no sliders) so every setting is visible at a glance.
            var root = ParamsCard.Create(property, ParamsCard.Teal, out var header, out _);
            ParamsCard.Fill(header,
                ParamsCard.Number(property, "thresholdDb", "🚩"),
                ParamsCard.Number(property, "ratio", "R"),
                ParamsCard.Number(property, "attackMs", "🚀"),
                ParamsCard.Number(property, "releaseMs", "🕊"),
                ParamsCard.Number(property, "makeupDb", "🔊"),
                ParamsCard.Number(property, "amount", "💪"));
            return root;
        }
    }

    [CustomPropertyDrawer(typeof(Limiter.Params))]
    public class LimiterParamsDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = ParamsCard.Create(property, ParamsCard.Red, out var header, out var body);
            ParamsCard.Fill(header, ParamsCard.Field(property, "ceilingDb", "🔝"), ParamsCard.Field(property, "releaseMs", "🕊"));
            ParamsCard.AddRow(body, ParamsCard.Field(property, "driveDb", "🔥"), ParamsCard.Field(property, "lookaheadMs", "👁"));
            return root;
        }
    }
}
