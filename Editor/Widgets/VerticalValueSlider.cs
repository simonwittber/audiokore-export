using System;
using Dffrnt.AudioKore.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // A plain vertical 0..1 slider: a track filled from the bottom up to a handle. 0 is at the bottom and 1 at the top.
    // It draws and reports picks only; the owner stores the value and calls SetValue.
    public class VerticalValueSlider : VisualElement
    {
        const float k_Inset = 6f;

        float m_Value;

        // Raised with the 0..1 value while the user clicks or drags the slider.
        public event Action<float> picked;

        public float Value => m_Value;

        public VerticalValueSlider()
        {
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

        float Travel => Mathf.Max(1f, contentRect.height - 2f * k_Inset);

        float YOf(float value) => contentRect.height - k_Inset - Mathf.Clamp01(value) * Travel;

        void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0) return;
            this.CapturePointer(evt.pointerId);
            Pick(evt.localPosition.y);
            evt.StopPropagation();
        }

        void OnPointerMove(PointerMoveEvent evt)
        {
            if (this.HasPointerCapture(evt.pointerId)) Pick(evt.localPosition.y);
        }

        void OnPointerUp(PointerUpEvent evt)
        {
            if (this.HasPointerCapture(evt.pointerId)) this.ReleasePointer(evt.pointerId);
        }

        void Pick(float y) => picked?.Invoke(Mathf.Clamp01((contentRect.height - k_Inset - y) / Travel));

        void Draw(MeshGenerationContext context)
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;

            var painter = context.painter2D;
            var palette = WidgetPalette.Default;
            WaveformPainter.FillRect(painter, new Rect(0f, 0f, rect.width, rect.height), palette.background);

            var x = rect.width * 0.5f;
            var handleY = YOf(m_Value);

            // The track, with the part below the handle filled.
            painter.strokeColor = palette.muted;
            painter.lineWidth = 1f;
            painter.BeginPath();
            painter.MoveTo(new Vector2(x, YOf(1f)));
            painter.LineTo(new Vector2(x, YOf(0f)));
            painter.Stroke();

            painter.strokeColor = palette.accent;
            painter.lineWidth = 3f;
            painter.BeginPath();
            painter.MoveTo(new Vector2(x, YOf(0f)));
            painter.LineTo(new Vector2(x, handleY));
            painter.Stroke();

            painter.fillColor = palette.highlight;
            painter.BeginPath();
            painter.Arc(new Vector2(x, handleY), 4.5f, 0f, 360f);
            painter.Fill();
        }
    }
}
