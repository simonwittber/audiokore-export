using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;

namespace Dffrnt.AudioKore.Tests
{
    public class StereoWidenerTests
    {
        const int SampleRate = 48000;

        // Runs half a second of a stereo signal through the widener and returns the last quarter second of output.
        static (float[] l, float[] r) Run(StereoWidener.Params p, System.Func<int, float> left, System.Func<int, float> right)
        {
            var widener = new StereoWidener(SampleRate, p);
            var n = SampleRate / 4;
            var outL = new float[n];
            var outR = new float[n];
            for (var i = 0; i < SampleRate / 2; i++)
            {
                widener.Process(left(i), right(i), out var l, out var r);
                if (i >= SampleRate / 2 - n) { outL[i - (SampleRate / 2 - n)] = l; outR[i - (SampleRate / 2 - n)] = r; }
            }
            return (outL, outR);
        }

        static float Sine(float hz, int i) => (float)System.Math.Sin(2 * System.Math.PI * hz * i / SampleRate);

        static float Rms(float[] x)
        {
            double sum = 0;
            foreach (var v in x) sum += v * v;
            return (float)System.Math.Sqrt(sum / x.Length);
        }

        [Test]
        public void ZeroedParamsFromAnOlderPresetLeaveTheSoundUnchanged()
        {
            // width 0 = unchanged, bassMonoHz 0 = bass mono off.
            var (l, r) = Run(default, i => Sine(440f, i), i => 0.3f * Sine(97f, i));
            for (var i = 0; i < l.Length; i++)
            {
                var j = i + SampleRate / 4;
                Assert.AreEqual(Sine(440f, j), l[i], 1e-5f);
                Assert.AreEqual(0.3f * Sine(97f, j), r[i], 1e-5f);
            }
        }

        [Test]
        public void MinusOneIsMono()
        {
            var (l, r) = Run(new StereoWidener.Params { width = -1f }, i => Sine(440f, i), i => 0.2f * Sine(660f, i));
            for (var i = 0; i < l.Length; i++) Assert.AreEqual(l[i], r[i], 1e-6f);
        }

        [Test]
        public void MonoInputStaysUnchangedAtAnyWidth()
        {
            var (l, r) = Run(new StereoWidener.Params { width = 1f, bassMonoHz = 120f }, i => Sine(300f, i), i => Sine(300f, i));
            for (var i = 0; i < l.Length; i++)
            {
                var expected = Sine(300f, i + SampleRate / 4);
                Assert.AreEqual(expected, l[i], 1e-5f);
                Assert.AreEqual(expected, r[i], 1e-5f);
            }
        }

        [Test]
        public void PlusOneDoublesTheSideAboveTheBassMonoCutoff()
        {
            // Pure side signal (L = -R) at 2 kHz, well above a 120 Hz bass-mono cutoff: the side should come out doubled.
            var (l, _) = Run(new StereoWidener.Params { width = 1f, bassMonoHz = 120f }, i => 0.25f * Sine(2000f, i), i => -0.25f * Sine(2000f, i));
            Assert.AreEqual(2f, Rms(l) / (0.25f / (float)System.Math.Sqrt(2)), 0.03f);
        }

        [Test]
        public void BassMonoRemovesLowSideContent()
        {
            // Pure side signal at 30 Hz with a 200 Hz bass-mono cutoff: most of it is removed (12 dB/oct, about -33 dB here).
            var (l, r) = Run(new StereoWidener.Params { width = 0f, bassMonoHz = 200f }, i => 0.5f * Sine(30f, i), i => -0.5f * Sine(30f, i));
            var reduction = Rms(l) / (0.5f / (float)System.Math.Sqrt(2));
            Assert.Less(reduction, 0.1f);
            Assert.Less(Rms(r) / (0.5f / (float)System.Math.Sqrt(2)), 0.1f);
        }

        [Test]
        public void BypassPassesInputThrough()
        {
            var (l, r) = Run(new StereoWidener.Params { bypass = true, width = -1f }, i => Sine(440f, i), i => 0f);
            Assert.AreEqual(Sine(440f, SampleRate / 4 + 10), l[10], 1e-6f);
            Assert.AreEqual(0f, r[10], 1e-6f);
        }
    }
}
