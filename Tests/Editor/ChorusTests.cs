using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Sources;
using NUnit.Framework;
using Unity.Collections;

namespace Dffrnt.AudioKore.Tests
{
    public class ChorusTests
    {
        const int SampleRate = 48000;

        static float[] Sine(float hz, int samples)
        {
            var buf = new float[samples];
            for (var i = 0; i < samples; i++)
                buf[i] = 0.5f * (float)System.Math.Sin(2 * System.Math.PI * hz * i / SampleRate);
            return buf;
        }

        static float Rms(float[] x, int offset, int count)
        {
            var sum = 0f;
            for (var i = 0; i < count; i++) sum += x[offset + i] * x[offset + i];
            return (float)System.Math.Sqrt(sum / count);
        }

        static float RmsDiff(float[] a, int offsetA, float[] b, int offsetB, int count)
        {
            var sum = 0f;
            for (var i = 0; i < count; i++)
            {
                var d = a[offsetA + i] - b[offsetB + i];
                sum += d * d;
            }
            return (float)System.Math.Sqrt(sum / count);
        }

        [Test]
        public void ActiveChorusChangesTheSignal()
        {
            var mem = new AudioMemory(1024, Allocator.Persistent);
            try
            {
                var p = Chorus.Params.Default;
                p.mix = 1f; // full wet: output is the modulated-delay copy only
                var chorus = new Chorus(SampleRate, ref mem, p);
                mem.Seal();
                chorus.Bind(mem);

                var input = Sine(440f, SampleRate / 2); // 0.5s
                var output = new float[input.Length];
                for (var i = 0; i < input.Length; i++)
                    chorus.Process(input[i], input[i], out output[i], out _);

                // A sweeping delay of up to depth * ~1920 samples (40ms) shifts the phase a lot, so the
                // wet signal must differ clearly from the dry one. (Skip the first line-length
                // samples: the line starts empty.)
                var diff = RmsDiff(output, 2048, input, 2048, input.Length - 2048);
                Assert.Greater(diff, 0.1f, $"chorus output too close to dry (rms diff {diff})");

                // And it must not be silent: a delay neither creates nor destroys the tone.
                var level = Rms(output, 2048, input.Length - 2048);
                Assert.Greater(level, 0.3f, $"chorus output too quiet (rms {level})");
            }
            finally { mem.Dispose(); }
        }

        [Test]
        public void BypassPassesThroughUnchanged()
        {
            var mem = new AudioMemory(1024, Allocator.Persistent);
            try
            {
                var p = Chorus.Params.Default;
                p.bypass = true;
                var chorus = new Chorus(SampleRate, ref mem, p);
                mem.Seal();
                chorus.Bind(mem);

                var input = Sine(440f, SampleRate / 2);
                var output = new float[input.Length];
                for (var i = 0; i < input.Length; i++)
                    chorus.Process(input[i], input[i], out output[i], out _);

                // The 15ms bypass fade needs ~140ms to reach the skip threshold; after that the
                // node passes the input through exactly. Check a window well past the settle.
                var offset = input.Length - 4800;
                var maxDiff = 0f;
                for (var i = offset; i < input.Length; i++)
                    maxDiff = System.Math.Max(maxDiff, System.Math.Abs(input[i] - output[i]));
                Assert.Less(maxDiff, 1e-6f, $"bypassed chorus altered the signal by {maxDiff}");
            }
            finally { mem.Dispose(); }
        }

        [Test]
        public void DepthChangeIsClickFree()
        {
            // Regression: a hard depth jump used to move the fractional read position
            // instantly, clicking. The depth must now slew (~20ms one-pole).
            var mem = new AudioMemory(1024, Allocator.Persistent);
            try
            {
                var p = Chorus.Params.Default;
                p.mix = 1f; // full wet maximises sensitivity to read-position jumps
                var chorus = new Chorus(SampleRate, ref mem, p);
                mem.Seal();
                chorus.Bind(mem);

                const int total = SampleRate / 2; // 0.5s
                var output = new float[total];
                for (var i = 0; i < total; i++)
                {
                    if (i == total / 2) p.depth = 1f; // hard jump mid-stream: 0.3 -> 1.0
                    chorus.p = p;
                    var s = 0.5f * (float)System.Math.Sin(2 * System.Math.PI * 440f * i / SampleRate);
                    chorus.Process(s, s, out output[i], out _);
                }

                // Steady-state sample-to-sample slope of the tone is ~0.03; a click-free slew
                // keeps every step around the jump well below that order. An unsmoothed jump
                // would spike by up to the full amplitude in one sample.
                var maxDelta = 0f;
                for (var i = total / 2 - 480; i < total / 2 + 4800 && i + 1 < total; i++)
                    maxDelta = System.Math.Max(maxDelta, System.Math.Abs(output[i + 1] - output[i]));
                Assert.Less(maxDelta, 0.15f, $"depth jump clicked (max sample delta {maxDelta})");
            }
            finally { mem.Dispose(); }
        }

        [Test]
        public void ChorusParamAffectsCompositeOutput()
        {
            // Regression: GranularTexture serialises a Chorus.Params but must actually run it.
            // Two identical composites, one with the chorus bypassed: their outputs must differ.
            var memA = new AudioMemory(1024, Allocator.Persistent);
            var memB = new AudioMemory(1024, Allocator.Persistent);
            try
            {
                var paramsA = GranularTexture.Params.Default;
                var paramsB = GranularTexture.Params.Default;
                paramsB.mid.chorus.bypass = true;

                // One shared source for both composites (read-only here).
                var srcLen = SampleRate / 4;
                var a = new NativeArray<float>(srcLen, Allocator.Temp);
                var b = new NativeArray<float>(srcLen, Allocator.Temp);
                for (var i = 0; i < srcLen; i++)
                    a[i] = b[i] = 0.3f * (float)System.Math.Sin(2 * System.Math.PI * 220f * i / SampleRate);
                var source = new SampleSource(a, b, activeSlot: 0, length: srcLen);

                var texA = new GranularTexture(SampleRate, ref memA, paramsA);
                memA.Seal();
                texA.Bind(memA);
                var texB = new GranularTexture(SampleRate, ref memB, paramsB);
                memB.Seal();
                texB.Bind(memB);

                const int frames = SampleRate / 4; // 0.25s, well past any startup transients
                var outA = new float[frames];
                var outB = new float[frames];
                for (var i = 0; i < frames; i++)
                {
                    texA.BeginBlock();
                    texA.Next(source, out outA[i], out _);
                    texB.BeginBlock();
                    texB.Next(source, out outB[i], out _);
                }

                var offset = SampleRate / 8; // skip startup (grain seeding, empty delay lines)
                var diff = RmsDiff(outA, offset, outB, offset, frames - offset);
                Assert.Greater(diff, 0.01f, $"chorus bypass made no difference in the composite (rms diff {diff})");
            }
            finally
            {
                memA.Dispose();
                memB.Dispose();
            }
        }
    }
}
