namespace Dffrnt.AudioKore.Space
{
    public unsafe partial struct SpaceEngine
    {
        internal struct Grain
        {
            public float start;
            public float phase;
            public float dir;
            public float baseInc;     // the read speed without the chord's pitch (speed / samples)
            public float pitch;       // the chord's pitch multiplier this grain is at (glides)
            public float pitchTarget; // the chord's pitch multiplier this grain glides toward
            public float samples;
            public float speed;
            public float ampU;     // where this grain sits in the level spread (-1..1), picked at spawn
            public float ampGain;  // the gain for ampU at the current level spread
            public float gain;     // the grain's whole level, refreshed when the amplitude / spread / window change
            public int point;      // which spawn point the grain started from
            public int blockStart; // the sample within its birth block the grain joins at (0 from the next block on)
            public bool active;
        }
    }
}
