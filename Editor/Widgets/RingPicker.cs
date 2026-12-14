using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    public class RingPicker : VisualElement
    {
        public const float DefaultHeight = 250f;

        public const int OuterRing = 0;
        public const int InnerRing = 1;

        const int k_Rings = 2;

        const float k_SplitFraction = 0.72f;
        const float k_HoleFraction = 0.42f;

        readonly int m_Wedges;
        readonly float m_Degrees;

        readonly Label[][] m_Labels = new Label[k_Rings][];
        readonly bool[][] m_Available = new bool[k_Rings][];
        readonly bool[][] m_Selected = new bool[k_Rings][];
        readonly bool[][] m_Marked = new bool[k_Rings][];
        readonly bool[][] m_Circled = new bool[k_Rings][];

        int m_SoundingRing = -1;
        int m_SoundingIndex = -1;

        public event Action<int, int> wedgePicked;

        public RingPalette Palette { get; set; } = RingPalette.Default;

        public int Wedges => m_Wedges;

        public int SoundingRing => m_SoundingRing;
        public int SoundingIndex => m_SoundingIndex;

        public RingPicker(int wedges = 12)
        {
            m_Wedges = Mathf.Max(1, wedges);
            m_Degrees = 360f / m_Wedges;

            style.height = DefaultHeight;
            style.minHeight = DefaultHeight;

            generateVisualContent += Paint;
            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<GeometryChangedEvent>(_ => PlaceLabels());

            for (var ring = 0; ring < k_Rings; ring++)
            {
                m_Available[ring] = new bool[m_Wedges];
                m_Selected[ring] = new bool[m_Wedges];
                m_Marked[ring] = new bool[m_Wedges];
                m_Circled[ring] = new bool[m_Wedges];
                m_Labels[ring] = new Label[m_Wedges];

                for (var i = 0; i < m_Wedges; i++) m_Labels[ring][i] = MakeLabel();
            }
        }

        Label MakeLabel()
        {
            var label = new Label { pickingMode = PickingMode.Ignore };
            label.style.position = Position.Absolute;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.style.fontSize = 10f;
            Add(label);
            return label;
        }

        public void SetLabels(string[] outer, string[] inner)
        {
            SetLabels(OuterRing, outer);
            SetLabels(InnerRing, inner);
        }

        public void SetLabels(int ring, string[] labels)
        {
            if (!ValidRing(ring)) return;

            for (var i = 0; i < m_Wedges; i++)
                m_Labels[ring][i].text = labels != null && i < labels.Length ? labels[i] : string.Empty;
        }

        public void SetAvailable(bool[] outer, bool[] inner) => SetFlags(m_Available, outer, inner);

        public void SetAvailable(int ring, int index, bool on) => SetFlag(m_Available, ring, index, on);

        public bool IsAvailable(int ring, int index) => Flag(m_Available, ring, index);

        public void SetSelected(bool[] outer, bool[] inner) => SetFlags(m_Selected, outer, inner);

        public void SetSelected(int ring, int index, bool on) => SetFlag(m_Selected, ring, index, on);

        public bool IsSelected(int ring, int index) => Flag(m_Selected, ring, index);

        public void ClearSelected()
        {
            for (var ring = 0; ring < k_Rings; ring++)
                Array.Clear(m_Selected[ring], 0, m_Wedges);

            MarkDirtyRepaint();
        }

        public void SetSounding(int ring, int index)
        {
            m_SoundingRing = ring;
            m_SoundingIndex = index;
            MarkDirtyRepaint();
        }

        public void SetEdgeMarked(bool[] outer, bool[] inner) => SetFlags(m_Marked, outer, inner);

        public void SetEdgeMarked(int ring, int index, bool on) => SetFlag(m_Marked, ring, index, on);

        public bool IsEdgeMarked(int ring, int index) => Flag(m_Marked, ring, index);

        public void SetLabelCircled(bool[] outer, bool[] inner) => SetFlags(m_Circled, outer, inner);

        public void SetLabelCircled(int ring, int index, bool on) => SetFlag(m_Circled, ring, index, on);

        public bool IsLabelCircled(int ring, int index) => Flag(m_Circled, ring, index);

        public void ClearLabelCircles()
        {
            for (var ring = 0; ring < k_Rings; ring++)
                Array.Clear(m_Circled[ring], 0, m_Wedges);

            MarkDirtyRepaint();
        }

        bool ValidRing(int ring) => ring >= 0 && ring < k_Rings;

        void SetFlags(bool[][] target, bool[] outer, bool[] inner)
        {
            Copy(outer, target[OuterRing]);
            Copy(inner, target[InnerRing]);
            MarkDirtyRepaint();
        }

        void SetFlag(bool[][] target, int ring, int index, bool on)
        {
            if (!ValidRing(ring) || index < 0 || index >= m_Wedges) return;

            target[ring][index] = on;
            MarkDirtyRepaint();
        }

        bool Flag(bool[][] target, int ring, int index) =>
            ValidRing(ring) && index >= 0 && index < m_Wedges && target[ring][index];

        void Copy(bool[] source, bool[] destination)
        {
            for (var i = 0; i < m_Wedges; i++)
                destination[i] = source != null && i < source.Length && source[i];
        }

        void OnPointerDown(PointerDownEvent evt)
        {
            var rings = CurrentRings();
            if (rings.outer <= 0f) return;

            var delta = (Vector2)evt.localPosition - rings.centre;
            var distance = delta.magnitude;
            if (distance < rings.hole || distance > rings.outer) return;

            var angle = Mathf.Atan2(delta.x, -delta.y) * Mathf.Rad2Deg;
            if (angle < 0f) angle += 360f;
            var wedge = Mathf.Clamp(Mathf.FloorToInt(angle / m_Degrees), 0, m_Wedges - 1);

            wedgePicked?.Invoke(distance >= rings.split ? OuterRing : InnerRing, wedge);
            evt.StopPropagation();
        }

        readonly struct Rings
        {
            public readonly Vector2 centre;
            public readonly float outer;
            public readonly float split;
            public readonly float hole;

            public Rings(Vector2 centre, float outer)
            {
                this.centre = centre;
                this.outer = outer;
                split = outer * k_SplitFraction;
                hole = outer * k_HoleFraction;
            }

            public float Near(int ring) => ring == OuterRing ? split : hole;
            public float Far(int ring) => ring == OuterRing ? outer : split;

            public float Band(int ring) => Far(ring) - Near(ring);
        }

        Rings CurrentRings() => new Rings(
            new Vector2(contentRect.width * 0.5f, contentRect.height * 0.5f),
            Mathf.Min(contentRect.width, contentRect.height) * 0.5f - 4f);

        void PlaceLabels()
        {
            var rings = CurrentRings();

            for (var i = 0; i < m_Wedges; i++)
            {
                Place(m_Labels[OuterRing][i], LabelCentre(rings, OuterRing, i));
                Place(m_Labels[InnerRing][i], LabelCentre(rings, InnerRing, i));
            }
        }

        Vector2 LabelCentre(in Rings rings, int ring, int index)
        {
            var angle = (index * m_Degrees + m_Degrees * 0.5f - 90f) * Mathf.Deg2Rad;
            var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));

            return rings.centre + direction * ((rings.Near(ring) + rings.Far(ring)) * 0.5f);
        }

        static float LabelCircleRadius(in Rings rings, int ring) => Mathf.Min(rings.Band(ring) * 0.42f, 14f);

        float WedgeStart(int index) => index * m_Degrees - 90f;

        static void Place(Label label, Vector2 point)
        {
            label.style.left = point.x - 18f;
            label.style.top = point.y - 8f;
            label.style.width = 36f;
        }

        void Paint(MeshGenerationContext context)
        {
            var painter = context.painter2D;
            var rings = CurrentRings();
            if (rings.outer <= 0f) return;

            for (var i = 0; i < m_Wedges; i++)
            {
                for (var ring = 0; ring < k_Rings; ring++)
                {
                    Wedge(painter, rings, ring, i);
                    if (m_Marked[ring][i]) MarkedEdge(painter, rings, ring, i);
                }
            }

            for (var ring = 0; ring < k_Rings; ring++)
            {
                var radius = LabelCircleRadius(rings, ring);
                if (radius <= 1f) continue;

                for (var i = 0; i < m_Wedges; i++)
                {
                    if (!m_Circled[ring][i]) continue;

                    LabelCircle(painter, LabelCentre(rings, ring, i), radius);
                }
            }
        }

        Color FillFor(int ring, int index, Color idle)
        {
            if (ring == m_SoundingRing && index == m_SoundingIndex) return Palette.sounding;

            return m_Selected[ring][index] ? Palette.selected : idle;
        }

        void MarkedEdge(Painter2D painter, in Rings rings, int ring, int index)
        {
            var start = WedgeStart(index);

            painter.strokeColor = Palette.marked;
            painter.lineWidth = 3.5f;

            painter.BeginPath();
            painter.Arc(rings.centre, rings.Near(ring) + 3.5f, start, start + m_Degrees);
            painter.Stroke();
        }

        void LabelCircle(Painter2D painter, Vector2 centre, float radius)
        {
            painter.strokeColor = Palette.labelCircle;
            painter.lineWidth = 1.5f;

            painter.BeginPath();
            painter.Arc(centre, radius, 0f, 360f);
            painter.Stroke();
        }

        void Wedge(Painter2D painter, in Rings rings, int ring, int index)
        {
            var available = m_Available[ring][index];
            var start = WedgeStart(index);

            painter.fillColor = FillFor(ring, index, ring == OuterRing ? Palette.outerFill : Palette.innerFill);
            painter.strokeColor = available ? Palette.available : Palette.edge;
            painter.lineWidth = available ? 2.5f : 1f;

            painter.BeginPath();
            painter.Arc(rings.centre, rings.Far(ring), start, start + m_Degrees);
            painter.Arc(rings.centre, rings.Near(ring), start + m_Degrees, start, ArcDirection.CounterClockwise);
            painter.ClosePath();
            painter.Fill();
            painter.Stroke();
        }
    }
}
