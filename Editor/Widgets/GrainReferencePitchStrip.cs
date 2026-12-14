using System;
using Dffrnt.Analysis;
using Dffrnt.AudioKore.Sources;
using Unity.Collections;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Shows a detected-pitch suggestion for a grain reference note, with an Apply button.
    // Reusable by any granular-family editor. Analyses the baked SourceSamples when
    // available (play mode), otherwise the source AudioClip directly (edit mode), so the
    // estimate shows without needing to press play.
    public class GrainReferencePitchStrip : VisualElement
    {
        readonly Label m_Label;
        readonly Button m_Apply;

        float m_Fingerprint;
        int m_Length = -1;
        AudioClip m_LastClip;
        PitchEstimate m_Estimate;

        // Invoked with the detected MIDI note when the user clicks Apply.
        readonly Action<int> m_OnApply;

        public GrainReferencePitchStrip(Action<int> onApply)
        {
            m_OnApply = onApply;
            style.flexDirection = FlexDirection.Row;
            style.alignItems = Align.Center;
            style.marginBottom = 6f;

            m_Label = new Label("Detecting pitch…")
            {
                style = { flexGrow = 1f, unityFontStyleAndWeight = FontStyle.Italic, fontSize = 11f }
            };
            Add(m_Label);

            m_Apply = new Button(Apply) { text = "Use as Reference", style = { width = 130f } };
            m_Apply.SetEnabled(false);
            Add(m_Apply);
        }

        // Call periodically; re-analyses only when the sample/clip actually changes.
        public void Refresh(NativeArray<float> bakedSamples, SampleProducer source)
        {
            // Prefer the baked PCM (matches what the engine plays); fall back to the clip.
            if (bakedSamples.IsCreated && bakedSamples.Length > 0)
            {
                var length = bakedSamples.Length;
                var fp = bakedSamples[0] + bakedSamples[length / 2] + bakedSamples[length - 1];
                if (length == m_Length && Mathf.Approximately(fp, m_Fingerprint)) return;
                m_Length = length; m_Fingerprint = fp; m_LastClip = null;

                var mono = new float[length];
                for (var i = 0; i < length; i++) mono[i] = bakedSamples[i];
                m_Estimate = PitchDetector.Analyse(mono, AudioSettings.GetConfiguration().sampleRate);
                Present();
                return;
            }

            // Edit mode: analyse the source clip directly if there is one.
            RefreshClip((source as ClipSampleProducer)?.clip);
        }

        // Call periodically for drivers whose source is a direct AudioClip (GranularTexture).
        public void Refresh(NativeArray<float> bakedSamples, AudioClip source)
        {
            if (bakedSamples.IsCreated && bakedSamples.Length > 0)
            {
                var length = bakedSamples.Length;
                var fp = bakedSamples[0] + bakedSamples[length / 2] + bakedSamples[length - 1];
                if (length == m_Length && Mathf.Approximately(fp, m_Fingerprint)) return;
                m_Length = length; m_Fingerprint = fp; m_LastClip = null;

                var mono = new float[length];
                for (var i = 0; i < length; i++) mono[i] = bakedSamples[i];
                m_Estimate = PitchDetector.Analyse(mono, AudioSettings.GetConfiguration().sampleRate);
                Present();
                return;
            }

            RefreshClip(source);
        }

        void RefreshClip(AudioClip clip)
        {
            if (clip == null)
            {
                m_Label.text = "No sample to analyse.";
                m_Apply.SetEnabled(false);
                m_Length = -1; m_LastClip = null;
                return;
            }
            if (clip == m_LastClip) return;
            m_LastClip = clip; m_Length = -1;

            m_Estimate = PitchDetector.AnalyseClip(clip);
            Present();
        }

        void Present()
        {
            if (m_Estimate.frequencyHz > 0f)
            {
                m_Label.text = $"Estimated: {m_Estimate.NoteName} ({m_Estimate.frequencyHz:F1} Hz — {PitchDetector.Describe(m_Estimate)})";
                m_Apply.SetEnabled(true);
            }
            else
            {
                m_Label.text = "Estimated: unpitched (good for texture).";
                m_Apply.SetEnabled(false);
            }
        }

        void Apply()
        {
            if (m_Estimate.frequencyHz <= 0f) return;
            m_OnApply?.Invoke(Mathf.Clamp(m_Estimate.MidiNote, 0, 127));
        }
    }
}
