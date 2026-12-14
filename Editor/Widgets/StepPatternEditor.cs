using System;
using Dffrnt.AudioKore.Dsp;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Sixteen columns, one per step, each a bar from off (bottom) to full level (top).
    // Drag across the columns to set the levels.
    public class StepPatternEditor : VisualElement
    {
        public const float DefaultHeight = 72f;

        const float k_Gap = 2f;
        const float k_OffHeight = 2f;

        StepPattern m_Pattern = StepPattern.Default;
        bool m_Dragging;

        public event Action changed;

        public WidgetPalette Palette { get; set; } = WidgetPalette.Default;

        public StepPattern Pattern
        {
            get => m_Pattern;
            set
            {
                m_Pattern = value;
                MarkDirtyRepaint();
            }
        }

        public StepPatternEditor()
        {
            style.height = DefaultHeight;
            style.flexGrow = 1f;
            generateVisualContent += DrawSteps;

            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerUpEvent>(OnPointerUp);
        }

        void DrawSteps(MeshGenerationContext context)
        {
            var painter = context.painter2D;
            var rect = contentRect;
            var columnWidth = rect.width / StepPattern.Steps;

            // Level markers across the bars: 50% of a step's level, and the full (100%) line at the top.
            var marker = Palette.text;
            marker.a *= 0.5f;
            painter.strokeColor = marker;
            painter.lineWidth = 1f;
            for (var level = 0.5f; level <= 1.001f; level += 0.5f)
            {
                var y = rect.height * (1f - level);
                painter.BeginPath();
                painter.MoveTo(new Vector2(0f, y));
                painter.LineTo(new Vector2(rect.width, y));
                painter.Stroke();
            }

            for (var step = 0; step < StepPattern.Steps; step++)
            {
                var level = m_Pattern.Level(step);
                var barHeight = level > 0f ? rect.height * level : k_OffHeight;
                var left = step * columnWidth + k_Gap * 0.5f;
                var right = (step + 1) * columnWidth - k_Gap * 0.5f;
                var top = rect.height - barHeight;

                painter.fillColor = level > 0f ? Palette.accent : Palette.muted;
                painter.BeginPath();
                painter.MoveTo(new Vector2(left, rect.height));
                painter.LineTo(new Vector2(left, top));
                painter.LineTo(new Vector2(right, top));
                painter.LineTo(new Vector2(right, rect.height));
                painter.ClosePath();
                painter.Fill();
            }
        }

        void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0) return;

            m_Dragging = true;
            this.CapturePointer(evt.pointerId);
            SetFromPointer(evt.localPosition);
        }

        void OnPointerMove(PointerMoveEvent evt)
        {
            if (m_Dragging) SetFromPointer(evt.localPosition);
        }

        void OnPointerUp(PointerUpEvent evt)
        {
            if (!m_Dragging) return;

            m_Dragging = false;
            this.ReleasePointer(evt.pointerId);
        }

        // The column under the pointer takes the level of the pointer's height.
        void SetFromPointer(Vector2 local)
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;

            var step = Mathf.Clamp((int)(local.x / (rect.width / StepPattern.Steps)), 0, StepPattern.Steps - 1);
            var level = Mathf.Clamp01(1f - local.y / rect.height);
            var value = Mathf.RoundToInt(level * 255f);
            if (value == m_Pattern.Value(step)) return;

            m_Pattern.SetValue(step, value);
            MarkDirtyRepaint();
            changed?.Invoke();
        }
    }
}
