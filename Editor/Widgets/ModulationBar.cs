using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // A horizontal bar showing a live modulated value within a fixed range, plus the
    // swing (min..max) it has reached recently. The node streams only the current value
    // (telemetry is "current only"); this widget accumulates the range editor-side with
    // a slow decay so a slow LFO fills its swing over ~1-2s and momentary extremes fade.
    //
    // Repaint is delta-gated: it only redraws when the displayed value actually moves.
    public class ModulationBar : VisualElement
    {
        const float k_Height = 16f;

        string m_Label;
        float m_Min;      // range lower bound (fixed)
        float m_Max;      // range upper bound (fixed)
        string m_Unit;
        bool m_Logarithmic; // map value->position on a log scale (for frequency etc.)

        float m_Current;
        float m_SwingMin = float.MaxValue;
        float m_SwingMax = float.MinValue;

        float m_LastDrawnNorm = -1f;

        public WidgetPalette Palette { get; set; } = WidgetPalette.Default;

        public ModulationBar(string label, float min, float max, string unit = "", bool logarithmic = false)
        {
            m_Label = label;
            m_Min = min;
            m_Max = max;
            m_Unit = unit;
            m_Logarithmic = logarithmic;

            style.height = k_Height;
            style.marginTop = 2f;
            generateVisualContent += Draw;
        }

        // Feed the current modulated value. Accumulates swing and repaints only on change.
        public void SetValue(float value)
        {
            m_Current = value;

            // Decay the swing toward the current value so it tracks slowly, then expand
            // to include the new sample. Net effect: recent range, extremes fade.
            const float decay = 0.02f;
            if (m_SwingMin == float.MaxValue) { m_SwingMin = value; m_SwingMax = value; }
            else
            {
                m_SwingMin = Mathf.Lerp(m_SwingMin, m_Current, decay);
                m_SwingMax = Mathf.Lerp(m_SwingMax, m_Current, decay);
                m_SwingMin = Mathf.Min(m_SwingMin, value);
                m_SwingMax = Mathf.Max(m_SwingMax, value);
            }

            var norm = Norm(value);
            if (Mathf.Approximately(norm, m_LastDrawnNorm)) return;
            m_LastDrawnNorm = norm;
            MarkDirtyRepaint();
        }

        float Norm(float v)
        {
            if (m_Max <= m_Min) return 0f;

            if (m_Logarithmic && m_Min > 0f) return new LogScale(m_Min, m_Max).ToNormal(v);

            return Mathf.Clamp01((v - m_Min) / (m_Max - m_Min));
        }

        void Draw(MeshGenerationContext context)
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;

            var painter = context.painter2D;
            var palette = Palette;

            // Track background.
            FillRect(painter, new Rect(0f, 0f, rect.width, rect.height), palette.background);

            // Swing band (where the value has been ranging).
            var sMin = Norm(m_SwingMin) * rect.width;
            var sMax = Norm(m_SwingMax) * rect.width;
            if (sMax > sMin)
            {
                var band = palette.muted;
                band.a *= 0.4f;
                FillRect(painter, new Rect(sMin, 0f, sMax - sMin, rect.height), band);
            }

            // Current value fill from the left.
            var x = Norm(m_Current) * rect.width;
            FillRect(painter, new Rect(0f, 0f, x, rect.height), WithAlpha(palette.accent, 0.5f));

            // Current value marker line.
            painter.strokeColor = palette.highlight;
            painter.lineWidth = 2f;
            painter.BeginPath();
            painter.MoveTo(new Vector2(x, 0f));
            painter.LineTo(new Vector2(x, rect.height));
            painter.Stroke();
        }

        // Painter2D can't draw text, so the number is exposed as the Readout property;
        // editors that want it should display it next to the bar.
        public string Readout => $"{m_Label}  {m_Current:0.#}{m_Unit}";

        static Color WithAlpha(Color c, float a) { c.a = a; return c; }

        static void FillRect(Painter2D painter, Rect rect, Color colour)
        {
            if (rect.width <= 0f) return;
            painter.fillColor = colour;
            painter.BeginPath();
            painter.MoveTo(new Vector2(rect.xMin, rect.yMin));
            painter.LineTo(new Vector2(rect.xMax, rect.yMin));
            painter.LineTo(new Vector2(rect.xMax, rect.yMax));
            painter.LineTo(new Vector2(rect.xMin, rect.yMax));
            painter.ClosePath();
            painter.Fill();
        }
    }
}
