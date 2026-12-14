using Unity.Profiling.LowLevel.Unsafe;

namespace Dffrnt.AudioKore.Dsp
{
    // The parts of one audio block that are timed separately, so the load can be traced to the part that causes it.
    public enum Section
    {
        Control,          // clocks, LFOs, modulation matrix and the grain parameter moves
        GrainSetup,       // spawn clock, window table and amplitude spread checks
        Grains,           // the loop over every sounding grain
        GrainTelemetry,   // grain position ranges, published each sample
        Dynamics,         // low cut, compressor, formant, saturation
        Effects,          // chorus, filter, delay, reverb
        Finish,           // EQ, widener, limiter
        TextureTelemetry, // the texture's telemetry writes each sample
        Output            // peak and level sums, capture writes and the output buffer
    }

    // Clock ticks per section, added up over a block (or averaged or maxed over a window by BlockTimer).
    // Timing runs on the audio thread inside Burst, so it uses ProfilerUnsafeUtility.Timestamp, never Stopwatch.
    public unsafe struct SectionTimes
    {
        public const int Count = 9;

        fixed long m_Ticks[Count];

        public long this[Section section]
        {
            get => m_Ticks[(int)section];
            set => m_Ticks[(int)section] = value;
        }

        public long this[int index]
        {
            get => m_Ticks[index];
            set => m_Ticks[index] = value;
        }

        public static long Now => ProfilerUnsafeUtility.Timestamp;

        // Adds the time since 'since' to a section and returns the current time, so the next section can start from it.
        public long Mark(Section section, long since)
        {
            var now = ProfilerUnsafeUtility.Timestamp;
            m_Ticks[(int)section] += now - since;
            return now;
        }

        public void Clear()
        {
            for (var i = 0; i < Count; i++) m_Ticks[i] = 0;
        }
    }
}
