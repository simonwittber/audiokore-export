using System;
using Dffrnt.AudioKore.Editor;
using Dffrnt.AudioKore.Editor.Tools;
using Dffrnt.AudioKore.Editor.Widgets;
using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Space;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Unity.Mathematics;

namespace Dffrnt.AudioKore
{
    // Space's live view, hand-written against the generic InstrumentEditor base: four waveform
    // lanes (A and B the grain engines, C the voice, D the slicer's source), a level meter, a
    // CPU meter and a step/beat/grain readout. Each lane shows its engine's source, the span its
    // grains are reading (the scrub band), and its spawn-point playheads (four for the grain
    // engine lanes, one each for the voice and slicer lanes), each in its point card's colour.
    // A playhead is draggable — x sets its place on the
    // source, y its cutoff — and Tick writes an active drag back into the settings' parameters.
    //
    // The one-line registration below is what the generic window uses to find this class
    // for a SpaceInstrumentDriver.
    public class SpaceEditor : InstrumentEditor
    {
        const int k_Lanes = 4;
        const float k_LaneHeight = 56f;
        const float k_LaneGap = 4f;
        const float k_MeterGap = 6f;
        const float k_StackHeight = k_Lanes * k_LaneHeight + (k_Lanes - 1) * k_LaneGap;

        // The lanes' names and waveform accent colours (A amber, B blue, C green, D indigo).
        static readonly string[] k_LaneNames = { "Engine A", "Engine B", "Voice C", "Slicer D" };
        static readonly Color[] k_LaneColours =
        {
            new Color(0.95f, 0.62f, 0.36f),
            new Color(0.50f, 0.75f, 0.98f),
            new Color(0.55f, 0.85f, 0.55f),
            new Color(0.58f, 0.58f, 0.95f),
        };

        // The playheads' colours, one per point, matching the point cards' [Card] colours.
        static readonly Color[] k_PointColours =
        {
            new Color(0.95f, 0.62f, 0.36f), // Point 1 (amber)
            new Color(0.55f, 0.85f, 0.55f), // Point 2 (green)
            new Color(0.80f, 0.55f, 0.85f), // Point 3 (plum)
            new Color(0.45f, 0.85f, 0.90f), // Point 4 (cyan)
        };

        readonly WaveFormWidget[] m_Lanes = new WaveFormWidget[k_Lanes];
        readonly LevelMeter m_Level = new LevelMeter();
        readonly CpuMeter m_Cpu = new CpuMeter();
        readonly Label m_Readout;

        // The edit-mode source per lane, cached per clip (loading a clip's audio is expensive).
        readonly AudioClip[] m_EditClips = new AudioClip[k_Lanes];
        readonly float[][] m_EditSources = new float[k_Lanes][];
        readonly ObjectField[] m_ClipSlots = new ObjectField[k_Lanes];
        readonly Button[] m_RecordButtons = new Button[k_Lanes];
        int m_RecordingLane = -1;

        public SpaceEditor()
        {
            m_Readout = new Label { style = { fontSize = 10f } };
            Layout();
        }

        protected override void Layout()
        {
            style.marginTop = 6f;
            style.flexShrink = 0f; // the pinned area keeps its full height; the scrolling body below takes what is left

            Add(m_Readout);

            var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };

            var timeline = new VisualElement { style = { flexGrow = 1f, flexShrink = 1f, height = k_StackHeight, position = Position.Relative } };
            for (var i = 0; i < k_Lanes; i++)
            {
                var lane = new WaveFormWidget(k_LaneNames[i], i >= 2 ? 1 : SpaceEngine.PointCount, k_LaneHeight)
                {
                    style = { top = i * (k_LaneHeight + k_LaneGap) }
                };
                if (i < 2) lane.SetCutoffRange(SpaceEngine.Point.MinCutoff, SpaceEngine.Point.MaxCutoff);
                for (var p = 0; p < SpaceEngine.PointCount; p++)
                    lane.SetPlayheadColour(p, k_PointColours[p]);
                var palette = WidgetPalette.Default;
                palette.accent = k_LaneColours[i];
                lane.Palette = palette;
                timeline.Add(lane);
                m_Lanes[i] = lane;

                // The lane's clip slot, over its top-right corner: the settings asset's clips
                // array (one per [Source] field, in declaration order), assignable right here
                // instead of the settings body's plain list.
                var index = i;
                var slot = new ObjectField
                {
                    objectType = typeof(AudioClip),
                    allowSceneObjects = false,
                    tooltip = $"{k_LaneNames[i]}'s source clip. Assigning one re-bakes it — while the instrument is playing it restarts to pick the clip up."
                };
                slot.style.position = Position.Absolute;
                slot.style.top = i * (k_LaneHeight + k_LaneGap) + 2f;
                slot.style.right = 4f;
                slot.style.width = 150f;
                slot.RegisterValueChangedCallback(evt => AssignClip(index, evt.newValue as AudioClip));
                timeline.Add(slot);
                m_ClipSlots[i] = slot;

                // The lane's record button, left of the clip slot: records from the microphone
                // in edit mode, auto-trims the take and assigns the saved clip to the lane.
                var record = new Button(() => ToggleRecord(index))
                {
                    text = "⏺",
                    tooltip = "Record a new take from the microphone (edit mode only) and assign it to this lane's source. Click again to stop; the take is auto-trimmed and saved as a WAV beside the settings asset."
                };
                record.style.position = Position.Absolute;
                record.style.top = i * (k_LaneHeight + k_LaneGap) + 2f;
                record.style.right = 4f + 150f + 4f; // just left of the clip slot
                record.style.width = 24f;
                record.style.height = 18f;
                record.style.fontSize = 10f;
                record.style.color = new Color(0.9f, 0.35f, 0.3f);
                timeline.Add(record);
                m_RecordButtons[i] = record;
            }
            row.Add(timeline);

            m_Level.style.height = k_StackHeight;
            m_Level.style.marginLeft = k_MeterGap;
            m_Level.tooltip = "Output level, in dB. The solid bar is the average and the thin line is the peak; the top is full scale.";
            row.Add(m_Level);

            m_Cpu.style.height = k_StackHeight;
            m_Cpu.style.marginLeft = k_MeterGap;
            m_Cpu.tooltip = "CPU load of this instrument. The solid bar is the average and the thin line is the peak; the top is 100%.";
            row.Add(m_Cpu);

            Add(row);
        }

        protected override void Tick()
        {
            var driver = (SpaceInstrumentDriver)Driver;
            if (driver == null)
            {
                m_Readout.text = "";
                return;
            }

            var playing = driver.IsMetering;
            var t = driver.LiveTelemetry;
            var p = driver.parameters;

            UpdateSource(0, driver, 0);
            UpdateSource(1, driver, 1);
            UpdateSource(2, driver, 2);
            UpdateSource(3, driver, 3);
            SyncClipSlots(driver);

            if (playing)
            {
                m_Lanes[0].SetScrub(t.engineA.grainCount, t.engineA.grainSpan.x, t.engineA.grainSpan.y);
                m_Lanes[0].SetPlayheads(LivePlayheads(t.engineA));
                m_Lanes[1].SetScrub(t.engineB.grainCount, t.engineB.grainSpan.x, t.engineB.grainSpan.y);
                m_Lanes[1].SetPlayheads(LivePlayheads(t.engineB));
                m_Lanes[2].SetScrub(t.engineC.grainCount, t.engineC.grainSpan.x, t.engineC.grainSpan.y);
                m_Lanes[2].SetPlayheads(new float4(t.engineC.position, -1f, -1f, -1f)); // the voice's live position (its position LFO sweeps it)
                m_Lanes[3].SetScrub(0, 0f, 0f); // the slicer lane shows its source; no scrub band
                m_Lanes[3].SetPlayheads(new float4(-1f, -1f, -1f, -1f));
                m_Level.SetLevels(t.peakL, t.peakR, t.rmsL, t.rmsR);
                m_Cpu.SetLoad(driver.CpuLoadAverage, driver.CpuLoadPeak);
                m_Readout.text =
                    $"Step {t.currentStep} · beat {t.beatPhase:0.00}   " +
                    $"A {t.engineA.grainCount} · B {t.engineB.grainCount} · C {t.engineC.grainCount} · peak {t.peakGrains} · dropped {t.droppedSpawns}";
            }
            else
            {
                // The lanes keep showing their sources; the playheads sit at their set positions, so they can be dragged.
                m_Lanes[0].SetScrub(0, 0f, 0f);
                m_Lanes[0].SetPlayheads(EnginePlayheads(p.engineA));
                m_Lanes[1].SetScrub(0, 0f, 0f);
                m_Lanes[1].SetPlayheads(EnginePlayheads(p.engineB));
                m_Lanes[2].SetScrub(0, 0f, 0f);
                m_Lanes[2].SetPlayheads(new float4(p.engineC.position.value, -1f, -1f, -1f));
                m_Lanes[3].SetScrub(0, 0f, 0f);
                m_Lanes[3].SetPlayheads(new float4(-1f, -1f, -1f, -1f));
                m_Level.Silence();
                m_Cpu.SetLoad(0f, 0f);
                m_Readout.text = "not playing";
            }

            WriteDrag(driver, p);

            TickRecording();
        }

        // The record buttons' shared state: the lit red light, and the cap auto-stop (a
        // loop-free recording halts itself at the cap even if the user never clicks again).
        void TickRecording()
        {
            for (var i = 0; i < k_Lanes; i++)
            {
                var lit = i == m_RecordingLane;
                var button = m_RecordButtons[i];
                button.style.backgroundColor = lit ? new Color(0.75f, 0.15f, 0.12f) : new Color(0.3f, 0.3f, 0.3f);
            }
            if (MicRecorder.Recording && MicRecorder.AtCap)
                FinishRecording(k_LaneNames[m_RecordingLane] + " hit the five-minute cap — take kept.");
        }

        void ToggleRecord(int lane)
        {
            // One microphone, one take: a click while recording finishes it, no matter
            // which lane's button was clicked.
            if (MicRecorder.Recording)
            {
                FinishRecording(null);
                return;
            }
            var error = MicRecorder.Start();
            if (error != null)
            {
                Flash.Show(this, error, warn: true);
                return;
            }
            m_RecordingLane = lane;
            Flash.Show(this, "Recording from " + (Microphone.devices[0] != null ? Microphone.devices[0] : "the default microphone") +
                " — click ⏺ again to stop. (The editor records silence while it has lost focus.)");
        }

        void FinishRecording(string note)
        {
            var lane = m_RecordingLane;
            m_RecordingLane = -1;
            if (!MicRecorder.Stop(out var audio, out var channels, out var rate, out var message))
            {
                Flash.Show(this, message, warn: true);
                return;
            }
            SaveTake(lane, audio, channels, rate, note);
        }

        // Writes the take as a 16-bit WAV beside the settings asset and assigns it to the
        // lane (the same path as a hand-assigned clip, undo-aware and with a restart while
        // the driver plays).
        void SaveTake(int lane, float[] audio, int channels, int rate, string note)
        {
            var driver = (SpaceInstrumentDriver)Driver;
            if (driver?.settings == null)
            {
                Flash.Show(this, "No settings asset to save the take into.", warn: true);
                return;
            }
            var folder = "Assets";
            var settingsPath = AssetDatabase.GetAssetPath(driver.settings);
            if (!string.IsNullOrEmpty(settingsPath))
                folder = System.IO.Path.GetDirectoryName(settingsPath).Replace('\\', '/');
            var path = AssetDatabase.GenerateUniqueAssetPath(
                $"{folder}/{driver.settings.name} {k_LaneNames[lane]} {DateTime.Now:yyyy-MM-dd HH.mm.ss}.wav");
            WavWriter.Write16(path, audio, channels, rate);
            AssetDatabase.ImportAsset(path);
            var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
            if (clip == null)
            {
                Flash.Show(this, "The take was written to " + path + " but did not import.", warn: true);
                return;
            }
            AssignClip(lane, clip);
            Flash.Show(this, (note != null ? note + " " : "") + "Saved " + path + " → " + k_LaneNames[lane] +
                " (" + (audio.Length / channels / (float)rate).ToString("0.0#") + " s trimmed).");
        }

        // The engines' live point positions, for the lanes' playheads (one slot per point).
        static float4 LivePlayheads(SpaceEngine.Telemetry t) =>
            new float4(t.points.p0.position, t.points.p1.position, t.points.p2.position, t.points.p3.position);

        // A lane's source: the baked mono buffer while an instance is live, the settings' clip
        // loaded into memory in edit mode.
        void UpdateSource(int lane, SpaceInstrumentDriver driver, int index)
        {
            var widget = m_Lanes[lane];
            var samples = driver.GetSourceSamples(index);
            if (samples.IsCreated && samples.Length > 0)
            {
                widget.SetWaveform(samples);
                widget.SetHasClip(true);
                return;
            }

            var clip = driver.GetSourceClip(index);
            widget.SetHasClip(clip != null);
            if (clip == null)
            {
                widget.ClearWaveform();
                m_EditClips[lane] = null;
                m_EditSources[lane] = null;
                return;
            }
            if (m_EditClips[lane] != clip)
            {
                m_EditClips[lane] = clip;
                m_EditSources[lane] = new float[clip.samples];
                clip.GetData(m_EditSources[lane], 0);
            }
            widget.SetWaveform(m_EditSources[lane], clip.channels);
        }

        // The clip slots read the settings' clips array (the same source the lanes show), so a
        // clip assigned elsewhere — the settings body's list, a stray undo — shows up here too.
        // A slot with the keyboard focus is left alone: the user may be mid-pick.
        void SyncClipSlots(SpaceInstrumentDriver driver)
        {
            for (var i = 0; i < k_Lanes; i++)
            {
                var slot = m_ClipSlots[i];
                var clip = driver?.GetSourceClip(i);
                if (ReferenceEquals(slot.value, clip)) continue;
                if (slot.panel != null && slot.panel.focusController.focusedElement == slot) continue;
                slot.SetValueWithoutNotify(clip);
            }
        }

        // Writes an assigned clip into the settings asset's clips array (undo-aware through the
        // SerializedObject; a fresh asset's array may still be empty, so it grows on demand),
        // then restarts the driver while it is playing — the running instance re-bakes its
        // sources only at creation.
        void AssignClip(int index, AudioClip clip)
        {
            var driver = (SpaceInstrumentDriver)Driver;
            if (driver?.settings == null) return;
            var settings = new SerializedObject(driver.settings);
            var clips = settings.FindProperty("clips");
            if (clips == null) return;
            while (clips.arraySize <= index) clips.InsertArrayElementAtIndex(clips.arraySize);
            clips.GetArrayElementAtIndex(index).objectReferenceValue = clip;
            settings.ApplyModifiedProperties();
            driver.Restart();
        }

        static float4 EnginePlayheads(SpaceEngine.Params engine) =>
            new float4(engine.points[0].position.value, engine.points[1].position.value,
                engine.points[2].position.value, engine.points[3].position.value);

        // An active playhead drag, written back into the settings (copy -> mutate -> assign).
        void WriteDrag(SpaceInstrumentDriver driver, SpaceInstrument.Params p)
        {
            if (driver.settings == null) return;
            var changed = false;

            if (m_Lanes[0].Dragging)
            {
                var point = p.engineA.points[m_Lanes[0].DragPoint];
                point.position.value = m_Lanes[0].DragX;
                point.cutoff.value = m_Lanes[0].DragCutoff;
                p.engineA.points[m_Lanes[0].DragPoint] = point;
                changed = true;
            }
            if (m_Lanes[1].Dragging)
            {
                var point = p.engineB.points[m_Lanes[1].DragPoint];
                point.position.value = m_Lanes[1].DragX;
                point.cutoff.value = m_Lanes[1].DragCutoff;
                p.engineB.points[m_Lanes[1].DragPoint] = point;
                changed = true;
            }
            if (m_Lanes[2].Dragging)
            {
                p.engineC.position.value = m_Lanes[2].DragX;
                p.engineC.cutoff.value = m_Lanes[2].DragCutoff;
                changed = true;
            }

            if (changed)
            {
                driver.settings.parameters = p;
                EditorUtility.SetDirty(driver.settings);
            }
        }
    }

    // The one-line registration the generic window uses to find SpaceEditor for a
    // SpaceInstrumentDriver. Runs once at editor load.
    static class SpaceEditorRegistration
    {
        [UnityEditor.InitializeOnLoadMethod]
        static void Register()
        {
            InstrumentEditorRegistry.Register<SpaceInstrumentDriver, SpaceEditor>();

            // The engine cards' header readouts: each card's title row shows its engine's
            // measured share of the audio block budget. The card's params field's path picks
            // the telemetry field (engineA -> cpuA, and so on), so one widget type serves all.
            // A, B and C also show their playing grain count.
            NodeCardBuilder.RegisterHeader(typeof(SpaceEngine.Params), (field, live) => new EngineCpuLabel(Key(field), live, CountPath(field)));
            NodeCardBuilder.RegisterHeader(typeof(SpaceVoice.Params), (field, live) => new EngineCpuLabel(Key(field), live, CountPath(field)));
            NodeCardBuilder.RegisterHeader(typeof(KarplusVoice.Params), (field, live) => new EngineCpuLabel(Key(field), live, CountPath(field)));
            NodeCardBuilder.RegisterHeader(typeof(SliceLayer.Params), (field, live) => new EngineCpuLabel(Key(field), live, CountPath(field)));

            // The spawn points' speed rows (engines A/B): the log slider plus the ♪ tune
            // button, which measures the source where the grains read and sets the speed
            // so the point plays a chosen C note.
            NodeCardBuilder.RegisterRow(typeof(SpaceEngine.Point), "speed", PointSpeedRow.Create);
        }

        // The card's params field (parameters.engineA, say) -> its telemetry CPU field's suffix.
        static string Key(SerializedProperty field)
        {
            var path = field.propertyPath;
            if (path.EndsWith("engineA")) return "A";
            if (path.EndsWith("engineB")) return "B";
            if (path.EndsWith("engineC")) return "C";
            if (path.EndsWith("engineD")) return "D";
            if (path.EndsWith("slicer")) return "S";
            return "";
        }

        // The engines that count grains (the granular ones — A, B and the voice C) get a live
        // grain count in their header; the pluck and the slicer have none.
        static string CountPath(SerializedProperty field)
        {
            var key = Key(field);
            return key == "A" || key == "B" || key == "C" ? "telemetry.engine" + key + ".grainCount" : null;
        }
    }
}
