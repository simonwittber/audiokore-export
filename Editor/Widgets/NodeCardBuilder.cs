using System;
using System.Collections.Generic;
using System.Reflection;
using Dffrnt.AudioKore.Dsp;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Generic card builder for a node graph's params tree (see node-instrument-design.md).
    //
    // A card is built for a node's 'Params' property:
    //   * a [LogRange] float is a log slider, a [Range] float/int a slider, a float3 three
    //     sliders, an enum a picker and a bool a toggle, each with a fixed-width label;
    //   * a field marked [Row] starts a row shared with the following unmarked fields;
    //   * [Label] / [LabelWidth] override the label text and column width;
    //   * a nested node's 'Params' field (the AK0001 convention: a struct implementing
    //     IDspNode with a nested Params) recurses into its own card, coloured by [Card].
    //
    // What the traversal cannot express is registered per (root type, field path) by the
    // instrument's editor assembly (in an [InitializeOnLoad] static class): a title widget
    // is inserted on the card's title row, a row widget replaces the field's generated row.
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    public static class NodeCardBuilder
    {
        class Entry
        {
            public readonly Type root;
            public readonly string path;
            public readonly Func<SerializedProperty, VisualElement> make;

            public Entry(Type root, string path, Func<SerializedProperty, VisualElement> make)
            {
                this.root = root;
                this.path = path;
                this.make = make;
            }
        }

        static readonly List<Entry> m_Titles = new List<Entry>();
        static readonly List<Entry> m_Rows = new List<Entry>();
        static readonly List<HeaderEntry> m_Headers = new List<HeaderEntry>();

        // A card-header widget: made per card of the root type, from the card's node field (its
        // path distinguishes siblings, e.g. engineA from engineB) and the live-float reader.
        class HeaderEntry
        {
            public readonly Type root;
            public readonly Func<SerializedProperty, InstrumentSettingsView.LiveFloat, VisualElement> make;

            public HeaderEntry(Type root, Func<SerializedProperty, InstrumentSettingsView.LiveFloat, VisualElement> make)
            {
                this.root = root;
                this.make = make;
            }
        }

        // The struct types that have a C# property drawer registered for them: the drawer lays the field
        // out itself, so the builder hands it a bare full-width PropertyField (no label column). Unity
        // exposes no lookup for "which types have a bespoke drawer", so compute it once by scanning the
        // project's loaded assemblies for [CustomPropertyDrawer] classes.
        static readonly HashSet<Type> m_DrawerTypes = FindDrawerTypes();

        static HashSet<Type> FindDrawerTypes()
        {
            var set = new HashSet<Type>();
            foreach (var type in UnityEditor.TypeCache.GetTypesDerivedFrom(typeof(PropertyDrawer)))
            {
                if (type.IsAbstract) continue;
                System.Reflection.CustomAttributeData data = null;
                foreach (var d in type.GetCustomAttributesData())
                    if (d.AttributeType == typeof(CustomPropertyDrawer)) { data = d; break; }
                // The target type is the attribute's constructor argument (its own field is private).
                var target = data != null && data.ConstructorArguments.Count > 0
                    ? data.ConstructorArguments[0].Value as Type
                    : null;
                if (target != null) set.Add(target);
            }
            return set;
        }

        // Registers a widget for the card's title row, for a field of a card whose root type is 'root'.
        public static void RegisterTitle(Type root, string path, Func<SerializedProperty, VisualElement> make)
            => m_Titles.Add(new Entry(root, path, make));

        // Registers a widget that replaces the field's generated row, for a card whose root type is 'root'.
        public static void RegisterRow(Type root, string path, Func<SerializedProperty, VisualElement> make)
            => m_Rows.Add(new Entry(root, path, make));

        // Registers a widget for a card's title row (its header), shown on every card whose root
        // type is 'root'. Made with the card's node field and the live-float reader (null without
        // a picked driver — e.g. the settings-asset inspector). Inserted before the on/off switch.
        public static void RegisterHeader(Type root, Func<SerializedProperty, InstrumentSettingsView.LiveFloat, VisualElement> make)
            => m_Headers.Add(new HeaderEntry(root, make));

        // The registered row widget for 'path' of the root type of 'root' (the window's bespoke cards).
        public static VisualElement Widget(SerializedProperty root, string path)
        {
            var entry = Find(m_Rows, TypeOf(root), path);
            return entry != null
                ? entry.make(root)
                : new Label("no card widget registered for " + (TypeOf(root)?.Name ?? "?") + "." + path);
        }

        // Builds the card for a node's 'Params' field, laid out from the fields' attributes.
        public static VisualElement Card(SerializedProperty nodeField, InstrumentSettingsView.MarkerFactory markers = null, InstrumentSettingsView.LiveInt live = null, InstrumentSettingsView.LiveFloat liveFloat = null)
        {
            var root = ParamsCard.Create(nodeField, Colour(nodeField), out _, out var body);
            // The card title honours the field's [Label], like the body's controls do (the property's
            // display name alone would show the raw pretty field name, e.g. 'P0' for Point 1).
            var label = Attr<LabelAttribute>(nodeField);
            if (label != null && root[0][0] is Label title)
            {
                title.text = label.text;
                title.tooltip = ParamsCard.LabelTooltip(nodeField); // a glyph title carries its full name
            }
            AddFields(nodeField, TypeOf(nodeField), root[0], body, markers, live, liveFloat); // the card's children: title row, header, body

            // The registered header widgets (a card's live readouts, say) join the title row,
            // ahead of the on/off switch.
            var rootType = TypeOf(nodeField);
            var at = ParamsDrawer.HeaderInsertIndex(root[0], nodeField);
            for (var i = 0; i < m_Headers.Count; i++)
            {
                var header = m_Headers[i];
                if (header.root != rootType) continue;
                root[0].Insert(at, header.make(nodeField, liveFloat));
                at++;
            }
            return root;
        }

        // Walks a struct's direct fields into a card's body: the shared layout for node 'Params'
        // cards and for the cards of plain nested structs (like SpaceEngine.Points), which
        // recurse into a card of their own per struct field.
        //
        // A [LayoutTable] on the struct lays the fields out as columns instead of one stack:
        // each field goes into its [LayoutCol(n)] column, or the table's default column. The
        // attribute is on the struct's type, so it is read off the C# type of the field.
        static void AddFields(SerializedProperty structField, Type root, VisualElement titleRow, VisualElement body,
            InstrumentSettingsView.MarkerFactory markers, InstrumentSettingsView.LiveInt live = null,
            InstrumentSettingsView.LiveFloat liveFloat = null)
        {
            // [Header] controls live on the title row, between the title and the on/off button
            // (which stays rightmost). Sliders and fields stretch to fill the space between; the
            // title gives up its stretch the first time one does.
            var switchProp = ParamsDrawer.SwitchProperty(structField, out _);
            void AddHeaderControl(SerializedProperty field)
            {
                var control = HeaderControl(field, markers); // sets its own grow: toggles stay compact, the rest expand
                titleRow.Insert(ParamsDrawer.HeaderInsertIndex(titleRow, structField), control);
                if (control.style.flexGrow.value > 0f && titleRow[0] is Label title)
                {
                    title.style.flexGrow = 0f;  // the title hugs its text; the expanding control takes the rest
                    title.style.minWidth = 40f; // but never collapses
                }
            }

            var table = TypeOf(structField)?.GetCustomAttribute<LayoutTableAttribute>();
            var hasPad = HasVectorPad(structField); // the 2D vector mixer, leading the card at the top right
            VisualElement padSlot = null;
            VisualElement padSliders = null; // the vector axes' sliders, parked beside the pad
            var columns = new VisualElement[table != null ? table.cols : 1];
            VisualElement controlsArea = body;
            if (hasPad)
            {
                // The vector zone leads the card: the two axes' swept-value sliders beside the
                // pad, and the engine's own controls in a clean flow below (full width again).
                padSliders = new VisualElement { style = { flexGrow = 1f, flexBasis = 0f, minWidth = 0f } };
                padSlot = new VisualElement { style = { flexShrink = 0f, width = VectorPad.Side, marginLeft = 4f } };
                var top = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.FlexStart } };
                top.Add(padSliders);
                top.Add(padSlot);
                body.Add(top);
            }
            if (table == null)
                columns[0] = controlsArea;
            else
            {
                var host = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.FlexStart } };
                for (var i = 0; i < columns.Length; i++)
                {
                    var column = new VisualElement { style = { flexDirection = FlexDirection.Column, flexGrow = 1f, flexBasis = 0f, minWidth = 0f } };
                    host.Add(column);
                    columns[i] = column;
                }
                controlsArea.Add(host);
            }

            // The container a field's control goes into: its table column, or the body (the
            // vector pad's zone leads the card; the fields themselves flow below it).
            VisualElement Container(SerializedProperty field)
            {
                if (table != null)
                {
                    var col = Attr<LayoutColAttribute>(field)?.col ?? table.defaultCol;
                    return columns[Mathf.Clamp(col, 0, columns.Length - 1)];
                }
                return controlsArea; // == body (only the vector axes' sliders sit beside the pad)
            }

            // The pending [Row] group, per container (a row never spans columns). A named row
            // ([Row("Filter")]) carries its caption, rendered at the start of the flushed row,
            // with the caption's full name as its tooltip.
            var pendings = new Dictionary<VisualElement, List<SerializedProperty>>();
            var rowCaptions = new Dictionary<VisualElement, (string label, string tooltip)>();
            // The [LayoutSpan] rows above the columns: one per distinct range, in first-use order.
            var spanRows = new List<(LayoutSpanAttribute span, VisualElement row)>();
            List<SerializedProperty> PendingsFor(VisualElement container)
            {
                if (!pendings.TryGetValue(container, out var list))
                {
                    list = new List<SerializedProperty>();
                    pendings[container] = list;
                }
                return list;
            }
            void Flush(VisualElement container)
            {
                if (!pendings.TryGetValue(container, out var pending) || pending.Count == 0) return;
                var controls = new VisualElement[pending.Count];
                for (var i = 0; i < controls.Length; i++) controls[i] = Control(pending[i], markers, live, liveFloat);
                VisualElement row;
                if (rowCaptions.TryGetValue(container, out var captioned) && !string.IsNullOrEmpty(captioned.label))
                {
                    // The caption leads the row. AddRow stretches whatever it is given, so the
                    // caption's stretch is undone afterwards: it hugs its text, and the controls
                    // take the rest.
                    var label = new Label(captioned.label) { tooltip = captioned.tooltip, style = { flexShrink = 0f, paddingRight = 4f, unityFontStyleAndWeight = FontStyle.Italic } };
                    row = ParamsCard.AddRow(container, label);
                    ParamsCard.Fill(row, controls);
                    label.style.flexGrow = 0f;
                    label.style.flexBasis = StyleKeyword.Auto;
                    label.style.width = StyleKeyword.Auto;
                }
                else
                    row = ParamsCard.AddRow(container, controls);
                pending.Clear();
                rowCaptions.Remove(container);
            }

            // Iterate the struct's direct fields only: each field's GetEndProperty is the next
            // direct field (NextVisible would also descend into nested structs, drawing them twice).
            var end = structField.GetEndProperty();
            var it = structField.Copy();
            string skipName = null; // a field the current control drives itself (the vector pad's Y axis)
            if (it.NextVisible(true))
            {
                while (it.propertyPath != end.propertyPath)
                {
                    var field = it;
                    if ((switchProp != null && field.name == switchProp.name) || field.name == ParamsDrawer.SoloField
                        || (field.name == ParamsDrawer.FadeField && field.propertyType == SerializedPropertyType.Boolean))
                    {
                        it = field.GetEndProperty(); // the card's header already carries the on/off switch, the solo button and the fade button
                        if (it.propertyPath == end.propertyPath) break;
                        continue;
                    }
                    var container = Container(field);
                    var title = Find(m_Titles, root, field.name);
                    var row = Find(m_Rows, root, field.name);
                    var span = Attr<LayoutSpanAttribute>(field);

                    if (span != null && table != null)
                    {
                        // A [LayoutSpan] field: its control joins the row spanning those columns,
                        // above the columns themselves — never a column's own rows. The control
                        // grows straight in the span row (a row-flex parent gives its children no
                        // stretch for free, so no AddRow's intermediate row here).
                        var spanRow = SpanRow(spanRows, span, columns.Length);
                        if (Attr<Dsp.VectorPadAttribute>(field) != null)
                        {
                            // The spanned 2D vector mixer: the pad leads the row and drives both
                            // axes (the Y twin's field is skipped below), its axes' sweep rows
                            // riding beside it.
                            var padPath = field.propertyPath;
                            var padY = field.serializedObject.FindProperty(padPath.Substring(0, padPath.Length - 1) + "Y");
                            if (padY != null)
                            {
                                var mixRow = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexGrow = 1f, flexBasis = 0f } };
                                var padCell = new VisualElement { style = { flexShrink = 0f, width = VectorPad.Side, marginLeft = 4f } };
                                padCell.Add(new VectorPad(AxisValue(field), AxisValue(padY), liveFloat));
                                mixRow.Add(padCell);
                                var padAxisRows = new VisualElement { style = { flexGrow = 1f, flexShrink = 1f, minWidth = 0f } };
                                padAxisRows.Add(SweepRow(field, Attr<Dsp.ModulatedAttribute>(field), markers));
                                padAxisRows.Add(SweepRow(padY, Attr<Dsp.ModulatedAttribute>(padY), markers));
                                mixRow.Add(padAxisRows);
                                spanRow.Add(mixRow);
                                skipName = padY.name;
                            }
                            else
                                ParamsCard.AddRow(spanRow, Control(field, markers, live, liveFloat));
                        }
                        else
                        {
                            var spanControl = Control(field, markers, live, liveFloat);
                            spanControl.style.flexGrow = 1f;
                            spanControl.style.flexBasis = 0f;
                            spanRow.Add(spanControl);
                        }
                    }
                    else if (Attr<Dsp.HeaderAttribute>(field) != null)
                    {
                        // [Header]: the control lives on the title row (see AddHeaderControl).
                        Flush(container);
                        AddHeaderControl(field);
                    }
                    else if (title != null)
                    {
                        Flush(container);
                        titleRow.Insert(1, title.make(field));
                    }
                    else if (row != null)
                    {
                        Flush(container);
                        container.Add(row.make(field));
                    }
                    else if (IsNodeField(field) || IsPlainStructField(field))
                    {
                        // A node's Params or a plain nested struct renders as a card of its own:
                        // full width, never folded into a [Row] — a card inside a row cell
                        // collapses (the row stretches its flex-basis-0 cells to row height).
                        Flush(container);
                        container.Add(Card(field, markers, live, liveFloat));
                    }
                    else if (Attr<Dsp.VectorPadAttribute>(field) != null)
                    {
                        // The 2D vector mixer: the pad and its two axes' sliders lead the card
                        // (the top zone, beside the pad), and the engine's own controls flow
                        // below. The walk's Y-twin skip keeps the Y field from being drawn twice.
                        Flush(container);
                        var path = field.propertyPath;
                        var y = field.serializedObject.FindProperty(path.Substring(0, path.Length - 1) + "Y");
                        if (y != null)
                        {
                            (padSlot ?? container).Add(new VectorPad(AxisValue(field), AxisValue(y), liveFloat));
                            skipName = y.name;
                            var sliders = padSliders ?? container;
                            sliders.Add(SweepRow(field, Attr<Dsp.ModulatedAttribute>(field), markers));
                            sliders.Add(SweepRow(y, Attr<Dsp.ModulatedAttribute>(y), markers));
                        }
                        else
                            ParamsCard.AddRow(container, Control(field, markers, live, liveFloat));
                    }
                    else
                    {
                        var rowAttr = Attr<RowAttribute>(field);
                        if (rowAttr != null)
                        {
                            Flush(container);
                            if (Attr<HorizontalLineAttribute>(field) is { } lineAttr)
                                container.Add(HorizontalLine(lineAttr.padding));
                            rowCaptions[container] = (rowAttr.label, rowAttr.tooltip);
                            PendingsFor(container).Add(field);
                        }
                        else if (field.name == skipName)
                        {
                            // the vector pad's hidden Y axis: the pad drives it, no control here
                        }
                        else if (pendings.TryGetValue(container, out var pending) && pending.Count > 0)
                            pending.Add(field);
                        else
                            ParamsCard.AddRow(container, Control(field, markers, live, liveFloat));
                    }
                    var next = field.GetEndProperty();
                    if (next.propertyPath == end.propertyPath) break;
                    it = next; // on to the next direct field (past any nested struct)
                }
            }
            foreach (var column in columns)
                Flush(column);

            // The spanning rows sit above the columns, in first-use order.
            for (var i = 0; i < spanRows.Count; i++)
                controlsArea.Insert(i, spanRows[i].row);
        }

        // The row spanning the table's columns [span.fromCol..span.toCol], made on first use: one
        // row per distinct range, stacked above the columns in first-use order. The columns are
        // equal shares, so the row's width and offset are the span's percentage of the table.
        static VisualElement SpanRow(List<(LayoutSpanAttribute span, VisualElement row)> order, LayoutSpanAttribute span, int cols)
        {
            foreach (var entry in order)
                if (entry.span.fromCol == span.fromCol && entry.span.toCol == span.toCol)
                    return entry.row;
            var count = Mathf.Clamp(span.toCol - span.fromCol + 1, 1, cols);
            var row = new VisualElement
            {
                style =
                {
                    flexDirection = FlexDirection.Row,
                    alignItems = Align.Center,
                    flexShrink = 1f,
                    minWidth = 0f,
                    width = Length.Percent(100f * count / cols),
                    marginLeft = Length.Percent(100f * Mathf.Clamp(span.fromCol, 0, cols - 1) / cols),
                }
            };
            order.Add((span, row));
            return row;
        }

        // A horizontal separator line ([HorizontalLine]): a subtle full-width divider, padded above
        // and below, that groups the rows under it.
        static VisualElement HorizontalLine(float padding) => new VisualElement
        {
            style =
            {
                height = 1f,
                marginTop = padding,
                marginBottom = padding,
                backgroundColor = WidgetPalette.Default.muted
            }
        };

        // A label, then three bare sliders taking equal shares (low, mid, high), for a float3 field.
        public static VisualElement BandVector(SerializedProperty vector, string label, string tooltip, float min, float max)
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginTop = 2f } };
            row.Add(new Label(label) { tooltip = tooltip, style = { flexShrink = 0f, marginRight = 6f } });
            foreach (var axis in new[] { "x", "y", "z" })
            {
                var slider = ParamsCard.SliderBare(vector, axis, tooltip, min, max);
                slider.style.flexGrow = 1f;
                slider.style.flexBasis = 0f;
                row.Add(slider);
            }
            return row;
        }

        // One control for a scalar field: label plus slider / log slider / field, chosen by the
        // field's type and attributes.
        static VisualElement Control(SerializedProperty field, InstrumentSettingsView.MarkerFactory markers, InstrumentSettingsView.LiveInt live = null, InstrumentSettingsView.LiveFloat liveFloat = null)
        {
            // A [Modulated] swept-value struct (value + depth + rate + type): one unit — the value
            // slider (with its live marker and swing band) on the label's line, depth / rate /
            // waveform on a second line under it.
            var modulated = Attr<Dsp.ModulatedAttribute>(field);
            if (modulated != null)
                return SweepRow(field, modulated, markers);

            // A [VectorPad] float: the X axis of the 2D vector mixer; its 'Y' twin (the same name
            // minus the trailing 'X', plus 'Y') is hidden — the pad drives both. Full width.
            if (Attr<Dsp.VectorPadAttribute>(field) != null)
            {
                var path = field.propertyPath;
                var yProperty = field.serializedObject.FindProperty(path.Substring(0, path.Length - 1) + "Y");
                if (yProperty != null)
                    return new VectorPad(AxisValue(field), AxisValue(yProperty), liveFloat);
            }

            // A struct with a registered property drawer (e.g. SpaceEngine.Points): the drawer draws it,
            // full width, no label column (PropertyField invokes the registered drawer).
            var structType = TypeOf(field);
            if (structType != null && m_DrawerTypes.Contains(structType))
            {
                var drawn = new PropertyField(field, string.Empty) { style = { flexGrow = 1f, flexShrink = 1f } };
                drawn.BindProperty(field); // a bare PropertyField renders nothing without a binding
                return drawn;
            }

            // A plain nested struct (e.g. SpaceEngine.Points): a card of its own, laid out from its
            // fields' attributes (which recurses into a card per struct field it contains).
            if (IsPlainStructField(field))
                return Card(field, markers, null, liveFloat);

            var labelAttr = Attr<LabelAttribute>(field);
            var label = labelAttr != null ? labelAttr.text : field.displayName;
            var widthAttr = Attr<LabelWidthAttribute>(field);
            var width = widthAttr != null ? widthAttr.width : ParamsCard.LabelWidth;
            var tooltip = ParamsCard.LabelTooltip(field); // the full name leads, so the glyph labels read

            // A [GatePattern] enum: the pattern number as an int slider, the pattern's cells
            // drawn below the slider (with the arp's playhead lighting the current cell).
            if (Attr<GatePatternAttribute>(field) != null)
                return GatePatternRow(field, label, tooltip, width, live);

            var range = Attr<RangeAttribute>(field);
            var log = Attr<LogRangeAttribute>(field);

            if (field.propertyType == SerializedPropertyType.Float && log != null)
                return Slider(field, log.min, log.max, true, markers, label, tooltip);

            if ((field.propertyType == SerializedPropertyType.Float || field.propertyType == SerializedPropertyType.Integer) && range != null)
                return Slider(field, range.min, range.max, false, markers, label, tooltip);

            // A float3 (which serializes as Generic in this editor version) or Vector3: three bare
            // sliders sharing the label's row (low, mid, high), over the field's [Range] or 0..1.
            if (field.propertyType == SerializedPropertyType.Vector3
                || (field.propertyType == SerializedPropertyType.Generic && structType == typeof(float3)))
            {
                var vmin = 0f;
                var vmax = 1f;
                if (range != null) { vmin = range.min; vmax = range.max; }
                return BandVector(field, label, tooltip, vmin, vmax);
            }

            // int, enum, bool and plain floats: a standard field.
            var plain = new PropertyField(field, string.Empty) { style = { flexGrow = 1f, flexShrink = 1f, minWidth = 24f } };
            plain.BindProperty(field); // a bare PropertyField renders nothing without a binding
            return Labelled(field, label, tooltip, plain);
        }

        // The field's slider, as our custom ParamSlider (int fields are read and written as ints, and it
        // offers the right-click reset-to-default menu). The label rides the slider's own built-in
        // label element, so one element owns the hover (the tooltip covers the label and the track
        // alike); the slider grows to fill the cell (ParamSlider's default is shrink-only).
        static VisualElement Slider(SerializedProperty field, float min, float max, bool log, InstrumentSettingsView.MarkerFactory markers,
            string label = null, string tooltip = null)
        {
            // Int fields (a transpose in semitones, a grain count) and any field marked [ShowField]
            // (a tempo in BPM) get their numeric box: dragging the slider is imprecise, and the box
            // makes the exact value typable.
            var showField = field.propertyType == SerializedPropertyType.Integer || Attr<ShowFieldAttribute>(field) != null;
            var slider = new ParamSlider(field, min, max, label, tooltip, log: log, showField: showField);
            slider.style.flexGrow = 1f;
            if (markers != null)
            {
                // The live-modulation marker: made by the caller (the window, via the instrument
                // editor's Markers) at the moment the slider exists — the one place both its
                // reference and its address (the property path) are known.
                var overlay = markers(field.propertyPath, slider);
                if (overlay != null) slider.AddModulation(overlay);
            }
            return slider;
        }

        // One [GatePattern] enum field: the pattern number as an int slider over the pattern
        // list (its G.xx name read back at the right), and the pattern itself drawn under the
        // slider — one pale rect per 1/16-note cell of the pattern's own loop length (the cells
        // group into beats, mirroring the card's white length pill), each hit a contrasting bar
        // a few pixels inside its cell filling it by the gate's fraction of the step, rests an
        // empty cell. The strip re-reads the packed pattern (the same data the render path
        // plays) whenever the property changes — slider drags and the reset menu both land
        // here — and, when the window supplies a live reader, the arp's playhead lights the
        // cell it is in.
        static VisualElement GatePatternRow(SerializedProperty field, string label, string tooltip, float width,
            InstrumentSettingsView.LiveInt live)
        {
            var palette = WidgetPalette.Default;
            var count = field.enumNames.Length;

            var root = new VisualElement();

            var line = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexShrink = 1f, minWidth = 0f, paddingRight = 6f } };
            line.Add(new Label(label) { tooltip = tooltip, style = { width = width, flexShrink = 0f } });

            var slider = new ParamSlider(field, 0, count - 1, tooltip: tooltip);
            slider.style.flexGrow = 1f;
            line.Add(slider);

            var caption = new Label(string.Empty)
            {
                tooltip = tooltip,
                style = { flexShrink = 0f, minWidth = 36f, marginLeft = 6f, unityFontStyleAndWeight = FontStyle.Bold, color = palette.text }
            };
            line.Add(caption);
            root.Add(line);

            // The pattern strip, aligned under the slider (indented past the label column): a
            // host holding the uniform cell row and, over it, an overlay for the gate bars.
            // The overlay is why the host exists — a long bar on the card runs across several
            // cells, so it is drawn across them in percent of the strip's width, not inside
            // one cell's rect (where it would clamp).
            var stripHost = new VisualElement
            {
                tooltip = tooltip,
                style =
                {
                    position = Position.Relative,
                    height = 14f,
                    marginLeft = width + 4f,
                    marginRight = 6f,
                    marginTop = 3f,
                    marginBottom = 4f,
                }
            };
            root.Add(stripHost);

            var strip = new VisualElement
            {
                tooltip = tooltip,
                style = { flexDirection = FlexDirection.Row, flexGrow = 1f }
            };
            stripHost.Add(strip);

            // The gate bars' layer. Picking passes through: the cells under it keep their
            // tooltips, and the playhead paints the cell beneath the bar.
            var overlay = new VisualElement
            {
                pickingMode = PickingMode.Ignore,
                style = { position = Position.Absolute, left = 0f, right = 0f, top = 0f, bottom = 0f }
            };
            stripHost.Add(overlay);

            var slots = new List<VisualElement>();
            var fills = new List<Color>(); // each slot's rest fill (the playhead paints over it)

            void Rebuild()
            {
                var index = field.intValue;
                var sequence = (ArpGateSequence)index;
                caption.text = field.enumDisplayNames[index];

                strip.Clear();
                overlay.Clear();
                slots.Clear();
                fills.Clear();
                var length = Arpeggiator.GateLength(sequence);

                // The gates as runs of cells: GateCell gives the bar starting at a cell, in
                // quarter-cells (scaled by 0.25 to cells), so a bar longer than one cell is one run that
                // spans the cells after it. The transcription only marks a bar's first cell.
                var starts = new List<int>();
                var runs = new List<float>();
                for (var i = 0; i < length; i++)
                {
                    var gate = Arpeggiator.GateCell(sequence, i) * 0.25f;
                    if (gate <= 0f) continue;
                    starts.Add(i);
                    runs.Add(Mathf.Min(gate, length - i));
                }

                // The cells: uniform pale rects (rests included, so the loop's length reads),
                // separated from each other by hairline borders and from the next beat by a
                // wider one — the card's white length pill groups the same way. Uniform widths
                // keep the overlay's percent positions exact. The playhead paints over the
                // pale fill.
                var coveredBy = new int[length]; // the run covering each cell, -1 = a rest
                for (var i = 0; i < length; i++) coveredBy[i] = -1;
                for (var r = 0; r < starts.Count; r++)
                    for (var j = starts[r]; j < Mathf.Min(length, starts[r] + Mathf.CeilToInt(runs[r])); j++)
                        coveredBy[j] = r;

                for (var i = 0; i < length; i++)
                {
                    var run = coveredBy[i] < 0 ? -1 : coveredBy[i];
                    var slot = new VisualElement
                    {
                        tooltip = CellTip(i, run < 0 ? 0f : runs[run], run < 0 ? -1 : starts[run]),
                        style =
                        {
                            flexGrow = 1f,
                            flexShrink = 1f,
                            minWidth = 0f,
                            marginRight = 0f,
                            borderRightWidth = (i % 4 == 3 && i < length - 1) ? 3f : 1f,
                            borderRightColor = palette.background,
                            backgroundColor = palette.muted,
                        }
                    };
                    strip.Add(slot);
                    slots.Add(slot);
                    fills.Add(palette.muted);
                }

                // The gate bars, over the cells: one bar per run, positioned in percent so it
                // spans exactly the cells it sounds — G.06's 14.5-cell bar reads as the long
                // sustain it is, not a sliver in cell 0.
                for (var r = 0; r < starts.Count; r++)
                {
                    var bar = new VisualElement
                    {
                        pickingMode = PickingMode.Ignore,
                        style =
                        {
                            position = Position.Absolute,
                            left = new Length(starts[r] * 100f / length, LengthUnit.Percent),
                            width = new Length(runs[r] * 100f / length, LengthUnit.Percent),
                            top = 0f,
                            bottom = 0f,
                        }
                    };
                    bar.Add(new VisualElement
                    {
                        pickingMode = PickingMode.Ignore,
                        style =
                        {
                            flexGrow = 1f,
                            marginTop = 2f,
                            marginBottom = 2f,
                            marginLeft = 2f,
                            marginRight = 2f,
                            backgroundColor = palette.accent,
                        }
                    });
                    overlay.Add(bar);
                }
            }

            // One cell's tooltip: what the arp plays when it steps here — its own bar, the run
            // a longer bar carries through it, or nothing.
            static string CellTip(int cell, float run, int start)
            {
                if (run <= 0f) return $"Cell {cell} — rest";
                if (cell == start) return $"Cell {cell} — hit: {run:0.##} steps";
                return $"Cell {cell} — held (the bar from cell {start} sounds for {run:0.##} steps)";
            }

            Rebuild();

            // The playhead: poll the driver's resolver (LiveTelemetry.arp.gate — the cell the arp
            // last stepped; -1 before the first step and while bypassed) and light that slot.
            // No live reader (the settings-asset inspector) — no playhead.
            if (live != null)
            {
                var path = field.propertyPath;
                var highlight = new Color(palette.accent.r, palette.accent.g, palette.accent.b, 0.5f);
                strip.schedule.Execute(() =>
                {
                    if (strip.panel == null) return;
                    var has = live(path, out var step) && step >= 0 && step < slots.Count;
                    for (var i = 0; i < slots.Count; i++)
                    {
                        var on = has && i == step;
                        slots[i].style.backgroundColor = on ? highlight : fills[i];
                    }
                }).Every(33);
            }

            strip.TrackPropertyValue(field, _ => Rebuild());
            return root;
        }

        // One [Modulated] swept-value struct as a unit. The unit's internal layout comes from the
        // struct's own fields' attributes, with the same semantics as the card walk: [Row] on an
        // inner field starts a new line (an optional caption leads it, in place of the label
        // column), [Label] on an inner field is a small inline label before the control, and a
        // [Tooltip] on an inner field shows on its control. The value's range, log-ness and the
        // band's units come from the use-site [Modulated] — DSP truth, not layout. The value
        // always leads the first line under the unit's label, so a [Row] on the value is ignored.
        // The LFO's rows (everything after the value) fold away behind a small arrow at the end
        // of the value slider; the first open state is the depth's (up when the LFO is swinging).
        static VisualElement SweepRow(SerializedProperty field, Dsp.ModulatedAttribute mod, InstrumentSettingsView.MarkerFactory markers)
        {
            var label = Attr<LabelAttribute>(field)?.text ?? field.displayName;

            var root = new VisualElement();
            VisualElement line = null;
            VisualElement lfoBox = null; // the LFO's rows, folded behind the value line's arrow
            var caption = string.Empty;
            var first = true;

            // The fold state: remembered per field once touched, so a rebuild (a preset load, an
            // undo) does not undo it; until then the depth's own state decides.
            var expanded = s_LfoExpanded.TryGetValue(field.propertyPath, out var chosen)
                ? chosen
                : IsSwept(field);

            void NewLine()
            {
                // The second line onwards folds into the LFO box (built even while hidden, so
                // the arrow has something to show).
                if (line != null && lfoBox == null)
                {
                    lfoBox = new VisualElement { style = { display = expanded ? DisplayStyle.Flex : DisplayStyle.None } };
                    root.Add(lfoBox);
                }
                line = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexShrink = 1f, minWidth = 0f, paddingRight = 6f } };
                if (first)
                {
                    // The unit's label occupies the first line, hugging its text (one glyph, one
                    // character of slider space).
                    line.Add(new Label(label) { tooltip = ParamsCard.LabelTooltip(field), style = { flexShrink = 0f, marginRight = 6f } });
                    first = false;
                }
                else if (!string.IsNullOrEmpty(caption))
                    line.Add(new Label(caption) { style = { flexShrink = 0f, paddingRight = 4f, unityFontStyleAndWeight = FontStyle.Italic } });
                else
                    line.Add(new Label(string.Empty) { style = { width = ParamsCard.LabelWidth, flexShrink = 0f } }); // aligns under the value
                caption = string.Empty;
                (lfoBox ?? root).Add(line);
            }

            // The struct's children in declaration order, each laid out from its own attributes.
            var end = field.GetEndProperty();
            var it = field.Copy();
            if (it.NextVisible(true))
            {
                while (it.propertyPath != end.propertyPath)
                {
                    var prop = it;
                    var inner = FieldOf(prop);

                    VisualElement control;
                    var grows = true;
                    if (prop.name == "value")
                    {
                        var value = new ParamSlider(prop, mod.valueMin, mod.valueMax, tooltip: ParamsCard.LabelTooltip(field), log: mod.valueLog);
                        if (markers != null)
                        {
                            // The live marker + band, addressed at the value field; added to the
                            // slider's track like the plain Slider's (AddModulation parents it).
                            var overlay = markers(prop.propertyPath, value);
                            if (overlay != null) value.AddModulation(overlay);
                        }
                        control = value;
                    }
                    else if (prop.name == "depth")
                        control = new ParamSlider(prop, 0f, mod.depthMax);
                    else if (prop.name == "rate")
                        control = new ParamSlider(prop, Sweep.MinRate, Sweep.MaxRate, log: true);
                    else if (prop.name == "pulseWidth")
                    {
                        // Pulse only: the width rides the same LFO line as depth/rate/type and
                        // shows only while the type is Pulse (the picker picks the wave's shape).
                        var slider = new ParamSlider(prop, 0.01f, 0.99f, tooltip: ParamsCard.LabelTooltip(prop));
                        var typeProperty = field.FindPropertyRelative(nameof(Sweep.type));
                        slider.style.display = IsPulseWave(typeProperty) ? DisplayStyle.Flex : DisplayStyle.None;
                        root.TrackPropertyValue(typeProperty, _ =>
                            slider.style.display = IsPulseWave(typeProperty) ? DisplayStyle.Flex : DisplayStyle.None);
                        control = slider;
                    }
                    else
                    {
                        var picker = new PropertyField(prop, string.Empty) { style = { flexShrink = 0f, width = 64f, minWidth = 0f } };
                        picker.BindProperty(prop); // a bare PropertyField renders nothing without a binding
                        control = picker;
                        grows = false;
                    }
                    if (grows) { control.style.flexGrow = 1f; control.style.flexBasis = 0f; }

                    var rowAttr = inner?.GetCustomAttribute<RowAttribute>();
                    if (rowAttr != null && !first)
                    {
                        if (inner?.GetCustomAttribute<HorizontalLineAttribute>() is { } lineAttr)
                            root.Add(HorizontalLine(lineAttr.padding));
                        caption = rowAttr.label;
                        NewLine();
                    }
                    if (line == null) NewLine();

                    var inline = inner?.GetCustomAttribute<LabelAttribute>()?.text;
                    if (!string.IsNullOrEmpty(inline) && !first)
                    {
                        // The glyph rides the slider's built-in label when it can: one element
                        // owns the hover, and the label drags the value like every stock
                        // field's label. Otherwise it stays a plain inline caption.
                        if (control is ParamSlider slider) slider.SetLabel(inline);
                        else line.Add(new Label(inline) { tooltip = ParamsCard.LabelTooltip(prop), style = { flexShrink = 0f, marginRight = 3f } });
                    }
                    line.Add(control);

                    // The fold arrow rides at the end of the value's line.
                    if (prop.name == "value")
                    {
                        Button arrow = null;
                        arrow = new Button(() =>
                        {
                            expanded = !expanded;
                            s_LfoExpanded[field.propertyPath] = expanded;
                            if (lfoBox != null) lfoBox.style.display = expanded ? DisplayStyle.Flex : DisplayStyle.None;
                            arrow.text = expanded ? FoldedOpen : FoldedShut;
                        })
                        {
                            text = expanded ? FoldedOpen : FoldedShut,
                            tooltip = "The LFO sweeping this value",
                            style =
                            {
                                width = 18f, flexShrink = 0f, marginLeft = 3f,
                                paddingTop = 0f, paddingBottom = 0f, paddingLeft = 0f, paddingRight = 0f,
                                fontSize = 10f, unityFontStyleAndWeight = FontStyle.Bold
                            }
                        };
                        line.Add(arrow);
                    }

                    var next = prop.GetEndProperty();
                    if (next.propertyPath == end.propertyPath) break;
                    it = next;
                }
            }
            if (line != null) line.style.marginBottom = 2f;
            return root;
        }

        const string FoldedOpen = "▾";  // the LFO's rows are showing
        const string FoldedShut = "▸";  // the LFO's rows are folded away

        // The fold state per swept value (by property path), kept across card rebuilds.
        static readonly System.Collections.Generic.Dictionary<string, bool> s_LfoExpanded = new System.Collections.Generic.Dictionary<string, bool>();

        // Whether a swept value's LFO is in use: the depth is up.
        static bool IsSwept(SerializedProperty field)
        {
            var depth = field.FindPropertyRelative("depth");
            return depth != null && depth.floatValue > 0f;
        }

        // Whether the sweep's LFO type is Pulse: gates the pulseWidth slider's visibility.
        static bool IsPulseWave(SerializedProperty type) =>
            type != null && (SpaceLfoType)type.enumValueIndex == SpaceLfoType.Pulse;

        // The compact control for a [Header] field: a bare toggle for bools (tooltip preserved),
        // a compact dropdown for enums, like the bypass button; anything else keeps its generated
        // control and stretches to fill the title row's remaining width.
        static VisualElement HeaderControl(SerializedProperty field, InstrumentSettingsView.MarkerFactory markers)
        {
            if (field.propertyType == SerializedPropertyType.Boolean)
            {
                var toggle = new Toggle { tooltip = field.tooltip ?? string.Empty };
                toggle.BindProperty(field);
                return toggle;
            }
            if (field.propertyType == SerializedPropertyType.Enum)
            {
                // A bare dropdown at a fixed compact width, bound to the property (so undo and
                // preset crossfades keep it in sync); the enum's current value seeds the display.
                var enumType = TypeOf(field);
                var picker = new EnumField((System.Enum)System.Enum.ToObject(enumType, field.intValue))
                {
                    tooltip = field.tooltip ?? string.Empty,
                    style = { width = 90f, flexShrink = 0f }
                };
                picker.BindProperty(field);
                return picker;
            }
            var control = Control(field, markers);
            control.style.flexGrow = 1f;
            return control;
        }

        // A hugging label plus a control that fills the rest of its cell. The label hugs its
        // text (one glyph, one character of slider space) instead of a fixed column.
        static VisualElement Labelled(SerializedProperty field, string label, string tooltip, VisualElement control)
        {
            var cell = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexShrink = 1f, minWidth = 0f, paddingRight = 6f } };
            cell.Add(new Label(label) { tooltip = tooltip, style = { flexShrink = 0f, marginRight = 6f } });
            cell.Add(control);
            return cell;
        }

        // The card colour: the field's [Card] attribute, or gray.
        static Color Colour(SerializedProperty field)
        {
            var card = Attr<CardAttribute>(field);
            if (card == null) return ParamsCard.Gray;
            switch (card.color)
            {
                case CardColor.Blue: return ParamsCard.Blue;
                case CardColor.Green: return ParamsCard.Green;
                case CardColor.Warm: return ParamsCard.Warm;
                case CardColor.Purple: return ParamsCard.Purple;
                case CardColor.Teal: return ParamsCard.Teal;
                case CardColor.Red: return ParamsCard.Red;
                case CardColor.Olive: return ParamsCard.Olive;
                case CardColor.Amber: return ParamsCard.Amber;
                case CardColor.Indigo: return ParamsCard.Indigo;
                case CardColor.Plum: return ParamsCard.Plum;
                case CardColor.Cyan: return ParamsCard.Cyan;
                default: return ParamsCard.Gray;
            }
        }

        // A node field: a nested 'Params' of a struct implementing IDspNode (the AK0001 convention).
        // Plain nested structs (like SpaceEngine.Point) are not nodes.
        static bool IsNodeField(SerializedProperty field)
        {
            var info = FieldOf(field);
            if (info == null) return false;
            var type = info.FieldType;
            if (!type.IsValueType || type.DeclaringType == null) return false;
            if (!typeof(IDspNode).IsAssignableFrom(type.DeclaringType)) return false;
            return type.GetNestedType("Params", BindingFlags.Public | BindingFlags.NonPublic) != null;
        }

        // True when the field is a plain nested struct (no property drawer, not a node's
        // Params, not a float3 or a scalar): Control renders it as a card of its own, so the
        // walk gives it a full-width slot like a node field's. (SerializedPropertyType has no
        // Struct value in this editor version, so test the C# type and exclude the scalar
        // property types handled elsewhere — a float3 serializes as Generic here, and the
        // BandVector branch draws it as three sliders.) A [Modulated] field is excluded: it
        // is a leaf — Control draws it as one sweep row (value + depth + rate + type), not
        // a card, and the [VectorPad] vector axes are sweeps that lead the card's pad zone.
        static bool IsPlainStructField(SerializedProperty field)
        {
            if (Attr<Dsp.ModulatedAttribute>(field) != null) return false;
            var structType = TypeOf(field);
            if (structType == null || !structType.IsValueType || structType == typeof(float3) || field.isArray)
                return false;
            if (m_DrawerTypes.Contains(structType)) return false;
            var pt = field.propertyType;
            return pt != SerializedPropertyType.Integer && pt != SerializedPropertyType.Float
                && pt != SerializedPropertyType.Boolean && pt != SerializedPropertyType.Enum
                && pt != SerializedPropertyType.String && pt != SerializedPropertyType.Character
                && pt != SerializedPropertyType.ObjectReference
                && pt != SerializedPropertyType.Vector2 && pt != SerializedPropertyType.Vector3
                && pt != SerializedPropertyType.Vector4 && pt != SerializedPropertyType.Color;
        }

        // True when the struct declares a [VectorPad] field (the 2D vector mixer that parks
        // right of the card's controls).
        static bool HasVectorPad(SerializedProperty structField)
        {
            var type = TypeOf(structField);
            if (type == null) return false;
            foreach (var f in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                if (f.GetCustomAttribute<Dsp.VectorPadAttribute>() != null) return true;
            return false;
        }

        // The scalar a vector-pad axis writes: a swept axis's 'value' child (the pad drags the
        // base its LFO sweeps around), or the field itself when it is still a plain float.
        static SerializedProperty AxisValue(SerializedProperty axis)
        {
            var value = axis.FindPropertyRelative("value");
            return value != null ? value : axis;
        }

        // The field's attribute of type T, read off the C# type (SerializedProperty does not
        // expose attributes in this editor version).
        static T Attr<T>(SerializedProperty property) where T : Attribute
        {
            var field = FieldOf(property);
            return field != null ? field.GetCustomAttribute<T>() : null;
        }

        // The C# type behind a SerializedProperty (its last path segment's field type).
        static Type TypeOf(SerializedProperty property)
        {
            var field = FieldOf(property);
            return field != null ? field.FieldType : null;
        }

        // The C# FieldInfo behind a SerializedProperty (ParamsCard.FieldOf, shared with the builders).
        static FieldInfo FieldOf(SerializedProperty property) => ParamsCard.FieldOf(property);

        static Entry Find(List<Entry> list, Type root, string path)
        {
            foreach (var entry in list)
                if (entry.root == root && entry.path == path) return entry;
            return null;
        }
    }
}
