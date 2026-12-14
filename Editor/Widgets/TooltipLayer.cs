using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // A hover tooltip layer. Unity's built-in UI Toolkit tooltip display does not fire in the
    // instrument window, so the layer shows them itself: after the pointer rests over an
    // element whose tooltip is set (its own, or its nearest ancestor's), a small styled label
    // appears beside the pointer and follows it; a press, a move onto a different tooltip, or
    // leaving the host hides it. Attached to a host root it covers every card inside — the
    // instrument window's and the settings asset's inspector alike.
    public class TooltipLayer : VisualElement
    {
        const float DelaySeconds = 0.5f; // the rest before a tooltip shows
        const float OffsetX = 14f;       // where the tooltip sits relative to the pointer
        const float OffsetY = 22f;
        const float MaxWidth = 440f;

        readonly VisualElement m_Host;
        readonly Label m_Label;
        string m_Pending;                // the tooltip under the pointer (null = none)
        string m_Shown;                  // the tooltip currently shown (null = hidden)
        Vector2 m_Pos;                   // the pointer's last position, host-local
        float m_LastMove;                // when the pointer last moved (real time)

        // Adds the layer to a host root and wires its pointer tracking.
        public static void Attach(VisualElement host) => host.Add(new TooltipLayer(host));

        TooltipLayer(VisualElement host)
        {
            m_Host = host;
            pickingMode = PickingMode.Ignore;
            style.position = Position.Absolute;
            style.top = 0f;
            style.left = 0f;
            style.display = DisplayStyle.None;

            m_Label = new Label { pickingMode = PickingMode.Ignore };
            m_Label.style.position = Position.Absolute;
            m_Label.style.backgroundColor = new Color(0.09f, 0.09f, 0.12f, 0.96f);
            m_Label.style.color = new Color(0.92f, 0.92f, 0.94f);
            m_Label.style.fontSize = 10f;
            m_Label.style.whiteSpace = WhiteSpace.Normal;
            m_Label.style.maxWidth = MaxWidth;
            m_Label.style.paddingLeft = 7f;
            m_Label.style.paddingRight = 7f;
            m_Label.style.paddingTop = 4f;
            m_Label.style.paddingBottom = 4f;
            m_Label.style.borderTopLeftRadius = 4f;
            m_Label.style.borderTopRightRadius = 4f;
            m_Label.style.borderBottomLeftRadius = 4f;
            m_Label.style.borderBottomRightRadius = 4f;
            Add(m_Label);

            host.RegisterCallback<PointerMoveEvent>(OnMove);
            host.RegisterCallback<PointerDownEvent>(_ => Hide(), TrickleDown.TrickleDown);
            host.RegisterCallback<PointerLeaveEvent>(_ => Hide());
            schedule.Execute(Tick).Every(50);
        }

        // The hovered element's tooltip: its own, or the nearest ancestor's up to the host.
        static string TooltipOf(VisualElement element)
        {
            while (element != null)
            {
                var tip = element.tooltip;
                if (!string.IsNullOrEmpty(tip)) return tip;
                element = element.parent;
            }
            return null;
        }

        void OnMove(PointerMoveEvent evt)
        {
            m_Pos = this.WorldToLocal(evt.position);
            m_LastMove = Time.realtimeSinceStartup;
            var text = TooltipOf(evt.target as VisualElement);
            if (m_Shown != null)
            {
                if (text == m_Shown)
                {
                    Place(); // follow the pointer while the same tooltip stays under it
                    return;
                }
                Hide();
            }
            m_Pending = text;
        }

        void Tick()
        {
            if (m_Shown != null || string.IsNullOrEmpty(m_Pending)) return;
            if (Time.realtimeSinceStartup - m_LastMove < DelaySeconds) return;
            m_Shown = m_Pending;
            m_Label.text = m_Shown;
            Place();
            style.display = DisplayStyle.Flex;
        }

        // Sits the tooltip beside the pointer, clamped inside the host's right edge.
        void Place()
        {
            var left = m_Pos.x + OffsetX;
            var width = m_Label.layout.width;
            if (width > 1f && left + width > m_Host.layout.width - 4f)
                left = m_Pos.x - width - OffsetX;
            m_Label.style.left = Mathf.Max(2f, left);
            m_Label.style.top = m_Pos.y + OffsetY;
        }

        void Hide()
        {
            if (m_Shown == null) return;
            m_Shown = null;
            style.display = DisplayStyle.None;
        }
    }
}
