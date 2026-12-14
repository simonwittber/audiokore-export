using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;

namespace Dffrnt.AudioKore.Tests
{
    // The three bands must recombine to the input exactly: low + mid + high = in. That is what keeps the
    // per-band trim (and the master level) honest — a band you mute is only what that band carries.
    // A tone's energy is measured as RMS power per band, since the mid and high bands carry signed
    // differences (mid = L2 - L1, high = in - L2), which absolute-value fractions misread.
    public class CrossoverTests
    {
        const int SampleRate = 48000;
        const int Warmup = SampleRate / 4; // a 0.25 s settle so the filter transients do not show in the asserts

        // Feeds a tone through a fresh crossover and returns each band's settled RMS power as a fraction
        // of the tone's power, so the result is independent of the tone's loudness.
        static (float lo, float mid, float hi) BandPower(double freq, Crossover.Params p)
        {
            var cross = new Crossover(SampleRate, p);
            var length = SampleRate;
            double lo = 0, mid = 0, hi = 0, total = 0;
            for (var i = 0; i < length; i++)
            {
                var x = freq == 0 ? 0.5 : System.Math.Sin(2.0 * System.Math.PI * freq * i / SampleRate);
                cross.Process((float)x, (float)x, out var l, out _, out var m, out _, out var h, out _);
                if (i < Warmup) continue;
                lo += l * l;
                mid += m * m;
                hi += h * h;
                total += x * x;
            }
            return ((float)(lo / total), (float)(mid / total), (float)(hi / total));
        }

        // The true contract, per sample: the three bands recombine to the input exactly (low + mid + high = in).
        // Returns the largest settled-region deviation, so a summing crossover scores ~0.
        static float MaxRecombinationError(double freq, Crossover.Params p)
        {
            var cross = new Crossover(SampleRate, p);
            var length = SampleRate;
            var max = 0f;
            for (var i = 0; i < length; i++)
            {
                var x = freq == 0 ? 0.5 : System.Math.Sin(2.0 * System.Math.PI * freq * i / SampleRate);
                cross.Process((float)x, (float)x, out var l, out _, out var m, out _, out var h, out _);
                if (i < Warmup) continue;
                max = System.Math.Max(max, System.Math.Abs(l + m + h - (float)x));
            }
            return max;
        }

        [Test]
        public void TheBandsSumBackToTheInput()
        {
            // Per sample, low + mid + high must equal the input. The settled-region max deviation is the
            // real measure; a summing crossover is exact to floating point.
            Assert.Less(MaxRecombinationError(700, Crossover.Params.Default), 1e-4f,
                "low + mid + high must recombine to the whole signal");
        }

        [Test]
        public void DcLandsInTheLowBand()
        {
            // A true low-pass passes DC (0 Hz) entirely to the low band; a high-pass would send it to the high band.
            var (lo, mid, hi) = BandPower(0, Crossover.Params.Default);
            Assert.Greater(lo, 0.99f, "DC must pass to the low band, not the high");
            Assert.Less(mid, 1e-3f);
            Assert.Less(hi, 1e-3f);
        }

        [Test]
        public void ALowToneLandsInTheLowBand()
        {
            var (lo, mid, hi) = BandPower(30, Crossover.Params.Default);
            Assert.Greater(lo, 0.9f, "a 30 Hz tone should be almost entirely in the low band");
            Assert.Less(mid, 0.1f);
            Assert.Less(hi, 0.1f);
        }

        [Test]
        public void AHighToneLandsInTheHighBand()
        {
            var (lo, mid, hi) = BandPower(12000, Crossover.Params.Default);
            Assert.Greater(hi, 0.7f, "a 12 kHz tone should be almost entirely in the high band");
            Assert.Less(lo, 0.1f);
            Assert.Less(mid, 0.3f);
        }

        [Test]
        public void BypassPutsEverythingInTheLowBand()
        {
            var p = Crossover.Params.Default;
            p.bypass = true;
            var (lo, mid, hi) = BandPower(700, p);
            Assert.AreEqual(1f, lo, 1e-3f);
            Assert.AreEqual(0f, mid, 1e-3f);
            Assert.AreEqual(0f, hi, 1e-3f);
        }
    }
}
