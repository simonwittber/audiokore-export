using System;
using Dffrnt.AudioKore.Generation;
using Dffrnt.AudioKore.Notes;
using Unity.Collections;

namespace Dffrnt.AudioKore.Sources
{
    [System.Serializable]
    public class PadSampleProducer : SampleProducer
    {
        public PadParameters pad = PadParameters.Default;

        // Reports bake progress from 0 to 1 when set. Not saved with the asset, and set only by editor tools.
        [NonSerialized] public Action<float> Progress;

        // Bake the vowel as a moving drone (A, E, I, O, U, back to A) instead of one fixed sound.
        // The vowel only moves when formantAmount is above zero.
        public bool vowelDrone;
        [UnityEngine.Range(1, 8)] public int stepsPerVowel = 4;

        // Two voices sit this many cents apart (half up, half down). 0 bakes one voice.
        [UnityEngine.Range(0f, 50f)] public float voiceDetuneCents = 10f;

        public override int Length(int sampleRate) => Sanitised(sampleRate).tableSize;

        public override void Produce(NativeArray<float> destination, int sampleRate)
        {
            var settings = Sanitised(sampleRate);
            if (!destination.IsCreated || destination.Length != settings.tableSize) return;

            if (vowelDrone) PadDrone.Generate(settings, stepsPerVowel, destination, voiceDetuneCents, Progress);
            else PadGenerator.Generate(settings, destination);
        }

        public override int VersionHash(int sampleRate)
        {
            var hash = Sanitised(sampleRate).GetHashCode();
            if (!vowelDrone) return hash;

            hash = hash * 397 ^ stepsPerVowel;
            return hash * 397 ^ voiceDetuneCents.GetHashCode();
        }

        PadParameters Sanitised(int sampleRate)
        {
            var settings = pad;
            settings.sampleRate = sampleRate > 0 ? sampleRate : 48000;

            if (settings.tableSize <= 0 || !Fft.IsPowerOfTwo(settings.tableSize)) settings.tableSize = 1 << 17;

            // MIDI notes are stored as bytes (0..255); drop slots outside the valid range.
            for (var i = 0; i < Chord.Capacity; i++)
            {
                if (!settings.chord.TryGet(i, out var note, out _)) continue;
                if (note > 127) settings.chord.Clear(i);
            }

            // An empty chord bakes silence; fall back to the default root so a cleared or
            // out-of-range value still produces a pad.
            if (settings.chord.Count == 0) settings.chord.Set(0, 48, 100); // C3

            if (settings.harmonicCount <= 0) settings.harmonicCount = 64;
            if (settings.seed == 0u) settings.seed = 1u;

            return settings;
        }
    }
}
