using System.Collections.Generic;
using Dffrnt.AudioKore.Driver;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor
{
    // Base inspector for every instrument driver. Renders the serialized fields, a CPU
    // load readout, and provides hooks so per-instrument editors (in their own
    // assemblies) can add telemetry widgets without the base referencing them.
    //
    // Concrete instruments live in separate assemblies, so this base MUST NOT reference
    // any specific driver type. An instrument can ship its own
    // [CustomEditor(typeof(XDriver))] subclass that overrides the hooks (BuildTelemetry,
    // BuildFields, IsFieldHidden, ShowCpu, BuildExtras, UpdateExtras) to add its telemetry view.
    [CustomEditor(typeof(InstrumentDriverBase), true)]
    [CanEditMultipleObjects]
    public class InstrumentDriverEditor : UnityEditor.Editor
    {
        Label m_Cpu;

        public override VisualElement CreateInspectorGUI()
        {
            var root = new VisualElement();

            // Subclass telemetry widgets render above the fields.
            BuildTelemetry(root);

            BuildFields(root);

            if (ShowCpu)
            {
                m_Cpu = new Label { text = "CPU Load  —" };
                m_Cpu.style.marginTop = 6f;
                m_Cpu.style.unityFontStyleAndWeight = FontStyle.Italic;
                root.Add(m_Cpu);
            }

            // Subclass extra readouts (e.g. arena usage) render below CPU.
            BuildExtras(root);

            root.schedule.Execute(UpdateCpuInternal).Every(200);

            return root;
        }

        // Override to add a telemetry widget and schedule its update, e.g.:
        //   m_View = new XTelemetryView(); root.Add(m_View);
        //   root.schedule.Execute(() => { ... }).Every(33);
        protected virtual void BuildTelemetry(VisualElement root) { }

        // Override to render the driver's serialized fields. The default shows every
        // field; an instrument can hide specific ones (IsFieldHidden), e.g. the
        // texture params when a preset library owns them.
        protected virtual void BuildFields(VisualElement root)
        {
            foreach (var child in Children(serializedObject))
            {
                if (IsFieldHidden(child)) continue;
                root.Add(new PropertyField(child));
            }
        }

        protected virtual bool IsFieldHidden(SerializedProperty property) => false;

        // Override to false when the instrument shows its CPU load elsewhere (e.g. a dedicated window).
        protected virtual bool ShowCpu => true;

        // Override to add extra per-instrument readouts below the CPU label.
        protected virtual void BuildExtras(VisualElement root) { }

        // Override to update extra readouts each CPU tick (~200ms).
        protected virtual void UpdateExtras() { }

        protected InstrumentDriverBase Driver => target as InstrumentDriverBase;

        static IEnumerable<SerializedProperty> Children(SerializedObject serializedObject)
        {
            var iterator = serializedObject.GetIterator();
            if (!iterator.NextVisible(true)) yield break;

            do
            {
                yield return iterator.Copy();
            }
            while (iterator.NextVisible(false));
        }

        void UpdateCpuInternal()
        {
            if (m_Cpu == null) return;

            var driver = Driver;
            if (driver == null || !driver.IsMetering)
            {
                m_Cpu.text = "CPU Load  — (not playing)";
                UpdateExtras();
                return;
            }

            m_Cpu.text = $"CPU Load  {driver.CpuLoadAverage:0.0}%  (peak {driver.CpuLoadPeak:0.0}%)";
            UpdateExtras();
        }
    }
}
