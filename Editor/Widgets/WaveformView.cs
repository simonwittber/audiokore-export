using System;
using Dffrnt.AudioKore.UI;
using Unity.Collections;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Base for widgets that draw a sample buffer as a peak waveform.
    // It reduces the buffer to a fixed number of peak columns and draws the background and waveform.
    // Subclasses draw their own markers, bands or playheads on top by overriding DrawOverlay.
    //
    // The peak reduction and drawing live in the runtime (WaveformPeaks, WaveformPainter), shared with the runtime
    // performance view; the reduction is gated by a cheap fingerprint, so polling SetWaveform every frame is cheap.
    public abstract class WaveformView : VisualElement
    {
        readonly WaveformPeaks m_Peaks = new WaveformPeaks();

        public WidgetPalette Palette { get; set; } = WidgetPalette.Default;

        // Number of frames (samples per channel) in the current waveform, or 0 when there is none.
        public int FrameCount => m_Peaks.FrameCount;

        protected bool HasWaveform => m_Peaks.HasWave;

        protected WaveformView(float height)
        {
            style.height = height;
            style.flexGrow = 1f;
            generateVisualContent += Draw;
        }

        // Mono buffer, as published by instrument drivers.
        public void SetWaveform(NativeArray<float> samples)
        {
            if (m_Peaks.Set(samples)) MarkDirtyRepaint();
        }

        public void SetWaveform(float[] interleaved, int channels)
        {
            if (interleaved == null) ClearWaveform();
            else SetWaveform(new ReadOnlySpan<float>(interleaved), channels);
        }

        // Interleaved buffer; each column shows the largest absolute sample across all channels.
        public void SetWaveform(ReadOnlySpan<float> interleaved, int channels)
        {
            if (m_Peaks.Set(interleaved, channels)) MarkDirtyRepaint();
        }

        public void ClearWaveform()
        {
            if (m_Peaks.Clear()) MarkDirtyRepaint();
        }

        // How the waveform repeats along the view: each copy is 'tile' wide (0..1 of the view, 1 = no repeat) and 'phase'
        // (0..1 of a copy) is how much of the first copy is cut off at the left.
        protected float Tile { get; private set; } = 1f;
        protected float Phase { get; private set; }

        public void SetRepeat(float tile, float phase)
        {
            tile = Mathf.Clamp(tile, 1e-4f, 1f);
            phase -= Mathf.Floor(phase);
            if (tile == Tile && phase == Phase) return;
            Tile = tile;
            Phase = phase;
            MarkDirtyRepaint();
        }

        // Draws on top of the background and waveform.
        protected virtual void DrawOverlay(Painter2D painter, Rect rect, WidgetPalette palette) { }

        void Draw(MeshGenerationContext context)
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;

            var painter = context.painter2D;
            var palette = Palette;

            FillRect(painter, new Rect(0f, 0f, rect.width, rect.height), palette.background);
            if (Tile >= 1f && Phase == 0f) WaveformPainter.Wave(painter, rect, m_Peaks, palette.accent);
            else WaveformPainter.WaveTiled(painter, rect, m_Peaks, palette.accent, Tile, Phase);
            DrawOverlay(painter, rect, palette);
        }

        protected static void FillRect(Painter2D painter, Rect rect, Color colour) => WaveformPainter.FillRect(painter, rect, colour);

        protected static void VerticalLine(Painter2D painter, float x, float height, Color colour, float width) =>
            WaveformPainter.VerticalLine(painter, x, height, colour, width);
    }
}
