using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Waveform with a draggable start/end selection and an optional playhead.
    // Pressing picks the nearest handle and drags it; the area outside the selection is shaded.
    // Range values are frames: start is the first frame kept, end is one past the last.
    public class RangeWaveformView : WaveformView
    {
        public const float DefaultHeight = 120f;
        const float k_HandleWidth = 2f;
        const float k_GripSize = 8f;

        int m_Start;
        int m_End;
        int m_Playhead = -1;

        enum Handle { None, Start, End }
        Handle m_Dragging;

        // Raised while dragging and once more on release, after Snap has been applied.
        public event Action<int, int> rangeChanged;

        // Optional adjustment applied to the range when a drag ends (for example, snapping to zero crossings).
        public RangeSnap Snap { get; set; }

        public delegate void RangeSnap(ref int start, ref int end);

        public int Start => m_Start;
        public int End => m_End;

        public RangeWaveformView() : base(DefaultHeight)
        {
            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerUpEvent>(OnPointerUp);
        }

        public void SetRangeWithoutNotify(int start, int end)
        {
            if (start == m_Start && end == m_End) return;
            m_Start = start;
            m_End = end;
            MarkDirtyRepaint();
        }

        // Frame index of the playback position, or -1 to hide the playhead.
        public void SetPlayhead(int frame)
        {
            if (frame == m_Playhead) return;
            m_Playhead = frame;
            MarkDirtyRepaint();
        }

        void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0 || FrameCount == 0) return;

            var frame = FrameAt(evt.localPosition.x);
            m_Dragging = Mathf.Abs(frame - m_Start) <= Mathf.Abs(frame - m_End) ? Handle.Start : Handle.End;
            this.CapturePointer(evt.pointerId);
            DragTo(frame);
            evt.StopPropagation();
        }

        void OnPointerMove(PointerMoveEvent evt)
        {
            if (m_Dragging != Handle.None) DragTo(FrameAt(evt.localPosition.x));
        }

        void OnPointerUp(PointerUpEvent evt)
        {
            if (m_Dragging == Handle.None) return;

            m_Dragging = Handle.None;
            this.ReleasePointer(evt.pointerId);
            evt.StopPropagation();

            Snap?.Invoke(ref m_Start, ref m_End);
            MarkDirtyRepaint();
            rangeChanged?.Invoke(m_Start, m_End);
        }

        void DragTo(int frame)
        {
            if (m_Dragging == Handle.Start) m_Start = Mathf.Clamp(frame, 0, m_End - 1);
            else m_End = Mathf.Clamp(frame, m_Start + 1, FrameCount);
            MarkDirtyRepaint();
            rangeChanged?.Invoke(m_Start, m_End);
        }

        int FrameAt(float x)
        {
            var width = contentRect.width;
            if (width <= 0f) return 0;
            return Mathf.Clamp(Mathf.RoundToInt(x / width * FrameCount), 0, FrameCount);
        }

        float XAt(int frame, float width) => FrameCount == 0 ? 0f : (float)frame / FrameCount * width;

        protected override void DrawOverlay(Painter2D painter, Rect rect, WidgetPalette palette)
        {
            if (!HasWaveform) return;

            var startX = XAt(m_Start, rect.width);
            var endX = XAt(m_End, rect.width);

            var shade = palette.background;
            shade.a = 0.75f;
            FillRect(painter, new Rect(0f, 0f, startX, rect.height), shade);
            FillRect(painter, new Rect(endX, 0f, rect.width - endX, rect.height), shade);

            VerticalLine(painter, startX, rect.height, palette.highlight, k_HandleWidth);
            VerticalLine(painter, endX, rect.height, palette.highlight, k_HandleWidth);

            // Grips at the top of each handle, pointing into the selection.
            FillRect(painter, new Rect(startX, 0f, k_GripSize, k_GripSize), palette.highlight);
            FillRect(painter, new Rect(endX - k_GripSize, 0f, k_GripSize, k_GripSize), palette.highlight);

            if (m_Playhead >= 0)
                VerticalLine(painter, XAt(m_Playhead, rect.width), rect.height, palette.text, 1.5f);
        }
    }
}
