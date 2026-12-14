using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    public class CircleOfFifthsPicker : VisualElement
    {
        public const float DefaultHeight = 300f;

        public const int OuterRing = 0;
        public const int InnerRing = 1;

        const int k_Wedges = 12;
        const int k_Rings = 2;
        const float k_Degrees = 360f / k_Wedges;

        const float k_NoteFraction = 0.90f;
        const float k_SplitFraction = 0.78f;
        const float k_HoleFraction = 0.46f;
        const float k_NoteRadius = 9f;

        readonly Label[][] m_WedgeLabels = new Label[k_Rings][];
        readonly Label[] m_NoteLabels = new Label[k_Wedges];

        readonly bool[][] m_Available = new bool[k_Rings][];
        readonly bool[][] m_Selected = new bool[k_Rings][];
        readonly bool[][] m_ScaleTint = new bool[k_Rings][];
        readonly bool[][] m_OtherOctave = new bool[k_Rings][];
        readonly bool[] m_NoteSelected = new bool[k_Wedges];   // fill: in the edit octave
        readonly bool[] m_NoteHighlighted = new bool[k_Wedges];
        readonly bool[] m_NoteVisible = new bool[k_Wedges];
        readonly bool[] m_NotePentatonic = new bool[k_Wedges]; // inner border colour
        readonly bool[] m_NoteInAnyOctave = new bool[k_Wedges]; // outer (yellow) border

        public event Action<int, int> wedgePicked;
        public event Action<int> notePicked;

        public RingPalette Palette { get; set; } = RingPalette.Default;

        public CircleOfFifthsPicker()
        {
            style.height = DefaultHeight;
            style.minHeight = DefaultHeight;

            generateVisualContent += Paint;
            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<GeometryChangedEvent>(_ => PlaceLabels());

            for (var ring = 0; ring < k_Rings; ring++)
            {
                m_Available[ring] = new bool[k_Wedges];
                m_Selected[ring] = new bool[k_Wedges];
                m_ScaleTint[ring] = new bool[k_Wedges];
                m_OtherOctave[ring] = new bool[k_Wedges];
                m_WedgeLabels[ring] = new Label[k_Wedges];
                for (var i = 0; i < k_Wedges; i++) m_WedgeLabels[ring][i] = MakeLabel(11f);
            }

            for (var i = 0; i < k_Wedges; i++)
            {
                m_NoteLabels[i] = MakeLabel(9f);
                m_NoteVisible[i] = true; // all note circles shown unless hidden by the host
            }
        }

        Label MakeLabel(float size)
        {
            var label = new Label { pickingMode = PickingMode.Ignore };
            label.style.position = Position.Absolute;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.style.fontSize = size;
            label.style.width = 30f;
            Add(label);
            return label;
        }

        public void SetWedgeLabels(int ring, string[] labels)
        {
            for (var i = 0; i < k_Wedges; i++)
                m_WedgeLabels[ring][i].text = labels != null && i < labels.Length ? labels[i] : string.Empty;
        }

        public void SetNoteLabels(string[] labels)
        {
            for (var i = 0; i < k_Wedges; i++)
                m_NoteLabels[i].text = labels != null && i < labels.Length ? labels[i] : string.Empty;
        }

        public void SetAvailable(int ring, int index, bool on)
        {
            if (Valid(ring, index)) { m_Available[ring][index] = on; MarkDirtyRepaint(); }
        }

        public void ClearAvailable()
        {
            for (var ring = 0; ring < k_Rings; ring++) Array.Clear(m_Available[ring], 0, k_Wedges);
            MarkDirtyRepaint();
        }

        public void SetSelected(int ring, int index, bool on)
        {
            if (Valid(ring, index)) { m_Selected[ring][index] = on; MarkDirtyRepaint(); }
        }

        public bool IsSelected(int ring, int index) => Valid(ring, index) && m_Selected[ring][index];

        public void SetNoteSelected(int index, bool on)
        {
            if (index >= 0 && index < k_Wedges) { m_NoteSelected[index] = on; MarkDirtyRepaint(); }
        }

        public bool IsNoteSelected(int index) => index >= 0 && index < k_Wedges && m_NoteSelected[index];

        public void SetNoteHighlighted(int index, bool on)
        {
            if (index >= 0 && index < k_Wedges) { m_NoteHighlighted[index] = on; MarkDirtyRepaint(); }
        }

        public void ClearNoteHighlights()
        {
            Array.Clear(m_NoteHighlighted, 0, k_Wedges);
            MarkDirtyRepaint();
        }

        // Per-note visibility: hidden note circles are neither drawn nor labelled. Lets a
        // host show only a subset (e.g. the 5 pentatonic notes) instead of all 12.
        public void SetNoteVisible(int index, bool on)
        {
            if (index >= 0 && index < k_Wedges) { m_NoteVisible[index] = on; MarkDirtyRepaint(); PlaceLabels(); }
        }

        public void ClearNotesVisible()
        {
            for (var i = 0; i < k_Wedges; i++) m_NoteVisible[i] = false;
            MarkDirtyRepaint();
            PlaceLabels();
        }

        public void ShowAllNotes()
        {
            for (var i = 0; i < k_Wedges; i++) m_NoteVisible[i] = true;
            MarkDirtyRepaint();
            PlaceLabels();
        }

        // Inner border colour cue: this note is in the current pentatonic.
        public void SetNotePentatonic(int index, bool on)
        {
            if (index >= 0 && index < k_Wedges) { m_NotePentatonic[index] = on; MarkDirtyRepaint(); }
        }

        public void ClearNotePentatonic()
        {
            Array.Clear(m_NotePentatonic, 0, k_Wedges);
            MarkDirtyRepaint();
        }

        // Outer (yellow) border cue: this note is selected in some octave.
        public void SetNoteInAnyOctave(int index, bool on)
        {
            if (index >= 0 && index < k_Wedges) { m_NoteInAnyOctave[index] = on; MarkDirtyRepaint(); }
        }

        public void ClearNoteInAnyOctave()
        {
            Array.Clear(m_NoteInAnyOctave, 0, k_Wedges);
            MarkDirtyRepaint();
        }

        // Scale tint: a distinct wedge fill for "this wedge is in the current scale",
        // separate from Selected (chord note) and Available (outline).
        public void SetScaleTint(int ring, int index, bool on)
        {
            if (Valid(ring, index)) { m_ScaleTint[ring][index] = on; MarkDirtyRepaint(); }
        }

        public void ClearScaleTint()
        {
            for (var ring = 0; ring < k_Rings; ring++) Array.Clear(m_ScaleTint[ring], 0, k_Wedges);
            MarkDirtyRepaint();
        }

        // "Other octave" fill: the wedge holds this note in an octave other than the one
        // being edited. Filled with the sounding (yellow) colour.
        public void SetOtherOctave(int ring, int index, bool on)
        {
            if (Valid(ring, index)) { m_OtherOctave[ring][index] = on; MarkDirtyRepaint(); }
        }

        public void ClearOtherOctave()
        {
            for (var ring = 0; ring < k_Rings; ring++) Array.Clear(m_OtherOctave[ring], 0, k_Wedges);
            MarkDirtyRepaint();
        }

        bool Valid(int ring, int index) => ring >= 0 && ring < k_Rings && index >= 0 && index < k_Wedges;

        void OnPointerDown(PointerDownEvent evt)
        {
            var geo = Geometry();
            if (geo.outer <= 0f) return;

            var delta = (Vector2)evt.localPosition - geo.centre;
            var distance = delta.magnitude;

            var angle = Mathf.Atan2(delta.x, -delta.y) * Mathf.Rad2Deg;
            if (angle < 0f) angle += 360f;
            var index = Mathf.Clamp(Mathf.FloorToInt(angle / k_Degrees), 0, k_Wedges - 1);

            if (distance > geo.outer && distance <= geo.noteRadius + k_NoteRadius)
            {
                notePicked?.Invoke(MusicTheory.OuterPitchClass(index));
                evt.StopPropagation();
                return;
            }

            if (distance < geo.hole || distance > geo.outer) return;

            wedgePicked?.Invoke(distance >= geo.split ? OuterRing : InnerRing, index);
            evt.StopPropagation();
        }

        struct Geo
        {
            public Vector2 centre;
            public float outer;
            public float split;
            public float hole;
            public float noteRadius;
        }

        Geo Geometry()
        {
            var full = Mathf.Min(contentRect.width, contentRect.height) * 0.5f - 4f;
            var outer = full * k_SplitFraction + (full - full * k_SplitFraction) * 0.72f;
            return new Geo
            {
                centre = new Vector2(contentRect.width * 0.5f, contentRect.height * 0.5f),
                outer = full * 0.86f,
                split = full * 0.86f * k_SplitFraction,
                hole = full * 0.86f * k_HoleFraction,
                noteRadius = full * k_NoteFraction
            };
        }

        float Near(in Geo geo, int ring) => ring == OuterRing ? geo.split : geo.hole;
        float Far(in Geo geo, int ring) => ring == OuterRing ? geo.outer : geo.split;

        void PlaceLabels()
        {
            var geo = Geometry();
            for (var i = 0; i < k_Wedges; i++)
            {
                Place(m_WedgeLabels[OuterRing][i], WedgeCentre(geo, OuterRing, i));
                Place(m_WedgeLabels[InnerRing][i], WedgeCentre(geo, InnerRing, i));
                Place(m_NoteLabels[i], NoteCentre(geo, i));
                m_NoteLabels[i].style.display = m_NoteVisible[i] ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }

        Vector2 WedgeCentre(in Geo geo, int ring, int index)
        {
            var angle = (index * k_Degrees + k_Degrees * 0.5f - 90f) * Mathf.Deg2Rad;
            var dir = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            return geo.centre + dir * ((Near(geo, ring) + Far(geo, ring)) * 0.5f);
        }

        Vector2 NoteCentre(in Geo geo, int index)
        {
            var angle = (index * k_Degrees + k_Degrees * 0.5f - 90f) * Mathf.Deg2Rad;
            var dir = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            return geo.centre + dir * geo.noteRadius;
        }

        static void Place(Label label, Vector2 point)
        {
            label.style.left = point.x - 15f;
            label.style.top = point.y - 7f;
        }

        float WedgeStart(int index) => index * k_Degrees - 90f;

        void Paint(MeshGenerationContext context)
        {
            var painter = context.painter2D;
            var geo = Geometry();
            if (geo.outer <= 0f) return;

            // Pass 1: all fills. Doing fills first means no wedge's fill can paint over
            // a neighbouring wedge's border on their shared edge.
            for (var i = 0; i < k_Wedges; i++)
                for (var ring = 0; ring < k_Rings; ring++)
                    WedgeFill(painter, geo, ring, i);

            // Pass 2: plain edges, then highlighted (available) borders on top, so the
            // thicker highlight is never clipped by an adjacent plain edge.
            for (var i = 0; i < k_Wedges; i++)
                for (var ring = 0; ring < k_Rings; ring++)
                    if (!m_Available[ring][i]) WedgeStroke(painter, geo, ring, i);

            for (var i = 0; i < k_Wedges; i++)
                for (var ring = 0; ring < k_Rings; ring++)
                    if (m_Available[ring][i]) WedgeStroke(painter, geo, ring, i);

            // Notes last, on top of everything.
            for (var i = 0; i < k_Wedges; i++)
                Note(painter, geo, i);
        }

        void WedgePath(Painter2D painter, in Geo geo, int ring, int index)
        {
            var start = WedgeStart(index);
            painter.BeginPath();
            painter.Arc(geo.centre, Far(geo, ring), start, start + k_Degrees);
            painter.Arc(geo.centre, Near(geo, ring), start + k_Degrees, start, ArcDirection.CounterClockwise);
            painter.ClosePath();
        }

        void WedgeFill(Painter2D painter, in Geo geo, int ring, int index)
        {
            var idle = ring == OuterRing ? Palette.outerFill : Palette.innerFill;
            painter.fillColor = m_Selected[ring][index] ? Palette.selected
                : m_OtherOctave[ring][index] ? Palette.sounding
                : m_ScaleTint[ring][index] ? Palette.scaleTint
                : idle;

            WedgePath(painter, geo, ring, index);
            painter.Fill();
        }

        void WedgeStroke(Painter2D painter, in Geo geo, int ring, int index)
        {
            var available = m_Available[ring][index];
            painter.strokeColor = available ? Palette.available : Palette.edge;
            painter.lineWidth = available ? 2.5f : 1f;

            WedgePath(painter, geo, ring, index);
            painter.Stroke();
        }

        void Note(Painter2D painter, in Geo geo, int index)
        {
            if (!m_NoteVisible[index]) return;

            var centre = NoteCentre(geo, index);

            // Fill: selected (edit octave) -> sounding; else highlighted -> marked; else idle.
            painter.fillColor = m_NoteSelected[index] ? Palette.sounding
                : m_NoteHighlighted[index] ? Palette.marked
                : Palette.outerFill;

            // Inner border: coloured when the note is in the pentatonic, else plain edge.
            painter.strokeColor = m_NotePentatonic[index] ? Palette.available : Palette.edge;
            painter.lineWidth = m_NotePentatonic[index] ? 2f : 1f;

            painter.BeginPath();
            painter.Arc(centre, k_NoteRadius, 0f, 360f);
            painter.Fill();
            painter.Stroke();

            // Outer border: yellow ring when the note is selected in any octave.
            if (m_NoteInAnyOctave[index])
            {
                painter.strokeColor = Palette.sounding;
                painter.lineWidth = 2f;
                painter.BeginPath();
                painter.Arc(centre, k_NoteRadius + 3f, 0f, 360f);
                painter.Stroke();
            }
        }
    }
}
