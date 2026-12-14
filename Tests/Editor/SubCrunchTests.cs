using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;

namespace Dffrnt.AudioKore.Tests
{
    public class SubCrunchTests
    {
        const int SampleRate = 48000;

        static SubCrunch.Params On(float driveDb, float mix, float tone = 1f, float grit = 0f, WaveshapeMode shape = WaveshapeMode.Fold) => new SubCrunch.Params
        {
            bypass = false,
            driveDb = driveDb,
            tone = tone,
            mix = mix,
            grit = grit,
            shape = shape
        };

        // Runs a 220 Hz sine of the given peak through the node and returns its output (left channel).
        static float[] Run(SubCrunch.Params p, float peak, int frames = SampleRate / 2)
        {
            var node = new SubCrunch(SampleRate, p);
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
            var zeroMix = Run(On(18f, 0f, grit: 1f), 0.5f, 4800);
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
            var heavy = Run(On(24f, 1f), 0.5f);
            var from = SampleRate / 8;
            var lightRatio = Energy(light, from, 660) / Energy(light, from, 220);
            var heavyRatio = Energy(heavy, from, 660) / Energy(heavy, from, 220);
            Assert.Greater(heavyRatio, lightRatio * 10, "the third harmonic grows with drive");
            Assert.Greater(heavyRatio, 0.01, "the heavy drive produces a real third harmonic");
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
                Assert.AreEqual(0.0, db, 1.5, "drive " + drive + " dB");
            }
        }

        [Test]
        public void GritIsSilentAtZeroInput()
        {
            // The grit is keyed by the sub's level, so with no input the dust must not appear.
            var node = new SubCrunch(SampleRate, On(18f, 1f, grit: 1f));
            double sum = 0;
            for (var i = 0; i < SampleRate / 2; i++)
            {
                node.Process(0f, 0f, out var l, out var r);
                sum += (double)l * l + (double)r * r;
            }
            Assert.Less(sum, 1e-8, "grit is level-keyed, so silence stays silent");
        }

        [Test]
        public void GritAddsNoiseAtSignalLevel()
        {
            // With a steady input, full grit must add measurable in-band energy beyond the clean crunch.
            var clean = Run(On(24f, 1f, grit: 0f), 0.3f);
            var gritty = Run(On(24f, 1f, grit: 1f), 0.3f);
            var from = SampleRate / 8;
            var diffRms = 0.0;
            for (var i = from; i < clean.Length; i++)
            {
                var d = gritty[i] - clean[i];
                diffRms += (double)d * d;
            }
            diffRms = (float)System.Math.Sqrt(diffRms / (clean.Length - from));
            Assert.Greater(diffRms, 0.001, "grit adds audible dust at signal level");
        }

        [Test]
        public void LerpSnapsBypassAndMixesGrit()
        {
            var a = new SubCrunch.Params { bypass = true, grit = 0f, driveDb = 0f };
            var b = new SubCrunch.Params { bypass = false, grit = 1f, driveDb = 20f };
            var mid = SubCrunch.Params.Lerp(a, b, 0.5f);
            Assert.IsFalse(mid.bypass, "halfway to an active side is not bypassed");
            Assert.AreEqual(0.5f, mid.grit, 1e-4f, "grit blends");
            Assert.AreEqual(10f, mid.driveDb, 1e-4f, "drive blends");

            var back = SubCrunch.Params.Lerp(a, b, 1f);
            Assert.IsFalse(back.bypass);
            Assert.AreEqual(1f, back.grit, 1e-4f, "fully to b keeps b's grit");
        }

        [Test]
        public void CompositeRunsTheCrunch()
        {
            // GranularTexture must actually run its low-band crunch: the same preset with it on and off must sound different.
            var memA = new AudioMemory(1024, Unity.Collections.Allocator.Persistent);
            var memB = new AudioMemory(1024, Unity.Collections.Allocator.Persistent);
            var table = new Unity.Collections.NativeArray<float>(SampleRate / 4, Unity.Collections.Allocator.Persistent);
            try
            {
                for (var i = 0; i < table.Length; i++) table[i] = 0.3f * (float)System.Math.Sin(2 * System.Math.PI * 55.0 * i / SampleRate);
                var source = new Sources.SampleSource(table, default, 0, table.Length);

                var off = GranularTexture.Params.Default;
                Assert.IsTrue(off.low.crunch.bypass, "new presets start with the crunch off");
                var on = off;
                on.low.crunch = On(24f, 1f, grit: 1f);

                var a = new GranularTexture(SampleRate, ref memA, off);
                memA.Seal();
                a.Bind(memA);
                var b = new GranularTexture(SampleRate, ref memB, on);
                memB.Seal();
                b.Bind(memB);

                double diff = 0;
                for (var i = 0; i < SampleRate / 4; i++)
                {
                    if (i % 256 == 0)
                    {
                        a.BeginBlock();
                        b.BeginBlock();
                    }
                    a.Next(source, out var la, out _);
                    b.Next(source, out var lb, out _);
                    if (i >= SampleRate / 8) diff += (la - lb) * (la - lb);
                }
                Assert.Greater(System.Math.Sqrt(diff / (SampleRate / 8)), 0.005);
            }
            finally
            {
                memA.Dispose();
                memB.Dispose();
                table.Dispose();
            }
        }
    }
}
