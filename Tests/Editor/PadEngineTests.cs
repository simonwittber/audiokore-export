using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Generation;
using Dffrnt.AudioKore.Notes;
using Dffrnt.AudioKore.Space;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Tests
{
    // Coverage for the pad engine (engine F): the inline PADSynth bake matches the job-based
    // PadGenerator (both fed the same harmonic table), the loop length snaps to a power of two,
    // an empty chord or a silent table bakes silence, identical tones make the crossfade a
    // no-op while different tones morph, a chord or tone change retriggers the bake, chord
    // changes attack and release voices through the envelope, rapid changes steal, and the
    // transpose shifts the baked chord's playback pitch.
    public class PadEngineTests
    {
        const int SampleRate = 48000;

        static Chord Chord(params int[] notes)
        {
            var chord = new Chord();
            for (var i = 0; i < notes.Length; i++) chord.Set(i, notes[i], 100);
            return chord;
        }

        // A tone whose table is seeded from the profile (the table is the sound's truth; the
        // profile is only the seed).
        static PadTone Tone(HarmonicProfile profile = HarmonicProfile.Warm, int seed = 12345)
        {
            var tone = new PadTone
            {
                profile = profile,
                brightness = 0.4f,
                harmonics = HarmonicTable.FromProfile(profile, 0.4f),
                bandwidthCents = 60f,
                bandwidthScale = 1f,
                seed = seed
            };
            return tone;
        }

        static PadEngine.Params EngineParams(Chord chord, int tableSize = 1 << 14)
        {
            var p = PadEngine.Params.Default;
            p.chord = chord;
            p.tableSize = tableSize;
            p.toneA = Tone();
            p.toneB = Tone(HarmonicProfile.Bell, 777);
            // A fast envelope, so the tests' short windows hear the sustained level, and a
            // transparent filter.
            p.envelope = new Adsr.Params { attackSeconds = 0.01f, decaySeconds = 0.05f, sustainLevel = 1f, releaseSeconds = 0.3f, curve = 0f };
            p.cutoff = new Sweep { value = 20000f, rate = 1f, type = SpaceLfoType.Sin };
            p.resonanceQ = 0.5f;
            return p;
        }

        static PadEngine BuildEngine(in PadEngine.Params p)
        {
            var memory = new AudioMemory(1 << 20, Allocator.Persistent);
            var engine = new PadEngine(SampleRate, ref memory, p);
            memory.Seal();
            engine.Bind(memory);
            return engine;
        }

        // One block's walk: the engine's block setup, then the per-sample pass. By ref: the
        // engine is a stateful struct (its bake bookkeeping and voice states are fields), so a
        // by-value copy would bake and play into the copy, leaving the caller's engine silent.
        static void RunBlock(ref PadEngine engine, int frames, float bpm = 120f)
        {
            engine.OnNewBlock(bpm);
            for (var i = 0; i < frames; i++) engine.Next(out _, out _);
        }

        static double RmsOver(ref PadEngine engine, int frames)
        {
            double sum = 0;
            for (var i = 0; i < frames; i++)
            {
                engine.Next(out var l, out _);
                sum += l * l;
            }
            return math.sqrt(sum / frames);
        }

        [Test]
        public void InlineBakeMatchesPadGenerator()
        {
            // The same tone and chord through both bakes: the engine's inline path (managed
            // here, Burst on the audio thread) and the job-based generator fed the same
            // harmonic table as custom harmonics. Same model, same seed, so the tables match
            // to float rounding.
            var chord = Chord(48, 55, 64); // C3, G3, E4
            var tone = Tone();
            tone.customHarmonics = true; // the table is the truth: the generator gets the same bars
            const int tableSize = 1 << 13;

            var harmonics = new float[HarmonicTable.Capacity];
            for (var i = 0; i < HarmonicTable.Capacity; i++) harmonics[i] = tone.harmonics[i];

            var parameters = new PadParameters
            {
                tableSize = tableSize,
                chord = chord,
                sampleRate = SampleRate,
                harmonicCount = HarmonicTable.Capacity,
                bandwidthCents = tone.bandwidthCents,
                bandwidthScale = tone.bandwidthScale,
                stretch = tone.stretch,
                harmonics = harmonics,
                seed = (uint)tone.seed
            };
            var expected = new NativeArray<float>(tableSize, Allocator.Persistent);
            try
            {
                PadGenerator.Generate(parameters, expected);

                var actual = new NativeArray<float>(tableSize, Allocator.Persistent);
                var amplitudes = new NativeArray<float>(PadSynthBake.MaxHarmonics, Allocator.Persistent);
                var harmonicsA = new NativeArray<float>(tableSize / 2, Allocator.Persistent);
                var spectrum = new NativeArray<float>(tableSize / 2, Allocator.Persistent);
                var real = new NativeArray<float>(tableSize, Allocator.Persistent);
                var imaginary = new NativeArray<float>(tableSize, Allocator.Persistent);
                var twiddles = new NativeArray<float>(tableSize, Allocator.Persistent);
                try
                {
                    var baked = PadSynthBake.Generate(tone, chord, SampleRate, tableSize,
                        actual, amplitudes, harmonicsA, spectrum, real, imaginary, twiddles);

                    Assert.IsTrue(baked, "the bake should produce a non-silent table for a filled chord");

                    var worst = 0f;
                    for (var i = 0; i < tableSize; i++)
                        worst = math.max(worst, math.abs(actual[i] - expected[i]));
                    Assert.Less(worst, 1e-3f, $"the inline bake drifted from PadGenerator (worst {worst})");
                }
                finally
                {
                    actual.Dispose();
                    amplitudes.Dispose();
                    harmonicsA.Dispose();
                    spectrum.Dispose();
                    real.Dispose();
                    imaginary.Dispose();
                    twiddles.Dispose();
                }
            }
            finally { expected.Dispose(); }
        }

        [Test]
        public void ProfileBakeMatchesPadGenerator()
        {
            // The profile path (customHarmonics off): the engine's bake and the job-based
            // generator derive the same stack from the same profile and brightness.
            var chord = Chord(48, 55, 64);
            var tone = Tone(HarmonicProfile.Organ);
            const int tableSize = 1 << 13;

            var parameters = new PadParameters
            {
                tableSize = tableSize,
                chord = chord,
                sampleRate = SampleRate,
                harmonicCount = HarmonicTable.Capacity,
                bandwidthCents = tone.bandwidthCents,
                bandwidthScale = tone.bandwidthScale,
                stretch = tone.stretch,
                profile = tone.profile,
                brightness = tone.brightness,
                seed = (uint)tone.seed
            };
            var expected = new NativeArray<float>(tableSize, Allocator.Persistent);
            try
            {
                PadGenerator.Generate(parameters, expected);

                var actual = new NativeArray<float>(tableSize, Allocator.Persistent);
                var amplitudes = new NativeArray<float>(PadSynthBake.MaxHarmonics, Allocator.Persistent);
                var harmonicsA = new NativeArray<float>(tableSize / 2, Allocator.Persistent);
                var spectrum = new NativeArray<float>(tableSize / 2, Allocator.Persistent);
                var real = new NativeArray<float>(tableSize, Allocator.Persistent);
                var imaginary = new NativeArray<float>(tableSize, Allocator.Persistent);
                var twiddles = new NativeArray<float>(tableSize, Allocator.Persistent);
                try
                {
                    var baked = PadSynthBake.Generate(tone, chord, SampleRate, tableSize,
                        actual, amplitudes, harmonicsA, spectrum, real, imaginary, twiddles);

                    Assert.IsTrue(baked, "the bake should produce a non-silent table for a filled chord");

                    var worst = 0f;
                    for (var i = 0; i < tableSize; i++)
                        worst = math.max(worst, math.abs(actual[i] - expected[i]));
                    Assert.Less(worst, 1e-3f, $"the inline bake drifted from PadGenerator (worst {worst})");
                }
                finally
                {
                    actual.Dispose();
                    amplitudes.Dispose();
                    harmonicsA.Dispose();
                    spectrum.Dispose();
                    real.Dispose();
                    imaginary.Dispose();
                    twiddles.Dispose();
                }
            }
            finally { expected.Dispose(); }
        }

        [TestCase(3, PadEngine.MinTableSize)]
        [TestCase(100000, 1 << 16)]
        [TestCase(PadEngine.MaxTableSize + 12345, PadEngine.MaxTableSize)]
        [TestCase(1 << 14, 1 << 14)]
        public void TableSizeSnapsDownToAPowerOfTwo(int requested, int expected)
        {
            var engine = BuildEngine(EngineParams(Chord(48), tableSize: requested));
            try { Assert.AreEqual(expected, engine.RequestedLength); }
            finally { engine.Dispose(); }
        }

        [Test]
        public void EmptyChordBakesSilence()
        {
            var engine = BuildEngine(EngineParams(new Chord()));
            try
            {
                RunBlock(ref engine, 512);
                for (var i = 0; i < 1000; i++)
                {
                    engine.Next(out var l, out var r);
                    Assert.AreEqual(0f, l, $"left should be silent at sample {i}");
                    Assert.AreEqual(0f, r, $"right should be silent at sample {i}");
                }
            }
            finally { engine.Dispose(); }
        }

        [Test]
        public void SilentTableBakesSilence()
        {
            var p = EngineParams(Chord(48));
            var silent = new PadTone { customHarmonics = true }; // the table is the truth, every bar zero
            p.toneA = silent;
            p.toneB = silent;
            var engine = BuildEngine(p);
            try
            {
                RunBlock(ref engine, 512);
                engine.Next(out var l, out var r);
                Assert.AreEqual(0f, l, "a table with no harmonics is silence");
                Assert.AreEqual(0f, r, "a table with no harmonics is silence");
            }
            finally { engine.Dispose(); }
        }

        [Test]
        public void DefaultEngineSounds()
        {
            var engine = BuildEngine(EngineParams(Chord(48)));
            try
            {
                RunBlock(ref engine, 512);
                var rms = RmsOver(ref engine, SampleRate / 4);
                Assert.Greater(rms, 0.01f, "the pad engine should sound after its first bake");
            }
            finally { engine.Dispose(); }
        }

        [Test]
        public void IdenticalTonesMakeTheCrossfadeANoop()
        {
            // Both tones the same: the crossfade blends a table with itself, so every morph
            // position renders the same waveform — scaled by the equal-power gains (identical
            // sources add coherently, so the centre sits up to ~3 dB over the endpoints).
            // Captured from fresh engines (same chord, same tone, so the same deterministic
            // tables, each voice starting at phase zero), the windows must match sample for
            // sample: the endpoints exactly, the middle proportionally.
            var chord = Chord(48, 55);
            var tone = Tone(HarmonicProfile.Bright);
            var p = EngineParams(chord);
            p.toneA = tone;
            p.toneB = tone;

            var fades = new[] { 0f, 0.37f, 1f };
            var windows = new float[fades.Length][];
            for (var w = 0; w < fades.Length; w++)
            {
                var engine = BuildEngine(p);
                try
                {
                    engine.p.crossfade = new Sweep { value = fades[w], rate = 0.1f, type = SpaceLfoType.Sin };
                    RunBlock(ref engine, 512); // bakes, then attacks the voice from phase zero

                    var window = new float[512];
                    for (var i = 0; i < 512; i++)
                    {
                        engine.Next(out var l, out _);
                        window[i] = l;
                    }
                    windows[w] = window;
                }
                finally { engine.Dispose(); }
            }

            // The endpoints are one table at full gain: identical.
            for (var i = 0; i < 512; i++)
                Assert.AreEqual(windows[0][i], windows[2][i], 1e-4f, $"left diverged between the endpoints, sample {i}");

            // The middle is the same waveform under the equal-power gain of the identical pair.
            var t = fades[1];
            var equalPowerGain = math.sqrt(1f - t) + math.sqrt(t);
            for (var i = 0; i < 512; i++)
                Assert.AreEqual(equalPowerGain * windows[0][i], windows[1][i], 1e-3f, $"left diverged at crossfade {t}, sample {i}");
        }

        [Test]
        public void DifferentTonesMorph()
        {
            var engine = BuildEngine(EngineParams(Chord(48)));
            try
            {
                RunBlock(ref engine, 512);

                engine.p.crossfade = new Sweep { value = 0f, rate = 0.1f, type = SpaceLfoType.Sin };
                var rmsA = RmsOver(ref engine, SampleRate / 8);

                engine.p.crossfade = new Sweep { value = 1f, rate = 0.1f, type = SpaceLfoType.Sin };
                var rmsB = RmsOver(ref engine, SampleRate / 8);

                Assert.AreNotEqual(rmsA, rmsB, "tone A and tone B should sound different");
            }
            finally { engine.Dispose(); }
        }

        [Test]
        public void ChordOrToneChangeRebakes()
        {
            var engine = BuildEngine(EngineParams(Chord(48)));
            try
            {
                RunBlock(ref engine, 512);
                Assert.AreEqual(1, engine.telemetry.bakeCount, "the first block bakes once");
                Assert.AreEqual(1 << 14, engine.telemetry.tableLength);

                RunBlock(ref engine, 512);
                Assert.AreEqual(1, engine.telemetry.bakeCount, "an unchanged block must not rebake");

                // A chord change rebakes — one block late, by design: the hash keys on the live
                // chord, which the per-sample walk updates, so the change lands on the block
                // after the walk picks it up.
                engine.p.chord = Chord(50, 57);
                RunBlock(ref engine, 512); // the walk picks the new chord up (the setup ran before it)
                Assert.AreEqual(1, engine.telemetry.bakeCount, "the change lands one block late, by design");

                RunBlock(ref engine, 512); // this block's setup sees the new chord and bakes
                Assert.AreEqual(2, engine.telemetry.bakeCount, "the next block after the change bakes");

                // So does a tone change — a drawn bar flips the harmonics to custom.
                var tone = engine.p.toneA;
                tone.customHarmonics = true;
                tone.harmonics[3] = 0.5f;
                engine.p.toneA = tone;
                RunBlock(ref engine, 512);
                Assert.AreEqual(3, engine.telemetry.bakeCount, "a tone change should retrigger the bake");

                // The profile and brightness are live sound parameters: a brightness drag alone
                // rebakes (the bake tilts the derived stack with it).
                var bright = engine.p.toneB;
                bright.brightness = 0.95f;
                engine.p.toneB = bright;
                RunBlock(ref engine, 512);
                Assert.AreEqual(4, engine.telemetry.bakeCount, "a brightness change should retrigger the bake");
            }
            finally { engine.Dispose(); }
        }

        [Test]
        public void BrightnessShapesTheSound()
        {
            // The brightness is live while the harmonics are not custom: the same profile at a
            // different tilt bakes a different stack, so the sound moves with the slider.
            var p = EngineParams(Chord(48));
            var engine = BuildEngine(p);
            try
            {
                RunBlock(ref engine, 512);
                var quiet = RmsOver(ref engine, SampleRate / 8);

                var bright = engine.p.toneA;
                bright.brightness = 1f;
                engine.p.toneA = bright;
                RunBlock(ref engine, 512);
                var loud = RmsOver(ref engine, SampleRate / 8);

                Assert.AreNotEqual(quiet, loud, "the brightness should shape the harmonic stack");
            }
            finally { engine.Dispose(); }
        }

        [Test]
        public void ChordChangeAttacksAndReleasesVoices()
        {
            // The envelope gives the smooth movement: a change attacks the new chord while the
            // old one releases, so two voices overlap briefly, then only the new one sounds.
            var p = EngineParams(Chord(48));
            p.envelope = new Adsr.Params { attackSeconds = 0.1f, decaySeconds = 0f, sustainLevel = 1f, releaseSeconds = 0.2f, curve = 0f };
            var engine = BuildEngine(p);
            try
            {
                RunBlock(ref engine, 512); // the first chord attacks

                // Into the attack: one voice, rising.
                RunBlock(ref engine, 512);
                var early = RmsOver(ref engine, 480); // 10 ms into the 100 ms attack
                Assert.AreEqual(1, engine.telemetry.activeVoices, "the first chord is one voice");
                Assert.Less(early, 0.2f, "the attack should still be rising 10 ms in");

                // Past the attack: settled at the sustain.
                RunBlock(ref engine, SampleRate / 4);
                var held = RmsOver(ref engine, SampleRate / 8);
                Assert.Greater(held, 0.05f, "a sustained voice sounds");

                // A chord change: the walk picks the new chord up one block, then the next
                // block's setup bakes and the voices overlap — the new one attacks while the
                // old releases.
                engine.p.chord = Chord(55);
                RunBlock(ref engine, 512); // catch-up: the walk picks the new chord up
                RunBlock(ref engine, 512); // bake + spawn
                Assert.AreEqual(2, engine.telemetry.activeVoices, "the new voice attacks while the old releases");

                // After the release has run its course, only the new chord's voice sounds.
                RunBlock(ref engine, (int)(0.3f * SampleRate) + 512);
                Assert.AreEqual(1, engine.telemetry.activeVoices, "the released voice frees once its envelope is done");
                Assert.Greater(RmsOver(ref engine, 480), 0.02f, "the new chord still sounds");
            }
            finally { engine.Dispose(); }
        }

        [Test]
        public void RapidChangesStealVoices()
        {
            // A change every block outruns the release: the pool caps the overlap, and the
            // round-robin slot's voice is stolen (its tables are about to be overwritten).
            var engine = BuildEngine(EngineParams(Chord(48)));
            try
            {
                RunBlock(ref engine, 512);
                for (var change = 0; change < 6; change++)
                {
                    engine.p.chord = Chord(49 + change); // six distinct chords (the first bake is the seventh)
                    RunBlock(ref engine, 512); // catch-up: the walk picks the new chord up
                    RunBlock(ref engine, 512); // bake (stealing when the pool is full)
                    Assert.LessOrEqual(engine.telemetry.activeVoices, PadEngine.Voices, "the pool caps the overlap");
                }
                Assert.AreEqual(7, engine.telemetry.bakeCount, "every change bakes, stolen or not");
            }
            finally { engine.Dispose(); }
        }

        [Test]
        public void TransposeShiftsThePlaybackPitch()
        {
            // A sine-profile bake of one note is a pure sine at the note's frequency; an octave
            // of transpose doubles the zero-crossing rate.
            var p = EngineParams(Chord(60)); // C4
            p.tableSize = 1 << 13;
            p.toneA = Tone(HarmonicProfile.Sine);
            p.toneB = Tone(HarmonicProfile.Sine);

            var crossings = new float[2];
            for (var run = 0; run < 2; run++)
            {
                p.transpose = run * 12;
                var engine = BuildEngine(p);
                try
                {
                    RunBlock(ref engine, 512);
                    var count = 0;
                    var previous = 0f;
                    for (var i = 0; i < 8192; i++)
                    {
                        engine.Next(out var l, out _);
                        if (i > 0 && previous <= 0f && l > 0f) count++;
                        previous = l;
                    }
                    crossings[run] = count;
                }
                finally { engine.Dispose(); }
            }

            // C4 is ~261.6 Hz: ~28 crossings in 8192 samples at 48 kHz, ~56 an octave up.
            Assert.AreEqual(crossings[0] * 2f, crossings[1], 4f,
                $"an octave of transpose should double the crossings (got {crossings[0]} -> {crossings[1]})");
        }

        [Test]
        public void ChordLfoDrivesRebakes()
        {
            // Two filled slots, dwell 1: each clock step moves the chord, and each new chord
            // bakes. At 120 bpm on quarters a step is 0.5 s, so two seconds bring at least two.
            var p = EngineParams(Chord(48));
            p.tableSize = 1 << 12;
            p.chordLfo = ChordLfo.Params.Default;
            p.chordLfo.dwellSteps = 1;
            p.chordLfo.fadeSteps = 0;
            p.chordLfo.transpose = 0;
            p.chordLfo.chord1 = Chord(48);
            p.chordLfo.chord2 = Chord(53);

            var engine = BuildEngine(p);
            try
            {
                RunBlock(ref engine, 512);
                for (var block = 0; block < 100; block++) // ~2 s at 512-frame blocks
                    RunBlock(ref engine, 512);
                Assert.GreaterOrEqual(engine.telemetry.bakeCount, 3,
                    "the chord LFO's chord changes should retrigger bakes");
            }
            finally { engine.Dispose(); }
        }
    }
}
