using System;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Generation
{
    // One set of PADSynth settings for the Space instrument's pad engine — plain PADSynth: a
    // harmonic source (the profile at a brightness, or a hand-drawn bar table), how far each
    // harmonic smears (bandwidth), the inharmonic stretch, and the bake's phase seed. No noise
    // band, no formants.
    //
    // customHarmonics picks the harmonic source: off (the default) the bake derives the stack
    // from profile + brightness — both live sound parameters; on, the bake reads the bar table
    // the tone drawer's graph holds. The drawer flips the flag: drawing a bar turns it on,
    // picking a profile turns it off and re-seeds the bars.
    [Serializable]
    public struct PadTone : IEquatable<PadTone>
    {
        public HarmonicProfile profile;      // the harmonic shape the stack is derived from
        [UnityEngine.Range(0f, 1f)] public float brightness; // the stack's tilt (live while the harmonics are not custom)

        public bool customHarmonics;         // on: the bake reads the bar table instead of the profile
        public HarmonicTable harmonics;      // the bar table (the truth while customHarmonics is on)

        [UnityEngine.Range(0f, 200f)] public float bandwidthCents;
        [UnityEngine.Range(0f, 2f)] public float bandwidthScale;
        [UnityEngine.Range(0f, 1f)] public float stretch;
        public int seed; // int, not uint: Unity does not serialize uint (the bake casts)

        public static PadTone Default => new PadTone
        {
            profile = HarmonicProfile.Warm,
            brightness = 0.2f,
            harmonics = HarmonicTable.FromProfile(HarmonicProfile.Warm, 0.2f),
            bandwidthCents = 60f,
            bandwidthScale = 1f,
            stretch = 0f,
            seed = 12345
        };

        // The clamped copy the bake works from: the ranges the sliders keep to anyway, plus a
        // zero seed moved off it (the sanitised form is what the bake hash folds in, so every
        // equivalent tone must sanitise the same way). bandwidthCents is floored at one cent:
        // a zero spread skips every lobe and bakes silence, which a slider's zero should not mean.
        public PadTone Sanitised()
        {
            var s = this;
            s.bandwidthCents = math.max(1f, bandwidthCents);
            s.bandwidthScale = math.max(0f, bandwidthScale);
            s.stretch = math.max(0f, stretch);
            s.brightness = math.saturate(brightness);
            if (s.seed == 0) s.seed = 1;
            return s;
        }

        public bool Equals(PadTone other)
        {
            return customHarmonics == other.customHarmonics
                && profile == other.profile
                && brightness.Equals(other.brightness)
                && harmonics.Equals(other.harmonics)
                && bandwidthCents.Equals(other.bandwidthCents)
                && bandwidthScale.Equals(other.bandwidthScale)
                && stretch.Equals(other.stretch)
                && seed == other.seed;
        }

        public override bool Equals(object obj) => obj is PadTone other && Equals(other);

        // The wavetable rebake is keyed off this hash (the pad engine's BakeHash), so every
        // field that shapes the sound must fold in — same rule as PadParameters.GetHashCode.
        // A plain method (not the object override) and math.asint keep it Burst-callable: the
        // engine's bake check runs on the audio thread.
        public int Hash()
        {
            var hash = customHarmonics ? 1 : 0;
            hash = hash * 397 ^ (int)profile;
            hash = hash * 397 ^ math.asint(brightness);
            hash = hash * 397 ^ harmonics.Hash();
            hash = hash * 397 ^ math.asint(bandwidthCents);
            hash = hash * 397 ^ math.asint(bandwidthScale);
            hash = hash * 397 ^ math.asint(stretch);
            hash = hash * 397 ^ seed;
            return hash;
        }

        public override int GetHashCode() => Hash();

        public static bool operator ==(PadTone a, PadTone b) => a.Equals(b);
        public static bool operator !=(PadTone a, PadTone b) => !a.Equals(b);
    }
}
