using System;
using UnityEngine;

namespace Dffrnt.AudioKore.Dsp
{
    // Presentation attributes for the generic card builder (NodeCardBuilder, see
    // node-instrument-design.md). A node's Params struct is the control design: which fields
    // exist, and these attributes say how the generated cards lay them out. They are inert
    // everywhere else (the standard inspector ignores them, serialization is unaffected).

    // The card colours the builder can be asked for, mirroring the ParamsCard palette
    // (the mapping to actual colours lives in the editor assembly).
    public enum CardColor
    {
        Gray,
        Blue,
        Green,
        Warm,
        Purple,
        Teal,
        Red,
        Olive,
        Amber,
        Indigo,
        Plum,
        Cyan,
    }

    // Draw a float field's sibling pair (this field + its 'Y' twin) as a 2D vector pad: an XY
    // plane whose position crossfades the four spawn points (the corners). The field this marks
    // is the pad's X axis; the field named the same minus the trailing 'X' plus 'Y' is the Y axis.
    [AttributeUsage(AttributeTargets.Field)]
    public class VectorPadAttribute : PropertyAttribute
    {
    }

    // Draw this node field as its own card, in this colour. A node field (a nested 'Params'
    // of a struct implementing IDspNode) gets a card even without the attribute, in gray.
    [AttributeUsage(AttributeTargets.Field)]
    public class CardAttribute : PropertyAttribute
    {
        public readonly CardColor color;

        public CardAttribute(CardColor color)
        {
            this.color = color;
        }
    }

    // The label of the field's control in the generated cards, overriding Unity's pretty name.
    [AttributeUsage(AttributeTargets.Field)]
    public class LabelAttribute : PropertyAttribute
    {
        public readonly string text;

        public LabelAttribute(string text)
        {
            this.text = text;
        }
    }

    // The width of the label column of the field's control (the default is ParamsCard.LabelWidth).
    [AttributeUsage(AttributeTargets.Field)]
    public class LabelWidthAttribute : PropertyAttribute
    {
        public readonly float width;

        public LabelWidthAttribute(float width)
        {
            this.width = width;
        }
    }

    // Starts a card row: this field, plus the following fields without [Row], share one row.
    // An optional name renders as a caption at the start of the row ("Filter", "Pan", ...),
    // in place of the first field's own label. An optional tooltip (the caption's full name,
    // when the label is a one-glyph glyph) hovers on the caption.
    [AttributeUsage(AttributeTargets.Field)]
    public class RowAttribute : PropertyAttribute
    {
        public readonly string label;
        public readonly string tooltip;

        public RowAttribute(string label = null, string tooltip = null)
        {
            this.label = label;
            this.tooltip = tooltip;
        }
    }

    // Draws a horizontal separator line above this field's row: a subtle divider that groups the
    // rows below it. 'padding' is the space above and below the line. Read by the card builder
    // (with [Row], whose row it precedes); inert elsewhere.
    [AttributeUsage(AttributeTargets.Field)]
    public class HorizontalLineAttribute : PropertyAttribute
    {
        public readonly float padding;

        public HorizontalLineAttribute(float padding = 0f)
        {
            this.padding = padding;
        }
    }

    // How a modulated value's depth is measured — the maths the engine applies and the swing band draws.
    public enum ModKind
    {
        Linear,   // the depth is a fraction of the slider's range: base +/- depth * (max - min)
        Absolute, // the depth is in the slider's own units: base +/- depth
        Span,     // the depth is the total span: base +/- depth / 2
        Octaves,  // the depth is octaves on a log slider: base * 2^+/-depth
    }

    // Marks a swept-value struct (value + depth + rate + type) whose live value the telemetry
    // resolver pairs and whose slider the UI draws with the LFO's swing band. The value and depth
    // ranges ride here because they belong to the use, not the struct: pass the engine's own
    // consts, so the band's maths and the slider's range can never drift from what the DSP applies.
    [AttributeUsage(AttributeTargets.Field)]
    public class ModulatedAttribute : Attribute
    {
        public readonly ModKind kind;
        public readonly float valueMin;
        public readonly float valueMax;
        public readonly bool valueLog;
        public readonly float depthMax;

        public ModulatedAttribute(ModKind kind, float valueMin, float valueMax, bool valueLog, float depthMax)
        {
            this.kind = kind;
            this.valueMin = valueMin;
            this.valueMax = valueMax;
            this.valueLog = valueLog;
            this.depthMax = depthMax;
        }
    }

    // Marks a params field as published through the node's Telemetry: the sibling Telemetry
    // struct must carry a field of the same name, which is what the live resolver (the
    // generated TryLive) pairs against. Checked by the DspNodeParamsAnalyzer (AK0007);
    // inert everywhere else (serialization is unaffected).
    [AttributeUsage(AttributeTargets.Field)]
    public class TelemetryAttribute : Attribute
    {
    }

    // Lays a struct's cards out as a table of columns instead of one vertical stack: fields with
    // [LayoutCol(n)] go into column n, the rest into defaultCol. Read by the card builder.
    [AttributeUsage(AttributeTargets.Struct)]
    public class LayoutTableAttribute : Attribute
    {
        // Non-readonly: the attribute is set with named arguments.
        public int cols;
        public int defaultCol;
    }

    // The table column this field's card goes into (see LayoutTableAttribute).
    [AttributeUsage(AttributeTargets.Field)]
    public class LayoutColAttribute : Attribute
    {
        public readonly int col;

        public LayoutColAttribute(int col)
        {
            this.col = col;
        }
    }

    // Places this field's control in a row spanning the layout table's columns fromCol..toCol,
    // above the table's columns themselves (see LayoutTableAttribute): the row's width is the
    // share of columns it spans, placed from its first column. For a control that belongs over
    // a group of cards rather than inside one column's stack. Read by the card builder; inert
    // elsewhere (and on a struct without [LayoutTable]).
    [AttributeUsage(AttributeTargets.Field)]
    public class LayoutSpanAttribute : Attribute
    {
        public readonly int fromCol;
        public readonly int toCol;

        public LayoutSpanAttribute(int fromCol, int toCol)
        {
            this.fromCol = fromCol;
            this.toCol = toCol;
        }
    }

    // Draws this field's control in the card's header row (next to the title), instead of the
    // body: a bool becomes a compact bare toggle (like the bypass button, tooltip preserved),
    // anything else keeps its generated control. Read by the card builder; inert elsewhere.
    [AttributeUsage(AttributeTargets.Field)]
    public class HeaderAttribute : PropertyAttribute
    {
    }

    // Marks a gate-arp pattern field (an enum indexing a pattern list): the card renders it as
    // an int slider over the pattern numbers — the pattern's G.xx name read back at the right —
    // with the pattern itself drawn under the slider: one slot per 1/16-note cell of the
    // pattern's own loop length, each hit a bar filling its cell by the gate's fraction, ghost
    // hits (the Korg chart's outlined bars) outlined instead of filled, rests empty slots.
    // Read by the card builder; inert elsewhere.
    [AttributeUsage(AttributeTargets.Field)]
    public class GatePatternAttribute : PropertyAttribute
    {
    }
}
