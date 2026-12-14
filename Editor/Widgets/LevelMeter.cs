using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Stereo output level meter: one vertical bar per channel on a dB scale (MinDb..0 dBFS), rising from the bottom.
    // The solid bar is the RMS (average) level; the thin line is the peak, which holds briefly and then falls.
    // Levels arrive once per poll (~30 fps); rises show at once, falls are smoothed so the bars do not flicker.
    public class LevelMeter : VisualElement
    {
        public const float MinDb = -60f;
        public const float Width = k_BarWidth * 2f + k_Gap;
        const float k_BarWidth = 7f;
        const float k_Gap = 2f;
        const float k_FallDbPerUpdate = 1.5f;  // how fast the RMS bar falls between polls
        const int k_PeakHoldUpdates = 20;      // ~0.7 s at 30 fps

        readonly float[] m_Rms = { MinDb, MinDb };
        readonly float[] m_Peak = { MinDb, MinDb };
        readonly int[] m_PeakHold = new int[2];

        public WidgetPalette Palette { get; set; } = WidgetPalette.Default;

        public LevelMeter()
        {
            style.width = Width;
            style.flexShrink = 0f;
            generateVisualContent += Draw;
        }

        // Linear levels for the last block (as in the instrument telemetry).
        public void SetLevels(float peakL, float peakR, float rmsL, float rmsR)
        {
            var changed = Apply(0, peakL, rmsL) | Apply(1, peakR, rmsR);
            if (changed) MarkDirtyRepaint();
        }

        // Drops both bars to silence (e.g. when nothing is playing).
        public void Silence() => SetLevels(0f, 0f, 0f, 0f);

        bool Apply(int channel, float peak, float rms)
        {
            var rmsDb = ToDb(rms);
            var peakDb = ToDb(peak);
            var oldRms = m_Rms[channel];
            var oldPeak = m_Peak[channel];

            m_Rms[channel] = rmsDb >= oldRms ? rmsDb : Mathf.Max(rmsDb, oldRms - k_FallDbPerUpdate);

            if (peakDb >= oldPeak)
            {
                m_Peak[channel] = peakDb;
                m_PeakHold[channel] = k_PeakHoldUpdates;
            }
            else if (m_PeakHold[channel] > 0) m_PeakHold[channel]--;
            else m_Peak[channel] = Mathf.Max(peakDb, oldPeak - k_FallDbPerUpdate);

            return !Mathf.Approximately(oldRms, m_Rms[channel]) || !Mathf.Approximately(oldPeak, m_Peak[channel]);
        }

        static float ToDb(float linear) => linear <= 1e-6f ? MinDb : Mathf.Max(MinDb, 20f * Mathf.Log10(linear));

        static float Norm(float db) => Mathf.Clamp01((db - MinDb) / -MinDb);

        void Draw(MeshGenerationContext context)
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;

            var painter = context.painter2D;
            var palette = Palette;

            for (var ch = 0; ch < 2; ch++)
            {
                var x = ch * (k_BarWidth + k_Gap);
                FillRect(painter, new Rect(x, 0f, k_BarWidth, rect.height), palette.background);

                // Red once the peak is within 1 dB of full scale, so near-clipping stands out.
                var hot = m_Peak[ch] > -1f;
                var fill = hot ? new Color(0.85f, 0.3f, 0.25f) : palette.accent;
                var rmsHeight = Norm(m_Rms[ch]) * rect.height;
                FillRect(painter, new Rect(x, rect.height - rmsHeight, k_BarWidth, rmsHeight), fill);

                var peakY = rect.height - Norm(m_Peak[ch]) * rect.height;
                FillRect(painter, new Rect(x, Mathf.Clamp(peakY - 1f, 0f, rect.height - 2f), k_BarWidth, 2f), palette.highlight);
            }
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
