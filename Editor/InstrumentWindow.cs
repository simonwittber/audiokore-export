using System.Collections.Generic;
using System.Reflection;
using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Driver;
using Dffrnt.AudioKore.Editor.Widgets;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor
{
    // The instrument window: pick a driver in the scene, then edit its settings asset directly —
    // the source clips, the auto-generated parameter cards (from the params' attributes), and
    // the presets (store / apply / delete). One window serves every instrument; there is no
    // per-instrument UI code.
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    public class InstrumentWindow : EditorWindow
    {
        static InstrumentWindow s_Instance;

        // The window's picked driver, for editor widgets built outside the window's own build
        // pass (a property drawer's card, say) that still need live data.
        public static InstrumentDriverBase PickedDriver => s_Instance != null ? s_Instance.m_Driver : null;

        InstrumentDriverBase m_Driver;
        InstrumentSettings m_Settings;
        int m_Picked;
        DropdownField m_DriverPicker;
        List<InstrumentDriverBase> m_Drivers = new List<InstrumentDriverBase>();
        InstrumentEditor m_Editor;
        VisualElement m_Body;
        VisualElement m_Header;
        Button m_Play;
        bool m_PlayingShown; // the last state the play button was drawn for (no per-frame restyle)

        [MenuItem("Dffrnt/AudioKore/Instrument")]
        public static void Open()
        {
            var w = s_Instance ?? GetWindow<InstrumentWindow>("Instrument");
            s_Instance = w;
            w.Show();
        }

        void OnEnable()
        {
            s_Instance = this;
            // The header: the play/stop button and the driver picker, fixed above the
            // (scrolling) body.
            m_Header = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginTop = 6f, marginBottom = 2f } };
            m_Play = new Button(TogglePlay) { tooltip = "Enter play mode, or start/stop the instrument", style = { flexShrink = 0f, marginLeft = 4f, marginRight = 6f } };
            m_Header.Add(m_Play);
            rootVisualElement.Add(m_Header);
            m_PlayingShown = false;
            // The inspector wraps its content in a scroll view; do the same here, under the header.
            m_Body = new VisualElement { style = { flexDirection = FlexDirection.Column, flexGrow = 1f, marginTop = 6f } };
            var scroll = new ScrollView { style = { flexGrow = 1f } };
            scroll.Add(m_Body);
            rootVisualElement.Add(scroll);
            RebuildPicker();
        }

        void OnDisable() => s_Instance = null;

        // The header's play button: outside play mode it enters play mode (the maximized window's
        // only way to start — the toolbar is out of reach, and the driver auto-plays on the
        // play-mode enable). In play mode it starts the picked driver — or stops it by leaving
        // play mode entirely: stop means stop, not a silent editor waiting behind the toolbar.
        void TogglePlay()
        {
            if (m_Driver == null) return;
            if (!Application.isPlaying)
            {
                EditorApplication.isPlaying = true;
                return;
            }
            if (m_Driver.IsMetering)
            {
                EditorApplication.isPlaying = false;
                return;
            }
            m_Driver.Play();
        }

        void SyncPlayButton()
        {
            var playing = Application.isPlaying && m_Driver != null && m_Driver.IsMetering;
            m_Play.SetEnabled(m_Driver != null);
            m_Play.tooltip = Application.isPlaying
                ? (playing ? "Stop: leaves play mode (the instrument stops with it)" : "Start the instrument")
                : "Enter play mode (the instrument starts with it)";
            if (playing == m_PlayingShown) return;
            m_PlayingShown = playing;
            m_Play.text = playing ? "■ Stop" : "▶ Play";
        }

        // (Re)builds the driver picker, pre-selecting the first driver in the scene (so the
        // window shows the instrument straight away, not the "no driver" message).
        void RebuildPicker()
        {
            m_Drivers.Clear();
            m_Drivers.Add(null); // the "None" entry
            foreach (var d in FindObjectsByType<InstrumentDriverBase>())
                m_Drivers.Add(d);
            var choices = new List<string>();
            foreach (var d in m_Drivers)
                choices.Add(d == null ? "None" : d.name);
            var initial = 0;
            for (var i = 1; i < m_Drivers.Count; i++)
                if (m_Drivers[i] != null) { initial = i; break; }
            // The picker's index is polled in Update rather than reacting to a change
            // callback, so a driver appearing or disappearing mid-session is picked up too.
            if (m_DriverPicker == null)
            {
                m_DriverPicker = new DropdownField(choices, initial, v => v, v => v);
                m_DriverPicker.style.flexGrow = 1f;
                m_Header.Add(m_DriverPicker); // beside the play button
            }
            else
            {
                m_DriverPicker.choices = choices;
                m_DriverPicker.index = initial;
            }
            m_Picked = initial;
            m_Driver = m_Drivers[initial];
            RebuildBody();
        }

        // Rebuilds the body when the scene's drivers, the driver picker, or the driver's
        // settings reference change; keeps the play button in step with the driver's state.
        void Update()
        {
            SyncPlayButton();
            var drivers = FindObjectsByType<InstrumentDriverBase>();
            // A picked driver that was destroyed (a scene change replaces it) must rebuild even
            // when the count matches — a destroyed wrapper compares == null, so without this the
            // window would sit on a dead driver while a live one exists in the scene.
            if (drivers.Length != m_Drivers.Count - 1 || (m_Picked > 0 && !m_Driver))
            {
                RebuildPicker();
                return;
            }
            var idx = m_DriverPicker != null ? m_DriverPicker.index : 0;
            if (idx != m_Picked)
            {
                m_Picked = idx;
                m_Driver = m_Drivers[idx];
                RebuildBody();
                return;
            }
            if (m_Driver == null) return;
            var settings = new SerializedObject(m_Driver).FindProperty("settings");
            if ((settings?.objectReferenceValue as InstrumentSettings) != m_Settings)
                RebuildBody();
        }

        void RebuildBody()
        {
            m_Body.Clear();
            m_Settings = null;
            SetEditor(null);

            if (m_Driver == null)
            {
                m_Body.Add(new Label("No instrument driver in the scene."));
                return;
            }

            var driverSo = new SerializedObject(m_Driver);
            var settings = driverSo.FindProperty("settings");
            if (settings == null)
            {
                m_Body.Add(new Label(m_Driver.GetType().Name + " defines no 'settings' field."));
                return;
            }

            m_Body.Add(new PropertyField(settings));
            m_Settings = settings.objectReferenceValue as InstrumentSettings;
            if (m_Settings == null)
            {
                m_Body.Add(new Label("No settings asset assigned. Create one (Assets > Create > Dffrnt/AudioKore) and assign it."));
                return;
            }

            // The editor is created before the body: its driver and the generic marker factory
            // give the settings body's sliders their live-modulation overlays.
            SetEditor(InstrumentEditorRegistry.Create(m_Driver));

            // The same shared body the settings asset inspector uses, so the two always match
            // (the inspector passes no marker factory — it has no driver to read telemetry from).
            m_Body.Add(InstrumentSettingsView.Create(new SerializedObject(m_Settings), Markers(), Live(), LiveFloat()));
        }

        // The generic marker factory: every slider whose param path resolves in the picked
        // driver's generated telemetry resolver gets a live marker; a swept struct's value slider
        // (its field carries [Modulated]) also gets its LFO's swing band. No per-instrument code —
        // the pairing lives in the params declarations and the generated resolver.
        InstrumentSettingsView.MarkerFactory Markers()
        {
            var driver = m_Driver;
            return (path, slider) =>
            {
                if (driver == null || slider.Track == null) return null;
                var mod = ModulatedOf(slider.Property);
                if (mod == null && !driver.TryLive(path, out _)) return null;
                var depth = mod != null
                    ? slider.Property.serializedObject.FindProperty(DepthPath(path))
                    : null;
                return new LiveModOverlay(slider, driver, path, depth, mod != null ? mod.kind : ModKind.Linear);
            };
        }

        // The generic live-int reader: a widget's path resolved through the picked driver's
        // generated telemetry resolver (the gate arp pattern strip's playhead reads
        // parameters.arp.gate -> LiveTelemetry.arp.gate). No per-instrument code.
        InstrumentSettingsView.LiveInt Live()
        {
            var driver = m_Driver;
            return (string path, out int value) =>
            {
                var v = 0f;
                var has = driver != null && driver.TryLive(path, out v);
                value = has ? (int)v : -1;
                return has;
            };
        }

        // The live-float reader: the same resolver, full precision (the engine cards' CPU
        // shares read "telemetry.cpuA" and friends through it).
        InstrumentSettingsView.LiveFloat LiveFloat()
        {
            var driver = m_Driver;
            return (string path, out float value) =>
            {
                value = 0f;
                return driver != null && driver.TryLive(path, out value);
            };
        }

        // The [Modulated] on the field a slider belongs to: a swept struct's value slider resolves
        // it one level up (the struct field carries the attribute, the slider is bound to .value).
        static ModulatedAttribute ModulatedOf(SerializedProperty property)
        {
            var path = property.propertyPath;
            const string k_Value = ".value";
            if (path.EndsWith(k_Value))
                property = property.serializedObject.FindProperty(path.Substring(0, path.Length - k_Value.Length));
            var field = property != null ? ParamsCard.FieldOf(property) : null;
            return field != null ? field.GetCustomAttribute<ModulatedAttribute>() : null;
        }

        // The depth sibling of a swept struct's value field.
        static string DepthPath(string path)
        {
            const string k_Value = ".value";
            return path.Substring(0, path.Length - k_Value.Length) + ".depth";
        }

        void SetEditor(InstrumentEditor editor)
        {
            if (m_Editor == editor) return;
            if (m_Editor != null) m_Editor.RemoveFromHierarchy();
            m_Editor = editor;
            if (m_Editor != null)
            {
                m_Editor.Driver = m_Driver;
                rootVisualElement.Insert(1, m_Editor); // below the picker, above the scroll
            }
        }
    }
}
