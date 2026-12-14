using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Notes;
using Dffrnt.AudioKore.Space;
using Dffrnt.AudioKore.Sources;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine.Audio;
using UnityEngine.TestTools;

namespace Dffrnt.AudioKore.Tests
{
    // Coverage for the Space instrument and its engines: the grain engine starts grains, a closed
    // gate lets sounding grains play out to silence, and a point with nothing enabled starts
    // nothing; plus the arpeggiator, the voice and Karplus engines, the reverb beep, the
    // instrument-level mix/duck/fade/solo behaviour, settings migration and the UI card.
    public class SpaceTests
    {
        const int SampleRate = 48000;
        const float StepsPerSecond = 8f; // a sixteenth note at 120 bpm

        AudioMemory m_Memory;
        NativeArray<float> m_Source;

        [SetUp]
        public void SetUp()
        {
            m_Memory = new AudioMemory(SampleRate * 8, Allocator.Persistent);
            var length = SampleRate / 2; // 0.5 s
            m_Source = new NativeArray<float>(length, Allocator.Persistent);
            var random = new System.Random(1234);
            for (var i = 0; i < length; i++) m_Source[i] = 0.3f * (float)(random.NextDouble() * 2.0 - 1.0);
        }

        [TearDown]
        public void TearDown()
        {
            m_Memory.Dispose();
            m_Source.Dispose();
        }

        static SampleSource Source(NativeArray<float> buffer) => new SampleSource(buffer, default, 0, buffer.Length);

        static SpaceEngine BuildEngine(in SpaceEngine.Params p)
        {
            var memory = new AudioMemory(SampleRate * 8, Allocator.Persistent);
            var engine = new SpaceEngine(SampleRate, ref memory, p);
            memory.Seal();
            engine.Bind(memory);
            return engine;
        }

        [Test]
        public void EngineSpawnsGrains()
        {
            var engine = BuildEngine(SpaceEngine.Params.Default);
            try
            {
                var src = Source(m_Source);
                for (var i = 0; i < SampleRate; i++)
                    engine.Next(src, StepsPerSecond, 120f, out _, out _);

                Assert.Greater(engine.telemetry.grainCount, 0, "the engine should have grains sounding after a second of running");
            }
            finally { engine.Dispose(); }
        }

        [Test]
        public void GateStopsNewGrains()
        {
            var engine = BuildEngine(SpaceEngine.Params.Default);
            try
            {
                var src = Source(m_Source);

                // Run a while open so grains fill in.
                for (var i = 0; i < SampleRate / 2; i++)
                    engine.Next(src, StepsPerSecond, 120f, out _, out _);
                Assert.Greater(engine.telemetry.grainCount, 0, "grains should be sounding while the gate is open");

                // Close the gate: no new grains start, and the sounding grains play out.
                engine.p.gateClosed = true;
                for (var i = 0; i < SampleRate; i++) // a second: every default 120 ms grain has ended
                    engine.Next(src, StepsPerSecond, 120f, out _, out _);

                Assert.AreEqual(0, engine.telemetry.grainCount, "a closed gate lets the sounding grains play out to silence");
            }
            finally { engine.Dispose(); }
        }

        [Test]
        public void NoiseLayerSoundsOnASilentSource()
        {
            // A silent source: only the noise layer can produce output.
            var silent = new NativeArray<float>(m_Source.Length, Allocator.Persistent);
            try
            {
                var src = Source(silent);

                // noise = 0 on every point: a silent source stays silent.
                var clean = BuildEngine(SpaceEngine.Params.Default);
                clean.p.points.p0.noise = 0f; clean.p.points.p1.noise = 0f; clean.p.points.p2.noise = 0f; clean.p.points.p3.noise = 0f;
                var levelClean = 0f;
                for (var i = 0; i < SampleRate / 2; i++)
                {
                    clean.Next(src, StepsPerSecond, 120f, out var l, out var r);
                    levelClean += math.abs(l) + math.abs(r);
                }
                clean.Dispose();
                Assert.AreEqual(0f, levelClean, 1e-6f, "with no noise, a silent source stays silent");

                // noise = 1 on every point: the continuous noise layer sounds on a silent source.
                var noisy = BuildEngine(SpaceEngine.Params.Default);
                noisy.p.points.p0.noise = 1f; noisy.p.points.p1.noise = 1f; noisy.p.points.p2.noise = 1f; noisy.p.points.p3.noise = 1f;
                var levelNoisy = 0f;
                for (var i = 0; i < SampleRate / 2; i++)
                {
                    noisy.Next(src, StepsPerSecond, 120f, out var l, out var r);
                    levelNoisy += math.abs(l) + math.abs(r);
                }
                noisy.Dispose();
                Assert.Greater(levelNoisy, 0f, "with the noise layers up, a silent source still sounds");
            }
            finally { silent.Dispose(); }
        }

        [Test]
        public void EnginePointAmplitudeScalesItsGrains()
        {
            // One enabled point, so every grain carries its amplitude: a quarter amplitude is
            // about a quarter as loud. Both engines run the same deterministic random sequence,
            // so the two clouds spawn identical grains.
            var loud = SpaceEngine.Params.Default;
            loud.points.p1.enabled = false;
            loud.points.p2.enabled = false;
            loud.points.p3.enabled = false;
            var quiet = loud;
            quiet.points.p0.amplitude = 0.25f;

            var loudLevel = 0f;
            var quietLevel = 0f;
            var la = BuildEngine(loud);
            var qa = BuildEngine(quiet);
            try
            {
                var src = Source(m_Source);
                for (var i = 0; i < SampleRate / 2; i++)
                {
                    la.Next(src, StepsPerSecond, 120f, out var ll, out var lr);
                    qa.Next(src, StepsPerSecond, 120f, out var ql, out var qr);
                    loudLevel += math.abs(ll) + math.abs(lr);
                    quietLevel += math.abs(ql) + math.abs(qr);
                }
            }
            finally { la.Dispose(); qa.Dispose(); }

            Assert.Greater(loudLevel, 1e-3f, "the point's grains sound");
            Assert.That(quietLevel, Is.EqualTo(loudLevel * 0.25f).Within(0.2f * loudLevel),
                "a quarter point amplitude is about a quarter as loud");
        }

        [Test]
        public void EngineVectorMixCrossfadesTheFourPoints()
        {
            // Every enabled point keeps spawning at its overlap; the vector pad only weights the
            // points' sums (a constant-power mix). With only point 1 audible: the pad at its
            // corner is full level, at the centre half (the corner's energy share of an even
            // four-point mix), at the opposite corner silent.
            var p = SpaceEngine.Params.Default;
            p.points.p1.amplitude = 0f;
            p.points.p2.amplitude = 0f;
            p.points.p3.amplitude = 0f;

            var corner = p; corner.vectorX = 0f; corner.vectorY = 0f;
            var centre = p; centre.vectorX = 0.5f; centre.vectorY = 0.5f;
            var opposite = p; opposite.vectorX = 1f; opposite.vectorY = 1f;

            // The weights themselves: corners pick one point; the mix is energy-normalized
            // (power 1), so the centre splits it evenly at half weight each.
            var wCorner = SpaceEngine.VectorWeights(0f, 0f);
            Assert.AreEqual(1f, wCorner.x, "the bottom-left corner weights point 1 alone");
            Assert.AreEqual(0f, wCorner.w, "the bottom-left corner leaves point 4 out");
            var wOpposite = SpaceEngine.VectorWeights(1f, 1f);
            Assert.AreEqual(1f, wOpposite.w, "the top-right corner weights point 4 alone");
            var wCentre = SpaceEngine.VectorWeights(0.5f, 0.5f);
            Assert.AreEqual(0.5f, wCentre.x, "the centre gives each point half weight");
            Assert.That(wCentre.x * wCentre.x + wCentre.y * wCentre.y + wCentre.z * wCentre.z + wCentre.w * wCentre.w,
                Is.EqualTo(1f).Within(1e-5f), "the mix's power is normalized to 1");
            var wOff = SpaceEngine.VectorWeights(0.3f, 0.7f);
            Assert.That(wOff.x * wOff.x + wOff.y * wOff.y + wOff.z * wOff.z + wOff.w * wOff.w,
                Is.EqualTo(1f).Within(1e-5f), "the mix's power stays normalized off the axes too");

            var cornerLevel = 0f;
            var centreLevel = 0f;
            var oppositeLevel = 0f;
            var ca = BuildEngine(corner);
            var ce = BuildEngine(centre);
            var op = BuildEngine(opposite);
            try
            {
                var src = Source(m_Source);
                for (var i = 0; i < SampleRate / 2; i++)
                {
                    ca.Next(src, StepsPerSecond, 120f, out var cl, out var cr);
                    ce.Next(src, StepsPerSecond, 120f, out var tl, out var tr);
                    op.Next(src, StepsPerSecond, 120f, out var ol, out var or);
                    cornerLevel += math.abs(cl) + math.abs(cr);
                    centreLevel += math.abs(tl) + math.abs(tr);
                    oppositeLevel += math.abs(ol) + math.abs(or);
                }
            }
            finally { ca.Dispose(); ce.Dispose(); op.Dispose(); }

            Assert.Greater(cornerLevel, 1e-3f, "the point's corner plays it at full level");
            Assert.That(centreLevel, Is.EqualTo(cornerLevel * 0.5f).Within(0.1f * cornerLevel),
                "the centre gives the corner's point half weight (the cloud is identical, so the ratio is exact)");
            Assert.AreEqual(0f, oppositeLevel, 1e-6f, "the opposite corner leaves the point with no weight");
        }

        [Test]
        public void EngineMaxOverlapFillsThePool()
        {
            // The overlap ceiling: 2048 grains sounding per point — a cloud of ~8100 grains — runs
            // without dropped spawns. The grains are shortened to 125 ms so the spawn rate lands
            // exactly on the engine's MaxGrainsPerSecond clamp (2048 / 0.125 s) and the pool fills
            // in an eighth of a second: the cloud is the same size a one-second grain's would be,
            // it just gets there eight times sooner, so the ceiling's cost is paid in 0.4 s of
            // audio instead of two.
            var p = SpaceEngine.Params.Default;
            p.overlap = SpaceEngine.MaxOverlap;
            p.lengthMs = 125f;
            var engine = BuildEngine(p);
            try
            {
                var src = Source(m_Source);
                for (var i = 0; i < SampleRate * 2 / 5; i++) // 0.4 s: the pool filled at 0.125 s
                    engine.Next(src, StepsPerSecond, 120f, out _, out _);

                Assert.Greater(engine.telemetry.peakGrains, 5000f, "the cloud reaches several thousand grains");
                Assert.AreEqual(0, engine.telemetry.droppedSpawns, "the pool holds the cloud without drops");
            }
            finally { engine.Dispose(); }
        }

        [Test]
        public void EngineOverlapKeepsTheCloudAcrossSpeed()
        {
            // Overlap is the density dial: slowing the pitch stretches every grain's life but
            // proportionally slows its point's spawn rate, so the sounding cloud stays at the
            // set overlap instead of ballooning (the old grains-per-step count grew it by 1/speed).
            var p = SpaceEngine.Params.Default;
            p.overlap = 24f;
            p.lengthMs = 250f;
            p.lengthSpreadOctaves = 0f;

            float Cloud(float speed, int seconds)
            {
                p.speed = speed;
                var engine = BuildEngine(p);
                try
                {
                    var src = Source(m_Source);
                    for (var i = 0; i < seconds * SampleRate; i++)
                        engine.Next(src, StepsPerSecond, 120f, out _, out _);
                    return engine.telemetry.grainCount;
                }
                finally { engine.Dispose(); }
            }

            // Steady state takes about a grain's life; a few lives later the reading is settled
            // (the fast engine's life is 0.25 s, the slow one's a full second).
            var fast = Cloud(1f, 2);
            var slow = Cloud(0.25f, 4);

            Assert.Greater(fast, 24f, "the cloud reaches its overlap");
            Assert.That(slow, Is.EqualTo(fast).Within(0.5f * fast),
                $"the sounding cloud is speed-invariant (speed 1: {fast:0}, speed 0.25: {slow:0})");
        }

        [Test]
        public void NoiseIsPerPoint()
        {
            var silent = new NativeArray<float>(m_Source.Length, Allocator.Persistent);
            try
            {
                var src = Source(silent);

                // Only point 0 is enabled, its noise layer is at full level: on a silent source it must sound.
                var on = BuildEngine(SpaceEngine.Params.Default);
                on.p.points.p0.noise = 1f;
                on.p.points.p1.enabled = false;
                on.p.points.p2.enabled = false;
                on.p.points.p3.enabled = false;
                var levelOn = 0f;
                for (var i = 0; i < SampleRate / 2; i++)
                {
                    on.Next(src, StepsPerSecond, 120f, out var l, out var r);
                    levelOn += math.abs(l) + math.abs(r);
                }
                on.Dispose();
                Assert.Greater(levelOn, 0f, "an enabled point with noise sounds on a silent source");

                // The same point with noise 0: the silent source stays silent.
                var off = BuildEngine(SpaceEngine.Params.Default);
                off.p.points.p0.noise = 0f;
                off.p.points.p1.enabled = false;
                off.p.points.p2.enabled = false;
                off.p.points.p3.enabled = false;
                var levelOff = 0f;
                for (var i = 0; i < SampleRate / 2; i++)
                {
                    off.Next(src, StepsPerSecond, 120f, out var l, out var r);
                    levelOff += math.abs(l) + math.abs(r);
                }
                off.Dispose();
                Assert.AreEqual(0f, levelOff, 1e-6f, "an enabled point without noise is silent on a silent source");

                // A disabled point with its noise layer up: the noise is muted with the grains —
                // the point plays nothing at all.
                var muted = BuildEngine(SpaceEngine.Params.Default);
                muted.p.points.p0.noise = 1f;
                muted.p.points.p0.enabled = false;
                muted.p.points.p1.enabled = false;
                muted.p.points.p2.enabled = false;
                muted.p.points.p3.enabled = false;
                var levelMuted = 0f;
                for (var i = 0; i < SampleRate / 2; i++)
                {
                    muted.Next(src, StepsPerSecond, 120f, out var l, out var r);
                    levelMuted += math.abs(l) + math.abs(r);
                }
                muted.Dispose();
                Assert.AreEqual(0f, levelMuted, 1e-6f, "a disabled point's noise layer is muted with its grains");
            }
            finally { silent.Dispose(); }
        }

        // The zero-crossing rate of a render (the mono sum): a measure of the output's frequency.
        static float Zcr(SpaceEngine engine, in SampleSource src, int samples, int skip)
        {
            var zeroCrossings = 0;
            var previous = 0f;
            var counted = 0;
            for (var i = 0; i < samples; i++)
            {
                engine.Next(src, StepsPerSecond, 120f, out var l, out var r);
                var v = (l + r) * 0.5f;
                if (i >= skip)
                {
                    if (v * previous < 0f) zeroCrossings++;
                    previous = v;
                    counted++;
                }
            }
            return (float)zeroCrossings / counted;
        }

        [Test]
        public void ChordLfoPitchesNewGrains()
        {
            // A sine source: a grain plays the source at its speed, so an octave-up chord doubles
            // the output frequency. (White noise would be blind to this: time-compressed noise
            // is statistically identical to the original.)
            var length = m_Source.Length;
            var sine = new NativeArray<float>(length, Allocator.Persistent);
            for (var i = 0; i < length; i++) sine[i] = 0.3f * math.sin(2f * math.PI * 440f * i / SampleRate);
            var src = Source(sine);

            // Both engines are identical except the chord LFO's first slot: note 72 is one octave
            // above the C reference (note 60), so its pitch multiplier is 2.0.
            var p = SpaceEngine.Params.Default;
            var withChord = p;
            withChord.chordLfo.chord1.Set(0, 72, 127);

            var plain = BuildEngine(p);
            var pitched = BuildEngine(withChord);
            try
            {
                const int samples = SampleRate;
                const int skip = SampleRate / 8; // let the cloud build up
                var flat = Zcr(plain, src, samples, skip);
                var sharp = Zcr(pitched, src, samples, skip);

                Assert.Greater(sharp, 1.5f * flat,
                    "a chord one octave up should double the grains' output frequency");
            }
            finally { plain.Dispose(); pitched.Dispose(); sine.Dispose(); }
        }

        // The mean |sample| of a render (the mono sum): the output's level.
        static float Level(SpaceEngine engine, in SampleSource src, int samples, int skip)
        {
            var sum = 0f;
            var n = 0;
            for (var i = 0; i < samples; i++)
            {
                engine.Next(src, StepsPerSecond, 120f, out var l, out var r);
                if (i >= skip)
                {
                    sum += math.abs((l + r) * 0.5f);
                    n++;
                }
            }
            return sum / n;
        }

        [Test]
        public void ChordLfoNoteHelpers()
        {
            var chord = default(Chord);
            chord.Set(0, 60, 100); // C4, the bottom
            chord.Set(1, 67, 100); // G4, the top
            Assert.AreEqual(67, ChordLfo.TopNote(chord));
            Assert.AreEqual(60, ChordLfo.BottomNote(chord));
            Assert.AreEqual(440f * math.pow(2f, -2f / 12f), ChordLfo.NoteHz(67), 0.01f);
            Assert.AreEqual(0f, ChordLfo.NoteHz(-1), "an invalid note has no frequency");
            Assert.AreEqual(1f, ChordLfo.PitchOf(-1), "an invalid note keeps the speed");
        }

        [Test]
        public void ChordModeTopPitchesGrains()
        {
            // A sine source: a Top-mode point plays its grains at the chord's top note. Note 72 is one
            // octave above the C reference, so the output frequency doubles. Only point 0 sounds
            // (the other two are off), so its mode is what plays.
            var length = m_Source.Length;
            var sine = new NativeArray<float>(length, Allocator.Persistent);
            for (var i = 0; i < length; i++) sine[i] = 0.3f * math.sin(2f * math.PI * 440f * i / SampleRate);
            var src = Source(sine);

            var p = SpaceEngine.Params.Default;
            var top = p;
            for (var i = 1; i < SpaceEngine.Points.Count; i++)
            {
                var point = top.points[i];
                point.enabled = false;
                top.points[i] = point;
            }
            var point0 = top.points[0];
            point0.noteMode = SpaceEngine.SpaceNoteMode.Top;
            top.points[0] = point0;
            top.chordLfo.chord1.Set(0, 72, 127); // C5: one octave above the C reference

            var plain = BuildEngine(p);
            var pitched = BuildEngine(top);
            try
            {
                const int samples = SampleRate;
                const int skip = SampleRate / 8; // let the cloud build up
                var plainZcr = Zcr(plain, src, samples, skip);
                var pitchedZcr = Zcr(pitched, src, samples, skip);

                Assert.Greater(pitchedZcr, 1.5f * plainZcr,
                    $"an octave-up top note should roughly double the output frequency (plain {plainZcr:0.0000}, top {pitchedZcr:0.0000})");
            }
            finally { plain.Dispose(); pitched.Dispose(); sine.Dispose(); }
        }

        // A sine source with only the given point enabled (so its settings are what play).
        (SpaceEngine engine, NativeArray<float> sine) SinePointEngine(in SpaceEngine.Params p, int point)
        {
            var length = m_Source.Length;
            var sine = new NativeArray<float>(length, Allocator.Persistent);
            for (var i = 0; i < length; i++) sine[i] = 0.3f * math.sin(2f * math.PI * 440f * i / SampleRate);
            var q = p;
            for (var i = 0; i < SpaceEngine.Points.Count; i++)
            {
                var pt = q.points[i];
                pt.enabled = i == point;
                q.points[i] = pt;
            }
            return (BuildEngine(q), sine);
        }

        [Test]
        public void PointSpeedModifier()
        {
            // A 440 Hz sine source: a point's speed modifier scales the output's frequency, so 8x
            // roughly octuples the zero-crossing rate and 0.125x divides it by eight.
            var p = SpaceEngine.Params.Default;

            var fast = p;
            var fast0 = fast.points[0];
            fast0.speed = 8f; // 8x
            fast.points[0] = fast0;
            var (fastEngine, fastSine) = SinePointEngine(fast, 0);

            var slow = p;
            var slow0 = slow.points[0];
            slow0.speed = 0.125f; // 0.125x
            slow.points[0] = slow0;
            var (slowEngine, slowSine) = SinePointEngine(slow, 0);

            var (plainEngine, plainSine) = SinePointEngine(p, 0);
            try
            {
                const int samples = SampleRate;
                const int skip = SampleRate / 8; // let the cloud build up
                var plainZcr = Zcr(plainEngine, Source(plainSine), samples, skip);
                var fastZcr = Zcr(fastEngine, Source(fastSine), samples, skip);
                var slowZcr = Zcr(slowEngine, Source(slowSine), samples, skip);

                Assert.Greater(fastZcr, 6f * plainZcr,
                    $"an 8x point should roughly octuple the output frequency (plain {plainZcr:0.0000}, 8x {fastZcr:0.0000})");
                Assert.Less(slowZcr, plainZcr / 6f,
                    $"a 0.125x point should divide the output frequency by eight (plain {plainZcr:0.0000}, 0.125x {slowZcr:0.0000})");
            }
            finally
            {
                fastEngine.Dispose(); slowEngine.Dispose(); plainEngine.Dispose();
                fastSine.Dispose(); slowSine.Dispose(); plainSine.Dispose();
            }
        }

        [Test]
        public void PointCutoffFollowsChord()
        {
            // A 440 Hz sine source. Every point tracks the chord, whose top is C4 (261.6 Hz), so the
            // filters cut the 440 off; the open engine (default 8 kHz cutoffs) lets it through.
            var length = m_Source.Length;
            var sine = new NativeArray<float>(length, Allocator.Persistent);
            for (var i = 0; i < length; i++) sine[i] = 0.3f * math.sin(2f * math.PI * 440f * i / SampleRate);
            var src = Source(sine);

            var p = SpaceEngine.Params.Default;
            var tracking = p;
            tracking.chordLfo.chord1.Set(0, 60, 127); // C4 = 261.6 Hz
            for (var i = 0; i < SpaceEngine.Points.Count; i++)
            {
                var point = tracking.points[i];
                point.autoCutoffMode = SpaceEngine.SpaceAutoCutoffMode.Highest;
                point.cutoff.value = 0f; // the set cutoff contributes nothing: the note alone sets it
                tracking.points[i] = point;
            }

            var open = BuildEngine(p);
            var tracked = BuildEngine(tracking);
            try
            {
                const int samples = SampleRate;
                const int skip = SampleRate / 8; // let the cloud build up
                var openLevel = Level(open, src, samples, skip);
                var trackedLevel = Level(tracked, src, samples, skip);

                Assert.Less(trackedLevel, 0.6f * openLevel,
                    "a 261 Hz cutoff should attenuate the 440 Hz source");
            }
            finally { open.Dispose(); tracked.Dispose(); sine.Dispose(); }
        }

        [Test]
        public void PointCutoffFollowsChordScalesWithSpeed()
        {
            // The tracked cutoff is the point's set cutoff *plus* the chord's note frequency times
            // the point's grain speed — the note is added, not substituted — so with the set cutoff
            // at 1 kHz the same chord (top C5 = 523 Hz) tracks 1262 Hz at 0.5x, 1523 Hz at 1x and
            // 2047 Hz at 2x. (A rendered-level comparison cannot see this: the speed scales the
            // sounding note and the tracked cutoff by the same amount.) The telemetry publishes
            // the applied cutoffs.
            var p = SpaceEngine.Params.Default;
            p.chordLfo.chord1.Set(0, 72, 127); // C5
            for (var i = 0; i < SpaceEngine.Points.Count; i++)
            {
                var point = p.points[i];
                point.autoCutoffMode = SpaceEngine.SpaceAutoCutoffMode.Highest;
                p.points[i] = point;
            }

            var c5 = 440f * math.pow(2f, 3f / 12f); // 523.25 Hz
            const float set = 1000f;
            foreach (var (speed, expected) in new[]
            {
                (0.5f, set + c5 * 0.5f),
                (1f, set + c5),
                (2f, set + c5 * 2f)
            })
            {
                var q = p;
                var point0 = q.points[0];
                point0.speed = speed;
                point0.cutoff.value = set;
                q.points[0] = point0;

                var engine = BuildEngine(q);
                try
                {
                    var src = Source(m_Source);
                    for (var i = 0; i < 128; i++)
                        engine.Next(src, StepsPerSecond, 120f, out _, out _);

                    Assert.AreEqual(expected, engine.telemetry.points.p0.cutoff, 0.01f,
                        $"a {speed} point with a {set} Hz cutoff tracking a C5 chord should cut at {expected:F1} Hz");
                }
                finally { engine.Dispose(); }
            }
        }

        [Test]
        public void AutoCutoffTracksTheChordWithoutShiftingPitch()
        {
            // noteMode None (the default): the grains play at the base speed — but with an auto
            // cutoff mode the filter still tracks the chord. A 440 Hz sine through a cutoff
            // tracking C4 (261.6 Hz) is attenuated (the cutoff changed) while its zero-crossing
            // rate stays 440 Hz (the pitch did not).
            var length = m_Source.Length;
            var sine = new NativeArray<float>(length, Allocator.Persistent);
            for (var i = 0; i < length; i++) sine[i] = 0.3f * math.sin(2f * math.PI * 440f * i / SampleRate);
            var src = Source(sine);

            var p = SpaceEngine.Params.Default;
            p.chordLfo.chord1.Set(0, 60, 127); // C4 = 261.6 Hz
            for (var i = 0; i < SpaceEngine.Points.Count; i++)
            {
                var point = p.points[i];
                point.noteMode = SpaceEngine.SpaceNoteMode.None;
                point.autoCutoffMode = SpaceEngine.SpaceAutoCutoffMode.Highest;
                point.cutoff.value = 0f; // the set cutoff contributes nothing: the note alone sets it
                p.points[i] = point;
            }

            var engine = BuildEngine(p);
            try
            {
                const int samples = SampleRate;
                const int skip = SampleRate / 8; // let the cloud build up
                var trackedZcr = Zcr(engine, src, samples, skip);
                var trackedLevel = Level(engine, src, samples, skip);
                engine.Dispose();

                var open = SpaceEngine.Params.Default;
                var openEngine = BuildEngine(open);
                var openZcr = Zcr(openEngine, src, samples, skip);
                var openLevel = Level(openEngine, src, samples, skip);
                openEngine.Dispose();

                Assert.Less(trackedLevel, 0.6f * openLevel,
                    $"a 261 Hz auto cutoff should attenuate the 440 Hz source (tracked {trackedLevel:0.000}, open {openLevel:0.000})");
                Assert.That(trackedZcr, Is.EqualTo(openZcr).Within(0.1f * openZcr),
                    $"the pitch must not move when only the cutoff tracks the chord (tracked {trackedZcr:0.0000}, open {openZcr:0.0000})");
            }
            finally { sine.Dispose(); }
        }

        [Test]
        public void NoEnabledPointsStartNoGrains()
        {
            var p = SpaceEngine.Params.Default;
            for (var i = 0; i < SpaceEngine.Points.Count; i++)
            {
                var point = p.points[i];
                point.enabled = false;
                p.points[i] = point;
            }

            var engine = BuildEngine(p);
            try
            {
                var src = Source(m_Source);
                for (var i = 0; i < SampleRate; i++)
                    engine.Next(src, StepsPerSecond, 120f, out _, out _);

                Assert.AreEqual(0, engine.telemetry.grainCount, "with no enabled points the engine starts no grains");
            }
            finally { engine.Dispose(); }
        }

        [Test]
        public void PositionLfoKeepsMovingAfterLongRun()
        {
            // The LFO phases used to be floats that grow without bound; once a float got large
            // enough, adding the per-sample increment rounded back to the same value and the LFO
            // silently stopped (roughly 2^24 samples in — ~350 s at 48 kHz — whatever the rate).
            // The phases are now wrapped doubles, so the sweep must still be fully
            // oscillating after a long run. A fast rate (8 cycles/step = 64 Hz) makes any
            // stalling obvious quickly, so this test renders 6 s.
            var p = SpaceEngine.Params.Default;
            for (var i = 0; i < SpaceEngine.Points.Count; i++)
            {
                var point = p.points[i];
                point.enabled = false; // no grains: this is a phase test, not a render test
                if (i == 0)
                {
                    point.position = new Sweep { value = 0.5f, depth = 0.5f, rate = 8f, type = SpaceLfoType.Sin }; // 8 cycles/step: a fast sweep makes any stalling obvious
                }
                p.points[i] = point;
            }

            var engine = BuildEngine(p);
            try
            {
                var src = Source(m_Source);
                const int totalSeconds = 6;
                const int windowSeconds = 1; // the last second: a float phase froze long before
                var min = float.MaxValue;
                var max = float.MinValue;
                for (var s = 0; s < totalSeconds * SampleRate; s++)
                {
                    engine.Next(src, StepsPerSecond, 120f, out _, out _);
                    if (s < (totalSeconds - windowSeconds) * SampleRate) continue;
                    var x = engine.telemetry.points.p0.position;
                    if (x < min) min = x;
                    if (x > max) max = x;
                }

                Assert.Greater(max - min, 0.3f,
                    "the position LFO must still be oscillating 6 s in at 8 cycles/step (the phases are wrapped doubles, so a long run never stalls them)");
            }
            finally { engine.Dispose(); }
        }

        // ---- Arpeggiator ----

        static Arpeggiator BuildArp(in Arpeggiator.Params p)
        {
            var arp = new Arpeggiator(SampleRate, p);
            arp.OnNewBlock(120f);
            return arp;
        }

        static Chord ThreeNoteChord()
        {
            var chord = default(Chord);
            chord.Set(0, 60, 127); // C4
            chord.Set(1, 64, 127); // E4
            chord.Set(2, 67, 127); // G4
            return chord;
        }

        [Test]
        public void ArpeggiatorWalksChordForward()
        {
            var arp = BuildArp(Arpeggiator.Params.Default);
            var chord = ThreeNoteChord();

            var notes = new int[6];
            for (var i = 0; i < 6; i++)
            {
                var r = arp.OnStep(chord, 480.0);
                Assert.IsTrue(r.trigger, "a filled chord triggers a note every step");
                notes[i] = r.note;
            }

            Assert.AreEqual(60, notes[0]);
            Assert.AreEqual(64, notes[1]);
            Assert.AreEqual(67, notes[2]);
            Assert.AreEqual(60, notes[3], "forward wraps back to the bottom");
        }

        [Test]
        public void ArpeggiatorOctavesSpanAboveAndBelow()
        {
            // With octaves = 1 the note set is the chord repeated one octave below and one
            // above: octave first, lowest to highest, the chord's own order within each
            // octave. A forward walk sweeps the whole span and wraps back to the bottom.
            var p = Arpeggiator.Params.Default;
            p.octaves = 1;
            var arp = BuildArp(p);
            var chord = ThreeNoteChord();

            var expected = new[] { 48, 52, 55, 60, 64, 67, 72, 76, 79, 48 };
            for (var i = 0; i < expected.Length; i++)
            {
                var r = arp.OnStep(chord, 480.0);
                Assert.IsTrue(r.trigger, "the expanded set still triggers every step");
                Assert.AreEqual(expected[i], r.note,
                    $"step {i}: the walk covers one octave below and above the chord");
            }

            // octaves = 0 is the chord as charted (the default, unchanged behavior).
            var plain = BuildArp(Arpeggiator.Params.Default);
            Assert.AreEqual(60, plain.OnStep(chord, 480.0).note, "octaves = 0 plays the chord as charted");
            Assert.AreEqual(64, plain.OnStep(chord, 480.0).note);
        }

        [Test]
        public void ArpeggiatorOctavesReverseWalksTheSpanDown()
        {
            // A reverse walk starts at the top of the span (the chord an octave up) and
            // descends through the chord as charted into the octave below.
            var p = Arpeggiator.Params.Default;
            p.octaves = 1;
            p.direction = StepDirection.Reverse;
            var arp = BuildArp(p);
            var chord = ThreeNoteChord();

            var expected = new[] { 79, 76, 72, 67, 64, 60, 55, 52, 48, 79 };
            for (var i = 0; i < expected.Length; i++)
                Assert.AreEqual(expected[i], arp.OnStep(chord, 480.0).note,
                    $"step {i}: the reverse walk descends the whole span");
        }

        [Test]
        public void ArpeggiatorOctavesTransposeAndClampStillApply()
        {
            // The transpose rides on top of the octave span, and the result stays clamped to
            // the MIDI range.
            var p = Arpeggiator.Params.Default;
            p.octaves = 1;
            p.transpose = 12;
            var arp = BuildArp(p);
            var chord = ThreeNoteChord();

            Assert.AreEqual(60, arp.OnStep(chord, 480.0).note, "the octave below the chord with +12 is the chord itself");
            Assert.AreEqual(64, arp.OnStep(chord, 480.0).note);
            arp.OnStep(chord, 480.0); // 55 + 12
            arp.OnStep(chord, 480.0); // 60 + 12
            arp.OnStep(chord, 480.0); // 64 + 12
            arp.OnStep(chord, 480.0); // 67 + 12
            Assert.AreEqual(84, arp.OnStep(chord, 480.0).note, "the octave above with +12 rides on top");

            p.transpose = -12;
            var low = BuildArp(p);
            Assert.AreEqual(36, low.OnStep(chord, 480.0).note, "the octave below with -12 reaches down");
        }

        [Test]
        public void ArpeggiatorDirections()
        {
            var chord = ThreeNoteChord();

            var reverse = Arpeggiator.Params.Default;
            reverse.direction = StepDirection.Reverse;
            var r = BuildArp(reverse);
            Assert.AreEqual(67, r.OnStep(chord, 480.0).note, "reverse starts at the top");
            Assert.AreEqual(64, r.OnStep(chord, 480.0).note);
            Assert.AreEqual(60, r.OnStep(chord, 480.0).note);
            Assert.AreEqual(67, r.OnStep(chord, 480.0).note, "reverse wraps back to the top");

            var ping = Arpeggiator.Params.Default;
            ping.direction = StepDirection.PingPong;
            var p = BuildArp(ping);
            var seq = new int[6];
            for (var i = 0; i < 6; i++) seq[i] = p.OnStep(chord, 480.0).note;
            Assert.AreEqual(60, seq[0]);
            Assert.AreEqual(64, seq[1]);
            Assert.AreEqual(67, seq[2]);
            Assert.AreEqual(64, seq[3], "ping-pong turns back at the top");
            Assert.AreEqual(60, seq[4]);
            Assert.AreEqual(64, seq[5], "ping-pong turns back at the bottom");
        }

        [Test]
        public void ArpeggiatorVelocityAndDuration()
        {
            var arp = BuildArp(Arpeggiator.Params.Default);
            var r = arp.OnStep(ThreeNoteChord(), 480.0);
            Assert.AreEqual(360, r.durationSamples, "the default pattern (G.00) gates each 16th at 3/4 of the step");
            Assert.AreEqual(127f / 255f, r.velocity, 0.001f, "the note's level is the arp's velocity times the chord's note velocity");
        }

        [Test]
        public void ArpeggiatorTransposeShiftsNotes()
        {
            var p = Arpeggiator.Params.Default;
            p.transpose = 7;
            var arp = BuildArp(p);
            var chord = ThreeNoteChord();

            Assert.AreEqual(67, arp.OnStep(chord, 480.0).note, "a +7 transpose shifts the first note up a fifth");
            Assert.AreEqual(71, arp.OnStep(chord, 480.0).note);
            Assert.AreEqual(74, arp.OnStep(chord, 480.0).note);

            arp.p.transpose = -60;
            Assert.AreEqual(0, arp.OnStep(chord, 480.0).note, "the transpose is clamped to the MIDI range");
        }

        [Test]
        public void ArpeggiatorBypassAndEmptyChord()
        {
            var p = Arpeggiator.Params.Default;
            p.bypass = true;
            var arp = BuildArp(p);
            Assert.IsFalse(arp.OnStep(ThreeNoteChord(), 480.0).trigger, "a bypassed arp triggers nothing");

            arp.p.bypass = false;
            Assert.IsFalse(arp.OnStep(default(Chord), 480.0).trigger, "an empty chord triggers nothing");
        }

        [Test]
        public void ArpeggiatorGatePatternG00PlaysGatedSixteenths()
        {
            // G.00 (1 beat): a hit on every 16th, each for three quarters of the step; the note
            // stream walks the chord one note per hit and the pattern wraps every four steps.
            var p = Arpeggiator.Params.Default;
            p.gate = ArpGateSequence.G00;
            var arp = BuildArp(p);
            var chord = ThreeNoteChord();

            var expected = new[] { 60, 64, 67, 60, 64 };
            for (var i = 0; i < 5; i++)
            {
                var r = arp.OnStep(chord, 480.0);
                Assert.IsTrue(r.trigger, $"step {i} sounds");
                Assert.AreEqual(expected[i], r.note, $"step {i} walks the chord");
                Assert.AreEqual(360, r.durationSamples, $"step {i}'s note lasts 3/4 of the step");
            }
        }

        [Test]
        public void ArpeggiatorGatePatternG01LoopsAtItsOwnLength()
        {
            // G.01 (1 beat): dotted-eighth hits on cells 0 and 2, rests between; the pattern
            // wraps every four steps, so the fifth step replays cell 0.
            var p = Arpeggiator.Params.Default;
            p.gate = ArpGateSequence.G01;
            var arp = BuildArp(p);
            var chord = ThreeNoteChord();

            var r0 = arp.OnStep(chord, 480.0);
            Assert.IsTrue(r0.trigger);
            Assert.AreEqual(720, r0.durationSamples, "the hit lasts 1.5 steps");

            Assert.IsFalse(arp.OnStep(chord, 480.0).trigger, "cell 1 rests");
            arp.OnStep(chord, 480.0); // cell 2 sounds
            Assert.IsFalse(arp.OnStep(chord, 480.0).trigger, "cell 3 rests");

            var r4 = arp.OnStep(chord, 480.0);
            Assert.IsTrue(r4.trigger, "the pattern wrapped to cell 0");
            Assert.AreEqual(720, r4.durationSamples);
        }

        [Test]
        public void ArpeggiatorGatePatternG11RestsBetweenHits()
        {
            // G.11 (1 beat): a 1.75-step hit on cell 0, a rest on cell 1, short hits on cells 2
            // and 3. A rest triggers nothing while the grid and the pattern advance, and the
            // note cursor waits — every hit is at the arp's full velocity (the card's bars are
            // all the same ink; its white pill marks the pattern's length, not softer notes).
            var p = Arpeggiator.Params.Default;
            p.gate = ArpGateSequence.G11;
            var arp = BuildArp(p);
            var chord = ThreeNoteChord();

            var full = arp.OnStep(chord, 480.0);
            Assert.AreEqual(127f / 255f, full.velocity, 0.001f, "a hit triggers at the arp's velocity");
            Assert.AreEqual(840, full.durationSamples, "cell 0's bar is 1.75 steps long");

            Assert.IsFalse(arp.OnStep(chord, 480.0).trigger, "cell 1 rests");
            var short1 = arp.OnStep(chord, 480.0);
            Assert.IsTrue(short1.trigger);
            Assert.AreEqual(127f / 255f, short1.velocity, 0.001f, "cell 2's hit is at full velocity too");
            Assert.AreEqual(360, short1.durationSamples, "cell 2's bar is 0.75 steps long");
        }

        [Test]
        public void ArpeggiatorFourBeatPatternUsesTheHighCells()
        {
            // G.44 (4 beats): 2-step hits on cells 0, 4, 7, 10 and 13, rests elsewhere — the
            // pattern's cells past 8 live in the second packed word, and the 16-cell loop only
            // wraps after four beats of steps.
            var p = Arpeggiator.Params.Default;
            p.gate = ArpGateSequence.G44;
            var arp = BuildArp(p);
            var chord = ThreeNoteChord();

            var gates = new[] { 2f, 0f, 0f, 0f, 2f, 0f, 0f, 2f, 0f, 0f, 2f, 0f, 0f, 2f, 0f, 0f, 2f };
            for (var i = 0; i < gates.Length; i++)
            {
                var r = arp.OnStep(chord, 480.0);
                Assert.AreEqual(gates[i] > 0f, r.trigger, $"step {i} {(gates[i] > 0f ? "sounds" : "rests")}");
                if (gates[i] > 0f)
                    Assert.AreEqual((int)(480.0 * gates[i]), r.durationSamples, $"step {i}'s bar is {gates[i]} steps long");
            }
        }

        [Test]
        public void ArpeggiatorGatePatternLengthsComeFromTheKorgCard()
        {
            // G.02 is 3/4 of a beat long (3 cells), so it wraps a step earlier than the 1-beat
            // patterns: its long note replays on step 3, not step 4.
            var p = Arpeggiator.Params.Default;
            p.gate = ArpGateSequence.G02;
            var arp = BuildArp(p);
            var chord = ThreeNoteChord();

            var r0 = arp.OnStep(chord, 480.0);
            Assert.AreEqual(1200, r0.durationSamples, "the 2.5-cell hit lasts 2.5 steps");
            Assert.IsFalse(arp.OnStep(chord, 480.0).trigger, "cell 1 rests");
            Assert.IsFalse(arp.OnStep(chord, 480.0).trigger, "cell 2 rests");

            var r3 = arp.OnStep(chord, 480.0);
            Assert.IsTrue(r3.trigger, "the 3-cell pattern wrapped on step 3");
            Assert.AreEqual(1200, r3.durationSamples);
        }

        // ---- SpaceVoice ----

        static SpaceVoice BuildVoice(in SpaceVoice.Params p)
        {
            var memory = new AudioMemory(SampleRate * 8, Allocator.Persistent);
            var voice = new SpaceVoice(SampleRate, ref memory, p);
            memory.Seal();
            voice.Bind(memory);
            return voice;
        }

        // The zero-crossing rate of a render (the mono sum): a measure of the output's frequency.
        static float VoiceZcr(SpaceVoice voice, in SampleSource src, int samples, int skip)
        {
            var zeroCrossings = 0;
            var previous = 0f;
            var counted = 0;
            for (var i = 0; i < samples; i++)
            {
                voice.Next(src, out var l, out var r);
                var v = (l + r) * 0.5f;
                if (i >= skip)
                {
                    if (v * previous < 0f) zeroCrossings++;
                    previous = v;
                    counted++;
                }
            }
            return (float)zeroCrossings / counted;
        }

        [Test]
        public void VoiceNoteOnStartsGrain()
        {
            var voice = BuildVoice(SpaceVoice.Params.Default);
            try
            {
                var src = Source(m_Source);
                voice.NoteOn(60, 1f, SampleRate / 4);
                voice.Next(src, out _, out _);
                Assert.AreEqual(1, voice.telemetry.grainCount, "a triggered note starts a grain");

                for (var i = 0; i < 3 * SampleRate / 4; i++) // three quarters: the quarter-second window is long gone
                    voice.Next(src, out _, out _);
                Assert.AreEqual(0, voice.telemetry.grainCount, "a grain's window plays out to silence");
            }
            finally { voice.Dispose(); }
        }

        [Test]
        public void VoiceLongGateTilesGrainsUntilTheGateCloses()
        {
            // A four-beat gate with one-beat grain windows: the voice holds the note by tiling
            // it with overlapping grains (two or more sound through the sustain), and when the
            // gate closes the record retires and the in-flight tiles play their windows out.
            var voice = BuildVoice(SpaceVoice.Params.Default);
            try
            {
                var src = Source(m_Source);
                var beat = SampleRate / 2; // 120 BPM
                voice.NoteOn(60, 1f, 4 * beat, beat);

                for (var i = 0; i < 3 * beat / 2; i++) voice.Next(src, out _, out _); // mid-sustain
                Assert.GreaterOrEqual(voice.telemetry.grainCount, 2, "the sustain is tiled with overlapping grains");
                Assert.GreaterOrEqual(voice.telemetry.heldNotes, 1, "the long gate is a held note");

                for (var i = 0; i < 5 * beat; i++) voice.Next(src, out _, out _); // past the gate and its tail
                Assert.AreEqual(0, voice.telemetry.grainCount, "the gate's end retires the note");
                Assert.AreEqual(0, voice.telemetry.heldNotes, "the held note is retired with its gate");
            }
            finally { voice.Dispose(); }
        }

        [Test]
        public void VoiceShortGateStaysASingleGrain()
        {
            // A gate within the grain period is the plain one-grain note — no held record, no tiling.
            var voice = BuildVoice(SpaceVoice.Params.Default);
            try
            {
                var src = Source(m_Source);
                voice.NoteOn(60, 1f, SampleRate / 4, SampleRate / 2);
                for (var i = 0; i < SampleRate / 8; i++) voice.Next(src, out _, out _);
                Assert.AreEqual(1, voice.telemetry.grainCount, "a short gate is one grain");
                Assert.AreEqual(0, voice.telemetry.heldNotes);
            }
            finally { voice.Dispose(); }
        }

        [Test]
        public void VoiceLengthScaleSizesTheTilesNotTheGate()
        {
            // A four-beat gate with Length at 2: the tiles are two beats long (half as many
            // repeats), but the note still stops where the charted bar ends — four beats, not
            // eight. The length scale never moves a gate's close. (The source is long enough
            // for the two-beat windows: a grain's window clamps to the source's length.)
            var p = SpaceVoice.Params.Default;
            p.lengthScale = 2f;
            var voice = BuildVoice(p);
            var source = new NativeArray<float>(SampleRate * 4, Allocator.Persistent);
            var random = new System.Random(5678);
            for (var i = 0; i < source.Length; i++) source[i] = 0.3f * (float)(random.NextDouble() * 2.0 - 1.0);
            try
            {
                var src = Source(source);
                var beat = SampleRate / 2; // 120 BPM
                voice.NoteOn(60, 1f, 4 * beat, beat); // a 4-beat gate, one-beat grain period

                for (var i = 0; i < 3 * beat / 2; i++) voice.Next(src, out _, out _); // mid-sustain
                Assert.GreaterOrEqual(voice.telemetry.grainCount, 2, "the sustain is tiled with overlapping tiles");

                for (var i = 0; i < 5 * beat; i++) voice.Next(src, out _, out _); // past the gate's end
                Assert.AreEqual(0, voice.telemetry.grainCount, "the gate closes at the charted length, not stretched by Length");
                Assert.AreEqual(0, voice.telemetry.heldNotes);
            }
            finally { voice.Dispose(); source.Dispose(); }
        }

        [Test]
        public void VoicePitchesByNote()
        {
            // A sine source: a grain plays the source at its speed, so a note one octave above the
            // C4 reference (note 72) doubles the grains' output frequency. (Measure only the first
            // quarter second: a faster grain plays the same window in half the time, so a longer
            // window would average the pitch difference out.)
            var length = m_Source.Length;
            var sine = new NativeArray<float>(length, Allocator.Persistent);
            for (var i = 0; i < length; i++) sine[i] = 0.3f * math.sin(2f * math.PI * 440f * i / SampleRate);
            var src = Source(sine);

            var plain = BuildVoice(SpaceVoice.Params.Default);
            var pitched = BuildVoice(SpaceVoice.Params.Default);
            try
            {
                plain.NoteOn(60, 1f, SampleRate / 4);
                pitched.NoteOn(72, 1f, SampleRate / 4);

                const int samples = SampleRate / 4; // both grains are sounding for the whole window
                const int skip = 64; // let the window's rise settle
                var flat = VoiceZcr(plain, src, samples, skip);
                var sharp = VoiceZcr(pitched, src, samples, skip);

                Assert.Greater(sharp, 1.5f * flat,
                    $"an octave-up note should double the output frequency (C4 {flat:0.0000}, C5 {sharp:0.0000})");
            }
            finally { plain.Dispose(); pitched.Dispose(); sine.Dispose(); }
        }

        [Test]
        public void VoiceCutoffTracksTheNoteFrequency()
        {
            // The same note in two voices: a 2 kHz tone, well under the voice's own 8 kHz cutoff,
            // but well above the note's frequency (C4 ≈ 262 Hz). The note-tracking voice (its set
            // cutoff at 0, so the note alone sets the cutoff) cuts the tone; the plain voice lets
            // it through.
            // (A single fixed tone can't show the cutoff *rising* with pitch: the grain transposes
            // the source by the note's speed, so the tone's height over the cutoff is constant.)
            var length = m_Source.Length;
            var tone = new NativeArray<float>(length, Allocator.Persistent);
            for (var i = 0; i < length; i++) tone[i] = 0.3f * math.sin(2f * math.PI * 2000f * i / SampleRate);
            var src = Source(tone);

            var tracked = SpaceVoice.Params.Default;
            tracked.cutoffFromNote = true;
            tracked.cutoff.value = 0f; // the set cutoff contributes nothing: the note alone sets it
            var plain = BuildVoice(SpaceVoice.Params.Default);   // own 8 kHz cutoff
            var following = BuildVoice(tracked);                 // cutoff ≈ the note's frequency
            try
            {
                // C4 (note 60): the grain runs at 1×, so the tone stays at 2 kHz in both voices.
                plain.NoteOn(60, 1f, SampleRate / 2);
                following.NoteOn(60, 1f, SampleRate / 2);

                const int samples = SampleRate / 4; // both grains are sounding for the whole window
                const int skip = 64; // let the window's rise settle
                var plainLevel = 0f;
                var followingLevel = 0f;
                for (var i = 0; i < samples; i++)
                {
                    plain.Next(src, out var l, out var r);
                    following.Next(src, out var fL, out var fR);
                    if (i >= skip)
                    {
                        plainLevel += math.abs(l + r);
                        followingLevel += math.abs(fL + fR);
                    }
                }

                Assert.Greater(plainLevel, 2f * followingLevel,
                    $"a note-tracking cutoff (≈ 262 Hz) should cut the 2 kHz tone that the own 8 kHz cutoff lets through (own {plainLevel:0.0000}, tracked {followingLevel:0.0000})");
            }
            finally { plain.Dispose(); following.Dispose(); tone.Dispose(); }
        }

        [Test]
        public void VoiceDropsNotesWhenFull()
        {
            var voice = BuildVoice(SpaceVoice.Params.Default);
            try
            {
                var src = Source(m_Source);
                for (var i = 0; i < SpaceVoice.GrainCount + 10; i++)
                {
                    voice.NoteOn(60, 1f, SampleRate); // a one-second window: the grains outlive the test
                    voice.Next(src, out _, out _);
                }
                Assert.AreEqual(10, voice.telemetry.droppedNotes, "with every slot busy, notes are dropped");
            }
            finally { voice.Dispose(); }
        }

        [Test]
        public void ReenablingAVoiceDoesNotSpike()
        {
            var voice = BuildVoice(SpaceVoice.Params.Default);
            try
            {
                var src = Source(m_Source);

                // A note sounding, then bypassed for a long time: its grain must drain, not freeze.
                voice.NoteOn(60, 1f, SampleRate / 4);
                for (var i = 0; i < SampleRate / 8; i++)
                    voice.Next(src, out _, out _);
                voice.p.bypass = true;
                for (var i = 0; i < SampleRate; i++)
                    voice.Next(src, out _, out _);
                Assert.AreEqual(0, voice.telemetry.grainCount, "a bypassed voice drains its grains");

                // More notes while bypassed (the arp keeps firing): they start nothing.
                for (var i = 0; i < 8; i++)
                    voice.NoteOn(60, 1f, SampleRate / 4);
                for (var i = 0; i < SampleRate; i++)
                    voice.Next(src, out _, out _);

                // Re-enable: the first samples must not spike above a fresh single note.
                var peak = 0f;
                for (var i = 0; i < SampleRate / 4; i++)
                {
                    voice.Next(src, out var l, out var r);
                    peak = math.max(peak, math.max(math.abs(l), math.abs(r)));
                }

                // The reference: one fresh note on a fresh voice.
                var reference = BuildVoice(SpaceVoice.Params.Default);
                var refPeak = 0f;
                reference.NoteOn(60, 1f, SampleRate / 4);
                for (var i = 0; i < SampleRate / 4; i++)
                {
                    reference.Next(src, out var l, out var r);
                    refPeak = math.max(refPeak, math.max(math.abs(l), math.abs(r)));
                }
                reference.Dispose();

                Assert.LessOrEqual(peak, refPeak * 1.5f, "re-enabling must not spike above a fresh note");
            }
            finally { voice.Dispose(); }
        }

        [Test]
        public void VoiceLengthScaleStretchesTheGrain()
        {
            var length = m_Source.Length;
            var sine = new NativeArray<float>(length, Allocator.Persistent);
            for (var i = 0; i < length; i++) sine[i] = 0.3f * math.sin(2f * math.PI * 440f * i / SampleRate);
            var src = Source(sine);

            var plain = BuildVoice(SpaceVoice.Params.Default);
            var stretched = SpaceVoice.Params.Default;
            stretched.lengthScale = 3f;
            var longVoice = BuildVoice(stretched);
            try
            {
                const int noteSamples = SampleRate / 4; // a 0.25 s note
                plain.NoteOn(60, 1f, noteSamples);
                longVoice.NoteOn(60, 1f, noteSamples);

                // Measure the last eighth of a second: the plain grain (and the filter's
                // residual state) is done, the stretched grain (three notes long) is still
                // near its loudest.
                const int total = SampleRate / 2;
                const int half = 3 * SampleRate / 8;
                var plainSum = 0f;
                var longSum = 0f;
                for (var i = 0; i < total; i++)
                {
                    plain.Next(src, out var pl, out var pr);
                    longVoice.Next(src, out var ll, out var lr);
                    if (i >= half)
                    {
                        plainSum += math.abs(pl) + math.abs(pr);
                        longSum += math.abs(ll) + math.abs(lr);
                    }
                }
                Assert.Less(plainSum, 1e-4f, $"the plain grain is done by the end of its note ({plainSum:0.000000})");
                Assert.Greater(longSum, 0.1f, $"the stretched grain is still sounding ({longSum:0.0000})");
            }
            finally { plain.Dispose(); longVoice.Dispose(); sine.Dispose(); }
        }

        [Test]
        public void VoiceBypassIsSilent()
        {
            var p = SpaceVoice.Params.Default;
            p.bypass = true;
            var voice = BuildVoice(p);
            try
            {
                var src = Source(m_Source);
                voice.NoteOn(60, 1f, SampleRate / 4);
                voice.Next(src, out _, out _);

                var sum = 0f;
                for (var i = 0; i < 1024; i++)
                {
                    voice.Next(src, out var l, out var r);
                    sum += math.abs(l) + math.abs(r);
                }
                Assert.Less(sum, 1e-4f, "a bypassed voice is silent");
            }
            finally { voice.Dispose(); }
        }

        [Test]
        public void VoiceFilterModeIsWired()
        {
            // A low sine (100 Hz) under the default 8 kHz cutoff: a low-pass lets it through,
            // a high-pass of the same cutoff kills it.
            var length = m_Source.Length;
            var sine = new NativeArray<float>(length, Allocator.Persistent);
            for (var i = 0; i < length; i++) sine[i] = 0.3f * math.sin(2f * math.PI * 100f * i / SampleRate);
            var src = Source(sine);

            var lp = BuildVoice(SpaceVoice.Params.Default);
            var hpParams = SpaceVoice.Params.Default;
            hpParams.mode = FilterMode.Highpass;
            var hp = BuildVoice(hpParams);
            try
            {
                lp.NoteOn(60, 1f, SampleRate / 2);
                hp.NoteOn(60, 1f, SampleRate / 2);

                const int samples = SampleRate / 4; // the grains are sounding for the whole window
                var lpSum = 0f;
                var hpSum = 0f;
                for (var i = 0; i < samples; i++)
                {
                    lp.Next(src, out var ll, out var lr);
                    hp.Next(src, out var hl, out var hr);
                    lpSum += math.abs(ll) + math.abs(lr);
                    hpSum += math.abs(hl) + math.abs(hr);
                }
                Assert.Greater(hpSum, 1e-6f, "the high-pass output is not identically zero");
                Assert.Less(hpSum, 0.01f * lpSum,
                    $"a high-pass at 8 kHz should kill a 100 Hz tone (low-pass {lpSum:0.000}, high-pass {hpSum:0.000})");
            }
            finally { lp.Dispose(); hp.Dispose(); sine.Dispose(); }
        }

        [Test]
        public void VoicePanSwaysTheOutput()
        {
            var src = Source(m_Source);

            // Hard right: the left channel is (near) silent, the right sounds.
            var right = BuildVoice(SpaceVoice.Params.Default);
            var left = BuildVoice(SpaceVoice.Params.Default);
            try
            {
                right.p.pan.value = 1f;
                left.p.pan.value = -1f;
                right.NoteOn(60, 1f, SampleRate / 4);
                left.NoteOn(60, 1f, SampleRate / 4);

                var rightSum = 0f;
                var leftSum = 0f;
                for (var i = 0; i < SampleRate / 8; i++)
                {
                    right.Next(src, out var rl, out var rr);
                    rightSum += math.abs(rl) + math.abs(rr);
                    left.Next(src, out var ll, out var lr);
                    leftSum += math.abs(ll) + math.abs(lr);
                }
                Assert.Greater(rightSum, 1e-6f, "a panned voice still sounds");
                Assert.Greater(leftSum, 1e-6f, "a panned voice still sounds (the other direction)");
                var rightLeft = 0f;
                var leftRight = 0f;
                for (var i = 0; i < SampleRate / 8; i++)
                {
                    right.Next(src, out var rl, out var rr);
                    rightLeft += math.abs(rl);
                    left.Next(src, out var ll, out var lr);
                    leftRight += math.abs(lr);
                }
                Assert.Less(rightLeft, 0.01f * rightSum, "a hard-right pan leaves the left channel near silent");
                Assert.Less(leftRight, 0.01f * leftSum, "a hard-left pan leaves the right channel near silent");
            }
            finally { right.Dispose(); left.Dispose(); }
        }


        [Test]
        public void ReverbBeepSoundsOnAChangedTrigger()
        {
            var memory = new AudioMemory(SampleRate * 8, Allocator.Persistent);
            var reverb = new Reverb(SampleRate, ref memory, Reverb.Params.Default);
            memory.Seal();
            reverb.Bind(memory);
            try
            {
                // No trigger: a silent input stays silent.
                var level = 0f;
                for (var i = 0; i < SampleRate / 2; i++)
                {
                    reverb.Process(0f, 0f, out var l, out var r);
                    level += math.abs(l) + math.abs(r);
                }
                Assert.AreEqual(0f, level, 1e-9f, "with no beep, a silent input stays silent");

                // Bump the trigger: a short tone is injected, so the output sounds. At mix 0 the
                // tone is heard dry, so its zero-crossing rate measures its frequency.
                reverb.p.mix = 0f;
                reverb.p.beep = 1;
                var beepLevel = 0f;
                var zeroCrossings = 0;
                var previous = 0f;
                for (var i = 0; i < SampleRate / 2; i++)
                {
                    reverb.Process(0f, 0f, out var l, out var r);
                    beepLevel += math.abs(l) + math.abs(r);

                    // The tone is measured from ~1/64 s (after the Hann window's attack) to 1/32 s
                    // of the 0.2 s (BeepSeconds) tone.
                    if (i >= SampleRate / 64 && i < SampleRate / 32)
                    {
                        if (l * previous < 0f) zeroCrossings++;
                        previous = l;
                    }
                }
                Assert.Greater(beepLevel, 0f, "a bumped beep trigger injects a test tone");

                var measuredHz = zeroCrossings / 2f / (1f / 64f);
                Assert.Less(math.abs(measuredHz - Reverb.BeepHz), 0.1f * Reverb.BeepHz,
                    $"the beep tone is {Reverb.BeepHz} Hz (measured {measuredHz:0} Hz)");
            }
            finally { memory.Dispose(); }
        }

        [Test]
        public void InstrumentEngineMixSweepCrossfadesTheEngines()
        {
            // Engine B muted (zero amplitude on every point): the pad parked at the bottom-left
            // corner renders A alone, at the bottom-right near-silence, and an X sweep parked at
            // 0.5 (value 0.5, full depth, a rate so slow the LFO barely moves in half a second)
            // renders about a constant-power half of A.
            var p = SpaceInstrument.Params.Default;
            p.engineB.points.p0.amplitude = 0f;
            p.engineB.points.p1.amplitude = 0f;
            p.engineB.points.p2.amplitude = 0f;
            p.engineB.points.p3.amplitude = 0f;
            p.engineMixY = 0f; // the bottom row: the pads (F, G) out of the mix

            p.engineMixX = new Sweep { value = 0f };
            var onlyA = RenderLevel(p, m_Source, mix: 0f, effectsBypass: true);
            p.engineMixX = new Sweep { value = 1f };
            var onlyB = RenderLevel(p, m_Source, mix: 0f, effectsBypass: true);
            p.engineMixX = new Sweep { value = 0.5f, depth = 1f, rate = Sweep.MinRate };
            var swept = RenderLevel(p, m_Source, mix: 0f, effectsBypass: true);

            Assert.Greater(onlyA, 1e-3f, "engine A sounds on its own");
            Assert.Less(onlyB, 1e-3f, "the bottom-right corner on a muted engine B is silent");
            Assert.Greater(swept, 0.25f * onlyA, $"a mix swept to 0.5 is louder than a quarter (A {onlyA:0.00}, swept {swept:0.00})");
            Assert.Less(swept, 0.75f * onlyA, $"a mix swept to 0.5 is quieter than three quarters (A {onlyA:0.00}, swept {swept:0.00})");
        }

        [Test]
        public void InstrumentArpDuckPullsTheEnginesUnderTheArp()
        {
            // Duck at 1: while an arp note holds its gate (G.00 hits every eighth) the engines
            // are pulled to silence, so the ducked render is far quieter than the unducked one.
            // The arp's own note voice plays on top in both, so the ducked render is not silence.
            // The note voice sits at half its default level here, so the engines' bed clearly
            // dominates the open mix and the duck's ratio is decisive rather than marginal.
            var p = SpaceInstrument.Params.Default;
            p.engineA.chord = ThreeNoteChord();
            p.engineB.chord = ThreeNoteChord();
            p.engineC.amplitude = 0.4f;

            p.arp.duck = 0f;
            var open = RenderLevel(p, m_Source, mix: 0f, effectsBypass: true);
            p.arp.duck = 1f;
            var ducked = RenderLevel(p, m_Source, mix: 0f, effectsBypass: true);

            Assert.Greater(open, 1e-6f, "the engines sound without ducking");
            Assert.Less(ducked, 0.6f * open, $"the engines duck under the arp (open {open:0.000}, ducked {ducked:0.000})");
            Assert.Greater(ducked, 1e-6f, "the arp's own voice still sounds through the duck");
        }

        [Test]
        public void InstrumentFadeFlagSilencesASoloedLayer()
        {
            // Engine B muted and engine A soloed: the fade flag snaps the layer to silence
            // on the first block (a saved fade state starts where it says, it does not ramp
            // in), while the unfaded solo sounds.
            var p = SpaceInstrument.Params.Default;
            p.engineMixX = 0f; // A alone (the pad's bottom-left corner), no sweep
            p.engineMixY = 0f;
            p.engineB.points.p0.amplitude = 0f;
            p.engineB.points.p1.amplitude = 0f;
            p.engineB.points.p2.amplitude = 0f;
            p.engineB.points.p3.amplitude = 0f;
            p.engineA.solo = true;

            p.engineA.fade = false;
            var open = RenderLevel(p, m_Source, mix: 0f, effectsBypass: true);
            p.engineA.fade = true;
            var faded = RenderLevel(p, m_Source, mix: 0f, effectsBypass: true);

            Assert.Greater(open, 1e-3f, "the soloed engine sounds with its fade flag off");
            Assert.Less(faded, 1e-6f, "the soloed engine is silent with its fade flag on");
        }

        [Test]
        public void InstrumentFadeSlidesALayerToSilenceOverItsBeats()
        {
            // Engine A soloed, fade flag off, fade length long (16 beats at the clock's
            // tempo — far longer than one render): the first two renders establish the
            // layer's full level (the solo fader warmed up, the fade gain full); turning
            // the fade flag on starts the slide — the gain moves linearly toward silence
            // over the configured beats — so each further render of the same length is
            // quieter than the last.
            var p = SpaceInstrument.Params.Default;
            p.effectsBypass = true; // measure the dry mix: the fade envelope, nothing else
            p.engineMixX = 0f; // A alone (the pad's bottom-left corner), no sweep
            p.engineMixY = 0f;
            p.engineB.points.p0.amplitude = 0f;
            p.engineB.points.p1.amplitude = 0f;
            p.engineB.points.p2.amplitude = 0f;
            p.engineB.points.p3.amplitude = 0f;
            p.engineA.solo = true;
            p.engineA.fade = false;
            p.fadeBeats = 16f;

            var src = Source(m_Source);
            var instrument = new SpaceInstrument();
            instrument.sourceA = src;
            instrument.sourceB = src;
            instrument.sourceC = src;
            instrument.sourceD = src;
            instrument.initial = p;
            var frames = SampleRate / 2;
            instrument.Allocate(SampleRate, frames);
            var buffer = new ChannelBuffer(new float[2 * frames], 2);
            try
            {
                var previous = float.MaxValue;
                for (var render = 0; render < 4; render++)
                {
                    var q = p;
                    q.engineA.fade = render >= 2; // the flag turns on after the warm-up renders
                    instrument.Render(buffer, frames, 0UL, q);
                    var level = 0f;
                    for (var j = 0; j < frames; j++) level += math.abs(buffer[0, j]) + math.abs(buffer[1, j]);
                    if (render == 1)
                        Assert.Greater(level, 1e-3f, "the soloed engine sounds at full level before the fade");
                    if (render >= 2)
                        Assert.Less(level, previous,
                            $"the faded layer keeps sliding toward silence (render {render}: {level:0.000} after {previous:0.000})");
                    previous = level;
                }
            }
            finally
            {
                instrument.Release();
            }
        }

        [Test]
        public void KarplusVoicePlucksAndDecays()
        {
            // A pluck sounds at the note's pitch and fades to silence on its own: the decay is
            // the release, so nothing is left ringing after several decay times.
            var memory = new AudioMemory(SampleRate * 8, Allocator.Persistent);
            var p = KarplusVoice.Params.Default;
            p.amplitude = 1f;
            p.decaySeconds = new Sweep { value = 1f };
            var voice = new KarplusVoice(SampleRate, ref memory, p);
            memory.Seal();
            voice.Bind(memory);
            try
            {
                voice.NoteOn(60, 1f, SampleRate / 4); // middle C
                var loud = 0f;
                var window = new float[SampleRate / 4];
                for (var i = 0; i < SampleRate / 4; i++)
                {
                    voice.Next(out var l, out _);
                    loud = math.max(loud, math.abs(l));
                    window[i] = l;
                }
                Assert.Greater(loud, 1e-2f, "a pluck sounds");

                // The string's fundamental: the window's autocorrelation must peak at the
                // note's period (261.6 Hz -> ~183 samples at 48 kHz). The raw zero-crossing
                // count cannot serve here: the exciter's burst leaves upper partials leading
                // early on (they round-trip the loop more often, so they fade first, but the
                // handover takes longer than this window), and the pick-position comb tilts
                // the balance further — the period, not the crossings, is the pitch.
                var lagLow = (int)(SampleRate / 352f);  // the old crossing tolerance's band:
                var lagHigh = (int)(SampleRate / 171f); // 171..352 Hz around middle C
                var bestLag = 0;
                var bestR = -1.0;
                for (var lag = lagLow; lag <= lagHigh; lag++)
                {
                    double e0 = 0, eL = 0, cross = 0;
                    for (var i = 0; i < window.Length - lag; i++)
                    {
                        e0 += (double)window[i] * window[i];
                        eL += (double)window[i + lag] * window[i + lag];
                        cross += (double)window[i] * window[i + lag];
                    }
                    var r = cross / math.sqrt((float)math.max(1e-20, e0 * eL));
                    if (r > bestR) { bestR = r; bestLag = lag; }
                }
                var measuredHz = SampleRate / (float)bestLag;
                Assert.Greater(bestR, 0.5f, $"the ring is periodic near the note's pitch (best lag {bestLag}, {measuredHz:0} Hz, r {bestR:0.00})");

                // several decay times later the string has faded away on its own
                for (var i = 0; i < SampleRate * 4; i++) voice.Next(out _, out _);
                var tail = 0f;
                for (var i = 0; i < 480; i++) { voice.Next(out var l, out _); tail = math.max(tail, math.abs(l)); }
                Assert.Less(tail, 1e-3f, "the string decays to silence");
            }
            finally { memory.Dispose(); }
        }

        [Test]
        public void KarplusVoiceIsPolyphonic()
        {
            // Two overlapping plucks each get their own string through the note allocator. A
            // monophonic string would just re-pluck: the pair's level would equal the second
            // note's alone. Polyphony must clearly exceed both single notes.
            var p = KarplusVoice.Params.Default;
            p.amplitude = 1f;
            p.decaySeconds = new Sweep { value = 4f };

            float Level(System.Action<KarplusVoice> pluck)
            {
                var memory = new AudioMemory(SampleRate * 8, Allocator.Persistent);
                var voice = new KarplusVoice(SampleRate, ref memory, p);
                memory.Seal();
                voice.Bind(memory);
                try
                {
                    pluck(voice);
                    var level = 0f;
                    for (var i = 0; i < SampleRate / 2; i++) { voice.Next(out var l, out _); level += math.abs(l); }
                    return level;
                }
                finally { memory.Dispose(); }
            }

            var low = Level(v => v.NoteOn(60, 1f, SampleRate * 4));
            var high = Level(v => v.NoteOn(67, 1f, SampleRate * 4));
            var both = Level(v => { v.NoteOn(60, 1f, SampleRate * 4); v.NoteOn(67, 1f, SampleRate * 4); });

            Assert.Greater(low, 1f, "a single pluck sounds");
            Assert.Greater(high, 1f, "the second pluck sounds");
            // A monophonic re-pluck would leave exactly the second note's level; polyphony keeps
            // the first string ringing and adds the second on top.
            Assert.Greater(both, 1.05f * math.max(low, high),
                $"two overlapping plucks ring as two strings, not a re-pluck (low {low:0.0}, high {high:0.0}, both {both:0.0})");
        }

        [Test]
        public void KarplusVoiceFilterShapesTheStrings()
        {
            // The same pluck through the voice's filter at 2 kHz: the low-pass keeps the string's
            // fundamental (loud), the high-pass strips it (quiet).
            var p = KarplusVoice.Params.Default;
            p.amplitude = 1f;
            p.decaySeconds = new Sweep { value = 4f };
            p.cutoff = new Sweep { value = 2000f };

            var memory = new AudioMemory(SampleRate * 8, Allocator.Persistent);
            var voice = new KarplusVoice(SampleRate, ref memory, p);
            memory.Seal();
            voice.Bind(memory);
            try
            {
                p.mode = FilterMode.Lowpass;
                voice.p = p;
                voice.NoteOn(48, 1f, SampleRate * 4); // C3: fundamental well under 2 kHz
                var kept = 0f;
                for (var i = 0; i < SampleRate / 4; i++) { voice.Next(out var l, out _); kept += math.abs(l); }

                // A fresh voice for the high-pass pass (the string's decay state is shared).
                memory.Dispose();
                memory = new AudioMemory(SampleRate * 8, Allocator.Persistent);
                voice = new KarplusVoice(SampleRate, ref memory, p);
                memory.Seal();
                voice.Bind(memory);
                p.mode = FilterMode.Highpass;
                voice.p = p;
                voice.NoteOn(48, 1f, SampleRate * 4);
                var stripped = 0f;
                for (var i = 0; i < SampleRate / 4; i++) { voice.Next(out var l, out _); stripped += math.abs(l); }

                Assert.Greater(kept, 1f, "the low-passed pluck sounds");
                Assert.Less(stripped, 0.5f * kept,
                    $"the high-pass strips the string's fundamental (kept {kept:0.0}, stripped {stripped:0.0})");
            }
            finally { memory.Dispose(); }
        }

        [Test]
        public void KarplusUnisonDetunesThePair()
        {
            // Detune 0 is one centred string: both sides identical. Detuned, the pair's two
            // strings diverge — each side carries its own, so they differ (stereo width).
            var p = KarplusVoice.Params.Default;
            p.amplitude = 1f;
            p.decaySeconds = new Sweep { value = 4f };

            float SideDifference(in KarplusVoice.Params pp)
            {
                var memory = new AudioMemory(SampleRate * 8, Allocator.Persistent);
                var voice = new KarplusVoice(SampleRate, ref memory, pp);
                memory.Seal();
                voice.Bind(memory);
                try
                {
                    voice.NoteOn(60, 1f, SampleRate * 4);
                    var lSum = 0f;
                    var diff = 0f;
                    for (var i = 0; i < SampleRate / 2; i++)
                    {
                        voice.Next(out var l, out var r);
                        lSum += math.abs(l);
                        diff += math.abs(l - r);
                    }
                    return diff / math.max(1e-9f, lSum);
                }
                finally { memory.Dispose(); }
            }

            var centred = SideDifference(p);
            p.unisonDetune = 25f;
            var wide = SideDifference(p);

            Assert.Less(centred, 1e-3f, "a single centred string feeds both sides identically");
            Assert.Greater(wide, 0.15f,
                $"the detuned pair puts different strings on each side (centred {centred:0.000}, wide {wide:0.000})");
        }

        [Test]
        public void KarplusExcitationChangesTheAttack()
        {
            // The three exciters start the same note differently: a noise burst, a smooth mallet
            // pulse, a dark thumb — the first eighth of a second diverges pairwise.
            var p = KarplusVoice.Params.Default;
            p.amplitude = 1f;
            p.decaySeconds = new Sweep { value = 4f };
            p.brightness = new Sweep { value = 6000f };

            float[] Wave(in KarplusVoice.Params pp)
            {
                var memory = new AudioMemory(SampleRate * 8, Allocator.Persistent);
                var voice = new KarplusVoice(SampleRate, ref memory, pp);
                memory.Seal();
                voice.Bind(memory);
                try
                {
                    voice.NoteOn(60, 1f, SampleRate * 4);
                    var samples = new float[SampleRate / 8];
                    for (var i = 0; i < samples.Length; i++) { voice.Next(out var l, out _); samples[i] = l; }
                    return samples;
                }
                finally { memory.Dispose(); }
            }

            var noise = Wave(p);
            p.excitation = KarplusVoice.ExciteMode.Mallet;
            var mallet = Wave(p);
            p.excitation = KarplusVoice.ExciteMode.Thumb;
            var thumb = Wave(p);

            float RelativeDifference(float[] a, float[] b)
            {
                var d = 0f;
                var s = 0f;
                for (var i = 0; i < a.Length; i++) { d += math.abs(a[i] - b[i]); s += math.abs(a[i]); }
                return d / math.max(1e-9f, s);
            }

            Assert.Greater(RelativeDifference(noise, mallet), 0.5f, "the mallet's smooth pulse is unlike the noise burst");
            Assert.Greater(RelativeDifference(noise, thumb), 0.1f, "the thumb's pre-filtered burst is darker than the raw noise");
        }

        [Test]
        public void KarplusLoopTunesTheFundamentalAndStretchesTheTop()
        {
            // The allpass loop: at stiffness 0 the fundamental's period is exact (integer loop
            // length + the allpass's DC delay = the period); stiffness shortens the allpass's
            // high-frequency delay, so the upper partials sit sharp while the fundamental keeps
            // its pitch.
            foreach (var note in new[] { 36, 60, 84 })
            {
                var freq = 440f * math.pow(2f, (note - 69) / 12f);
                var period = SampleRate / freq;
                var (lenPlain, cPlain) = KarplusVoice.LoopFor(period, 0f);
                var (lenStiff, cStiff) = KarplusVoice.LoopFor(period, 1f);

                // DC / high-frequency group delays of a first-order allpass.
                var dcPlain = (1f - cPlain) / (1f + cPlain);
                var dcStiff = (1f - cStiff) / (1f + cStiff);
                var hfPlain = (1f + cPlain) / (1f - cPlain);
                var hfStiff = (1f + cStiff) / (1f - cStiff);

                Assert.That(lenPlain + dcPlain, Is.EqualTo(period).Within(0.51f),
                    $"note {note}: the pure string is tuned to its period");
                Assert.That(lenStiff + dcStiff, Is.EqualTo(period).Within(0.51f),
                    $"note {note}: the stiff string keeps the fundamental's pitch");
                Assert.Less(hfStiff, hfPlain,
                    $"note {note}: stiffness shortens the loop's high-frequency delay (partials sharp)");
            }
        }

        [Test]
        public void KarplusStiffnessChangesTheString()
        {
            // End to end: stiffness audibly changes the same pluck — the sharpened partials
            // decorrelate the ring from the pure string's, though its total energy barely moves.
            var p = KarplusVoice.Params.Default;
            p.amplitude = 1f;
            p.decaySeconds = new Sweep { value = 6f };

            float[] Wave(in KarplusVoice.Params pp)
            {
                var memory = new AudioMemory(SampleRate * 8, Allocator.Persistent);
                var voice = new KarplusVoice(SampleRate, ref memory, pp);
                memory.Seal();
                voice.Bind(memory);
                try
                {
                    voice.NoteOn(48, 1f, SampleRate * 4);
                    var samples = new float[SampleRate];
                    for (var i = 0; i < samples.Length; i++) { voice.Next(out var l, out _); samples[i] = l; }
                    return samples;
                }
                finally { memory.Dispose(); }
            }

            var plain = Wave(p);
            p.inharmonicity = 1f;
            var stiff = Wave(p);

            var reference = 0f;
            var difference = 0f;
            for (var i = 0; i < plain.Length; i++) { reference += math.abs(plain[i]); difference += math.abs(plain[i] - stiff[i]); }

            Assert.Greater(reference, 1f, "the pure string sounds");
            Assert.Greater(difference, 0.3f * reference,
                $"stiffness audibly changes the ring (relative difference {difference / reference:0.00})");
        }

        [Test]
        public void KarplusSweptDecayAndBrightnessRing()
        {
            // The decay and brightness LFOs sweep the strings while they ring: with depths set
            // the render clearly differs from the unswept one.
            var p = KarplusVoice.Params.Default;
            p.amplitude = 1f;
            p.decaySeconds = new Sweep { value = 3f, depth = 1f, rate = 0.5f, type = SpaceLfoType.Sin };
            p.brightness = new Sweep { value = 4000f, depth = 1f, rate = 0.5f, type = SpaceLfoType.Sin };

            float Level(in KarplusVoice.Params pp)
            {
                var memory = new AudioMemory(SampleRate * 8, Allocator.Persistent);
                var voice = new KarplusVoice(SampleRate, ref memory, pp);
                memory.Seal();
                voice.Bind(memory);
                try
                {
                    voice.NoteOn(48, 1f, SampleRate * 4);
                    var level = 0f;
                    for (var i = 0; i < SampleRate * 2; i++) { voice.Next(out var l, out _); level += math.abs(l); }
                    return level;
                }
                finally { memory.Dispose(); }
            }

            var swept = Level(p);
            p.decaySeconds = new Sweep { value = 3f };
            p.brightness = new Sweep { value = 4000f };
            var plain = Level(p);

            Assert.Greater(plain, 1f, "the unswept pluck sounds");
            Assert.Greater(math.abs(swept - plain), 0.1f * plain,
                $"the swept decay and brightness change the ring (swept {swept:0.0}, plain {plain:0.0})");
        }

        [Test]
        public void InstrumentVoiceEngineChoosesKarplus()
        {
            // With the voice choice on Karplus the arp plucks engine D: zeroing D's amplitude
            // (with the grain engines' points muted too) silences the arp's voice entirely.
            var p = SpaceInstrument.Params.Default;
            p.engineA.chord = ThreeNoteChord();
            p.engineB.chord = ThreeNoteChord();
            p.engineA.points.p0.amplitude = 0f; p.engineA.points.p1.amplitude = 0f; p.engineA.points.p2.amplitude = 0f; p.engineA.points.p3.amplitude = 0f;
            p.engineB.points.p0.amplitude = 0f; p.engineB.points.p1.amplitude = 0f; p.engineB.points.p2.amplitude = 0f; p.engineB.points.p3.amplitude = 0f;
            p.arp.duck = 0f;
            p.voiceEngine = SpaceVoiceEngine.Karplus;
            p.engineD.amplitude = 1f;
            p.engineD.decaySeconds = new Sweep { value = 12f };

            var karplus = RenderLevel(p, m_Source, mix: 0f, effectsBypass: true);
            Assert.Greater(karplus, 1e-2f, "the Karplus voice sounds through the arp");

            p.engineD.amplitude = 0f;
            var muted = RenderLevel(p, m_Source, mix: 0f, effectsBypass: true);
            Assert.Less(muted, 0.05f * karplus, "zeroing engine D's amplitude silences the arp's voice");
        }

        [Test]
        public void InstrumentVoiceEngineChoosesThePolyVoice()
        {
            // With the voice choice on the poly source the arp starts engine E's voices (each
            // arp note a fresh voice on a classic waveform): zeroing E's amplitude — with the
            // grain engines' points muted too — silences the arp's voice entirely.
            var p = SpaceInstrument.Params.Default;
            p.engineA.chord = ThreeNoteChord();
            p.engineB.chord = ThreeNoteChord();
            p.engineA.points.p0.amplitude = 0f; p.engineA.points.p1.amplitude = 0f; p.engineA.points.p2.amplitude = 0f; p.engineA.points.p3.amplitude = 0f;
            p.engineB.points.p0.amplitude = 0f; p.engineB.points.p1.amplitude = 0f; p.engineB.points.p2.amplitude = 0f; p.engineB.points.p3.amplitude = 0f;
            p.arp.duck = 0f;
            p.voiceEngine = SpaceVoiceEngine.Poly;
            p.engineE.amplitude = 1f;

            var poly = RenderLevel(p, m_Source, mix: 0f, effectsBypass: true);
            Assert.Greater(poly, 1e-2f, "the poly voice sounds through the arp");

            p.engineE.amplitude = 0f;
            var muted = RenderLevel(p, m_Source, mix: 0f, effectsBypass: true);
            Assert.Less(muted, 0.05f * poly, "zeroing engine E's amplitude silences the arp's voice");
        }

        [Test]
        public void SettingsMigrationFillsTheAddedPolyVoice()
        {
            // An asset saved before engine E existed: the new subtree deserializes as all
            // zeros (a silent voice), because the one-shot defaults fill only ever ran on the
            // old tree. The schema migration fills engine E with the node's defaults.
            var settings = UnityEngine.ScriptableObject.CreateInstance<SpaceSettings>();
            try
            {
                var so = new UnityEditor.SerializedObject(settings);
                so.FindProperty("m_Initialized").boolValue = true; // the one-shot fill already ran on the old tree
                so.FindProperty("m_Schema").intValue = 0;
                so.FindProperty("parameters.engineE.amplitude").floatValue = 0f;
                so.FindProperty("parameters.engineE.cutoff.value").floatValue = 0f;
                so.ApplyModifiedPropertiesWithoutUndo();

                // What a domain reload does: OnEnable runs the migration against the stored schema.
                typeof(Dffrnt.AudioKore.Driver.InstrumentSettings<SpaceInstrument.Params>)
                    .GetMethod("OnEnable", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .Invoke(settings, null);

                var engineE = settings.parameters.engineE;
                Assert.AreEqual(WavePolySource.Params.Default.amplitude, engineE.amplitude,
                    "the migrated engine E takes the node's defaults instead of the zeros");
                Assert.AreEqual(WavePolySource.Params.Default.cutoff.value, engineE.cutoff.value, 0.01f,
                    "the migrated filter cutoff is the node's default, not 0 Hz");
                Assert.AreEqual(Waveform.Saw, engineE.wave, "the flattened wave settings take the node's default shape");
            }
            finally { UnityEngine.Object.DestroyImmediate(settings); }
        }

        [Test]
        public void ThePolyCutoffPairsWithTheLiveTelemetry()
        {
            // The resolver pairs the settings path to the live telemetry structurally (same
            // names, same shape): the poly voice's cutoff lives inside its filter struct, so
            // the telemetry mirrors that nesting — the card's live cutoff marker and swing
            // band resolve only when it does.
            var go = new UnityEngine.GameObject("driver-test");
            try
            {
                var driver = go.AddComponent<SpaceInstrumentDriver>();
                Assert.IsTrue(driver.TryLive("parameters.engineE.cutoff.value", out _),
                    "the poly voice's swept cutoff resolves to the live telemetry");
                Assert.IsFalse(driver.TryLive("parameters.engineE.filter.cutoff.value", out _),
                    "the old nested path is gone");
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void ThePolyVoiceCardShowsTheShapeDropdown()
        {
            // The engine E card's shape section is a plain nested struct: the card builder
            // renders it as a card of its own (a full-width slot, not a row cell), and its
            // waveform enum is a labelled control inside it.
            var settings = UnityEngine.ScriptableObject.CreateInstance<SpaceSettings>();
            try
            {
                var so = new UnityEditor.SerializedObject(settings);
                var card = Dffrnt.AudioKore.Editor.Widgets.NodeCardBuilder.Card(so.FindProperty("parameters.engineE"));
                var waveShown = false;
                foreach (var label in UnityEngine.UIElements.UQueryExtensions.Query<UnityEngine.UIElements.Label>(card).ToList())
                    if (label.text == "Wave") waveShown = true;
                Assert.IsTrue(waveShown, "the engine E card exposes the shape's wave control");
            }
            finally { UnityEngine.Object.DestroyImmediate(settings); }
        }

        [Test]
        public void VoiceDelayAndDistortionShapeTheVoice()
        {
            // The note voice (C or D) feeds the shared echo, then the shared distortion: with
            // both engaged the voice's contribution differs clearly from both bypassed.
            var p = SpaceInstrument.Params.Default;
            p.engineA.chord = ThreeNoteChord();
            p.engineB.chord = ThreeNoteChord();
            p.engineA.points.p0.amplitude = 0f; p.engineA.points.p1.amplitude = 0f; p.engineA.points.p2.amplitude = 0f; p.engineA.points.p3.amplitude = 0f;
            p.engineB.points.p0.amplitude = 0f; p.engineB.points.p1.amplitude = 0f; p.engineB.points.p2.amplitude = 0f; p.engineB.points.p3.amplitude = 0f;
            p.arp.duck = 0f;
            p.engineD.amplitude = 1f;
            p.engineD.decaySeconds = new Sweep { value = 12f };
            p.voiceEngine = SpaceVoiceEngine.Karplus;

            p.voiceDelay.bypass = true;
            p.voiceDistortion.bypass = true;
            var clean = RenderLevel(p, m_Source, mix: 0f, effectsBypass: true);
            Assert.Greater(clean, 1e-2f, "the voice sounds with its effects bypassed");

            p.voiceDelay.bypass = false;
            p.voiceDistortion.bypass = false;
            var shaped = RenderLevel(p, m_Source, mix: 0f, effectsBypass: true);
            Assert.Greater(math.abs(shaped - clean), 0.1f * clean,
                $"the delay and distortion shape the voice (clean {clean:0.000}, shaped {shaped:0.000})");
        }

        [Test]
        public void InstrumentSlicerPlaysTheFourthSource()
        {
            // The slicer layer cuts the 4th source on its own grid and sums in with the engines;
            // built bypassed (the default), it stays silent. The 4th source is a loud noise bed
            // on its own, so the level jump between the passes can only come from it.
            var noise = new NativeArray<float>(SampleRate, Allocator.Persistent);
            try
            {
                var rng = 0x9E3779B9u;
                for (var i = 0; i < noise.Length; i++)
                {
                    rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                    noise[i] = ((rng & 0xFFFFFF) / (float)0x800000 - 1f) * 0.8f;
                }

                var p = SpaceInstrument.Params.Default;
                p.slicer.slicer.sliceCount = 8;
                p.slicer.pattern1.order = StepDirection.Forward;

                p.slicer.bypass = true;
                var dry = RenderLevel(p, m_Source, mix: 0f, effectsBypass: true);
                p.slicer.bypass = false;
                var sliced = RenderLevel(p, m_Source, mix: 0f, effectsBypass: true, noise, useSourceD: true);

                Assert.Greater(dry, 1e-3f, "the engines sound on their own");
                Assert.Greater(sliced, 1.1f * dry,
                    $"the slicer's slices of the 4th source add to the mix (dry {dry:0.000}, sliced {sliced:0.000})");
            }
            finally { noise.Dispose(); }
        }

        [Test]
        public void InstrumentSlicerReverbSendFeedsTheReverb()
        {
            // The slicer layer's own reverb send: how much of the layer also goes into the
            // global reverb, on top of the band sends. With it on, the layer's extra feed
            // grows the tail.
            var p = SpaceInstrument.Params.Default;
            p.slicer.bypass = false;
            p.slicer.slicer.sliceCount = 8;
            p.slicer.pattern1.order = StepDirection.Forward;

            p.slicer.reverbSend = 0f;
            var without = RenderLevel(p, m_Source, mix: 1f, effectsBypass: false);
            p.slicer.reverbSend = 1f;
            var with = RenderLevel(p, m_Source, mix: 1f, effectsBypass: false);

            Assert.Greater(with, without,
                $"the slicer's reverb send adds to the reverb (send 0 {without:0.000}, send 1 {with:0.000})");
        }

        [Test]
        public void EngineVectorLfoSweepsTheMixer()
        {
            // The vector mixer's axes are swept values: depth 0 leaves the pad's place exactly
            // as it was (two renders of the same settings are identical), while a depth swings
            // the point weights — the render differs.
            var p = SpaceInstrument.Params.Default;
            p.engineMixX = 0f; // A alone (the pad's bottom-left corner), no sweep
            p.engineMixY = 0f;
            p.engineB.points.p0.amplitude = 0f;
            p.engineB.points.p1.amplitude = 0f;
            p.engineB.points.p2.amplitude = 0f;
            p.engineB.points.p3.amplitude = 0f;
            p.engineA.solo = true;
            p.engineA.vectorX = new Sweep { value = 0.5f, depth = 0f, rate = 2f, type = SpaceLfoType.Sin };
            p.engineA.vectorY = new Sweep { value = 0.5f, depth = 0f, rate = 2f, type = SpaceLfoType.Sin };

            var parked1 = RenderSamples(p);
            var parked2 = RenderSamples(p);
            Assert.AreEqual(parked1.Length, parked2.Length);
            var same = 0f;
            for (var i = 0; i < parked1.Length; i++) same += math.abs(parked1[i] - parked2[i]);
            Assert.AreEqual(0f, same, 0f, "two renders of the parked mixer are identical");

            p.engineA.vectorX.depth = 1f;
            var swept = RenderSamples(p);
            var difference = 0f;
            for (var i = 0; i < parked1.Length; i++) difference += math.abs(parked1[i] - swept[i]);
            Assert.Greater(difference, 1f,
                $"the swept vector mixer moves the point weights (difference {difference:0.000})");
        }

        // Renders 0.5 s of the whole instrument and returns the left channel's samples.
        float[] RenderSamples(in SpaceInstrument.Params p)
        {
            var parameters = p;
            var src = Source(m_Source);
            var instrument = new SpaceInstrument();
            instrument.sourceA = src;
            instrument.sourceB = src;
            instrument.sourceC = src;
            instrument.sourceD = src;
            instrument.initial = parameters;
            var frames = SampleRate / 2;
            instrument.Allocate(SampleRate, frames);
            var buffer = new ChannelBuffer(new float[2 * frames], 2);
            try
            {
                instrument.Render(buffer, frames, 0UL, parameters);
                var samples = new float[frames];
                for (var j = 0; j < frames; j++) samples[j] = buffer[0, j];
                return samples;
            }
            finally
            {
                instrument.Release();
            }
        }

        // Renders 0.5 s of the whole instrument (engines A/B on the shared source) and sums the
        // output level. The overload with 'sourceD' is for the slicer: its 4th source.
        static float RenderLevel(in SpaceInstrument.Params p, NativeArray<float> source, float mix, bool effectsBypass)
            => RenderLevel(p, source, mix, effectsBypass, source, false);

        static float RenderLevel(in SpaceInstrument.Params p, NativeArray<float> source, float mix, bool effectsBypass, NativeArray<float> sourceD, bool useSourceD)
        {
            var parameters = p;
            parameters.reverb.mix = mix;
            parameters.effectsBypass = effectsBypass;

            var src = Source(source);
            var srcD = useSourceD ? Source(sourceD) : src;
            var instrument = new SpaceInstrument();
            instrument.sourceA = src;
            instrument.sourceB = src;
            instrument.sourceC = src;
            instrument.sourceD = srcD;
            instrument.initial = parameters;
            var frames = SampleRate / 2;
            instrument.Allocate(SampleRate, frames);
            var buffer = new ChannelBuffer(new float[2 * frames], 2);
            var level = 0f;
            try
            {
                instrument.Render(buffer, frames, 0UL, parameters);
                for (var j = 0; j < frames; j++)
                    level += math.abs(buffer[0, j]) + math.abs(buffer[1, j]);
            }
            finally
            {
                instrument.Release();
            }
            return level;
        }

        [Test]
        public void ReverbBeepDoesNotFireOnConstruction()
        {
            // A preset saved with the beep button already pressed must not fire a tone when the
            // reverb is first built (the trigger arms on the incoming counter).
            var memory = new AudioMemory(SampleRate * 8, Allocator.Persistent);
            var p = Reverb.Params.Default;
            p.beep = 3;
            var reverb = new Reverb(SampleRate, ref memory, p);
            memory.Seal();
            reverb.Bind(memory);
            try
            {
                var level = 0f;
                for (var i = 0; i < SampleRate / 2; i++)
                {
                    reverb.Process(0f, 0f, out var l, out var r);
                    level += math.abs(l) + math.abs(r);
                }
                Assert.AreEqual(0f, level, 1e-9f, "a fresh reverb does not beep on a saved trigger value");
            }
            finally { memory.Dispose(); }
        }

        [Test]
        public void ReverbBeepFollowsTheMix()
        {
            // The beep is injected into both the dry and the send, so at mix 0 it is heard dry
            // and leaves no tail, while at mix 1 only its reverb tail remains.
            var memory = new AudioMemory(SampleRate * 8, Allocator.Persistent);
            var reverb = new Reverb(SampleRate, ref memory, Reverb.Params.Default);
            memory.Seal();
            reverb.Bind(memory);
            try
            {
                var dryTail = TailAfterBeep(reverb, 0f);
                var wetTail = TailAfterBeep(reverb, 1f);
                Assert.Less(dryTail, 1e-6f, $"at mix 0 the beep is dry, so no tail remains ({dryTail:0.00000})");
                Assert.Greater(wetTail, 1e-3f, $"at mix 1 the beep's reverb tail remains ({wetTail:0.000})");
            }
            finally { memory.Dispose(); }
        }

        [Test]
        public void ReverbBeepIsPureDryAtMixZero()
        {
            // At mix 0 the beep must be the pure tone itself — no reverb colouring while it
            // plays, and no tail after it. At mix 1 the tone is fully reverb'd.
            var memory = new AudioMemory(SampleRate * 8, Allocator.Persistent);
            var reverb = new Reverb(SampleRate, ref memory, Reverb.Params.Default);
            memory.Seal();
            reverb.Bind(memory);
            try
            {
                reverb.p.mix = 0f;
                reverb.p.beep = 1;

                var beepSamples = (int)(Reverb.BeepSeconds * SampleRate);
                var errorDuring = 0f;
                var tail = 0f;
                var phase = 0f;
                var step = Reverb.BeepHz / SampleRate;
                for (var i = 0; i < SampleRate / 2; i++)
                {
                    reverb.Process(0f, 0f, out var l, out var r);
                    if (i < beepSamples)
                    {
                        // The reference tone: the beep's own Hann-windowed 440 Hz sine, with the
                        // phase accumulated the same way (so the check is a true equality).
                        var progress = i / (float)beepSamples;
                        var env = 0.5f * (1f - math.cos(2f * math.PI * progress));
                        var reference = math.sin(2f * math.PI * phase) * env * 0.25f;
                        phase += step;
                        errorDuring += math.abs(l - reference);
                    }
                    else tail += math.abs(l) + math.abs(r);
                }
                Assert.Less(errorDuring, 1e-4f, $"at mix 0 the beep is the pure tone, reverb untouched ({errorDuring:0.000000})");
                Assert.AreEqual(0f, tail, 1e-9f, "at mix 0 nothing follows the beep");
            }
            finally { memory.Dispose(); }
        }

        // Fires a beep and sums the output after the 0.2 s tone has ended: the reverb's tail.
        static float TailAfterBeep(Reverb reverb, float mix)
        {
            reverb.p.mix = mix;
            reverb.p.beep++;
            var tail = 0f;
            for (var i = 0; i < SampleRate / 2; i++)
            {
                reverb.ProcessSend(0f, 0f, 0f, 0f, out var l, out var r);
                if (i >= SampleRate / 4) tail += math.abs(l) + math.abs(r);
            }
            return tail;
        }
    }
}
