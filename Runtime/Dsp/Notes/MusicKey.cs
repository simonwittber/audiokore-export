namespace Dffrnt.AudioKore.Notes
{
    // The scales the chord pickers draw from: the six diatonic modes plus the two pentatonics.
    // Mirrors the editor's Music.Scale enum by ordinal — the runtime cannot reference an editor
    // type, so the editor casts between the two (same names, same order, byte-backed).
    public enum ScaleMode : byte
    {
        Ionian,
        Dorian,
        Phrygian,
        Lydian,
        Mixolydian,
        Locrian,
        MajorPentatonic,
        MinorPentatonic
    }

    // The instrument's global key: every chord field (the engines' own chords, the chord LFO's
    // eight slots, the poly voice's chord) picks its notes from this key and scale, and the
    // editor re-spells the stored chords by scale degree whenever it changes. The audio path
    // consumes absolute notes and never sees this — it is authoring context, serialized on the
    // instrument's params so the pickers read one shared value and presets carry it with the
    // chords it shaped.
    [System.Serializable]
    public struct MusicKey
    {
        [UnityEngine.Range(0, 11)] public int root; // the key's root pitch class (C = 0)
        public ScaleMode scale;

        public static MusicKey Default => new MusicKey { root = 0, scale = ScaleMode.Ionian };
    }
}
