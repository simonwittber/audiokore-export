using System;
using Dffrnt.AudioKore.Notes;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Generation
{
    public enum HarmonicProfile
    {
        Warm,
        Bright,
        Hollow,
        Organ,
        Sine,
        Saw,
        Square,
        Triangle,
        Bell
    }

    [Serializable]
    public struct PadParameters : IEquatable<PadParameters>
    {
        public int tableSize;
        // Roots of the baked loop: each occupied slot is a harmonic stack summed into
        // one shared wavetable. Empty chord -> silent pad. (Replaces fundamentalHz.)
        public Chord chord;
        public float sampleRate;
        public int harmonicCount;
        public float bandwidthCents;
        public float bandwidthScale;
        public float stretch;
        public HarmonicProfile profile;
        public float brightness;
        public float[] harmonics;
        public uint seed;

        // Noise layer: a band of noise added on top of the harmonics. Level 1 is as loud as the harmonics; 0 is off.
        [UnityEngine.Range(0f, 1f)] public float noiseLevel;
        [LogRange(PadShaping.MinNoiseHz, PadShaping.MaxNoiseHz)] public float noiseLowHz;
        [LogRange(PadShaping.MinNoiseHz, PadShaping.MaxNoiseHz)] public float noiseHighHz;
        [UnityEngine.Range(-PadShaping.MaxTilt, PadShaping.MaxTilt)] public float noiseTilt; // dB per octave across the band

        // Formant: vowel-like peaks over the whole spectrum (harmonics and noise). Amount 0 is off.
        [UnityEngine.Range(0f, 1f)] public float formantAmount;
        [UnityEngine.Range(0f, PadShaping.MaxVowel)] public float formantVowel; // 0 A, 1 E, 2 I, 3 O, 4 U, morphing in between
        [UnityEngine.Range(0.5f, 2f)] public float formantShift;                // scales the peaks: low is a deeper voice, high a smaller one
        [UnityEngine.Range(0f, 1f)] public float formantSharpness;              // 0 broad and soft, 1 narrow and nasal

        public bool HasCustomHarmonics => harmonics != null && harmonics.Length > 0;

        public static PadParameters Default
        {
            get
            {
                var d = new PadParameters
                {
                    tableSize = 1 << 18,
                    sampleRate = 48000f,
                    harmonicCount = 64,
                    bandwidthCents = 60f,
                    bandwidthScale = 1f,
                    profile = HarmonicProfile.Warm,
                    brightness = 0f,
                    seed = 12345u,
                    noiseLowHz = 200f,
                    noiseHighHz = 8000f,
                    noiseTilt = -3f,
                    formantShift = 1f,
                    formantSharpness = 0.5f
                };

                d.chord.Set(0, 48, 100); // C3: a one-note chord reproduces the old fundamental behaviour.
                return d;
            }
        }

        public PadParameters WithBrightness(float value)
        {
            var copy = this;
            copy.brightness = math.saturate(value);
            return copy;
        }

        public bool Equals(PadParameters other)
        {
            return tableSize == other.tableSize
                && SameChord(chord, other.chord)
                && sampleRate.Equals(other.sampleRate)
                && harmonicCount == other.harmonicCount
                && bandwidthCents.Equals(other.bandwidthCents)
                && bandwidthScale.Equals(other.bandwidthScale)
                && stretch.Equals(other.stretch)
                && profile == other.profile
                && brightness.Equals(other.brightness)
                && seed == other.seed
                && noiseLevel.Equals(other.noiseLevel)
                && noiseLowHz.Equals(other.noiseLowHz)
                && noiseHighHz.Equals(other.noiseHighHz)
                && noiseTilt.Equals(other.noiseTilt)
                && formantAmount.Equals(other.formantAmount)
                && formantVowel.Equals(other.formantVowel)
                && formantShift.Equals(other.formantShift)
                && formantSharpness.Equals(other.formantSharpness)
                && SameHarmonics(harmonics, other.harmonics);
        }

        public override bool Equals(object obj) => obj is PadParameters other && Equals(other);

        // root/scale are editor authoring context (see Chord); they don't affect the
        // sound, so they're excluded from equality and rebake detection.
        static bool SameChord(Chord a, Chord b) =>
            a.active == b.active && a.notes == b.notes && a.velocity == b.velocity;

        static bool SameHarmonics(float[] a, float[] b)
        {
            var lengthA = a?.Length ?? 0;
            var lengthB = b?.Length ?? 0;
            if (lengthA != lengthB) return false;

            for (var i = 0; i < lengthA; i++)
                if (!a[i].Equals(b[i])) return false;

            return true;
        }

        public override int GetHashCode()
        {
            var hash = tableSize;
            // Chord audio fields only (root/scale are editor context, see SameChord).
            hash = hash * 397 ^ chord.active.GetHashCode();
            hash = hash * 397 ^ chord.notes.GetHashCode();
            hash = hash * 397 ^ chord.velocity.GetHashCode();
            hash = hash * 397 ^ sampleRate.GetHashCode();
            hash = hash * 397 ^ harmonicCount;
            hash = hash * 397 ^ bandwidthCents.GetHashCode();
            hash = hash * 397 ^ bandwidthScale.GetHashCode();
            hash = hash * 397 ^ stretch.GetHashCode();
            hash = hash * 397 ^ (int)profile;
            hash = hash * 397 ^ brightness.GetHashCode();
            hash = hash * 397 ^ (int)seed;
            hash = hash * 397 ^ noiseLevel.GetHashCode();
            hash = hash * 397 ^ noiseLowHz.GetHashCode();
            hash = hash * 397 ^ noiseHighHz.GetHashCode();
            hash = hash * 397 ^ noiseTilt.GetHashCode();
            hash = hash * 397 ^ formantAmount.GetHashCode();
            hash = hash * 397 ^ formantVowel.GetHashCode();
            hash = hash * 397 ^ formantShift.GetHashCode();
            hash = hash * 397 ^ formantSharpness.GetHashCode();

            // Hash the harmonic VALUES, not just the length: Equals compares them
            // element-by-element, and the wavetable rebake is keyed off this hash
            // (PadSampleProducer.VersionHash -> SwappableSource.NeedsRebake). Hashing
            // only the length meant editing a harmonic value silently skipped the rebake.
            var count = harmonics?.Length ?? 0;
            hash = hash * 397 ^ count;
            for (var i = 0; i < count; i++)
                hash = hash * 397 ^ harmonics[i].GetHashCode();

            return hash;
        }
    }

    public struct ProfileDefaults
    {
        public float bandwidthCents;
        public float bandwidthScale;
        public float stretch;
        public float brightness;
    }

    public static unsafe class HarmonicProfiles
    {
        public static ProfileDefaults Defaults(HarmonicProfile profile)
        {
            switch (profile)
            {
                case HarmonicProfile.Warm:
                    return new ProfileDefaults { bandwidthCents = 60f, bandwidthScale = 1f, stretch = 0f, brightness = 0.2f };
                case HarmonicProfile.Bright:
                    return new ProfileDefaults { bandwidthCents = 40f, bandwidthScale = 1f, stretch = 0f, brightness = 0.7f };
                case HarmonicProfile.Hollow:
                    return new ProfileDefaults { bandwidthCents = 50f, bandwidthScale = 1f, stretch = 0f, brightness = 0.3f };
                case HarmonicProfile.Organ:
                    return new ProfileDefaults { bandwidthCents = 25f, bandwidthScale = 1f, stretch = 0f, brightness = 0.4f };
                case HarmonicProfile.Sine:
                    return new ProfileDefaults { bandwidthCents = 20f, bandwidthScale = 1f, stretch = 0f, brightness = 0f };
                case HarmonicProfile.Saw:
                    return new ProfileDefaults { bandwidthCents = 30f, bandwidthScale = 1f, stretch = 0f, brightness = 0.3f };
                case HarmonicProfile.Square:
                    return new ProfileDefaults { bandwidthCents = 30f, bandwidthScale = 1f, stretch = 0f, brightness = 0.3f };
                case HarmonicProfile.Triangle:
                    return new ProfileDefaults { bandwidthCents = 40f, bandwidthScale = 1f, stretch = 0f, brightness = 0.2f };
                case HarmonicProfile.Bell:
                    return new ProfileDefaults { bandwidthCents = 15f, bandwidthScale = 1.5f, stretch = 0.35f, brightness = 0.5f };
                default:
                    return new ProfileDefaults { bandwidthCents = 60f, bandwidthScale = 1f, stretch = 0f, brightness = 0.2f };
            }
        }

        // The same fill into a plain array (the tone drawer seeds its bar table with it).
        public static void Fill(HarmonicProfile profile, float brightness, float[] amplitudes)
        {
            if (amplitudes == null) return;
            fixed (float* p = amplitudes) Fill(profile, brightness, p, amplitudes.Length);
        }

        // The same fill into a fresh array of the given length.
        public static float[] Values(HarmonicProfile profile, float brightness, int count)
        {
            var values = new float[math.max(0, count)];
            Fill(profile, brightness, values);
            return values;
        }

        public static void Fill(HarmonicProfile profile, float brightness, NativeArray<float> amplitudes) =>
            Fill(profile, brightness, (float*)amplitudes.GetUnsafePtr(), amplitudes.Length);

        // The same fill over raw memory, for the Burst-compiled bake (the pad engine's inline path).
        public static void Fill(HarmonicProfile profile, float brightness, float* amplitudes, int count)
        {
            var tilt = math.saturate(brightness);

            for (var i = 0; i < count; i++)
            {
                var harmonic = i + 1;
                amplitudes[i] = Amplitude(profile, harmonic, tilt);
            }

            Normalise(amplitudes, count);
        }

        static float Amplitude(HarmonicProfile profile, int harmonic, float tilt)
        {
            switch (profile)
            {
                case HarmonicProfile.Sine:
                    return harmonic == 1 ? 1f : 0f;

                case HarmonicProfile.Bright:
                case HarmonicProfile.Saw:
                    return math.pow(harmonic, -math.lerp(1f, 0.5f, tilt));

                case HarmonicProfile.Square:
                    return harmonic % 2 == 0 ? 0f : math.pow(harmonic, -math.lerp(1f, 0.6f, tilt));

                case HarmonicProfile.Triangle:
                    return harmonic % 2 == 0 ? 0f : math.pow(harmonic, -math.lerp(2f, 1.2f, tilt));

                case HarmonicProfile.Bell:
                    return IsBellPartial(harmonic) ? math.pow(harmonic, -math.lerp(1.2f, 0.7f, tilt)) : 0f;

                case HarmonicProfile.Hollow:
                    return harmonic % 2 == 0 ? 0f : math.pow(harmonic, -math.lerp(1.5f, 0.8f, tilt));

                case HarmonicProfile.Organ:
                    return IsPowerOfTwo(harmonic) ? math.pow(harmonic, -math.lerp(1f, 0.6f, tilt)) : 0f;

                default:
                    return math.pow(harmonic, -math.lerp(2f, 1f, tilt));
            }
        }

        static bool IsBellPartial(int harmonic)
        {
            switch (harmonic)
            {
                case 1: case 2: case 3: case 5: case 7: case 8: case 11: case 13: case 17: return true;
                default: return false;
            }
        }

        static bool IsPowerOfTwo(int value) => value > 0 && (value & (value - 1)) == 0;

        static void Normalise(NativeArray<float> amplitudes) =>
            Normalise((float*)amplitudes.GetUnsafePtr(), amplitudes.Length);

        static void Normalise(float* amplitudes, int count)
        {
            if (count == 0) return;

            var peak = 0f;
            for (var i = 0; i < count; i++) peak = math.max(peak, amplitudes[i]);
            if (peak <= 0f) return;

            var scale = 1f / peak;
            for (var i = 0; i < count; i++) amplitudes[i] *= scale;
        }
    }
}
