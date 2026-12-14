using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;

namespace Dffrnt.AudioKore.Tests
{
    public class StateVariableFilterTests
    {
        const int SampleRate = 48000;

        // Ratio of output RMS to input RMS for a sine at 'hz', measured after the filter has settled.
        static float Gain(FilterMode mode, float cutoffHz, float q, float hz)
        {
            var filter = new StateVariableFilter(SampleRate, new StateVariableFilter.Params { mode = mode, cutoffHz = cutoffHz, resonanceQ = q });
            double sumIn = 0, sumOut = 0;
            for (var i = 0; i < SampleRate / 2; i++)
            {
                var x = (float)System.Math.Sin(2 * System.Math.PI * hz * i / SampleRate);
                var y = filter.Process(x);
                if (i < SampleRate / 4) continue; // let it settle
                sumIn += x * x;
                sumOut += y * y;
            }
            return (float)System.Math.Sqrt(sumOut / sumIn);
        }

        [TestCase(0f)]
        [TestCase(0.3f)]
        [TestCase(0.5f)]
        public void LowResonanceIsNotSilent(float q)
        {
            // Regression: the old Chamberlin filter output exactly zero for any resonance at or below 0.5.
            Assert.Greater(Gain(FilterMode.Lowpass, 2000f, q, 100f), 0.5f);
        }

        [Test]
        public void HighCutoffPassesHighFrequencies()
        {
            // Regression: the old filter silently capped the cutoff near 6.7 kHz at default resonance.
            Assert.Greater(Gain(FilterMode.Lowpass, 18000f, 0.707f, 10000f), 0.8f);
        }

        [Test]
        public void LowpassCutsFarAboveCutoff()
        {
            Assert.Less(Gain(FilterMode.Lowpass, 500f, 0.707f, 8000f), 0.05f);
            Assert.Greater(Gain(FilterMode.Lowpass, 500f, 0.707f, 50f), 0.9f);
        }

        [Test]
        public void HighpassCutsFarBelowCutoff()
        {
            Assert.Less(Gain(FilterMode.Highpass, 4000f, 0.707f, 100f), 0.05f);
            Assert.Greater(Gain(FilterMode.Highpass, 4000f, 0.707f, 16000f), 0.9f);
        }

        [Test]
        public void StaysFiniteUnderExtremeSettings()
        {
            var filter = new StateVariableFilter(SampleRate, new StateVariableFilter.Params { mode = FilterMode.Lowpass, cutoffHz = 1000f, resonanceQ = 1f });
            var rng = new System.Random(7);
            for (var i = 0; i < SampleRate / 2; i++)
            {
                // Jump cutoff and resonance around wildly every 64 samples, including zero and very high resonance.
                if (i % 64 == 0)
                {
                    filter.p.cutoffHz = (float)(rng.NextDouble() * 30000.0);
                    filter.p.resonanceQ = (float)(rng.NextDouble() * 50.0);
                    filter.p.mode = (FilterMode)(i / 64 % 4);
                }
                var y = filter.Process((float)(rng.NextDouble() * 2.0 - 1.0));
                Assert.IsTrue(!float.IsNaN(y) && !float.IsInfinity(y), "sample " + i);
                Assert.Less(System.Math.Abs(y), 1000f, "sample " + i);
            }
        }
    }
}
