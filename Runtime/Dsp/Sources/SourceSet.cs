using Unity.Mathematics;

namespace Dffrnt.AudioKore.Sources
{
    // A fixed bank of sample sources that a multi-source node reads from, passed around as one value.
    // An empty slot (length 0) is never played.
    public struct SourceSet
    {
        public const int Count = 4;

        public SampleSource s0;
        public SampleSource s1;
        public SampleSource s2;
        public SampleSource s3;

        // A set with one source, in the first slot.
        public SourceSet(in SampleSource first)
        {
            s0 = first;
            s1 = default;
            s2 = default;
            s3 = default;
        }

        public SourceSet(in SampleSource first, in SampleSource second, in SampleSource third, in SampleSource fourth)
        {
            s0 = first;
            s1 = second;
            s2 = third;
            s3 = fourth;
        }

        public SampleSource this[int index]
        {
            get
            {
                switch (index)
                {
                    case 0: return s0;
                    case 1: return s1;
                    case 2: return s2;
                    default: return s3;
                }
            }
            set
            {
                switch (index)
                {
                    case 0: s0 = value; break;
                    case 1: s1 = value; break;
                    case 2: s2 = value; break;
                    default: s3 = value; break;
                }
            }
        }

        // The length of each source in samples (0 for an empty slot).
        public int4 Lengths => new int4(s0.Length, s1.Length, s2.Length, s3.Length);
    }
}
