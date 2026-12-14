using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;

namespace Dffrnt.AudioKore.Tests
{
    public class FormantTests
    {
        const int SampleRate = 48000;

        static Formant.Params On(FormantVoice voice = FormantVoice.Tenor, float vowel = 0f, float shift = 0f, float resonance = 0.5f, float mix = 1f)
            => new Formant.Params { bypass = false, voice = voice, vowel = vowel, shift = shift, resonance = resonance, mix = mix };

        static float Sines(int i, params double[] hz)
        {
            double sum = 0;
            foreach (var f in hz) sum += System.Math.Sin(2 * System.Math.PI * f * i / SampleRate);
            return (float)(0.3 * sum);
        }

        // Runs the node and returns its left output. The signal gets the sample index.
        static float[] Run(Formant.Params p, System.Func<int, float> signal, int frames = SampleRate / 2)
        {
            var node = new Formant(SampleRate, p);
            var output = new float[frames];
            for (var i = 0; i < frames; i++)
            {
                var x = signal(i);
                node.Process(x, x, out output[i], out _);
            }
            return output;
        }

        // The same pseudo-random noise every call.
        static System.Func<int, float> Noise()
        {
            var state = 12345u;
            return _ =>
            {
                state = state * 1664525u + 1013904223u;
                return ((state >> 8) / (float)(1 << 24) * 2f - 1f) * 0.3f;
            };
        }

        static double Rms(float[] x, int from)
        {
            double sum = 0;
            for (var i = from; i < x.Length; i++) sum += x[i] * x[i];
            return System.Math.Sqrt(sum / (x.Length - from));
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
            var bypassed = On();
            bypassed.bypass = true;

            var off = Run(bypassed, i => Sines(i, 220), 4800);
            var zeroMix = Run(On(mix: 0f), i => Sines(i, 220), 4800);
            for (var i = 0; i < off.Length; i++)
            {
                var x = Sines(i, 220);
                Assert.AreEqual(x, off[i], 1e-6f, "bypassed " + i);
                Assert.AreEqual(x, zeroMix[i], 1e-6f, "mix 0 " + i);
            }
        }

        [Test]
        public void APresetSavedBeforeTheNodeExistedIsTransparent()
        {
            // An old preset has no formant stored, so every field reads as zero (on, but with nothing mixed in).
            var old = new Formant.Params();
            var output = Run(old, i => Sines(i, 220), 4800);
            for (var i = 0; i < output.Length; i++) Assert.AreEqual(Sines(i, 220), output[i], 1e-6f);
        }

        [Test]
        public void APeakPassesItsOwnFrequencyAndRejectsAFarOne()
        {
            // Tenor A has its first peak at 650 Hz and nothing near 8 kHz.
            var atPeak = Run(On(vowel: 0f), i => Sines(i, 650));
            var far = Run(On(vowel: 0f), i => Sines(i, 8000));
            Assert.Greater(Rms(atPeak, SampleRate / 4), 3.0 * Rms(far, SampleRate / 4));
        }

        [Test]
        public void TheVowelMorphMovesThePeaks()
        {
            // Two tones: 650 Hz sits on the first peak of A, and 1870 Hz on the second peak of I.
            System.Func<int, float> tones = i => Sines(i, 650, 1870);
            var from = SampleRate / 4;

            var a = Run(On(vowel: 0f), tones);
            var i2 = Run(On(vowel: 0.5f), tones);

            Assert.Greater(Energy(a, from, 650) / Energy(a, from, 1870), 10.0, "A favours 650 Hz");
            Assert.Less(Energy(i2, from, 650) / Energy(i2, from, 1870), 1.0, "I favours 1870 Hz");
        }

        [Test]
        public void TheShiftMovesEveryPeakTogether()
        {
            // At shift 0 the tenor A peaks sit at 650 and 1080 Hz, so 1300 Hz is off a peak. One octave up puts the first peak on 1300 Hz.
            System.Func<int, float> tones = i => Sines(i, 1080, 1300);
            var from = SampleRate / 4;

            var flat = Run(On(vowel: 0f, shift: 0f), tones);
            var up = Run(On(vowel: 0f, shift: 1f), tones);

            Assert.Less(Energy(flat, from, 1300) / Energy(flat, from, 1080), 0.5);
            Assert.Greater(Energy(up, from, 1300) / Energy(up, from, 1080), 2.0);
        }

        [Test]
        public void EveryVoiceAndVowelSoundsDifferent()
        {
            var seen = new System.Collections.Generic.List<float[]>();
            foreach (FormantVoice voice in System.Enum.GetValues(typeof(FormantVoice)))
            foreach (var vowel in new[] { 0f, 0.25f, 0.5f, 0.75f, 1f })
                seen.Add(Run(On(voice, vowel), Noise(), 6000));

            for (var a = 0; a < seen.Count; a++)
            for (var b = a + 1; b < seen.Count; b++)
            {
                double diff = 0;
                for (var i = 3000; i < 6000; i++) diff += System.Math.Abs(seen[a][i] - seen[b][i]);
                Assert.Greater(diff / 3000, 1e-3, "settings " + a + " and " + b + " sound the same");
            }
        }

        [Test]
        public void LevelMatchingKeepsTheLoudness()
        {
            foreach (var vowel in new[] { 0f, 0.25f, 0.5f, 0.75f, 1f })
            {
                var input = Rms(Run(On(mix: 0f), Noise()), SampleRate / 4);
                var output = Rms(Run(On(vowel: vowel), Noise()), SampleRate / 4);
                var db = 20.0 * System.Math.Log10(output / input);
                Assert.AreEqual(0.0, db, 9.0, "vowel " + vowel); // the boost is capped at 18 dB, so the narrowest vowels (I) end about 8 dB quiet on white noise
            }
        }

        [Test]
        public void ExtremeSettingsStayFinite()
        {
            foreach (FormantVoice voice in System.Enum.GetValues(typeof(FormantVoice)))
            foreach (var shift in new[] { -1f, 1f })
            foreach (var resonance in new[] { 0f, 1f })
            {
                var output = Run(On(voice, 0.5f, shift, resonance), Noise(), 12000);
                foreach (var x in output)
                {
                    Assert.IsTrue(float.IsFinite(x));
                    Assert.Less(System.Math.Abs(x), 20f);
                }
            }
        }

        [Test]
        public void TheVoiceSnapsAndTheRestSlide()
        {
            var a = On(FormantVoice.Soprano, 0f, -1f, 0f, 1f);
            var b = On(FormantVoice.Bass, 1f, 1f, 1f, 1f);

            var t = Formant.Params.Lerp(a, b, 0.25f);
            Assert.AreEqual(FormantVoice.Bass, t.voice);
            Assert.AreEqual(0.25f, t.vowel, 1e-6f);
            Assert.AreEqual(-0.5f, t.shift, 1e-6f);
            Assert.AreEqual(0.25f, t.resonance, 1e-6f);
        }

    }
}
