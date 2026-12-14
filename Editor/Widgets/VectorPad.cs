using Dffrnt.AudioKore;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // The grain engines' 2D vector mixer: a small square pad beside the card's controls whose
    // position weights the four spawn points bilinearly (1 bottom-left, 2 bottom-right,
    // 3 top-left, 4 top-right — the point cards' colours). Drag sets the position; both axes
    // write through the serialized properties, so Undo and preset applies work as usual.
    public sealed class VectorPad : VisualElement
    {
        public const float Side = 72f;

        // The corners' colours, matching the point cards / the lanes' playheads.
        static readonly Color[] k_Corners =
        {
            new Color(0.95f, 0.62f, 0.36f), // 1 amber
            new Color(0.55f, 0.85f, 0.55f), // 2 green
            new Color(0.80f, 0.55f, 0.85f), // 3 plum
            new Color(0.45f, 0.85f, 0.90f), // 4 cyan
        };

        readonly SerializedProperty m_X;
        readonly SerializedProperty m_Y;
        readonly Label m_Dot;
        readonly InstrumentSettingsView.LiveFloat m_Live; // null = no telemetry readback (the settings inspector)
        Vector2 m_Pos = new Vector2(0.5f, 0.5f); // 0..1, y up
        bool m_HasLive;
        Vector2 m_LivePos; // the telemetry read-back (the swept axes' live position), 0..1, y up

        public VectorPad(SerializedProperty x, SerializedProperty y, InstrumentSettingsView.LiveFloat live = null)
        {
            m_X = x;
            m_Y = y;
            m_Live = live;

            style.width = Side;
            style.height = Side;
            style.flexShrink = 0f;
            style.backgroundColor = new Color(0.12f, 0.12f, 0.13f);
            style.borderTopLeftRadius = 3f; style.borderTopRightRadius = 3f;
            style.borderBottomLeftRadius = 3f; style.borderBottomRightRadius = 3f;
            tooltip = x.tooltip;

            // The corner numbers, in the points' colours (1 bottom-left, 2 bottom-right,
            // 3 top-left, 4 top-right — the DSP's bilinear order). Edge-anchored, so they
            // survive the layout.
            for (var i = 0; i < 4; i++)
            {
                var onRight = i is 1 or 3;
                var onTop = i >= 2;
                Add(new Label((i + 1).ToString())
                {
                    style =
                    {
                        position = Position.Absolute,
                        left = onRight ? float.NaN : 3f,
                        right = onRight ? 3f : float.NaN,
                        top = onTop ? 1f : float.NaN,
                        bottom = onTop ? float.NaN : 1f,
                        fontSize = 8f,
                        unityFontStyleAndWeight = FontStyle.Bold,
                        color = k_Corners[i]
                    }
                });
            }

            m_Dot = new Label("●")
            {
                pickingMode = PickingMode.Ignore,
                style =
                {
                    position = Position.Absolute,
                    fontSize = 9f,
                    color = Color.white,
                    unityTextAlign = TextAnchor.MiddleCenter
                }
            };
            Add(m_Dot);

            generateVisualContent += Draw;
            Read();
            RegisterCallback<GeometryChangedEvent>(_ => PlaceDot());
            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerUpEvent>(OnPointerUp);

            // Keep in step with undo / preset applies of either axis.
            this.TrackPropertyValue(m_X, _ => Read());
            this.TrackPropertyValue(m_Y, _ => Read());

            // The live marker: poll the telemetry resolver like the sliders' overlays do. The
            // axes' properties are the swept values' 'value' children, whose paths are exactly
            // what the generated resolver keys on.
            if (live != null)
                schedule.Execute(Poll).Every(33);
        }

        void Poll()
        {
            if (panel == null) return;
            m_HasLive = m_Live(m_X.propertyPath, out var x);
            var y = 0f;
            if (m_HasLive) m_HasLive = m_Live(m_Y.propertyPath, out y);
            if (m_HasLive) m_LivePos = new Vector2(x, y);
            MarkDirtyRepaint();
        }

        void Read()
        {
            m_Pos.x = Mathf.Clamp01(m_X.floatValue);
            m_Pos.y = Mathf.Clamp01(m_Y.floatValue);
            PlaceDot();
        }

        void Write()
        {
            m_X.serializedObject.Update();
            m_X.floatValue = m_Pos.x;
            m_Y.floatValue = m_Pos.y;
            m_X.serializedObject.ApplyModifiedProperties();
            PlaceDot();
        }

        void PlaceDot()
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;
            m_Dot.style.left = m_Pos.x * rect.width - 6f;
            m_Dot.style.top = (1f - m_Pos.y) * rect.height - 7f;
            MarkDirtyRepaint();
        }

        void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0) return;
            this.CapturePointer(evt.pointerId);
            MoveTo(evt.localPosition);
            evt.StopPropagation();
        }

        void OnPointerMove(PointerMoveEvent evt)
        {
            if (!this.HasPointerCapture(evt.pointerId)) return;
            MoveTo(evt.localPosition);
        }

        void OnPointerUp(PointerUpEvent evt)
        {
            if (this.HasPointerCapture(evt.pointerId)) this.ReleasePointer(evt.pointerId);
        }

        void MoveTo(Vector2 local)
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;
            m_Pos.x = Mathf.Clamp01(local.x / rect.width);
            m_Pos.y = Mathf.Clamp01(1f - local.y / rect.height);
            Write();
        }

        // The quartering grid and the cross through the current position.
        void Draw(MeshGenerationContext context)
        {
            var painter = context.painter2D;
            var rect = contentRect;

            painter.strokeColor = new Color(1f, 1f, 1f, 0.08f);
            painter.lineWidth = 1f;
            painter.BeginPath();
            painter.MoveTo(new Vector2(rect.width * 0.5f, 0f));
            painter.LineTo(new Vector2(rect.width * 0.5f, rect.height));
            painter.MoveTo(new Vector2(0f, rect.height * 0.5f));
            painter.LineTo(new Vector2(rect.width, rect.height * 0.5f));
            painter.Stroke();

            var dot = new Vector2(m_Pos.x * rect.width, (1f - m_Pos.y) * rect.height);
            painter.strokeColor = new Color(1f, 1f, 1f, 0.35f);
            painter.BeginPath();
            painter.MoveTo(new Vector2(0f, dot.y));
            painter.LineTo(dot);
            painter.LineTo(new Vector2(rect.width, dot.y));
            painter.MoveTo(new Vector2(dot.x, 0f));
            painter.LineTo(dot);
            painter.LineTo(new Vector2(dot.x, rect.height));
            painter.Stroke();

            // The live marker: where the audio thread actually is on the pad (the swept axes,
            // read back through the telemetry resolver) — a hollow orange ring around the pad,
            // in the sliders' live-marker colour. Hidden while nothing resolves (not playing,
            // or the window has no driver picked).
            if (!m_HasLive) return;
            var live = new Vector2(m_LivePos.x * rect.width, (1f - m_LivePos.y) * rect.height);
            painter.strokeColor = new Color(1f, 0.6f, 0.2f);
            painter.lineWidth = 1.5f;
            painter.BeginPath();
            const int Segments = 16;
            for (var i = 0; i <= Segments; i++)
            {
                var a = i * 2f * Mathf.PI / Segments;
                var p = live + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * 5f;
                if (i == 0) painter.MoveTo(p);
                else painter.LineTo(p);
            }
            painter.Stroke();
        }
    }
}
