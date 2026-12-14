using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Sources;
using NUnit.Framework;
using Unity.Collections;

namespace Dffrnt.AudioKore.Tests
{
    // Diagnostic: the output level of the texture with every effect stage bypassed.
    public class TextureLevelTests
    {
        const int SampleRate = 48000;

        // A loud-ish source: two tones peaking at ~0.9.
        static float Tone(int i)
        {
            var t = (double)i / SampleRate;
            return 0.45f * (float)(System.Math.Sin(2.0 * System.Math.PI * 440.0 * t) + System.Math.Sin(2.0 * System.Math.PI * 880.0 * t));
        }

        static float[] Render(GranularTexture.Params p, int seconds)
        {
            var table = new NativeArray<float>(SampleRate * 2, Allocator.Persistent);
            var memory = new AudioMemory(4000000, Allocator.Persistent);
            try
            {
                for (var i = 0; i < table.Length; i++) table[i] = Tone(i);
                var source = new SampleSource(table, default, 0, table.Length);
                var sources = new SourceSet(source, default, default, source);

                var texture = new GranularTexture(SampleRate, ref memory, p);
                memory.Seal();
                texture.Bind(memory);

                const int block = 512;
                var total = seconds * SampleRate;
                var output = new float[total];
                for (var start = 0; start < total; start += block)
                {
                    texture.BeginBlock();
                    var end = System.Math.Min(start + block, total);
                    for (var i = start; i < end; i++)
                    {
                        texture.Next(sources, out var left, out _);
                        output[i] = left;
                    }
                }
                return output;
            }
            finally
            {
                table.Dispose();
                memory.Dispose();
            }
        }

        static (float peak, float rms, int clamped) Measure(float[] samples, int start, int end)
        {
            var peak = 0f;
            var sum = 0f;
            var clamped = 0;
            for (var i = start; i < end; i++)
            {
                var a = System.Math.Abs(samples[i]);
                if (a > peak) peak = a;
                sum += a * a;
                if (a >= 0.9999f) clamped++;
            }
            return (peak, (float)System.Math.Sqrt(sum / (end - start)), clamped);
        }

        static GranularTexture.Params AllEffectsOff(bool limiterOn)
        {
            var p = GranularTexture.Params.Default;
            p.granular.bypass = false;
            p.compressor.bypass = true;
            p.mid.chorus.bypass = true;
            p.high.delay.bypass = true;
            p.high.flanger.bypass = true;
            p.low.compressor.bypass = true;
            p.low.crunch.bypass = true;
            p.slicer.bypass = true;
            p.reverb.bypass = true;
            p.limiter.bypass = !limiterOn;
            return p;
        }

        // Magnitude of a single frequency bin over [start, start+count) via Goertzel.
        static float Goertzel(float[] samples, int start, int count, float freq)
        {
            var w = 2.0 * System.Math.PI * freq / SampleRate;
            var cosw = (float)System.Math.Cos(w);
            var coeff = 2f * cosw;
            var c0 = 0f;
            var c1 = 0f;
            var c2 = 0f;
            for (var i = 0; i < count; i++)
            {
                c0 = samples[start + i] + coeff * c1 - c2;
                c2 = c1;
                c1 = c0;
            }
            return (float)System.Math.Sqrt(c1 * c1 + c2 * c2 - coeff * c1 * c2);
        }

        // The dB of every frequency of interest relative to the 440 Hz fundamental.
        // Harmonics (1320+) and the non-harmonic controls (1000/2000/5000) expose any
        // nonlinearity a stage adds to an otherwise clean two-tone input.
        static string Spectrum(string label, float[] samples, int start, int count)
        {
            var fundamental = Goertzel(samples, start, count, 440f);
            var freqs = new (int hz, string name)[]
            {
                (880, "2nd"), (1320, "3rd"), (1760, "4th"), (2200, "5th"),
                (2640, "6th"), (3080, "7th"), (3520, "8th"),
                (1000, "ctrl1k"), (2000, "ctrl2k"), (5000, "ctrl5k")
            };
            var parts = new System.Text.StringBuilder();
            foreach (var f in freqs)
            {
                var mag = Goertzel(samples, start, count, f.hz);
                var db = 20f * (float)System.Math.Log10(UnityEngine.Mathf.Max(mag, 1e-6f) / UnityEngine.Mathf.Max(fundamental, 1e-6f));
                parts.Append($" {f.name}={db:0}dB");
            }
            UnityEngine.Debug.Log($"[TextureSpectrum] {label}:{parts}");
            return parts.ToString();
        }

        // How much the level swells and breathes: the min/max/mean RMS over the segment.
        static void RmsSwing(string label, float[] samples, int start, int end)
        {
            var min = float.MaxValue;
            var max = 0f;
            var sum = 0f;
            var windows = 0;
            const int window = 512;
            for (var s = start; s + window <= end; s += window)
            {
                var acc = 0f;
                for (var i = s; i < s + window; i++) acc += samples[i] * samples[i];
                var rms = (float)System.Math.Sqrt(acc / window);
                min = System.Math.Min(min, rms);
                max = System.Math.Max(max, rms);
                sum += rms;
                windows++;
            }
            var mean = sum / windows;
            UnityEngine.Debug.Log($"[TextureSpectrum] {label}: rms min={min:0.000} mean={mean:0.000} max={max:0.000} swing={20 * (float)System.Math.Log10(max / System.Math.Max(min, 1e-6f))}dB");
        }

        [Test]
        public void AllEffectsOffIsSpectrallyClean()
        {
            // The user's report: it still sounds distorted at level 0.41.
            var p = AllEffectsOff(false);
            p.granular.amplitude = 0.41f;
            var off = Render(p, 2);

            // Same, with the default compressor active (the only dynamic stage left on).
            var pc = AllEffectsOff(false);
            pc.granular.amplitude = 0.41f;
            pc.compressor.bypass = false;
            var comp = Render(pc, 2);

            // The first second is grain-cloud settling; analyse the steady second after it.
            var start = SampleRate;
            var count = SampleRate;
            var offSpec = Spectrum("comp OFF", off, start, count);
            var compSpec = Spectrum("comp ON ", comp, start, count);
            RmsSwing("comp OFF", off, start, start + count);
            RmsSwing("comp ON ", comp, start, start + count);

            // Any harmonic at -35 dB or above the fundamental is audible distortion;
            // the controls must stay far below it (they are not in the input at all).
            System.Func<string, string, float> Parse = (s, key) =>
            {
                // The token is " 3rd=-62dB": find it whole, then read the number up to the 'D'.
                var i = s.IndexOf(" " + key + "=", System.StringComparison.Ordinal);
                Assert.IsTrue(i >= 0, "missing '" + key + "' in '" + s + "'");
                var numStart = i + key.Length + 2;
                var numEnd = s.IndexOf("dB", numStart, System.StringComparison.Ordinal);
                return float.Parse(s.Substring(numStart, numEnd - numStart), System.Globalization.CultureInfo.InvariantCulture);
            };
            Assert.Less(Parse(offSpec, "3rd"), -35f, "3rd harmonic audible with all effects off");
            Assert.Less(Parse(offSpec, "8th"), -35f, "8th harmonic audible with all effects off");
            Assert.Less(Parse(offSpec, "ctrl5k"), -40f, "energy at 5 kHz that is not in the input");
        }

        [Test]
        public void AllEffectsOffDoesNotRideTheClamp()
        {
            var withoutLimiter = Measure(Render(AllEffectsOff(false), 3), 48000, SampleRate * 3);
            var withLimiter = Measure(Render(AllEffectsOff(true), 3), 48000, SampleRate * 3);

            UnityEngine.Debug.Log($"[TextureLevel] limiter OFF: peak={withoutLimiter.peak:0.000} rms={withoutLimiter.rms:0.000} clamped={withoutLimiter.clamped}");
            UnityEngine.Debug.Log($"[TextureLevel] limiter ON : peak={withLimiter.peak:0.000} rms={withLimiter.rms:0.000} clamped={withLimiter.clamped}");

            // With every effect stage bypassed the output must not constantly ride the hard
            // clamp (limiter off) or the limiter ceiling (limiter on). A little peak headroom
            // is fine; constant clipping is the "always distorted" bug.
            Assert.Less(withoutLimiter.clamped, (SampleRate * 2) / 100f, "with the limiter off the output is constantly hard-clamped");
            Assert.Less(withLimiter.clamped, (SampleRate * 2) / 100f, "with the limiter on the output is constantly at the ceiling");
            Assert.Less(withoutLimiter.peak, 1f, "with the limiter off the output exceeds full scale");
        }
    }
}
