namespace Dffrnt.AudioKore.Space
{
    public unsafe partial struct SpaceVoice
    {
        // One held note: a gate too long for a single grain, tiled with overlapping grains for
        // its length. The note's pitch, velocity and read direction are captured at NoteOn, and
        // its grains all read the scrub position the first tile captured — so the sustain has a
        // stable timbre even while the position slider (or its LFO) moves. When the gate closes
        // the record retires; the in-flight tiles play their windows out, the note's tail.
        internal struct HeldNote
        {
            public byte active;
            public int note;            // the held pitch (each tile re-derives its speed from it)
            public float vel;           // the note's velocity, captured at NoteOn
            public float dir;           // +1 forward, -1 reverse — picked once, shared by the tiles
            public float startFraction; // 0..1 of the source the tiles read; < 0 until the first tile freezes it
            public int grainWall;       // each tile's real-time length (samples)
            public int nextSpawn;       // real-time samples until the next tile spawns
            public int remaining;       // real-time samples left in the gate
        }
    }
}
