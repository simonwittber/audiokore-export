using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    public class BarEditor : VisualElement
    {
        public const float DefaultHeight = 120f;

        const float k_Gap = 1f;

        float[] m_Values = new float[0];
        int m_Hovered = -1;
        bool m_Dragging;
        bool m_Erasing;

        public event Action changed;

        public WidgetPalette Palette { get; set; } = WidgetPalette.Default;

        public int HighlightIndex { get; set; } = 0;

        public int LabelEvery { get; set; } = 4;

        public int Count => m_Values.Length;

        public float[] Values
        {
            get
            {
                var copy = new float[m_Values.Length];
                Array.Copy(m_Values, copy, m_Values.Length);
                return copy;
            }
        }

        public BarEditor()
        {
            style.height = DefaultHeight;
            style.flexGrow = 1f;

            generateVisualContent += Draw;

            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerUpEvent>(OnPointerUp);
            RegisterCallback<PointerLeaveEvent>(_ => { m_Hovered = -1; MarkDirtyRepaint(); });
        }

        public void SetValues(float[] values)
        {
            var count = values?.Length ?? 0;
            if (m_Values.Length != count) m_Values = new float[count];

            for (var i = 0; i < count; i++) m_Values[i] = Mathf.Clamp01(values[i]);

            MarkDirtyRepaint();
        }

        public void CopyTo(float[] destination)
        {
            if (destination == null) return;

            var count = Mathf.Min(destination.Length, m_Values.Length);
            Array.Copy(m_Values, destination, count);
        }

        public float ValueAt(int index) => index >= 0 && index < m_Values.Length ? m_Values[index] : 0f;

        public void SetValueAt(int index, float value)
        {
            if (index < 0 || index >= m_Values.Length) return;

            var clamped = Mathf.Clamp01(value);
            if (Mathf.Approximately(m_Values[index], clamped)) return;

            m_Values[index] = clamped;
            MarkDirtyRepaint();
            changed?.Invoke();
        }

        public int BarAt(float x)
        {
            var count = m_Values.Length;
            if (count == 0) return -1;

            var width = contentRect.width;
            if (width <= 0f) return -1;

            var index = Mathf.FloorToInt(x / (width / count));
            return index >= 0 && index < count ? index : -1;
        }

        void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0) return;

            m_Dragging = true;
            m_Erasing = evt.altKey;

            this.CapturePointer(evt.pointerId);
            Paint(evt.localPosition);
            evt.StopPropagation();
        }

        void OnPointerMove(PointerMoveEvent evt)
        {
            var hovered = BarAt(evt.localPosition.x);
            if (hovered != m_Hovered)
            {
                m_Hovered = hovered;
                MarkDirtyRepaint();
            }

            if (m_Dragging) Paint(evt.localPosition);
        }

        void OnPointerUp(PointerUpEvent evt)
        {
            if (!m_Dragging) return;

            m_Dragging = false;
            this.ReleasePointer(evt.pointerId);
            evt.StopPropagation();
        }

        void Paint(Vector2 local)
        {
            var index = BarAt(local.x);
            if (index < 0) return;

            var height = contentRect.height;
            SetValueAt(index, m_Erasing || height <= 0f ? 0f : 1f - local.y / height);
        }

        void Draw(MeshGenerationContext context)
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f || m_Values.Length == 0) return;

            var painter = context.painter2D;
            var palette = Palette;

            Fill(painter, rect, palette.background);
            Fill(painter, new Rect(0f, rect.height * 0.5f, rect.width, 1f), palette.line);

            var slot = rect.width / m_Values.Length;

            for (var i = 0; i < m_Values.Length; i++)
            {
                var x = i * slot;
                var width = Mathf.Max(1f, slot - k_Gap);
                var height = Mathf.Clamp01(m_Values[i]) * rect.height;

                if (height < 1f) Fill(painter, new Rect(x, rect.height - 1f, width, 1f), palette.muted);
                else Fill(painter, new Rect(x, rect.height - height, width, height), i == HighlightIndex ? palette.highlight : palette.accent);

                if (i == m_Hovered)
                    Fill(painter, new Rect(x, 0f, width, rect.height), new Color(1f, 1f, 1f, 0.07f));
            }

            DrawLabels(context, rect, slot);
        }

        void DrawLabels(MeshGenerationContext context, Rect rect, float slot)
        {
            if (slot < 6f || LabelEvery <= 0) return;

            for (var i = 0; i < m_Values.Length; i++)
            {
                if (i != m_Hovered && (i + 1) % LabelEvery != 0 && i != 0) continue;

                var text = i == m_Hovered ? $"{i + 1}: {m_Values[i]:F2}" : (i + 1).ToString();
                context.DrawText(text, new Vector2(i * slot + 1f, rect.height - 12f), 9f, Palette.faded);
            }
        }

        static void Fill(Painter2D painter, Rect rect, Color colour)
        {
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
