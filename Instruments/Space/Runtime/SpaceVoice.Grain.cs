namespace Dffrnt.AudioKore.Space
{
    public unsafe partial struct SpaceVoice
    {
        // One grain: a fixed window of the source, read at its speed, levelled by its gain. The
        // window is sized on the first Next (the source's length is only known there), so a
        // NoteOn before any render (as the arpeggiator does on its first block) still gets the
        // full window.
        internal struct Grain
        {
            public float start;   // where the grain starts on the source (samples)
            public float phase;   // 0..1 through the window
            public float dir;     // +1 forward, -1 reverse
            public float inc;     // phase increment per sample (speed / window length); 0 until sized
            public float samples; // the requested window length, then the source-clamped one
            public float speed;   // the read-head speed (pitch)
            public float vel;     // the note's velocity, captured at spawn
            public float gain;    // the grain's whole level (amplitude * velocity * calibration), refreshed each sample
            public int owner;     // the held note this grain tiles (-1: a one-shot grain)
            public bool active;
        }
    }
}
