using System;
using System.IO;
using System.Text;
using System.Threading;
using Dffrnt.AudioKore.Editor.Widgets;
using Dffrnt.AudioKore.Generation;
using Dffrnt.AudioKore.Sources;
using Unity.Collections;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Tools
{
    // Bakes a vowel drone (A, E, I, O, U, back to A) from one PadSYNTH pad, then previews it or saves it as a WAV.
    // The sound is edited through the shared PadParametersEditor widget.
    public class VowelDroneWindow : EditorWindow
    {
        [SerializeField] PadParameters m_Pad = DefaultPad();
        [SerializeField] int m_StepsPerVowel = 4;
        [SerializeField] float m_DetuneCents = 10f;

        const string k_PreviewAssetPath = "Assets/Temp/VowelDronePreview.wav";
        const int k_MaxStepsPerVowel = 8;
        const float k_MaxDetuneCents = 50f;
        const int k_DefaultRate = 48000;
        const string k_Title = "Vowel Drone Generator";

        SerializedObject m_SO;
        Label m_Summary;
        Label m_Timing;
        Button m_PreviewButton;
        ProgressBar m_Progress;

        bool m_PreviewActive;
        AudioClip m_PreviewClip;

        // The preview bake runs on m_BakeThread. The file write and asset import happen on the main thread in FinishBake.
        Thread m_BakeThread;
        float[] m_BakeSamples;
        int m_BakeRate;
        double m_BakeMs;
        Exception m_BakeError;

        // Progress of the bake in flight, from 0 to 1. Written by the bake thread and read by the editor on the main thread.
        volatile float m_BakeProgress;

        // The save bake runs on m_SaveThread. The file is written on the main thread in PollSave.
        Thread m_SaveThread;
        float[] m_SaveSamples;
        int m_SaveRate;
        string m_SavePath;
        Exception m_SaveError;

        // Settings of the latest request, and of a request that waits for the bake in flight. Edits made during a bake coalesce into one re-bake.
        int m_PreviewHash;
        volatile bool m_HasPending;
        PadParameters m_PendingPad;
        int m_PendingSteps;
        float m_PendingDetune;

        [MenuItem("Dffrnt/AudioKore/Vowel Drone Generator")]
        static void Open() => GetWindow<VowelDroneWindow>("Vowel Drone Generator").Show();

        // The vowel only moves when the formant filter is on, so the window starts with it on.
        static PadParameters DefaultPad()
        {
            var pad = PadParameters.Default;
            pad.formantAmount = 1f;
            return pad;
        }

        void OnDisable()
        {
            StopPreview();
            EditorApplication.update -= PollSave;
            if (m_SaveThread != null) EditorUtility.ClearProgressBar();
            CleanPreviewAsset();
        }

        void CreateGUI()
        {
            var root = rootVisualElement;
            root.style.paddingLeft = root.style.paddingRight = root.style.paddingTop = root.style.paddingBottom = 8f;

            m_SO = new SerializedObject(this);

            var top = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            m_PreviewButton = new Button(TogglePreview) { text = "Preview", style = { flexGrow = 1f, height = 26f } };
            m_PreviewButton.SetEnabled(PreviewPlayer.Available);
            top.Add(m_PreviewButton);
            top.Add(new Button(SaveWav) { text = "Save As WAV...", style = { marginLeft = 6f, height = 26f, minWidth = 110f } });
            root.Add(top);

            m_Progress = new ProgressBar
            {
                title = "Baking",
                lowValue = 0f,
                highValue = 100f,
                style = { marginTop = 6f, display = DisplayStyle.None }
            };
            root.Add(m_Progress);

            var steps = new SliderInt("Steps per vowel", 1, k_MaxStepsPerVowel) { style = { marginTop = 6f } };
            steps.BindProperty(m_SO.FindProperty("m_StepsPerVowel"));
            steps.RegisterValueChangedCallback(_ => RefreshSummary());
            root.Add(steps);

            var detune = new Slider("Voice detune (cents)", 0f, k_MaxDetuneCents) { showInputField = true, style = { marginTop = 6f } };
            detune.BindProperty(m_SO.FindProperty("m_DetuneCents"));
            detune.RegisterValueChangedCallback(_ => RefreshSummary());
            root.Add(detune);

            var box = new VisualElement { style = { marginTop = 6f } };
            box.Add(new PadParametersEditor(m_SO.FindProperty("m_Pad"), RefreshSummary));
            root.Add(box);

            m_Summary = new Label { style = { whiteSpace = WhiteSpace.Normal, marginTop = 6f } };
            root.Add(m_Summary);

            m_Timing = new Label { style = { marginTop = 4f } };
            root.Add(m_Timing);

            // The widget's PropertyFields draw nothing until they are bound.
            root.Bind(m_SO);
            RefreshSummary();
        }

        void RefreshSummary()
        {
            if (m_Summary == null) return;

            m_SO.ApplyModifiedProperties();

            var seconds = m_Pad.tableSize / (float)SanitisedRate(m_Pad);

            var sb = new StringBuilder();
            sb.Append("Vowel path: A, E, I, O, U, back to A. Loop length ").Append(seconds.ToString("0.00")).Append(" s.");
            if (m_Pad.formantAmount <= 0f) sb.Append("\nFormant Amount is 0, so the vowel will not move.");
            m_Summary.text = sb.ToString();

            if (!m_PreviewActive) return;

            // While previewing, any change to the sound, the step count or the detune is baked again.
            if (HashFor(m_Pad, m_StepsPerVowel, m_DetuneCents) == m_PreviewHash) return;

            RequestBake(m_Pad, m_StepsPerVowel, m_DetuneCents);
        }

        // Starts a looping preview of the drone. In-memory clips are silent in the editor preview player, so the drone is
        // written to a project asset first.
        void TogglePreview()
        {
            if (m_PreviewActive)
            {
                StopPreview();
                return;
            }

            m_SO.ApplyModifiedProperties();

            m_PreviewActive = true;
            m_PreviewButton.text = "Stop";
            EditorApplication.update += UpdatePreview;
            RequestBake(m_Pad, m_StepsPerVowel, m_DetuneCents);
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
            m_PreviewHash = 0;
            m_BakeSamples = null;
            if (m_PreviewButton != null) m_PreviewButton.text = "Preview";
            if (m_Progress != null) m_Progress.style.display = DisplayStyle.None;
        }

        // Starts a bake of the given settings. If a bake is already running, these settings wait for it to finish.
        // The worker gets copies of the settings, so it never reads the window's fields.
        void RequestBake(PadParameters pad, int steps, float detune)
        {
            // Track the latest settings, so RefreshSummary does not queue them again while the bake runs.
            m_PreviewHash = HashFor(pad, steps, detune);

            if (m_BakeThread != null && m_BakeThread.IsAlive)
            {
                m_PendingPad = pad;
                m_PendingSteps = steps;
                m_PendingDetune = detune;
                m_HasPending = true;
                return;
            }

            m_BakeSamples = null;
            m_BakeError = null;
            m_BakeProgress = 0f;
            m_BakeThread = new Thread(() => BakeWorker(pad, steps, detune)) { IsBackground = true };
            m_BakeThread.Start();
        }

        static int HashFor(PadParameters pad, int steps, float detune) => (pad.GetHashCode() * 397 ^ steps) * 397 ^ detune.GetHashCode();

        void BakeWorker(PadParameters pad, int steps, float detune)
        {
            try
            {
                var rate = SanitisedRate(pad);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                m_BakeSamples = Bake(pad, steps, detune, rate, progress => m_BakeProgress = progress);
                m_BakeMs = watch.Elapsed.TotalMilliseconds;
                m_BakeRate = rate;
            }
            catch (Exception e)
            {
                m_BakeError = e;
            }
        }

        // Called from UpdatePreview on the main thread once the worker has exited.
        void FinishBake()
        {
            m_BakeThread = null;

            if (m_BakeError != null)
            {
                Debug.LogException(m_BakeError);
                EditorUtility.DisplayDialog(k_Title, "Preview failed: " + m_BakeError.Message, "OK");
                m_BakeError = null;
                StopPreview();
                return;
            }

            // A newer request is waiting, so this result is already out of date and is dropped.
            if (m_HasPending)
            {
                m_HasPending = false;
                m_BakeSamples = null;
                RequestBake(m_PendingPad, m_PendingSteps, m_PendingDetune);
                return;
            }

            if (m_BakeSamples == null) return;

            ShowTiming(m_BakeMs);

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
                    PreviewPlayer.Play(clip);
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            m_BakeSamples = null;
        }

        void UpdatePreview()
        {
            if (m_BakeThread != null && !m_BakeThread.IsAlive)
                FinishBake();

            // The chord editor writes to the window's settings without calling RefreshSummary, so check here instead.
            if (m_PreviewActive)
            {
                m_SO.Update();
                if (HashFor(m_Pad, m_StepsPerVowel, m_DetuneCents) != m_PreviewHash)
                    RequestBake(m_Pad, m_StepsPerVowel, m_DetuneCents);
            }

            ShowPreviewProgress();

            // The drone is a seamless loop, so restart the preview player whenever it has stopped.
            if (m_PreviewActive && m_PreviewClip != null && !PreviewPlayer.IsPlaying)
                PreviewPlayer.Play(m_PreviewClip);
        }

        void ShowTiming(double milliseconds)
        {
            if (m_Timing != null) m_Timing.text = "Last bake: " + milliseconds.ToString("0.0") + " ms";
        }

        // Shows the bar only while a bake is running, and fills it with the bake's progress.
        void ShowPreviewProgress()
        {
            if (m_Progress == null) return;

            var baking = m_PreviewActive && m_BakeThread != null && m_BakeThread.IsAlive;
            m_Progress.style.display = baking ? DisplayStyle.Flex : DisplayStyle.None;
            m_Progress.value = m_BakeProgress * 100f;
        }

        static void CleanPreviewAsset()
        {
            if (File.Exists(Path.GetFullPath(k_PreviewAssetPath)))
                AssetDatabase.DeleteAsset(k_PreviewAssetPath);
        }

        // The bake runs on a thread, so the editor stays responsive. PollSave shows its progress and writes the file when done.
        void SaveWav()
        {
            if (m_SaveThread != null) return;

            m_SO.ApplyModifiedProperties();

            var path = EditorUtility.SaveFilePanel("Save vowel drone as WAV", Application.dataPath, "VowelDrone", "wav");
            if (string.IsNullOrEmpty(path)) return;

            var pad = m_Pad;
            var steps = m_StepsPerVowel;
            var detune = m_DetuneCents;
            var rate = SanitisedRate(pad);

            m_SavePath = path;
            m_SaveRate = rate;
            m_SaveSamples = null;
            m_SaveError = null;
            m_BakeProgress = 0f;
            m_SaveThread = new Thread(() =>
            {
                try
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    m_SaveSamples = Bake(pad, steps, detune, rate, progress => m_BakeProgress = progress);
                    m_BakeMs = watch.Elapsed.TotalMilliseconds;
                }
                catch (Exception e)
                {
                    m_SaveError = e;
                }
            })
            { IsBackground = true };
            m_SaveThread.Start();

            EditorApplication.update += PollSave;
        }

        void PollSave()
        {
            if (m_SaveThread.IsAlive)
            {
                EditorUtility.DisplayProgressBar(k_Title, "Baking the drone", m_BakeProgress);
                return;
            }

            EditorApplication.update -= PollSave;
            EditorUtility.ClearProgressBar();
            m_SaveThread = null;

            if (m_SaveError != null)
            {
                Debug.LogException(m_SaveError);
                EditorUtility.DisplayDialog(k_Title, "Generation failed: " + m_SaveError.Message, "OK");
                m_SaveError = null;
                return;
            }

            ShowTiming(m_BakeMs);

            try
            {
                WavWriter.Write16(m_SavePath, m_SaveSamples, 1, m_SaveRate);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorUtility.DisplayDialog(k_Title, "Writing the file failed: " + e.Message, "OK");
                return;
            }
            finally
            {
                m_SaveSamples = null;
            }

            var full = Path.GetFullPath(m_SavePath).Replace('\\', '/');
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
                EditorUtility.DisplayDialog(k_Title, "Wrote the drone to:\n" + m_SavePath, "OK");
            }
        }

        // Bakes one loop of the drone through the PadDrone path (this window is its only consumer).
        static float[] Bake(PadParameters pad, int steps, float detune, int rate, Action<float> progress)
        {
            var producer = new PadSampleProducer
            {
                pad = pad,
                vowelDrone = true,
                stepsPerVowel = steps,
                voiceDetuneCents = detune,
                Progress = progress
            };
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
            return pad.sampleRate > 0f ? (int)pad.sampleRate : k_DefaultRate;
        }
    }
}
