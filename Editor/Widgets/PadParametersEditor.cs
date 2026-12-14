using System;
using System.Collections.Generic;
using Dffrnt.AudioKore.Generation;
using Dffrnt.AudioKore.Notes;
using Unity.Collections;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    public class PadParametersEditor : VisualElement
    {
        const int k_MaxHarmonics = 64;
        const string k_Custom = "Custom";

        static readonly HashSet<string> s_Hidden = new HashSet<string>
        {
            nameof(PadParameters.harmonics), nameof(PadParameters.profile), nameof(PadParameters.brightness), nameof(PadParameters.bandwidthCents), nameof(PadParameters.bandwidthScale), nameof(PadParameters.stretch), nameof(PadParameters.sampleRate),
            nameof(PadParameters.noiseLevel), nameof(PadParameters.noiseLowHz), nameof(PadParameters.noiseHighHz), nameof(PadParameters.noiseTilt),
            nameof(PadParameters.formantAmount), nameof(PadParameters.formantVowel), nameof(PadParameters.formantShift), nameof(PadParameters.formantSharpness)
        };

        readonly SerializedProperty m_Pad;
        readonly SerializedProperty m_Harmonics;
        readonly SerializedProperty m_Profile;
        readonly SerializedProperty m_Brightness;
        readonly Action m_OnChanged;

        BarEditor m_Bars;
        BandwidthEditor m_Bandwidth;
        PopupField<string> m_ProfilePicker;
        Slider m_BrightnessSlider;

        bool m_IsCustom;

        readonly System.Random m_Random = new System.Random();

        public PadParametersEditor(SerializedProperty pad, Action onChanged)
        {
            m_Pad = pad;
            m_OnChanged = onChanged;
            m_Harmonics = pad.FindPropertyRelative(nameof(PadParameters.harmonics));
            m_Profile = pad.FindPropertyRelative(nameof(PadParameters.profile));
            m_Brightness = pad.FindPropertyRelative(nameof(PadParameters.brightness));

            SyncSampleRate();
            SyncShapingDefaults();

            m_IsCustom = m_Harmonics.arraySize > 0 && !MatchesProfile();

            var actions = new VisualElement { style = { flexDirection = FlexDirection.Row, justifyContent = Justify.FlexEnd, marginBottom = 4f } };
            actions.Add(new Button(Mutate) { text = "Mutate", tooltip = "Nudge the sound settings by a small random amount. The chord, table size and seed stay fixed." });
            actions.Add(new Button(Scramble) { text = "Scramble", tooltip = "Replace the sound settings with fresh random ones. The chord, table size and seed stay fixed." });
            Add(actions);

            foreach (var child in Children(pad))
            {
                if (s_Hidden.Contains(child.name)) continue;
                Add(new PropertyField(child.Copy()));
            }

            Add(BuildHarmonicsSection());
            Add(BuildBandwidthSection());
            Add(BuildShapingSection("Noise", nameof(PadParameters.noiseLevel), "Level", nameof(PadParameters.noiseLowHz), "Low (Hz)", nameof(PadParameters.noiseHighHz), "High (Hz)", nameof(PadParameters.noiseTilt), "Tilt (dB/oct)"));
            Add(BuildShapingSection("Formant", nameof(PadParameters.formantAmount), "Amount", nameof(PadParameters.formantVowel), "Vowel (A E I O U)", nameof(PadParameters.formantShift), "Shift", nameof(PadParameters.formantSharpness), "Sharpness"));
        }

        // A titled section of plain fields (noise or formant). Any change refreshes the spectrum preview and the window.
        VisualElement BuildShapingSection(string title, params string[] fieldsAndLabels)
        {
            var container = new VisualElement { style = { marginTop = 6f } };
            container.Add(new Label(title) { style = { unityFontStyleAndWeight = FontStyle.Bold } });
            for (var i = 0; i + 1 < fieldsAndLabels.Length; i += 2)
            {
                var field = new PropertyField(m_Pad.FindPropertyRelative(fieldsAndLabels[i]), fieldsAndLabels[i + 1]);
                field.RegisterValueChangeCallback(_ => RefreshPreview());
                container.Add(field);
            }
            return container;
        }

        void RefreshPreview()
        {
            m_Bandwidth?.SetSource(ReadPad(), EffectiveHarmonics());
            m_OnChanged?.Invoke();
        }

        VisualElement BuildHarmonicsSection()
        {
            var container = new VisualElement { style = { marginTop = 6f } };
            container.Add(new Label("Harmonics") { style = { unityFontStyleAndWeight = FontStyle.Bold } });

            var choices = new List<string>();
            foreach (HarmonicProfile p in Enum.GetValues(typeof(HarmonicProfile))) choices.Add(p.ToString());
            choices.Add(k_Custom);

            var current = m_IsCustom ? k_Custom : ((HarmonicProfile)m_Profile.enumValueIndex).ToString();

            m_ProfilePicker = new PopupField<string>("Profile", choices, current);
            m_ProfilePicker.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue == k_Custom) return;
                if (Enum.TryParse<HarmonicProfile>(evt.newValue, out var picked)) SeedFromProfile(picked);
            });
            container.Add(m_ProfilePicker);

            m_BrightnessSlider = new Slider("Brightness", 0f, 1f) { showInputField = true, value = m_Brightness.floatValue };
            m_BrightnessSlider.RegisterValueChangedCallback(evt =>
            {
                Apply(() => m_Brightness.floatValue = evt.newValue);

                if (!m_IsCustom && Enum.TryParse<HarmonicProfile>(m_ProfilePicker.value, out var picked))
                {
                    var values = ProfileValues(picked, evt.newValue);
                    m_Bars.SetValues(values);
                    WriteHarmonics(values);
                    m_Bandwidth?.SetSource(ReadPad(), values);
                }
            });
            container.Add(m_BrightnessSlider);

            m_Bars = new BarEditor { LabelEvery = 4, HighlightIndex = 0 };
            m_Bars.SetValues(EffectiveHarmonics());
            m_Bars.changed += () =>
            {
                m_IsCustom = true;
                m_ProfilePicker.SetValueWithoutNotify(k_Custom);
                WriteHarmonics(m_Bars.Values);
                m_Bandwidth?.SetSource(ReadPad(), m_Bars.Values);
            };
            container.Add(m_Bars);

            return container;
        }

        VisualElement BuildBandwidthSection()
        {
            var container = new VisualElement { style = { marginTop = 6f } };
            container.Add(new Label("Bandwidth") { style = { unityFontStyleAndWeight = FontStyle.Bold } });

            m_Bandwidth = new BandwidthEditor();
            m_Bandwidth.SetSource(ReadPad(), EffectiveHarmonics());
            m_Bandwidth.changed += () =>
            {
                Apply(() =>
                {
                    m_Pad.FindPropertyRelative(nameof(PadParameters.bandwidthCents)).floatValue = m_Bandwidth.BandwidthCents;
                    m_Pad.FindPropertyRelative(nameof(PadParameters.bandwidthScale)).floatValue = m_Bandwidth.BandwidthScale;
                    m_Pad.FindPropertyRelative(nameof(PadParameters.stretch)).floatValue = m_Bandwidth.Stretch;
                });
            };
            container.Add(m_Bandwidth);

            return container;
        }

        // Nudges the sound settings (brightness, bandwidth, bandwidth scale, stretch, custom harmonics, noise and formant) by a small random amount.
        // The chord (root and notes), table size, harmonic count, sample rate and seed are left alone.
        void Mutate()
        {
            var brightness = Mathf.Clamp01(m_Brightness.floatValue + Spread(0.05f));
            var cents = Mathf.Clamp(m_Pad.FindPropertyRelative(nameof(PadParameters.bandwidthCents)).floatValue * Mathf.Pow(1.2f, Spread(1f)), 1f, 400f);
            var scale = Mathf.Clamp(m_Pad.FindPropertyRelative(nameof(PadParameters.bandwidthScale)).floatValue + Spread(0.1f), 0.5f, 3f);
            var stretch = Mathf.Clamp(m_Pad.FindPropertyRelative(nameof(PadParameters.stretch)).floatValue + Spread(0.03f), 0f, 0.6f);

            Apply(() =>
            {
                m_Brightness.floatValue = brightness;
                m_Pad.FindPropertyRelative(nameof(PadParameters.bandwidthCents)).floatValue = cents;
                m_Pad.FindPropertyRelative(nameof(PadParameters.bandwidthScale)).floatValue = scale;
                m_Pad.FindPropertyRelative(nameof(PadParameters.stretch)).floatValue = stretch;

                // Noise and formant: nudged only when they are on, so Mutate never switches them on by itself.
                if (Float(nameof(PadParameters.noiseLevel)) > 0f)
                {
                    SetFloat(nameof(PadParameters.noiseLevel), Mathf.Clamp(Float(nameof(PadParameters.noiseLevel)) + Spread(0.03f), 0.01f, 1f));
                    SetFloat(nameof(PadParameters.noiseLowHz), Mathf.Clamp(Float(nameof(PadParameters.noiseLowHz)) * Mathf.Pow(1.15f, Spread(1f)), PadShaping.MinNoiseHz, PadShaping.MaxNoiseHz));
                    SetFloat(nameof(PadParameters.noiseHighHz), Mathf.Clamp(Float(nameof(PadParameters.noiseHighHz)) * Mathf.Pow(1.15f, Spread(1f)), PadShaping.MinNoiseHz, PadShaping.MaxNoiseHz));
                    SetFloat(nameof(PadParameters.noiseTilt), Mathf.Clamp(Float(nameof(PadParameters.noiseTilt)) + Spread(1f), -PadShaping.MaxTilt, PadShaping.MaxTilt));
                }
                if (Float(nameof(PadParameters.formantAmount)) > 0f)
                {
                    SetFloat(nameof(PadParameters.formantAmount), Mathf.Clamp(Float(nameof(PadParameters.formantAmount)) + Spread(0.05f), 0.01f, 1f));
                    SetFloat(nameof(PadParameters.formantVowel), Mathf.Clamp(Float(nameof(PadParameters.formantVowel)) + Spread(0.2f), 0f, PadShaping.MaxVowel));
                    SetFloat(nameof(PadParameters.formantShift), Mathf.Clamp(Float(nameof(PadParameters.formantShift)) * Mathf.Pow(1.05f, Spread(1f)), 0.5f, 2f));
                    SetFloat(nameof(PadParameters.formantSharpness), Mathf.Clamp01(Float(nameof(PadParameters.formantSharpness)) + Spread(0.05f)));
                }
            });

            // Profile harmonics follow the new brightness; custom ones get each bar nudged by up to 15%.
            float[] values;
            if (!m_IsCustom && Enum.TryParse<HarmonicProfile>(m_ProfilePicker.value, out var picked))
            {
                values = ProfileValues(picked, brightness);
            }
            else
            {
                values = EffectiveHarmonics();
                for (var i = 0; i < values.Length; i++) values[i] = Mathf.Clamp01(values[i] * (1f + Spread(0.15f)));
            }

            m_BrightnessSlider.SetValueWithoutNotify(brightness);
            m_Bars.SetValues(values);
            WriteHarmonics(values);
            m_Bandwidth?.SetSource(ReadPad(), values);
        }

        // Replaces the sound settings with fresh random ones, for finding new sounds rather than refining one.
        // Usually picks a random harmonic profile; sometimes builds a custom harmonic shape from one instead.
        // Like Mutate, the chord (root and notes), table size, harmonic count, sample rate and seed are left alone.
        void Scramble()
        {
            var profiles = (HarmonicProfile[])Enum.GetValues(typeof(HarmonicProfile));
            var profile = profiles[m_Random.Next(profiles.Length)];
            var brightness = (float)m_Random.NextDouble();
            var cents = Mathf.Exp(Mathf.Lerp(Mathf.Log(3f), Mathf.Log(300f), (float)m_Random.NextDouble())); // even across the log range
            var scale = Mathf.Lerp(0.5f, 3f, (float)m_Random.NextDouble());
            var stretch = m_Random.NextDouble() < 0.6 ? 0f : Mathf.Lerp(0f, 0.6f, (float)m_Random.NextDouble()); // mostly harmonic

            var values = ProfileValues(profile, brightness);
            var custom = m_Random.NextDouble() < 0.3;
            if (custom)
            {
                // Custom shape: drop about a quarter of the bars and scale the rest at random, then bring the loudest back to 1.
                var peak = 0f;
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = m_Random.NextDouble() < 0.25 ? 0f : values[i] * Mathf.Lerp(0f, 1.5f, (float)m_Random.NextDouble());
                    peak = Mathf.Max(peak, values[i]);
                }
                if (peak > 0f)
                    for (var i = 0; i < values.Length; i++) values[i] = Mathf.Clamp01(values[i] / peak);
                else
                    values[0] = 1f;
            }

            Apply(() =>
            {
                m_Profile.enumValueIndex = (int)profile;
                m_Brightness.floatValue = brightness;
                m_Pad.FindPropertyRelative(nameof(PadParameters.bandwidthCents)).floatValue = cents;
                m_Pad.FindPropertyRelative(nameof(PadParameters.bandwidthScale)).floatValue = scale;
                m_Pad.FindPropertyRelative(nameof(PadParameters.stretch)).floatValue = stretch;

                // Noise and formant are each left off about half the time, so not every result is breathy or vocal.
                if (m_Random.NextDouble() < 0.5)
                {
                    SetFloat(nameof(PadParameters.noiseLevel), 0f);
                }
                else
                {
                    var low = Mathf.Exp(Mathf.Lerp(Mathf.Log(50f), Mathf.Log(2000f), (float)m_Random.NextDouble()));
                    SetFloat(nameof(PadParameters.noiseLevel), Mathf.Lerp(0.05f, 0.6f, (float)m_Random.NextDouble()));
                    SetFloat(nameof(PadParameters.noiseLowHz), low);
                    SetFloat(nameof(PadParameters.noiseHighHz), Mathf.Min(PadShaping.MaxNoiseHz, low * Mathf.Pow(2f, Mathf.Lerp(1f, 6f, (float)m_Random.NextDouble()))));
                    SetFloat(nameof(PadParameters.noiseTilt), Mathf.Lerp(-9f, 6f, (float)m_Random.NextDouble()));
                }
                if (m_Random.NextDouble() < 0.5)
                {
                    SetFloat(nameof(PadParameters.formantAmount), 0f);
                }
                else
                {
                    SetFloat(nameof(PadParameters.formantAmount), Mathf.Lerp(0.4f, 1f, (float)m_Random.NextDouble()));
                    SetFloat(nameof(PadParameters.formantVowel), (float)m_Random.NextDouble() * PadShaping.MaxVowel);
                    SetFloat(nameof(PadParameters.formantShift), Mathf.Lerp(0.7f, 1.6f, (float)m_Random.NextDouble()));
                    SetFloat(nameof(PadParameters.formantSharpness), Mathf.Lerp(0.2f, 0.9f, (float)m_Random.NextDouble()));
                }
            });

            m_IsCustom = custom;
            m_ProfilePicker.SetValueWithoutNotify(custom ? k_Custom : profile.ToString());
            m_BrightnessSlider.SetValueWithoutNotify(brightness);
            m_Bars.SetValues(values);
            WriteHarmonics(values);
            m_Bandwidth?.SetSource(ReadPad(), values);
        }

        float Float(string name) => m_Pad.FindPropertyRelative(name).floatValue;
        void SetFloat(string name, float value) => m_Pad.FindPropertyRelative(name).floatValue = value;

        // A random value between -amount and amount.
        float Spread(float amount) => ((float)m_Random.NextDouble() * 2f - 1f) * amount;

        void SeedFromProfile(HarmonicProfile picked)
        {
            var defaults = HarmonicProfiles.Defaults(picked);

            Apply(() =>
            {
                m_Profile.enumValueIndex = (int)picked;
                m_Brightness.floatValue = defaults.brightness;
                m_Pad.FindPropertyRelative(nameof(PadParameters.bandwidthCents)).floatValue = defaults.bandwidthCents;
                m_Pad.FindPropertyRelative(nameof(PadParameters.bandwidthScale)).floatValue = defaults.bandwidthScale;
                m_Pad.FindPropertyRelative(nameof(PadParameters.stretch)).floatValue = defaults.stretch;
            });

            var values = ProfileValues(picked, defaults.brightness);

            m_IsCustom = false;
            m_ProfilePicker.SetValueWithoutNotify(picked.ToString());
            m_BrightnessSlider.SetValueWithoutNotify(defaults.brightness);
            m_Bars.SetValues(values);
            WriteHarmonics(values);
            m_Bandwidth?.SetSource(ReadPad(), values);
        }

        void WriteHarmonics(float[] values)
        {
            Apply(() =>
            {
                m_Harmonics.arraySize = values.Length;
                for (var i = 0; i < values.Length; i++)
                    m_Harmonics.GetArrayElementAtIndex(i).floatValue = values[i];
            });
        }

        void SyncSampleRate()
        {
            var rate = UnityEngine.AudioSettings.GetConfiguration().sampleRate;
            if (rate <= 0) rate = 48000;

            var property = m_Pad.FindPropertyRelative(nameof(PadParameters.sampleRate));
            if (property == null || Mathf.Approximately(property.floatValue, rate)) return;

            m_Pad.serializedObject.Update();
            property.floatValue = rate;
            m_Pad.serializedObject.ApplyModifiedProperties();
        }

        // Pads saved before the noise and formant settings existed load them as zeros; give the ones where zero is not "off" sane values.
        void SyncShapingDefaults()
        {
            var defaults = PadParameters.Default;
            var high = m_Pad.FindPropertyRelative(nameof(PadParameters.noiseHighHz));
            var shift = m_Pad.FindPropertyRelative(nameof(PadParameters.formantShift));
            if (high == null || shift == null || (high.floatValue > 0f && shift.floatValue > 0f)) return;

            m_Pad.serializedObject.Update();
            if (high.floatValue <= 0f)
            {
                m_Pad.FindPropertyRelative(nameof(PadParameters.noiseLowHz)).floatValue = defaults.noiseLowHz;
                high.floatValue = defaults.noiseHighHz;
                m_Pad.FindPropertyRelative(nameof(PadParameters.noiseTilt)).floatValue = defaults.noiseTilt;
            }
            if (shift.floatValue <= 0f)
            {
                shift.floatValue = defaults.formantShift;
                m_Pad.FindPropertyRelative(nameof(PadParameters.formantSharpness)).floatValue = defaults.formantSharpness;
            }
            m_Pad.serializedObject.ApplyModifiedProperties();
        }

        void Apply(Action mutate)
        {
            m_Pad.serializedObject.Update();
            mutate();
            m_Pad.serializedObject.ApplyModifiedProperties();
            m_OnChanged?.Invoke();
        }

        static float[] ProfileValues(HarmonicProfile profile, float brightness)
        {
            var amplitudes = new NativeArray<float>(k_MaxHarmonics, Allocator.Temp);
            try
            {
                HarmonicProfiles.Fill(profile, brightness, amplitudes);
                var values = new float[k_MaxHarmonics];
                for (var i = 0; i < values.Length; i++) values[i] = amplitudes[i];
                return values;
            }
            finally
            {
                amplitudes.Dispose();
            }
        }

        bool MatchesProfile()
        {
            var profile = (HarmonicProfile)m_Profile.enumValueIndex;
            var brightness = m_Brightness.floatValue;
            var expected = ProfileValues(profile, brightness);

            if (m_Harmonics.arraySize != expected.Length) return false;

            for (var i = 0; i < expected.Length; i++)
                if (!Mathf.Approximately(m_Harmonics.GetArrayElementAtIndex(i).floatValue, expected[i])) return false;

            return true;
        }

        float[] EffectiveHarmonics()
        {
            if (m_Harmonics.arraySize > 0)
            {
                var values = new float[m_Harmonics.arraySize];
                for (var i = 0; i < values.Length; i++)
                    values[i] = m_Harmonics.GetArrayElementAtIndex(i).floatValue;
                return values;
            }

            var profile = (HarmonicProfile)m_Profile.enumValueIndex;
            var brightness = m_Brightness.floatValue;
            return ProfileValues(profile, brightness);
        }

        PadParameters ReadPad()
        {
            var chordProperty = m_Pad.FindPropertyRelative(nameof(PadParameters.chord));

            // Pre-chord serialised data has no chord field; fall back to the default root.
            var chord = chordProperty == null ? DefaultChord() : new Chord
            {
                active = (byte)chordProperty.FindPropertyRelative(nameof(Chord.active)).intValue,
                notes = chordProperty.FindPropertyRelative(nameof(Chord.notes)).longValue,
                velocity = chordProperty.FindPropertyRelative(nameof(Chord.velocity)).longValue
            };

            return new PadParameters
            {
                tableSize = m_Pad.FindPropertyRelative(nameof(PadParameters.tableSize)).intValue,
                chord = chord,
                sampleRate = m_Pad.FindPropertyRelative(nameof(PadParameters.sampleRate)).floatValue,
                harmonicCount = m_Pad.FindPropertyRelative(nameof(PadParameters.harmonicCount)).intValue,
                bandwidthCents = m_Pad.FindPropertyRelative(nameof(PadParameters.bandwidthCents)).floatValue,
                bandwidthScale = m_Pad.FindPropertyRelative(nameof(PadParameters.bandwidthScale)).floatValue,
                stretch = m_Pad.FindPropertyRelative(nameof(PadParameters.stretch)).floatValue,
                profile = (HarmonicProfile)m_Profile.enumValueIndex,
                brightness = m_Brightness.floatValue,
                seed = (uint)m_Pad.FindPropertyRelative(nameof(PadParameters.seed)).longValue,
                noiseLevel = Float(nameof(PadParameters.noiseLevel)),
                noiseLowHz = Float(nameof(PadParameters.noiseLowHz)),
                noiseHighHz = Float(nameof(PadParameters.noiseHighHz)),
                noiseTilt = Float(nameof(PadParameters.noiseTilt)),
                formantAmount = Float(nameof(PadParameters.formantAmount)),
                formantVowel = Float(nameof(PadParameters.formantVowel)),
                formantShift = Float(nameof(PadParameters.formantShift)),
                formantSharpness = Float(nameof(PadParameters.formantSharpness))
            };
        }

        static Chord DefaultChord()
        {
            var chord = new Chord();
            chord.Set(0, 48, 100); // C3
            return chord;
        }

        static IEnumerable<SerializedProperty> Children(SerializedProperty property)
        {
            var iterator = property.Copy();
            var end = iterator.GetEndProperty();
            iterator.NextVisible(true);

            while (!SerializedProperty.EqualContents(iterator, end))
            {
                yield return iterator.Copy();
                if (!iterator.NextVisible(false)) break;
            }
        }
    }
}
