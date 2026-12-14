using System;
using Dffrnt.AudioKore.Dsp;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Interactive piecewise-linear curve editor for a serialized Envelope. EQ-style:
    // Painter2D drawing, cached handle pixels, grabbed-and-dragged points, plus
    // double-click-in-empty-space to add a point and Delete/Backspace to remove the
    // selected one. Works on a local working copy; every edit fires `changed` live.
    //
    // Points are edited in the normalized [0, 1] x [0, 1] storage domain (drags clamp
    // to it). The x view auto-fits the union of the points' x's and [0, 1] with ~10%
    // padding so the endpoint-hold segments extend to the plot edges.
    //
    // The axis TICK LABELS show the REAL output values from the envelope's range
    // fields: x runs 0..xLength, y runs yMin..yMax. Editing those fields (in the host
    // window) only relabels the axes — the stored curve is unchanged.
    public class EnvelopeCurve : VisualElement
    {
        const float k_DefaultHeight = 280f;
        const float k_HandleRadius = 5f;
        const float k_GrabRadius = 12f;
        const float k_PlotPadding = 10f;
        const float k_AxisMargin = 22f; // room for the tick labels along left / bottom
        const float k_LabelFontSize = 9f;
        const float k_MinPointGapX = 1e-4f; // keep a dragged point just shy of its neighbours

        readonly Vector2[] m_HandlePixels = new Vector2[Envelope.MaxPoints];

        Envelope m_Envelope;
        int m_Selected = -1;
        int m_Dragging = -1;
        int m_Hovered = -1;

        float m_ViewMinX;
        float m_ViewMaxX;

        // Raised on every edit (add / drag / remove) so the host can persist the copy.
        public event Action<Envelope> changed;

        public WidgetPalette Palette { get; set; } = WidgetPalette.Default;

        public Envelope Value => m_Envelope;

        public EnvelopeCurve()
        {
            style.height = k_DefaultHeight;
            style.flexGrow = 1f;
            focusable = true; // keyboard (Delete) needs focus to land here

            m_Envelope = Envelope.Default;
            UpdateView();

            generateVisualContent += Draw;

            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerUpEvent>(OnPointerUp);
            RegisterCallback<PointerLeaveEvent>(_ => { m_Hovered = -1; MarkDirtyRepaint(); });
            RegisterCallback<ClickEvent>(OnClick);
            RegisterCallback<KeyDownEvent>(OnKeyDown);
        }

        public void SetValue(in Envelope envelope)
        {
            SetValueWithoutNotify(envelope);
            changed?.Invoke(Value);
        }

        public void SetValueWithoutNotify(in Envelope envelope)
        {
            m_Envelope = envelope;
            m_Selected = -1;
            m_Dragging = -1;
            m_Hovered = -1;
            UpdateView();
            MarkDirtyRepaint();
        }

        void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0) return;
            this.Focus(); // keyboard deletes need the widget focused

            if (evt.clickCount > 1) return; // second press of a double-click: OnClick handles it

            var local = evt.localPosition;
            var index = HandleAt(local);
            if (index >= 0)
            {
                // Grab + drag, EQ-style.
                m_Selected = index;
                m_Dragging = index;
                this.CapturePointer(evt.pointerId);
                Drag(local);
                evt.StopPropagation();
                return;
            }

            // Single click on empty space deselects.
            m_Selected = -1;
            MarkDirtyRepaint();
        }

        void OnClick(ClickEvent evt)
        {
            if (evt.button != 0) return;
            if (evt.clickCount != 2) return;
            if (m_Envelope.count >= Envelope.MaxPoints) return;

            var local = evt.localPosition;
            if (HandleAt(local) >= 0) return; // only empty space adds a point

            AddPointAt(local);
        }

        void OnPointerMove(PointerMoveEvent evt)
        {
            if (m_Dragging >= 0)
            {
                Drag(evt.localPosition);
                return;
            }

            var hovered = HandleAt(evt.localPosition);
            if (hovered != m_Hovered)
            {
                m_Hovered = hovered;
                MarkDirtyRepaint();
            }
        }

        void OnPointerUp(PointerUpEvent evt)
        {
            if (m_Dragging < 0) return;

            m_Dragging = -1;
            this.ReleasePointer(evt.pointerId);
            evt.StopPropagation();
        }

        void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode != KeyCode.Delete && evt.keyCode != KeyCode.Backspace) return;
            if (m_Selected < 0) return;

            var envelope = m_Envelope;
            envelope.Remove(m_Selected);
            envelope.SortByX();
            m_Envelope = envelope;
            m_Selected = -1;

            UpdateView();
            MarkDirtyRepaint();
            changed?.Invoke(m_Envelope);
        }

        void AddPointAt(Vector2 local)
        {
            if (m_Envelope.count >= Envelope.MaxPoints) return;

            var (x, y) = ToData(local);
            if (!x.HasValue) return;

            var envelope = m_Envelope;
            envelope.Insert(x.Value, y.Value);
            envelope.SortByX();
            m_Envelope = envelope;
            m_Selected = IndexOfPoint(m_Envelope, x.Value, y.Value);

            UpdateView();
            MarkDirtyRepaint();
            changed?.Invoke(m_Envelope);
        }

        void Drag(Vector2 local)
        {
            var (x, y) = ToData(local);
            if (m_Dragging < 0 || !x.HasValue) return;

            var envelope = m_Envelope;

            // Keep the point between its neighbours so it can't cross them and reorder the
            // curve. The point stays at its index; no SortByX / re-index is needed.
            var n = (int)envelope.count;
            var lo = m_Dragging > 0 ? envelope.Point(m_Dragging - 1).x + k_MinPointGapX : 0f;
            var hi = m_Dragging < n - 1 ? envelope.Point(m_Dragging + 1).x - k_MinPointGapX : 1f;
            var clampedX = hi >= lo ? Mathf.Clamp(x.Value, lo, hi) : envelope.Point(m_Dragging).x;

            envelope.SetPoint(m_Dragging, clampedX, y.Value);
            m_Envelope = envelope;

            UpdateView();
            MarkDirtyRepaint();
            changed?.Invoke(m_Envelope);
        }

        // Map local pixels to ([0,1] x, [0,1] y); a degenerate plot resolves to a null
        // x here. Both x and y are clamped to [0, 1] so points cannot be dragged out.
        (float? x, float? y) ToData(Vector2 local)
        {
            var plot = Plot();
            if (plot.width <= 0f || plot.height <= 0f) return (null, null);

            var x = Mathf.Clamp01(XFrom01((local.x - plot.xMin) / plot.width));
            var y = Mathf.Clamp01(1f - (local.y - plot.yMin) / plot.height);
            return (x, y);
        }

        static int IndexOfPoint(Envelope envelope, float x, float y)
        {
            var n = (int)envelope.count;
            for (var i = 0; i < n; i++)
            {
                var p = envelope.Point(i);
                if (Mathf.Abs(p.x - x) < 1e-5f && Mathf.Abs(p.y - y) < 1e-5f) return i;
            }
            return -1;
        }

        int HandleAt(Vector2 local)
        {
            var best = -1;
            var bestDistance = k_GrabRadius * k_GrabRadius;

            for (var i = 0; i < Envelope.MaxPoints; i++)
            {
                var d = (m_HandlePixels[i] - local).sqrMagnitude;
                if (d <= bestDistance)
                {
                    bestDistance = d;
                    best = i;
                }
            }

            return best;
        }

        void UpdateView()
        {
            var envelope = m_Envelope;
            var lo = 0f;
            var hi = 1f;

            var n = (int)envelope.count;
            for (var i = 0; i < n; i++)
            {
                var x = envelope.Point(i).x;
                if (x < lo) lo = x;
                if (x > hi) hi = x;
            }

            var span = hi - lo;
            if (span < 1e-4f) span = 1f;
            var pad = span * 0.1f;
            m_ViewMinX = lo - pad;
            m_ViewMaxX = hi + pad;
        }

        Rect Plot()
        {
            var rect = contentRect;
            // Reserve a left gutter (y labels) and a bottom gutter (x labels).
            var left = k_PlotPadding + k_AxisMargin;
            var top = k_PlotPadding;
            return new Rect(
                left,
                top,
                Mathf.Max(0f, rect.width - left - k_PlotPadding),
                Mathf.Max(0f, rect.height - top - k_PlotPadding - k_AxisMargin));
        }

        float XTo01(float x) => Mathf.Clamp01((x - m_ViewMinX) / (m_ViewMaxX - m_ViewMinX));

        float XFrom01(float f) => m_ViewMinX + Mathf.Clamp01(f) * (m_ViewMaxX - m_ViewMinX);

        static Vector2 ToPixel(float dataX, float dataY, Rect plot, float viewMinX, float viewMaxX)
        {
            var px = plot.xMin + (dataX - viewMinX) / (viewMaxX - viewMinX) * plot.width;
            var py = plot.yMin + (1f - Mathf.Clamp01(dataY)) * plot.height;
            return new Vector2(px, py);
        }

        void Draw(MeshGenerationContext context)
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;

            var plot = Plot();
            if (plot.width <= 0f || plot.height <= 0f) return;

            var painter = context.painter2D;
            var palette = Palette;
            var envelope = m_Envelope;
            var n = (int)envelope.count;

            FillRect(painter, new Rect(0f, 0f, rect.width, rect.height), palette.background);

            // Light grid: verticals at 0.25 / 0.5 / 0.75 of the unit range, horizontal
            // at 0.5; plus muted unit-range edges at x = 0 and x = 1.
            painter.strokeColor = palette.line;
            painter.lineWidth = 1f;
            foreach (var tick in new[] { 0.25f, 0.5f, 0.75f })
            {
                var p = new Vector2(plot.xMin + XTo01(tick) * plot.width, plot.yMin);
                painter.BeginPath();
                painter.MoveTo(p);
                painter.LineTo(new Vector2(p.x, plot.yMax));
                painter.Stroke();
            }

            var midY = plot.yMin + 0.5f * plot.height;
            painter.BeginPath();
            painter.MoveTo(new Vector2(plot.xMin, midY));
            painter.LineTo(new Vector2(plot.xMax, midY));
            painter.Stroke();

            painter.strokeColor = palette.muted;
            foreach (var edge in new[] { 0f, 1f })
            {
                var px = plot.xMin + XTo01(edge) * plot.width;
                painter.BeginPath();
                painter.MoveTo(new Vector2(px, plot.yMin));
                painter.LineTo(new Vector2(px, plot.yMax));
                painter.Stroke();
            }

            // Piecewise-linear curve. Endpoints are held flat out to the plot edges so
            // the hold behaviour is visible: value at the left edge is the first
            // point's y, at the right edge the last point's y.
            painter.strokeColor = palette.accent;
            painter.lineWidth = 2f;
            painter.BeginPath();

            var endY = n > 0 ? envelope.Point(n - 1).y : 0f;
            painter.MoveTo(ToPixel(m_ViewMinX, n > 0 ? envelope.Point(0).y : 0f, plot, m_ViewMinX, m_ViewMaxX));
            for (var i = 0; i < n; i++)
            {
                var p = envelope.Point(i);
                painter.LineTo(ToPixel(p.x, p.y, plot, m_ViewMinX, m_ViewMaxX));
            }
            painter.LineTo(ToPixel(m_ViewMaxX, endY, plot, m_ViewMinX, m_ViewMaxX));
            painter.Stroke();

            // Handles (cached pixels feed HandleAt).
            for (var i = 0; i < n; i++)
            {
                var p = envelope.Point(i);
                m_HandlePixels[i] = ToPixel(p.x, p.y, plot, m_ViewMinX, m_ViewMaxX);

                var active = i == m_Dragging || i == m_Hovered;
                var selected = i == m_Selected;

                painter.fillColor = selected ? palette.highlight : (active ? palette.highlight : palette.accent);
                painter.BeginPath();
                painter.Arc(m_HandlePixels[i], selected ? k_HandleRadius + 1.5f : k_HandleRadius, 0f, 360f);
                painter.Fill();

                painter.strokeColor = palette.background;
                painter.lineWidth = 1.5f;
                painter.BeginPath();
                painter.Arc(m_HandlePixels[i], selected ? k_HandleRadius + 1.5f : k_HandleRadius, 0f, 360f);
                painter.Stroke();
            }

            DrawAxisLabels(context, plot, envelope);
        }

        // Tick labels showing the REAL output values (x: 0..xLength, y: yMin..yMax).
        // The unit grid ticks (x at 0/.25/.5/.75/1, y at 0/.5/1) are relabelled with
        // the mapped output so the axis reads in real units, not normalized [0, 1].
        void DrawAxisLabels(MeshGenerationContext context, Rect plot, in Envelope envelope)
        {
            var colour = Palette.faded;
            var xLength = envelope.XLength;

            // X axis: ticks below the plot, aligned to the unit grid verticals.
            foreach (var tick in new[] { 0f, 0.25f, 0.5f, 0.75f, 1f })
            {
                var px = plot.xMin + XTo01(tick) * plot.width;
                var text = Format(tick * xLength);
                context.DrawText(
                    text,
                    new Vector2(px - text.Length * k_LabelFontSize * 0.28f, plot.yMax + 4f),
                    k_LabelFontSize, colour, null);
            }

            // Y axis: ticks in the left gutter at 0 / 0.5 / 1 (mapped through the range).
            foreach (var tick in new[] { 0f, 0.5f, 1f })
            {
                var py = plot.yMin + (1f - tick) * plot.height;
                var text = Format(envelope.MapY(tick));
                context.DrawText(
                    text,
                    new Vector2(plot.xMin - k_AxisMargin, py - k_LabelFontSize * 0.5f),
                    k_LabelFontSize, colour, null);
            }
        }

        // Compact numeric label: trims trailing zeros so 1 shows as "1", 0.25 as "0.25".
        static string Format(float value) => value.ToString("0.###");

        static void FillRect(Painter2D painter, Rect rect, Color colour)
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
