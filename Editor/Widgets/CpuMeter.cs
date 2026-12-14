using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // CPU load meter: one vertical bar on a 0..100% scale, rising from the bottom.
    // The solid bar is the average load; the thin line is the peak, which the driver reports.
    // Red once the average passes 80%, so an overloaded instrument stands out.
    public class CpuMeter : VisualElement
    {
        public const float Width = 8f;
        const float k_HotPercent = 80f;

        float m_Average;
        float m_Peak;

        public WidgetPalette Palette { get; set; } = WidgetPalette.Default;

        public CpuMeter()
        {
            style.width = Width;
            style.flexShrink = 0f;
            generateVisualContent += Draw;
        }

        // Loads in percent of the audio budget (0..100).
        public void SetLoad(float averagePercent, float peakPercent)
        {
            var average = Mathf.Clamp(averagePercent, 0f, 100f);
            var peak = Mathf.Clamp(peakPercent, 0f, 100f);
            if (Mathf.Approximately(average, m_Average) && Mathf.Approximately(peak, m_Peak)) return;
            m_Average = average;
            m_Peak = peak;
            MarkDirtyRepaint();
        }

        void Draw(MeshGenerationContext context)
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;

            var painter = context.painter2D;
            var palette = Palette;

            FillRect(painter, rect, palette.background);

            var fill = m_Average >= k_HotPercent ? new Color(0.85f, 0.3f, 0.25f) : palette.accent;
            var barHeight = m_Average / 100f * rect.height;
            FillRect(painter, new Rect(0f, rect.height - barHeight, rect.width, barHeight), fill);

            var peakY = rect.height - m_Peak / 100f * rect.height;
            FillRect(painter, new Rect(0f, Mathf.Clamp(peakY - 1f, 0f, rect.height - 2f), rect.width, 2f), palette.highlight);
        }

        static void FillRect(Painter2D painter, Rect rect, Color colour)
        {
            if (rect.width <= 0f || rect.height <= 0f) return;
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
