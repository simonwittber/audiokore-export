using Dffrnt.AudioKore.Dsp;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    [CustomPropertyDrawer(typeof(Equalizer.Params))]
    public class EqualizerParamsDrawer : PropertyDrawer
    {
        static readonly string[] s_BandNames = { nameof(Equalizer.Params.low), nameof(Equalizer.Params.lowMid), nameof(Equalizer.Params.highMid), nameof(Equalizer.Params.high) };

        const int k_SpectrumPollMs = 33;

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = new VisualElement();

            // The title shares the top line with the Reset and bypass buttons, which sit at the right.
            // The custom drawer only renders the EQ curve, so the bypass toggle is added here explicitly
            // (auto-iteration is bypassed here).
            var bypass = property.FindPropertyRelative(ParamsDrawer.BypassField);
            var titleRow = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            titleRow.Add(new Label(property.displayName) { style = { unityFontStyleAndWeight = FontStyle.Bold, flexGrow = 1f } });

            var body = new VisualElement();

            var curve = new EqCurve();
            curve.SetSampleRate(AudioSettings.GetConfiguration().sampleRate);
            curve.SetValueWithoutNotify(ReadBands(property));

            curve.changed += bands => WriteBands(property, bands);
            body.Add(curve);

            // The curve's spectrum background: a feeder polls the picked driver's capture ring at
            // ~30 fps and feeds the levels behind the response curve (it early-outs once the curve
            // leaves its panel, so a rebuilt body's stale feeders cost nothing).
            var spectrum = new EqSpectrum(curve);
            root.schedule.Execute(spectrum.Poll).Every(k_SpectrumPollMs);

            titleRow.Add(new Button(() => ResetGains(property, curve))
            {
                text = "Reset",
                tooltip = "Set every band's gain to 0 dB (flat). Frequencies, types and Q stay as they are.",
                style = { flexShrink = 0f }
            });
            if (bypass != null) titleRow.Add(BypassButton.Create(bypass));
            root.Add(titleRow);
            root.Add(body);

            root.Bind(property.serializedObject);
            BypassGate.Apply(root, bypass, body);

            return root;
        }

        // Sets every band's gain to 0 dB and shows it on the curve. Frequencies, types and Q are kept.
        static void ResetGains(SerializedProperty property, EqCurve curve)
        {
            var bands = ReadBands(property);
            for (var i = 0; i < bands.Length; i++)
                bands[i] = new EqCurveBand(bands[i].type, bands[i].frequencyHz, 0f, bands[i].q);
            WriteBands(property, bands);
            curve.SetValueWithoutNotify(bands);
        }

        static EqCurveBand[] ReadBands(SerializedProperty property)
        {
            var bands = new EqCurveBand[EqCurve.BandCount];
            for (var i = 0; i < s_BandNames.Length; i++)
            {
                var band = property.FindPropertyRelative(s_BandNames[i]);
                bands[i] = new EqCurveBand(
                    (EqCurveBandType)band.FindPropertyRelative(nameof(EqBand.type)).enumValueIndex,
                    band.FindPropertyRelative(nameof(EqBand.frequencyHz)).floatValue,
                    band.FindPropertyRelative(nameof(EqBand.gainDb)).floatValue,
                    band.FindPropertyRelative(nameof(EqBand.q)).floatValue);
            }
            return bands;
        }

        static void WriteBands(SerializedProperty property, EqCurveBand[] bands)
        {
            property.serializedObject.Update();
            for (var i = 0; i < s_BandNames.Length && i < bands.Length; i++)
            {
                var band = property.FindPropertyRelative(s_BandNames[i]);
                band.FindPropertyRelative(nameof(EqBand.type)).enumValueIndex = (int)bands[i].type;
                band.FindPropertyRelative(nameof(EqBand.frequencyHz)).floatValue = bands[i].frequencyHz;
                band.FindPropertyRelative(nameof(EqBand.gainDb)).floatValue = bands[i].gainDb;
                band.FindPropertyRelative(nameof(EqBand.q)).floatValue = bands[i].q;
            }
            property.serializedObject.ApplyModifiedProperties();
        }
    }
}
