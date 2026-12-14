using Dffrnt.AudioKore.Notes;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Generation
{
    // Extra spectral shaping for PadSYNTH: a noise band added on top of the harmonics, and a vowel formant filter over both.
    // Shared by the bake (PadGenerator.FillSpectrum), the editor preview (PadGenerator.SpectrumPreview)
    // and the Space instrument's pad engine (PadSynthBake), so they all match.
    // Spectrum values are densities over normalised frequency (cycles per sample), the same units AmplitudeAt returns.
    public static unsafe class PadShaping
    {
        public const float MinNoiseHz = 20f;
        public const float MaxNoiseHz = 20000f;
        public const float MaxTilt = 12f;  // dB per octave
        public const float MaxVowel = 4f;  // A, E, I, O, U
        public const int Vowels = 5;       // A, E, I, O, U
        public const int FormantCount = 5; // formants per vowel
        const float k_EdgeOctaves = 0.25f; // soft fade at each end of the noise band
        const float k_FormantFloor = 0.02f; // about -34 dB: what the formant filter leaves between its peaks

        // Five formants per vowel (bass voice): centre Hz, level dB and bandwidth Hz, for A, E, I, O, U.
        static readonly float[] k_FormantHz =
        {
            600f, 1040f, 2250f, 2450f, 2750f,
            400f, 1620f, 2400f, 2800f, 3100f,
            250f, 1750f, 2600f, 3050f, 3340f,
            400f, 750f, 2400f, 2600f, 2900f,
            350f, 600f, 2400f, 2675f, 2950f
        };
        static readonly float[] k_FormantDb =
        {
            0f, -7f, -9f, -9f, -20f,
            0f, -12f, -9f, -12f, -18f,
            0f, -30f, -16f, -22f, -28f,
            0f, -11f, -21f, -20f, -40f,
            0f, -20f, -32f, -28f, -36f
        };
        static readonly float[] k_FormantWidthHz =
        {
            60f, 70f, 110f, 120f, 130f,
            40f, 80f, 100f, 120f, 120f,
            60f, 90f, 100f, 120f, 120f,
            40f, 80f, 100f, 120f, 120f,
            40f, 80f, 100f, 120f, 120f
        };
        const int k_Formants = FormantCount;

        // The raw formant tables, laid out for a Burst-compiled caller: centre Hz (Vowels x
        // FormantCount), then level dB, then bandwidth Hz. The tables are managed statics, so a
        // Burst-compiled caller cannot read them directly — the pad engine copies them into its
        // arena once at Allocate (WriteFormantTables), and its audio-thread bake resolves
        // formants from that copy (ResolveFormants below, pointer form).
        public const int FormantTableValues = 3 * Vowels * FormantCount;

        // Writes the raw formant tables into destination (FormantTableValues floats): Hz, then
        // dB, then width Hz, each Vowels x FormantCount values, vowel-major.
        public static void WriteFormantTables(float* destination)
        {
            for (var i = 0; i < k_FormantHz.Length; i++) destination[i] = k_FormantHz[i];
            for (var i = 0; i < k_FormantDb.Length; i++) destination[Vowels * FormantCount + i] = k_FormantDb[i];
            for (var i = 0; i < k_FormantWidthHz.Length; i++) destination[2 * Vowels * FormantCount + i] = k_FormantWidthHz[i];
        }

        // The values the spectrum needs from PadParameters, as plain numbers.
        // Burst jobs cannot read PadParameters because it holds a managed array, so the bake copies these values out first.
        internal struct Settings
        {
            public float sampleRate;
            public float noiseLow;
            public float noiseHigh;
            public float noiseTilt;
            public float noiseScale;        // 0 when the noise band is off
            public float formantAmount;     // 0 when the formant filter is off
            public float formantShift;
            public float formantWidthScale;
            public Vowel vowel;
        }

        public static bool HasNoise(in PadParameters p) => p.noiseLevel > 0f;
        public static bool HasFormant(in PadParameters p) => p.formantAmount > 0f;

        // The noise band's shape at a frequency (Hz), before scaling: a tilted band that fades softly to 0 at the band edges.
        public static float NoiseShape(in PadParameters p, float hz)
        {
            NoiseBand(p, out var low, out var high);
            return NoiseShape(low, high, math.clamp(p.noiseTilt, -MaxTilt, MaxTilt), hz);
        }

        // NoiseShape with the band edges and tilt already resolved, so Burst jobs can call it.
        internal static float NoiseShape(float low, float high, float tilt, float hz)
        {
            if (hz <= 0f || hz < low || hz > high) return 0f;

            var octavesFromLow = math.log2(hz / low);
            var octavesToHigh = math.log2(high / hz);
            var edge = math.min(k_EdgeOctaves, 0.5f * math.log2(high / low));
            var fade = edge > 0f ? math.smoothstep(0f, edge, octavesFromLow) * math.smoothstep(0f, edge, octavesToHigh) : 1f;

            // Tilt in dB per octave on amplitude: 6.02 dB is a doubling.
            return fade * math.pow(2f, octavesFromLow * tilt / 6.0206f);
        }

        // The noise band's level multiplier from already-decomposed values, so the Burst-compiled
        // bake can call it without PadParameters (which holds a managed array). amplitudes is the
        // harmonic stack (ampCount values); scale is the chord's 1/sqrt(noteCount) level, as used
        // for the harmonics.
        public static float NoiseScale(in Chord chord, float sampleRate, float bandwidthCents, float bandwidthScale,
            float stretch, float noiseLevel, float noiseLowHz, float noiseHighHz, float noiseTilt,
            float* amplitudes, int ampCount, float scale)
        {
            if (noiseLevel <= 0f) return 0f;

            var rate = math.max(1f, sampleRate);
            var harmonicPower = 0f;
            var spread = math.pow(2f, bandwidthCents / 1200f) - 1f;
            for (var slot = 0; slot < Chord.Capacity; slot++)
            {
                if (!chord.TryGet(slot, out var note, out _)) continue;
                var fundamental = Note.ToFrequency(note) / rate;
                for (var i = 0; i < ampCount; i++)
                {
                    var amplitude = amplitudes[i] * scale;
                    if (amplitude <= 0f) continue;
                    var harmonic = i + 1;
                    var centre = stretch > 0f ? fundamental * math.pow(harmonic, 1f + stretch) : fundamental * harmonic;
                    if (centre >= 0.5f) break;
                    var bandwidth = spread * centre * math.pow(harmonic, bandwidthScale - 1f) * 0.5f;
                    if (bandwidth <= 0f) continue;
                    // Power of one lobe, (a / b) * exp(-((f - c) / b)^2), integrated over f.
                    harmonicPower += amplitude * amplitude / bandwidth * math.sqrt(math.PI / 2f);
                }
            }
            if (harmonicPower <= 0f) return 0f;

            // Power of the unscaled noise band, integrated numerically over log-spaced steps.
            NoiseBand(noiseLowHz, noiseHighHz, sampleRate, out var low, out var high);
            const int steps = 512;
            var logLow = math.log(low);
            var logStep = (math.log(high) - logLow) / steps;
            var noisePower = 0f;
            var tilt = math.clamp(noiseTilt, -MaxTilt, MaxTilt);
            for (var i = 0; i < steps; i++)
            {
                var hz = math.exp(logLow + (i + 0.5f) * logStep);
                var shape = NoiseShape(low, high, tilt, hz);
                noisePower += shape * shape * hz * logStep / rate; // df in normalised frequency
            }
            if (noisePower <= 0f) return 0f;

            return math.saturate(noiseLevel) * math.sqrt(harmonicPower / noisePower);
        }

        // Multiplier for NoiseShape so the noise band's power is noiseLevel squared times the harmonics' power (1 = as loud).
        // amplitudes is the harmonic stack; scale is the chord's 1/sqrt(noteCount) level, as used for the harmonics.
        public static float NoiseScale(in PadParameters p, NativeArray<float> amplitudes, float scale) =>
            NoiseScale(p.chord, p.sampleRate, p.bandwidthCents, p.bandwidthScale, p.stretch,
                p.noiseLevel, p.noiseLowHz, p.noiseHighHz, p.noiseTilt,
                (float*)amplitudes.GetUnsafeReadOnlyPtr(), amplitudes.Length, scale);

        // A point on the vowel scale, part way from one vowel (from) to the next (to).
        // t runs from 0 (all from) to 1 (all to).
        public struct Vowel
        {
            public int from;
            public int to;
            public float t;

            // The vowel that parameters.formantVowel names, clamped to A..U.
            public static Vowel Of(in PadParameters p) => Of(p.formantVowel);

            // The vowel a 0..MaxVowel position names, clamped to A..U.
            public static Vowel Of(float vowel01)
            {
                var vowel = math.clamp(vowel01, 0f, MaxVowel);
                var from = math.min((int)vowel, (int)MaxVowel - 1);
                return new Vowel { from = from, to = from + 1, t = vowel - from };
            }

            // Any pair of neighbouring vowels, including the wrap from U back to A.
            public static Vowel Between(int from, int to, float t) => new Vowel { from = from, to = to, t = t };
        }

        // The formant filter's gain at a frequency (Hz): 1 everywhere when off, the vowel's peaks when fully on.
        public static float FormantGain(in PadParameters p, float hz) => FormantGain(p, Vowel.Of(p), hz);

        public static float FormantGain(in PadParameters p, Vowel vowel, float hz)
        {
            var settings = Resolve(p, 0f, vowel);
            if (settings.formantAmount <= 0f) return 1f;

            var formants = ResolveFormants(settings, Allocator.TempJob);
            try
            {
                return FormantGain(settings, hz, formants);
            }
            finally
            {
                formants.Dispose();
            }
        }

        // Reads the shaping settings from already-decomposed values, so the Burst-compiled bake
        // can build them without PadParameters.
        internal static Settings Resolve(float sampleRate, float noiseLowHz, float noiseHighHz, float noiseTilt,
            float noiseScale, float formantAmount, float formantVowel, float formantShift, float formantSharpness, Vowel vowel)
        {
            NoiseBand(noiseLowHz, noiseHighHz, sampleRate, out var low, out var high);

            return new Settings
            {
                sampleRate = math.max(1f, sampleRate),
                noiseLow = low,
                noiseHigh = high,
                noiseTilt = math.clamp(noiseTilt, -MaxTilt, MaxTilt),
                noiseScale = noiseScale,
                formantAmount = math.saturate(formantAmount),
                formantShift = formantShift > 0f ? math.clamp(formantShift, 0.5f, 2f) : 1f,
                formantWidthScale = math.pow(4f, 1f - 2f * math.saturate(formantSharpness)), // 0 = 4x broader, 0.5 = table, 1 = 4x narrower
                vowel = vowel
            };
        }

        // Reads the shaping settings for one vowel. noiseScale is the result of NoiseScale.
        internal static Settings Resolve(in PadParameters p, float noiseScale, Vowel vowel) =>
            Resolve(p.sampleRate, p.noiseLowHz, p.noiseHighHz, p.noiseTilt, noiseScale,
                p.formantAmount, p.formantVowel, p.formantShift, p.formantSharpness, vowel);

        // The formant peaks for one vowel, shift and sharpness, worked out once per spectrum rather than once per bin.
        // Layout: centre Hz for each formant, then level, then width Hz, each k_Formants values long.
        // Values are interpolated between the two vowels at the vowel's t, so they depend only on settings, not on frequency.
        // tables is the raw table copy (see WriteFormantTables) — Burst-compiled callers cannot
        // read the managed statics, so both this and the bake read the same copied layout.
        internal static void ResolveFormants(in Settings s, float* tables, float* formants)
        {
            var vowel = s.vowel;

            for (var k = 0; k < k_Formants; k++)
            {
                var i = vowel.from * k_Formants + k;
                var j = vowel.to * k_Formants + k;
                formants[k] = math.exp(math.lerp(math.log(tables[i]), math.log(tables[j]), vowel.t)) * s.formantShift;
                formants[k_Formants + k] = math.pow(10f, math.lerp(tables[Vowels * k_Formants + i], tables[Vowels * k_Formants + j], vowel.t) / 20f);
                formants[2 * k_Formants + k] = math.lerp(tables[2 * Vowels * k_Formants + i], tables[2 * Vowels * k_Formants + j], vowel.t) * s.formantShift * s.formantWidthScale;
            }
        }

        // The same resolution into a fresh NativeArray, for the managed callers (the jobs and the editor preview).
        internal static NativeArray<float> ResolveFormants(in Settings s, Allocator allocator)
        {
            var formants = new NativeArray<float>(3 * k_Formants, allocator);
            float* tables = stackalloc float[FormantTableValues];
            WriteFormantTables(tables);
            ResolveFormants(s, tables, (float*)formants.GetUnsafePtr());
            return formants;
        }

        // The formant filter's gain at a frequency (Hz) for resolved settings. formants comes from ResolveFormants.
        internal static float FormantGain(in Settings s, float hz, float* formants)
        {
            if (s.formantAmount <= 0f) return 1f;

            var peaks = 0f;
            for (var k = 0; k < k_Formants; k++)
            {
                var x = (hz - formants[k]) / formants[2 * k_Formants + k];
                peaks += formants[k_Formants + k] * math.exp(-x * x);
            }

            return math.lerp(1f, k_FormantFloor + peaks, s.formantAmount);
        }

        internal static float FormantGain(in Settings s, float hz, NativeArray<float> formants) =>
            FormantGain(s, hz, (float*)formants.GetUnsafeReadOnlyPtr());

        // The spectrum value at one bin: the harmonics plus the noise band, then the formant filter over both.
        internal static float Shape(in Settings s, float harmonics, float normalisedFrequency, float* formants)
        {
            var hasNoise = s.noiseScale > 0f;
            var hasFormant = s.formantAmount > 0f;
            if (!hasNoise && !hasFormant) return harmonics;

            var hz = normalisedFrequency * s.sampleRate;
            var value = harmonics;
            if (hasNoise) value += s.noiseScale * NoiseShape(s.noiseLow, s.noiseHigh, s.noiseTilt, hz);
            if (hasFormant) value *= FormantGain(s, hz, formants);
            return value;
        }

        internal static float Shape(in Settings s, float harmonics, float normalisedFrequency, NativeArray<float> formants) =>
            Shape(s, harmonics, normalisedFrequency, (float*)formants.GetUnsafeReadOnlyPtr());

        // The noise band's edges in Hz from already-decomposed values (see NoiseBand below for the managed form).
        static void NoiseBand(float noiseLowHz, float noiseHighHz, float sampleRate, out float low, out float high)
        {
            low = noiseLowHz > 0f ? math.clamp(noiseLowHz, MinNoiseHz, MaxNoiseHz) : 200f;
            high = noiseHighHz > 0f ? math.clamp(noiseHighHz, MinNoiseHz, MaxNoiseHz) : 8000f;
            high = math.min(MaxNoiseHz, math.max(high, low * 1.0001f));
            var nyquist = math.max(1f, sampleRate) * 0.5f;
            high = math.min(high, nyquist);
            low = math.min(low, high * 0.9999f);
        }

        // The noise band's edges in Hz, kept sane for pads saved before these settings existed (zeros).
        static void NoiseBand(in PadParameters p, out float low, out float high) =>
            NoiseBand(p.noiseLowHz, p.noiseHighHz, p.sampleRate, out low, out high);
    }
}
