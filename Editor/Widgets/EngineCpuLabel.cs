using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // A card-header readout: the engine's share of the audio block budget, measured on the
    // audio thread inside Burst (each engine's render timed around its own call) and smoothed
    // there over ~a dozen blocks. Registered onto the engine cards' title rows by the
    // instrument's editor registration; polls the picked driver's resolver every ~250 ms.
    // No live reader (the settings-asset inspector) — no readout.
    public class EngineCpuLabel : Label
    {
        const float k_HotPercent = 80f;

        readonly string m_Path;
        readonly string m_CountPath; // the playing-grain readout's path, or null for percent only
        readonly InstrumentSettingsView.LiveFloat m_Live;

        // 'key' is the telemetry field's suffix (A, B, C, D, S) — the readout resolves
        // "telemetry.cpu<key>" through the driver's generated resolver. 'countPath', when given,
        // appends the playing grain count (e.g. "telemetry.engineA.grainCount").
        public EngineCpuLabel(string key, InstrumentSettingsView.LiveFloat live, string countPath = null)
        {
            m_Path = "telemetry.cpu" + key;
            m_CountPath = countPath;
            m_Live = live;
            style.fontSize = 9f;
            style.flexShrink = 0f;
            style.minWidth = countPath != null ? 64f : 36f;
            style.marginRight = 4f;
            style.unityTextAlign = TextAnchor.MiddleRight;
            style.unityFontStyleAndWeight = FontStyle.Italic;
            tooltip = countPath != null
                ? "This engine's share of the audio block budget (its render cost, measured on the audio thread) and how many grains are sounding."
                : "This engine's share of the audio block budget — its own render cost, measured on the audio thread.";
            schedule.Execute(Poll).Every(250);
        }

        void Poll()
        {
            if (panel == null) return;
            if (!Read(m_Path, out var percent))
            {
                text = "";
                return;
            }
            // The hot colour only: otherwise the label keeps the theme's default text colour
            // (a palette tint would be near-invisible at text size).
            style.color = percent >= k_HotPercent ? new Color(0.9f, 0.3f, 0.25f) : StyleKeyword.Null;
            text = m_CountPath != null && Read(m_CountPath, out var count)
                ? $"{percent:0.#}% · {count:0} grains"
                : $"{percent:0.#}%";
        }

        // The widget's own reader first (the window passes it down); a drawer-built card has
        // none, so that path falls back to the instrument window's picked driver.
        bool Read(string path, out float percent)
        {
            percent = 0f;
            if (m_Live != null && m_Live(path, out percent)) return true;
            var driver = InstrumentWindow.PickedDriver;
            return driver != null && driver.TryLive(path, out percent);
        }
    }
}
