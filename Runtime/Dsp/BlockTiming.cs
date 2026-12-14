using Dffrnt.AudioKore.Dsp;
using Unity.Mathematics;
using Unity.Profiling.LowLevel.Unsafe;

namespace Dffrnt.AudioKore
{
    // Timing of the audio blocks, measured on the audio thread inside Burst (audio -> editor).
    // All values are raw profiler clock ticks; the main thread converts them with TicksToMs.
    public struct BlockTiming
    {
        public struct Stat
        {
            public long last;    // this block
            public long max;     // the largest over the last full window
            public long average; // the mean over the last full window
        }

        public Stat cost;   // time spent inside Process: our own code
        public Stat period; // start of the previous block to the start of this one (expect frames / sampleRate)
        public Stat gap;    // end of the previous block to the start of this one: time spent outside our code
        public SectionTimes sectionAverage; // per section, the mean block total over the last full window
        public SectionTimes sectionMax;     // per section, the largest block total over the last full window
        public int frames;  // frames in the last block, so the editor can work out the budget
        public int windowBlocks; // blocks in one window (about one second)
        public long windows;     // completed windows, so the editor can tell when max and average change

        // Main thread only: converts profiler clock ticks to milliseconds.
        public static double TicksToMs(long ticks)
        {
            var ratio = ProfilerUnsafeUtility.TimestampToNanosecondsConversionRatio;
            return (double)ticks * ratio.Numerator / ratio.Denominator / 1_000_000.0;
        }
    }

    // Runs in Burst on the audio thread: Begin at the top of Process, End at the bottom.
    // Uses ProfilerUnsafeUtility.Timestamp because Stopwatch.GetTimestamp silently drops Process out of Burst.
    public unsafe struct BlockTimer
    {
        struct Accumulator
        {
            long m_Sum, m_Max;
            int m_Count;

            public void Add(long value)
            {
                m_Sum += value;
                m_Count++;
                if (value > m_Max) m_Max = value;
            }

            public void Publish(ref BlockTiming.Stat stat)
            {
                stat.max = m_Max;
                stat.average = m_Count > 0 ? m_Sum / m_Count : 0;
                this = default;
            }
        }

        long m_Start, m_PreviousStart, m_PreviousEnd;
        int m_WindowCount;
        Accumulator m_Cost, m_Period, m_Gap;
        SectionTimes m_SectionSum, m_SectionMax;

        public BlockTiming published;

        public void Begin() => m_Start = ProfilerUnsafeUtility.Timestamp;

        public void End(int frames, int sampleRate, in SectionTimes sections)
        {
            var end = ProfilerUnsafeUtility.Timestamp;

            for (var i = 0; i < SectionTimes.Count; i++)
            {
                var ticks = sections[i];
                m_SectionSum[i] += ticks;
                m_SectionMax[i] = math.max(m_SectionMax[i], ticks);
            }

            var cost = end - m_Start;
            published.cost.last = cost;
            m_Cost.Add(cost);

            // The first block has no previous block, so it has no period or gap.
            if (m_PreviousStart != 0)
            {
                var period = m_Start - m_PreviousStart;
                var gap = m_Start - m_PreviousEnd;
                published.period.last = period;
                published.gap.last = gap;
                m_Period.Add(period);
                m_Gap.Add(gap);
            }

            m_PreviousStart = m_Start;
            m_PreviousEnd = end;

            var window = frames > 0 ? (sampleRate + frames / 2) / frames : 1;
            if (window < 1) window = 1;
            published.frames = frames;
            published.windowBlocks = window;

            if (++m_WindowCount < window) return;

            m_Cost.Publish(ref published.cost);
            m_Period.Publish(ref published.period);
            m_Gap.Publish(ref published.gap);

            for (var i = 0; i < SectionTimes.Count; i++)
            {
                published.sectionAverage[i] = m_SectionSum[i] / m_WindowCount;
                published.sectionMax[i] = m_SectionMax[i];
            }
            m_SectionSum.Clear();
            m_SectionMax.Clear();

            published.windows++;
            m_WindowCount = 0;
        }
    }
}
