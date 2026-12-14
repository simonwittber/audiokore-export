using System.Reflection;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Builds the compact "card" layout used by the effect drawers (same look as LfoParamsDrawer):
    // a gray box with a bold title row (title, then the optional solo/fade buttons and the bypass
    // toggle at the far right), a header row for the drawer's controls, then further rows.
    // Each control takes a share of its row (half by default) with a fixed-width label, and its field fills the rest.
    // Columns therefore stay aligned and scale together as the inspector resizes.
    public static class ParamsCard
    {
        public const float LabelWidth = 70f;
        public const float DefaultPercent = 50f;
        const float k_Padding = 5f;

        // Slightly tinted grays so neighbouring cards are easy to tell apart, while staying close to the LFO card's plain gray.
        public static readonly Color Gray = Color.gray;
        public static readonly Color Blue = new Color(0.45f, 0.5f, 0.58f);
        public static readonly Color Green = new Color(0.45f, 0.55f, 0.47f);
        public static readonly Color Warm = new Color(0.58f, 0.5f, 0.44f);
        public static readonly Color Purple = new Color(0.52f, 0.47f, 0.58f);
        public static readonly Color Teal = new Color(0.44f, 0.55f, 0.56f);
        public static readonly Color Red = new Color(0.58f, 0.46f, 0.46f);
        public static readonly Color Olive = new Color(0.52f, 0.52f, 0.42f);
        public static readonly Color Amber = new Color(0.58f, 0.53f, 0.4f);
        public static readonly Color Indigo = new Color(0.48f, 0.48f, 0.6f);
        public static readonly Color Plum = new Color(0.55f, 0.45f, 0.55f);
        public static readonly Color Cyan = new Color(0.36f, 0.58f, 0.62f);

        // Creates the card and its header row.
        // In the compact layout 'header' shares the title line (before the on/off switch);
        // otherwise it is its own row below the title. Fill it with Fill(header, ...).
        // Add the remaining controls to 'body' with AddRow; while the card's switch is off
        // (bypass on, or an enabled toggle off) the body hides and the header controls disable.
        public static VisualElement Create(SerializedProperty property, Color background, out VisualElement header, out VisualElement body, bool compact = false)
        {
            var root = new VisualElement
            {
                style =
                {
                    backgroundColor = new StyleColor(background),
                    paddingLeft = k_Padding, paddingRight = k_Padding, paddingTop = k_Padding, paddingBottom = k_Padding,
                    marginTop = 0f, marginBottom = 0f // cards sit flush; colour, not spacing, separates sections
                }
            };

            var switchProp = ParamsDrawer.SwitchProperty(property, out var offWhenTrue);

            if (compact)
            {
                // One line: the title, then the header controls, then the on/off button at the far right.
                var title = new Label(property.displayName)
                {
                    tooltip = property.tooltip,
                    style = { unityFontStyleAndWeight = FontStyle.Bold, minWidth = 40f, flexShrink = 1f, overflow = Overflow.Hidden }
                };
                header = Row();
                header.style.flexGrow = 1f;
                header.style.minWidth = 0f;

                var line = Row();
                line.Add(title);
                line.Add(header);
                var solo = ParamsDrawer.SoloProperty(property);
                if (solo != null) line.Add(SoloButton.Create(solo));
                var fade = ParamsDrawer.FadeProperty(property);
                if (fade != null) line.Add(FadeButton.Create(fade));
                if (switchProp != null) line.Add(BypassButton.Create(switchProp, offWhenTrue));
                root.Add(line);
            }
            else
            {
                // The title shares the top line with the on/off button, which sits at the right.
                var title = new Label(property.displayName)
                {
                    tooltip = property.tooltip,
                    style = { unityFontStyleAndWeight = FontStyle.Bold, marginTop = 4f, flexGrow = 1f, flexShrink = 1f, minWidth = 0f }
                };
                var titleRow = Row();
                titleRow.Add(title);
                var solo = ParamsDrawer.SoloProperty(property);
                if (solo != null) titleRow.Add(SoloButton.Create(solo));
                var fade = ParamsDrawer.FadeProperty(property);
                if (fade != null) titleRow.Add(FadeButton.Create(fade));
                if (switchProp != null) titleRow.Add(BypassButton.Create(switchProp, offWhenTrue));
                root.Add(titleRow);

                header = Row();
                root.Add(header);
            }

            body = new VisualElement();
            root.Add(body);

            // The switch stays enabled; the header controls disable and the body hides while the card is off.
            BypassGate.Apply(root, switchProp, header, offWhenTrue);
            BypassGate.ApplyHidden(root, switchProp, body, offWhenTrue);
            return root;
        }

        // Adds a row of controls to 'body'. Every control takes an equal share of the row's width.
        public static VisualElement AddRow(VisualElement body, params VisualElement[] controls)
        {
            var row = Row();
            foreach (var control in controls)
            {
                control.style.flexGrow = 1f;
                control.style.flexBasis = 0f;
                row.Add(control);
            }
            body.Add(row);
            return row;
        }

        // Adds controls to an existing row (such as the header).
        // The last control drops its percentage width and stretches to take whatever space is left on the row.
        public static void Fill(VisualElement row, params VisualElement[] controls)
        {
            for (var i = 0; i < controls.Length; i++)
            {
                if (i == controls.Length - 1)
                {
                    controls[i].style.width = StyleKeyword.Auto;
                    controls[i].style.flexGrow = 1f;
                    controls[i].style.flexShrink = 1f;
                }
                row.Add(controls[i]);
            }
        }

        // A label plus a slider (no numeric field) over the given range. The tooltip is the
        // field's full name plus its description, so the glyph labels read on hover even
        // where the params carry no [Tooltip] of their own.
        public static VisualElement Slider(SerializedProperty parent, string name, string label, string tooltip, float min, float max)
        {
            var property = parent.FindPropertyRelative(name);
            return new ParamSlider(property, min, max, label, LabelTooltip(property.displayName, tooltip));
        }

        // A label plus a log slider (no numeric field) over the given range.
        public static VisualElement LogSlider(SerializedProperty parent, string name, string label, string tooltip, float min, float max)
        {
            var property = parent.FindPropertyRelative(name);
            return new ParamSlider(property, min, max, label, LabelTooltip(property.displayName, tooltip), log: true);
        }

        // A label, a slider and an editable numeric field over the given range.
        public static VisualElement SliderField(SerializedProperty parent, string name, string label, string tooltip, float min, float max)
        {
            var property = parent.FindPropertyRelative(name);
            return new ParamSlider(property, min, max, label, LabelTooltip(property.displayName, tooltip), showField: true);
        }

        // A slider alone (no label, no numeric field) over the given range, sized to fill its cell.
        public static ParamSlider SliderBare(SerializedProperty parent, string name, string tooltip, float min, float max)
            => new ParamSlider(parent.FindPropertyRelative(name), min, max, tooltip: tooltip);

        // The default value of a field, read from the nearest containing struct's static Default
        // (e.g. a point's cutoff from Point.Default, a grain row's from SpaceEngine.Params.Default).
        // Null when no containing struct exposes one.
        public static object DefaultOf(SerializedProperty property)
        {
            var type = property.serializedObject.targetObject.GetType();
            var segments = property.propertyPath.Split('.');
            var fields = new FieldInfo[segments.Length];
            for (var i = 0; i < segments.Length; i++)
            {
                var segment = segments[i];
                if (segment.Contains('.')) return null; // an array element: no default resolution
                var field = type.GetField(segment, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (field == null) return null;
                fields[i] = field;
                type = field.FieldType;
            }
            for (var i = segments.Length - 1; i >= 0; i--)
            {
                var declaring = fields[i].DeclaringType;
                if (declaring == null) continue;
                var def = declaring.GetProperty("Default", BindingFlags.Static | BindingFlags.Public);
                if (def != null && def.PropertyType == declaring)
                {
                    // The default instance of the containing struct, then down to the field itself.
                    var instance = def.GetValue(null);
                    for (var j = i; j < segments.Length; j++)
                    {
                        var sub = instance.GetType().GetField(segments[j], BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (sub == null) return null;
                        instance = sub.GetValue(instance);
                    }
                    return instance;
                }
            }
            return null;
        }

        // The C# FieldInfo behind a SerializedProperty, walking the property path from the object's type.
        public static FieldInfo FieldOf(SerializedProperty property)
        {
            var type = property.serializedObject.targetObject.GetType();
            var segments = property.propertyPath.Split('.');
            for (var i = 0; i < segments.Length - 1; i++)
            {
                var segment = segments[i];
                var field = type.GetField(segment, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (field == null && segment.Contains(".Array.data["))
                {
                    // An array element: the field is the part before '.Array', the type its element type.
                    field = type.GetField(segment.Substring(0, segment.IndexOf(".Array")), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (field == null) return null;
                    type = field.FieldType.GetElementType();
                    continue;
                }
                if (field == null) return null;
                type = field.FieldType;
            }
            return type.GetField(segments[segments.Length - 1], BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        }

        // A label's tooltip: the field's full name first — the one-glyph labels need it back —
        // then the field's own description.
        public static string LabelTooltip(SerializedProperty property)
            => LabelTooltip(property.displayName, property.tooltip);

        public static string LabelTooltip(string name, string tooltip)
            => string.IsNullOrEmpty(tooltip) ? name : name + " — " + tooltip;

        // A fixed-width label plus a label-less field for the child property 'name', together taking 'percent' of the row.
        // Ranged scalars ride our own ParamSlider instead: its built-in label hugs the text and
        // drags the value (the stock PropertyField's slider cannot be dragged from its label).
        public static VisualElement Field(SerializedProperty parent, string name, string label, float percent = DefaultPercent)
        {
            var property = parent.FindPropertyRelative(name);
            // Padding instead of a margin keeps the gap inside the percentage, so two 50% controls fill the row exactly.
            var control = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexShrink = 0f, width = Length.Percent(percent), paddingRight = 6f } };
            if (property == null)
            {
                control.Add(new Label(label) { tooltip = null, style = { flexShrink = 0f, marginRight = 6f } });
                control.Add(new Label("missing: " + name));
                return control;
            }

            var info = FieldOf(property);
            if (property.propertyType == SerializedPropertyType.Float || property.propertyType == SerializedPropertyType.Integer)
            {
                var range = info?.GetCustomAttribute<RangeAttribute>();
                var log = info?.GetCustomAttribute<LogRangeAttribute>();
                if (range != null || log != null)
                {
                    var tooltip = LabelTooltip(property);
                    var slider = log != null
                        ? new ParamSlider(property, log.min, log.max, label, tooltip, log: true, showField: true)
                        : new ParamSlider(property, range.min, range.max, label, tooltip,
                            showField: property.propertyType == SerializedPropertyType.Integer);
                    slider.style.flexGrow = 1f;
                    slider.style.flexShrink = 1f;
                    slider.style.minWidth = 0f;
                    control.Add(slider);
                    return control;
                }
            }

            control.Add(new Label(label) { tooltip = LabelTooltip(property), style = { flexShrink = 0f, marginRight = 6f } });
            var field = new PropertyField(property, string.Empty) { style = { flexGrow = 1f, flexShrink = 1f, minWidth = 0f } };
            field.BindProperty(property); // a bare PropertyField renders nothing without a binding
            control.Add(field);
            return control;
        }

        // A compact number cell: a small label above a plain float box (no slider), bound to the child property 'name'.
        // Cells share their row equally, so several values fit on one line.
        public static VisualElement Number(SerializedProperty parent, string name, string label)
        {
            var property = parent.FindPropertyRelative(name);
            var cell = new VisualElement { style = { flexGrow = 1f, flexShrink = 1f, flexBasis = 0f, minWidth = 0f, paddingRight = 4f } };
            cell.Add(new Label(label) { tooltip = property != null ? LabelTooltip(property) : null, style = { fontSize = 10f, unityTextAlign = TextAnchor.LowerLeft } });
            if (property == null)
            {
                cell.Add(new Label("missing: " + name));
                return cell;
            }

            var field = new FloatField { style = { minWidth = 0f, marginLeft = 0f, marginRight = 0f } };
            field.BindProperty(property);
            cell.Add(field);
            return cell;
        }

        static VisualElement Row() => new VisualElement
        {
            style = { flexDirection = FlexDirection.Row, alignItems = Align.Center }
        };
    }
}
