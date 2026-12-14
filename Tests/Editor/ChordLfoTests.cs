using System.Collections.Generic;
using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Notes;
using NUnit.Framework;

namespace Dffrnt.AudioKore.Tests
{
    public class ChordLfoTests
    {
        static Chord ChordOf(int note)
        {
            var c = new Chord();
            c.Set(0, note, 100);
            return c;
        }

        // Chords 1, 3 and 4 filled (notes 60, 62, 63); the rest empty. Each chord plays for one step.
        static ChordLfo.Params ThreeFilled(ChordOrder order)
        {
            var p = ChordLfo.Params.Default;
            p.dwellSteps = 1;
            p.order = order;
            p.chord1 = ChordOf(60);
            p.chord3 = ChordOf(62);
            p.chord4 = ChordOf(63);
            return p;
        }

        static int FirstNote(in Chord c) => c.TryGet(0, out var n, out _) ? n : -1;

        // The first note of each chord played, one entry per dwell. Every call is one clock step, except the first, which starts the chord.
        static List<int> Sequence(ChordLfo.Params p, int dwells)
        {
            var node = new ChordLfo(p);
            var notes = new List<int>();
            for (var d = 0; d < dwells; d++)
            {
                var note = -1;
                for (var i = 0; i < p.dwellSteps; i++) note = FirstNote(node.Next(default, true));
                notes.Add(note);
            }
            return notes;
        }

        [Test]
        public void UpSkipsEmptySlotsAndWraps()
        {
            CollectionAssert.AreEqual(new[] { 60, 62, 63, 60, 62 }, Sequence(ThreeFilled(ChordOrder.Up), 5));
        }

        [Test]
        public void DownStartsAtTheTop()
        {
            CollectionAssert.AreEqual(new[] { 63, 62, 60, 63 }, Sequence(ThreeFilled(ChordOrder.Down), 4));
        }

        [Test]
        public void PingPongTurnsAtTheEnds()
        {
            CollectionAssert.AreEqual(new[] { 60, 62, 63, 62, 60, 62 }, Sequence(ThreeFilled(ChordOrder.PingPong), 6));
        }

        [Test]
        public void RandomNeverRepeatsAndOnlyUsesFilledSlots()
        {
            var notes = Sequence(ThreeFilled(ChordOrder.Random), 40);
            for (var i = 0; i < notes.Count; i++)
            {
                CollectionAssert.Contains(new[] { 60, 62, 63 }, notes[i]);
                if (i > 0) Assert.AreNotEqual(notes[i - 1], notes[i]);
            }
        }

        [Test]
        public void DwellSetsHowManyStepsEachChordPlays()
        {
            var p = ThreeFilled(ChordOrder.Up);
            p.dwellSteps = 2;
            var node = new ChordLfo(p);
            var changes = 0;
            var last = FirstNote(node.Next(default, true)); // starts the first chord
            for (var i = 1; i < 9; i++)
            {
                var note = FirstNote(node.Next(default, true));
                if (note != last) changes++;
                last = note;
            }
            Assert.AreEqual(4, changes); // 8 steps after the start at 2 steps per chord: changes after steps 2, 4, 6 and 8
        }

        [Test]
        public void NoStepsMeansNoChange()
        {
            var node = new ChordLfo(ThreeFilled(ChordOrder.Up));
            var first = FirstNote(node.Next(default, true));
            for (var i = 0; i < 100; i++) Assert.AreEqual(first, FirstNote(node.Next(default, false)));
        }

        [Test]
        public void OneFilledSlotStaysPut()
        {
            var p = ChordLfo.Params.Default;
            p.dwellSteps = 1;
            p.order = ChordOrder.PingPong;
            p.chord5 = ChordOf(64);
            CollectionAssert.AreEqual(new[] { 64, 64, 64 }, Sequence(p, 3));
        }

        [Test]
        public void AllEmptyOrBypassedFallsBackToGranularsChord()
        {
            var fallback = ChordOf(48);

            var node = new ChordLfo(ChordLfo.Params.Default); // all chords empty
            Assert.AreEqual(48, FirstNote(node.Next(fallback, true)));
            Assert.AreEqual(-1, node.Slot);

            var bypassed = ThreeFilled(ChordOrder.Up);
            bypassed.bypass = true;
            node = new ChordLfo(bypassed);
            Assert.AreEqual(48, FirstNote(node.Next(fallback, true)));
            Assert.AreEqual(-1, node.Slot);
        }

        [Test]
        public void LerpSwitchesEverythingImmediatelyIncludingWholeStepCounts()
        {
            var a = ThreeFilled(ChordOrder.Up);
            a.dwellSteps = 2;
            var b = a;
            b.order = ChordOrder.Random;
            b.dwellSteps = 4;
            b.chord1 = ChordOf(72);
            var t = ChordLfo.Params.Lerp(a, b, 0.5f);
            Assert.AreEqual(ChordOrder.Random, t.order);
            Assert.AreEqual(72, FirstNote(t.chord1));
            Assert.AreEqual(4, t.dwellSteps);
        }

        // The transpose slider shifts every chord the LFO picks, in semitones.
        [Test]
        public void TransposeShiftsThePlayedChord()
        {
            var p = ThreeFilled(ChordOrder.Up);
            p.transpose = 2;
            var node = new ChordLfo(p);
            Assert.AreEqual(62, FirstNote(node.Next(default, true))); // chord1 was 60
        }

        [Test]
        public void TransposeDoesNotTouchTheFallbackChord()
        {
            // With no filled slots the LFO hands back the host's own chord, untouched by the transpose.
            var p = ChordLfo.Params.Default;
            p.transpose = 12;
            var node = new ChordLfo(p);
            Assert.AreEqual(48, FirstNote(node.Next(ChordOf(48), true)));
        }

        [Test]
        public void TransposeClampsToValidMidi()
        {
            var c = ChordOf(0);
            Assert.AreEqual(0, FirstNote(c.Transposed(-5)));
            var high = ChordOf(127);
            Assert.AreEqual(127, FirstNote(high.Transposed(5)));
        }
    }
}
