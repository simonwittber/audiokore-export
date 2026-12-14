using System.Reflection;
using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Driver;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // The generic live-modulation marker for a settings slider. The orange live value comes from
    // the driver's generated telemetry resolver (TryLive, which pairs the params and telemetry
    // trees by path); the swing band comes from the field's own [Modulated] attribute, which
    // declares the depth's kind and units (the depth sibling is found by the value path's convention). Self-driving: polls at ~33 ms while
    // attached, and dies with the slider's subtree (its scheduled item stops with it).
    public sealed class LiveModOverlay : SliderBandOverlay
    {
        const int k_TickMs = 33;

        readonly ParamSlider m_Slider;
        readonly InstrumentDriverBase m_Driver;
        readonly string m_Path;
        readonly SerializedProperty m_Depth; // null = no band
        readonly ModKind m_Kind;

        public LiveModOverlay(ParamSlider slider, InstrumentDriverBase driver, string path, SerializedProperty depth, ModKind kind)
        {
            m_Slider = slider;
            m_Driver = driver;
            m_Path = path;
            m_Depth = depth;
            m_Kind = kind;
            schedule.Execute(Update).Every(k_TickMs);
        }

        void Update()
        {
            if (panel == null) return;

            // The live value: where the swept parameter actually is right now. Hidden while the
            // instrument isn't playing (the telemetry holds stale values then).
            if (m_Driver != null && m_Driver.IsMetering && m_Driver.TryLive(m_Path, out var live))
            {
                var pos = m_Slider.Normalize(live);
                SetLive(true, pos, pos);
            }
            else
                SetLive(false, 0f, 0f);

            // The swing band: the struct's depth field (the value path's sibling), in the units the
            // engine applies (declared on the field, so the band never disagrees with the DSP).
            if (m_Depth != null && m_Depth.propertyType == SerializedPropertyType.Float && m_Depth.floatValue > 0f)
            {
                var depth = m_Depth.floatValue;
                var baseValue = m_Slider.Property.floatValue;
                float lo, hi;
                switch (m_Kind)
                {
                    case ModKind.Octaves:
                        lo = baseValue * Mathf.Pow(2f, -depth);
                        hi = baseValue * Mathf.Pow(2f, depth);
                        break;
                    case ModKind.Absolute:
                        lo = baseValue - depth;
                        hi = baseValue + depth;
                        break;
                    case ModKind.Span: // the depth is the total span; half reaches each side
                        lo = baseValue - depth * 0.5f;
                        hi = baseValue + depth * 0.5f;
                        break;
                    default: // Linear: the depth is a fraction of the slider's range (SliderTravel's semantics)
                        var range = m_Slider.Track.highValue - m_Slider.Track.lowValue;
                        lo = baseValue - depth * range;
                        hi = baseValue + depth * range;
                        break;
                }
                SetBand(true, m_Slider.Normalize(lo), m_Slider.Normalize(hi));
            }
            else
                SetBand(false, 0f, 0f);
        }
    }
}
