using Dffrnt.AudioKore.Editor.Widgets;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor
{
    // The shared settings body: the source clips, the auto-generated parameter cards (from
    // the params' attributes), and the preset row (store / apply / delete). Both the settings
    // asset inspector and the instrument window render through this, so the two always look
    // the same.
    public static class InstrumentSettingsView
    {
        // Makes the live-modulation overlay for the slider built at 'path' (the full serialized
        // property path, e.g. "parameters.engineA.points.p0.cutoffHz"); null = no
        // marker for that slider. The window supplies this from the picked driver's telemetry
        // (via the instrument editor's Markers); the settings-asset inspector passes none.
        public delegate SliderBandOverlay MarkerFactory(string path, ParamSlider slider);

        // Reads a live int for the widget built at 'path' from the picked driver's generated
        // telemetry resolver (the gate arp pattern strip's playhead: the cell the arp is in).
        // false = no live value (no driver picked, or the path pairs with none). The
        // settings-asset inspector passes none.
        public delegate bool LiveInt(string path, out int value);

        // Reads a live float for the widget built at 'path' (the engine cards' CPU shares,
        // resolved as "telemetry.<field>"). false = no live value — no driver picked, or the
        // path resolves to none.
        public delegate bool LiveFloat(string path, out float value);

        public static VisualElement Create(SerializedObject settings, MarkerFactory markers = null, LiveInt live = null, LiveFloat liveFloat = null)
        {
            var root = new VisualElement { style = { flexDirection = FlexDirection.Column } };

            var clips = settings.FindProperty("clips");
            if (clips != null)
                root.Add(new PropertyField(clips));

            var parameters = settings.FindProperty("parameters");
            if (parameters != null)
                root.Add(NodeCardBuilder.Card(parameters, markers, live, liveFloat));

            var presets = settings.FindProperty("presets");
            if (presets != null)
                root.Add(InstrumentPresetRow.Create(settings, presets));

            // The hover tooltip layer: Unity's built-in tooltip display does not fire in the
            // instrument window, so the layer shows the cards' tooltips itself.
            TooltipLayer.Attach(root);

            return root;
        }
    }
}
