using Dffrnt.AudioKore.Notes;
using Dffrnt.AudioKore.Sources;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Which intervals Thicken adds around a grain's own note.
    public enum ThickenInterval : byte
    {
        Octave,         // +-12 semitones
        Fifth,          // a fifth up (+7) or a fourth down (-5): the same note name either way
        OctaveAndFifth  // either of the above, picked evenly
    }

    // A granular node with up to four sources. Each grain picks one of three spawn points when it starts and keeps it until it ends.
    //
    // Only the first 'sourceCount' sources are used. They sit on a vertical stack: source i at height i / (sourceCount - 1) (0 to 1).
    // Three draggable points (x, y) define where grains spawn: x is the position on the shared timeline (0..1),
    // y is the source blend height (0..1). A y exactly at a source's height plays only that source;
    // between two sources the Gaussian falloff blends them (see PointChances).
    // An empty source (length 0) is never picked, and the others share its chance.
    //
    // All the used sources share one timeline, as long as the longest of them. A shorter source repeats to fill it.
    //
    // New grains start on the owner's clock: grainsPerStep per step of the granular grid (see stepsPerSecond).
    // Each grain picks one of the three points in turn (round-robin); its x is the grain's position and its y selects the source.
    // A grain that finishes frees its slot in a pool of Grains slots.
    // If every slot is busy, a new grain is skipped and counted in telemetry.
    //
    // The struct is split by concern across three files:
    //   Granular.cs          types, state, initialisation and the shared source maths
    //   Granular.Play.cs     the per-sample process (Next), windowing and reading
    //   Granular.Respawn.cs  starting a new grain: picking its point and source
    public unsafe partial struct Granular : IDspNode
    {
        // The size of the grain pool: the most grains that can sound at once.
        public const int Grains = 4096;
        public const int Sources = SourceSet.Count;

        // Grain length slider limits (ms), shared by the [LogRange] attribute and anything that modulates grain length.
        public const float MinGrainMs = 5f;
        public const float MaxGrainMs = 1000f;

        // Grains started per step of the granular grid. At 4096 a 1000 ms grain cloud fills the whole pool;
        // the effective rate is clamped to MaxGrainsPerSecond so a fast grid cannot flood it.
        public const float MinGrainsPerStep = 1f;
        public const float MaxGrainsPerStep = 64f;
        public const float MaxGrainsPerSecond = 8192f;

        // Largest spreads around the Length and Level centres (0 = every grain gets the centre value).
        public const float MaxLengthSpreadOctaves = 2f;
        public const float MaxLevelSpreadDb = 12f;
        public const int MaxPitches = 8;
        public const int MaxThickenOctaves = 2;
        internal const int WindowTableSize = 256;

        // Stochastic event rates (events per second while spawning; 0 = off).
        public const float MaxSparkleRate = 20f;
        public const float MaxStingRate = 10f;

        // The fastest auto pan rate (Hz).
        public const float MaxAutoPanRate = 10f;

        // How the sources are chosen and placed: three draggable points.
        [System.Serializable]
        public partial struct SourceParams
        {
            // Three spawn points: x = position on the shared timeline (0..1), y = source blend height (0..1).
            // Each grain picks one of the three in turn; its x is the grain's position and its y selects the source.
            [UnityEngine.Tooltip("Spawn point 1: x is its place on the timeline, y picks which source it plays.")]
            public float2 point0;
            [UnityEngine.Tooltip("Spawn point 2.")]
            public float2 point1;
            [UnityEngine.Tooltip("Spawn point 3.")]
            public float2 point2;

            // Per point: the level multiplier (0..1) and the auto pan the point's grains take.
            // The pan swings left and right of its centre at 'rate' (Hz) by 'depth' (0..1 of full pan).
            [UnityEngine.Range(0f, 1f)]
            [UnityEngine.Tooltip("Each spawn point's level (0..1). The grains it starts all take this level.")]
            public float3 pointLevels;
            [UnityEngine.Range(-1f, 1f)]
            [UnityEngine.Tooltip("Each spawn point's pan centre (-1 left .. +1 right). The grains it starts oscillate around it.")]
            public float3 pointPanCenters;
            [UnityEngine.Range(0f, MaxAutoPanRate)]
            [UnityEngine.Tooltip("Each spawn point's auto pan rate (Hz). The grains it starts swing at this rate.")]
            public float3 pointPanRates;
            [UnityEngine.Range(0f, 1f)]
            [UnityEngine.Tooltip("Each spawn point's auto pan depth (0..1). How far its grains swing from the centre.")]
            public float3 pointPanDepths;

            // Per source: the MIDI note the clip naturally sounds at (0 = not set).
            [UnityEngine.Tooltip("The MIDI note each clip naturally sounds at. 0 uses the Reference note on the Granular card.")]
            public int4 referenceNotes;

            public static SourceParams Default => new SourceParams
            {
                point0 = new float2(0.5f, 0f),
                point1 = new float2(0.5f, 0.5f),
                point2 = new float2(0.5f, 1f),
                pointLevels = new float3(1f, 1f, 1f),
                pointPanCenters = float3.zero,
                pointPanRates = new float3(0.25f, 0.25f, 0.25f),
                pointPanDepths = new float3(0.5f, 0.5f, 0.5f)
            };

            // The preset's anchor: the average of the three points' x values.
            public float Anchor => (point0.x + point1.x + point2.x) / 3f;

            // The point levels as the grains use them: the all-zero vector (presets made before the point
            // levels existed store nothing, which loads as zero) counts as full level.
            public float3 EffectivePointLevels
            {
                get
                {
                    var levels = math.clamp(pointLevels, 0f, 1f);
                    return levels.x + levels.y + levels.z > 0f ? levels : new float3(1f, 1f, 1f);
                }
            }


            // The reference notes with every unset (0) one replaced by 'fallback', so presets made before sources existed keep their note.
            public int4 ReferenceNotesOr(int fallback)
            {
                var notes = referenceNotes;
                for (var i = 0; i < Sources; i++)
                    if (notes[i] == 0) notes[i] = fallback;
                return notes;
            }

            // The x value of point i (0, 1, or 2).
            public float PointX(int i)
            {
                switch (i)
                {
                    case 0: return point0.x;
                    case 1: return point1.x;
                    default: return point2.x;
                }
            }

            // The y value of point i (0, 1, or 2).
            public float PointY(int i)
            {
                switch (i)
                {
                    case 0: return point0.y;
                    case 1: return point1.y;
                    default: return point2.y;
                }
            }

            // The level of point i (0, 1, or 2).
            public float PointLevel(int i)
            {
                switch (i)
                {
                    case 0: return pointLevels.x;
                    case 1: return pointLevels.y;
                    default: return pointLevels.z;
                }
            }

            // The pan centre of point i (0, 1, or 2), -1 left .. +1 right.
            public float PointPanCenter(int i)
            {
                switch (i)
                {
                    case 0: return pointPanCenters.x;
                    case 1: return pointPanCenters.y;
                    default: return pointPanCenters.z;
                }
            }

            // The auto pan rate of point i (0, 1, or 2), in Hz.
            public float PointPanRate(int i)
            {
                switch (i)
                {
                    case 0: return pointPanRates.x;
                    case 1: return pointPanRates.y;
                    default: return pointPanRates.z;
                }
            }

            // The auto pan depth of point i (0, 1, or 2), 0..1 of a full pan.
            public float PointPanDepth(int i)
            {
                switch (i)
                {
                    case 0: return pointPanDepths.x;
                    case 1: return pointPanDepths.y;
                    default: return pointPanDepths.z;
                }
            }
        }

        [System.Serializable]
        public unsafe partial struct Params
        {
            public bool bypass;
            [UnityEngine.Range(1, Sources)] public int sourceCount; // how many sources the grains may play, counted from the first (0 counts as 1)
            public SourceParams sources;
            [UnityEngine.Tooltip("New grains started per step of the granular grid.")]
            [LogRange(MinGrainsPerStep, MaxGrainsPerStep)] public float grainsPerStep;
            // The step grid the grains ride, as a division of the rhythm's beat (the same choices as the rhythm LFO's grid).
            [UnityEngine.Tooltip("The musical grid the grains ride: each step of this grid starts grainsPerStep grains, at the rhythm's tempo.")]
            public Subdivision subdivision;
            [UnityEngine.Range(0f, MaxSparkleRate)] public float sparkleRate; // one-shot glinting grains per second (0 = off)
            [UnityEngine.Range(0f, MaxStingRate)] public float stingRate; // percussive grain bursts per second (0 = off)
            public bool gateClosed; // the gate's toggle, used when no route drives the gate: a closed gate starts no new grains
            [LogRange(MinGrainMs, MaxGrainMs)] public float grainMs; // centre of the grain length range
            [UnityEngine.Range(0f, MaxLengthSpreadOctaves)] public float grainMsSpreadOctaves; // each grain's length is picked within +/- this many octaves of grainMs
            [UnityEngine.Range(0f, 500f)] public float spreadMs;
            [UnityEngine.Range(0.25f, 4f)] public float rate;
            [UnityEngine.Range(-1f, 1f)] public float windowShape;
            [UnityEngine.Range(0f, 1f)] public float reverseProbability;
            [UnityEngine.Range(0f, 1f)] public float subProbability; // chance a new grain is a sub grain: the chord's lowest note, low and centred (see SubNote)
            [UnityEngine.Range(0, 127)] public int subCeilingNote; // sub grains drop by octaves to at or below this MIDI note (0 counts as 36, C2)
            [UnityEngine.Range(0f, 1f)] public float thickenProbability; // chance a new grain is an octave grain: its own note moved up or down by whole octaves
            [UnityEngine.Range(1, MaxThickenOctaves)] public int thickenOctaves; // octave grains pick evenly from -this..-1 and +1..+this (0 counts as 1)
            public ThickenInterval thickenInterval; // octaves, fifths, or both (see ThickenSemitones)
            [UnityEngine.Range(0f, 1f)] public float amplitude; // centre of the grain level range
            [UnityEngine.Range(0f, MaxLevelSpreadDb)] public float amplitudeSpreadDb; // each grain's level is picked within +/- this many dB of amplitude

            // The MIDI note the loaded sample naturally sounds at. A chord note equal to
            // this plays the sample unshifted (rate 1); others transpose relative to it.
            // Default 60 (C4). Set this to the actual pitch of your sample.
            // Sources with their own reference note (see SourceParams) use that instead.
            [UnityEngine.Range(0, 127)] public int referenceNote;

            // The chord to spread grains across, as absolute MIDI notes. Each note is
            // transposed relative to referenceNote (see PitchOffset), so picking specific
            // pitches actually changes the grain rates.
            public Chord chord;

            // Number of notes to spread grains over (>= 1 so a single-voice pass still
            // works even with an empty chord).
            public int VoiceCount => math.max(1, chord.Count);

            // Semitone offset for voice 'index', relative to referenceNote. Empty chord
            // -> 0 (natural rate).
            public float PitchOffset(int index)
            {
                var reference = referenceNote == 0 ? 60 : referenceNote; // default C4
                if (chord.Count <= 0) return 0f;

                var seen = 0;
                for (var i = 0; i < Chord.Capacity; i++)
                {
                    if (!chord.TryGet(i, out var n, out _)) continue;
                    if (seen == index) return n - reference;
                    seen++;
                }
                return 0f;
            }

            const int k_DefaultSubCeilingNote = 36; // C2

            // The chord's lowest note, or the reference note when the chord is empty.
            public int LowestNote()
            {
                var lowest = int.MaxValue;
                for (var i = 0; i < Chord.Capacity; i++)
                    if (chord.TryGet(i, out var n, out _) && n < lowest) lowest = n;
                return lowest == int.MaxValue ? (referenceNote == 0 ? 60 : referenceNote) : lowest;
            }

            // The note a sub grain plays: the chord's lowest note an octave down, then further octaves down until it is at or
            // below the sub ceiling. It stays in key whatever register the chord is in.
            public int SubNote()
            {
                var ceiling = subCeilingNote > 0 ? subCeilingNote : k_DefaultSubCeilingNote;
                var note = LowestNote() - 12;
                while (note > ceiling) note -= 12;
                return note;
            }

            public static Params Default
            {
                get
                {
                    var d = new Params
                    {
                        sourceCount = Sources,
                        sources = SourceParams.Default,
                        grainsPerStep = 8f,
                        subdivision = Subdivision.Sixteenth,
                        grainMs = 120f,
                        grainMsSpreadOctaves = 0f,
                        spreadMs = 50f,
                        rate = 1f,
                        windowShape = 0f,
                        reverseProbability = 0f,
                        amplitude = 0.8f,
                        amplitudeSpreadDb = 0f,
                        referenceNote = 60, // C4
                        subCeilingNote = k_DefaultSubCeilingNote,
                        thickenOctaves = 1
                    };
                    return d; // empty chord -> single natural-pitch voice
                }
            }

        }

        internal struct Grain
        {
            public float start;
            public float phase;
            public float dir;
            public float inc;
            public float samples;
            public float rate;
            public float ampU;    // where this grain sits in the level spread (-1 = lowest, 1 = highest), picked at spawn
            public float ampGain; // the gain for ampU at the current level spread, refreshed whenever the spread changes
            public float gain;    // the grain's whole level: ampGain with the amplitude and window mean applied, refreshed whenever any of them changes
            public int source;    // which source the grain plays
            public int point;      // which spawn point the grain started from (its level and pan come from there)
            public float gainL;    // the pan gain for this sample (updated each sample from the point's pan)
            public float gainR;
            public float boost;     // a one-off level lift (the sparkle grains take 1.25)
            public bool active;   // false while the slot is free for a new grain
        }

        public struct Telemetry
        {
            public float position;           // the anchor (average of the three points' x)
            public float3 pointPositions;    // the x of each spawn point on the shared timeline, after the modulation routes
            public int grainCount;
            public float4 minGrainPosition;  // per source, 0..1 of that source's length
            public float4 maxGrainPosition;
            public int droppedSpawns;        // running total of new grains skipped because every slot was busy
            public long grainUpdates;        // running total of grain updates: one per sounding grain per sample, the main per-sample work
            public int peakGrains;           // the most grains sounding in any one sample since the node was built

            // The live spawn settings the node is actually using, for editor diagnostics.
            public Subdivision liveSubdivision;
            public float liveGrainsPerStep;
            public float liveStepsPerSecond;

            // The scrub range over all the sources in use, for views that show one clip.
            public float OverallMin
            {
                get
                {
                    var min = 1f;
                    for (var s = 0; s < Sources; s++)
                    {
                        if (maxGrainPosition[s] <= 0f) continue;
                        min = math.min(min, minGrainPosition[s]);
                    }
                    return math.min(min, OverallMax);
                }
            }

            public float OverallMax
            {
                get
                {
                    var max = 0f;
                    for (var s = 0; s < Sources; s++)
                    {
                        if (maxGrainPosition[s] <= 0f) continue;
                        max = math.max(max, maxGrainPosition[s]);
                    }
                    return max;
                }
            }
        }

        public Params p;
        public Telemetry telemetry;

        // Timing of this block's grain work, filled while timing is on. GranularTexture collects and clears it each block.
        public SectionTimes sections;

        // The scrub range is only for the editor's display, so the grains' read positions are tracked on one sample in RangeTrackInterval.
        const int RangeTrackInterval = 16;
        int m_RangeCounter;

        // Settings that cannot be blended (chord, position, reference notes) hand over grain by grain.
        // The owner sets the outgoing preset's values here, and altChance (1 = every new grain uses them) falls to 0 over the fade.
        public Chord altChord;
        public float3 altPoints;      // the outgoing preset's three spawn points' x values
        public float3 altPointLevels; // the outgoing preset's three spawn points' levels
        public int4 altReferenceNotes;
        public float altChance;

        // A chord change hands over the same way: new grains pick the chord before the change with chordFadeChance, which falls to 0 over the fade.
        public Chord chordFadeFrom;
        public float chordFadeChance;

        // Gate: while 'gated' is set, no new grain starts unless 'gateOpen' is set. Grains already sounding play to the end of their window.
        // The owner sets gateOpen each sample.
        public bool gated;
        public bool gateOpen;

        // The owner's clock step rate (steps per second), set each sample. The spawn rate is grainsPerStep per step.
        // 0 (no clock) starts no new grains, the same way a closed gate does.
        public float stepsPerSecond;

        // Whether new grains may start this sample.
        bool Spawning => !gated || gateOpen;

        float sampleRate;

        AudioMemory m_Memory;   // captured arena (bind after seal -> pointer-stable)
        AudioMemoryPointer<Grain> grains;
        AudioMemoryPointer<float> windowTable;
        AudioMemoryPointer<int> freeSlots;
        Grain* m_Grains;   // resolved once in Bind, the sealed arena never moves
        float* m_Window;
        int* m_Free;       // the free-slot stack, resolved once in Bind

        uint rng;

        // Spawn clock: rises by (grainsPerStep * stepsPerSecond) / sampleRate each sample, and a grain starts each time it passes 1.
        float m_SpawnClock;
        // The auto pan's shared swing phase, one per point (radians). It keeps running each sample, so new grains
        // join the swing where it is instead of restarting it.
        float3 m_PanPhases;
        // Event clocks: each rises by its rate / sampleRate while spawning, firing the corresponding event on every pass of 1.
        float m_SparkleClock;
        float m_StingClock;
        // How many grains have started so far, so the chord voices take turns in order.
        int m_Spawns;
        // How many entries of the free-slot stack hold a free slot.
        int freeCount;

        // The slots that hold a sounding grain, packed at the front. activeCount says how many entries are valid.
        AudioMemoryPointer<int> activeSlots;
        int* m_Active;
        int activeCount;

        // The length of each source this sample (0 = empty or not in use), read when a grain starts and while it plays.
        int4 m_Lengths;

        // The window table follows p.windowShape, so grains playing while it moves change shape gradually.
        float m_TableShape;
        float m_TableMean;
        bool m_TableValid;

        float cachedAmplitudeSpreadDb; // level spread the grains' ampGain values were computed for
        float3 m_GainPointLevels;      // point levels the grains' gain values were computed for
        float m_GainAmplitude;         // amplitude and window mean gain the grains' gain values were computed for
        float m_GainInvMean;

        BypassFade m_Fade;

        // INITIALISATION. The constructor allocates everything, and Bind captures the sealed arena. Both run once, before any block.
        public Granular(float sampleRate, ref AudioMemory memory, Params p)
        {
            this = default; // also zeroes telemetry

            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            rng = 0x9E3779B9u;
            m_SpawnClock = 1f; // starts at 1, so the first grain starts on the first sample
            m_Fade.Configure(this.sampleRate);

            grains = memory.AllocateArray<Grain>(Grains);
            windowTable = memory.AllocateArray<float>(WindowTableSize);
            freeSlots = memory.AllocateArray<int>(Grains);
            activeSlots = memory.AllocateArray<int>(Grains);

            // Every slot starts free. The stack is filled so the first grain takes slot 0.
            var free = memory.View(freeSlots);
            for (var i = 0; i < Grains; i++) free[i] = Grains - 1 - i;
            freeCount = Grains;
        }

        // Capture the arena after all setup allocation is done (after Seal), so the
        // stored copy's buffer pointer is stable. Call before Next.
        public void Bind(AudioMemory memory)
        {
            m_Memory = memory;
            m_Grains = (Grain*)memory.View(grains).GetUnsafePtr();
            m_Window = (float*)memory.View(windowTable).GetUnsafePtr();
            m_Free = (int*)memory.View(freeSlots).GetUnsafePtr();
            m_Active = (int*)memory.View(activeSlots).GetUnsafePtr();
        }

        // SHARED SOURCE MATHS. Used by playing (where grains read) and starting (which source a grain picks).

        // The shared timeline runs for the longest source. Shorter sources repeat to fill it.
        public static int TimelineLength(int4 lengths) => math.max(1, math.cmax(lengths));

        // Where a point on the timeline (0..1) falls on one source, as 0..1 of that source's length.
        // The source repeats to fill the timeline, so the point is wrapped into the source.
        public static float SourcePosition(float position, int timelineLength, int length)
        {
            var time = position * math.max(1, timelineLength - 1);
            time -= length * math.floor(time / length);
            return time / math.max(1, length - 1);
        }

        // The chance of each source for a blend height y. The first 'count' sources sit evenly over 0..1.
        // Empty sources (length 0) and sources past 'count' get 0 and the rest sum to 1.
        // Each weight is a Gaussian around y, measured from the source's height, so a y exactly at a source's
        // height gives that source weight 1 (the neighbours, a lane pitch away, are exp(-8) ~ 0) and a y
        // halfway between two sources splits them evenly.
        public static float4 PointChances(float y, int4 lengths, int count)
        {
            count = math.clamp(count, 1, Sources);

            var nearest = float.MaxValue;
            for (var i = 0; i < count; i++)
            {
                if (lengths[i] <= 0) continue;
                nearest = math.min(nearest, math.abs(y - SourceHeight(i, count)));
            }
            if (nearest == float.MaxValue) return float4.zero;

            var sigma = math.max(0.25f / math.max(1, count - 1), 1e-4f);
            var chances = float4.zero;
            var sum = 0f;
            for (var i = 0; i < count; i++)
            {
                if (lengths[i] <= 0) continue;
                var d = y - SourceHeight(i, count);
                chances[i] = math.exp(-0.5f * (d * d - nearest * nearest) / (sigma * sigma));
                sum += chances[i];
            }
            return chances / sum;
        }

        // Where source i sits (0..1) when 'count' sources are in use.
        static float SourceHeight(int i, int count) => count > 1 ? i / (float)(count - 1) : 0f;

        // The spreads as natural-log ratios (the furthest a grain can sit from the centre), clamped to the slider limits.
        public static float LogLengthSpread(float octaves) => math.clamp(octaves, 0f, MaxLengthSpreadOctaves) * math.LN2;
        public static float LogLevelSpread(float db) => math.clamp(db, 0f, MaxLevelSpreadDb) * (math.LN10 / 20f);

        float NextRandom() => LfoMath.NextUniform(ref rng);

        // The shared xorshift uniform (LfoMath) — Granular's partials draw the one stream.
        internal static float NextRandom(ref uint rng) => LfoMath.NextUniform(ref rng);
    }
}
