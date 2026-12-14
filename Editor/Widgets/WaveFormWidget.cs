using Dffrnt.AudioKore.UI;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // One lane of an instrument's live view: a mono source waveform, a scrub band (the span
    // of the source the instrument is reading, 0..1), and up to four playheads (0..1 of the
    // source, < 0 hidden). A playhead is grabbed within a few pixels and dragged: x moves it
    // along the source, y sets a second value on the lane's log scale (the point's cutoff,
    // top = highest). The instrument editor reads Dragging / DragPoint / DragX / DragCutoff
    // in its Tick and writes them back into the settings' parameters.
    public class WaveFormWidget : WaveformView
    {
        const int k_MaxPlayheads = 4;
        const float k_HitRadius = 8f; // how close the pointer must be to a playhead to start dragging it

        readonly Label m_Label;
        readonly string m_Name;
        readonly int m_PointCount;
        readonly Color[] m_PlayheadColours;
        readonly float[] m_Playheads = new float[k_MaxPlayheads] { -1f, -1f, -1f, -1f };

        int m_Count;
        float m_Min, m_Max;
        bool m_HasClip;
        LogScale m_Cutoff;
        int m_DragPoint = -1;
        float m_DragX, m_DragY;

        public WaveFormWidget(string name, int playheadCount = k_MaxPlayheads, float height = 56f) : base(height)
        {
            m_Name = name;
            m_PointCount = Mathf.Clamp(playheadCount, 1, k_MaxPlayheads);
            m_PlayheadColours = new Color[k_MaxPlayheads];
            m_Cutoff = new LogScale(40f, 20000f);

            style.position = Position.Absolute;
            style.flexGrow = 0f;
            style.left = 0f;
            style.width = Length.Percent(100f);

            m_Label = new Label
            {
                pickingMode = PickingMode.Ignore,
                style = { position = Position.Absolute, left = 4f, top = 2f, fontSize = 10f, unityFontStyleAndWeight = FontStyle.Italic }
            };
            Add(m_Label);

            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerUpEvent>(OnPointerUp);
        }

        // The scale the pointer's y maps to while dragging (Hz).
        public void SetCutoffRange(float minHz, float maxHz)
        {
            m_Cutoff = new LogScale(minHz, maxHz);
        }

        public void SetPlayheadColour(int index, Color colour)
        {
            if (index < 0 || index >= k_MaxPlayheads) return;
            m_PlayheadColours[index] = colour;
        }

        // The name shown in the corner; a lane with no clip is marked.
        public void SetHasClip(bool hasClip)
        {
            if (hasClip == m_HasClip) return;
            m_HasClip = hasClip;
            m_Label.text = hasClip ? m_Name : m_Name + " (no clip)";
        }

        // The span (0..1) the instrument is reading from; a count of 0 hides the band.
        public void SetScrub(int count, float min, float max)
        {
            min = Mathf.Clamp01(min);
            max = Mathf.Clamp01(max);
            if (count == m_Count && min == m_Min && max == m_Max) return;
            m_Count = count;
            m_Min = min;
            m_Max = max;
            MarkDirtyRepaint();
        }

        // The playheads' x (0..1); an x < 0 hides its tick. While a playhead is dragged it
        // keeps showing where the pointer put it, not the live position.
        public void SetPlayheads(float4 positions)
        {
            if (m_DragPoint >= 0) positions[m_DragPoint] = m_DragX;
            if (m_Playheads[0] == positions.x && m_Playheads[1] == positions.y
                && m_Playheads[2] == positions.z && m_Playheads[3] == positions.w) return;
            m_Playheads[0] = positions.x;
            m_Playheads[1] = positions.y;
            m_Playheads[2] = positions.z;
            m_Playheads[3] = positions.w;
            MarkDirtyRepaint();
        }

        // The active drag, read by the editor's Tick for its parameter write-back.
        public bool Dragging => m_DragPoint >= 0;
        public int DragPoint => m_DragPoint;
        public float DragX => m_DragX; // 0..1 of the source
        public float DragCutoff => m_Cutoff.FromNormal(1f - m_DragY); // Hz

        void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0) return;
            var point = PointAt(evt.localPosition);
            if (point < 0) return;
            m_DragPoint = point;
            this.CapturePointer(evt.pointerId);
            DragTo(evt.localPosition);
            evt.StopPropagation();
        }

        void OnPointerMove(PointerMoveEvent evt)
        {
            if (m_DragPoint < 0 || !this.HasPointerCapture(evt.pointerId)) return;
            DragTo(evt.localPosition);
        }

        void OnPointerUp(PointerUpEvent evt)
        {
            if (m_DragPoint < 0) return;
            m_DragPoint = -1;
            if (this.HasPointerCapture(evt.pointerId)) this.ReleasePointer(evt.pointerId);
            MarkDirtyRepaint();
        }

        // The playhead under the pointer, or -1.
        int PointAt(Vector2 pos)
        {
            var width = contentRect.width;
            var best = -1;
            var bestDist = k_HitRadius;
            for (var i = 0; i < m_PointCount; i++)
            {
                if (m_Playheads[i] < 0f) continue;
                var d = Mathf.Abs(m_Playheads[i] * width - pos.x);
                if (d < bestDist) { bestDist = d; best = i; }
            }
            return best;
        }

        // Moves the dragged playhead: x (0..1) across the source, y as the cutoff on its log scale.
        void DragTo(Vector2 pos)
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;
            m_DragX = Mathf.Clamp01(pos.x / rect.width);
            m_DragY = Mathf.Clamp01(pos.y / rect.height);
            m_Playheads[m_DragPoint] = m_DragX;
            MarkDirtyRepaint();
        }

        protected override void DrawOverlay(Painter2D painter, Rect rect, WidgetPalette palette)
        {
            var band = palette.muted;
            band.a *= 0.4f;
            WaveformPainter.ScrubBand(painter, rect, m_Count, m_Min, m_Max, band);

            for (var i = 0; i < m_PointCount; i++)
            {
                var x = m_Playheads[i];
                if (x < 0f) continue;
                VerticalLine(painter, Mathf.Clamp01(x) * rect.width, rect.height, m_PlayheadColours[i], 2f);
            }

            // While a playhead is dragged, a line across the lane shows the cutoff the pointer is setting.
            if (m_DragPoint >= 0)
            {
                painter.strokeColor = m_PlayheadColours[m_DragPoint];
                painter.lineWidth = 1f;
                painter.BeginPath();
                painter.MoveTo(new Vector2(0f, m_DragY * rect.height));
                painter.LineTo(new Vector2(rect.width, m_DragY * rect.height));
                painter.Stroke();
            }
        }
    }
}
