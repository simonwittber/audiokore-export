using Dffrnt.AudioKore.Notes;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Generation
{
    public static unsafe class PadGenerator
    {
        // The Gaussian lobe's cutoff, in units of (x / bandwidth)^2: lobes past it contribute
        // almost nothing, so the bin loops skip them.
        internal const float ProfileCutoff = 14.71280603f;

        public const int MinTableSize = 64;

        const float k_Peak = 0.99f;

        // Bins per Burst worker batch for the spectrum jobs.
        const int k_BinBatch = 512;

        public static void Generate(in PadParameters parameters, NativeArray<float> output)
        {
            var amplitudes = new NativeArray<float>(HarmonicCount(parameters), Allocator.Persistent);

            try
            {
                Harmonics(parameters, amplitudes);
                Generate(parameters, amplitudes, output);
            }
            finally
            {
                amplitudes.Dispose();
            }
        }

        public static void Generate(in PadParameters parameters, NativeArray<float> amplitudes, NativeArray<float> output)
        {
            var n = output.Length;

            if (!Fft.IsPowerOfTwo(n))
                throw new System.ArgumentException($"Table size must be a power of two, was {n}.", nameof(output));

            if (n < MinTableSize)
                throw new System.ArgumentException($"Table size must be at least {MinTableSize}, was {n}.", nameof(output));

            if (parameters.sampleRate <= 0f)
                throw new System.ArgumentException("Sample rate must be positive.", nameof(parameters));

            var half = n >> 1;
            var spectrum = new NativeArray<float>(half, Allocator.TempJob);
            var real = new NativeArray<float>(n, Allocator.TempJob);
            var imaginary = new NativeArray<float>(n, Allocator.TempJob);

            try
            {
                // Empty chord -> silent loop (no NaNs, no div-by-zero).
                if (!FillSpectrum(parameters, amplitudes, spectrum, PadShaping.Vowel.Of(parameters)))
                {
                    for (var i = 0; i < output.Length; i++) output[i] = 0f;
                    return;
                }

                var handle = new PhaseJob
                {
                    spectrum = spectrum,
                    real = real,
                    imaginary = imaginary,
                    seed = parameters.seed
                }.Schedule();

                handle = new TransformJob { real = real, imaginary = imaginary }.Schedule(handle);
                handle = new NormaliseJob { real = real, output = output, peak = k_Peak }.Schedule(handle);

                handle.Complete();
            }
            finally
            {
                spectrum.Dispose();
                real.Dispose();
                imaginary.Dispose();
            }
        }

        // Builds the one-sided amplitude spectrum from the chord with the continuous
        // enveloped model: each occupied slot is a root whose harmonic stack contributes
        // Gaussian-ish lobes (AmplitudeAt), evaluated at every integer FFT bin centre so
        // each partial tiles seamlessly into the tableSize-length loop. This is exactly
        // what the pre-refactor Burst SpectrumJob computed, summed over chord roots
        // instead of one fundamental, and it matches SpectrumPreview's shape and level.
        // Each root's whole stack is scaled by 1/sqrt(noteCount), which is power-law, matching
        // the grain normalisation. So adding notes adds power rather than full amplitude per note.
        // AmplitudeAt stops its harmonic loop at centre >= Nyquist, which is the per-harmonic cap.
        // Lobe tails may smear slightly past it.
        // Returns false when no valid note contributes a partial (empty chord / all above Nyquist).
        internal static bool FillSpectrum(in PadParameters parameters, NativeArray<float> amplitudes, NativeArray<float> spectrum, PadShaping.Vowel vowel)
        {
            var harmonics = new NativeArray<float>(spectrum.Length, Allocator.TempJob);

            try
            {
                return HarmonicSpectrum(parameters, amplitudes, harmonics) && ShapeSpectrum(parameters, amplitudes, harmonics, spectrum, vowel, out _);
            }
            finally
            {
                harmonics.Dispose();
            }
        }

        // True when the chord has at least one note, so the spectrum can be non-silent.
        internal static bool HasNotes(in PadParameters parameters) => ChordScale(parameters) > 0f;

        // The harmonic lobes of every chord root, one value per bin, before noise and formant.
        // Writes into harmonics, which must be half the table size. Bin 0 (DC) is left at zero.
        // detuneCents moves every root up or down by that many cents (0 leaves the chord in tune).
        // Returns false for an empty chord, and leaves harmonics untouched.
        internal static bool HarmonicSpectrum(in PadParameters parameters, NativeArray<float> amplitudes, NativeArray<float> harmonics, float detuneCents = 0f)
        {
            var scale = ChordScale(parameters);
            if (scale <= 0f) return false;

            var detuneRatio = math.pow(2f, detuneCents / 1200f);

            // Normalised fundamental per occupied slot (precomputed: one pow per root, not per bin).
            // 0f marks an empty slot. ToFrequency is strictly positive for every MIDI note.
            var fundamentals = new NativeArray<float>(Chord.Capacity, Allocator.TempJob);

            try
            {
                for (var i = 0; i < Chord.Capacity; i++)
                    if (parameters.chord.TryGet(i, out var note, out _))
                        fundamentals[i] = Note.ToFrequency(note) * detuneRatio / parameters.sampleRate;

                new HarmonicsJob
                {
                    amplitudes = amplitudes,
                    fundamentals = fundamentals,
                    harmonics = harmonics,
                    bandwidthCents = parameters.bandwidthCents,
                    bandwidthScale = parameters.bandwidthScale,
                    stretch = parameters.stretch,
                    scale = scale,
                    n = harmonics.Length * 2
                }.Schedule().Complete();
            }
            finally
            {
                fundamentals.Dispose();
            }

            return true;
        }

        // Adds the noise band and the vowel's formant to a harmonic spectrum.
        // Returns false when every bin is silent. power receives the sum of the squared bins, for loudness normalisation.
        internal static bool ShapeSpectrum(in PadParameters parameters, NativeArray<float> amplitudes, NativeArray<float> harmonics,
            NativeArray<float> spectrum, PadShaping.Vowel vowel, out float power)
        {
            // Optional noise band and formant filter (see PadShaping); both are skipped entirely when off.
            var noiseScale = PadShaping.NoiseScale(parameters, amplitudes, ChordScale(parameters));
            var settings = PadShaping.Resolve(parameters, noiseScale, vowel);
            var formants = PadShaping.ResolveFormants(settings, Allocator.TempJob);
            var stats = new NativeArray<float>(2, Allocator.TempJob);

            try
            {
                var shape = new ShapeJob
                {
                    harmonics = harmonics,
                    spectrum = spectrum,
                    formants = formants,
                    settings = settings
                }.Schedule(spectrum.Length, k_BinBatch);

                new SpectrumStatsJob { spectrum = spectrum, stats = stats }.Schedule(shape).Complete();

                power = stats[0];
                return stats[1] > 0f;
            }
            finally
            {
                formants.Dispose();
                stats.Dispose();
            }
        }

        // Same power-law scaling for every chord, so adding notes adds power, not full amplitude per note. 0 for an empty chord.
        static float ChordScale(in PadParameters parameters) => PadSynthBake.ChordScale(parameters.chord);

        // Phased inverse FFT of one spectrum, left un-normalised.
        // PadDrone uses it so each loop keeps its own level until the loops are blended.
        internal static void Synthesise(NativeArray<float> spectrum, NativeArray<float> real, NativeArray<float> imaginary, uint seed)
        {
            var handle = new PhaseJob { spectrum = spectrum, real = real, imaginary = imaginary, seed = seed }.Schedule();
            handle = new TransformJob { real = real, imaginary = imaginary }.Schedule(handle);
            handle.Complete();
        }

        public static void Harmonics(in PadParameters parameters, NativeArray<float> destination)
        {
            var count = math.min(destination.Length, HarmonicCount(parameters));

            if (!parameters.HasCustomHarmonics)
            {
                HarmonicProfiles.Fill(parameters.profile, parameters.brightness, destination);
                return;
            }

            for (var i = 0; i < count; i++)
                destination[i] = i < parameters.harmonics.Length ? parameters.harmonics[i] : 0f;

            for (var i = count; i < destination.Length; i++) destination[i] = 0f;
        }

        public static int HarmonicCount(in PadParameters parameters) => math.max(1, parameters.harmonicCount);

        public static float AmplitudeAt(float normalisedFrequency, NativeArray<float> amplitudes,
            float fundamental, float bandwidthCents, float bandwidthScale, float stretch = 0f)
        {
            var spread = math.pow(2f, bandwidthCents / 1200f) - 1f;
            var total = 0f;

            for (var i = 0; i < amplitudes.Length; i++)
            {
                var amplitude = amplitudes[i];
                if (amplitude <= 0f) continue;

                var harmonic = i + 1;

                var centre = stretch > 0f
                    ? fundamental * math.pow(harmonic, 1f + stretch)
                    : fundamental * harmonic;

                if (centre >= 0.5f) break;

                var bandwidth = spread * centre * math.pow(harmonic, bandwidthScale - 1f) * 0.5f;
                if (bandwidth <= 0f) continue;

                var x = (normalisedFrequency - centre) / bandwidth;
                x *= x;
                if (x > ProfileCutoff) continue;

                total += math.exp(-x) / bandwidth * amplitude;
            }

            return total;
        }

        // Editor preview: the summed continuous spectral model over every chord root.
        public static void SpectrumPreview(in PadParameters parameters, NativeArray<float> amplitudes, float[] spectrum,
            float maxNormalisedFrequency = 0.5f)
        {
            if (!amplitudes.IsCreated || spectrum == null || spectrum.Length == 0) return;

            var rate = math.max(1f, parameters.sampleRate);
            var last = math.max(1, spectrum.Length - 1);

            // Same power-law scaling as the baked loop so the preview matches its level.
            var scale = ChordScale(parameters);
            var settings = PadShaping.Resolve(parameters, PadShaping.NoiseScale(parameters, amplitudes, scale), PadShaping.Vowel.Of(parameters));
            var formants = PadShaping.ResolveFormants(settings, Allocator.TempJob);

            try
            {
                for (var i = 0; i < spectrum.Length; i++)
                {
                    var frequency = maxNormalisedFrequency * i / last;
                    var total = 0f;

                    for (var j = 0; j < Chord.Capacity; j++)
                    {
                        if (!parameters.chord.TryGet(j, out var note, out _)) continue;

                        total += AmplitudeAt(frequency, amplitudes, Note.ToFrequency(note) / rate,
                            parameters.bandwidthCents, parameters.bandwidthScale, parameters.stretch);
                    }

                    spectrum[i] = PadShaping.Shape(settings, total * scale, frequency, formants);
                }
            }
            finally
            {
                formants.Dispose();
            }
        }

        // Adds the lobes of every chord root into the harmonic spectrum. Same lobes as AmplitudeAt.
        // A lobe falls off to almost nothing a few bandwidths from its centre, so each lobe only visits the bins near it.
        [BurstCompile]
        struct HarmonicsJob : IJob
        {
            [ReadOnly] public NativeArray<float> amplitudes;
            [ReadOnly] public NativeArray<float> fundamentals;
            public NativeArray<float> harmonics;
            public float bandwidthCents;
            public float bandwidthScale;
            public float stretch;
            public float scale;
            public int n;

            public void Execute()
            {
                PadSynthBake.Harmonics(
                    (float*)amplitudes.GetUnsafeReadOnlyPtr(), amplitudes.Length,
                    (float*)fundamentals.GetUnsafeReadOnlyPtr(), fundamentals.Length,
                    (float*)harmonics.GetUnsafePtr(), harmonics.Length, n,
                    bandwidthCents, bandwidthScale, stretch, scale);
            }
        }

        // The noise band and formant filter applied to each bin of the harmonic spectrum. Bins are independent, so they run in parallel.
        [BurstCompile]
        struct ShapeJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float> harmonics;
            [ReadOnly] public NativeArray<float> formants;
            public NativeArray<float> spectrum;
            public PadShaping.Settings settings;

            public void Execute(int bin)
            {
                if (bin == 0)
                {
                    spectrum[bin] = 0f;
                    return;
                }

                spectrum[bin] = PadShaping.Shape(settings, harmonics[bin], (float)bin / (spectrum.Length * 2), formants);
            }
        }

        // Reads a finished spectrum: stats[0] gets the sum of the squared bins, and stats[1] is 1 when any bin is above zero.
        [BurstCompile]
        struct SpectrumStatsJob : IJob
        {
            [ReadOnly] public NativeArray<float> spectrum;
            public NativeArray<float> stats;

            public void Execute()
            {
                PadSynthBake.Stats((float*)spectrum.GetUnsafeReadOnlyPtr(), spectrum.Length,
                    (float*)stats.GetUnsafePtr());
            }
        }

        [BurstCompile]
        struct PhaseJob : IJob
        {
            [ReadOnly] public NativeArray<float> spectrum;
            public NativeArray<float> real;
            public NativeArray<float> imaginary;
            public uint seed;

            public void Execute()
            {
                PadSynthBake.Phase((float*)spectrum.GetUnsafeReadOnlyPtr(), spectrum.Length,
                    (float*)real.GetUnsafePtr(), (float*)imaginary.GetUnsafePtr(), real.Length, seed);
            }
        }

        [BurstCompile(DisableSafetyChecks = true)]
        struct TransformJob : IJob
        {
            public NativeArray<float> real;
            public NativeArray<float> imaginary;

            public void Execute() => Fft.Transform(real, imaginary, true);
        }

        [BurstCompile]
        struct NormaliseJob : IJob
        {
            [ReadOnly] public NativeArray<float> real;
            [WriteOnly] public NativeArray<float> output;
            public float peak;

            public void Execute()
            {
                PadSynthBake.Normalise((float*)real.GetUnsafeReadOnlyPtr(),
                    (float*)output.GetUnsafePtr(), output.Length, peak);
            }
        }
    }
}
