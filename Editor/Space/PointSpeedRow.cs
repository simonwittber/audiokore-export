using Dffrnt.Analysis;
using Dffrnt.AudioKore.Driver;
using Dffrnt.AudioKore.Editor;
using Dffrnt.AudioKore.Editor.Widgets;
using Dffrnt.AudioKore.Space;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore
{
    // A spawn point's speed row (engines A/B): the log speed slider plus the tune button.
    // The ♪ button opens a menu of C notes; picking one measures the source's pitch where
    // the point's grains are reading right now (the live, LFO-swept position while the
    // driver plays, the set position otherwise) and sets the point's speed so the point's
    // material sounds as that C note before the chord's transposition — the same contract
    // as a C-tuned clip, restored point by point. Undo flows through the SerializedObject,
    // like every other card control.
    public static class PointSpeedRow
    {
        public static VisualElement Create(SerializedProperty speed)
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexShrink = 1f, minWidth = 0f, paddingRight = 6f } };
            // The ⚡ rides the slider's own built-in label, so one element owns the hover.
            var slider = new ParamSlider(speed, SpaceEngine.Point.MinSpeed, SpaceEngine.Point.MaxSpeed,
                "⚡", ParamsCard.LabelTooltip("Speed", speed.tooltip), log: true, showField: true);
            slider.style.flexGrow = 1f;
            row.Add(slider);

            var tune = new Button(() => Tune(row, speed))
            {
                text = "♪",
                tooltip = "Tune this point to a C note: pick one from the menu and the point's speed is set so its grains play that note (measured from the source where they are reading now)."
            };
            tune.style.width = 22f;
            tune.style.height = 18f;
            tune.style.flexShrink = 0f;
            tune.style.marginLeft = 4f;
            tune.style.fontSize = 10f;
            tune.style.unityFontStyleAndWeight = FontStyle.Bold;
            row.Add(tune);
            return row;
        }

        // Which engine and point the speed property belongs to, from its path
        // (…engineA.points.p1.speed): the engine's params path prefix, the point index,
        // and the settings' source index that engine reads (A -> 0, B -> 1).
        static bool Locate(SerializedProperty speed, out string enginePath, out int pointIndex, out int sourceIndex)
        {
            enginePath = null;
            pointIndex = -1;
            sourceIndex = -1;
            var path = speed.propertyPath;
            foreach (var engine in new[] { "engineA", "engineB" })
            {
                var at = path.IndexOf("." + engine + ".points.p");
                if (at < 0) continue;
                var after = path.Substring(at + 1 + engine.Length + ".points.p".Length); // "1.speed"
                if (after.Length < 2 || after[0] < '0' || after[0] > '3' || after[1] != '.') return false;
                enginePath = path.Substring(0, at + 1 + engine.Length);
                pointIndex = after[0] - '0';
                sourceIndex = engine[engine.Length - 1] - 'A';
                return true;
            }
            return false;
        }

        // The point's path for a leaf of it: the speed property's own path ends
        // "…points.pN.speed", so stripping the leaf leaves the point's prefix.
        static string PointLeaf(SerializedProperty speed, string leaf) =>
            speed.propertyPath.Substring(0, speed.propertyPath.Length - "speed".Length) + leaf;

        static void Tune(VisualElement anchor, SerializedProperty speed)
        {
            if (!Locate(speed, out var enginePath, out var pointIndex, out var sourceIndex)) return;

            var menu = new GenericMenu();
            for (var octave = 1; octave <= 7; octave++)
            {
                var targetMidi = 12 * (octave + 1); // C1 = 24 … C7 = 96
                menu.AddItem(new GUIContent("C" + octave), false,
                    () => Apply(anchor, speed, enginePath, pointIndex, sourceIndex, targetMidi));
            }
            menu.ShowAsContext();
        }

        static void Apply(VisualElement anchor, SerializedProperty speed, string enginePath, int pointIndex, int sourceIndex, int targetMidi)
        {
            var so = speed.serializedObject;
            so.Update();

            // The point's position: the live, LFO-swept one while the driver plays (that is
            // where the sounding grains are reading), the set value otherwise.
            var driver = InstrumentWindow.PickedDriver as SpaceInstrumentDriver;
            var position = so.FindProperty(PointLeaf(speed, "position.value"))?.floatValue ?? 0.5f;
            if (driver != null && driver.IsMetering)
            {
                var t = driver.LiveTelemetry;
                var points = sourceIndex == 0 ? t.engineA.points : t.engineB.points;
                position = pointIndex == 0 ? points.p0.position
                    : pointIndex == 1 ? points.p1.position
                    : pointIndex == 2 ? points.p2.position
                    : points.p3.position;
            }

            // The mono source: the baked buffer of the live instance, else the settings' clip.
            float[] mono = null;
            var rate = 0;
            if (driver != null)
            {
                var baked = driver.GetSourceSamples(sourceIndex);
                if (baked.IsCreated && baked.Length > 0)
                {
                    mono = new float[baked.Length];
                    for (var i = 0; i < baked.Length; i++) mono[i] = baked[i];
                    rate = driver.OutputSampleRate;
                }
            }
            if (mono == null)
            {
                var clips = (so.targetObject as InstrumentSettings<SpaceInstrument.Params>)?.clips;
                var clip = driver != null ? driver.GetSourceClip(sourceIndex)
                    : clips != null && sourceIndex < clips.Length ? clips[sourceIndex] : null;
                if (clip != null)
                {
                    mono = new float[clip.samples];
                    clip.GetData(mono, 0);
                    rate = clip.frequency;
                }
            }
            if (mono == null || mono.Length == 0 || rate <= 0)
            {
                Flash.Show(anchor, "This engine has no source clip assigned, so there is nothing to measure. Assign one and try again.", warn: true);
                return;
            }

            // The analysis window: a few grain lengths centred on the read position, at
            // least ~a quarter second (low fundamentals need many cycles), at most two.
            var lengthMs = so.FindProperty(enginePath + ".lengthMs")?.floatValue ?? 120f;
            var centre = Mathf.Clamp(position, 0f, 1f) * (mono.Length - 1);
            var window = Mathf.Clamp(
                Mathf.Max(Mathf.RoundToInt(lengthMs * 0.003f * rate), rate / 4),
                rate / 20, Mathf.Min(rate * 2, mono.Length));
            var start = Mathf.Clamp(Mathf.RoundToInt(centre - window * 0.5f), 0, mono.Length - window);
            var slice = new float[window];
            System.Array.Copy(mono, start, slice, 0, window);

            var estimate = PitchDetector.Analyse(slice, rate);
            if (!estimate.IsPitched)
            {
                Flash.Show(anchor, "The source around this point's read position measures as unpitched (" + estimate + "). Speed cannot tune noise to a note.", warn: true);
                return;
            }

            // The speed: from the measured pitch to the chosen C, in octaves — the whole
            // chain (engine base × point) does the transposing, so the point's own speed
            // gets whatever the engine's base speed leaves of it.
            var engineSpeed = so.FindProperty(enginePath + ".speed")?.floatValue ?? 1f;
            var semitones = targetMidi - (69f + 12f * math.log2(estimate.frequencyHz / 440f));
            var wanted = math.exp2(semitones / 12f) / math.max(engineSpeed, 1e-4f);
            var clamped = math.clamp(wanted, SpaceEngine.Point.MinSpeed, SpaceEngine.Point.MaxSpeed);

            speed.floatValue = clamped;
            so.ApplyModifiedProperties();

            if (math.abs(clamped - wanted) > 1e-4f)
                Flash.Show(anchor,
                    $"Tuning to C{targetMidi / 12 - 1} needs a point speed of {wanted:0.000}×, outside the slider's " +
                    $"{SpaceEngine.Point.MinSpeed:0.####}–{SpaceEngine.Point.MaxSpeed:0.##} range. Set to {clamped:0.000}× — the point lands " +
                    $"{12f * math.log2(wanted / clamped):0.0} semitones off; move the engine's base speed too if you need the rest.",
                    warn: true);
        }
    }
}
