using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;

namespace Dffrnt.AudioKore.Tests
{
    public class LfoClockSyncTests
    {
        const int SampleRate = 48000;

        [Test]
        public void TheLongerLengthsComeLastSoSavedValuesKeepTheirMeaning()
        {
            Assert.AreEqual(8, (int)Subdivision.DottedEighth);
            Assert.AreEqual(9, (int)Subdivision.DoubleWhole);
            Assert.AreEqual(10, (int)Subdivision.TripleWhole);
            Assert.AreEqual(11, (int)Subdivision.QuadrupleWhole);
        }

        [Test]
        public void TheLongerLengthsAreMultiplesOfAWholeNote()
        {
            var whole = Clock.TicksFor(Subdivision.Whole);

            Assert.AreEqual(whole * 2, Clock.TicksFor(Subdivision.DoubleWhole));
            Assert.AreEqual(whole * 3, Clock.TicksFor(Subdivision.TripleWhole));
            Assert.AreEqual(whole * 4, Clock.TicksFor(Subdivision.QuadrupleWhole));
        }

        [Test]
        public void AStepOfAQuarterAtOneTwentyBpmIsHalfASecond()
        {
            Assert.AreEqual(24000.0, Clock.StepSamples(SampleRate, 120f, Subdivision.Quarter), 1e-6);
        }

        [Test]
        public void TheStaticStepLengthMatchesTheClock()
        {
            var clock = new Clock(SampleRate, new Clock.Params { bpm = 133f, beatsPerBar = 4, subdivision = Subdivision.EighthTriplet, playing = true });

            Assert.AreEqual(clock.SamplesPerStep, Clock.StepSamples(SampleRate, 133f, Subdivision.EighthTriplet), 1e-9);
        }

        [Test]
        public void AnLfoGivenAPhaseFollowsIt()
        {
            var lfo = new Lfo(SampleRate, new Lfo.Params { shape = LfoShape.Sine, depth = 1f, pulseWidth = 0.5f });

            Assert.AreEqual(0f, lfo.NextAt(0f), 1e-5f);
            Assert.AreEqual(1f, lfo.NextAt(0.25f), 1e-5f);
            Assert.AreEqual(0f, lfo.NextAt(0.5f), 1e-5f);
            Assert.AreEqual(-1f, lfo.NextAt(0.75f), 1e-5f);
        }

        [Test]
        public void ALockedLfoRepeatsExactlyEachCycle()
        {
            var lfo = new Lfo(SampleRate, new Lfo.Params { shape = LfoShape.Triangle, depth = 1f, pulseWidth = 0.5f });
            var cycle = Clock.StepSamples(SampleRate, 120f, Subdivision.Quarter);

            var first = new float[(int)cycle];
            for (var i = 0; i < first.Length; i++) first[i] = lfo.NextAt((float)Unity.Mathematics.math.frac(i / cycle));

            // The second cycle starts at the position where the first ended.
            for (var i = 0; i < first.Length; i++)
            {
                var position = first.Length + i;
                Assert.AreEqual(first[i], lfo.NextAt((float)Unity.Mathematics.math.frac(position / cycle)), 1e-4f, "sample " + i);
            }
        }

        [Test]
        public void ABypassedLfoStaysAtZeroWhenFollowingTheClock()
        {
            var lfo = new Lfo(SampleRate, new Lfo.Params { bypass = true, shape = LfoShape.Sine, depth = 1f });

            Assert.AreEqual(0f, lfo.NextAt(0.25f));
        }
    }
}
