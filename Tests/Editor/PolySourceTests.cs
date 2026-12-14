using System.Collections.Generic;
using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Sources;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Tests
{
    // The poly source nodes: a chord's notes allocate voices (and release them when the chord
    // drops the notes), each voice rides its ADSR and its own filter, whose cutoff optionally
    // tracks the voice's note, bypass rings out and re-triggers the chord on return, and the plug
    // contract sounds both a stateless waveform and a table.
    public class PolySourceTests
    {
        const int SampleRate = 48000;

        readonly List<AudioMemory> m_Arenas = new();
        NativeArray<float> m_Table; // one whole sine period: the clip osc's table

        [SetUp]
        public void SetUp()
        {
            var length = 4800;
            m_Table = new NativeArray<float>(length, Allocator.Persistent);
            for (var i = 0; i < length; i++) m_Table[i] = math.sin(2f * math.PI * i / length);
        }

        [TearDown]
        public void TearDown()
        {
            m_Table.Dispose();
            foreach (var memory in m_Arenas) memory.Dispose();
            m_Arenas.Clear();
        }

        static SampleSource Source(NativeArray<float> buffer) => new SampleSource(buffer, default, 0, buffer.Length);

        WavePolySource BuildWave(in WavePolySource.Params p)
        {
            var memory = new AudioMemory(65536, Allocator.Persistent);
            m_Arenas.Add(memory);
            var node = new WavePolySource { p = p };
            node.Allocate(SampleRate, 512, ref memory);
            memory.Seal();
            node.Bind(memory);
            return node;
        }

        ClipPolySource BuildClip(in ClipPolySource.Params p)
        {
            var memory = new AudioMemory(65536, Allocator.Persistent);
            m_Arenas.Add(memory);
            var node = new ClipPolySource { p = p };
            node.Allocate(SampleRate, 512, ref memory);
            memory.Seal();
            node.Bind(memory);
            return node;
        }

        // The zero-crossing rate (Hz) of a render's mono sum: the output's frequency. The first
        // 'skip' samples are not measured (the attack's near-silence can wobble the count).
        static float Zcr(WavePolySource node, int samples, int skip) => Zcr(node.Next, samples, skip);

        static float Zcr(ClipPolySource node, int samples, int skip) => Zcr(node.Next, samples, skip);

        static float Zcr(NextSamples next, int samples, int skip)
        {
            var crossings = 0;
            var previous = 0f;
            for (var i = 0; i < samples; i++)
            {
                next(out var l, out _);
                if (i >= skip && l * previous < 0f) crossings++;
                previous = l;
            }
            return crossings / ((samples - skip) / (float)SampleRate) / 2f;
        }

        delegate void NextSamples(out float left, out float right);

        [Test]
        public void ChordAllocatesVoices()
        {
            var p = WavePolySource.Params.Default;
            p.chord.Set(0, 60, 100);
            p.chord.Set(1, 64, 100);
            p.chord.Set(2, 67, 100);
            var node = BuildWave(p);
            node.OnBlockStart(default(SampleSource));

            for (var i = 0; i < SampleRate / 4; i++) node.Next(out _, out _);
            Assert.AreEqual(3, node.telemetry.voices, "each note of the chord holds a voice while it sounds");

            // The voices sustain: the level stays up while the chord keeps holding its notes.
            var level = 0f;
            for (var i = 0; i < SampleRate / 4; i++)
            {
                node.Next(out var l, out _);
                level += math.abs(l);
            }
            Assert.Greater(level, 0.01f * SampleRate / 4, "the held chord keeps sounding");
        }

        [Test]
        public void RemovedNotesRelease()
        {
            var p = WavePolySource.Params.Default;
            p.chord.Set(0, 60, 100);
            p.chord.Set(1, 64, 100);
            p.chord.Set(2, 67, 100);
            var node = BuildWave(p);
            node.OnBlockStart(default(SampleSource));
            for (var i = 0; i < SampleRate / 10; i++) node.Next(out _, out _);
            Assert.AreEqual(3, node.telemetry.voices, "the full chord sounds");

            // Two notes leave the chord: their voices release; the third keeps sounding.
            node.p.chord.Clear(1);
            node.p.chord.Clear(2);
            node.OnBlockStart(default(SampleSource));
            for (var i = 0; i < SampleRate / 4; i++) node.Next(out _, out _); // past the 0.2 s release
            Assert.AreEqual(1, node.telemetry.voices, "the released notes' voices free once their release ends");

            // The last note leaves: everything fades to silence.
            node.p.chord.Clear(0);
            node.OnBlockStart(default(SampleSource));
            for (var i = 0; i < SampleRate / 4; i++) node.Next(out _, out _);
            Assert.AreEqual(0, node.telemetry.voices, "an empty chord releases every voice");
        }

        [Test]
        public void VoicesRideTheAdsr()
        {
            // A slow attack, full sustain: the output is quiet at the attack's start and full
            // once it has climbed.
            var p = WavePolySource.Params.Default;
            p.env = new Adsr.Params { attackSeconds = 0.1f, decaySeconds = 0f, sustainLevel = 1f, releaseSeconds = 0.1f, curve = 0f };
            p.chord.Set(0, 60, 127);
            var node = BuildWave(p);
            node.OnBlockStart(default(SampleSource));

            var early = 0f;
            for (var i = 0; i < SampleRate / 100; i++) // the first 10 ms: the attack is barely up
            {
                node.Next(out var l, out _);
                early += math.abs(l);
            }
            for (var i = 0; i < SampleRate / 8; i++) node.Next(out _, out _); // ride out the attack
            var late = 0f;
            for (var i = 0; i < SampleRate / 100; i++)
            {
                node.Next(out var l, out _);
                late += math.abs(l);
            }

            Assert.Greater(early, 0f, "the voice sounds from the first sample");
            Assert.Less(early, 0.25f * late, "the attack ramps the level up instead of snapping");
        }

        [Test]
        public void CutoffTracksTheTopNote()
        {
            var p = WavePolySource.Params.Default; // cutoff 12000 Hz
            p.chord.Set(0, 60, 100);
            p.chord.Set(1, 64, 100);
            p.chord.Set(2, 67, 100); // the top note, G4

            var plain = BuildWave(p);
            plain.OnBlockStart(default(SampleSource));
            plain.Next(out _, out _);
            Assert.AreEqual(12000f, plain.telemetry.cutoff, 0.01f, "without the tracking the cutoff keeps its set value");

            p.cutoffFromNote = true;
            var tracked = BuildWave(p);
            tracked.OnBlockStart(default(SampleSource));
            tracked.Next(out _, out _);
            Assert.AreEqual(12000f + ChordLfo.NoteHz(67), tracked.telemetry.cutoff, 0.01f,
                "the chord's top note's frequency is added to the cutoff");
        }

        [Test]
        public void BypassRingsOutAndUnbypassRestartsTheChord()
        {
            var p = WavePolySource.Params.Default;
            p.chord.Set(0, 60, 100);
            var node = BuildWave(p);
            node.OnBlockStart(default(SampleSource));
            for (var i = 0; i < SampleRate / 5; i++) node.Next(out _, out _);
            Assert.AreEqual(1, node.telemetry.voices, "the note sounds");

            // Bypassed: no new voices start, the sounding one rings out through its release
            // while the output fades to silence.
            node.p.bypass = true;
            node.OnBlockStart(default(SampleSource));
            for (var i = 0; i < SampleRate / 10; i++) node.Next(out _, out _); // the fade rides out
            var level = 0f;
            for (var i = 0; i < SampleRate / 4; i++)
            {
                node.Next(out var l, out _);
                level += math.abs(l);
            }
            // The fade glides to silence exponentially (it never reaches exactly 0), so the
            // bypassed tail is bounded, not bitwise silent.
            Assert.Less(level, 0.01f, "a bypassed node is silent (within the fade's tail)");
            node.OnBlockStart(default(SampleSource));
            Assert.AreEqual(0, node.telemetry.voices, "the bypassed note rings out through its release");

            // Un-bypassing diffs against the held chord as it was when the bypass began (its
            // bookkeeping cleared): every note the chord holds starts fresh, instead of the
            // stale held set silencing the chord.
            node.p.bypass = false;
            node.OnBlockStart(default(SampleSource));
            Assert.AreEqual(1, node.telemetry.voices, "un-bypassing restarts the chord's notes");
        }

        [Test]
        public void VoicesSoundAtTheNotesPitch()
        {
            // Every waveform sounds at the note's pitch — including the band-limited saw,
            // square and pulse, whose polyBLEP corrections must not shift the fundamental, and
            // the supersaw at zero spread (seven saws exactly on the note). The measured
            // zero-crossing rate (crossings per second, halved) is the pitch: every one of
            // these shapes crosses zero twice per period (the saw once on its ramp and once at
            // its wrap fall).
            var expectations = new (Waveform wave, float factor)[]
            {
                (Waveform.Sine, 1f), (Waveform.Saw, 1f), (Waveform.Square, 1f),
                (Waveform.Triangle, 1f), (Waveform.Pulse, 1f), (Waveform.Supersaw, 1f)
            };
            var p = WavePolySource.Params.Default;
            p.env = new Adsr.Params { attackSeconds = 0.001f, decaySeconds = 0f, sustainLevel = 1f, releaseSeconds = 0.2f, curve = 0f };
            p.chord.Set(0, 60, 127); // C4, 261.63 Hz
            p.detuneCents = 0f; // the supersaw's spread is zero here: seven saws exactly on the note
            var node = BuildWave(p);
            foreach (var (wave, factor) in expectations)
            {
                node.p.wave = wave;
                node.OnBlockStart(default(SampleSource));
                for (var i = 0; i < SampleRate / 10; i++) node.Next(out _, out _); // settle on the shape

                var zcr = Zcr(node, SampleRate / 2, SampleRate / 10); // measures 0.1 .. 0.5 s
                var want = factor * ChordLfo.NoteHz(60);
                Assert.AreEqual(want, zcr, 0.05f * want, $"{wave} sounds at the note's pitch (measured {zcr:0.0} Hz)");
            }
        }

        [Test]
        public void TheSupersawDetunesAroundTheNote()
        {
            // The unison fan sums with power, not amplitude: normalized to one voice's RMS,
            // so the spread fan is as loud as a single saw while the copies beat against the
            // coherent stack. At zero spread the copies stack on the note — about √7 louder.
            var p = WavePolySource.Params.Default;
            p.env = new Adsr.Params { attackSeconds = 0.001f, decaySeconds = 0f, sustainLevel = 1f, releaseSeconds = 0.2f, curve = 0f };
            p.chord.Set(0, 60, 127); // C4, 261.63 Hz
            p.wave = Waveform.Supersaw;

            p.detuneCents = 0f;
            var flat = BuildWave(p);
            flat.OnBlockStart(default(SampleSource));

            var window = SampleRate / 4;
            var flatSum = 0f;
            for (var i = 0; i < window; i++)
            {
                flat.Next(out var al, out var ar);
                flatSum += math.sqrt(al * al + ar * ar); // the channels' total: the pan splits at equal power
            }

            p.detuneCents = 25f;
            var detuned = BuildWave(p);
            detuned.OnBlockStart(default(SampleSource));
            var detSum = 0f;
            var drift = 0f;
            for (var i = 0; i < window; i++)
            {
                flat.Next(out var al, out var ar);
                detuned.Next(out var bl, out var br);
                detSum += math.sqrt(bl * bl + br * br);
                drift += math.sqrt((al - bl) * (al - bl) + (ar - br) * (ar - br));
            }

            // One saw's loudness, computed straight from the band-limited shape over the same
            // phase sequence (the render's chain is linear and near-transparent at the
            // default cutoff, so the rendered mean should land right on it). The sums above
            // are the two channels' total — the voice's pan splits its mono output at equal
            // power, so the total is the mono level the shape's mean describes.
            var phase = 0.0;
            var single = 0f;
            var dt = ChordLfo.NoteHz(60) / SampleRate;
            for (var i = 0; i < window; i++)
            {
                single += math.abs(Waveshape.SampleBandLimited(Waveform.Saw, phase, dt));
                phase += dt;
                phase -= math.floor(phase);
            }
            single = single / window * 0.8f; // the node's default amplitude

            Assert.AreEqual(single * WaveOsc.FatFactor, detSum / window, 0.15f * single * WaveOsc.FatFactor,
                "the detuned fan rides the fat factor above a single saw's RMS");
            Assert.Greater(flatSum, 2.2f * detSum, "the coherent stack is louder than the power-summed fan");
            Assert.Less(flatSum, 3.6f * detSum, "by about the coherent-to-power ratio, nothing wild");
            Assert.Greater(drift, 0.02f * window, "the detuned copies beat: the shape drifts against the flat stack");
        }

        [Test]
        public void ThePulseWidthSpansSquareToSkinny()
        {
            // Width 0.5 is exactly the square; narrower widths keep the top at +1, pull the
            // bottom up toward zero DC, and band-limit both edges like the square's.
            for (var i = 0; i < 100; i++)
            {
                var phase = (i + 0.5) / 100.0;
                Assert.AreEqual(Waveshape.SampleBandLimited(Waveform.Square, phase, 0.01f),
                    Waveshape.SampleBandLimited(Waveform.Pulse, phase, 0.01f, 0.5f), 1e-5f,
                    "a pulse of width 0.5 is the square");
                var skinny = Waveshape.SampleBandLimited(Waveform.Pulse, phase, 0.01f, 0.25f);
                Assert.LessOrEqual(skinny, 1f + 1e-4f, "the pulse's peak stays at +1");
            }
        }

        [Test]
        public void TheCutoffSweepSwingsTheLiveCutoff()
        {
            // The cutoff is a swept value: an octave of depth swings the live cutoff a full
            // octave above and below the set base (a held voice keeps the filter path running,
            // which is where the sweep and the telemetry live).
            var p = WavePolySource.Params.Default; // cutoff 12000 Hz, depth 0
            p.cutoff = 8000f;
            p.cutoff.depth = 1f;
            p.cutoff.rate = 4f;
            p.chord.Set(0, 60, 100);
            var node = BuildWave(p);
            node.OnBlockStart(default(SampleSource));

            var min = float.MaxValue;
            var max = 0f;
            for (var i = 0; i < SampleRate / 2; i++) // 0.5 s: two full LFO cycles at 4 Hz
            {
                node.Next(out _, out _);
                min = math.min(min, node.telemetry.cutoff);
                max = math.max(max, node.telemetry.cutoff);
            }
            Assert.Greater(max, 8000f * 1.8f, "the LFO swings the cutoff up toward an octave");
            Assert.Less(min, 8000f * 0.55f, "and down toward an octave");
        }

        [Test]
        public void ClipVoicesPlayTheTable()
        {
            // A single-cycle sine table: a voice reads one table loop per note period, so it
            // sounds at the note's pitch; the plug's transpose shifts the read speed.
            var p = ClipPolySource.Params.Default;
            p.env = new Adsr.Params { attackSeconds = 0.001f, decaySeconds = 0f, sustainLevel = 1f, releaseSeconds = 0.2f, curve = 0f };
            p.chord.Set(0, 60, 127);
            var node = BuildClip(p);
            node.OnBlockStart(Source(m_Table));

            var zcr = Zcr(node, SampleRate / 2, SampleRate / 10); // measures 0.1 .. 0.5 s
            Assert.AreEqual(ChordLfo.NoteHz(60), zcr, 0.05f * ChordLfo.NoteHz(60),
                $"the table plays at the note's pitch (measured {zcr:0.0} Hz)");

            node.p.osc.pitchSemitones = 12f;
            node.OnBlockStart(Source(m_Table));
            for (var i = 0; i < SampleRate / 10; i++) node.Next(out _, out _); // the transposed note settles
            var shifted = Zcr(node, SampleRate / 2, SampleRate / 10);
            Assert.AreEqual(2f * ChordLfo.NoteHz(60), shifted, 0.05f * ChordLfo.NoteHz(60),
                $"an octave of transpose doubles the table's read speed (measured {shifted:0.0} Hz)");
        }

        [Test]
        public void DirectNotesSoundIndependentlyOfTheChord()
        {
            // A host driving notes directly (an arpeggiator): its notes are independent of
            // the chord param. The diff used to release them — an empty chord cut every
            // directly started note at the very next block, a few ms, so any positive attack
            // never climbed to an audible level and the voices seemed not to play at all.
            // Now the note keeps sounding and its attack runs its full course.
            var p = WavePolySource.Params.Default; // an empty chord
            p.env = new Adsr.Params { attackSeconds = 0.2f, decaySeconds = 0f, sustainLevel = 1f, releaseSeconds = 0.2f, curve = 0f };
            var node = BuildWave(p);
            node.OnBlockStart(default(SampleSource));
            node.NoteOn(60, 1f);
            for (var i = 0; i < SampleRate / 2; i++) node.Next(out _, out _); // through the whole attack

            // The next block diffs an empty chord against the held notes: the host's note
            // rides it out at full level instead of being cut.
            node.OnBlockStart(default(SampleSource));
            var level = 0f;
            var window = SampleRate / 10;
            for (var i = 0; i < window; i++)
            {
                node.Next(out var l, out _);
                level += math.abs(l);
            }
            Assert.AreEqual(1, node.telemetry.voices, "the host's held note keeps its voice");
            Assert.Greater(level, 0.1f * window, "the empty chord's diff leaves the host's note sounding");

            // The chord's own note is a voice of its own; dropping it frees exactly that one.
            node.p.chord.Set(0, 64, 100);
            node.OnBlockStart(default(SampleSource));
            Assert.AreEqual(2, node.telemetry.voices, "the chord's note starts a second voice, beside the host's");
            node.p.chord.Clear(0);
            node.OnBlockStart(default(SampleSource));
            for (var i = 0; i < SampleRate / 4; i++) node.Next(out _, out _); // past the release
            Assert.AreEqual(1, node.telemetry.voices, "the chord dropping its note frees it; the host's note keeps sounding");

            // The host's own note-off releases the last voice.
            node.NoteOff(60);
            for (var i = 0; i < SampleRate / 4; i++) node.Next(out _, out _);
            Assert.AreEqual(0, node.telemetry.voices, "the host's note-off releases its voice");
        }

        [Test]
        public void CutoffTracksTheHostsNotesToo()
        {
            // The keytracking hears the host's directly started notes as well as the chord's:
            // an arp-driven poly source (an empty chord param) still brightens with pitch.
            var p = WavePolySource.Params.Default; // cutoff 12000 Hz
            p.cutoffFromNote = true;
            var node = BuildWave(p);
            node.OnBlockStart(default(SampleSource));
            node.NoteOn(67, 1f);
            node.Next(out _, out _); // a voice is active, so the filter path runs and publishes the cutoff
            Assert.AreEqual(12000f + ChordLfo.NoteHz(67), node.telemetry.cutoff, 0.01f,
                "the host's note's frequency is added to the cutoff");

            // The note-off releases the voice; once the release is over, the next block's
            // reconciliation drops the note from the held set and the tracking base is the
            // chord's alone (an empty chord: the cutoff back at its set value).
            node.NoteOff(67);
            for (var i = 0; i < SampleRate / 4; i++) node.Next(out _, out _);
            node.p.chord.Set(0, 60, 100);
            node.OnBlockStart(default(SampleSource));
            for (var i = 0; i < SampleRate / 10; i++) node.Next(out _, out _); // the slew settles on the new target
            Assert.AreEqual(12000f + ChordLfo.NoteHz(60), node.telemetry.cutoff, 0.5f,
                "the released host note no longer tracks; only the chord's note does");
        }

        [Test]
        public void VoicesKeytrackTheirOwnNotes()
        {
            // Each voice's filter keys to its OWN note: a voice's cutoff is decided at its
            // birth (the base plus its frequency, while 🎵 is on) and never steps mid-sound —
            // the shared-filter version stepped the whole mix's cutoff per note and clicked.
            // The telemetry reports the brightest sounding voice's cutoff.
            var p = WavePolySource.Params.Default; // cutoff 12000 Hz
            p.cutoffFromNote = true;
            var node = BuildWave(p);
            node.OnBlockStart(default(SampleSource));

            node.NoteOn(36, 1f);
            node.Next(out _, out _);
            Assert.AreEqual(12000f + ChordLfo.NoteHz(36), node.telemetry.cutoff, 0.01f,
                "the low voice's cutoff keys to its own note");

            node.NoteOn(84, 1f);
            node.Next(out _, out _);
            Assert.AreEqual(12000f + ChordLfo.NoteHz(84), node.telemetry.cutoff, 0.01f,
                "the high voice's cutoff keys to its own note, above the low voice's");
            Assert.AreEqual(2, node.telemetry.voices, "both voices sound, each through its own filter");
        }

        [Test]
        public void TheFilterEnvelopeSwingsEachVoice()
        {
            // The per-note filter envelope: at its peak the cutoff rises by the envelope
            // amount's octaves above the keytracked base (the envelope rides the voice's
            // gate, releasing with it).
            var p = WavePolySource.Params.Default;
            p.cutoff = 2000f;
            p.cutoffFromNote = true;
            p.filterEnvOctaves = 2f; // two octaves up: x4 at the envelope's peak
            p.filterEnv = new Adsr.Params { attackSeconds = 0.001f, decaySeconds = 0f, sustainLevel = 1f, releaseSeconds = 0.2f, curve = 0f };
            p.chord.Set(0, 60, 127);
            var node = BuildWave(p);
            node.OnBlockStart(default(SampleSource));
            for (var i = 0; i < SampleRate / 20; i++) node.Next(out _, out _); // the envelope reaches its peak
            Assert.AreEqual((2000f + ChordLfo.NoteHz(60)) * 4f, node.telemetry.cutoff, 1f,
                "at the envelope's peak the cutoff sits two octaves above the keytracked base");
        }

        [Test]
        public void TheSubSitsAnOctaveDown()
        {
            // The sub mixes a sine (or square) one octave below the note into every voice —
            // the classic sub oscillator, voiced where ordinary speakers can speak. Rendering
            // with and without it and differencing isolates the sub exactly (everything else
            // in the chain is linear and identical): its zero-crossing rate is the note an
            // octave down, whichever shape the sub plays.
            var p = WavePolySource.Params.Default;
            p.env = new Adsr.Params { attackSeconds = 0.001f, decaySeconds = 0f, sustainLevel = 1f, releaseSeconds = 0.2f, curve = 0f };
            p.wave = Waveform.Sine;
            p.chord.Set(0, 60, 127); // C4
            foreach (var shape in new[] { SubWave.Sine, SubWave.Square })
            {
                p.subWave = shape;
                p.subLevel = 0f;
                var plain = BuildWave(p);
                p.subLevel = 1f;
                var withSub = BuildWave(p);
                plain.OnBlockStart(default(SampleSource));
                withSub.OnBlockStart(default(SampleSource));

                var zcr = Zcr((out float l, out float r) =>
                {
                    plain.Next(out var a, out _);
                    withSub.Next(out var b, out _);
                    l = b - a;
                    r = 0f;
                }, SampleRate / 2, SampleRate / 10); // measures 0.1 .. 0.5 s
                Assert.AreEqual(ChordLfo.NoteHz(60) / 2f, zcr, 0.06f * ChordLfo.NoteHz(60),
                    $"the {shape} sub sounds one octave below the note (measured {zcr:0.0} Hz)");
            }
        }
    }
}
