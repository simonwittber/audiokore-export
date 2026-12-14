using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;
using Unity.Collections;

namespace Dffrnt.AudioKore.Tests
{
    public class LimiterTests
    {
        const int SampleRate = 48000;

        // Builds a bound Limiter in its own arena. The caller must Dispose the returned memory.
        static Limiter Build(Limiter.Params p, out AudioMemory memory)
        {
            memory = new AudioMemory(2048, Allocator.Persistent);
            var limiter = new Limiter(SampleRate, ref memory, p);
            memory.Seal();
            limiter.Bind(memory);
            return limiter;
        }

        [TestCase(-1f)]
        [TestCase(-6f)]
        [TestCase(0f)]
        public void OutputNeverExceedsCeiling(float ceilingDb)
        {
            var p = Limiter.Params.Default;
            p.ceilingDb = ceilingDb;
            var limiter = Build(p, out var memory);
            var ceiling = (float)System.Math.Pow(10.0, ceilingDb / 20.0);

            try
            {
                // Loud noise with occasional much louder spikes, well past the ceiling.
                var rng = new System.Random(1234);
                for (var i = 0; i < SampleRate / 2; i++)
                {
                    var scale = i % 997 == 0 ? 8f : 2f;
                    var inL = (float)(rng.NextDouble() * 2.0 - 1.0) * scale;
                    var inR = (float)(rng.NextDouble() * 2.0 - 1.0) * scale;
                    limiter.Process(inL, inR, out var outL, out var outR);

                    Assert.LessOrEqual(System.Math.Abs(outL), ceiling + 1e-5f, "left at sample " + i);
                    Assert.LessOrEqual(System.Math.Abs(outR), ceiling + 1e-5f, "right at sample " + i);
                }
            }
            finally
            {
                memory.Dispose();
            }
        }

        [Test]
        public void QuietSignalPassesUnchanged()
        {
            var limiter = Build(Limiter.Params.Default, out var memory);
            try
            {
                for (var i = 0; i < 4800; i++)
                {
                    var x = 0.25f * (float)System.Math.Sin(2 * System.Math.PI * 440 * i / SampleRate);
                    limiter.Process(x, -x, out var outL, out var outR);
                    Assert.AreEqual(x, outL, 1e-6f);
                    Assert.AreEqual(-x, outR, 1e-6f);
                }
            }
            finally
            {
                memory.Dispose();
            }
        }

        [Test]
        public void BypassPassesSignalThrough()
        {
            var p = Limiter.Params.Default;
            p.bypass = true;
            var limiter = Build(p, out var memory);

            try
            {
                // Let the bypass fade settle, then check a loud sample comes out untouched.
                for (var i = 0; i < 12000; i++) limiter.Process(0f, 0f, out _, out _);
                limiter.Process(3f, -3f, out var outL, out var outR);
                Assert.AreEqual(3f, outL, 1e-6f);
                Assert.AreEqual(-3f, outR, 1e-6f);
            }
            finally
            {
                memory.Dispose();
            }
        }

        [Test]
        public void DriveIncreasesLoudnessWhileStayingNearTheCeiling()
        {
            // A loudness-maximiser setting: heavy drive with a short lookahead.
            var p = Limiter.Params.Default;
            p.ceilingDb = -1f;
            p.driveDb = 12f;
            p.lookaheadMs = 5f;
            var limiter = Build(p, out var memory);
            var ceiling = (float)System.Math.Pow(10.0, p.ceilingDb / 20.0);

            try
            {
                const int frames = SampleRate / 4;
                double sum = 0;
                var maxAbs = 0f;
                for (var i = 0; i < frames; i++)
                {
                    var x = 0.3f * (float)System.Math.Sin(2 * System.Math.PI * 220.0 * i / SampleRate);
                    limiter.Process(x, x, out var outL, out _);
                    if (i > frames / 4) // past the lookahead settling, well into steady state
                    {
                        sum += outL * outL;
                        maxAbs = System.Math.Max(maxAbs, System.Math.Abs(outL));
                    }
                }
                var rms = System.Math.Sqrt(sum / (frames - frames / 4));

                // A 220 Hz sine at -1 dB ceiling has rms/peak = 1/sqrt(2), so it should sit close to the ceiling.
                Assert.Greater(rms, ceiling * 0.6, "drive should push a quiet tone up close to the ceiling");
                Assert.LessOrEqual(maxAbs, ceiling * 1.05f, "even with drive, the output should stay near the ceiling");
            }
            finally
            {
                memory.Dispose();
            }
        }
    }
}
