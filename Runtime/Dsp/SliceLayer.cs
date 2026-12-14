using Dffrnt.AudioKore.Sources;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // The texture's slicer: one source cut into equal slices, played in a pattern on the rhythm clock, then through its own filter.
    // It is a separate signal chain from the grains: the texture sums its output in before the EQ, so the EQ, widener and limiter see both.
    // The texture picks the source (always its 4th slot) and runs the clock, on the rhythm's tempo and this layer's own subdivision.
    // The node is told when a step begins, so it owns no clock.
    //
    // The playing order is a pattern: a list of slice numbers, with rests, that covers every slice.
    // Up to four patterns play one after another, and the round then repeats.
    // A pattern stores only its order and a seed, and its list is rebuilt from those, so a random pattern keeps its shuffle until its seed changes.
    // Voice storage and the pattern lists come from the arena, so it follows the three-phase contract (the texture allocates, seals, then binds).
    public unsafe partial struct SliceLayer : IDspNode, IStatefulNode
    {
        public const int MaxPatterns = 4;
        public const int MaxSlices = 256;
        public const int MaxRests = 16;

        // The longest list a pattern can build: a ping-pong over every slice (the two ends play once).
        public const int MaxSteps = MaxSlices * 2;

        // How one pattern orders the slices.
        // Forward, Reverse and PingPong go through every slice.
        // Random goes through every slice and the rests in a shuffle that is kept until the seed changes (the editor's reshuffle button).
        [System.Serializable]
        public struct Pattern
        {
            public StepDirection order;
            [UnityEngine.Range(0, MaxRests)] public int restCount; // Random only: steps that play nothing, placed among the slices by the shuffle
            public int seed;                                        // Random only: the shuffle
        }

        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;
            [UnityEngine.Tooltip("Solo: the slices alone feed the limiter and crossover, and every other layer falls silent.")]
            public bool solo;
            [UnityEngine.Tooltip("Fade: the slices fade in or out over the instrument's fade length (in beats, set on the instrument card) instead of switching. The card's F button lights while the layer is faded out.")]
            public bool fade;
            public SampleSlicer.Params slicer; // the slice mode and order are ignored: the layer cuts a grid and plays its patterns
            public Subdivision subdivision; // a slice fires on every step of this grid, at the rhythm's tempo
            [UnityEngine.Range(1, MaxPatterns)] public int patternCount; // how many of the patterns below play (0 counts as 1)
            public Pattern pattern1;
            public Pattern pattern2;
            public Pattern pattern3;
            public Pattern pattern4;
            public StateVariableFilter.Params toneFilter; // the layer's own filter, after the slicer
            [UnityEngine.Range(0f, 1f)] public float reverbSend; // how much of the layer also goes into the global reverb (0 for an older preset)
            [UnityEngine.Range(0f, 1f)] public float duck; // how far the layer's level pulls the grains down (0 for an older preset: no ducking)
            [UnityEngine.Range(10f, 1000f)] public float duckReleaseMs; // how fast the grains come back up (an older preset's 0 counts as the minimum)

            // A fresh preset starts with the layer bypassed, so adding it does not change what a preset sounds like.
            public static Params Default => new Params
            {
                bypass = true,
                slicer = SampleSlicer.Params.Default,
                subdivision = Subdivision.Eighth,
                duckReleaseMs = 150f,
                patternCount = 1,
                pattern1 = new Pattern { order = StepDirection.Forward, seed = 1 },
                pattern2 = new Pattern { order = StepDirection.Forward, seed = 2 },
                pattern3 = new Pattern { order = StepDirection.Forward, seed = 3 },
                pattern4 = new Pattern { order = StepDirection.Forward, seed = 4 },
                toneFilter = new StateVariableFilter.Params
                {
                    mode = FilterMode.Lowpass,
                    cutoffHz = 8000f,
                    resonanceQ = 0.9f
                }
            };

            // The patterns snap: they are choices, not values that blend.
        }

        public Params p;

        SampleSlicer m_Slicer;
        StateVariableFilter m_Filter;
        BypassFade m_Fade;
        bool m_Playing;   // false once a bypassed layer has been cleared, so the clear runs once

        // The slice triggered on the last step, -1 for a rest or a bypassed layer. Written by the audio thread, read by the editor via telemetry.
        public int activeSlice;

        // The layer's current output level: 1 when active, 0 when fully bypassed (the bypass fade).
        // The owner uses it to gate anything fed from the layer, so a silent layer cannot feed it.
        public float Level => m_Fade.Mix;

        AudioMemory m_Memory;
        AudioMemoryPointer<int> m_Steps; // each pattern's list of slice numbers, -1 for a rest, MaxSteps apart
        int m_Pattern;    // the pattern playing now
        int m_Step;       // the next step to play in it

        // What each built list was built from, so a list is rebuilt only when its order, seed, rests or the slice count change.
        int4 m_BuiltOrder;
        int4 m_BuiltSeed;
        int4 m_BuiltRests;
        int4 m_BuiltSlices;
        int4 m_Length;

        // SETUP phase: the slicer takes its voices from the arena, and the patterns their lists.
        public SliceLayer(float sampleRate, ref AudioMemory memory, Params p)
        {
            this = default;
            this.p = p;
            m_Slicer = new SampleSlicer(sampleRate, ref memory, p.slicer);
            m_Filter = new StateVariableFilter(sampleRate, p.toneFilter);
            m_Steps = memory.AllocateArray<int>(MaxPatterns * MaxSteps);
            m_BuiltSlices = new int4(-1);
            m_Fade.Configure(math.max(1f, sampleRate));
            m_Fade.Snap(p.bypass ? 0f : 1f);
            activeSlice = -1;
        }

        // IStatefulNode: the layer's voices and pattern lists come from the root's shared arena.
        // The constructor is kept for standalone use (the tests build a layer over their own arena).
        public void Allocate(int sampleRate, int blockFrames, ref AudioMemory memory)
        {
            this = new SliceLayer(sampleRate, ref memory, p);
        }

        // The arena is owned by the root and freed there; the layer's slices die with it.
        public void Release() { }

        // BIND phase: capture the sealed arena.
        public void Bind(AudioMemory memory)
        {
            m_Memory = memory;
            m_Slicer.Bind(memory);
        }

        // One mono sample, copied to both channels. 'step' is true on the sample a step of the layer's subdivision begins.
        // The cutoff is passed in so the owner can apply its modulation first.
        // An empty source plays nothing.
        public void Next(in SampleSource source, bool step, float cutoffHz, out float left, out float right)
        {
            var target = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(target))
            {
                if (m_Playing)
                {
                    m_Slicer.Reset();
                    m_Pattern = 0;
                    m_Step = 0;
                    m_Playing = false;
                }
                activeSlice = -1;
                left = 0f;
                right = 0f;
                return;
            }

            m_Playing = true;
            m_Slicer.p = p.slicer;
            m_Slicer.p.sliceMode = SliceMode.Grid;

            if (step) PlayStep(source);

            m_Slicer.Next(source, out var sample, out _);

            m_Filter.p = p.toneFilter;
            m_Filter.p.cutoffHz = cutoffHz;
            sample = m_Filter.Process(sample) * m_Fade.Next(target);

            left = sample;
            right = sample;
        }

        // Plays the next step of the current pattern (a rest plays nothing), then moves on, to the next pattern at the end of this one.
        void PlayStep(in SampleSource source)
        {
            var count = math.clamp(p.patternCount, 1, MaxPatterns);
            var sliceCount = math.clamp(p.slicer.sliceCount, 1, MaxSlices);
            var steps = (int*)m_Memory.View(m_Steps).GetUnsafePtr();
            for (var i = 0; i < count; i++) Build(steps, i, sliceCount);

            if (m_Pattern >= count)
            {
                m_Pattern = 0;
                m_Step = 0;
            }
            if (m_Step >= m_Length[m_Pattern]) m_Step = 0;

            var slice = steps[m_Pattern * MaxSteps + m_Step];
            if (++m_Step >= m_Length[m_Pattern])
            {
                m_Step = 0;
                m_Pattern = (m_Pattern + 1) % count;
            }

            activeSlice = slice;
            if (slice >= 0) m_Slicer.Trigger(source, slice);
        }

        Pattern PatternAt(int index)
        {
            switch (index)
            {
                case 0: return p.pattern1;
                case 1: return p.pattern2;
                case 2: return p.pattern3;
                default: return p.pattern4;
            }
        }

        // Rebuilds a pattern's list when anything it was built from has changed.
        // The pattern playing then starts again from its first step, so a reshuffle is heard straight away.
        void Build(int* steps, int index, int sliceCount)
        {
            var pattern = PatternAt(index);
            var order = (int)pattern.order;
            if (m_BuiltOrder[index] == order && m_BuiltSeed[index] == pattern.seed && m_BuiltRests[index] == pattern.restCount && m_BuiltSlices[index] == sliceCount) return;

            m_Length[index] = BuildList(steps + index * MaxSteps, pattern, sliceCount);
            m_BuiltOrder[index] = order;
            m_BuiltSeed[index] = pattern.seed;
            m_BuiltRests[index] = pattern.restCount;
            m_BuiltSlices[index] = sliceCount;
            if (index == m_Pattern) m_Step = 0;
        }

        // Writes a pattern's slice numbers (-1 for a rest) and returns how many.
        // The same pattern and slice count always build the same list, so a random pattern stays the same on every round until its seed changes.
        public static int BuildList(int* list, in Pattern pattern, int sliceCount)
        {
            var n = math.clamp(sliceCount, 1, MaxSlices);

            switch (pattern.order)
            {
                case StepDirection.Reverse:
                    for (var i = 0; i < n; i++) list[i] = n - 1 - i;
                    return n;

                case StepDirection.PingPong:
                {
                    var length = n;
                    for (var i = 0; i < n; i++) list[i] = i;
                    for (var i = n - 2; i >= 1; i--) list[length++] = i;
                    return length;
                }

                case StepDirection.Random:
                {
                    var length = n + math.clamp(pattern.restCount, 0, MaxRests);
                    for (var i = 0; i < n; i++) list[i] = i;
                    for (var i = n; i < length; i++) list[i] = -1;

                    // Fisher-Yates, so the rests land at random places among the slices.
                    var state = (uint)pattern.seed * 2654435761u;
                    if (state == 0u) state = 1u;
                    for (var i = length - 1; i > 0; i--)
                    {
                        state ^= state << 13;
                        state ^= state >> 17;
                        state ^= state << 5;
                        var j = (int)(state % (uint)(i + 1));
                        var held = list[i];
                        list[i] = list[j];
                        list[j] = held;
                    }
                    return length;
                }

                default:
                    for (var i = 0; i < n; i++) list[i] = i;
                    return n;
            }
        }
    }
}
