using System;
using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.UI;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Typed telemetry view for a Granular node. Draws the source waveform with a live
    // scrub range band (min..max grain position) and the position playhead.
    //
    // Used by the GranularTexture preset window's live view, which forwards
    // telemetry.granular + the shared waveform.
    //
    // Change detection is layered so a 30fps poll is cheap:
    //   - SetWaveform (in WaveformView): fingerprints the PCM and skips the O(n) peak
    //     reduction unless the buffer actually changed (clip swap / rebake).
    //   - SetTelemetry: compares against the last values and only repaints when
    //     something moved (avoids repaints during static / paused passages).
    public class GranularTelemetryView : WaveformView
    {
        public const float DefaultHeight = 120f;

        float m_PlayPosition;
        bool m_HasPlayPosition;
        readonly float2[] m_Points = new float2[3]; // each spawn point (x, y); x < 0 hides the point playheads
        int m_PointCount;
        int m_GrainCount;
        float m_ScrubMin;
        float m_ScrubMax;

        // Optional overlays for performance mode: preset anchor lines and the performance cursor (hidden when < 0).
        float[] m_Anchors = Array.Empty<float>();
        float m_Cursor = -1f;

        // The playheads' height, or 0 (the default) for the whole view. The sources view sets it to the lane
        // stack, so the playheads sit in the lanes.
        public float PlayheadHeight;

        // The point playheads' height: a short tick by default, sized to a lane by the sources view.
        public float PlayheadTickHeight = 8f;

        // Small round buttons drawn at the bottom of each anchor line; clicking one raises anchorClicked with its index.
        const float k_AnchorButtonRadius = 4f;
        const float k_AnchorButtonHitRadius = 8f;
        int m_SelectedAnchor = -1;

        // Raised with the index (into the SetAnchors array) of the anchor button the user clicked.
        public event Action<int> anchorClicked;

        // Raised with the 0..1 position under the pointer while the user clicks or drags on the waveform.
        // Nothing happens on click unless something subscribes.
        public event Action<float> positionPicked;

        public GranularTelemetryView() : base(DefaultHeight)
        {
            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerUpEvent>(OnPointerUp);
        }

        // Positions (0..1) to mark with thin lines, e.g. preset anchors. Repaints only when they change.
        public void SetAnchors(float[] positions)
        {
            positions ??= Array.Empty<float>();
            if (positions.Length == m_Anchors.Length)
            {
                var same = true;
                for (var i = 0; i < positions.Length && same; i++) same = positions[i] == m_Anchors[i];
                if (same) return;
            }
            m_Anchors = (float[])positions.Clone();
            MarkDirtyRepaint();
        }

        // Which anchor button to draw highlighted (e.g. the preset being edited), or -1 for none.
        public void SetSelectedAnchor(int index)
        {
            if (index == m_SelectedAnchor) return;
            m_SelectedAnchor = index;
            MarkDirtyRepaint();
        }

        // The performance cursor position (0..1), or a negative value to hide it.
        public void SetCursor(float position)
        {
            if (position == m_Cursor) return;
            m_Cursor = position;
            MarkDirtyRepaint();
        }

        void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0) return;

            // Anchor buttons take priority over picking a position.
            var hit = AnchorButtonAt(evt.localPosition);
            if (hit >= 0 && anchorClicked != null)
            {
                anchorClicked(hit);
                evt.StopPropagation();
                return;
            }

            if (positionPicked == null) return;
            this.CapturePointer(evt.pointerId);
            Pick(evt.localPosition.x);
            evt.StopPropagation();
        }

        void OnPointerMove(PointerMoveEvent evt)
        {
            if (!this.HasPointerCapture(evt.pointerId)) return;
            Pick(evt.localPosition.x);
        }

        void OnPointerUp(PointerUpEvent evt)
        {
            if (this.HasPointerCapture(evt.pointerId)) this.ReleasePointer(evt.pointerId);
        }

        Vector2 AnchorButtonCentre(float anchor, Rect rect) =>
            new Vector2(Mathf.Clamp01(anchor) * rect.width, rect.height - k_AnchorButtonRadius - 2f);

        // Index of the anchor button under a local point, or -1. The nearest one wins when buttons overlap.
        int AnchorButtonAt(Vector2 point)
        {
            var rect = contentRect;
            var best = -1;
            var bestDistance = k_AnchorButtonHitRadius;
            for (var i = 0; i < m_Anchors.Length; i++)
            {
                var distance = Vector2.Distance(point, AnchorButtonCentre(m_Anchors[i], rect));
                if (distance <= bestDistance) { bestDistance = distance; best = i; }
            }
            return best;
        }

        void Pick(float x)
        {
            var width = contentRect.width;
            if (width <= 0f) return;
            positionPicked?.Invoke(Mathf.Clamp01(x / width));
        }

        // The spawn points (x, y), each 0..1 of the view's width and height, drawn as one short playhead tick
        // per point, level with the point, so the marker follows the modulation routes to Position and to the
        // point targets. An x < 0 hides them and falls back to the single position playhead.
        public void SetPoints(float2 point0, float2 point1, float2 point2)
        {
            var changed = math.any(m_Points[0] != point0) || math.any(m_Points[1] != point1) || math.any(m_Points[2] != point2);
            m_Points[0] = point0;
            m_Points[1] = point1;
            m_Points[2] = point2;
            if (!changed) return;
            m_PointCount = point0.x < 0f ? 0 : 3;
            MarkDirtyRepaint();
        }

        // Delta-gated: only repaint when a telemetry value actually changed. Continuous
        // modulation legitimately changes every frame; a static/paused passage does not,
        // and then this skips the repaint entirely.
        public void SetTelemetry(in Granular.Telemetry telemetry)
        {
            var pos = Mathf.Clamp01(telemetry.position);
            var min = Mathf.Clamp01(telemetry.OverallMin);
            var max = Mathf.Clamp01(telemetry.OverallMax);
            var count = telemetry.grainCount;

            if (pos == m_PlayPosition && min == m_ScrubMin && max == m_ScrubMax && count == m_GrainCount)
                return;

            m_PlayPosition = pos;
            m_HasPlayPosition = true;
            m_ScrubMin = min;
            m_ScrubMax = max;
            m_GrainCount = count;

            MarkDirtyRepaint();
        }

        protected override void DrawOverlay(Painter2D painter, Rect rect, WidgetPalette palette)
        {
            // Scrub range band: the span of source positions the grains are reading from (shared with the runtime view).
            var band = palette.muted;
            band.a *= 0.35f;
            WaveformPainter.ScrubBand(painter, rect, m_GrainCount, m_ScrubMin, m_ScrubMax, band);

            // Preset anchors: thin muted lines.
            var anchor = palette.muted;
            anchor.a *= 0.8f;
            foreach (var a in m_Anchors) VerticalLine(painter, Mathf.Clamp01(a) * rect.width, rect.height, anchor, 1f);

            // Playheads: one short tick per spawn point, level with the point and no taller than its dot
            // (they follow the modulation); otherwise the single position line, for views that report one.
            var playhead = palette.highlight;
            var height = PlayheadHeight > 0f ? PlayheadHeight : rect.height;
            if (m_PointCount > 0)
            {
                for (var i = 0; i < 3; i++)
                {
                    var y = Mathf.Clamp01(m_Points[i].y) * height;
                    var tick = PlayheadTickHeight;
                    WaveformPainter.FillRect(painter, new Rect(Mathf.Clamp01(m_Points[i].x) * rect.width - 1f, y - tick * 0.5f, 2f, tick), playhead);
                }
            }
            else if (m_HasPlayPosition) VerticalLine(painter, m_PlayPosition * rect.width, height, playhead, 2f);

            // Anchor buttons: small circles at the bottom of each anchor line; the selected one is highlighted.
            for (var i = 0; i < m_Anchors.Length; i++)
            {
                var centre = AnchorButtonCentre(m_Anchors[i], rect);
                var selected = i == m_SelectedAnchor;
                painter.fillColor = selected ? palette.highlight : palette.accent;
                painter.BeginPath();
                painter.Arc(centre, selected ? k_AnchorButtonRadius + 1f : k_AnchorButtonRadius, 0f, 360f);
                painter.Fill();
                painter.strokeColor = palette.background;
                painter.lineWidth = 1f;
                painter.Stroke();
            }

            // Performance cursor: drawn last, in orange, so it stands out from the playhead.
            if (m_Cursor >= 0f) VerticalLine(painter, Mathf.Clamp01(m_Cursor) * rect.width, rect.height, new Color(1f, 0.6f, 0.2f), 2f);
        }
    }
}
