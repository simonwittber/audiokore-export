using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // A linear piecewise curve of (x, y) points. This is a param DATA type (like
    // Chord), not a DSP node: no state, no bypass.
    //
    // Points are STORED normalized: x and y both in [0, 1]. The editor keeps them
    // there. Three range fields map that normalized shape onto real output without
    // touching storage:
    //   - xLength: the real length of the x axis. Evaluate takes a real x in
    //     [0, xLength] and normalizes it (t = x / xLength) before walking the curve.
    //   - yMin / yMax: the real output range. The normalized y in [0, 1] maps to
    //     yMin + y * (yMax - yMin).
    // Defaults are xLength = 1, yMin = 0, yMax = 1, so an unmodified envelope behaves
    // exactly as a plain [0,1]x[0,1] curve.
    //
    // Evaluate normalizes t = clamp(x / xLength, 0, 1), walks the x-sorted normalized
    // points and linearly interpolates, then maps the result into [yMin, yMax]:
    //   - t at or before the first point holds the first point's y
    //   - t at or after the last point holds the last point's y
    //   - between two points: math.lerp
    //   - count == 0 yields yMin (the normalized 0 mapped into range)
    //
    // Unmodified, the default identity ramp (0,0) -> (1,1) with default range yields
    // Evaluate(x) == x for x in [0, 1].
    //
    // Storage: up to eight float2 slots, a byte count, and three range floats.
    // (float2 DOES participate in the legacy serializer in Unity 6, verified
    // empirically.) The struct stays blittable and allocation-free, and every access
    // is Burst-safe.
    [System.Serializable]
    public struct Envelope
    {
        public const int MaxPoints = 8;

        public byte count;
        public float2 p0;
        public float2 p1;
        public float2 p2;
        public float2 p3;
        public float2 p4;
        public float2 p5;
        public float2 p6;
        public float2 p7;

        // Output mapping (does NOT affect stored normalized points). See type doc.
        public float xLength;
        public float yMin;
        public float yMax;

        // Point i in [0, count). Switch-based so it inlines to a direct field load.
        public float2 Point(int i)
        {
            switch (i)
            {
                default:
                case 0: return p0;
                case 1: return p1;
                case 2: return p2;
                case 3: return p3;
                case 4: return p4;
                case 5: return p5;
                case 6: return p6;
                case 7: return p7;
            }
        }

        // Allocation-free mutable point access for editors and tools.
        public static unsafe ref float2 PointAt(ref Envelope e, int i)
        {
            fixed (float2* p = &e.p0)
                return ref p[i];
        }

        // Write point i (y is NOT clamped here; the editor does that).
        public void SetPoint(int i, float x, float y)
        {
            if (i < 0 || i >= MaxPoints) return;
            PointAt(ref this, i) = new float2(x, y);
        }

        // Insert a point (no-op when full); callers SortByX() afterwards.
        public void Insert(float x, float y)
        {
            if (count >= MaxPoints) return;
            PointAt(ref this, (int)count) = new float2(x, y);
            count++;
        }

        // Remove point i, compacting the rest; callers SortByX() afterwards.
        public void Remove(int i)
        {
            var n = (int)count;
            if (i < 0 || i >= n) return;
            for (var j = i + 1; j < n; j++)
                PointAt(ref this, j - 1) = Point(j);
            count = (byte)(n - 1);
        }

        // Effective x length; guards against a zero/negative serialized value.
        public float XLength => xLength > 0f ? xLength : 1f;

        // Map a normalized y in [0, 1] to the configured output range [yMin, yMax].
        public float MapY(float y) => yMin + y * (yMax - yMin);

        // Evaluate at a REAL x in [0, XLength] and return a REAL y in [yMin, yMax].
        // Input is normalized to t = clamp(x / XLength, 0, 1) before walking the
        // curve; the resulting normalized y is then mapped into the output range.
        public float Evaluate(float x) => MapY(EvaluateNormalized(x / XLength));

        // Evaluate over the STORED normalized domain: t and the returned y are both in
        // [0, 1]. The editor uses this to draw/hit-test the raw curve. Assumes points
        // are sorted by x (SortByX); the default envelope and the editor keep them so.
        public float EvaluateNormalized(float t)
        {
            var n = (int)count;
            if (n == 0) return 0f;

            t = math.clamp(t, 0f, 1f);

            // Endpoint holds.
            if (n == 1 || t <= Point(0).x) return Point(0).y;
            var last = n - 1;
            if (t >= Point(last).x) return Point(last).y;

            // Linear walk between sorted neighbours.
            for (var i = 0; i < last; i++)
            {
                var a = Point(i);
                var b = Point(i + 1);
                if (t < b.x)
                {
                    var span = b.x - a.x;
                    if (span <= 0f) return b.y; // stacked x: hold the upper point
                    return math.lerp(a.y, b.y, (t - a.x) / span);
                }
            }

            return Point(last).y;
        }

        // Insertion sort by x over the active points. n <= 8, allocation-free.
        public void SortByX()
        {
            var n = (int)count;
            for (var i = 1; i < n; i++)
            {
                var key = Point(i);
                var j = i - 1;
                while (j >= 0 && Point(j).x > key.x)
                {
                    PointAt(ref this, j + 1) = Point(j);
                    j--;
                }
                PointAt(ref this, j + 1) = key;
            }
        }

        // The identity ramp: Evaluate(t) == t for all t in [0, 1].
        public static Envelope Default
        {
            get
            {
                var e = new Envelope
                {
                    count = 2,
                    p0 = new float2(0f, 0f),
                    p1 = new float2(1f, 1f),
                    xLength = 1f,
                    yMin = 0f,
                    yMax = 1f
                };
                return e;
            }
        }
    }
}
