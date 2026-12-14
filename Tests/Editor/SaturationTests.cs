using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;

namespace Dffrnt.AudioKore.Tests
{
    public class SaturationTests
    {
        const int SampleRate = 48000;

        static Saturation.Params On(float driveDb, float mix, float tone = 1f) => new Saturation.Params
        {
            bypass = false,
            driveDb = driveDb,
            tone = tone,
            mix = mix
        };

        // Runs a 220 Hz sine of the given peak through the node and returns its output (left channel).
        static float[] Run(Saturation.Params p, float peak, int frames = SampleRate / 2)
        {
            var node = new Saturation(SampleRate, p);
            var output = new float[frames];
            for (var i = 0; i < frames; i++)
            {
                var x = peak * (float)System.Math.Sin(2 * System.Math.PI * 220.0 * i / SampleRate);
                node.Process(x, x, out output[i], out _);
            }
            return output;
        }

        static float Rms(float[] x, int from)
        {
            double sum = 0;
            for (var i = from; i < x.Length; i++) sum += x[i] * x[i];
            return (float)System.Math.Sqrt(sum / (x.Length - from));
        }

        // Energy at 'hz' (Goertzel), from 'from' to the end.
        static double Energy(float[] x, int from, double hz)
        {
            var w = 2 * System.Math.PI * hz / SampleRate;
            var c = 2 * System.Math.Cos(w);
            double s1 = 0, s2 = 0;
            for (var i = from; i < x.Length; i++)
            {
                var s = x[i] + c * s1 - s2;
                s2 = s1;
                s1 = s;
            }
            return s1 * s1 + s2 * s2 - c * s1 * s2;
        }

        [Test]
        public void BypassAndZeroMixPassTheSignalThrough()
        {
            var bypassed = On(18f, 1f);
            bypassed.bypass = true;
            var clean = Run(On(0f, 0f), 0.5f, 4800);
            var off = Run(bypassed, 0.5f, 4800);
            var zeroMix = Run(On(18f, 0f), 0.5f, 4800);
            for (var i = 0; i < clean.Length; i++)
            {
                var x = 0.5f * (float)System.Math.Sin(2 * System.Math.PI * 220.0 * i / SampleRate);
                Assert.AreEqual(x, off[i], 1e-6f, "bypassed " + i);
                Assert.AreEqual(x, zeroMix[i], 1e-6f, "mix 0 " + i);
            }
        }

        [Test]
        public void DriveAddsHarmonics()
        {
            var light = Run(On(0f, 1f), 0.5f);
            var heavy = Run(On(18f, 1f), 0.5f);
            var from = SampleRate / 8;
            var lightRatio = Energy(light, from, 660) / Energy(light, from, 220);
            var heavyRatio = Energy(heavy, from, 660) / Energy(heavy, from, 220);
            Assert.Greater(heavyRatio, lightRatio * 10, "the third harmonic grows with drive");
        }

        [Test]
        public void LevelMatchingKeepsTheLoudnessAsDriveRises()
        {
            var from = SampleRate / 8;
            var input = Rms(Run(On(0f, 0f), 0.3f), from);
            foreach (var drive in new[] { 6f, 12f, 24f })
            {
                var output = Rms(Run(On(drive, 1f), 0.3f), from);
                var db = 20.0 * System.Math.Log10(output / input);
                Assert.AreEqual(0.0, db, 1.0, "drive " + drive + " dB");
            }
        }

    }
}
