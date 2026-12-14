using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // A grid of rounded on/off cells with per-cell colour, enable, and a flash flag the
    // caller drives from its own clock. Reports (column, row) on click. Mesh-drawn for
    // allocation-free repaints.
    //
    // Vendored from com.dffrnt.widgets. Rows are independent, so a column with several
    // on-cells is a chord -- which is how the pattern editor represents polyphony.
    public class ToggleGrid : VisualElement
    {
        public const float DefaultGap = 4f;
        public const float DefaultCornerRadius = 4f;
        public const float DefaultCellExtent = 16f;

        readonly int m_Columns;
        readonly int m_Rows;

        readonly bool[] m_On;
        readonly bool[] m_Enabled;
        readonly bool[] m_Flashing;
        readonly Color[] m_Colour;
        readonly bool[] m_HasColour;

        bool m_FlashLit;

        public event Action<int, int> toggled;

        public WidgetPalette Palette { get; set; } = WidgetPalette.Default;
        public Color OnColour { get; set; } = new Color(0.55f, 0.78f, 0.95f);
        public float Gap { get; set; } = DefaultGap;
        public float CornerRadius { get; set; } = DefaultCornerRadius;
        public bool ShowBorder { get; set; } = true;
        public Color BorderColour { get; set; } = new Color(0f, 0f, 0f, 0.45f);
        public float BorderWidth { get; set; } = 1.5f;
        public float CellExtent { get; set; } = DefaultCellExtent;

        public int Columns => m_Columns;
        public int Rows => m_Rows;
        public int CellCount => m_On.Length;
        public bool FlashLit => m_FlashLit;

        public ToggleGrid(int size = 4) : this(size, size) { }

        public ToggleGrid(int columns, int rows)
        {
            m_Columns = Mathf.Max(1, columns);
            m_Rows = Mathf.Max(1, rows);

            var count = m_Columns * m_Rows;
            m_On = new bool[count];
            m_Enabled = new bool[count];
            m_Flashing = new bool[count];
            m_Colour = new Color[count];
            m_HasColour = new bool[count];

            for (var i = 0; i < count; i++) m_Enabled[i] = true;

            style.minHeight = PreferredHeight(m_Rows);

            generateVisualContent += Draw;
            RegisterCallback<PointerDownEvent>(OnPointerDown);
        }

        public float PreferredHeight(int rows) => Mathf.Max(1, rows) * CellExtent + Gap * (Mathf.Max(1, rows) + 1);

        // ------------------------------------------------------------------ state

        bool ValidCell(int column, int row) => column >= 0 && column < m_Columns && row >= 0 && row < m_Rows;

        int Index(int column, int row) => row * m_Columns + column;

        public bool IsOn(int column, int row) => ValidCell(column, row) && m_On[Index(column, row)];

        public void SetOn(int column, int row, bool on) => SetOn(column, row, on, true);

        public void SetOnWithoutNotify(int column, int row, bool on) => SetOn(column, row, on, false);

        void SetOn(int column, int row, bool on, bool notify)
        {
            if (!ValidCell(column, row)) return;

            var index = Index(column, row);
            if (m_On[index] == on) return;

            m_On[index] = on;
            MarkDirtyRepaint();

            if (notify) toggled?.Invoke(column, row);
        }

        public bool IsEnabled(int column, int row) => ValidCell(column, row) && m_Enabled[Index(column, row)];

        public void SetEnabled(int column, int row, bool enabled)
        {
            if (!ValidCell(column, row)) return;
            var index = Index(column, row);
            if (m_Enabled[index] == enabled) return;
            m_Enabled[index] = enabled;
            MarkDirtyRepaint();
        }

        public bool IsFlashing(int column, int row) => ValidCell(column, row) && m_Flashing[Index(column, row)];

        public void SetFlashing(int column, int row, bool flashing)
        {
            if (!ValidCell(column, row)) return;
            var index = Index(column, row);
            if (m_Flashing[index] == flashing) return;
            m_Flashing[index] = flashing;
            MarkDirtyRepaint();
        }

        public void SetFlashLit(bool lit)
        {
            if (m_FlashLit == lit) return;
            m_FlashLit = lit;
            MarkDirtyRepaint();
        }

        public void SetColour(int column, int row, Color colour)
        {
            if (!ValidCell(column, row)) return;
            var index = Index(column, row);
            m_Colour[index] = colour;
            m_HasColour[index] = true;
            MarkDirtyRepaint();
        }

        public void ClearColour(int column, int row)
        {
            if (!ValidCell(column, row)) return;
            var index = Index(column, row);
            if (!m_HasColour[index]) return;
            m_HasColour[index] = false;
            MarkDirtyRepaint();
        }

        public Color ColourOf(int column, int row)
        {
            if (!ValidCell(column, row)) return OnColour;
            var index = Index(column, row);
            return m_HasColour[index] ? m_Colour[index] : OnColour;
        }

        public void ClearAll()
        {
            Array.Clear(m_On, 0, m_On.Length);
            MarkDirtyRepaint();
        }

        // Convenience for a step playhead: flag a whole column to flash, clearing the rest.
        public void SetPlayheadColumn(int column)
        {
            for (var c = 0; c < m_Columns; c++)
            {
                var flash = c == column;
                for (var r = 0; r < m_Rows; r++)
                    m_Flashing[Index(c, r)] = flash;
            }
            MarkDirtyRepaint();
        }

        // ------------------------------------------------------------------ interaction

        void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0) return;
            if (!Locate(evt.localPosition, out var column, out var row)) return;
            if (!m_Enabled[Index(column, row)]) return;

            SetOn(column, row, !m_On[Index(column, row)], true);
            evt.StopPropagation();
        }

        bool Locate(Vector2 local, out int column, out int row)
        {
            column = -1;
            row = -1;

            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return false;

            var cell = CellSize(rect);
            if (cell <= 0f) return false;

            var stride = cell + Gap;

            var x = local.x - Gap;
            var y = local.y - Gap;
            if (x < 0f || y < 0f) return false;

            column = Mathf.FloorToInt(x / stride);
            row = Mathf.FloorToInt(y / stride);
            if (!ValidCell(column, row)) return false;

            if (x - column * stride > cell) return false;
            if (y - row * stride > cell) return false;

            return true;
        }

        // ------------------------------------------------------------------ drawing

        float CellSize(Rect rect)
        {
            var acrossWidth = (rect.width - Gap * (m_Columns + 1)) / m_Columns;
            var downHeight = (rect.height - Gap * (m_Rows + 1)) / m_Rows;
            return Mathf.Min(acrossWidth, downHeight);
        }

        void Draw(MeshGenerationContext context)
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;

            var cell = CellSize(rect);
            if (cell <= 0f) return;

            var bordered = ShowBorder && BorderWidth > 0f;
            var cells = m_Columns * m_Rows;

            MeshDraw.RoundedRectCounts(out var fillVerts, out var fillIndices);
            MeshDraw.RoundedRectOutlineCounts(out var borderVerts, out var borderIndices);

            var vertsPerCell = fillVerts + (bordered ? borderVerts : 0);
            var indicesPerCell = fillIndices + (bordered ? borderIndices : 0);

            var mesh = context.Allocate(cells * vertsPerCell, cells * indicesPerCell, null);

            var stride = cell + Gap;
            var radius = Mathf.Min(CornerRadius, cell * 0.5f);
            ushort baseVertex = 0;

            for (var row = 0; row < m_Rows; row++)
            {
                for (var column = 0; column < m_Columns; column++)
                {
                    var index = Index(column, row);
                    var square = new Rect(Gap + column * stride, Gap + row * stride, cell, cell);

                    MeshDraw.RoundedRect(mesh, ref baseVertex, square, radius, FaceOf(index));

                    if (bordered)
                        MeshDraw.RoundedRectOutline(mesh, ref baseVertex, square, radius, BorderWidth, BorderColour);
                }
            }
        }

        Color FaceOf(int index)
        {
            var lit = m_On[index];

            // A flashing cell tints toward the highlight on the lit half of the blink,
            // so the playhead column reads over both on and off cells.
            if (m_Flashing[index] && m_FlashLit)
            {
                var baseCol = lit ? (m_HasColour[index] ? m_Colour[index] : OnColour) : Palette.background;
                return Color.Lerp(baseCol, Palette.highlight, 0.5f);
            }

            var colour = lit
                ? (m_HasColour[index] ? m_Colour[index] : OnColour)
                : Palette.background;

            if (!m_Enabled[index]) colour = new Color(colour.r, colour.g, colour.b, colour.a * 0.35f);

            return colour;
        }
    }
}
