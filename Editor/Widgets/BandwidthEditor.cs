using System;
using Dffrnt.AudioKore.Generation;
using UnityEditor;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    public class BandwidthEditor : VisualElement
    {
        const int k_Resolution = 512;
        const float k_VisibleFraction = 0.06f;

        readonly Slider m_Bandwidth;
        readonly Slider m_Scale;
        readonly Slider m_Stretch;
        readonly VisualElement m_Curve;
        readonly float[] m_Spectrum = new float[k_Resolution];

        PadParameters m_Parameters = PadParameters.Default;
        float[] m_Amplitudes = new float[0];
        float m_Peak;

        public event Action changed;

        public float BandwidthCents => m_Bandwidth.value;
        public float BandwidthScale => m_Scale.value;
        public float Stretch => m_Stretch.value;

        public BandwidthEditor()
        {
            m_Curve = new VisualElement { style = { height = 90f } };
            m_Curve.generateVisualContent += Draw;
            Add(m_Curve);

            m_Bandwidth = new Slider("Bandwidth", 1f, 400f)
            {
                showInputField = true,
                tooltip = "How far each harmonic is smeared, in cents. Narrow is pure and static, wide is the lush moving sound."
            };
            m_Bandwidth.RegisterValueChangedCallback(_ => OnSliderMoved());
            Add(m_Bandwidth);

            m_Scale = new Slider("Bandwidth scale", 0.5f, 3f)
            {
                showInputField = true,
                tooltip = "How much the smearing grows for higher harmonics. One keeps it proportional, above one widens the top."
            };
            m_Scale.RegisterValueChangedCallback(_ => OnSliderMoved());
            Add(m_Scale);

            m_Stretch = new Slider("Stretch", 0f, 0.6f)
            {
                showInputField = true,
                tooltip = "Pushes the partials off the harmonic series. Zero is a pitched note, a little is a piano, past about 0.2 the ear hears struck metal instead of a note."
            };
            m_Stretch.RegisterValueChangedCallback(_ => OnSliderMoved());
            Add(m_Stretch);
        }

        public void SetSource(in PadParameters parameters, float[] amplitudes)
        {
            m_Parameters = parameters;
            m_Amplitudes = amplitudes ?? new float[0];

            m_Bandwidth.SetValueWithoutNotify(parameters.bandwidthCents);
            m_Scale.SetValueWithoutNotify(parameters.bandwidthScale);
            m_Stretch.SetValueWithoutNotify(parameters.stretch);

            Recompute();
        }

        void OnSliderMoved()
        {
            m_Parameters.bandwidthCents = m_Bandwidth.value;
            m_Parameters.bandwidthScale = m_Scale.value;
            m_Parameters.stretch = m_Stretch.value;

            Recompute();
            changed?.Invoke();
        }

        void Recompute()
        {
            var amplitudes = new NativeArray<float>(math.max(1, m_Amplitudes.Length), Allocator.Temp);

            try
            {
                for (var i = 0; i < m_Amplitudes.Length; i++) amplitudes[i] = m_Amplitudes[i];
                PadGenerator.SpectrumPreview(m_Parameters, amplitudes, m_Spectrum, k_VisibleFraction);
            }
            finally
            {
                amplitudes.Dispose();
            }

            m_Peak = 0f;
            for (var i = 0; i < m_Spectrum.Length; i++) m_Peak = Mathf.Max(m_Peak, m_Spectrum[i]);

            m_Curve.MarkDirtyRepaint();
        }

        void Draw(MeshGenerationContext context)
        {
            var rect = m_Curve.contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;

            var painter = context.painter2D;
            var pro = EditorGUIUtility.isProSkin;

            var background = pro ? new Color(0.16f, 0.16f, 0.17f) : new Color(0.82f, 0.82f, 0.84f);
            var line = pro ? new Color(0.55f, 0.78f, 0.95f) : new Color(0.18f, 0.42f, 0.70f);

            painter.fillColor = background;
            painter.BeginPath();
            painter.MoveTo(new Vector2(0f, 0f));
            painter.LineTo(new Vector2(rect.width, 0f));
            painter.LineTo(new Vector2(rect.width, rect.height));
            painter.LineTo(new Vector2(0f, rect.height));
            painter.ClosePath();
            painter.Fill();

            if (m_Peak <= 0f)
            {
                context.DrawText("no harmonics", new Vector2(6f, rect.height * 0.5f - 6f), 10f,
                    pro ? new Color(1f, 1f, 1f, 0.4f) : new Color(0f, 0f, 0f, 0.4f));
                return;
            }

            painter.fillColor = new Color(line.r, line.g, line.b, 0.35f);
            painter.BeginPath();
            painter.MoveTo(new Vector2(0f, rect.height));

            for (var i = 0; i < m_Spectrum.Length; i++)
            {
                var x = rect.width * i / (m_Spectrum.Length - 1f);
                var y = rect.height * (1f - m_Spectrum[i] / m_Peak);
                painter.LineTo(new Vector2(x, y));
            }

            painter.LineTo(new Vector2(rect.width, rect.height));
            painter.ClosePath();
            painter.Fill();

            painter.strokeColor = line;
            painter.lineWidth = 1.5f;
            painter.BeginPath();

            for (var i = 0; i < m_Spectrum.Length; i++)
            {
                var x = rect.width * i / (m_Spectrum.Length - 1f);
                var y = rect.height * (1f - m_Spectrum[i] / m_Peak);
                if (i == 0) painter.MoveTo(new Vector2(x, y)); else painter.LineTo(new Vector2(x, y));
            }

            painter.Stroke();

            var top = Mathf.RoundToInt(k_VisibleFraction * m_Parameters.sampleRate);
            context.DrawText($"0 to {top} Hz", new Vector2(6f, 4f), 9f,
                pro ? new Color(1f, 1f, 1f, 0.45f) : new Color(0f, 0f, 0f, 0.45f));
        }
    }
}
