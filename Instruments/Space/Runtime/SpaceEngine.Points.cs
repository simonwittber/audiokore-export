using Dffrnt.AudioKore.Dsp;

namespace Dffrnt.AudioKore.Space
{
    public unsafe partial struct SpaceEngine
    {
        // The four spawn points, held as fixed fields (unmanaged, stack-allocated) with an indexer and a
        // value-type iterator. A field name per point keeps the params tree walkable and the hot path
        // a branch chain instead of a heap array.
        [System.Serializable]
        public struct Points
        {
            public const int Count = 4;

            // Each point renders as its own card, from these attributes alone (no bespoke UI).
            [Label("1")]
            [Card(CardColor.Amber)]
            public Point p0;
            [Label("2")]
            [Card(CardColor.Green)]
            public Point p1;
            [Label("3")]
            [Card(CardColor.Plum)]
            public Point p2;
            [Label("4")]
            [Card(CardColor.Cyan)]
            public Point p3;

            public Point this[int i]
            {
                get
                {
                    switch (i)
                    {
                        case 0: return p0;
                        case 1: return p1;
                        case 2: return p2;
                        default: return p3;
                    }
                }
                set
                {
                    switch (i)
                    {
                        case 0: p0 = value; break;
                        case 1: p1 = value; break;
                        case 2: p2 = value; break;
                        default: p3 = value; break;
                    }
                }
            }

            public Enumerator GetEnumerator() => new Enumerator(this);

            // A value-type iterator: foreach (var point in points) without a box.
            public struct Enumerator
            {
                readonly Points m_Points;
                int m_Next;
                public Enumerator(Points points) { m_Points = points; m_Next = -1; }
                public Point Current => m_Points[m_Next];
                public bool MoveNext() => ++m_Next < Count;
            }

            public static Points Default => new Points
            {
                p0 = Point.Default,
                p1 = Point.Default,
                p2 = Point.Default,
                p3 = Point.Default
            };

            public static Points Lerp(in Points a, in Points b, float k) => new Points
            {
                p0 = Point.Lerp(a.p0, b.p0, k),
                p1 = Point.Lerp(a.p1, b.p1, k),
                p2 = Point.Lerp(a.p2, b.p2, k),
                p3 = Point.Lerp(a.p3, b.p3, k)
            };

            public float PointX(int i) => this[i].position.value;
            public bool PointEnabled(int i) => this[i].enabled;
            public float PointLfoDepth(int i) => this[i].position.depth;
        }
    }
}
