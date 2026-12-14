using System;
using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.UI;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // The four sources of a GranularTexture on one shared timeline, with the three spawn points and the level meter beside them.
    //
    // Each source has its own lane. A lane covers the whole timeline (as long as the longest clip), so a shorter clip repeats.
    // Source 1 is the top lane, source 4 is the bottom lane.
    //
    // Three draggable points define where the grains spawn: each point's x is its position on the timeline (0..1), its y the
    // source blend height (0..1, 0 is the first source, 1 the last). A y exactly at a source's height plays only that source;
    // between two sources the Gaussian falloff blends them (see Granular.PointChances). Each grain takes one of the three points in turn.
    //
    // Each lane is drawn in its own colour, and a point's marker is split across the lanes in those colours, at an alpha of the
    // chance a grain at that point takes each source, so a marker shows which waveforms its grains draw from.
    //
    // Preset anchors, the performance cursor and the three point playheads are drawn once across all lanes by a transparent
    // GranularTelemetryView laid over them, which also handles clicking and dragging to pick a position.
    // Positions are 0..1 of the timeline.
    public class GranularSourcesView : VisualElement
    {
        const int k_Sources = Granular.Sources;
        const int k_Points = 3;
        const float k_LaneHeight = 44f;
        const float k_LaneGap = 2f;
        const float k_ButtonStrip = 14f; // room under the last lane for the preset anchor buttons
        const float k_MeterGap = 4f;     // left margin of the level meter
        const float k_StackHeight = k_Sources * k_LaneHeight + (k_Sources - 1) * k_LaneGap; // the lanes' total height
        static readonly Color k_HandleColor = new Color(1f, 0.8f, 0.4f);
        // Each lane's colour: the waveform, its label and the lane's stretch of a spawn point's marker.
        static readonly Color[] k_LaneColors =
        {
            new Color(0.98f, 0.62f, 0.36f),
            new Color(0.55f, 0.85f, 0.50f),
            new Color(0.50f, 0.75f, 0.98f),
            new Color(0.85f, 0.62f, 0.98f),
        };

        readonly SourceLane[] m_Lanes = new SourceLane[k_Sources];
        readonly bool[] m_HasClip = new bool[k_Sources];
        readonly GranularTelemetryView m_Overlay;
        readonly PointHandle[] m_Points = new PointHandle[k_Points];
        readonly float2[] m_PointValues = new float2[k_Points];
        readonly VisualElement m_Timeline;
        int m_DragPoint = -1;
        Vector2 m_DragStart;
        float2 m_DragStartValue;
        bool m_Editable = true;

        int4 m_Lengths;
        float4 m_Chances;
        int m_SourceCount = k_Sources;

        // Raised with a point's index (0..2) and its new (x, y) while the user drags it.
        public event Action<int, float2> pointPicked;

        // Raised with the 0..1 position on the timeline while the user clicks or drags across the lanes.
        public event Action<float> positionPicked
        {
            add => m_Overlay.positionPicked += value;
            remove => m_Overlay.positionPicked -= value;
        }

        // Raised with the index of the preset anchor button the user clicked.
        public event Action<int> anchorClicked
        {
            add => m_Overlay.anchorClicked += value;
            remove => m_Overlay.anchorClicked -= value;
        }

        // The stereo level meter and the CPU meter beside the lanes. The live view feeds them.
        public LevelMeter Level { get; } = new LevelMeter();
        public CpuMeter Cpu { get; } = new CpuMeter();

        public GranularSourcesView()
        {
            style.flexDirection = FlexDirection.Column;
            style.marginTop = 2f;

            m_Timeline = new VisualElement { style = { flexGrow = 1f, flexShrink = 1f, height = k_StackHeight + k_ButtonStrip, position = Position.Relative } };
            for (var i = 0; i < k_Sources; i++)
            {
                m_Lanes[i] = new SourceLane(i, k_LaneHeight);
                m_Lanes[i].style.top = i * (k_LaneHeight + k_LaneGap);
                var lanePalette = WidgetPalette.Default;
                lanePalette.accent = k_LaneColors[i];
                m_Lanes[i].Palette = lanePalette;
                m_Timeline.Add(m_Lanes[i]);
            }
            var timeline = m_Timeline;

            // Transparent, so the lanes show through; it only draws the markers and takes the pointer.
            var palette = WidgetPalette.Default;
            palette.background = Color.clear;
            m_Overlay = new GranularTelemetryView { Palette = palette };
            // The playheads sit in the lane stack, level with the lanes.
            m_Overlay.PlayheadHeight = k_StackHeight;
            // Each tick is as tall as one track (lane), so it marks the lane the point sits on.
            m_Overlay.PlayheadTickHeight = k_LaneHeight;
            m_Overlay.style.position = Position.Absolute;
            m_Overlay.style.left = m_Overlay.style.right = m_Overlay.style.top = m_Overlay.style.bottom = 0f;
            m_Overlay.style.height = k_StackHeight + k_ButtonStrip;
            timeline.Add(m_Overlay);

            // The three spawn points, added after the overlay so they sit on top of it and take the pointer themselves.
            for (var i = 0; i < k_Points; i++)
            {
                var index = i;
                var handle = new PointHandle
                {
                    tooltip = "Spawn point " + (i + 1) + ": drag it. Its x is the grain's position on the timeline; its y picks which source it plays, with the neighbours blending around it. Its shape is the blend: widest at its own height, falling off Gaussian towards the other sources."
                };
                handle.RegisterCallback<PointerDownEvent>(evt =>
                {
                    if (!m_Editable || evt.button != 0) return;
                    m_DragPoint = index;
                    // Window coordinates: stable while the handle itself moves under the pointer.
                    m_DragStart = evt.position;
                    m_DragStartValue = m_PointValues[index];
                    handle.CapturePointer(evt.pointerId);
                });
                handle.RegisterCallback<PointerMoveEvent>(evt =>
                {
                    if (m_DragPoint == index) DragPoint(index, evt.position);
                });
                handle.RegisterCallback<PointerUpEvent>(evt =>
                {
                    if (m_DragPoint == index)
                    {
                        m_DragPoint = -1;
                        handle.ReleasePointer(evt.pointerId);
                    }
                });
                m_Points[i] = handle;
                timeline.Add(handle);
            }
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            row.Add(timeline);

            // The meters sit right of the lanes and are as tall as them, so they line up.
            Level.style.height = k_StackHeight;
            Level.style.marginLeft = k_MeterGap;
            Level.tooltip = "Output level, in dB. The solid bar is the average and the thin line is the peak; the top is full scale.";
            row.Add(Level);

            Cpu.style.height = k_StackHeight;
            Cpu.style.marginLeft = k_MeterGap;
            Cpu.tooltip = "CPU load of this instrument. The solid bar is the average and the thin line is the peak; the top is 100%.";
            row.Add(Cpu);
            Add(row);

            UpdateLayout();
        }

        // Sets what a lane shows. 'samples' is the baked mono clip (not created when the lane has nothing to show),
        // and 'hasClip' tells an empty lane apart from a clip that is not loaded yet (edit mode).
        public void SetSource(int index, NativeArray<float> samples, bool hasClip)
        {
            var length = samples.IsCreated ? samples.Length : 0;
            if (length > 0) m_Lanes[index].SetWaveform(samples);
            else m_Lanes[index].ClearWaveform();

            if (m_Lengths[index] != length || m_HasClip[index] != hasClip)
            {
                m_Lengths[index] = length;
                m_HasClip[index] = hasClip;
                UpdateLayout();
            }
        }

        // The three spawn points of the preset being shown: each (x, y) with x 0..1 of the timeline and y 0..1 of the lanes.
        public void SetPoints(float2 point0, float2 point1, float2 point2, int sourceCount)
        {
            m_PointValues[0] = point0;
            m_PointValues[1] = point1;
            m_PointValues[2] = point2;
            if (m_SourceCount != sourceCount)
            {
                m_SourceCount = sourceCount;
                UpdateLayout();
                return;
            }
            PositionHandles();
            ShowChances(AveragedChances());
        }

        // The spawn points are editable only while a single preset is shown (the live view turns them off for a blend).
        public void SetPointsEnabled(bool enabled)
        {
            m_Editable = enabled;
            for (var i = 0; i < k_Points; i++)
            {
                m_Points[i].pickingMode = enabled ? PickingMode.Position : PickingMode.Ignore;
                m_Points[i].style.opacity = enabled ? 1f : 0.4f;
            }
        }

        // The lanes and the handles are separate visual-content meshes, and a mesh that repaints this frame
        // is drawn after one that does not, so whenever the lanes repaint the handles must repaint with them
        // or the waveforms render on top of the points.
        void RepaintHandles()
        {
            for (var i = 0; i < k_Points; i++) m_Points[i].MarkDirtyRepaint();
        }

        // What the grains are doing now: each source's scrub range, and the three point playheads.
        public void SetTelemetry(bool playing, in Granular.Telemetry telemetry)
        {
            for (var i = 0; i < k_Sources; i++)
                m_Lanes[i].SetRange(playing ? telemetry.grainCount : 0, playing ? telemetry.minGrainPosition[i] : 0f, playing ? telemetry.maxGrainPosition[i] : 0f);
            var x = playing ? telemetry.pointPositions : default;
            m_Overlay.SetPoints(
                new float2(playing ? x.x : -1f, m_PointValues[0].y),
                new float2(playing ? x.y : -1f, m_PointValues[1].y),
                new float2(playing ? x.z : -1f, m_PointValues[2].y));
            RepaintHandles();
        }

        // The slicer's grid over the slicer's source (the 4th lane): the slice dividers and the slice playing now.
        // sliceCount of 0 (not playing) hides the overlay.
        public void SetSlicer(int sliceCount, int activeSlice)
        {
            m_Lanes[k_Sources - 1].SetSlice(sliceCount, activeSlice);
            RepaintHandles();
        }

        public void SetAnchors(float[] positions) => m_Overlay.SetAnchors(positions);
        public void SetSelectedAnchor(int index) => m_Overlay.SetSelectedAnchor(index);
        public void SetCursor(float position) => m_Overlay.SetCursor(position);

        // The chance of each source: averaged over the three points, since a grain takes each point in turn.
        float4 AveragedChances()
        {
            var lengths = InUse();
            var sum = float4.zero;
            for (var i = 0; i < k_Points; i++) sum += Granular.PointChances(m_PointValues[i].y, lengths, m_SourceCount);
            return sum / 3f;
        }

        void ShowChances(float4 chances)
        {
            if (math.all(chances == m_Chances) && m_Lanes[0].HasLabel) return;
            m_Chances = chances;
            var lengths = InUse();
            for (var i = 0; i < k_Sources; i++) m_Lanes[i].SetLabel(lengths[i] > 0, m_HasClip[i], chances[i]);
        }

        // The clip lengths of the sources in use. Sources past the source count count as empty.
        int4 InUse()
        {
            var lengths = m_Lengths;
            for (var i = m_SourceCount; i < k_Sources; i++) lengths[i] = 0;
            return lengths;
        }

        // Every lane spans the whole timeline, which is as long as the longest clip. A shorter clip repeats to fill it.
        void UpdateLayout()
        {
            var lengths = InUse();
            var timeline = Granular.TimelineLength(lengths);
            for (var i = 0; i < k_Sources; i++)
            {
                var length = lengths[i];
                var filled = length > 0;
                m_Lanes[i].style.left = 0f;
                m_Lanes[i].style.width = Length.Percent(100f);
                m_Lanes[i].SetRepeat(filled ? length / (float)timeline : 1f, 0f);
                m_Lanes[i].SetLabel(filled, m_HasClip[i], m_Chances[i]);
            }
            PositionHandles();
            ShowChances(AveragedChances());
        }

        // The lane stack's pixel of a blend height y. Source i sits at y = i / (count - 1), and that is lane i's centre,
        // so the heights are measured to the lanes' centres, not spread across the whole stack (which would leave a
        // source a quarter-lane off its own lane).
        static float YToPixel(float y, int sourceCount) =>
            sourceCount <= 1 ? k_LaneHeight * 0.5f : k_LaneHeight * 0.5f + y * (sourceCount - 1) * (k_LaneHeight + k_LaneGap);

        static float PixelToY(float pixel, int sourceCount) =>
            sourceCount <= 1 ? 0f : Mathf.Clamp01((pixel - k_LaneHeight * 0.5f) / ((sourceCount - 1) * (k_LaneHeight + k_LaneGap)));

        // Places the three handles at their (x, y) values, in the timeline's current pixels,
        // and feeds each its blend so it can draw itself.
        void PositionHandles()
        {
            var width = math.max(1f, m_Timeline.contentRect.width);
            var lengths = InUse();
            for (var i = 0; i < k_Points; i++)
            {
                m_Points[i].style.left = m_PointValues[i].x * width;
                m_Points[i].style.top = YToPixel(m_PointValues[i].y, m_SourceCount);
                m_Points[i].SetPoint(m_PointValues[i], lengths, m_SourceCount);
            }
            RepaintHandles();
        }

        // Drag: the pointer's movement moves the point's (x, y). The delta is measured from the start value's
        // own pixel in the lane stack (the pointer's window coordinates are not, so the delta is what is used).
        void DragPoint(int index, Vector2 position)
        {
            var width = math.max(1f, m_Timeline.contentRect.width);
            var dx = position.x - m_DragStart.x;
            var dy = position.y - m_DragStart.y;
            m_PointValues[index] = new float2(
                Mathf.Clamp01(m_DragStartValue.x + dx / width),
                PixelToY(YToPixel(m_DragStartValue.y, m_SourceCount) + dy, m_SourceCount));
            m_Points[index].style.left = m_PointValues[index].x * width;
            m_Points[index].style.top = YToPixel(m_PointValues[index].y, m_SourceCount);
            m_Points[index].SetPoint(m_PointValues[index], InUse(), m_SourceCount);
            ShowChances(AveragedChances());
            pointPicked?.Invoke(index, m_PointValues[index]);
        }

        // The draggable handle of a spawn point. It draws the point's own sampling curve: the Gaussian falloff
        // of the source blend (see Granular.PointChances), across the whole lane stack, so the silhouette
        // visibly falls off towards the neighbouring sources.
        // Each lane's stretch of the silhouette is drawn in that lane's colour, at an alpha of the chance a
        // grain at this point takes that source, so the marker shows exactly which waveforms the grains
        // playing from the point draw from.
        // The curve's centre is the point's height, measured to the lanes' centres (see YToPixel), with the
        // same sigma PointChances uses: a quarter of a lane pitch.
        sealed class PointHandle : VisualElement
        {
            const float k_Width = 14f;
            const int k_StepsPerLane = 8;
            const float k_DotRadius = 4f;

            float m_Sigma;   // the blend's sigma, in pixels
            float m_Y;
            int m_Count;
            float4 m_Chances; // the chance of each source at the point's height

            public PointHandle()
            {
                style.position = Position.Absolute;
                style.width = k_Width;
                style.height = k_StackHeight;
                style.marginLeft = -k_Width * 0.5f;
                style.marginTop = -k_StackHeight * 0.5f;
                generateVisualContent += Draw;
            }

            // The blend at the point's height. PointChances uses a Gaussian of sigma 0.25 / (count - 1)
            // in y units, and a lane pitch in y units is 1 / (count - 1), so in pixels the sigma is a
            // quarter of a lane pitch, whatever the count. One source in use has no neighbours to blend.
            public void SetPoint(float2 value, int4 lengths, int sourceCount)
            {
                var chances = Granular.PointChances(value.y, lengths, sourceCount);
                var sigma = sourceCount <= 1 ? 1e-3f : (k_LaneHeight + k_LaneGap) * 0.25f;
                if (value.y == m_Y && sourceCount == m_Count && math.all(chances == m_Chances) && sigma == m_Sigma) return;
                m_Y = value.y;
                m_Count = sourceCount;
                m_Chances = chances;
                m_Sigma = sigma;
                MarkDirtyRepaint();
            }

            void Draw(MeshGenerationContext context)
            {
                var rect = contentRect;
                if (rect.width <= 0f || rect.height <= 0f) return;
                var painter = context.painter2D;

                var cx = rect.width * 0.5f;
                var cy = rect.height * 0.5f;
                var halfWidth = k_Width * 0.5f;
                var centre = YToPixel(m_Y, m_Count); // the point's height, in the lane stack's pixels

                // Each lane's stretch of the silhouette, in the lane's colour at the lane's chance.
                // Half-width at offset v from the point: (width / 2) * exp(-0.5 (v / sigma)^2).
                for (var i = 0; i < k_Sources; i++)
                {
                    var chance = m_Chances[i];
                    if (chance <= 0.01f) continue;

                    var top = i * (k_LaneHeight + k_LaneGap) - centre; // the lane's top, relative to the point

                    painter.BeginPath();
                    for (var s = 0; s <= k_StepsPerLane; s++)
                    {
                        var v = top + k_LaneHeight * s / k_StepsPerLane;
                        var w = halfWidth * math.exp(-0.5f * (v * v) / (m_Sigma * m_Sigma));
                        var p = new Vector2(cx + w, cy + v);
                        if (s == 0) painter.MoveTo(p); else painter.LineTo(p);
                    }
                    for (var s = k_StepsPerLane; s >= 0; s--)
                    {
                        var v = top + k_LaneHeight * s / k_StepsPerLane;
                        var w = halfWidth * math.exp(-0.5f * (v * v) / (m_Sigma * m_Sigma));
                        painter.LineTo(new Vector2(cx - w, cy + v));
                    }
                    painter.ClosePath();
                    var colour = k_LaneColors[i];
                    colour.a *= chance;
                    painter.fillColor = colour;
                    painter.Fill();
                }

                // The exact point, as a dot at the centre of the curve.
                painter.BeginPath();
                painter.Arc(new Vector2(cx, cy), k_DotRadius, 0f, 360f);
                painter.fillColor = k_HandleColor;
                painter.Fill();
            }
        }

        // One source's waveform, with the span its grains are reading drawn over it and a label naming it.
        sealed class SourceLane : WaveformView
        {
            readonly int m_Index;
            readonly Label m_Label;
            int m_Count;
            float m_Min;
            float m_Max;
            int m_SliceCount;
            int m_ActiveSlice = -1;

            public bool HasLabel => m_Label.text.Length > 0;

            public SourceLane(int index, float height) : base(height)
            {
                m_Index = index;
                style.position = Position.Absolute;
                style.flexGrow = 0f;
                pickingMode = PickingMode.Ignore;

                m_Label = new Label
                {
                    pickingMode = PickingMode.Ignore,
                    style = { position = Position.Absolute, left = 3f, top = 1f, fontSize = 10f, unityFontStyleAndWeight = FontStyle.Italic, color = k_LaneColors[m_Index] }
                };
                Add(m_Label);
            }

            public void SetLabel(bool filled, bool hasClip, float chance)
            {
                var name = "Source " + (m_Index + 1);
                m_Label.text = filled
                    ? $"{name}  {chance * 100f:0}%"
                    : hasClip ? name + " (plays when running)" : name + " (no clip)";
            }

            public void SetRange(int grainCount, float min, float max)
            {
                min = Mathf.Clamp01(min);
                max = Mathf.Clamp01(max);
                if (grainCount == m_Count && min == m_Min && max == m_Max) return;
                m_Count = grainCount;
                m_Min = min;
                m_Max = max;
                MarkDirtyRepaint();
            }

            // The slicer's grid for this lane: the slice count and the slice playing now (-1 for a rest).
            // A count of 0 (or 1) shows nothing.
            public void SetSlice(int sliceCount, int activeSlice)
            {
                if (sliceCount == m_SliceCount && activeSlice == m_ActiveSlice) return;
                m_SliceCount = sliceCount;
                m_ActiveSlice = activeSlice;
                MarkDirtyRepaint();
            }

            protected override void DrawOverlay(Painter2D painter, Rect rect, WidgetPalette palette)
            {
                var band = palette.muted;
                band.a *= 0.35f;
                WaveformPainter.ScrubBandTiled(painter, rect, m_Count, m_Min, m_Max, band, Tile, Phase);

                if (m_SliceCount > 1)
                {
                    var divider = palette.muted;
                    divider.a *= 0.5f;
                    var highlight = palette.accent;
                    highlight.a *= 0.22f;
                    WaveformPainter.SliceOverlayTiled(painter, rect, m_SliceCount, m_ActiveSlice, divider, highlight, Tile, Phase);
                }
            }
        }
    }
}
