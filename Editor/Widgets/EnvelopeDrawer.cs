using Dffrnt.AudioKore.Dsp;
using UnityEditor;
using UnityEditor.UIElements;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Draws any serialized Envelope field as a compact row: bold label, a small
    // read-only mini-curve preview, and a "N pts" summary. Double-clicking anywhere
    // on the row opens the Envelope Editor window bound to the field. Works for any
    // Envelope field anywhere, no per-editor wiring (same pattern as ChordDrawer).
    [CustomPropertyDrawer(typeof(Envelope))]
    public class EnvelopeDrawer : PropertyDrawer
    {
        const float k_PreviewHeight = 30f;
        const float k_PreviewWidth = 120f;

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };

            row.Add(new Label(property.displayName) { style = { minWidth = 60f, unityFontStyleAndWeight = FontStyle.Bold } });

            var preview = new VisualElement { style = { width = k_PreviewWidth, height = k_PreviewHeight } };
            var curve = new EnvelopeMiniCurve();
            preview.Add(curve);
            preview.AddToClassList("envelope-preview");
            row.Add(preview);

            var summary = new Label { style = { flexGrow = 1f, unityFontStyleAndWeight = FontStyle.Bold } };
            row.Add(summary);

            void Refresh()
            {
                var envelope = ReadEnvelope(property);
                curve.SetValueWithoutNotify(envelope);
                summary.text = string.Format(
                    "{0} pts   x:0–{1:0.###}   y:{2:0.###}–{3:0.###}",
                    envelope.count, envelope.XLength, envelope.yMin, envelope.yMax);
            }
            Refresh();

            // Double-click anywhere on the row opens the editor window (there is no
            // single-click precedent for these data types; the edit affordance is the
            // whole row, as with a foldout header).
            row.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.clickCount != 2) return;

                EnvelopeEditorWindow.Open(ReadEnvelope(property), envelope =>
                {
                    WriteEnvelope(property, envelope);
                    Refresh();
                }, property);
            });

            // Keep the preview + summary in sync with external changes (Undo, multi-edit).
            row.TrackPropertyValue(property, _ => Refresh());

            return row;
        }

        static Envelope ReadEnvelope(SerializedProperty property)
        {
            var envelope = new Envelope { count = (byte)property.FindPropertyRelative(nameof(Envelope.count)).intValue };
            for (var i = 0; i < Envelope.MaxPoints; i++)
            {
                var p = property.FindPropertyRelative("p" + i);
                if (p == null) continue;
                Envelope.PointAt(ref envelope, i) = new float2(
                    p.FindPropertyRelative(nameof(float2.x)).floatValue,
                    p.FindPropertyRelative(nameof(float2.y)).floatValue);
            }

            // Output range. Assets serialized before these fields existed read back
            // zeroed, which would collapse the output; fall back to the defaults.
            var xLength = property.FindPropertyRelative(nameof(Envelope.xLength));
            var yMin = property.FindPropertyRelative(nameof(Envelope.yMin));
            var yMax = property.FindPropertyRelative(nameof(Envelope.yMax));
            envelope.xLength = xLength != null && xLength.floatValue > 0f ? xLength.floatValue : 1f;
            envelope.yMin = yMin != null ? yMin.floatValue : 0f;
            envelope.yMax = yMax != null ? yMax.floatValue : 1f;
            // A degenerate (min == max == 0) legacy range means "unset": use [0, 1].
            if (Mathf.Approximately(envelope.yMin, 0f) && Mathf.Approximately(envelope.yMax, 0f))
                envelope.yMax = 1f;
            return envelope;
        }

        static void WriteEnvelope(SerializedProperty property, in Envelope envelope)
        {
            property.serializedObject.Update();
            property.FindPropertyRelative(nameof(Envelope.count)).intValue = envelope.count;
            for (var i = 0; i < Envelope.MaxPoints; i++)
            {
                var p = property.FindPropertyRelative("p" + i);
                if (p == null) continue;
                var v = envelope.Point(i);
                p.FindPropertyRelative(nameof(float2.x)).floatValue = v.x;
                p.FindPropertyRelative(nameof(float2.y)).floatValue = v.y;
            }

            var xLength = property.FindPropertyRelative(nameof(Envelope.xLength));
            var yMin = property.FindPropertyRelative(nameof(Envelope.yMin));
            var yMax = property.FindPropertyRelative(nameof(Envelope.yMax));
            if (xLength != null) xLength.floatValue = envelope.xLength;
            if (yMin != null) yMin.floatValue = envelope.yMin;
            if (yMax != null) yMax.floatValue = envelope.yMax;

            property.serializedObject.ApplyModifiedProperties();
        }

        // Read-only mini preview of an envelope: the piecewise-linear curve over the
        // fixed x in [0, 1] window (points whose x falls outside are clipped out) with
        // dots at each visible point and flat holds from the edges.
        public class EnvelopeMiniCurve : VisualElement
        {
            Envelope m_Envelope;

            public EnvelopeMiniCurve()
            {
                generateVisualContent += Draw;
            }

            public void SetValueWithoutNotify(in Envelope envelope)
            {
                m_Envelope = envelope;
                MarkDirtyRepaint();
            }

            void Draw(MeshGenerationContext context)
            {
                var rect = contentRect;
                if (rect.width <= 0f || rect.height <= 0f) return;

                var plot = new Rect(2f, 2f, Mathf.Max(0f, rect.width - 4f), Mathf.Max(0f, rect.height - 4f));
                if (plot.width <= 0f || plot.height <= 0f) return;

                var painter = context.painter2D;
                var palette = WidgetPalette.Default;
                var envelope = m_Envelope;
                var n = (int)envelope.count;

                // Background.
                painter.fillColor = palette.background;
                painter.BeginPath();
                painter.MoveTo(new Vector2(rect.xMin, rect.yMin));
                painter.LineTo(new Vector2(rect.xMax, rect.yMin));
                painter.LineTo(new Vector2(rect.xMax, rect.yMax));
                painter.LineTo(new Vector2(rect.xMin, rect.yMax));
                painter.ClosePath();
                painter.Fill();

                if (n == 0) return;

                // Curve + holds.
                painter.strokeColor = palette.accent;
                painter.lineWidth = 1.5f;
                painter.BeginPath();

                // Flat hold from the plot's left edge to the first visible point.
                var firstVis = -1;
                for (var i = 0; i < n; i++)
                {
                    if (envelope.Point(i).x >= 0f && envelope.Point(i).x <= 1f) { firstVis = i; break; }
                }

                if (firstVis < 0)
                {
                    // No point inside [0,1]; draw the held value across the window.
                    var y = envelope.Point(0).y;
                    painter.MoveTo(new Vector2(plot.xMin, Y(y, plot)));
                    painter.LineTo(new Vector2(plot.xMax, Y(y, plot)));
                }
                else
                {
                    painter.MoveTo(new Vector2(plot.xMin, Y(envelope.Point(firstVis).y, plot)));
                    for (var i = firstVis; i < n; i++)
                    {
                        var p = envelope.Point(i);
                        painter.LineTo(new Vector2(plot.xMin + p.x * plot.width, Y(p.y, plot)));
                    }
                    var lastInside = n - 1;
                    for (var i = n - 1; i >= firstVis; i--)
                        if (envelope.Point(i).x <= 1f) { lastInside = i; break; }
                    painter.LineTo(new Vector2(plot.xMax, Y(envelope.Point(lastInside).y, plot)));
                }

                painter.Stroke();

                // Dots at visible points.
                for (var i = 0; i < n; i++)
                {
                    var p = envelope.Point(i);
                    if (p.x < 0f || p.x > 1f) continue;
                    var dot = new Vector2(plot.xMin + p.x * plot.width, Y(p.y, plot));
                    painter.fillColor = palette.highlight;
                    painter.BeginPath();
                    painter.Arc(dot, 2f, 0f, 360f);
                    painter.Fill();
                }
            }

            static float Y(float dataY, Rect plot) => plot.yMin + (1f - Mathf.Clamp01(dataY)) * plot.height;
        }
    }
}
