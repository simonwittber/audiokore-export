using Unity.Mathematics;

namespace Dffrnt.AudioKore.Notes
{
    // The shared "play this note" currency handed to the NoteScheduler and, on drain,
    // to a VoiceAllocator. Blittable so it lives on the audio thread and in
    // NativeContainers.
    //
    // Pitch is a MIDI note number (60 = middle C) so generators can reason about
    // scales/intervals; instruments convert to their own pitch representation via the
    // Note helpers. A note-on carries a durationSamples so the voice can auto-release
    // without a separately scheduled note-off (0 = held until an explicit note-off,
    // signalled by velocity == 0).
    [System.Serializable]
    public struct NoteEvent
    {
        public int note;            // MIDI note number (0..127, 60 = C4)
        [UnityEngine.Range(0f, 1f)] public float velocity; // 0 = note-off, >0 = note-on
        public int durationSamples; // note-on auto-release length; <=0 = held
        public int channel;         // routing / voice group

        public bool IsNoteOn => velocity > 0f;

        public static NoteEvent On(int note, float velocity = 1f, int durationSamples = 0, int channel = 0)
            => new NoteEvent
            {
                note = math.clamp(note, 0, 127),
                velocity = math.saturate(velocity),
                durationSamples = durationSamples,
                channel = channel
            };

        public static NoteEvent Off(int note, int channel = 0)
            => new NoteEvent
            {
                note = math.clamp(note, 0, 127),
                velocity = 0f,
                durationSamples = 0,
                channel = channel
            };
    }

    public static class Note
    {
        public const int MiddleC = 60; // C4
        public const float A4Hz = 440f;
        public const int A4Note = 69;

        // Semitone offset from middle C. Instruments whose pitch is a semitone offset
        // (Granular, Slicer, TableOscillator) use this directly.
        public static float SemitonesFromMiddleC(int note) => note - MiddleC;

        public static float SemitonesFromMiddleC(float note) => note - MiddleC;

        // Frequency in Hz for a MIDI note (equal temperament, A4 = 440).
        public static float ToFrequency(float note) => A4Hz * math.pow(2f, (note - A4Note) / 12f);

        // Playback rate multiplier relative to a note played at its native pitch.
        public static float ToRate(int note, int rootNote) => math.pow(2f, (note - rootNote) / 12f);
    }
}
