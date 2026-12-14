using System.Collections.Generic;
using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;

namespace Dffrnt.AudioKore.Tests
{
    public class StepLfoTests
    {
        const int SampleRate = 48000;

        static StepLfo Make(float[] values, StepDirection dir = StepDirection.Forward,
            float slewMs = 0f, uint seed = 0x9E3779B9u)
        {
            var p = new StepLfo.Params { slewMs = slewMs, direction = dir };
            p.SetValues(values);
            return new StepLfo(SampleRate, p, seed);
        }

        // Advance 'steps' times (instant slew) and record the value settled on at
        // each step. With slewMs = 0, one Next() per step returns the exact value.
        static List<float> Walk(ref StepLfo lfo, int steps)
        {
            var seq = new List<float>();
            for (var s = 0; s < steps; s++)
            {
                lfo.Step();
                seq.Add(lfo.Next());
            }
            return seq;
        }

        [Test]
        public void Forward_CyclesInOrder()
        {
            var lfo = Make(new[] { 0f, 1f, 2f, 3f });
            var seq = Walk(ref lfo, 6);
            CollectionAssert.AreEqual(new[] { 0f, 1f, 2f, 3f, 0f, 1f }, seq);
        }

        [Test]
        public void Reverse_CyclesBackward()
        {
            var lfo = Make(new[] { 0f, 1f, 2f, 3f }, StepDirection.Reverse);
            var seq = Walk(ref lfo, 6);
            CollectionAssert.AreEqual(new[] { 3f, 2f, 1f, 0f, 3f, 2f }, seq);
        }

        [Test]
        public void PingPong_BouncesWithoutRepeatingEnds()
        {
            var lfo = Make(new[] { 0f, 1f, 2f, 3f }, StepDirection.PingPong);
            var seq = Walk(ref lfo, 8);
            // 0,1,2,3,2,1,0,1  -- endpoints are not repeated back-to-back.
            CollectionAssert.AreEqual(new[] { 0f, 1f, 2f, 3f, 2f, 1f, 0f, 1f }, seq);
        }

        [Test]
        public void Random_StaysWithinValueSet()
        {
            var values = new[] { 5f, 6f, 7f, 8f };
            var lfo = Make(values, StepDirection.Random);
            var set = new HashSet<float>(values);
            for (var s = 0; s < 200; s++)
            {
                lfo.Step();
                Assert.IsTrue(set.Contains(lfo.Next()), "random step produced a value outside the set");
            }
        }

        [Test]
        public void Random_IsDeterministicForSeed()
        {
            var a = Make(new[] { 0f, 1f, 2f, 3f }, StepDirection.Random, seed: 12345u);
            var b = Make(new[] { 0f, 1f, 2f, 3f }, StepDirection.Random, seed: 12345u);
            CollectionAssert.AreEqual(Walk(ref a, 32), Walk(ref b, 32));
        }

        [Test]
        public void SingleValue_AllDirectionsHoldSteady()
        {
            foreach (StepDirection dir in System.Enum.GetValues(typeof(StepDirection)))
            {
                var lfo = Make(new[] { 0.42f }, dir);
                var seq = Walk(ref lfo, 5);
                foreach (var v in seq) Assert.AreEqual(0.42f, v, 1e-6f);
            }
        }

        [Test]
        public void ZeroSlew_SnapsInstantly()
        {
            var lfo = Make(new[] { -1f, 1f }, slewMs: 0f);
            lfo.Step();               // -> -1
            Assert.AreEqual(-1f, lfo.Next(), 1e-6f);
            lfo.Step();               // -> 1, should snap
            Assert.AreEqual(1f, lfo.Next(), 1e-6f);
        }

        [Test]
        public void Slew_GlidesAtConstantRateInMilliseconds()
        {
            // 100 ms to cross the full [-1,1] range (2 units) at 48k =>
            // step per sample = 2 / (0.1 * 48000) = 4.1666e-4.
            const float slewMs = 100f;
            var lfo = Make(new[] { -1f, 1f }, slewMs: slewMs);

            lfo.Step();               // target -1, current starts at 0
            // Glide from 0 down to -1: 1 unit => half of 100ms = 4800 samples.
            for (var i = 0; i < 4800; i++) lfo.Next();
            Assert.AreEqual(-1f, lfo.Value, 1e-3f);

            lfo.Step();               // target +1, must travel 2 units = 100ms = 4800 samples
            var expectedSamples = (int)(slewMs * 0.001f * SampleRate); // 4800
            for (var i = 0; i < expectedSamples - 1; i++) lfo.Next();
            Assert.Less(lfo.Value, 1f, "should not have reached target one sample early");
            lfo.Next();
            Assert.AreEqual(1f, lfo.Value, 2e-3f, "should reach target after the full slew time");
        }

        [Test]
        public void Slew_NeverOvershoots()
        {
            var lfo = Make(new[] { -1f, 1f }, slewMs: 50f);
            var prev = 0f;
            lfo.Step(); // target -1
            for (var i = 0; i < 10000; i++)
            {
                var v = lfo.Next();
                Assert.GreaterOrEqual(v, -1.0001f);
                Assert.LessOrEqual(v, 1.0001f);
                prev = v;
            }
            Assert.AreEqual(-1f, prev, 1e-3f);
        }
    }
}
