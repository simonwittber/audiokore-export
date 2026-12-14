using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Dffrnt.AudioKore.Editor.Widgets;
using Dffrnt.AudioKore.Generation;
using Dffrnt.AudioKore.Notes;
using Dffrnt.AudioKore.Sources;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Unity.Collections;

namespace Dffrnt.AudioKore.Editor.Tools
{
    // Generates one mono PadSYNTH wavetable per entry and saves them all into a single 16-bit WAV, separated by short silences.
    // Each entry is an independent PadParameters, edited through the shared PadParametersEditor widget.
    public class PadSynthWindow : EditorWindow
    {
        [SerializeField] List<PadParameters> m_Pads = new() { PadParameters.Default };
        [SerializeField] int m_Selected;

        const string k_PreviewAssetPath = "Assets/Temp/PadSynthPreview.wav";
        const float k_GapSeconds = 0.5f; // silence between pads in the generated file

        VisualElement m_EditorArea;
        PopupField<string> m_Selector;
        Label m_Summary;
        Button m_PreviewButton;
        SerializedObject m_SO;

        bool m_PreviewActive;
        AudioClip m_PreviewClip;
        int m_PreviewFrames = -1;
        int m_PreviewHash;

        // Background-bake state. Produce runs on m_BakeThread; the file write and asset
        // import happen on the main thread in FinishBake.
        Thread m_BakeThread;
        PadParameters m_PendingPad;
        volatile bool m_HasPending;
        float[] m_BakeSamples;
        int m_BakeRate;
        Exception m_BakeError;

        [MenuItem("Dffrnt/AudioKore/Pad Synth Generator")]
        static void Open() => GetWindow<PadSynthWindow>("Pad Synth Generator").Show();

        void OnDisable()
        {
            StopPreview();
            CleanPreviewAsset();
        }

        void CreateGUI()
        {
            var root = rootVisualElement;
            root.style.paddingLeft = root.style.paddingRight = root.style.paddingTop = root.style.paddingBottom = 8f;

            m_SO = new SerializedObject(this);

            var top = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            top.Add(new Button(GenerateAll) { text = "Generate All As One WAV...", style = { flexGrow = 1f, height = 26f } });
            top.Add(new Button(AddPad) { text = "Add", style = { marginLeft = 6f, height = 26f, minWidth = 50f } });
            top.Add(new Button(RemoveSelected) { text = "Remove", style = { marginLeft = 6f, height = 26f, minWidth = 60f } });
            root.Add(top);

            m_Selector = new PopupField<string>("Pad") { style = { marginTop = 6f } };
            m_Selector.RegisterValueChangedCallback(e =>
            {
                var index = IndexForChoice(e.newValue);
                if (index >= 0)
                {
                    m_Selected = index;
                    Rebuild();
                }
            });
            root.Add(m_Selector);

            m_EditorArea = new VisualElement { style = { marginTop = 6f } };
            root.Add(m_EditorArea);

            m_Summary = new Label { style = { whiteSpace = WhiteSpace.Normal, marginTop = 6f } };
            root.Add(m_Summary);

            Rebuild();
        }

        // Re-creates the selector and the single editor for the selected pad. Array-element
        // serialised properties are only valid for a fixed index, so the editor is rebuilt
        // whenever the list size or the selection changes.
        void Rebuild()
        {
            StopPreview();

            m_SO.Update();

            if (m_Pads.Count == 0) m_Pads.Add(PadParameters.Default);
            if (m_Selected < 0 || m_Selected >= m_Pads.Count) m_Selected = 0;

            var names = new List<string>(m_Pads.Count);
            for (var i = 0; i < m_Pads.Count; i++) names.Add(ChoiceFor(i));
            m_Selector.choices = names;
            m_Selector.SetValueWithoutNotify(ChoiceFor(m_Selected));

            m_EditorArea.Clear();
            m_EditorArea.Add(BuildEditorArea(m_SO.FindProperty("m_Pads").GetArrayElementAtIndex(m_Selected)));
            // The widget's PropertyFields (chord, table size, harmonic count, seed) draw nothing until they are bound.
            m_EditorArea.Bind(m_SO);

            RefreshSummary();
        }

        VisualElement BuildEditorArea(SerializedProperty element)
        {
            var box = new VisualElement();
            box.style.paddingLeft = box.style.paddingRight = box.style.paddingTop = box.style.paddingBottom = 8f;
            ApplyBorder(box);

            var header = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginBottom = 4f } };
            header.Add(new Label(string.Format("Pad {0}", m_Selected + 1)) { style = { unityFontStyleAndWeight = FontStyle.Bold } });
            header.Add(new VisualElement { style = { flexGrow = 1f } });
            m_PreviewButton = new Button(TogglePreview) { text = "Preview", style = { width = 80f } };
            m_PreviewButton.SetEnabled(PreviewPlayer.Available);
            header.Add(m_PreviewButton);
            box.Add(header);

            // PadParametersDrawer is not invoked through PropertyField for a list element,
            // so the editor widget is built directly (the drawer's own CreatePropertyGUI does this too).
            box.Add(new PadParametersEditor(element, RefreshSummary));
            return box;
        }

        static void ApplyBorder(VisualElement box)
        {
            var color = new Color(0f, 0f, 0f, 0.15f);
            box.style.borderTopWidth = box.style.borderBottomWidth = box.style.borderLeftWidth = box.style.borderRightWidth = 1f;
            box.style.borderTopColor = box.style.borderBottomColor = box.style.borderLeftColor = box.style.borderRightColor = color;
        }

        void AddPad()
        {
            m_SO.ApplyModifiedProperties();
            m_Pads.Add(PadParameters.Default);
            m_Selected = m_Pads.Count - 1;
            Rebuild();
        }

        void RemoveSelected()
        {
            if (m_Pads.Count <= 1) return;
            m_SO.ApplyModifiedProperties();
            m_Pads.RemoveAt(m_Selected);
            m_Selected = 0;
            Rebuild();
        }

        void OnFocusUpdate() => RefreshSummary();

        // Called on every param edit. Re-bakes and continues playback if the selected pad's
        // params changed while previewing.
        void RefreshSummary()
        {
            if (m_Summary == null) return;

            m_SO.ApplyModifiedProperties();

            if (m_Pads.Count == 0)
            {
                m_Summary.text = "Add a pad to generate.";
                return;
            }

            var sb = new StringBuilder();
            sb.Append("Selected: ").Append(NameFor(m_Selected, m_Pads[m_Selected]));
            if (m_Pads.Count > 1) sb.Append("  (").Append(m_Pads.Count).Append(" pads)");
            m_Summary.text = sb.ToString();

            if (!m_PreviewActive) return;

            var pad = m_Pads[m_Selected];
            var hash = pad.GetHashCode();
            if (hash == m_PreviewHash) return;

            RequestBake(pad);
        }

        // Starts looping preview of the selected pad. In-memory clips are silent in the editor
        // preview player, so the pad is baked to a project asset first.
        void TogglePreview()
        {
            if (m_PreviewActive)
            {
                StopPreview();
                return;
            }

            m_SO.ApplyModifiedProperties();
            m_SO.Update();
            if (m_Pads.Count == 0) return;

            m_PreviewActive = true;
            m_PreviewButton.text = "Stop";
            EditorApplication.update += UpdatePreview;
            RequestBake(m_Pads[m_Selected]);
        }

        void StopPreview()
        {
            if (!m_PreviewActive && m_BakeThread == null) return;

            m_PreviewActive = false;
            m_HasPending = false;

            var thread = m_BakeThread;
            m_BakeThread = null;
            // Stop is a deliberate user action, so it's fine to wait for an in-flight bake to finish.
            if (thread != null) thread.Join(2000);

            EditorApplication.update -= UpdatePreview;
            PreviewPlayer.Stop();

            m_PreviewClip = null;
            m_PreviewFrames = -1;
            m_PreviewHash = 0;
            m_BakeSamples = null;
            if (m_PreviewButton != null) m_PreviewButton.text = "Preview";
        }

        // Runs the DSP (Produce) on a background thread. If a bake is already in flight the new
        // request is remembered and re-issued when the current one finishes, so rapid edits
        // coalesce into a single re-bake of the latest params.
        void RequestBake(PadParameters pad)
        {
            if (m_BakeThread != null && m_BakeThread.IsAlive)
            {
                m_PendingPad = pad;
                m_HasPending = true;
                return;
            }

            // Track the latest requested params so RefreshSummary does not re-queue them
            // while the bake is in flight.
            m_PreviewHash = pad.GetHashCode();
            m_BakeSamples = null;
            m_BakeError = null;
            m_BakeThread = new Thread(() => BakeWorker(pad)) { IsBackground = true };
            m_BakeThread.Start();
        }

        // Worker thread: only the Produce call and sample copy happen here. The file write and
        // asset import stay on the main thread (FinishBake).
        void BakeWorker(PadParameters pad)
        {
            try
            {
                var rate = SanitisedRate(pad);
                var producer = new PadSampleProducer { pad = pad };
                var length = producer.Length(rate);

                var destination = new NativeArray<float>(length, Allocator.TempJob);
                try
                {
                    producer.Produce(destination, rate);
                    var samples = new float[length];
                    destination.CopyTo(samples);
                    m_BakeSamples = samples;
                    m_BakeRate = rate;
                }
                finally
                {
                    destination.Dispose();
                }
            }
            catch (Exception e)
            {
                m_BakeError = e;
            }
        }

        // Called from UpdatePreview on the main thread once the worker has exited. The new
        // waveform is only swapped in when no further bake is pending; an intermediate result
        // is dropped so the current clip keeps looping uninterrupted.
        void FinishBake()
        {
            m_BakeThread = null;

            if (m_BakeError != null)
            {
                Debug.LogException(m_BakeError);
                EditorUtility.DisplayDialog("Pad Synth Generator", "Preview failed: " + m_BakeError.Message, "OK");
                m_BakeError = null;
            }
            else if (m_BakeSamples != null)
            {
                if (!m_HasPending)
                {
                    try
                    {
                        var path = Path.GetFullPath(k_PreviewAssetPath);
                        var dir = Path.GetDirectoryName(path);
                        if (dir != null && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                        WavWriter.Write16(path, m_BakeSamples, 1, m_BakeRate);
                        AssetDatabase.ImportAsset(k_PreviewAssetPath, ImportAssetOptions.ForceUpdate);
                        var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(k_PreviewAssetPath);
                        if (clip != null)
                        {
                            m_PreviewClip = clip;
                            m_PreviewFrames = clip.samples;
                            PreviewPlayer.Play(clip);
                        }
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }
                }
                m_BakeSamples = null;
            }

            if (m_HasPending)
            {
                m_HasPending = false;
                RequestBake(m_PendingPad);
            }
        }

        void UpdatePreview()
        {
            if (m_BakeThread != null && !m_BakeThread.IsAlive)
                FinishBake();

            // The wavetable is a seamless loop: the preview player stops at the clip's end,
            // so restart it whenever it is not playing.
            if (m_PreviewActive && m_PreviewClip != null && !PreviewPlayer.IsPlaying)
                PreviewPlayer.Play(m_PreviewClip);
        }

        static void CleanPreviewAsset()
        {
            if (File.Exists(Path.GetFullPath(k_PreviewAssetPath)))
                AssetDatabase.DeleteAsset(k_PreviewAssetPath);
        }

        void GenerateAll()
        {
            m_SO.ApplyModifiedProperties();
            m_SO.Update();
            if (m_Pads.Count == 0) return;

            // All pads go into one file, so they must share a sample rate.
            var rate = SanitisedRate(m_Pads[0]);
            for (var i = 1; i < m_Pads.Count; i++)
            {
                if (SanitisedRate(m_Pads[i]) == rate) continue;
                EditorUtility.DisplayDialog("Pad Synth Generator",
                    "All pads must use the same sample rate to share one file.\n" + NameFor(i, m_Pads[i]) + " uses " + SanitisedRate(m_Pads[i]) + " Hz, " + NameFor(0, m_Pads[0]) + " uses " + rate + " Hz.", "OK");
                return;
            }

            var path = EditorUtility.SaveFilePanel("Save pads as one WAV", Application.dataPath, "PadSynth_All", "wav");
            if (string.IsNullOrEmpty(path)) return;

            var gap = Mathf.RoundToInt(k_GapSeconds * rate);
            var pads = new List<float[]>(m_Pads.Count);
            var total = 0;
            try
            {
                for (var i = 0; i < m_Pads.Count; i++)
                {
                    EditorUtility.DisplayProgressBar("Pad Synth Generator", "Generating " + NameFor(i, m_Pads[i]), (float)i / m_Pads.Count);
                    var samples = Bake(m_Pads[i], rate);
                    pads.Add(samples);
                    total += samples.Length + (i > 0 ? gap : 0);
                }

                var combined = new float[total];
                var offset = 0;
                for (var i = 0; i < pads.Count; i++)
                {
                    if (i > 0) offset += gap; // the array starts zeroed, so skipping ahead leaves the silence
                    Array.Copy(pads[i], 0, combined, offset, pads[i].Length);
                    offset += pads[i].Length;
                }

                WavWriter.Write16(path, combined, 1, rate);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorUtility.DisplayDialog("Pad Synth Generator", "Generation failed: " + e.Message, "OK");
                return;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            var full = Path.GetFullPath(path).Replace('\\', '/');
            var dataPath = Path.GetFullPath(Application.dataPath).Replace('\\', '/');
            if (full.StartsWith(dataPath, StringComparison.OrdinalIgnoreCase))
            {
                var assetPath = "Assets" + full.Substring(dataPath.Length);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(assetPath);
                if (clip != null)
                {
                    Selection.activeObject = clip;
                    EditorGUIUtility.PingObject(clip);
                }
            }
            else
            {
                EditorUtility.DisplayDialog("Pad Synth Generator", "Wrote " + m_Pads.Count + " pad(s) to:\n" + path, "OK");
            }
        }

        // Bakes one pad's wavetable at the given sample rate.
        static float[] Bake(PadParameters pad, int rate)
        {
            var producer = new PadSampleProducer { pad = pad };
            var length = producer.Length(rate);

            var destination = new NativeArray<float>(length, Allocator.TempJob);
            try
            {
                producer.Produce(destination, rate);
                var samples = new float[length];
                destination.CopyTo(samples);
                return samples;
            }
            finally
            {
                destination.Dispose();
            }
        }

        static int SanitisedRate(PadParameters pad)
        {
            return pad.sampleRate > 0f ? (int)pad.sampleRate : 48000;
        }

        // "PadSynth_001_C3_E4" -- filesystem-safe, unique per entry.
        public static string NameFor(int index, PadParameters pad)
        {
            var chord = ChordName(pad.chord);
            return "PadSynth_" + (index + 1).ToString("000") + (chord.Length == 0 ? "" : "_" + chord);
        }

        // "1  PadSynth_001_C3_E4" -- the popup label; the leading ordinal makes the index recoverable.
        string ChoiceFor(int index)
        {
            return (index + 1) + "  " + NameFor(index, m_Pads[index]);
        }

        // Recovers the list index from a popup label, or -1 if the label is unknown.
        static int IndexForChoice(string choice)
        {
            var space = choice.IndexOf(' ');
            if (space <= 0) return -1;
            return int.TryParse(choice.Substring(0, space), out var index) ? index - 1 : -1;
        }

        static string ChordName(Chord chord)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < Chord.Capacity; i++)
            {
                if (!chord.TryGet(i, out var note, out _)) continue;
                if (sb.Length > 0) sb.Append('_');
                sb.Append(MusicTheory.NoteNames[((note % 12) + 12) % 12]).Append(note / 12 - 1);
            }
            return sb.ToString();
        }
    }
}
