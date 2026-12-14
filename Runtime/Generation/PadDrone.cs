using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Generation
{
    // A PADSYNTH loop whose vowel travels A, E, I, O, U and back to A over the length of the loop.
    // The path is split into keys: each key is a full loop with the vowel at one point on the path.
    // Neighbouring keys are blended over time, so the sound moves smoothly between them.
    // Every key uses the same phases, so a blend between two keys is a smooth move between their spectra.
    // Optionally, two voices are baked a few cents apart, one up and one down, so the drone sounds like several singers.
    public static class PadDrone
    {
        public const int MinStepsPerVowel = 1;

        const float k_Peak = 0.99f; // Same peak as PadGenerator.

        // Fills output with one loop of the drone.
        // The loop wraps cleanly, so it can repeat.
        // stepsPerVowel sets how many keys each vowel is split into (at least 1).
        // More steps give a smoother glide.
        // detuneCents sets how far apart the two voices sit (half up, half down). 0 bakes a single voice.
        // onProgress receives a value from 0 to 1 as keys are rendered. It is called on the thread that runs the bake.
        public static void Generate(in PadParameters parameters, int stepsPerVowel, NativeArray<float> output, float detuneCents = 0f,
            Action<float> onProgress = null)
        {
            var n = output.Length;

            if (!Fft.IsPowerOfTwo(n))
                throw new ArgumentException($"Table size must be a power of two, was {n}.", nameof(output));

            if (n < PadGenerator.MinTableSize)
                throw new ArgumentException($"Table size must be at least {PadGenerator.MinTableSize}, was {n}.", nameof(output));

            if (parameters.sampleRate <= 0f)
                throw new ArgumentException("Sample rate must be positive.", nameof(parameters));

            var steps = math.max(MinStepsPerVowel, stepsPerVowel);
            var keys = PadShaping.Vowels * steps;
            var half = n >> 1;
            var detune = math.max(0f, detuneCents);
            var voices = detune > 0f ? 2 : 1;

            var amplitudes = new NativeArray<float>(PadGenerator.HarmonicCount(parameters), Allocator.TempJob);
            var harmonics = new NativeArray<float>(half, Allocator.TempJob);
            var spectrumA = new NativeArray<float>(half, Allocator.TempJob);
            var spectrumB = new NativeArray<float>(half, Allocator.TempJob);
            var real = new NativeArray<float>(n, Allocator.TempJob);
            var imaginary = new NativeArray<float>(n, Allocator.TempJob);
            var loops = new NativeArray<float>(keys * n, Allocator.TempJob);
            var voice = new NativeArray<float>(n, Allocator.TempJob);

            try
            {
                PadGenerator.Harmonics(parameters, amplitudes);

                // Silence is the same for both voices, so one check covers them all.
                if (!PadGenerator.HasNotes(parameters))
                {
                    Silence(output);
                    return;
                }

                // Each voice is a full morph of its own. The voices are then averaged, so the level stays the same
                // as for one voice.
                var weight = 1f / math.sqrt(voices);
                Silence(output);

                // One step per key render.
                var totalSteps = voices * keys;
                var doneSteps = 0;
                void Step()
                {
                    doneSteps++;
                    onProgress?.Invoke((float)doneSteps / totalSteps);
                }

                for (var v = 0; v < voices; v++)
                {
                    var cents = voices == 1 ? 0f : (v == 0 ? -0.5f : 0.5f) * detune;
                    PadGenerator.HarmonicSpectrum(parameters, amplitudes, harmonics, cents);

                    RenderKeys(parameters, amplitudes, harmonics, keys, steps, spectrumA, spectrumB, real, imaginary, loops, Step);

                    // Each key owns one part of the voice, blended from its loop into the next one.
                    for (var key = 0; key < keys; key++)
                        new BlendJob { loops = loops, output = voice, key = key, keys = keys }.Schedule().Complete();

                    new AccumulateJob { output = output, voice = voice, weight = weight }.Schedule().Complete();
                }

                // Peak-normalise the finished loop, as PadGenerator does for a single loop.
                new PeakNormaliseJob { data = output, peak = k_Peak }.Schedule().Complete();
            }
            finally
            {
                amplitudes.Dispose();
                harmonics.Dispose();
                spectrumA.Dispose();
                spectrumB.Dispose();
                real.Dispose();
                imaginary.Dispose();
                loops.Dispose();
                voice.Dispose();
            }
        }

        // Renders the loop for every key into loops: key k starts at k * loop length.
        // Keys go in pairs. One complex inverse FFT gives two real loops: the first key in the real part, the second in the imaginary part.
        static void RenderKeys(in PadParameters parameters, NativeArray<float> amplitudes, NativeArray<float> harmonics, int keys, int steps,
            NativeArray<float> spectrumA, NativeArray<float> spectrumB, NativeArray<float> real, NativeArray<float> imaginary,
            NativeArray<float> loops, Action step)
        {
            for (var key = 0; key < keys; key += 2)
            {
                var second = key + 1 < keys ? key + 1 : -1;

                RenderSpectrum(parameters, amplitudes, harmonics, key, steps, spectrumA);
                step();

                if (second >= 0)
                {
                    RenderSpectrum(parameters, amplitudes, harmonics, second, steps, spectrumB);
                    step();
                }
                else
                {
                    new FillJob { data = spectrumB, value = 0f }.Schedule().Complete();
                }

                new PackJob { a = spectrumA, b = spectrumB, seed = parameters.seed, real = real, imaginary = imaginary }.Schedule().Complete();
                new InverseFftJob { real = real, imaginary = imaginary }.Schedule().Complete();
                new UnpackJob { real = real, imaginary = imaginary, loops = loops, first = key, second = second }.Schedule().Complete();
            }
        }

        // Builds the spectrum of one key, scaled to the same power as every other key before the blend.
        // This keeps the loudness steady as the vowel changes.
        static void RenderSpectrum(in PadParameters parameters, NativeArray<float> amplitudes, NativeArray<float> harmonics, int key, int steps,
            NativeArray<float> spectrum)
        {
            var from = key / steps;
            var vowel = PadShaping.Vowel.Between(from, (from + 1) % PadShaping.Vowels, (float)(key % steps) / steps);

            // The power of a loop with random phases is the sum of its squared bin amplitudes.
            // A silent key has an all-zero spectrum, so its gain is 0 and its loop stays silent.
            var audible = PadGenerator.ShapeSpectrum(parameters, amplitudes, harmonics, spectrum, vowel, out var power);
            var gain = audible ? 1f / math.sqrt(power) : 0f;
            new ScaleJob { data = spectrum, factor = gain }.Schedule().Complete();
        }

        // Packs two spectra into one complex spectrum: spectrumA gives the real part and spectrumB the imaginary part.
        // Each spectrum gets the same phases that PadGenerator's phase job gives it, so each key sounds the same as it would alone.
        [BurstCompile]
        struct PackJob : IJob
        {
            [ReadOnly] public NativeArray<float> a;
            [ReadOnly] public NativeArray<float> b;
            public NativeArray<float> real;
            public NativeArray<float> imaginary;
            public uint seed;

            public void Execute()
            {
                var n = real.Length;
                var half = a.Length;

                var randomA = new Unity.Mathematics.Random(seed == 0u ? 1u : seed);
                var randomB = new Unity.Mathematics.Random(seed == 0u ? 1u : seed);

                for (var i = 0; i < n; i++)
                {
                    real[i] = 0f;
                    imaginary[i] = 0f;
                }

                for (var i = 1; i < half; i++)
                {
                    // Each spectrum is X = (xr, xi) and Y = (yr, yi) at bin i. Bins with no amplitude take no random phase, as in PhaseJob.
                    var xr = 0f;
                    var xi = 0f;
                    if (a[i] > 0f)
                    {
                        math.sincos(randomA.NextFloat(0f, 2f * math.PI), out var sin, out var cos);
                        xr = a[i] * cos;
                        xi = a[i] * sin;
                    }

                    var yr = 0f;
                    var yi = 0f;
                    if (b[i] > 0f)
                    {
                        math.sincos(randomB.NextFloat(0f, 2f * math.PI), out var sin, out var cos);
                        yr = b[i] * cos;
                        yi = b[i] * sin;
                    }

                    // Z = X + iY at bin i. At the mirrored bin n - i, both spectra are conjugated, so Z = conj(X) + i conj(Y).
                    real[i] = xr - yi;
                    imaginary[i] = xi + yr;
                    real[n - i] = xr + yi;
                    imaginary[n - i] = yr - xi;
                }
            }
        }

        [BurstCompile(DisableSafetyChecks = true)]
        struct InverseFftJob : IJob
        {
            public NativeArray<float> real;
            public NativeArray<float> imaginary;

            public void Execute() => Fft.Transform(real, imaginary, true);
        }

        // Copies the real part of the transform into the first key's loop, and the imaginary part into the second key's loop.
        [BurstCompile]
        struct UnpackJob : IJob
        {
            [ReadOnly] public NativeArray<float> real;
            [ReadOnly] public NativeArray<float> imaginary;
            public NativeArray<float> loops;
            public int first;
            public int second; // -1 when there is no second key

            public void Execute()
            {
                var n = real.Length;

                for (var i = 0; i < n; i++) loops[first * n + i] = real[i];
                if (second < 0) return;

                for (var i = 0; i < n; i++) loops[second * n + i] = imaginary[i];
            }
        }

        // Writes the part of a voice that belongs to one key.
        // The weight moves in a straight line from the key's loop to the next key's loop, and the last key wraps back to the first.
        [BurstCompile]
        struct BlendJob : IJob
        {
            [ReadOnly] public NativeArray<float> loops;
            public NativeArray<float> output;
            public int key;
            public int keys;

            public void Execute()
            {
                var n = output.Length;
                var current = key * n;
                var upcoming = (key + 1) % keys * n;

                // Each key owns the samples from its anchor (key * n / keys, rounded up).
                // The next key's anchor ends the range.
                var start = (key * n + keys - 1) / keys;
                var end = ((key + 1) * n + keys - 1) / keys;

                for (var i = start; i < end; i++)
                {
                    var weight = (float)(i * keys - key * n) / n;
                    output[i] = math.lerp(loops[current + i], loops[upcoming + i], weight);
                }
            }
        }

        static void Silence(NativeArray<float> loop)
        {
            new FillJob { data = loop, value = 0f }.Schedule().Complete();
        }

        // Scales every value of a spectrum or loop by one factor.
        [BurstCompile]
        struct ScaleJob : IJob
        {
            public NativeArray<float> data;
            public float factor;

            public void Execute()
            {
                for (var i = 0; i < data.Length; i++) data[i] *= factor;
            }
        }

        [BurstCompile]
        struct FillJob : IJob
        {
            public NativeArray<float> data;
            public float value;

            public void Execute()
            {
                for (var i = 0; i < data.Length; i++) data[i] = value;
            }
        }

        // Adds one voice to the output, scaled by its weight.
        [BurstCompile]
        struct AccumulateJob : IJob
        {
            public NativeArray<float> output;
            [ReadOnly] public NativeArray<float> voice;
            public float weight;

            public void Execute()
            {
                for (var i = 0; i < output.Length; i++) output[i] += weight * voice[i];
            }
        }

        // Scales the loop so its loudest sample has the given peak. A silent loop stays silent.
        [BurstCompile]
        struct PeakNormaliseJob : IJob
        {
            public NativeArray<float> data;
            public float peak;

            public void Execute()
            {
                var loudest = 0f;
                for (var i = 0; i < data.Length; i++) loudest = math.max(loudest, math.abs(data[i]));

                var gain = loudest > 1e-9f ? peak / loudest : 0f;
                for (var i = 0; i < data.Length; i++) data[i] *= gain;
            }
        }
    }
}
