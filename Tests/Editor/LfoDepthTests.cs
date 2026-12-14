using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;

namespace Dffrnt.AudioKore.Tests
{
    public class LfoDepthTests
    {
        const int SampleRate = 1000;

        static (float lo, float hi) Run(Lfo.Params p, int samples)
        {
            var lfo = new Lfo(SampleRate, p);
            float lo = float.MaxValue, hi = float.MinValue;
            for (var i = 0; i < samples; i++)
            {
                var v = lfo.Next();
                lo = System.Math.Min(lo, v);
                hi = System.Math.Max(hi, v);
            }
            return (lo, hi);
        }

        [TestCase(LfoShape.Sine)]
        [TestCase(LfoShape.Triangle)]
        [TestCase(LfoShape.Saw)]
        [TestCase(LfoShape.Square)]
        [TestCase(LfoShape.SmoothRandom)]
        [TestCase(LfoShape.Pulse)]
        public void OutputStaysWithinPlusMinusDepth(LfoShape shape)
        {
            var p = Lfo.Params.Default;
            p.shape = shape;
            p.rateHz = 2f;
            p.depth = 0.3f;
            var (lo, hi) = Run(p, SampleRate * 5);
            Assert.GreaterOrEqual(lo, -0.3f - 1e-5f);
            Assert.LessOrEqual(hi, 0.3f + 1e-5f);
        }

        [Test]
        public void PulseWidthControlsTheDutyCycle()
        {
            // A narrow pulse width should spend most of the cycle low, briefly high.
            var p = Lfo.Params.Default;
            p.shape = LfoShape.Pulse;
            p.rateHz = 1f;
            p.depth = 1f;
            p.pulseWidth = 0.2f;

            var lfo = new Lfo(SampleRate, p);
            var highCount = 0;
            for (var i = 0; i < SampleRate; i++)
                if (lfo.Next() > 0f) highCount++;

            Assert.AreEqual(SampleRate * 0.2f, highCount, SampleRate * 0.02f);
        }

        [Test]
        public void ZeroDepthAndBypassGiveNoOffset()
        {
            var p = Lfo.Params.Default;
            p.depth = 0f;
            Assert.AreEqual((0f, 0f), Run(p, 500));

            p.depth = 1f;
            p.bypass = true;
            Assert.AreEqual((0f, 0f), Run(p, 500));
        }

        [Test]
        public void LerpSwitchesShapeAndBypassEvenWithASmallSlewStep()
        {
            // Regression: these used to switch only when k > 0.5, so a long slew (small k per block) froze them.
            var a = Lfo.Params.Default;
            a.shape = LfoShape.Sine;
            a.bypass = false;
            var b = a;
            b.shape = LfoShape.Square;
            b.bypass = true;

            var t = Lfo.Params.Lerp(a, b, 0.05f);
            Assert.AreEqual(LfoShape.Square, t.shape);
            Assert.IsTrue(t.bypass);
        }

        [Test]
        public void LinearTravelIsAFractionOfTheSliderRange()
        {
            // 0.2 of a 0..2000 ms slider is 400 ms.
            Assert.AreEqual(650f, SliderTravel.Offset(250f, 0.2f, 0f, 2000f), 1e-3f);
            Assert.AreEqual(0f, SliderTravel.Offset(250f, -0.5f, 0f, 2000f), 1e-3f);    // clamped at the bottom
            Assert.AreEqual(2000f, SliderTravel.Offset(1900f, 0.5f, 0f, 2000f), 1e-3f); // clamped at the top
        }

        [Test]
        public void LogTravelIsEvenInOctaves()
        {
            // The 20..20000 Hz slider spans about 9.97 octaves, so 0.1 of its travel is about one octave at any cutoff.
            var octave = 0.1f * (float)(System.Math.Log(20000.0 / 20.0) / System.Math.Log(2.0));
            Assert.AreEqual(500f * System.Math.Pow(2, octave), SliderTravel.OffsetLog(500f, 0.1f, 20f, 20000f), 0.5f);
            Assert.AreEqual(4000f * System.Math.Pow(2, octave), SliderTravel.OffsetLog(4000f, 0.1f, 20f, 20000f), 4f);
            Assert.AreEqual(20f, SliderTravel.OffsetLog(30f, -0.5f, 20f, 20000f), 1e-3f);   // clamped at the bottom
        }
    }
}
