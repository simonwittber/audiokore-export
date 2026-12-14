using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.UI
{
    // Painter2D drawing shared by the editor waveform widgets and the runtime performance view, so both look the same.
    public static class WaveformPainter
    {
        // The peak waveform, centred vertically.
        public static void Wave(Painter2D painter, Rect rect, WaveformPeaks peaks, Color colour)
        {
            if (peaks == null || !peaks.HasWave) return;
            var mid = rect.height * 0.5f;
            painter.strokeColor = colour;
            painter.lineWidth = 1f;
            for (var c = 0; c < WaveformPeaks.Columns; c++)
            {
                var x = rect.width * c / (WaveformPeaks.Columns - 1f);
                var h = peaks[c] * mid;
                painter.BeginPath();
                painter.MoveTo(new Vector2(x, mid - h));
                painter.LineTo(new Vector2(x, mid + h));
                painter.Stroke();
            }
        }

        // The peak waveform repeated along the rect.
        // Each copy is 'tile' wide (0..1 of the rect) and 'phase' (0..1 of a copy) is how much of the first copy is cut off at the left.
        public static void WaveTiled(Painter2D painter, Rect rect, WaveformPeaks peaks, Color colour, float tile, float phase)
        {
            if (peaks == null || !peaks.HasWave) return;
            var tileWidth = Mathf.Max(1f, rect.width * Mathf.Clamp(tile, 1e-4f, 1f));
            var mid = rect.height * 0.5f;
            var step = Mathf.Max(1f, tileWidth / WaveformPeaks.Columns);
            painter.strokeColor = colour;
            painter.lineWidth = 1f;
            for (var x = 0f; x <= rect.width; x += step)
            {
                var u = x / tileWidth + phase;
                u -= Mathf.Floor(u);
                var h = peaks[Mathf.Min(WaveformPeaks.Columns - 1, (int)(u * WaveformPeaks.Columns))] * mid;
                painter.BeginPath();
                painter.MoveTo(new Vector2(x, mid - h));
                painter.LineTo(new Vector2(x, mid + h));
                painter.Stroke();
            }
        }

        // The scrub band (0..1 of the clip) drawn in every copy of a repeating waveform. See WaveTiled for tile and phase.
        public static void ScrubBandTiled(Painter2D painter, Rect rect, int grainCount, float scrubMin, float scrubMax, Color colour, float tile, float phase)
        {
            if (grainCount <= 0 || scrubMax <= scrubMin) return;
            var tileWidth = Mathf.Max(1f, rect.width * Mathf.Clamp(tile, 1e-4f, 1f));
            for (var start = -phase * tileWidth; start < rect.width; start += tileWidth)
            {
                var left = Mathf.Max(0f, start + scrubMin * tileWidth);
                var right = Mathf.Min(rect.width, start + scrubMax * tileWidth);
                if (right > left) FillRect(painter, new Rect(left, 0f, right - left, rect.height), colour);
            }
        }

        // Granular scrub band: the span of source positions (0..1 of the clip) the grains are reading. Drawn under the playhead.
        public static void ScrubBand(Painter2D painter, Rect rect, int grainCount, float scrubMin, float scrubMax, Color colour)
        {
            if (grainCount > 0 && scrubMax > scrubMin)
                FillRect(painter, new Rect(scrubMin * rect.width, 0f, (scrubMax - scrubMin) * rect.width, rect.height), colour);
        }

        // The position playhead (0..1 of the clip).
        public static void Playhead(Painter2D painter, Rect rect, float position, Color colour) =>
            VerticalLine(painter, Mathf.Clamp01(position) * rect.width, rect.height, colour, 2f);

        // The slicer's grid over a repeating source: a divider at every slice boundary and a highlight on the slice playing now.
        // See WaveTiled for tile and phase: with sliceCount copies of a slice per clip, slice i sits at i/sliceCount of the clip.
        public static void SliceOverlayTiled(Painter2D painter, Rect rect, int sliceCount, int activeSlice, Color divider, Color highlight, float tile, float phase)
        {
            if (sliceCount <= 1) return;
            var tileWidth = Mathf.Max(1f, rect.width * Mathf.Clamp(tile, 1e-4f, 1f));
            for (var start = -phase * tileWidth; start < rect.width; start += tileWidth)
            {
                for (var i = 0; i < sliceCount; i++)
                {
                    if (i != activeSlice) continue;
                    var left = Mathf.Max(0f, start + (i / (float)sliceCount) * tileWidth);
                    var right = Mathf.Min(rect.width, start + ((i + 1) / (float)sliceCount) * tileWidth);
                    if (right > left) FillRect(painter, new Rect(left, 0f, right - left, rect.height), highlight);
                }
                for (var i = 0; i <= sliceCount; i++)
                {
                    var x = Mathf.Clamp(start + (i / (float)sliceCount) * tileWidth, 0f, rect.width);
                    VerticalLine(painter, x, rect.height, divider, 1f);
                }
            }
        }

        public static void FillRect(Painter2D painter, Rect rect, Color colour)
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

        public static void VerticalLine(Painter2D painter, float x, float height, Color colour, float width)
        {
            painter.strokeColor = colour;
            painter.lineWidth = width;
            painter.BeginPath();
            painter.MoveTo(new Vector2(x, 0f));
            painter.LineTo(new Vector2(x, height));
            painter.Stroke();
        }
    }
}
