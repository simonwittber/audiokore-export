using UnityEngine;
using UnityEngine.UIElements;
using Unity.Scripting.LifecycleManagement;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // A transient message over a window: a small pill at the top that holds a moment,
    // fades out and removes itself — feedback that never stops the flow with a modal
    // dialog. A new message replaces whatever pill is still showing.
    [AutoStaticsCleanup] // the stale pill reference resets on a domain-reload-free play-mode entry
    public static partial class Flash
    {
        static VisualElement s_Current;

        const float HoldSeconds = 1.8f;
        const float FadeSeconds = 0.7f;

        public static readonly Color Text = new Color(0.92f, 0.92f, 0.92f);
        public static readonly Color WarnText = new Color(1f, 0.72f, 0.4f);
        static readonly Color Backing = new Color(0.12f, 0.12f, 0.14f, 0.94f);

        // Shows 'message' over the window 'anchor' lives in. 'warn' tints the text amber.
        public static void Show(VisualElement anchor, string message, bool warn = false)
        {
            if (anchor == null || anchor.panel == null) return;
            s_Current?.RemoveFromHierarchy();

            var pill = new VisualElement
            {
                pickingMode = PickingMode.Ignore,
                style =
                {
                    position = Position.Absolute,
                    top = 6f, left = 0f, right = 0f,
                    flexDirection = FlexDirection.Row,
                    justifyContent = Justify.Center,
                    alignItems = Align.Center
                }
            };
            var label = new Label(message)
            {
                tooltip = message,
                style =
                {
                    color = warn ? WarnText : Text,
                    backgroundColor = Backing,
                    fontSize = 11f,
                    unityTextAlign = TextAnchor.MiddleCenter,
                    paddingLeft = 10f, paddingRight = 10f, paddingTop = 4f, paddingBottom = 4f,
                    borderTopLeftRadius = 4f, borderTopRightRadius = 4f,
                    borderBottomLeftRadius = 4f, borderBottomRightRadius = 4f,
                    maxWidth = 640f,
                    whiteSpace = WhiteSpace.Normal
                }
            };
            pill.Add(label);
            anchor.panel.visualTree.Add(pill);
            s_Current = pill;

            // Hold, fade, gone. The scheduler belongs to the pill: once removed from the
            // tree its panel goes null and the item pauses (a discarded element must not
            // keep ticking — the same guard the editors' tickers use).
            var elapsed = 0.0;
            IVisualElementScheduledItem item = null;
            item = pill.schedule.Execute(() =>
            {
                if (pill.panel == null) { item.Pause(); return; }
                elapsed += 0.05;
                pill.style.opacity = elapsed < HoldSeconds ? 1f : Mathf.Clamp01(1f - (float)((elapsed - HoldSeconds) / FadeSeconds));
                if (elapsed >= HoldSeconds + FadeSeconds)
                {
                    if (s_Current == pill) s_Current = null;
                    pill.RemoveFromHierarchy();
                    item.Pause();
                }
            }).Every(50);
        }
    }
}
