using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dffrnt.AudioKore.Editor.Widgets;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Tools
{
    // Joins a list of AudioClips into one new 16-bit WAV asset.
    // Each clip contributes a chosen range of frames, with both ends snapped to zero crossings.
    // Ranges are resampled to a chosen rate, converted to mono or stereo, optionally normalized, and crossfaded at each join.
    public class ConcatenateClipsWindow : EditorWindow
    {
        public enum OutputChannels { Mono = 1, Stereo = 2 }

        // One list row: a clip and the frames [start, end) taken from it, in the clip's own sample rate.
        [Serializable]
        public struct ClipEntry
        {
            public AudioClip clip;
            public int start;
            public int end;
        }

        // Decoded samples, remembered per clip while the window is open so a clip is only read (and maybe reimported) once.
        // The dependency hash detects when the asset has changed since it was read.
        struct CachedSource
        {
            public Hash128 hash;
            public ClipConcatenator.Source source;
        }

        readonly List<int> m_RateChoices = new() { 8000, 11025, 16000, 22050, 32000, 44100, 48000, 88200, 96000 };
        readonly Dictionary<AudioClip, CachedSource> m_Sources = new();

        [SerializeField] List<ClipEntry> m_Clips = new();
        [SerializeField] OutputChannels m_Channels = OutputChannels.Stereo;
        [SerializeField] int m_SampleRate = 44100;
        [SerializeField] bool m_SampleRateChosen;
        [SerializeField] int m_CrossfadeFrames = 256;
        [SerializeField] int m_GapFrames;
        [SerializeField] bool m_Normalize;

        ListView m_List;
        PopupField<int> m_RateField;
        Label m_Summary;
        Button m_SaveButton;

        VisualElement m_Detail;
        Label m_DetailTitle;
        RangeWaveformView m_Wave;
        IntegerField m_StartField;
        IntegerField m_EndField;
        Label m_LengthLabel;
        Button m_PreviewButton;

        // Range of the clip being previewed; m_PreviewEnd is -1 when nothing is playing.
        int m_PreviewEnd = -1;

        [MenuItem("Dffrnt/AudioKore/Concatenate Clips")]
        static void Open() => GetWindow<ConcatenateClipsWindow>("Concatenate Clips").Show();

        void OnDisable() => StopPreview();

        void CreateGUI()
        {
            var root = rootVisualElement;
            root.style.paddingLeft = root.style.paddingRight = root.style.paddingTop = root.style.paddingBottom = 8f;

            m_List = new ListView(m_Clips, 22f, MakeRow, BindRow)
            {
                headerTitle = "Clips (joined top to bottom)",
                showFoldoutHeader = true,
                showAddRemoveFooter = true,
                reorderable = true,
                reorderMode = ListViewReorderMode.Animated,
                showBorder = true,
                selectionType = SelectionType.Single,
                style = { flexGrow = 1f, minHeight = 120f }
            };
            m_List.itemsAdded += _ => OnClipsChanged();
            m_List.itemsRemoved += _ => root.schedule.Execute(OnClipsChanged);
            m_List.itemIndexChanged += (_, _) => OnClipsChanged();
            m_List.selectionChanged += _ => ShowDetail();
            root.Add(m_List);

            root.Add(new Button(AddSelected) { text = "Add Selected Clips", style = { marginTop = 4f } });

            root.Add(BuildDetail());
            root.Add(BuildOutputSettings());

            m_Summary = new Label { style = { marginTop = 8f, whiteSpace = WhiteSpace.Normal } };
            root.Add(m_Summary);

            m_SaveButton = new Button(Save) { text = "Save As WAV...", style = { marginTop = 8f, height = 26f } };
            root.Add(m_SaveButton);

            ShowDetail();
            RefreshSummary();
        }

        VisualElement BuildOutputSettings()
        {
            var box = new VisualElement { style = { marginTop = 8f } };

            var channels = new EnumField("Channels", m_Channels);
            channels.RegisterValueChangedCallback(e =>
            {
                m_Channels = (OutputChannels)e.newValue;
                RefreshSummary();
            });
            box.Add(channels);

            if (!m_RateChoices.Contains(m_SampleRate)) InsertRate(m_SampleRate);
            m_RateField = new PopupField<int>("Sample Rate", m_RateChoices, m_SampleRate, r => r + " Hz", r => r + " Hz");
            m_RateField.RegisterValueChangedCallback(e =>
            {
                m_SampleRate = e.newValue;
                m_SampleRateChosen = true;
                RefreshSummary();
            });
            box.Add(m_RateField);

            var crossfade = new IntegerField("Crossfade (samples)") { value = m_CrossfadeFrames };
            crossfade.RegisterValueChangedCallback(e =>
            {
                m_CrossfadeFrames = Math.Max(0, e.newValue);
                if (m_CrossfadeFrames != e.newValue) crossfade.SetValueWithoutNotify(m_CrossfadeFrames);
                RefreshSummary();
            });
            box.Add(crossfade);

            var gap = new IntegerField("Silence Between Clips (samples)") { value = m_GapFrames };
            gap.RegisterValueChangedCallback(e =>
            {
                m_GapFrames = Math.Max(0, e.newValue);
                if (m_GapFrames != e.newValue) gap.SetValueWithoutNotify(m_GapFrames);
                RefreshSummary();
            });
            box.Add(gap);

            var normalize = new Toggle(string.Format("Normalize Clips ({0} dB peak)", ClipConcatenator.NormalizeTargetDb)) { value = m_Normalize };
            normalize.RegisterValueChangedCallback(e => m_Normalize = e.newValue);
            box.Add(normalize);

            return box;
        }

        // The panel under the list that edits the selected clip's range.
        VisualElement BuildDetail()
        {
            m_Detail = new VisualElement { style = { marginTop = 8f } };

            m_DetailTitle = new Label { style = { unityFontStyleAndWeight = FontStyle.Bold, marginBottom = 4f } };
            m_Detail.Add(m_DetailTitle);

            m_Wave = new RangeWaveformView { style = { flexGrow = 0f } };
            m_Wave.Snap = SnapSelected;
            m_Wave.rangeChanged += SetSelectedRange;
            m_Detail.Add(m_Wave);

            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginTop = 4f } };

            m_StartField = new IntegerField("Start") { isDelayed = true, style = { flexGrow = 1f } };
            m_StartField.labelElement.style.minWidth = 40f;
            m_StartField.RegisterValueChangedCallback(e => SetSelectedRangeSnapped(e.newValue, Selected.end));
            row.Add(m_StartField);

            m_EndField = new IntegerField("End") { isDelayed = true, style = { flexGrow = 1f } };
            m_EndField.labelElement.style.minWidth = 40f;
            m_EndField.RegisterValueChangedCallback(e => SetSelectedRangeSnapped(Selected.start, e.newValue));
            row.Add(m_EndField);

            m_LengthLabel = new Label { style = { minWidth = 70f, marginLeft = 6f } };
            row.Add(m_LengthLabel);

            m_PreviewButton = new Button(TogglePreview) { text = "Preview", style = { minWidth = 70f } };
            m_PreviewButton.SetEnabled(PreviewPlayer.Available);
            row.Add(m_PreviewButton);

            m_Detail.Add(row);
            return m_Detail;
        }

        VisualElement MakeRow()
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };

            var field = new ObjectField { objectType = typeof(AudioClip), allowSceneObjects = false, style = { flexGrow = 1f } };
            field.RegisterValueChangedCallback(e =>
            {
                var index = (int)row.userData;
                AssignClip(index, e.newValue as AudioClip);
                m_List.SetSelection(index);
            });
            row.Add(field);

            row.Add(new Label { name = "range", style = { minWidth = 120f, unityTextAlign = TextAnchor.MiddleRight, marginRight = 4f } });
            return row;
        }

        void BindRow(VisualElement element, int index)
        {
            element.userData = index;
            var entry = m_Clips[index];
            element.Q<ObjectField>().SetValueWithoutNotify(entry.clip);
            element.Q<Label>("range").text = entry.clip == null
                ? ""
                : string.Format("{0:0.000} to {1:0.000} s", (double)entry.start / entry.clip.frequency, (double)entry.end / entry.clip.frequency);
        }

        void AddSelected()
        {
            var selected = Selection.GetFiltered<AudioClip>(SelectionMode.Assets)
                .OrderBy(c => AssetDatabase.GetAssetPath(c), StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (selected.Count == 0) return;

            var first = m_Clips.Count;
            foreach (var clip in selected)
            {
                m_Clips.Add(default);
                AssignClip(m_Clips.Count - 1, clip);
            }
            m_List.RefreshItems();
            m_List.SetSelection(first);
            OnClipsChanged();
        }

        // Puts a clip in a row with its full length selected, snapped to zero crossings.
        void AssignClip(int index, AudioClip clip)
        {
            var entry = new ClipEntry { clip = clip };
            if (clip != null && TryGetSource(clip, out var source))
            {
                entry.end = source.samples.Length / source.channels;
                ClipConcatenator.SnapRange(source, ref entry.start, ref entry.end);
            }
            else
            {
                entry.clip = null;
            }

            m_Clips[index] = entry;
            m_List.RefreshItem(index);
            OnClipsChanged();
            if (m_List.selectedIndex == index) ShowDetail();
        }

        bool TryGetSource(AudioClip clip, out ClipConcatenator.Source source)
        {
            var hash = AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(clip));
            if (m_Sources.TryGetValue(clip, out var cached) && cached.hash == hash)
            {
                source = cached.source;
                return true;
            }

            try
            {
                EditorUtility.DisplayProgressBar("Concatenate Clips", "Reading " + clip.name, 0.5f);
                source = ClipReader.Read(clip);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorUtility.DisplayDialog("Concatenate Clips", "Could not read '" + clip.name + "': " + e.Message, "OK");
                source = default;
                return false;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            m_Sources[clip] = new CachedSource { hash = hash, source = source };
            return true;
        }

        int SelectedIndex
        {
            get
            {
                var i = m_List?.selectedIndex ?? -1;
                return i >= 0 && i < m_Clips.Count ? i : -1;
            }
        }

        ClipEntry Selected => SelectedIndex >= 0 ? m_Clips[SelectedIndex] : default;

        void ShowDetail()
        {
            StopPreview();

            var entry = Selected;
            if (entry.clip == null || !TryGetSource(entry.clip, out var source))
            {
                m_Detail.style.display = DisplayStyle.None;
                return;
            }

            m_Detail.style.display = DisplayStyle.Flex;
            m_DetailTitle.text = string.Format("{0}  ({1} ch, {2} Hz, {3} samples)",
                entry.clip.name, source.channels, source.sampleRate, source.samples.Length / source.channels);
            m_Wave.SetWaveform(source.samples, source.channels);
            RefreshRangeControls(entry);
        }

        void SnapSelected(ref int start, ref int end)
        {
            var entry = Selected;
            if (entry.clip != null && TryGetSource(entry.clip, out var source))
                ClipConcatenator.SnapRange(source, ref start, ref end);
        }

        void SetSelectedRangeSnapped(int start, int end)
        {
            SnapSelected(ref start, ref end);
            SetSelectedRange(start, end);
        }

        void SetSelectedRange(int start, int end)
        {
            var index = SelectedIndex;
            if (index < 0) return;

            StopPreview();
            var entry = m_Clips[index];
            entry.start = start;
            entry.end = end;
            m_Clips[index] = entry;

            RefreshRangeControls(entry);
            m_List.RefreshItem(index);
            RefreshSummary();
        }

        void RefreshRangeControls(ClipEntry entry)
        {
            m_Wave.SetRangeWithoutNotify(entry.start, entry.end);
            m_StartField.SetValueWithoutNotify(entry.start);
            m_EndField.SetValueWithoutNotify(entry.end);
            m_LengthLabel.text = string.Format("{0:0.000} s", (double)(entry.end - entry.start) / entry.clip.frequency);
        }

        void TogglePreview()
        {
            if (m_PreviewEnd >= 0)
            {
                StopPreview();
                return;
            }

            // Plays the asset itself from the range start, because clips built in memory are silent in the preview player.
            var entry = Selected;
            if (entry.clip == null || entry.end <= entry.start) return;

            PreviewPlayer.Play(entry.clip, entry.start);
            m_PreviewEnd = entry.end;
            m_PreviewButton.text = "Stop";
            EditorApplication.update += UpdatePreview;
        }

        void StopPreview()
        {
            if (m_PreviewEnd < 0) return;

            EditorApplication.update -= UpdatePreview;
            PreviewPlayer.Stop();
            m_PreviewEnd = -1;
            if (m_PreviewButton != null) m_PreviewButton.text = "Preview";
            m_Wave?.SetPlayhead(-1);
        }

        // Runs every editor update while previewing: moves the playhead and stops at the range end.
        // Stopping is only as precise as the update rate, so a few milliseconds past the end may be heard.
        void UpdatePreview()
        {
            var position = PreviewPlayer.Position;
            if (!PreviewPlayer.IsPlaying || position >= m_PreviewEnd)
            {
                StopPreview();
                return;
            }

            m_Wave.SetPlayhead(position);
        }

        void OnClipsChanged()
        {
            // Until the user picks a rate, follow the first clip so the common case needs no resampling.
            var first = m_Clips.FirstOrDefault(c => c.clip != null).clip;
            if (!m_SampleRateChosen && first != null && first.frequency != m_SampleRate)
            {
                m_SampleRate = first.frequency;
                if (!m_RateChoices.Contains(m_SampleRate)) InsertRate(m_SampleRate);
                m_RateField.SetValueWithoutNotify(m_SampleRate);
            }
            RefreshSummary();
        }

        void InsertRate(int rate)
        {
            m_RateChoices.Add(rate);
            m_RateChoices.Sort();
        }

        // Estimates the output from range lengths, using the same per-join clamp as ClipConcatenator.Concatenate.
        void RefreshSummary()
        {
            if (m_Summary == null) return;

            var entries = m_Clips.Where(c => c.clip != null).ToList();
            m_SaveButton.SetEnabled(entries.Count > 0);
            if (entries.Count == 0)
            {
                m_Summary.text = "Add at least one clip.";
                return;
            }

            var gapFrames = Math.Max(0, m_GapFrames);
            long outFrames = 0;
            foreach (var entry in entries)
            {
                var frames = (long)Math.Round((double)(entry.end - entry.start) * m_SampleRate / entry.clip.frequency);
                outFrames += frames - Math.Min(m_CrossfadeFrames, Math.Min(outFrames, frames)) + (outFrames > 0 ? gapFrames : 0);
            }

            var ms = 1000.0 * Math.Max(m_CrossfadeFrames, gapFrames) / m_SampleRate;
            var joinText = gapFrames > 0
                ? string.Format("{0} silences of {1:0.##} ms", entries.Count - 1, 1000.0 * gapFrames / m_SampleRate)
                : entries.Count > 1 ? string.Format("{0} crossfades of {1:0.##} ms", entries.Count - 1, ms) : "no crossfades";
            m_Summary.text = string.Format(
                "{0} clips, {1}.\nOutput: {2:0.###} s, {3}, {4} Hz, 16-bit.",
                entries.Count, joinText, (double)outFrames / m_SampleRate, m_Channels, m_SampleRate);
        }

        void Save()
        {
            StopPreview();

            var entries = m_Clips.Where(c => c.clip != null).ToList();
            if (entries.Count == 0) return;

            var assetPath = EditorUtility.SaveFilePanelInProject(
                "Save Concatenated Clip", entries[0].clip.name + "_concat", "wav", "Choose where to save the joined clip.");
            if (string.IsNullOrEmpty(assetPath)) return;

            var sources = new List<ClipConcatenator.Source>(entries.Count);
            foreach (var entry in entries)
            {
                if (!TryGetSource(entry.clip, out var source)) return;
                sources.Add(ClipConcatenator.Trim(source, entry.start, entry.end));
            }

            try
            {
                EditorUtility.DisplayProgressBar("Concatenate Clips", "Mixing", 1f);
                var channels = (int)m_Channels;
                var samples = ClipConcatenator.Build(sources, channels, m_SampleRate, m_CrossfadeFrames, m_Normalize, m_GapFrames);
                WavWriter.Write16(Path.GetFullPath(assetPath), samples, channels, m_SampleRate);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorUtility.DisplayDialog("Concatenate Clips", "Failed: " + e.Message, "OK");
                return;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            AssetDatabase.ImportAsset(assetPath);
            var result = AssetDatabase.LoadAssetAtPath<AudioClip>(assetPath);
            Selection.activeObject = result;
            EditorGUIUtility.PingObject(result);
        }
    }
}
