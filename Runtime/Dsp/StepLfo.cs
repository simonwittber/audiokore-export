using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    public enum StepDirection : byte
    {
        Forward,   // 0,1,2,...,n-1,0,1,...
        Reverse,   // n-1,n-2,...,0,n-1,...
        PingPong,  // 0,1,...,n-1,n-2,...,1,0,1,...
        Random     // uniformly random index each step
    }

    // A stepped LFO: a fixed list of values advanced one step at a time (typically
    // on a clock boundary), with a linear slew that glides the output toward each
    // new value. With slewMs = 0 it is a hard step sequencer / sample & hold; with a
    // large slewMs it becomes a smooth, lumpy modulation source that may never fully
    // reach a value before the next step.
    //
    // Drive it externally for tempo sync:
    //
    //   if (span.StepAt(i)) stepLfo.Step();
    //   var mod = stepLfo.Next();
    //
    // Values are in [-1, 1]; the slew time is the milliseconds to traverse that full
    // range, so jumps of any size glide at a constant, predictable rate.
    public unsafe partial struct StepLfo : IDspNode
    {
        public const int MaxSteps = 16;

        [System.Serializable]
        public unsafe partial struct Params
        {
            [UnityEngine.Range(1, MaxSteps)] public int count;
            public fixed float values[MaxSteps];
            // Milliseconds to slew across the full [-1, 1] range. 0 = instant steps.
            [UnityEngine.Range(0f, 2000f)] public float slewMs;
            public StepDirection direction;

            public void SetValues(float* v, int n)
            {
                count = math.clamp(n, 1, MaxSteps);
                for (var i = 0; i < count; i++) values[i] = v[i];
            }

            public void SetValues(float[] v)
            {
                var n = v != null ? v.Length : 0;
                count = math.clamp(n, 1, MaxSteps);
                for (var i = 0; i < count; i++) values[i] = v[i];
            }

            public static Params Default
            {
                get
                {
                    var d = new Params
                    {
                        count = 4,
                        slewMs = 0f,
                        direction = StepDirection.Forward
                    };
                    d.values[0] = -1f;
                    d.values[1] = -0.33f;
                    d.values[2] = 0.33f;
                    d.values[3] = 1f;
                    return d;
                }
            }

        }

        public Params p;

        float sampleRate;
        int index;
        int pingDir;    // +1 or -1, only used by PingPong
        float current;  // slewed output
        uint rng;
        bool started;

        public StepLfo(float sampleRate, Params p, uint seed = 0x9E3779B9u)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            index = 0;
            pingDir = 1;
            current = 0f;
            rng = seed == 0u ? 1u : seed;
            started = false;
        }

        public int Index => index;
        public float Value => current;

        // Advance to the next value according to the direction mode. The first call
        // does not advance -- it selects the starting value -- so that Step() on the
        // very first clock boundary plays index 0 rather than skipping it.
        public void Step()
        {
            var count = math.max(1, p.count);

            if (!started)
            {
                started = true;
                index = p.direction == StepDirection.Reverse ? count - 1 : 0;
                pingDir = 1;
                return;
            }

            switch (p.direction)
            {
                case StepDirection.Reverse:
                    index--;
                    if (index < 0) index = count - 1;
                    break;

                case StepDirection.PingPong:
                    if (count == 1) { index = 0; break; }
                    index += pingDir;
                    if (index >= count) { index = count - 2; pingDir = -1; }
                    else if (index < 0) { index = 1; pingDir = 1; }
                    break;

                case StepDirection.Random:
                    index = (int)(NextRandom() * count);
                    if (index >= count) index = count - 1;
                    break;

                default: // Forward
                    index++;
                    if (index >= count) index = 0;
                    break;
            }
        }

        // Produce one sample, gliding toward the current step's value.
        public float Next()
        {
            var target = TargetValue();

            if (p.slewMs <= 0f)
            {
                current = target;
                return current;
            }

            // Linear slew: cover the full [-1, 1] range (2 units) in slewMs.
            var step = 2f / (p.slewMs * 0.001f * sampleRate);
            var delta = target - current;
            var move = math.clamp(delta, -step, step);
            current += move;
            return current;
        }

        float TargetValue()
        {
            var count = math.max(1, p.count);
            var i = math.clamp(started ? index : 0, 0, count - 1);
            return p.values[i];
        }

        float NextRandom()
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return (rng & 0xFFFFFF) / (float)0x1000000;
        }
    }
}
