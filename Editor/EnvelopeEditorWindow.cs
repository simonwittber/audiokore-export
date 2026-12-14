using System;
using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Editor.Widgets;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor
{
    // Host for the interactive Envelope curve editor. Can run standalone (menu) or
    // bound to an external Envelope field via Open(initial, onChanged).
    public class EnvelopeEditorWindow : EditorWindow
    {
        Envelope m_Envelope;
        Label m_Readout;
        Action<Envelope> m_OnChanged;

        // The property this window is bound to (when opened from an Envelope drawer).
        // Used to detect when the binding is lost (object destroyed / property gone)
        // so the window closes instead of silently editing nothing.
        SerializedProperty m_BoundProperty;

        [MenuItem("Dffrnt/AudioKore/Envelope Editor")]
        static void Open() => GetWindow<EnvelopeEditorWindow>("Envelope Editor").Show();

        // Open the editor bound to an external envelope: seeded with 'initial', and
        // 'onChanged' is invoked on every edit so the owner can persist it. If
        // 'binding' is supplied, the window closes automatically when that property
        // becomes invalid.
        public static void Open(in Envelope initial, Action<Envelope> onChanged, SerializedProperty binding = null)
        {
            var window = GetWindow<EnvelopeEditorWindow>("Envelope Editor");
            window.m_Envelope = initial;
            window.m_OnChanged = onChanged;
            window.m_BoundProperty = binding;
            window.RebuildGUI();
            window.Show();
        }

        void CreateGUI() => RebuildGUI();

        void OnEnable()
        {
            // Poll the binding; close if it can no longer be resolved.
            rootVisualElement.schedule.Execute(CheckBinding).Every(250);
        }

        void CheckBinding()
        {
            if (m_BoundProperty == null) return; // standalone / callback-only: nothing to lose

            if (!BindingValid())
            {
                m_BoundProperty = null;
                Close();
            }
        }

        bool BindingValid()
        {
            // A destroyed target makes the whole SerializedObject/SerializedProperty
            // invalid, and accessing serializedObject.targetObject then THROWS rather
            // than returning null. So guard the entire access in a try/catch.
            try
            {
                var so = m_BoundProperty.serializedObject;
                if (so == null) return false;
                if (so.targetObject == null) return false; // Unity null-check: destroyed object
                return m_BoundProperty.FindPropertyRelative(nameof(Envelope.count)) != null;
            }
            catch
            {
                return false;
            }
        }

        void RebuildGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight =
                root.style.paddingTop = root.style.paddingBottom = 8f;

            var curve = new EnvelopeCurve { style = { flexGrow = 1f } };
            curve.changed += envelope =>
            {
                // A curve edit only touches the stored points; keep our range fields.
                envelope.xLength = m_Envelope.xLength;
                envelope.yMin = m_Envelope.yMin;
                envelope.yMax = m_Envelope.yMax;
                m_Envelope = envelope;
                m_OnChanged?.Invoke(m_Envelope);
                RefreshReadout();
            };
            root.Add(curve);

            root.Add(BuildRangeControls(curve));

            var hint = new Label("double-click to add point — Delete to remove")
            {
                style =
                {
                    marginTop = 6f,
                    whiteSpace = WhiteSpace.Normal,
                    unityFontStyleAndWeight = FontStyle.Italic,
                    fontSize = 10f
                }
            };
            root.Add(hint);

            m_Readout = new Label { style = { marginTop = 2f, whiteSpace = WhiteSpace.Normal } };
            root.Add(m_Readout);

            curve.SetValueWithoutNotify(m_Envelope);
            RefreshReadout();
        }

        // X length + Y min/max fields. These map the normalized stored curve onto real
        // output; they never touch the point storage. Editing one re-notifies the host
        // and refreshes the curve so its axis labels track the new output range.
        VisualElement BuildRangeControls(EnvelopeCurve curve)
        {
            var row = new VisualElement
            {
                style = { flexDirection = FlexDirection.Row, marginTop = 6f, alignItems = Align.Center }
            };

            var xLength = new FloatField("X Length") { value = m_Envelope.XLength };
            xLength.style.flexGrow = 1f;
            xLength.style.marginRight = 8f;
            xLength.RegisterValueChangedCallback(evt =>
            {
                m_Envelope.xLength = Mathf.Max(1e-4f, evt.newValue);
                if (!Mathf.Approximately(m_Envelope.xLength, evt.newValue))
                    xLength.SetValueWithoutNotify(m_Envelope.xLength);
                PushRangeChange(curve);
            });
            row.Add(xLength);

            var yMin = new FloatField("Y Min") { value = m_Envelope.yMin };
            yMin.style.flexGrow = 1f;
            yMin.style.marginRight = 8f;
            yMin.RegisterValueChangedCallback(evt =>
            {
                m_Envelope.yMin = evt.newValue;
                PushRangeChange(curve);
            });
            row.Add(yMin);

            var yMax = new FloatField("Y Max") { value = m_Envelope.yMax };
            yMax.style.flexGrow = 1f;
            yMax.RegisterValueChangedCallback(evt =>
            {
                m_Envelope.yMax = evt.newValue;
                PushRangeChange(curve);
            });
            row.Add(yMax);

            return row;
        }

        void PushRangeChange(EnvelopeCurve curve)
        {
            curve.SetValueWithoutNotify(m_Envelope); // refresh axis labels
            m_OnChanged?.Invoke(m_Envelope);
            RefreshReadout();
        }

        void RefreshReadout()
        {
            m_Readout.text = "Envelope (" + m_Envelope.count + "/" + Envelope.MaxPoints + " pts)";
        }
    }
}
