using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Draws the slicer source waveform with vertical slice-boundary markers overlaid.
    // Boundaries are supplied as normalised positions (0..1), so the view is agnostic to
    // whether they came from the uniform grid or from onset detection.
    //
    // The waveform and its change detection live in WaveformView; boundaries only trigger
    // a repaint when they change.
    public class SlicerWaveformView : WaveformView
    {
        public const float DefaultHeight = 110f;
        const int k_MaxBoundaries = 256;

        readonly float[] m_Boundaries = new float[k_MaxBoundaries]; // normalised 0..1
        int m_BoundaryCount;
        float m_BoundaryFingerprint;

        public SlicerWaveformView() : base(DefaultHeight) { }

        // Supply slice starts as normalised positions in [0,1). Repaints only on change.
        public void SetBoundaries(float[] normalised, int count)
        {
            var n = Mathf.Clamp(count, 0, k_MaxBoundaries);

            var fp = (float)n;
            for (var i = 0; i < n; i++) fp += normalised[i] * (i + 1);

            if (n == m_BoundaryCount && fp == m_BoundaryFingerprint) return;

            for (var i = 0; i < n; i++) m_Boundaries[i] = normalised[i];
            m_BoundaryCount = n;
            m_BoundaryFingerprint = fp;
            MarkDirtyRepaint();
        }

        // Slice boundaries: vertical lines. The first (start) marker is drawn dimmer
        // since it's always the buffer start.
        protected override void DrawOverlay(Painter2D painter, Rect rect, WidgetPalette palette)
        {
            for (var i = 0; i < m_BoundaryCount; i++)
            {
                var x = Mathf.Clamp01(m_Boundaries[i]) * rect.width;
                VerticalLine(painter, x, rect.height, i == 0 ? palette.muted : palette.highlight, i == 0 ? 1f : 1.5f);
            }
        }
    }
}
