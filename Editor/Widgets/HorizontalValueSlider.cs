using System;
using Dffrnt.AudioKore.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // A plain horizontal 0..1 slider whose value maps straight onto its width: 0 is the left edge and 1 the right edge.
    // That makes it line up exactly with a waveform of the same width and left edge, and with anything else drawn as value * width.
    // It draws and reports picks only; the owner stores the value and calls SetValue.
    public class HorizontalValueSlider : VisualElement
    {
        float m_Value;

        // Raised with the 0..1 value while the user clicks or drags the slider.
        public event Action<float> picked;

        public float Value => m_Value;

        public HorizontalValueSlider()
        {
            style.height = 18f;
            style.overflow = Overflow.Visible; // so a SliderBandOverlay can reach past the thin track
            generateVisualContent += Draw;
            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerUpEvent>(OnPointerUp);
        }

        public void SetValue(float value)
        {
            value = Mathf.Clamp01(value);
            if (value == m_Value) return;
            m_Value = value;
            MarkDirtyRepaint();
        }

        void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0) return;
            this.CapturePointer(evt.pointerId);
            Pick(evt.localPosition.x);
            evt.StopPropagation();
        }

        void OnPointerMove(PointerMoveEvent evt)
        {
            if (this.HasPointerCapture(evt.pointerId)) Pick(evt.localPosition.x);
        }

        void OnPointerUp(PointerUpEvent evt)
        {
            if (this.HasPointerCapture(evt.pointerId)) this.ReleasePointer(evt.pointerId);
        }

        void Pick(float x) => picked?.Invoke(Mathf.Clamp01(x / Mathf.Max(1f, contentRect.width)));

        void Draw(MeshGenerationContext context)
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;

            var painter = context.painter2D;
            var palette = WidgetPalette.Default;
            WaveformPainter.FillRect(painter, new Rect(0f, 0f, rect.width, rect.height), palette.background);

            var y = rect.height * 0.5f;
            var handleX = m_Value * rect.width;

            // The track, with the part left of the handle filled.
            painter.strokeColor = palette.muted;
            painter.lineWidth = 1f;
            painter.BeginPath();
            painter.MoveTo(new Vector2(0f, y));
            painter.LineTo(new Vector2(rect.width, y));
            painter.Stroke();

            painter.strokeColor = palette.accent;
            painter.lineWidth = 3f;
            painter.BeginPath();
            painter.MoveTo(new Vector2(0f, y));
            painter.LineTo(new Vector2(handleX, y));
            painter.Stroke();

            painter.fillColor = palette.highlight;
            painter.BeginPath();
            painter.Arc(new Vector2(handleX, y), 4.5f, 0f, 360f);
            painter.Fill();
        }
    }
}
