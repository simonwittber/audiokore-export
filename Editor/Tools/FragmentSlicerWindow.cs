using System;
using System.IO;
using Dffrnt.AudioKore.Editor.Widgets;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Tools
{
    // Finds interesting moments in a long recording and cuts the strongest of them out into one new short clip.
    // Interest is a weighted mix of per-window features (energy, spectral flux, centroid, periodicity, pitch change),
    // shown as a salience curve over the waveform; the picked fragments are drawn as highlighted bands.
    public class FragmentSlicerWindow : EditorWindow
    {
        const int k_CrossfadeSamples = 128;

        [SerializeField] AudioClip m_Source;
        [SerializeField] float m_FragmentSeconds = 0.5f;
        [SerializeField] int m_PickCount = 8;
        [SerializeField] float m_MinSeparationSeconds = 1f;
        [SerializeField] float m_WEnergy = 1f;
        [SerializeField] float m_WFlux = 1f;
        [SerializeField] float m_WCentroid = 0.5f;
        [SerializeField] float m_WPeriodicity = 0.5f;
        [SerializeField] float m_WPitchChange = 0.5f;

        FragmentSlicer.Analysis m_Analysis;
        FragmentSlicer.Pick[] m_Picks;

        SalienceStrip m_Strip;
        Label m_Summary;
        Button m_SaveButton;

        [MenuItem("Dffrnt/AudioKore/Fragment Slicer")]
        static void Open() => GetWindow<FragmentSlicerWindow>("Fragment Slicer").Show();

        void CreateGUI()
        {
            var root = rootVisualElement;
            root.style.paddingLeft = root.style.paddingRight = root.style.paddingTop = root.style.paddingBottom = 8f;

            var source = new ObjectField("Source") { objectType = typeof(AudioClip), allowSceneObjects = false };
            source.RegisterValueChangedCallback(e =>
            {
                m_Source = e.newValue as AudioClip;
                Invalidate();
            });
            root.Add(source);

            var row1 = new VisualElement { style = { flexDirection = FlexDirection.Row, marginTop = 6f } };
            row1.Add(MakeFloat("Fragment Length (s)", m_FragmentSeconds, 0.05f, 30f, v => m_FragmentSeconds = v));
            row1.Add(MakeInt("Fragments", m_PickCount, 1, 64, v => m_PickCount = v));
            row1.Add(MakeFloat("Min Separation (s)", m_MinSeparationSeconds, 0f, 60f, v => m_MinSeparationSeconds = v));
            root.Add(row1);

            var row2 = new VisualElement { style = { flexDirection = FlexDirection.Row, marginTop = 4f } };
            row2.Add(MakeFloat("Energy", m_WEnergy, 0f, 10f, v => m_WEnergy = v));
            row2.Add(MakeFloat("Flux", m_WFlux, 0f, 10f, v => m_WFlux = v));
            row2.Add(MakeFloat("Timbre", m_WCentroid, 0f, 10f, v => m_WCentroid = v));
            row2.Add(MakeFloat("Tonal", m_WPeriodicity, 0f, 10f, v => m_WPeriodicity = v));
            row2.Add(MakeFloat("Pitch Move", m_WPitchChange, 0f, 10f, v => m_WPitchChange = v));
            root.Add(row2);

            m_Strip = new SalienceStrip { style = { marginTop = 8f } };
            root.Add(m_Strip);

            m_Summary = new Label { style = { marginTop = 8f, whiteSpace = WhiteSpace.Normal } };
            root.Add(m_Summary);

            var buttons = new VisualElement { style = { flexDirection = FlexDirection.Row, marginTop = 8f } };
            var analyse = new Button(Analyse) { text = "Analyze", style = { flexGrow = 1f, marginRight = 8f, height = 26f } };
            buttons.Add(analyse);
            m_SaveButton = new Button(Save) { text = "Save As WAV...", style = { flexGrow = 1f, height = 26f } };
            m_SaveButton.SetEnabled(false);
            buttons.Add(m_SaveButton);
            root.Add(buttons);

            Invalidate();
        }

        FloatField MakeFloat(string label, float value, float min, float max, Action<float> onValue)
        {
            var field = new FloatField(label) { value = value, isDelayed = true, style = { flexGrow = 1f } };
            field.RegisterValueChangedCallback(e =>
            {
                onValue(Mathf.Clamp(e.newValue, min, max));
                Invalidate();
            });
            return field;
        }

        IntegerField MakeInt(string label, int value, int min, int max, Action<int> onValue)
        {
            var field = new IntegerField(label) { value = value, isDelayed = true, style = { flexGrow = 1f } };
            field.RegisterValueChangedCallback(e =>
            {
                onValue(Mathf.Clamp(e.newValue, min, max));
                Invalidate();
            });
            return field;
        }

        // The analysis is stale: a new source or any setting change invalidates it.
        void Invalidate()
        {
            m_Analysis = default;
            m_Picks = null;
            m_Strip?.ClearData();
            if (m_SaveButton != null) m_SaveButton.SetEnabled(false);
            if (m_Summary != null)
                m_Summary.text = m_Source == null
                    ? "Pick a source clip."
                    : string.Format("Source: {0} ({1:0.##} s).", m_Source.name, (double)m_Source.samples / m_Source.frequency);
        }

        FragmentSlicer.Settings BuildSettings() => new FragmentSlicer.Settings
        {
            fragmentFrames = Mathf.Max(1, Mathf.RoundToInt(m_FragmentSeconds * 44100f)),
            pickCount = m_PickCount,
            minSeparationFrames = Mathf.Max(0, Mathf.RoundToInt(m_MinSeparationSeconds * 44100f)),
            wEnergy = m_WEnergy,
            wFlux = m_WFlux,
            wCentroid = m_WCentroid,
            wPeriodicity = m_WPeriodicity,
            wPitchChange = m_WPitchChange
        };

        void Analyse()
        {
            if (m_Source == null) return;

            AudioClip srcClip;
            float[] interleaved;
            int channels, rate;
            try
            {
                var source = ClipReader.Read(m_Source);
                srcClip = m_Source;
                interleaved = source.samples;
                channels = source.channels;
                rate = source.sampleRate;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorUtility.DisplayDialog("Fragment Slicer", "Could not read '" + m_Source.name + "': " + e.Message, "OK");
                return;
            }

            var mono = Downmix(interleaved, channels);
            try
            {
                EditorUtility.DisplayProgressBar("Fragment Slicer", "Analysing " + m_Source.name, 0f);
                m_Analysis = FragmentSlicer.Analyse(mono, rate, BuildSettings(), p => EditorUtility.DisplayProgressBar("Fragment Slicer", "Analysing " + m_Source.name, p));
                m_Picks = FragmentSlicer.PickFragments(m_Analysis, BuildSettings());
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            m_Strip.SetData(interleaved, channels, m_Analysis, m_Picks);
            RefreshSummary(srcClip, mono, channels, rate);
        }

        void RefreshSummary(AudioClip clip, float[] mono, int channels, int rate)
        {
            var picked = 0;
            foreach (var p in m_Picks) picked += p.endFrame - p.startFrame;
            m_Summary.text = string.Format(
                "{0}  ({1} ch, {2} Hz)\n{3} fragments picked, {4:0.##} s of material from a {5:0.##} s source.",
                clip.name, channels, rate, m_Picks.Length, (double)picked / rate, (double)mono.Length / rate);
            m_SaveButton.SetEnabled(m_Picks != null && m_Picks.Length > 0);
        }

        void Save()
        {
            if (m_Source == null || m_Picks == null || m_Picks.Length == 0) return;

            var assetPath = EditorUtility.SaveFilePanelInProject(
                "Save Fragments", m_Source.name + "_fragments", "wav", "Choose where to save the fragment clip.");
            if (string.IsNullOrEmpty(assetPath)) return;

            var source = ClipReader.Read(m_Source);
            var rate = source.sampleRate;
            var trimmed = new System.Collections.Generic.List<ClipConcatenator.Source>();
            foreach (var p in m_Picks)
            {
                int start = p.startFrame;
                int end = p.endFrame;
                ClipConcatenator.SnapRange(source, ref start, ref end);
                trimmed.Add(ClipConcatenator.Trim(source, start, end));
            }

            try
            {
                var samples = ClipConcatenator.Build(trimmed, source.channels, rate, k_CrossfadeSamples, true);
                WavWriter.Write16(Path.GetFullPath(assetPath), samples, source.channels, rate);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorUtility.DisplayDialog("Fragment Slicer", "Failed: " + e.Message, "OK");
                return;
            }

            AssetDatabase.ImportAsset(assetPath);
            var result = AssetDatabase.LoadAssetAtPath<AudioClip>(assetPath);
            Selection.activeObject = result;
            EditorGUIUtility.PingObject(result);
        }

        static float[] Downmix(float[] interleaved, int channels)
        {
            if (channels <= 1) return interleaved;
            var frames = interleaved.Length / channels;
            var mono = new float[frames];
            for (var i = 0; i < frames; i++)
            {
                var sum = 0f;
                for (var c = 0; c < channels; c++) sum += interleaved[i * channels + c];
                mono[i] = sum / channels;
            }
            return mono;
        }

        // The waveform with the salience curve filled over it and the picked fragments as highlighted bands.
        class SalienceStrip : WaveformView
        {
            FragmentSlicer.Analysis m_Analysis;
            FragmentSlicer.Pick[] m_Picks;

            public SalienceStrip() : base(140f) { }

            public void SetData(float[] interleaved, int channels, FragmentSlicer.Analysis analysis, FragmentSlicer.Pick[] picks)
            {
                m_Analysis = analysis;
                m_Picks = picks;
                SetWaveform(interleaved, channels);
            }

            public void ClearData()
            {
                m_Analysis = default;
                m_Picks = null;
                ClearWaveform();
            }

            protected override void DrawOverlay(Painter2D painter, Rect rect, WidgetPalette palette)
            {
                if (!HasWaveform || m_Analysis.frames <= 0 || m_Analysis.salience == null) return;

                // Salience as a translucent area, scaled to the view height.
                var steps = m_Analysis.salience.Length;
                if (steps > 1)
                {
                    var colour = palette.accent;
                    colour.a = 0.25f;
                    painter.fillColor = colour;
                    painter.BeginPath();
                    painter.MoveTo(new Vector2(0f, rect.height));
                    for (var i = 0; i < steps; i++)
                    {
                        var x = (float)i / (steps - 1) * rect.width;
                        painter.LineTo(new Vector2(x, (1f - m_Analysis.salience[i]) * rect.height));
                    }
                    painter.LineTo(new Vector2(rect.width, rect.height));
                    painter.ClosePath();
                    painter.Fill();
                }

                // Picked fragments as highlighted bands.
                foreach (var p in m_Picks ?? Array.Empty<FragmentSlicer.Pick>())
                {
                    var x0 = (float)p.startFrame / m_Analysis.frames * rect.width;
                    var x1 = (float)p.endFrame / m_Analysis.frames * rect.width;
                    var band = palette.highlight;
                    band.a = 0.35f;
                    FillRect(painter, new Rect(x0, 0f, x1 - x0, rect.height), band);
                    VerticalLine(painter, x0, rect.height, palette.highlight, 1f);
                    VerticalLine(painter, x1, rect.height, palette.highlight, 1f);
                }
            }
        }
    }
}
