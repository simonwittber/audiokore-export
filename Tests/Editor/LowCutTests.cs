using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;

namespace Dffrnt.AudioKore.Tests
{
    public class LowCutTests
    {
        const int SampleRate = 48000;

        // Ratio of output RMS to input RMS (left channel) for a sine at 'hz', measured after the filter has settled.
        static float Gain(float cutoffHz, float hz, bool bypass = false)
        {
            var cut = new LowCut(SampleRate, new LowCut.Params { cutoffHz = cutoffHz, bypass = bypass });
            double sumIn = 0, sumOut = 0;
            for (var i = 0; i < SampleRate; i++)
            {
                var x = (float)System.Math.Sin(2 * System.Math.PI * hz * i / SampleRate);
                cut.Process(x, x, out var y, out _);
                if (i < SampleRate / 2) continue; // let it settle
                sumIn += x * x;
                sumOut += y * y;
            }
            return (float)System.Math.Sqrt(sumOut / sumIn);
        }

        static float Db(float gain) => 20f * (float)System.Math.Log10(System.Math.Max(1e-9, gain));

        [Test]
        public void PassesHighFrequenciesUnchanged()
        {
            Assert.AreEqual(0f, Db(Gain(80f, 1000f)), 0.1f);
        }

        [Test]
        public void CutoffIsAtMinusThreeDb()
        {
            Assert.AreEqual(-3f, Db(Gain(160f, 160f)), 0.3f);
        }

        [Test]
        public void SlopeIsTwentyFourDbPerOctave()
        {
            // 4th-order Butterworth: one octave below the cutoff is about -24 dB, two octaves about -48 dB.
            Assert.AreEqual(-24f, Db(Gain(200f, 100f)), 1f);
            Assert.AreEqual(-48f, Db(Gain(400f, 100f)), 1.5f);
        }

        [Test]
        public void StronglyReducesRumble()
        {
            Assert.Less(Db(Gain(80f, 30f)), -30f);
        }

        [Test]
        public void BypassPassesInputThrough()
        {
            Assert.AreEqual(1f, Gain(200f, 30f, bypass: true), 1e-4f);
        }
    }
}
