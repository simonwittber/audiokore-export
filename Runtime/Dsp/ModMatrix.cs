using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // One route: a source, a target, and how far the target moves per unit of the source (-1..1).
    // The source and target are stored as id + 1, so a route that was never set (all zero) is empty.
    [System.Serializable]
    public struct ModRoute
    {
        public int source;
        public int target;
        public float depth;

        public int SourceId => source - 1;
        public int TargetId => target - 1;
    }

    // A routing matrix: a fixed number of route slots, each sending one source to one target, scaled by its depth.
    // An empty slot does nothing.
    // Source and target ids are small numbers that each node publishes (see ModCatalog).
    // Each target offset is in the target's own slider travel (0..1).
    public unsafe partial struct ModMatrix : IDspNode
    {
        public const int Slots = 8;
        public const int MaxSources = 8;
        public const int MaxTargets = 64;
        public const int Empty = -1;

        [System.Serializable]
        public partial struct Params
        {
            // Each slot is its own field, so the editor can read and write it by name.
            public ModRoute slot0, slot1, slot2, slot3, slot4, slot5, slot6, slot7;

            public ModRoute this[int slot]
            {
                get
                {
                    switch (slot)
                    {
                        case 0: return slot0;
                        case 1: return slot1;
                        case 2: return slot2;
                        case 3: return slot3;
                        case 4: return slot4;
                        case 5: return slot5;
                        case 6: return slot6;
                        case 7: return slot7;
                        default: return default;
                    }
                }
                set
                {
                    switch (slot)
                    {
                        case 0: slot0 = value; break;
                        case 1: slot1 = value; break;
                        case 2: slot2 = value; break;
                        case 3: slot3 = value; break;
                        case 4: slot4 = value; break;
                        case 5: slot5 = value; break;
                        case 6: slot6 = value; break;
                        case 7: slot7 = value; break;
                    }
                }
            }

            // Every slot empty.
            public static Params Default => new Params();

            // Fills one slot with a route. Use Empty for the source or target to leave the slot unconnected.
            public void SetRoute(int slot, int source, int target, float depth)
            {
                this[slot] = new ModRoute { source = source + 1, target = target + 1, depth = depth };
            }

            // Depths slide. The routes themselves are whole choices, so they snap to 'b'.
            public static Params Lerp(in Params a, in Params b, float k)
            {
                var t = b;
                for (var i = 0; i < Slots; i++)
                {
                    var route = t[i];
                    route.depth = math.lerp(a[i].depth, b[i].depth, k);
                    t[i] = route;
                }
                return t;
            }
        }

        // Runtime-only, per block: each source's value and each target's summed offset, for the editor's live view.
        public unsafe struct Telemetry
        {
            public fixed float sourceValues[MaxSources];
            public fixed float targetOffsets[MaxTargets];

            // The summed movement of a target at the last sample, 0 for an id outside the matrix.
            public float TargetOffset(int target) => (uint)target < MaxTargets ? targetOffsets[target] : 0f;
        }

        // The routes, copied out of the params when they change, so the audio thread reads plain arrays.
        fixed int m_RouteSource[Slots];
        fixed int m_RouteTarget[Slots];
        fixed float m_RouteDepth[Slots];

        // Per sample: the current value of each source, written by the node that owns it.
        fixed float m_SourceValues[MaxSources];

        // Per sample: the summed movement of each target, from every route that reaches it.
        fixed float m_TargetOffsets[MaxTargets];

        public ModMatrix(Params p)
        {
            this = default;
            Sync(p);
        }

        // Copies the routes in. Call when the params change (once per block is enough).
        public void Sync(in Params p)
        {
            for (var s = 0; s < Slots; s++)
            {
                var route = p[s];
                m_RouteSource[s] = route.SourceId;
                m_RouteTarget[s] = route.TargetId;
                m_RouteDepth[s] = route.depth;
            }
        }

        // Sets the value of a source for this sample. Ids outside the matrix are ignored.
        public void SetSource(int id, float value)
        {
            if ((uint)id < MaxSources) m_SourceValues[id] = value;
        }

        // The summed movement of a target for this sample, 0 when nothing reaches it.
        public float Offset(int target) => (uint)target < MaxTargets ? m_TargetOffsets[target] : 0f;

        // Sums every route into its target's offset. Call once per sample, after the sources are set.
        public void Compute()
        {
            for (var t = 0; t < MaxTargets; t++) m_TargetOffsets[t] = 0f;

            for (var s = 0; s < Slots; s++)
            {
                var source = m_RouteSource[s];
                var target = m_RouteTarget[s];
                if ((uint)source >= MaxSources || (uint)target >= MaxTargets) continue;
                m_TargetOffsets[target] += m_RouteDepth[s] * m_SourceValues[source];
            }
        }

        // The most a target can move: the depths of its routes added up, as if every source sat at full value (1).
        // Used to work out how far a parameter can reach before any audio plays (see GranularTexture.Reach).
        public static float Reach(in Params p, int target)
        {
            var reach = 0f;
            for (var s = 0; s < Slots; s++)
            {
                var route = p[s];
                if (route.TargetId == target && route.SourceId >= 0) reach += math.abs(route.depth);
            }
            return reach;
        }

        // Copies the current values into the telemetry the editor reads.
        public void Publish(ref Telemetry telemetry)
        {
            for (var s = 0; s < MaxSources; s++) telemetry.sourceValues[s] = m_SourceValues[s];
            for (var t = 0; t < MaxTargets; t++) telemetry.targetOffsets[t] = m_TargetOffsets[t];
        }
    }

    // One source or target that a node publishes: its id, and for a target, the range of its slider.
    // Names and slider paths are for the editor, so they are not kept here.
    public readonly struct ModEndpoint
    {
        public readonly int id;
        public readonly float min;       // the slider's range (targets only)
        public readonly float max;
        public readonly bool logarithmic; // the slider is on a log scale

        public ModEndpoint(int id, float min = 0f, float max = 1f, bool logarithmic = false)
        {
            this.id = id;
            this.min = min;
            this.max = max;
            this.logarithmic = logarithmic;
        }
    }

    // Collects the sources and targets that every node publishes.
    // It is built once, on first use, before the editor or any matrix needs the lists.
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    public sealed class ModCatalog
    {
        static ModCatalog s_Shared;

        readonly List<ModEndpoint> m_Sources = new List<ModEndpoint>();
        readonly List<ModEndpoint> m_Targets = new List<ModEndpoint>();

        public IReadOnlyList<ModEndpoint> Sources => m_Sources;
        public IReadOnlyList<ModEndpoint> Targets => m_Targets;

        // The catalog of every published source and target.
        public static ModCatalog Shared
        {
            get
            {
                if (s_Shared == null) s_Shared = Build();
                return s_Shared;
            }
        }

        static ModCatalog Build()
        {
            var catalog = new ModCatalog();
            GranularTexture.Publish(catalog);
            return catalog;
        }

        public void Source(int id) => Add(m_Sources, new ModEndpoint(id), ModMatrix.MaxSources);

        // A target with its slider's range (see ModEndpoint).
        public void Target(int id, float min, float max, bool logarithmic = false) =>
            Add(m_Targets, new ModEndpoint(id, min, max, logarithmic), ModMatrix.MaxTargets);

        static void Add(List<ModEndpoint> list, ModEndpoint endpoint, int limit)
        {
            var id = endpoint.id;
            if (id < 0 || id >= limit) throw new ArgumentOutOfRangeException(nameof(id), $"id {id} is outside 0..{limit - 1}");

            foreach (var existing in list)
            {
                if (existing.id == id) throw new ArgumentException($"id {id} is already published");
            }
            list.Add(endpoint);
        }
    }
}
