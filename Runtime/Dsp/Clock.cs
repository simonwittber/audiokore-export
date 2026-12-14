using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Musical step grid, expressed as a division of the beat. Each value maps to a
    // fixed number of PPQN ticks so boundaries stay on the integer tick grid (and
    // thus drift-free) regardless of tempo.
    public enum Subdivision : byte
    {
        Whole,             // 4 beats
        Half,              // 2 beats
        Quarter,           // 1 beat
        Eighth,            // 1/2 beat
        Sixteenth,         // 1/4 beat
        ThirtySecond,      // 1/8 beat
        EighthTriplet,     // 1/3 beat
        SixteenthTriplet,  // 1/6 beat
        DottedEighth,      // 3/4 beat
        // The longer lengths come last so the values presets already hold keep their meaning.
        DoubleWhole,       // 8 beats
        TripleWhole,       // 12 beats
        QuadrupleWhole     // 16 beats
    }

    // An authoritative read-only snapshot of a Clock's musical position, published by
    // the audio thread each block for a main-thread reader (e.g. a sequencer) to
    // convert musical time <-> absolute device-clock samples. Carries everything the
    // reader needs so it never has to consult the audio-thread Clock directly.
    //
    // All sample fields are absolute device-clock samples (dspTime domain), matching
    // NoteScheduler's dueSample. Musical position 0 is at 'epoch'.
    public struct ClockSnapshot
    {
        public ulong dspTime;        // device-clock sample at the block this was published
        public ulong samplePosition; // musical position in samples since epoch (0 before epoch)
        public ulong epoch;          // dspTime mapping to musical position 0
        public double sampleRate;
        public float bpm;
        public int beatsPerBar;
        public Subdivision subdivision;
        public bool playing;

        public double SamplesPerBeat => sampleRate * 60.0 / math.max(1.0, bpm);
        public double SamplesPerStep => SamplesPerBeat * Clock.TicksFor(subdivision) / Clock.Ppqn;
        public double SamplesPerBar => SamplesPerBeat * math.max(1, beatsPerBar);

        // Continuous musical position at the snapshot instant.
        public double Beats => samplePosition / SamplesPerBeat;
        public double Bars => Beats / math.max(1, beatsPerBar);

        // The step index (subdivision count since epoch) currently playing.
        public long CurrentStep => (long)math.floor(samplePosition / SamplesPerStep);

        // Absolute device-clock sample at which the given step index begins. A
        // sequencer converts pattern positions to dueSamples with this.
        public ulong SampleForStep(long step)
        {
            var pos = (long)math.round(step * SamplesPerStep);
            if (pos < 0) pos = 0;
            return epoch + (ulong)pos;
        }

        // Absolute device-clock sample for a beat / bar index (fractional allowed).
        public ulong SampleForBeat(double beat) => epoch + (ulong)math.max(0.0, math.round(beat * SamplesPerBeat));
        public ulong SampleForBar(double bar) => epoch + (ulong)math.max(0.0, math.round(bar * SamplesPerBar));
    }

    // Sample-accurate musical clock. Advanced once per audio block from the audio
    // thread, it is the single source of truth for musical time: everything else
    // (beats, bars, step events, LFO sync) derives from a sample counter, so tempo
    // changes never accumulate drift.
    //
    // Typical use inside a Render/Process loop:
    //
    //   state.clock.p = parameters.clock;      // apply latest transport
    //   var span = state.clock.Advance(frames);// advance the counter, get a cursor
    //   for (var i = 0; i < frames; i++)
    //   {
    //       if (span.StepAt(i)) ...             // a subdivision boundary landed here
    //       if (span.BarAt(i))  ...             // a bar boundary landed here
    //       ... render one sample ...
    //   }
    //
    // For continuous sync (LFOs, visual meters) read BeatPhase01 / BarPhase01
    // instead of iterating boundaries; call Skip(frames) to advance without a span.
    [GenerateLfos]
    public partial struct Clock : IDspNode
    {
        [System.Serializable]
        public partial struct Params
        {
            // The tempo's range, as the [Modulated] declares: the card's slider and the engine's
            // clamp can never drift apart.
            public const float MinBpm = 20f;
            public const float MaxBpm = 300f;

            [Label("🥁"), LabelWidth(18)]
            [UnityEngine.Tooltip("The BPM of the instrument clock, swept by its tempo LFO — the depth is in octaves: 1 swings the tempo an octave up and down.")]
            [Modulated(ModKind.Octaves, MinBpm, MaxBpm, true, 2f)]
            [Telemetry]
            public Sweep bpm;
            [Label("♩"), LabelWidth(18)]
            [UnityEngine.Range(1, 16)] public int beatsPerBar;
            // The step grid StepAt(i) fires on, as a division of the beat.
            [Label("👣"), LabelWidth(18)]
            public Subdivision subdivision;
            [Label("▶"), LabelWidth(18)]
            [UnityEngine.Tooltip("The clock runs: the arp steps and the chord LFO changes follow it. A stopped clock freezes every clock-synced sweep by design.")]
            public bool playing;

            public static Params Default => new Params
            {
                bpm = 120f,
                beatsPerBar = 4,
                subdivision = Subdivision.Sixteenth,
                playing = true
            };

        }

        // Fixed pulses-per-quarter-note resolution. 960 is a common DAW value and
        // divides cleanly by common note subdivisions (including triplets).
        public const int Ppqn = 960;

        // PPQN ticks spanned by one step of the given subdivision.
        public static int TicksFor(Subdivision s)
        {
            switch (s)
            {
                case Subdivision.Whole: return Ppqn * 4;         // 3840
                case Subdivision.Half: return Ppqn * 2;          // 1920
                case Subdivision.Quarter: return Ppqn;           // 960
                case Subdivision.Eighth: return Ppqn / 2;        // 480
                case Subdivision.ThirtySecond: return Ppqn / 8;  // 120
                case Subdivision.EighthTriplet: return Ppqn / 3; // 320
                case Subdivision.SixteenthTriplet: return Ppqn / 6; // 160
                case Subdivision.DottedEighth: return Ppqn * 3 / 4; // 720
                case Subdivision.DoubleWhole: return Ppqn * 8;   // 7680
                case Subdivision.TripleWhole: return Ppqn * 12;  // 11520
                case Subdivision.QuadrupleWhole: return Ppqn * 16; // 15360
                default: return Ppqn / 4;                        // Sixteenth = 240
            }
        }

        // How many samples one step of a subdivision spans at a tempo, for nodes that follow the clock without owning one.
        public static double StepSamples(double sampleRate, float bpm, Subdivision s)
            => sampleRate * 60.0 / math.max(1.0, bpm) * TicksFor(s) / Ppqn;

        public Params p;

        // Published for the editor: the live (LFO-swept) tempo. The generated TryLive resolver
        // pairs it with the params' same-named swept field (the slider's live marker) — the
        // instrument fills it with the tempo it actually renders at.
        public struct Telemetry
        {
            public float bpm;
        }

        public Telemetry telemetry;

        ulong samplePosition;   // musical position in samples since the epoch
        ulong epoch;            // dspTime that maps to musical position 0 (bar 0)
        double sampleRate;

        public Clock(float sampleRate, Params p)
        {
            this = default;
            this.sampleRate = math.max(1.0, sampleRate);
            this.p = p;
            samplePosition = 0;
            epoch = 0;
        }

        public ulong SamplePosition => samplePosition;

        // The dspTime that maps to musical position 0. Set this identically on every
        // instrument's clock (e.g. the transport's start dspTime) so they all share a
        // common origin and stay phase-locked when driven by AdvanceTo(dspTime, ...).
        public ulong Epoch { get => epoch; set => epoch = value; }

        public double SamplesPerBeat => sampleRate * 60.0 / math.max(1.0, p.bpm.value);

        // How many samples one subdivision step spans at the current tempo.
        public double SamplesPerStep => SamplesPerBeat * TicksFor(p.subdivision) / Ppqn;

        public double SamplesPerBar => SamplesPerBeat * math.max(1, p.beatsPerBar);

        // Continuous musical position derived from the sample counter.
        public double Beats => samplePosition / SamplesPerBeat;
        public double Bars => Beats / math.max(1, p.beatsPerBar);

        // Normalized phase within the current beat / bar, in [0, 1). Ideal for
        // tempo-synced LFOs and visual meters.
        public float BeatPhase01 => (float)Frac(Beats);
        public float BarPhase01 => (float)Frac(Bars);

        public void Reset()
        {
            samplePosition = 0;
        }

        // Produce an authoritative snapshot of the current musical position for a
        // main-thread reader. Call once per block from Render (after AdvanceTo), so the
        // snapshot's dspTime/samplePosition reflect this block's start.
        public ClockSnapshot Snapshot(ulong dspTime) => new ClockSnapshot
        {
            dspTime = dspTime,
            samplePosition = samplePosition,
            epoch = epoch,
            sampleRate = sampleRate,
            bpm = p.bpm.value,
            beatsPerBar = p.beatsPerBar,
            subdivision = p.subdivision,
            playing = p.playing
        };

        // --- Sample-accurate boundary detection -------------------------------
        //
        // Advance(frames) moves the clock forward one block and returns a cursor
        // snapshotting the boundary layout for that block. Within the render loop,
        // StepAt(i)/BeatAt(i)/BarAt(i) report whether a subdivision / beat / bar
        // boundary lands on sample offset i. Boundaries are computed from the global
        // sample counter, so they stay drift-free across block boundaries.

        public struct BlockSpan
        {
            internal ulong blockStart;      // global sample position at block start
            internal double samplesPerStep;
            internal double samplesPerBeat;
            internal double samplesPerBar;
            internal bool playing;

            // Global sample index of the last emitted boundary per kind, so repeated
            // queries at the same offset don't double-fire and boundaries never fire
            // twice across the block.
            internal long lastStep;
            internal long lastBeat;
            internal long lastBar;

            // True exactly once for the sample offset on which a subdivision boundary
            // falls. Call once per sample in ascending offset order.
            public bool StepAt(int sampleOffset)
            {
                return BoundaryAt(sampleOffset, samplesPerStep, ref lastStep);
            }

            // True exactly once for the sample offset on which a beat boundary falls.
            public bool BeatAt(int sampleOffset)
            {
                return BoundaryAt(sampleOffset, samplesPerBeat, ref lastBeat);
            }

            // True exactly once for the sample offset on which a bar boundary falls.
            public bool BarAt(int sampleOffset)
            {
                return BoundaryAt(sampleOffset, samplesPerBar, ref lastBar);
            }

            bool BoundaryAt(int sampleOffset, double samplesPer, ref long last)
            {
                if (!playing || samplesPer <= 0.0) return false;

                var globalSample = blockStart + (ulong)sampleOffset;

                // Index of the most recent boundary at or before this sample. Since
                // boundaries rarely fall on exact integer samples, we fire on the
                // first sample that reaches a new boundary index rather than on an
                // exact hit -- otherwise non-integer tempos would skip boundaries.
                var index = (long)math.floor(globalSample / samplesPer);

                if (index <= last) return false;

                last = index;
                return true;
            }
        }

        // Advance the clock one block of 'frames' samples and return a cursor for
        // sample-accurate boundary detection over that block. The span's boundaries
        // reference the block's start position, captured before the advance.
        public BlockSpan Advance(int frames)
        {
            var samplesPerStep = SamplesPerStep;
            var samplesPerBeat = SamplesPerBeat;
            var samplesPerBar = SamplesPerBar;

            var span = new BlockSpan
            {
                blockStart = samplePosition,
                samplesPerStep = samplesPerStep,
                samplesPerBeat = samplesPerBeat,
                samplesPerBar = samplesPerBar,
                playing = p.playing,
                // Seed each 'last' index with the boundary before this block starts,
                // so the first sample fires only if it crosses into a new boundary --
                // no double-firing a boundary that already fired late last block, and
                // the boundary at sample 0 still fires (seed becomes -1 there).
                lastStep = SeedIndex(samplePosition, samplesPerStep),
                lastBeat = SeedIndex(samplePosition, samplesPerBeat),
                lastBar = SeedIndex(samplePosition, samplesPerBar)
            };

            if (p.playing) samplePosition += (ulong)math.max(0, frames);
            return span;
        }

        // Phase-locked variant: position the clock from a shared device-clock sample
        // count (RealtimeContext.dspTime) rather than self-accumulating. Every
        // instrument that calls AdvanceTo with the same dspTime, Epoch, and tempo is
        // automatically sample-accurate in lockstep -- no cross-thread state, because
        // dspTime is identical for every audio graph on the same block. Pass the
        // block's start dspTime and its frame count.
        public BlockSpan AdvanceTo(ulong dspTime, int frames)
        {
            // Musical position is elapsed device samples since the epoch. Before the
            // epoch (dspTime < epoch) the clock reads 0 and emits no boundaries.
            samplePosition = dspTime >= epoch ? dspTime - epoch : 0UL;

            var samplesPerStep = SamplesPerStep;
            var samplesPerBeat = SamplesPerBeat;
            var samplesPerBar = SamplesPerBar;

            var playing = p.playing && dspTime >= epoch;

            return new BlockSpan
            {
                blockStart = samplePosition,
                samplesPerStep = samplesPerStep,
                samplesPerBeat = samplesPerBeat,
                samplesPerBar = samplesPerBar,
                playing = playing,
                lastStep = SeedIndex(samplePosition, samplesPerStep),
                lastBeat = SeedIndex(samplePosition, samplesPerBeat),
                lastBar = SeedIndex(samplePosition, samplesPerBar)
            };
        }

        // Boundary index strictly before 'sample'. At sample 0 this returns -1 so the
        // very first boundary fires.
        static long SeedIndex(ulong sample, double samplesPer)
        {
            if (samplesPer <= 0.0 || sample == 0) return -1;
            return (long)math.floor((sample - 1) / samplesPer);
        }

        // Advance without producing a boundary cursor, for consumers that only read
        // continuous phase (BeatPhase01 / Beats / Bars).
        public void Skip(int frames)
        {
            if (!p.playing) return;
            samplePosition += (ulong)math.max(0, frames);
        }

        static double Frac(double x)
        {
            var f = x - math.floor(x);
            return f < 0.0 ? f + 1.0 : f;
        }
    }
}
