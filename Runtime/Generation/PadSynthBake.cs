using System.Runtime.CompilerServices;
using Dffrnt.AudioKore.Notes;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Generation
{
    // The PADSynth bake over raw buffers: the same spectrum model PadGenerator's jobs compute,
    // in one synchronous, allocation-free pass. This is the form the Space instrument's pad
    // engine calls from the Burst-compiled audio thread — the job system cannot be scheduled
    // there, and PadParameters carries a managed array — so a chord or tone change stalls the
    // block for the bake's duration, which the engine's design accepts.
    //
    // Every core here is also what the jobs run (their Execute bodies call these methods over
    // their buffers' pointers), so the editor bake, the preview and the engine bake cannot drift.
    //
    // The engine's tones are plain PADSynth: a harmonic bar table smeared into lobes, phased and
    // transformed. The noise band and the formants stay editor-side (PadParameters); the engine's
    // PadTone carries none of them.
    public static unsafe class PadSynthBake
    {
        public const int MinTableSize = PadGenerator.MinTableSize;
        public const int MaxTableSize = 1 << 18;
        public const int MaxHarmonics = HarmonicTable.Capacity;

        const float k_Peak = 0.99f; // Same peak as PadGenerator.

        // Scratch sizes for a bake at 'tableSize', so a caller can size its arena slices:
        // amplitudes MaxHarmonics, harmonics/spectrum tableSize/2 each, real/imaginary/twiddles
        // tableSize each.
        public static int AmplitudesSize => MaxHarmonics;
        public static int HalfSpectrumSize(int tableSize) => tableSize >> 1;

        // Bakes one tone of 'chord' into a looping wavetable at output (tableSize samples).
        // All scratch is caller-provided, sized per the sizes above (twiddles holds the two
        // n/2-length twiddle stages back to back). An empty chord, or a custom tone whose every
        // harmonic is zero, bakes silence and returns false.
        public static bool Generate(in PadTone tone, in Chord chord, float sampleRate, int tableSize,
            float* output, float* amplitudes, float* harmonics, float* spectrum,
            float* real, float* imaginary, float* twiddles)
        {
            Silence(output, tableSize);
            if (!Fft.IsPowerOfTwo(tableSize) || tableSize < MinTableSize) return false;

            var t = tone.Sanitised();
            var scale = ChordScale(chord);
            if (scale <= 0f) return false; // empty chord

            // The harmonic stack: the bar table while the harmonics are custom, else the
            // profile at the brightness (both live sound parameters; brightness moves the
            // stack's tilt without touching the bars).
            var ampCount = 0;
            if (t.customHarmonics)
            {
                ampCount = t.harmonics.Count;
                if (ampCount == 0) return false; // a silent table

                // Straight from the bars (as PadGenerator's custom-harmonics path: the values
                // as drawn, no re-normalisation — the output is peak-normalised anyway).
                for (var i = 0; i < ampCount; i++) amplitudes[i] = t.harmonics[i];
            }
            else
            {
                ampCount = HarmonicTable.Capacity;
                HarmonicProfiles.Fill(t.profile, t.brightness, amplitudes, ampCount);
            }

            var rate = math.max(1f, sampleRate);
            var half = tableSize >> 1;

            // The roots' normalised fundamentals, one per occupied slot.
            float* fundamentals = stackalloc float[Chord.Capacity];
            var fundamentalCount = 0;
            for (var i = 0; i < Chord.Capacity; i++)
                if (chord.TryGet(i, out var note, out _))
                    fundamentals[fundamentalCount++] = Note.ToFrequency(note) / rate;

            Harmonics(amplitudes, ampCount, fundamentals, fundamentalCount,
                harmonics, half, tableSize, t.bandwidthCents, t.bandwidthScale, t.stretch, scale);

            // Plain PADSynth: the lobes are the spectrum (bin 0 is DC, already zero).
            for (var bin = 0; bin < half; bin++) spectrum[bin] = harmonics[bin];

            Synthesise(spectrum, half, real, imaginary, twiddles, tableSize, (uint)t.seed, output);
            return true;
        }

        // The same bake over NativeArrays, for managed callers (the tests): every buffer sized
        // per the sizes above.
        public static bool Generate(in PadTone tone, in Chord chord, float sampleRate, int tableSize,
            NativeArray<float> output, NativeArray<float> amplitudes, NativeArray<float> harmonics,
            NativeArray<float> spectrum, NativeArray<float> real, NativeArray<float> imaginary,
            NativeArray<float> twiddles)
        {
            return Generate(tone, chord, sampleRate, tableSize,
                (float*)output.GetUnsafePtr(),
                (float*)amplitudes.GetUnsafePtr(),
                (float*)harmonics.GetUnsafePtr(),
                (float*)spectrum.GetUnsafePtr(),
                (float*)real.GetUnsafePtr(),
                (float*)imaginary.GetUnsafePtr(),
                (float*)twiddles.GetUnsafePtr());
        }

        // The harmonic lobes of every chord root, one value per bin, before noise and formant.
        // Bin 0 (DC) is left at zero. fundamentals holds one normalised (cycles per sample)
        // frequency per occupied chord slot; scale is the chord's 1/sqrt(noteCount) level.
        public static void Harmonics(float* amplitudes, int ampCount, float* fundamentals, int fundamentalCount,
            float* harmonics, int half, int n, float bandwidthCents, float bandwidthScale, float stretch, float scale)
        {
            var spread = math.pow(2f, bandwidthCents / 1200f) - 1f;

            for (var bin = 0; bin < half; bin++) harmonics[bin] = 0f;

            for (var slot = 0; slot < fundamentalCount; slot++)
            {
                var fundamental = fundamentals[slot];
                if (fundamental <= 0f) continue;

                for (var i = 0; i < ampCount; i++)
                {
                    var amplitude = amplitudes[i];
                    if (amplitude <= 0f) continue;

                    var harmonic = i + 1;
                    var centre = stretch > 0f ? fundamental * math.pow(harmonic, 1f + stretch) : fundamental * harmonic;
                    if (centre >= 0.5f) break;

                    var bandwidth = spread * centre * math.pow(harmonic, bandwidthScale - 1f) * 0.5f;
                    if (bandwidth <= 0f) continue;

                    // Bins farther than reach from the centre are past the cutoff, so they are skipped.
                    var reach = math.sqrt(PadGenerator.ProfileCutoff) * bandwidth;
                    var first = math.max(1, (int)math.floor((centre - reach) * n));
                    var last = math.min(half - 1, (int)math.ceil((centre + reach) * n));

                    for (var bin = first; bin <= last; bin++)
                    {
                        var x = ((float)bin / n - centre) / bandwidth;
                        x *= x;
                        if (x > PadGenerator.ProfileCutoff) continue;

                        harmonics[bin] += math.exp(-x) / bandwidth * amplitude * scale;
                    }
                }
            }
        }

        // The phased inverse FFT of one spectrum, peak-normalised into output: random phase per
        // bin (seeded, so a bake is reproducible), the inverse transform, then the peak scale.
        public static void Synthesise(float* spectrum, int half, float* real, float* imaginary, float* twiddles,
            int n, uint seed, float* output)
        {
            Phase(spectrum, half, real, imaginary, n, seed);

            // The twiddle scratch holds the two n/2-length stages back to back.
            Fft.Transform(real, imaginary, n, true, twiddles, twiddles + (n >> 1));

            Normalise(real, output, n, k_Peak);
        }

        // Random phase per bin: real[i] + i*imaginary[i] carries the bin's amplitude at a random
        // angle, mirrored conjugately into the negative half, so the inverse transform is real.
        public static void Phase(float* spectrum, int half, float* real, float* imaginary, int n, uint seed)
        {
            var random = new Unity.Mathematics.Random(seed == 0u ? 1u : seed);

            for (var i = 0; i < n; i++)
            {
                real[i] = 0f;
                imaginary[i] = 0f;
            }

            for (var i = 1; i < half; i++)
            {
                var amplitude = spectrum[i];
                if (amplitude <= 0f) continue;

                math.sincos(random.NextFloat(0f, 2f * math.PI), out var sin, out var cos);

                real[i] = amplitude * cos;
                imaginary[i] = amplitude * sin;

                real[n - i] = amplitude * cos;
                imaginary[n - i] = -amplitude * sin;
            }
        }

        // Reads a spectrum: stats[0] gets the sum of the squared bins, stats[1] is 1 when any bin is above zero.
        public static void Stats(float* spectrum, int half, float* stats)
        {
            var power = 0f;
            var audible = 0f;

            for (var bin = 0; bin < half; bin++)
            {
                var value = spectrum[bin];
                power += value * value;
                if (value > 0f) audible = 1f;
            }

            stats[0] = power;
            stats[1] = audible;
        }

        // Peak-normalises the transformed loop into output (peak 0 -> silence, matching the jobs).
        public static void Normalise(float* real, float* output, int n, float peak)
        {
            var loudest = 0f;
            for (var i = 0; i < n; i++) loudest = math.max(loudest, math.abs(real[i]));

            var scale = loudest > 1e-9f ? peak / loudest : 0f;
            for (var i = 0; i < n; i++) output[i] = real[i] * scale;
        }

        // Same power-law scaling for every chord, so adding notes adds power, not full amplitude
        // per note. 0 for an empty chord.
        public static float ChordScale(in Chord chord)
        {
            var count = 0;
            for (var i = 0; i < Chord.Capacity; i++)
                if (chord.TryGet(i, out _, out _)) count++;

            return count > 0 ? 1f / math.sqrt(count) : 0f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void Silence(float* output, int n)
        {
            for (var i = 0; i < n; i++) output[i] = 0f;
        }
    }
}
