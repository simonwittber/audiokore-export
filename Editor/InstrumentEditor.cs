using System;
using System.Collections.Generic;
using Dffrnt.AudioKore.Driver;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor
{
    // The base of an instrument's live view: a small hand-written class per instrument that
    // declares its widgets (waveform lanes, meters, readouts), builds their layout once, and
    // links the driver's live telemetry to them — and, where a widget is interactive, back
    // into the settings' parameters. The generic InstrumentWindow shows the editor for its
    // picked driver as a fixed header above the scrolling settings body, looked up through
    // the InstrumentEditorRegistry (populated by each instrument's one-line registration).
    //
    // The base is deliberately non-generic: it cannot name the driver's telemetry or params
    // types, so the concrete editor casts Driver and reads them directly.
    public abstract class InstrumentEditor : VisualElement
    {
        static readonly int k_TickMs = 33;

        IVisualElementScheduledItem m_Ticker;

        // The driver this editor is pointed at; the window sets it before adding the editor to the tree.
        public InstrumentDriverBase Driver { get; set; }

        protected InstrumentEditor()
        {
            // The ticker only runs while this element is attached to a window, and pauses
            // itself when it is detached, so it needs no attach/detach hooks. The derived
            // constructor calls Layout() once its own fields are initialised.
            // (The panel guard: in this editor version a scheduled item on a detached element
            // can keep firing, so a discarded editor must not keep ticking.)
            m_Ticker = schedule.Execute(() => { if (panel != null) Tick(); }).Every(k_TickMs);
        }

        // Builds the layout; the derived constructor calls it, after its fields are ready.
        protected abstract void Layout();

        // Links the driver's live state to the widgets; runs every ~33 ms while attached.
        protected abstract void Tick();
    }

    // The driver -> editor map, populated at editor load by each instrument's one-line
    // registration ([InitializeOnLoadMethod], e.g. SpaceEditorRegistration); the generic
    // window looks a driver's editor up here. An instrument with no registered editor
    // simply has no live-view header.
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    public static class InstrumentEditorRegistry
    {
        static readonly Dictionary<Type, Func<InstrumentEditor>> s_Factories = new Dictionary<Type, Func<InstrumentEditor>>();

        public static void Register<TDriver, TEditor>()
            where TDriver : InstrumentDriverBase
            where TEditor : InstrumentEditor, new()
        {
            s_Factories[typeof(TDriver)] = () => new TEditor();
        }

        // The editor for this driver, or null when none is registered.
        public static InstrumentEditor Create(InstrumentDriverBase driver)
            => driver != null && s_Factories.TryGetValue(driver.GetType(), out var factory) ? factory() : null;
    }
}
