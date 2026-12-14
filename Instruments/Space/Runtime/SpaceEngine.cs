using System;
using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Notes;
using Dffrnt.AudioKore.Sources;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Space
{
    // One Space source-and-grain engine: a pool of up to 16384 grains, each reading a fixed window
    // of a single mono source. Grains start at one of four spawn points; a disabled point
    // produces no grains. Every grain takes the level of the engine times its point's amplitude
    // times the vector mixer's weight for its corner, and the pan / cutoff / resonance / position
    // LFO of the point it started from.
    //
    // Density is 'overlap': how many grains sound from each point at once. The spawn rate is
    // derived from it — one grain per point per grain length (lengthMs / speed ms) — so
    // pitch (speed) and tempo change the grains' pitch and length, never the cloud's size.
    // A closed gate starts no new grains; sounding grains play out to the end of their window.
    [GenerateLfos]
    public unsafe partial struct SpaceEngine : IDspNode, IStatefulNode, System.IDisposable
    {
        // The pool holds the cloud's ceiling: MaxOverlap x points (plus sub / thicken tails), so
        // a full cloud never drops a spawn. The render loop walks every sounding grain each
        // sample, so the overlap ceiling (not this pool) is what keeps blocks inside the
        // buffer's budget.
        public const int Grains = 16384;
        public const int PointCount = 4;

        public const float MinOverlap = 1f;  // one grain per point at a time
        public const float MaxOverlap = 2048f; // 2048 x 4 points = 8192 sounding grains
        public const float MaxGrainsPerSecond = 16384f;
        public const float MinSpeed = 0.125f;
        public const float MaxSpeed = 2f;
        public const float MinLengthMs = 5f;
        public const float MaxLengthMs = 1000f;
        public const float MaxJitterMs = 500f;
        public const float MaxLengthSpreadOctaves = 2f;
        public const float MaxLevelSpreadDb = 12f;
        // The rate sliders' span in cycles per clock step: from one cycle per 10,000 steps
        // (imperceptibly slow, but not dead) to four cycles per step.
        public const float MinLfoRate = 0.0001f;
        public const float MaxLfoRate = 4f;
        public const float MaxCutoffLfoOctaves = 2f;

        const int WindowTableSize = 256;
        const uint k_ChordLfoSeed = 0x3C6EF372u;

        // The shared noise source: two seconds of white noise the points' continuous noise
        // layers read from (each from its own region of the table, wrap-around, advancing every
        // sample). One pre-baked table instead of per-sample random draws keeps the layers
        // identical across runs — and a level change only scales the read, never restarts it.
        const int NoiseSeconds = 2;

        public Params p;
        public Telemetry telemetry;

        float sampleRate;
        AudioMemory m_Memory;
        AudioMemoryPointer<Grain> grains;
        AudioMemoryPointer<float> windowTable;
        AudioMemoryPointer<float> noiseTable;
        AudioMemoryPointer<int> freeSlots;
        AudioMemoryPointer<int> activeSlots;
        AudioMemoryPointer<float> blockScratchL; // the block renderer's per-channel output (Allocate sizes it)
        AudioMemoryPointer<float> blockScratchR;
        Grain* m_Grains;
        float* m_Window;
        float* m_Noise;
        float* m_BlockL;
        float* m_BlockR;
        int m_BlockFrames;
        int m_NoiseLength;
        int* m_Free;
        int* m_Active;
        int freeCount;
        int activeCount;
        uint rng;

        int currentNoteIndex;

        // Spawn clocks, one per point: each rises by its point's rate / sampleRate per sample; a
        // grain starts from that point each pass of 1. The rate is the overlap divided by one
        // grain's real length, so the point's cloud stays at 'overlap' sounding grains whatever
        // the speed does.
        float4 m_PointSpawnClocks;
        // The sounding-grain count per point, maintained exactly by the spawns and the frees
        // (the normalization's input; the old per-sample path recounted it every sample).
        float4 m_PointSounding;
        // The grain count the output gain is normalized from, slewed so a grain starting/ending does not
        // step the whole cloud's gain in one sample (a click, and a flutter at the spawn rate when sparse).
        float m_NormCount;
        float m_NormSlew;
        // Shared LFO phases, one per point per LFO family (radians). They keep running each sample so the
        // cloud oscillates rather than drifts. Doubles: a float phase grows past the point where the
        // per-sample increment (tiny at slow rates) rounds to zero and the LFO silently freezes after
        // a few minutes.
        // The live values of every Sweep route (the points' pan / position / cutoff and the
        // vector axes), stepped once per sample by the generated StepLfos. The spawn reads the
        // previous sample's raw position LFO, exactly as the old per-class value banks did.
        LfoLive m_Live;

        // Each point's read position in the shared noise table (its continuous noise layer).
        float4 m_NoisePos;

        int sourceLength;
        float m_TableShape;
        float m_TableMean;
        bool m_TableValid;

        // Caches so a grain's gain is only rebuilt when the level settings actually change.
        float m_CachedSpreadDb;
        float4 m_CachedPointAmps;
        float m_GainAmplitude;
        float m_GainInvMean;

        // One low-pass per point per channel (the source is mono; the pan splits the summed point signal).
        StateVariableFilter m_Filter0L, m_Filter0R, m_Filter1L, m_Filter1R, m_Filter2L, m_Filter2R, m_Filter3L, m_Filter3R;
        ChordLfo m_ChordLfo;      // picks the chord new grains play
        Clock m_ChordClock;       // runs the chord LFO on its own subdivision, at the instrument's tempo
        Chord m_Chord;            // the chord new grains pick up (the LFO's pick, or p.chord)
        float m_GlideMs;          // the glideMs the glide coefficient was built for
        float m_GlideK;           // the pitch glide's one-pole coefficient per sample

        BypassFade m_Fade;

        // IStatefulNode: the engine's slices come from the root's shared arena. The constructor is
        // kept for standalone use (the tests build an engine over their own arena).
        public void Allocate(int sampleRate, int blockFrames, ref AudioMemory memory)
        {
            this = new SpaceEngine(sampleRate, ref memory, p);

            // The block renderer's per-channel output, one sample per frame: the instrument's
            // per-sample mix reads it after the block pass (see NextBlock).
            blockScratchL = memory.AllocateArray<float>(blockFrames);
            blockScratchR = memory.AllocateArray<float>(blockFrames);
            m_BlockFrames = blockFrames;
        }

        // The block pass's output, valid after Bind (the instrument's per-sample mix reads it).
        public float* BlockL => m_BlockL;
        public float* BlockR => m_BlockR;

        // The arena is owned by the root and freed there; the engine's slices die with it.
        // (Standalone use disposes its own arena through Dispose.)
        public void Release() { }

        public SpaceEngine(float sampleRate, ref AudioMemory memory, Params p)
        {
            this = default;

            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            rng = 0x9E3779B9u;
            m_PointSpawnClocks = new float4(1f); // each starts at 1, so the first grain starts on the first sample
            m_Fade.Configure(this.sampleRate);
            // One-pole time constant for the normalized gain: fast enough to follow the cloud building
            // and emptying, slow enough to swallow the per-grain count step.
            m_NormSlew = 1f - math.exp(-1f / (0.025f * this.sampleRate));

            grains = memory.AllocateArray<Grain>(Grains);
            windowTable = memory.AllocateArray<float>(WindowTableSize);
            noiseTable = memory.AllocateArray<float>(NoiseSeconds * (int)this.sampleRate);
            freeSlots = memory.AllocateArray<int>(Grains);
            activeSlots = memory.AllocateArray<int>(Grains);

            // Every slot starts free; the stack is filled so the first grain takes slot 0.
            var free = memory.View(freeSlots);
            for (var i = 0; i < Grains; i++) free[i] = Grains - 1 - i;
            freeCount = Grains;

            // The shared noise table, filled from the same (deterministic) stream the grains use.
            var noise = memory.View(noiseTable);
            for (var i = 0; i < noise.Length; i++) noise[i] = NextRandom() * 2f - 1f;

            // Each point's noise layer reads its own region of the table, so the four layers
            // don't correlate.
            m_NoisePos = new float4(0f, noise.Length / 4f, 2f * noise.Length / 4f, 3f * noise.Length / 4f);

            // The per-point filters, one pair per point (the mode, cutoff and resonance are set live in AccumulatePoint).
            var lp = new StateVariableFilter.Params { mode = p.points[0].mode, cutoffHz = p.points[0].cutoff.value, resonanceQ = p.points[0].resonanceQ };
            m_Filter0L = new StateVariableFilter(this.sampleRate, lp);
            m_Filter0R = new StateVariableFilter(this.sampleRate, lp);
            m_Filter1L = new StateVariableFilter(this.sampleRate, lp);
            m_Filter1R = new StateVariableFilter(this.sampleRate, lp);
            m_Filter2L = new StateVariableFilter(this.sampleRate, lp);
            m_Filter2R = new StateVariableFilter(this.sampleRate, lp);
            m_Filter3L = new StateVariableFilter(this.sampleRate, lp);
            m_Filter3R = new StateVariableFilter(this.sampleRate, lp);

            m_ChordLfo = new ChordLfo(p.chordLfo, k_ChordLfoSeed);
            m_ChordClock = new Clock(this.sampleRate, GridClock(120f, p.chordLfo.subdivision));
            m_Chord = p.chord;
            m_GlideMs = -1f; // forces the glide coefficient to build on the first sample
        }

        // A clock on the instrument's tempo, on the chord LFO's own subdivision (see GranularTexture).
        static Clock.Params GridClock(float bpm, Subdivision subdivision) => new Clock.Params
        {
            bpm = bpm,
            beatsPerBar = 4,
            subdivision = subdivision,
            playing = true,
        };

        // Capture the arena after all setup allocation is done (after Seal), so the stored pointer is stable. Call before Next.
        public void Bind(AudioMemory memory)
        {
            m_Memory = memory;
            m_Grains = (Grain*)memory.View(grains).GetUnsafePtr();
            m_Window = (float*)memory.View(windowTable).GetUnsafePtr();
            var noiseView = memory.View(noiseTable);
            m_Noise = (float*)noiseView.GetUnsafePtr();
            m_NoiseLength = noiseView.Length;
            m_Free = (int*)memory.View(freeSlots).GetUnsafePtr();
            m_Active = (int*)memory.View(activeSlots).GetUnsafePtr();
            if (m_BlockFrames > 0)
            {
                m_BlockL = (float*)memory.View(blockScratchL).GetUnsafePtr();
                m_BlockR = (float*)memory.View(blockScratchR).GetUnsafePtr();
            }
        }

        // Frees the engine's arena. Idempotent, so it is safe to call alongside the owner's own release
        // (the two copies share the same underlying buffer, which disposes only once).
        public void Dispose()
        {
            if (m_Memory.IsCreated) m_Memory.Dispose();
        }

        // The chord the engine is currently playing (its chord LFO's pick, or p.chord): read by the
        // arpeggiator, which feeds the note voice from the dominant engine's live chord (A or B).
        public Chord CurrentChord => m_Chord;

        // One stereo sample — a one-sample block. 'source' is the engine's mono source;
        // 'stepsPerSecond' is the clock's step rate; 'bpm' is the instrument clock's tempo (the
        // chord LFO runs on its own subdivision at this tempo).
        public unsafe void Next(in SampleSource source, float stepsPerSecond, float bpm, out float left, out float right)
        {
            float l = 0f, r = 0f;
            NextBlock(source, 1, stepsPerSecond, bpm, &l, &r);
            left = l;
            right = r;
        }

        // One block, rendered into the engine's own scratch (Allocate sized it): the instrument's
        // per-sample mix reads BlockL / BlockR afterwards.
        public unsafe void NextBlock(in SampleSource source, int frames, float stepsPerSecond, float bpm)
        {
            NextBlock(source, frames, stepsPerSecond, bpm, m_BlockL, m_BlockR);
        }

        // One block. The grain work runs once per grain over the block — its state lives in
        // registers and its source reads run sequentially through the buffer — instead of once
        // per sample over every sounding grain through the scattered pool. At a few thousand
        // grains the old per-sample walk cost several times the block's budget; this form fits
        // easily. The per-sample pipeline (spawns, LFOs, noise, pan/filter, normalization) is
        // unchanged, so the output is identical to the old per-sample path.
        //
        // A block runs in chunks so the per-sample stores (each point's pan and cutoff) and the
        // per-point sums stay in a bounded stack scratch.
        const int ChunkFrames = 512;

        public unsafe void NextBlock(in SampleSource source, int frames, float stepsPerSecond, float bpm, float* outL, float* outR)
        {
            // The bypass fade settled: nothing sounds and nothing advances (the per-sample
            // path's early return, per block).
            var bypassTarget = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(bypassTarget))
            {
                for (var i = 0; i < frames; i++) { outL[i] = 0f; outR[i] = 0f; }
                return;
            }

            var length = source.Length;
            var buffer = source.ActiveBuffer;
            var src = (buffer.IsCreated && length > 0) ? (float*)buffer.GetUnsafeReadOnlyPtr() : null;
            sourceLength = (src != null) ? length : 0;
            if (sourceLength <= 0)
            {
                for (var i = 0; i < frames; i++) { outL[i] = 0f; outR[i] = 0f; }
                return;
            }

            var amplitude = math.saturate(p.amplitude);
            EnsureWindowTable(p.windowShape, m_Window);
            var invMean = 0.5f / m_TableMean; // calibrate a grain to the source's peak level (see Granular)

            // The level centre and spread — and each point's amplitude — are read live; any change
            // rebuilds every sounding grain's gain so the sliders take effect at once instead of on
            // the next grain.
            var pointAmps = new float4(p.points[0].amplitude, p.points[1].amplitude, p.points[2].amplitude, p.points[3].amplitude);
            var pointAmpsChanged = math.any(pointAmps != m_CachedPointAmps);
            var spreadChanged = p.amplitudeSpreadDb != m_CachedSpreadDb;
            if (spreadChanged || pointAmpsChanged || amplitude != m_GainAmplitude || invMean != m_GainInvMean)
            {
                var logSpread = LogLevelSpread(p.amplitudeSpreadDb);
                for (var j = 0; j < activeCount; j++)
                {
                    ref var grain = ref m_Grains[m_Active[j]];
                    if (spreadChanged) grain.ampGain = math.exp(logSpread * grain.ampU);
                    grain.gain = math.min(1f, amplitude * grain.ampGain) * invMean * pointAmps[grain.point];
                }
                m_CachedSpreadDb = p.amplitudeSpreadDb;
                m_CachedPointAmps = pointAmps;
                m_GainAmplitude = amplitude;
                m_GainInvMean = invMean;
            }

            // The chord LFO and the chord-change retarget run per sample inside the block pass
            // (pass A) — see below.

            // The glide's one-pole coefficient, rebuilt when the setting changes (0 ms = 1: snap).
            if (p.glideMs != m_GlideMs)
            {
                m_GlideMs = p.glideMs;
                m_GlideK = 1f - math.exp(-1f / math.max(1e-3f, p.glideMs * 0.001f * sampleRate));
            }

            var lengthSec = math.max(MinLengthMs, p.lengthMs) * 0.001f;
            // A disabled point drops out of the vector split: its weight returns to the enabled
            // ones (renormalized to unit power), so a single enabled point sounds at the legacy
            // level whatever the pad's position, and two split it constant-power between them.
            // The mask is constant per block; the weights themselves are swept per sample (pass A).
            var pointEnabled = new float4(
                p.points[0].enabled ? 1f : 0f,
                p.points[1].enabled ? 1f : 0f,
                p.points[2].enabled ? 1f : 0f,
                p.points[3].enabled ? 1f : 0f);

            // Per-chunk stack scratch: each point's pan and cutoff per sample (computed in pass A,
            // consumed in pass C — the LFOs' Random types mutate their state per evaluation, so
            // they must be evaluated exactly once per sample), the vector mixer's per-sample
            // weights, and the per-point sample sums the grain pass fills.
            var panStore = stackalloc float[PointCount * ChunkFrames];
            var cutoffStore = stackalloc float[PointCount * ChunkFrames];
            var pointBuf = stackalloc float[PointCount * ChunkFrames];
            var vectorStore = stackalloc float4[ChunkFrames];

            var minPos = float.MaxValue;
            var maxPos = float.MinValue;
            var chordChanged = false;
            var pan0 = 0f; var pan1 = 0f; var pan2 = 0f; var pan3 = 0f;
            var cutoff0 = 0f; var cutoff1 = 0f; var cutoff2 = 0f; var cutoff3 = 0f;

            for (var chunkStart = 0; chunkStart < frames; chunkStart += ChunkFrames)
            {
                var chunk = math.min(ChunkFrames, frames - chunkStart);

                // The per-point sums start at zero each chunk (the stack scratch carries the
                // previous chunk's values).
                for (var pi = 0; pi < PointCount; pi++)
                    for (var i = 0; i < chunk; i++)
                        pointBuf[pi * ChunkFrames + i] = 0f;

                // Pass A, per sample: the spawn clocks, the point LFOs (advanced exactly once per
                // sample, as in the old per-sample path), and this sample's pan / cutoff per point.
                for (var i = 0; i < chunk; i++)
                {
                    // The spawn clocks run only while the gate is open and the clock is running:
                    // one per enabled point, each at the rate that keeps the point's overlap
                    // sounding — the point's grains live lengthMs / (speed x point speed) ms,
                    // so spawning one per point per that long holds exactly 'overlap' of them.
                    if (!p.gateClosed && stepsPerSecond > 0f)
                    {
                        for (var pi = 0; pi < PointCount; pi++)
                        {
                            if (!p.points[pi].enabled) continue;
                            var rate = p.overlap * p.speed * p.points[pi].speed / lengthSec;
                            m_PointSpawnClocks[pi] += math.clamp(rate, 0f, MaxGrainsPerSecond) / sampleRate;
                            while (m_PointSpawnClocks[pi] >= 1f)
                            {
                                m_PointSpawnClocks[pi] -= 1f;
                                TrySpawn(pi, chunkStart + i);
                            }
                        }
                    }

                    // The auto pan, the position sweep and the cutoff LFO belong to the points, not
                    // the grains: each point's LFOs run on their own shared phase, so the grains of
                    // a point move together and the motion never restarts. One generated step
                    // advances every route's phase (the points' and the vector axes'), evaluates
                    // its waveform and writes the telemetry. The point LFOs' rates are relative to
                    // the clock — they sweep with the tempo grid — so the step advances by the
                    // clock's seconds this sample (stepsPerSecond / sampleRate; zero when the
                    // clock is stopped, freezing every phase exactly as before).
                    m_Live = StepLfos(p, ref telemetry, ref rng, LfoTime.Span(sampleRate, stepsPerSecond / sampleRate, stepsPerSecond));

                    // The vector mixer's position this sample: the pad sets the centre, the two
                    // axis LFOs sweep around it (the depth is the total span, half reaches each
                    // side, as the fields' [Modulated] declares). The weights are masked by the
                    // enabled points and renormalized — exactly the old block-level split, now
                    // swept per sample, evaluated once per sample like every LFO here.
                    var vecW = VectorWeights(m_Live.vectorX, m_Live.vectorY);
                    vecW *= pointEnabled;
                    vecW /= math.max(1e-4f, math.sqrt(math.dot(vecW, vecW)));
                    vectorStore[i] = vecW;

                    // Each point's pan (-1..1) and cutoff (Hz) this sample, stored for pass C.
                    // The pan is the declared-value apply directly; the cutoff sweeps around the
                    // point's derived base (its chord-tracked base), so it applies the raw LFO.
                    panStore[0 * ChunkFrames + i] = pan0 = m_Live.points_p0_pan;
                    panStore[1 * ChunkFrames + i] = pan1 = m_Live.points_p1_pan;
                    panStore[2 * ChunkFrames + i] = pan2 = m_Live.points_p2_pan;
                    panStore[3 * ChunkFrames + i] = pan3 = m_Live.points_p3_pan;
                    cutoffStore[0 * ChunkFrames + i] = cutoff0 = ApplyPoints_p0_cutoff(CutoffBase(p.points[0]), p, m_Live.points_p0_cutoffLfo);
                    cutoffStore[1 * ChunkFrames + i] = cutoff1 = ApplyPoints_p1_cutoff(CutoffBase(p.points[1]), p, m_Live.points_p1_cutoffLfo);
                    cutoffStore[2 * ChunkFrames + i] = cutoff2 = ApplyPoints_p2_cutoff(CutoffBase(p.points[2]), p, m_Live.points_p2_cutoffLfo);
                    cutoffStore[3 * ChunkFrames + i] = cutoff3 = ApplyPoints_p3_cutoff(CutoffBase(p.points[3]), p, m_Live.points_p3_cutoffLfo);

                    // The chord LFO runs on its own clock at the instrument's tempo: it hands over
                    // the chord new grains play, falling back to p.chord when bypassed, resting,
                    // or all empty. A change is retargeted after the pass (the whole cloud glides
                    // as one; at most a chunk later than the per-sample path — inaudible).
                    m_ChordClock.p = GridClock(bpm, p.chordLfo.subdivision);
                    var previous = m_Chord;
                    m_Chord = m_ChordLfo.Next(p.chord, m_ChordClock.Advance(1).StepAt(0));
                    if (m_Chord.active != previous.active || m_Chord.notes != previous.notes) chordChanged = true;
                }

                // A chord change retargets the sounding grains instead of waiting for them to die
                // out (waiting ripples: each grain would pick up the new chord at its own random
                // death + respawn time). Every active grain glides to a note of the new chord —
                // round-robin over the active list for Whole, the fixed note for Bottom/Top — so
                // the whole cloud moves as one. The glide rate is 'glideMs' (0 snaps). An emptied
                // chord leaves the Whole grains on their note (Bottom/Top fall back to unison).
                if (chordChanged)
                {
                    chordChanged = false;
                    var noteIndex = 0;
                    for (var j = 0; j < activeCount; j++)
                    {
                        ref var grain = ref m_Grains[m_Active[j]];
                        var mode = p.points[grain.point].noteMode;
                        if (mode == SpaceNoteMode.Whole)
                            grain.pitchTarget = m_Chord.IsEmpty ? grain.pitch : m_Chord.GetPitchMultiplier(noteIndex++);
                        else if (mode != SpaceNoteMode.None)
                            grain.pitchTarget = ChordLfo.PitchOf(mode == SpaceNoteMode.Bottom
                                ? ChordLfo.BottomNote(m_Chord)
                                : ChordLfo.TopNote(m_Chord));
                    }
                }

                // Pass B, per grain: the whole chunk in one sequential pass. The grain's state
                // lives in registers (it was per-sample memory traffic before), and its read
                // position walks the source continuously.
                var k = 0;
                while (k < activeCount)
                {
                    ref var grain = ref m_Grains[m_Active[k]];

                    // A grain born later in this block waits for its chunk.
                    if (grain.blockStart >= chunkStart + chunk) { k++; continue; }

                    var phase = grain.phase;
                    var pitch = grain.pitch;
                    var pitchTarget = grain.pitchTarget;
                    var gain = grain.gain;
                    var start = grain.start;
                    var dir = grain.dir;
                    var grainSamples = grain.samples;
                    var baseInc = grain.baseInc;
                    var buf = pointBuf + grain.point * ChunkFrames;

                    for (var i = math.max(grain.blockStart - chunkStart, 0); i < chunk; i++)
                    {
                        // The window is spent the moment phase reaches 1: stop rendering (the
                        // remaining samples of the chunk stay silent). Rendering on would walk
                        // the window index past the table and read arena garbage as envelope —
                        // an audible burst at every grain end that lands mid-chunk.
                        if (phase >= 1f) break;

                        var w = m_Window[math.clamp((int)(phase * (WindowTableSize - 1)), 0, WindowTableSize - 1)];
                        var readPos = start + dir * phase * grainSamples;
                        buf[i] += ReadLinear(src, sourceLength, readPos) * w * gain;

                        // The span the sounding grains read from, in 0..1 of the source, for the
                        // waveform's scrub band.
                        var nPos = math.clamp(readPos / sourceLength, 0f, 1f);
                        if (nPos < minPos) minPos = nPos;
                        if (nPos > maxPos) maxPos = nPos;

                        // The pitch glides toward its target (a chord change retargeted it): the
                        // read position stays continuous, only its crossing speed changes, so
                        // there is no click and no restart — the note moves.
                        pitch += (pitchTarget - pitch) * m_GlideK;
                        phase += baseInc * pitch;
                    }

                    grain.phase = phase;
                    grain.pitch = pitch;
                    grain.blockStart = 0; // from the next chunk on, the grain renders from the top

                    // The window envelope is zero at the end, so freeing the slot now is click-free.
                    if (phase >= 1f) Free(k);
                    else k++;
                }

                // Pass C, per sample: the noise layers, then each point's vector weight, pan and
                // filter, and the normalization — exactly the old per-sample pipeline, reading the
                // grain sums the block pass left in the buffers.
                for (var i = 0; i < chunk; i++)
                {
                    // Each point's noise layer: a level of the shared noise stream, read
                    // wrap-around from its own region and added straight into the point's signal —
                    // no grain envelopes, so a small level is one smooth hiss bed, and the point's
                    // pan and filter shape it like everything else in its signal (the cutoff sets
                    // the brightness). The engine's and the point's amplitudes scale it with the
                    // grains.
                    for (var pi = 0; pi < PointCount; pi++)
                    {
                        // A disabled point plays nothing: its noise layer is muted along with its grains.
                        var level = p.points[pi].enabled ? p.points[pi].noise : 0f;
                        if (level <= 0f) continue;
                        pointBuf[pi * ChunkFrames + i] += ReadLinear(m_Noise, m_NoiseLength, m_NoisePos[pi])
                            * level * p.points[pi].amplitude * m_GainAmplitude;
                    }
                    // The streams advance every sample whether they are heard or not, so changing
                    // a level only scales the layer, never restarts it (and the positions stay bounded).
                    m_NoisePos += 1f;
                    m_NoisePos = math.select(m_NoisePos, m_NoisePos - m_NoiseLength, m_NoisePos >= m_NoiseLength);

                    var sumL = 0f;
                    var sumR = 0f;
                    AccumulatePoint(ref sumL, ref sumR, pointBuf[0 * ChunkFrames + i] * vectorStore[i].x, panStore[0 * ChunkFrames + i], ref m_Filter0L, ref m_Filter0R, p.points[0].mode, cutoffStore[0 * ChunkFrames + i], p.points[0].resonanceQ);
                    AccumulatePoint(ref sumL, ref sumR, pointBuf[1 * ChunkFrames + i] * vectorStore[i].y, panStore[1 * ChunkFrames + i], ref m_Filter1L, ref m_Filter1R, p.points[1].mode, cutoffStore[1 * ChunkFrames + i], p.points[1].resonanceQ);
                    AccumulatePoint(ref sumL, ref sumR, pointBuf[2 * ChunkFrames + i] * vectorStore[i].z, panStore[2 * ChunkFrames + i], ref m_Filter2L, ref m_Filter2R, p.points[2].mode, cutoffStore[2 * ChunkFrames + i], p.points[2].resonanceQ);
                    AccumulatePoint(ref sumL, ref sumR, pointBuf[3 * ChunkFrames + i] * vectorStore[i].w, panStore[3 * ChunkFrames + i], ref m_Filter3L, ref m_Filter3R, p.points[3].mode, cutoffStore[3 * ChunkFrames + i], p.points[3].resonanceQ);

                    // Only the grains that sound count, so a burst is as loud as a full cloud —
                    // each counted by its point's power share (weight², the vector mixer's split),
                    // so the gain tracks what the mix hears as the pad moves too. The count
                    // changes in steps as grains start and end; normalizing from it directly would
                    // step the whole cloud's gain in a single sample (a click, and a flutter at
                    // the spawn rate while sparse), so the count is slewed and the gain follows
                    // smoothly. (m_PointSounding is maintained exactly, by the spawns and the frees.)
                    var effective = m_PointSounding.x * (vectorStore[i].x * vectorStore[i].x)
                        + m_PointSounding.y * (vectorStore[i].y * vectorStore[i].y)
                        + m_PointSounding.z * (vectorStore[i].z * vectorStore[i].z)
                        + m_PointSounding.w * (vectorStore[i].w * vectorStore[i].w);
                    m_NormCount += (effective - m_NormCount) * m_NormSlew;
                    var norm = math.rsqrt(math.max(1f, m_NormCount));
                    var mix = m_Fade.Next(bypassTarget);

                    var o = chunkStart + i;
                    outL[o] = sumL * norm * mix;
                    outR[o] = sumR * norm * mix;
                }
            }

            var sounding = (int)(m_PointSounding.x + m_PointSounding.y + m_PointSounding.z + m_PointSounding.w);
            telemetry.grainCount = sounding;
            telemetry.grainUpdates += sounding * frames;
            if (sounding > telemetry.peakGrains) telemetry.peakGrains = sounding;
            // The points' pan / position and the pad's axes are written by the generated
            // StepLfos each sample; the cutoffs are overwritten here with the chord-tracked
            // values (the generated write sweeps the declared value alone).
            telemetry.points.p0.cutoff = cutoff0;
            telemetry.points.p1.cutoff = cutoff1;
            telemetry.points.p2.cutoff = cutoff2;
            telemetry.points.p3.cutoff = cutoff3;
            telemetry.grainSpan = new float3(sounding > 0 ? minPos : 0f, sounding > 0 ? maxPos : 0f, 0f);
            // The chord LFO's playing slot (its Next above keeps the state; this reads it back
            // for the card's chord grid highlight).
            telemetry.chordSlot = m_ChordLfo.Slot;
        }

        // The vector mixer's per-point weights: bilinear over the four points (p0 bottom-left,
        // p1 bottom-right, p2 top-left, p3 top-right of the pad), normalized so the weight
        // vector's power is always 1 — a constant-power crossfade. Moving the position fades
        // the points into each other without changing the mix's loudness, and the corners stay
        // exact (one point at full weight). The normalization count below weights its grains
        // the same way, so the output gain follows the mix.
        public static float4 VectorWeights(float x, float y)
        {
            x = math.saturate(x);
            y = math.saturate(y);
            var left = 1f - x;
            var bottom = 1f - y;
            var b = new float4(left * bottom, x * bottom, left * y, x * y);
            return b / math.max(1e-4f, math.sqrt(math.dot(b, b)));
        }

        // The point's cutoff base (Hz): its own cutoff, plus the chord's highest or lowest note
        // frequency when it auto-tracks the chord (per its auto cutoff mode, independent of what
        // its grains play) — the note is *added* to the set value, scaled by the base speed and
        // the point's grain speed, not replacing it. An empty chord contributes nothing. The
        // cutoff LFO sweeps around this.
        float CutoffBase(in Point point)
        {
            var cutoff = point.cutoff.value;
            if (point.autoCutoffMode == SpaceAutoCutoffMode.None) return cutoff;
            var note = point.autoCutoffMode == SpaceAutoCutoffMode.Lowest ? ChordLfo.BottomNote(m_Chord) : ChordLfo.TopNote(m_Chord);
            var noteHz = ChordLfo.NoteHz(note);
            return noteHz <= 0f ? cutoff : math.clamp(cutoff + noteHz * p.speed * point.speed, Point.MinCutoff, Point.MaxCutoff);
        }

        // The point's raw position-LFO value this sample (the spawn sweeps the start around the
        // point's own centre, before the start clamps, so it applies the raw signal itself; the
        // applied 0..1 value is the generated live one).
        float PositionLfo(int point) => point switch
        {
            0 => m_Live.points_p0_positionLfo,
            1 => m_Live.points_p1_positionLfo,
            2 => m_Live.points_p2_positionLfo,
            _ => m_Live.points_p3_positionLfo
        };

        // Pans 'sum' (a mono point total) into L/R and filters it through the point's two filters.
        void AccumulatePoint(ref float sumL, ref float sumR, float sum, float pan,
            ref StateVariableFilter filterL, ref StateVariableFilter filterR, FilterMode mode, float cutoffHz, float resonanceQ)
        {
            var theta = (pan * 0.5f + 0.5f) * (0.5f * math.PI);
            var gl = math.cos(theta);
            var gr = math.sin(theta);

            filterL.p.mode = mode;
            filterL.p.cutoffHz = cutoffHz;
            filterL.p.resonanceQ = resonanceQ;
            filterR.p.mode = mode;
            filterR.p.cutoffHz = cutoffHz;
            filterR.p.resonanceQ = resonanceQ;

            sumL += filterL.Process(sum * gl);
            sumR += filterR.Process(sum * gr);
        }

        // Starts a new grain at the given point, joining its birth block at 'blockStart' (the
        // sample within the block it spawns on; 0 from the next block on). When every slot is
        // busy, the spawn is dropped.
        void TrySpawn(int point, int blockStart)
        {
            if (!p.points.PointEnabled(point)) return; // the point may have been disabled mid-block
            if (freeCount == 0)
            {
                telemetry.droppedSpawns++;
                return;
            }

            var slot = m_Free[--freeCount];
            m_Active[activeCount++] = slot;
            ref var grain = ref m_Grains[slot];
            grain.active = true;
            grain.phase = 0f;
            grain.point = point;
            grain.blockStart = blockStart;

            var last = math.max(0f, sourceLength - 1f);

            // The grain's length, within +/- the spread (octaves) of the centre.
            var lengthMs = math.clamp(
                p.lengthMs * math.exp(LogLengthSpread(p.lengthSpreadOctaves) * (NextRandom() * 2f - 1f)),
                MinLengthMs, MaxLengthMs);

            // The speed: the base speed times the point's speed modifier, then the stochastic
            // sub / thicken shifts. The grain's pitch is the chord's note, kept separate from
            // the speed so a chord change can glide it without touching the read position's
            // base rate (per the point's note mode: Whole round-robins the notes, Bottom/Top
            // play a single note, None plays no chord — the auto cutoff may still track it).
            var speed = p.speed * p.points[point].speed;

            var pitch = 1f;
            var mode = p.points[point].noteMode;
            if (mode == SpaceNoteMode.Whole)
            {
                if (!m_Chord.IsEmpty)
                {
                    pitch = m_Chord.GetPitchMultiplier(currentNoteIndex);
                    currentNoteIndex = (currentNoteIndex + 1) % m_Chord.Count;
                }
            }
            else if (mode != SpaceNoteMode.None)
            {
                var note = mode == SpaceNoteMode.Bottom ? ChordLfo.BottomNote(m_Chord) : ChordLfo.TopNote(m_Chord);
                pitch = ChordLfo.PitchOf(note);
            }


            var isSub = NextRandom() < p.sub;
            if (isSub) speed *= 0.25f; // sub grains drop to a quarter of the current speed
            else if (p.thicken > 0f && NextRandom() < p.thicken)
                speed *= NextRandom() < 0.5f ? 0.5f : 2f; // thicken grains shift a whole octave (0.5x / 2x)
            grain.speed = speed;

            // The window is 'lengthMs' of source wide; pitch is the speed the read head crosses it, so a
            // higher speed crosses faster (higher pitch) and the grain lasts lengthMs / speed ms.
            var samples = math.max(1f, lengthMs * 0.001f * sampleRate);
            grain.samples = samples;
            grain.baseInc = speed / samples;
            grain.pitch = grain.pitchTarget = pitch; // a new grain starts settled on its note — only chord changes glide

            grain.dir = NextRandom() < p.reverseProbability ? -1f : 1f;

            var span = math.min(samples, last);
            var center = p.points.PointX(point) * last;
            // The point's position LFO sweeps the start position by its depth (the total span, a
            // fraction of the source length), at the previous sample's shared LFO value — the raw
            // signal, since the sweep runs on the geometric centre before the start clamps.
            var lfoOffset = p.points.PointLfoDepth(point) * 0.5f * last * PositionLfo(point);
            var jitter = (NextRandom() * 2f - 1f) * p.jitterMs * 0.001f * sampleRate;
            var start = center + jitter + lfoOffset;

            grain.start = grain.dir > 0f
                ? math.clamp(start, 0f, last - span)
                : math.clamp(start + span, span, last);

            grain.ampU = NextRandom() * 2f - 1f;
            grain.ampGain = math.exp(LogLevelSpread(p.amplitudeSpreadDb) * grain.ampU);
            grain.gain = math.min(1f, m_GainAmplitude * grain.ampGain) * m_GainInvMean * p.points[point].amplitude;
            m_PointSounding[point] += 1f;
        }

        // Frees the grain at position k of the active list and returns its slot to the free stack.
        void Free(int k)
        {
            var slot = m_Active[k];
            m_Grains[slot].active = false;
            m_PointSounding[m_Grains[slot].point] -= 1f;
            m_Free[freeCount++] = slot;
            m_Active[k] = m_Active[--activeCount];
        }

        static float ReadLinear(float* buffer, int length, float position)
        {
            if (position >= length || position < 0f)
            {
                position -= math.floor(position / length) * length;
                if (position >= length || position < 0f) position = 0f;
            }

            var floored = (int)position;
            var fraction = position - floored;
            var next = floored + 1 < length ? floored + 1 : 0;

            return math.lerp(buffer[floored], buffer[next], fraction);
        }

        static float Hann(float phase01) => 0.5f * (1f - math.cos(2f * math.PI * phase01));

        static float Window(float phase01, float shape)
        {
            var hann = Hann(phase01);

            if (shape < 0f)
            {
                var k = 1f - 7f * shape;
                return math.pow(hann, k);
            }

            if (shape > 0f)
            {
                var taper = math.lerp(1f, 0.05f, shape);
                var half = taper * 0.5f;
                if (phase01 < half) return Hann(phase01 / taper);
                if (phase01 > 1f - half) return Hann((phase01 - (1f - taper)) / taper);
                return 1f;
            }

            return hann;
        }

        void EnsureWindowTable(float shape, float* window)
        {
            if (m_TableValid && m_TableShape == shape) return;

            var sum = 0f;
            for (var i = 0; i < WindowTableSize; i++)
            {
                var w = Window((i + 0.5f) / WindowTableSize, shape);
                window[i] = w;
                sum += w;
            }

            m_TableMean = math.max(1e-3f, sum / WindowTableSize);
            m_TableShape = shape;
            m_TableValid = true;
        }

        // The spreads as natural-log ratios (the furthest a grain can sit from the centre).
        static float LogLengthSpread(float octaves) => math.clamp(octaves, 0f, MaxLengthSpreadOctaves) * math.LN2;
        static float LogLevelSpread(float db) => math.clamp(db, 0f, MaxLevelSpreadDb) * (math.LN10 / 20f);

        float NextRandom() => LfoMath.NextUniform(ref rng);

        internal void OnNewBlock(int frames, ulong dspTime)
        {
            // Point the chord LFO at this block's settings (a live update: a transpose drag acts on the
            // next pick without resetting the slot, as in GranularTexture).
            m_ChordLfo.p = p.chordLfo;

            // An asset saved before point 4 / the vector mixer existed deserializes them as all
            // zero. The UI can never set that state back (the point's speed slider starts at
            // 0.25, the pad writes both axes at once), so speed 0 means 'fresh from an old
            // asset': give the point the standard settings — switched OFF, so an old patch's
            // silence is preserved; the card's switch turns it on — and centre the mixer. A
            // deliberately configured point 4 (speed >= 0.25) is never touched.
            if (p.points.p3.speed == 0f)
            {
                var fresh = Point.Default;
                fresh.enabled = false;
                p.points.p3 = fresh;
            }

            // An asset saved before the vector axes became swept values deserializes them as all
            // zero — value and rate both 0. The UI can never set that state back (the rate
            // slider starts at its minimum, the pad's axes start at rate 1), so value and rate
            // both 0 means 'fresh from an old asset': centre the mixer. A deliberately parked
            // corner keeps its rate and is never touched.
            if (p.vectorX.value == 0f && p.vectorX.rate == 0f && p.vectorY.value == 0f && p.vectorY.rate == 0f)
            {
                p.vectorX = 0.5f;
                p.vectorY = 0.5f;
            }
        }

    }
}
