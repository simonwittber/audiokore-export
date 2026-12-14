using System;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // A self-contained slider bound to a serialized float/int field: an optional fixed-width
    // label, a linear or log scale, an optional editable numeric field, and a right-click menu
    // that resets the value to the containing struct's static Default (the codebase's convention).
    //
    // A stock Slider's internal track swallows the pointer and click events, so the reset lives
    // in a right-click menu on this wrapper (the one surface we control), and the modulation
    // overlay (SliderBandOverlay) is hosted here directly - callers never query the tree for it.
    // The vertical variant is a small slider of our own (VTrack): the platform has no public
    // vertical slider, and owning the track means it also gets double-click-to-reset natively.
    public class ParamSlider : VisualElement
    {
        readonly SerializedProperty m_Property;
        readonly bool m_Integer;
        readonly LogScale? m_Scale; // null = linear
        readonly object m_Default;   // null = no known default
        readonly MiniMenu m_Menu;    // null when there is no default

        // The horizontal track, for callers that reach into it (the overlay does). Null for the vertical variant.
        public Slider Track { get; }

        // The serialized property this slider is bound to (its full path is the marker's address).
        public SerializedProperty Property => m_Property;

        public ParamSlider(SerializedProperty property, float min, float max,
            string label = null, string tooltip = null,
            bool log = false, bool showField = false, bool vertical = false,
            string elementName = null)
        {
            m_Property = property;
            // An enum property rides its int value (a [GatePattern] pattern number), like an int field.
            m_Integer = property.propertyType == SerializedPropertyType.Integer
                || property.propertyType == SerializedPropertyType.Enum;
            m_Scale = log ? (LogScale?)new LogScale(min, max) : null;
            m_Default = ParamsCard.DefaultOf(property);

            if (elementName != null) name = elementName;
            style.flexShrink = 1f;
            style.minWidth = 0f;

            if (vertical)
            {
                style.flexDirection = FlexDirection.Column;
                if (label != null)
                    Add(new Label(label) { tooltip = Tip(tooltip), style = { fontSize = 10f, unityTextAlign = TextAnchor.LowerCenter, marginBottom = 2f } });
                var track = new VTrack(m_Scale == null ? min : 0f, m_Scale == null ? max : 1f) { tooltip = Tip(tooltip) };
                track.style.flexGrow = 1f;
                track.style.minHeight = 30f;
                track.style.alignSelf = Align.Center;
                track.valueChanged += v => Write(FromDisplay(v));
                track.value = ToDisplay(Read());
                if (m_Default != null) track.reset = () => Write((float)Convert.ChangeType(m_Default, typeof(float)));
                track.TrackPropertyValue(m_Property, p => track.value = ToDisplay(ReadOf(p)));
                Add(track);
            }
            else
            {
                style.flexDirection = FlexDirection.Row;
                style.alignItems = Align.Center;
                // The Slider's built-in label: one element owns the label and the track, so the
                // tooltip set on the slider hovers over both (a separate sibling label kept its
                // own tooltip state, and null ones — params with no [Tooltip] — hovered nothing).
                Track = new Slider(m_Scale == null ? min : 0f, m_Scale == null ? max : 1f) { tooltip = Tip(tooltip) };
                if (label != null) SetLabel(label);
                Track.style.flexGrow = 1f;
                Track.style.flexShrink = 1f;
                Track.style.flexBasis = 0f;
                Track.style.minWidth = label == null ? 20f : 40f;
                Add(Track);
                Track.SetValueWithoutNotify(ToDisplay(Read()));
                Track.RegisterValueChangedCallback(evt => Write(FromDisplay(evt.newValue)));
                Track.TrackPropertyValue(m_Property, p => Track.SetValueWithoutNotify(ToDisplay(ReadOf(p))));
                if (showField) Add(NumericField());
            }

            if (m_Default != null)
            {
                // The stock slider swallows double-clicks, so on the horizontal variant the reset is a
                // right-click menu on this wrapper (the pointer-down bubbles past the internal track).
                // The VTrack variant gets the same menu plus a native double-click.
                m_Menu = new MiniMenu(("Reset to default", () => Write((float)Convert.ChangeType(m_Default, typeof(float)))));
                RegisterCallback<PointerDownEvent>(e =>
                {
                    if (e.button != 1) return;
                    m_Menu.ShowAt(RootOf(this), new Vector2(e.position.x, e.position.y));
                });
            }
        }

        // Puts the label on the track's built-in label element, also after construction (the
        // swept LFO rows' D / ⏱ / ◧ glyphs). Unity's USS clamps field labels to a 120px
        // min-width; zeroing it lets the label hug its text — a one-glyph label takes one
        // character of slider space, and the label drags the value like every stock field's.
        public void SetLabel(string label)
        {
            if (Track == null) return;
            Track.label = label;
            Track.labelElement.style.minWidth = 0f;
            Track.labelElement.style.width = StyleKeyword.Auto;
            Track.labelElement.style.flexShrink = 0f;
            Track.labelElement.style.marginRight = 4f;
        }

        // Lays a modulation overlay over the track (horizontal sliders only).
        public void AddModulation(SliderBandOverlay overlay)
        {
            if (Track != null) overlay.AttachTo(Track);
        }

        // A value in real units as a position 0..1 on the track (log sliders normalise in log
        // space, so the overlay's positions match the slider's own handle). Horizontal sliders only.
        public float Normalize(float value) => m_Scale == null
            ? Mathf.InverseLerp(Track.lowValue, Track.highValue, value)
            : m_Scale.Value.ToNormal(value);

        string Tip(string tooltip)
        {
            // The full name always hovers: where the params carry no [Tooltip] the display
            // name stands alone, so the one-glyph labels still read.
            var tip = tooltip ?? ParamsCard.LabelTooltip(m_Property);
            if (m_Default != null) tip = (tip ?? string.Empty) + "  Right-click to reset to default.";
            return tip;
        }

        // The box is an int box when the backing field is an int (e.g. a transpose in semitones).
        VisualElement NumericField()
        {
            if (m_Integer)
            {
                var intField = new IntegerField { style = { width = 56f, flexShrink = 0f, marginLeft = 4f } };
                intField.BindProperty(m_Property);
                return intField;
            }
            var floatField = new FloatField { style = { width = 64f, flexShrink = 0f, marginLeft = 4f } };
            floatField.BindProperty(m_Property);
            return floatField;
        }

        float Read() => ReadOf(m_Property);

        float ReadOf(SerializedProperty p) => m_Integer ? (float)p.intValue : p.floatValue;

        float ToDisplay(float value) => m_Scale == null ? value : m_Scale.Value.ToNormal(value);

        float FromDisplay(float normalized) => m_Scale == null ? normalized : m_Scale.Value.FromNormal(normalized);

        void Write(float value)
        {
            if (m_Integer) m_Property.intValue = (int)value;
            else m_Property.floatValue = value;
            m_Property.serializedObject.ApplyModifiedProperties();
        }

        // The element's topmost ancestor (the window's root element).
        internal static VisualElement RootOf(VisualElement element)
        {
            var root = element;
            while (root.parent != null) root = root.parent;
            return root;
        }

        // The element's position in its root's coordinates, by walking up and adding each layout offset.
        internal static Vector2 RootPositionOf(VisualElement element)
        {
            var x = 0f;
            var y = 0f;
            var current = element;
            while (current != null && current.parent != null)
            {
                x += current.layout.x;
                y += current.layout.y;
                current = current.parent;
            }
            return new Vector2(x, y);
        }
    }

    // A small popup menu of one-line items, shown at a root position. It hides itself when any
    // item is picked or a pointer goes down outside of it. Built because this build of UIElements
    // exposes no way to attach a context menu to an arbitrary element.
    sealed class MiniMenu : VisualElement
    {
        VisualElement m_Scope;
        EventCallback<PointerDownEvent> m_ScopeHandler;

        public MiniMenu(params (string title, System.Action action)[] items)
        {
            style.position = Position.Absolute;
            style.zIndex = 100;
            style.backgroundColor = new StyleColor(new Color(0.15f, 0.15f, 0.17f));
            style.paddingLeft = 4f;
            style.paddingRight = 4f;
            style.paddingTop = 3f;
            style.paddingBottom = 3f;
            style.borderTopLeftRadius = 4f;
            style.borderTopRightRadius = 4f;
            style.borderBottomLeftRadius = 4f;
            style.borderBottomRightRadius = 4f;

            foreach (var item in items)
            {
                var label = new Label(item.title)
                {
                    style =
                    {
                        paddingLeft = 10f, paddingRight = 10f, paddingTop = 3f, paddingBottom = 3f,
                        fontSize = 11f, color = new StyleColor(new Color(0.85f, 0.85f, 0.87f))
                    }
                };
                label.RegisterCallback<PointerDownEvent>(e =>
                {
                    e.StopPropagation();
                    item.action();
                    Hide();
                });
                label.RegisterCallback<PointerEnterEvent>(e => label.style.backgroundColor = new StyleColor(new Color(0.3f, 0.45f, 0.6f, 0.9f)));
                label.RegisterCallback<PointerLeaveEvent>(e => label.style.backgroundColor = StyleKeyword.Null);
                Add(label);
            }
        }

        public void ShowAt(VisualElement root, Vector2 position)
        {
            m_Scope = root;
            style.left = position.x;
            style.top = position.y;
            root.Add(this);
            // Register the close-on-outside-click handler only after the current event finishes
            // dispatching, so the click that opened the menu cannot close it again as it bubbles.
            root.schedule.Execute(() =>
            {
                if (parent == null) return; // closed before the handler registered
                if (m_ScopeHandler != null) m_Scope.UnregisterCallback(m_ScopeHandler);
                m_ScopeHandler = new EventCallback<PointerDownEvent>(OnScopePointerDown);
                root.RegisterCallback(m_ScopeHandler);
            });
        }

        void OnScopePointerDown(PointerDownEvent e)
        {
            if (Contains(e.target as VisualElement)) return;
            Hide();
        }

        public void Hide()
        {
            if (m_ScopeHandler != null && m_Scope != null)
            {
                m_Scope.UnregisterCallback(m_ScopeHandler);
                m_ScopeHandler = null;
            }
            RemoveFromHierarchy();
        }
    }

    // A minimal vertical slider we own end to end: a track with a fill from the bottom and a
    // handle, drag support, and double-click. The platform's Slider is horizontal-only and its
    // internals swallow events, so the vertical variant is written here instead of rotated.
    sealed class VTrack : VisualElement
    {
        float m_Min, m_Max;
        float m_Value;
        bool m_Dragging;
        VisualElement m_Body, m_Fill, m_Handle;
        VisualElement m_DragRoot;
        EventCallback<PointerMoveEvent> m_DragMove;
        EventCallback<PointerUpEvent> m_DragUp;

        public event System.Action<float> valueChanged;
        public System.Action reset; // double-click; null when there is no default

        public float value
        {
            get => m_Value;
            set
            {
                m_Value = Mathf.Clamp(value, m_Min, m_Max);
                LayoutParts();
            }
        }

        public VTrack(float min, float max)
        {
            m_Min = min;
            m_Max = max;
            m_Value = min;
            style.width = 22f; // the grab width around the thin track
            pickingMode = PickingMode.Position;

            m_Body = new VisualElement
            {
                style =
                {
                    position = Position.Absolute, left = 9f, right = 9f, top = 0f, bottom = 0f,
                    backgroundColor = new StyleColor(new Color(0.22f, 0.22f, 0.24f)),
                    borderTopLeftRadius = 2f, borderTopRightRadius = 2f, borderBottomLeftRadius = 2f, borderBottomRightRadius = 2f
                }
            };
            m_Fill = new VisualElement { style = { position = Position.Absolute, left = 0f, right = 0f, bottom = 0f, backgroundColor = new StyleColor(new Color(0.4f, 0.55f, 0.75f)) } };
            m_Handle = new VisualElement { style = { position = Position.Absolute, left = -2f, right = -2f, height = 3f, backgroundColor = new StyleColor(Color.white) } };
            m_Body.Add(m_Fill);
            m_Body.Add(m_Handle);
            Add(m_Body);

            m_Body.RegisterCallback<GeometryChangedEvent>(_ => LayoutParts());
            m_Body.RegisterCallback<PointerDownEvent>(OnPointerDown);
        }

        void OnPointerDown(PointerDownEvent e)
        {
            if (e.clickCount == 2)
            {
                if (reset != null) reset();
                return;
            }
            SetFromGlobalY(e.position.y);
            m_Dragging = true;
            // No pointer capture in this UIElements: follow the drag from the root while it lasts.
            m_DragRoot = ParamSlider.RootOf(m_Body);
            m_DragMove = new EventCallback<PointerMoveEvent>(OnDragMove);
            m_DragUp = new EventCallback<PointerUpEvent>(_ => EndDrag());
            m_DragRoot.RegisterCallback(m_DragMove);
            m_DragRoot.RegisterCallback(m_DragUp);
        }

        void OnDragMove(PointerMoveEvent e)
        {
            if (!m_Dragging) return;
            SetFromGlobalY(e.position.y);
        }

        void EndDrag()
        {
            if (!m_Dragging) return;
            m_Dragging = false;
            if (m_DragRoot != null)
            {
                m_DragRoot.UnregisterCallback(m_DragMove);
                m_DragRoot.UnregisterCallback(m_DragUp);
                m_DragRoot = null;
            }
        }

        // Sets the value from a pointer position in the window's (root's) coordinates.
        void SetFromGlobalY(float globalY)
        {
            var height = m_Body.contentRect.height;
            if (height <= 0f) return;
            var top = ParamSlider.RootPositionOf(m_Body).y;
            var t = 1f - (globalY - top) / height; // the fill runs from the bottom up
            var newValue = Mathf.Lerp(m_Min, m_Max, Mathf.Clamp01(t));
            if (Mathf.Approximately(newValue, m_Value)) return;
            m_Value = newValue;
            LayoutParts();
            valueChanged?.Invoke(newValue);
        }

        void LayoutParts()
        {
            var height = m_Body.contentRect.height;
            if (height <= 0f) return;
            var t = (m_Max - m_Min) <= 0f ? 0f : (m_Value - m_Min) / (m_Max - m_Min);
            m_Fill.style.height = t * height;
            m_Handle.style.top = (1f - t) * height - 1.5f;
        }
    }
}
