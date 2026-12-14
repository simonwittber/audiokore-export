using System;
using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Notes;
using Dffrnt.AudioKore.Sources;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Space
{
    // The Space instrument's note voice (engine C): a pool of grains, each a fixed window of a
    // single mono source, started by note triggers (from the arpeggiator) rather than by a spawn
    // clock. It is the simple sibling of SpaceEngine: one position, no thicken / sub, and one
    // grain per note — but its position and cutoff (and pan) are swept by their LFOs.
    // A note within one grain window starts one grain; a longer gate becomes a held note, tiled
    // with overlapping grains reading the scrub position the first tile captured. Each grain's
    // pitch is the base speed scaled by the note's interval from C4, and its level is the
    // amplitude times the note's velocity. The window shape is the grain's whole envelope (there
    // is no per-grain VCA), and it reaches zero at its end, so freeing a slot as the window
    // closes is click-free.
    [GenerateLfos]
    public unsafe partial struct SpaceVoice : IDspNode, IStatefulNode, IDisposable
    {
        public const int GrainCount = 256;

        const int WindowTableSize = 256;

        const int HeldCount = 16;

        public Params p;
        public Telemetry telemetry;

        float sampleRate;
        AudioMemory m_Memory;
        AudioMemoryPointer<Grain> grains;
        AudioMemoryPointer<float> windowTable;
        AudioMemoryPointer<int> freeSlots;
        AudioMemoryPointer<int> activeSlots;
        AudioMemoryPointer<HeldNote> heldNotes;
        Grain* m_Grains;
        float* m_Window;
        int* m_Free;
        int* m_Active;
        HeldNote* m_Held;
        int freeCount;
        int activeCount;
        uint rng;
        int m_Note;   // the note most recently triggered: the shared filter's cutoff tracks it while p.cutoffFromNote is on

        int sourceLength;
        float m_TableShape;
        float m_TableMean;
        bool m_TableValid;

        // Caches so a grain's gain is only rebuilt when the level settings actually change.
        float m_GainAmplitude;
        float m_GainInvMean;

        StateVariableFilter m_FilterL, m_FilterR;
        BypassFade m_Fade;
        
        // IStatefulNode: the voice's slices come from the root's shared arena. The constructor is
        // kept for standalone use (the tests build a voice over their own arena).
        public void Allocate(int sampleRate, int blockFrames, ref AudioMemory memory)
        {
            this = new SpaceVoice(sampleRate, ref memory, p);
        }

        // The arena is owned by the root and freed there; the voice's slices die with it.
        public void Release() { }

        public SpaceVoice(float sampleRate, ref AudioMemory memory, Params p)
        {
            this = default;

            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            rng = 0x9E3779B9u;
            m_Note = -1; // no note yet: a note-tracking cutoff keeps the own until the first note
            m_Fade.Configure(this.sampleRate);
            if (p.bypass) m_Fade.Snap(0f); // a voice built bypassed starts silent, not fading out

            grains = memory.AllocateArray<Grain>(GrainCount);
            windowTable = memory.AllocateArray<float>(WindowTableSize);
            freeSlots = memory.AllocateArray<int>(GrainCount);
            activeSlots = memory.AllocateArray<int>(GrainCount);
            heldNotes = memory.AllocateArray<HeldNote>(HeldCount);

            // Every slot starts free; the stack is filled so the first grain takes slot 0.
            var free = memory.View(freeSlots);
            for (var i = 0; i < GrainCount; i++) free[i] = GrainCount - 1 - i;
            freeCount = GrainCount;

            // The two per-channel filters (the mode, cutoff and resonance are set live in Next).
            var lp = new StateVariableFilter.Params { mode = p.mode, cutoffHz = p.cutoff.value, resonanceQ = p.resonanceQ };
            m_FilterL = new StateVariableFilter(this.sampleRate, lp);
            m_FilterR = new StateVariableFilter(this.sampleRate, lp);

            
            m_Memory = memory;
            

        }

        // Capture the arena after all setup allocation is done (after Seal), so the stored pointer is stable. Call before Next.
        public void Bind(AudioMemory memory)
        {
            m_Memory = memory;
            m_Grains = (Grain*)memory.View(grains).GetUnsafePtr();
            m_Window = (float*)memory.View(windowTable).GetUnsafePtr();
            m_Free = (int*)memory.View(freeSlots).GetUnsafePtr();
            m_Active = (int*)memory.View(activeSlots).GetUnsafePtr();
            m_Held = (HeldNote*)memory.View(heldNotes).GetUnsafePtr();
        }

        // Frees the voice's arena. Idempotent, so it is safe to call alongside the owner's own release.
        public void Dispose()
        {
            if (m_Memory.IsCreated) m_Memory.Dispose();
        }

        // Starts the note's grain. A bypassed voice starts nothing (its pool
        // is drained, so a note would freeze in it and fire the moment the voice is re-enabled).
        // When every slot is busy, the note is dropped.
        //
        // A plain note (no grain period) is one grain, stretched by the length scale.
        //
        // An arp note carries the pattern bar's length as its gate, and one beat as its grain
        // period. The gate opens at the step and closes where the bar ends — the charted length,
        // untouched by the length scale. The length scale sizes the grains: the tile period
        // stretches, so a longer Length means fewer, longer repeats of the grain across the same
        // gate. A gate no longer than one tile is the plain single-grain note; a longer gate
        // becomes a held note: the voice tiles it with grains at half-window overlap — the
        // overlap the default Hann windows sum flat at — each reading the scrub position the
        // first tile captured, until the gate closes. The in-flight tiles then play their windows
        // out, the note's natural release tail.
        public void NoteOn(int note, float velocity, int durationSamples, float grainPeriodSamples = 0f)
        {
            if (p.bypass) return;

            // The voice's own transpose rides on the incoming note (the arp's transpose is its
            // own knob): clamped to the MIDI range, so a held note and its tiles stay one note.
            note = math.clamp(note + p.transpose, 0, 127);

            if (grainPeriodSamples <= 0f)
            {
                // A plain note: Length stretches the note itself.
                StartGrain(note, velocity, -1, 0f, math.max(1f, durationSamples * p.lengthScale));
                return;
            }

            // An arp note: the gate is the charted bar's length, unscaled.
            var gate = math.max(1f, (float)durationSamples);
            var period = grainPeriodSamples * p.lengthScale;
            if (gate <= period)
            {
                // The gate fits in one tile: that tile is the whole note.
                StartGrain(note, velocity, -1, 0f, gate);
                return;
            }

            var index = FindFreeHeld();
            if (index < 0)
            {
                // Every held-note slot is busy: fall back to one tile capped at the window.
                StartGrain(note, velocity, -1, 0f, math.min(gate, period));
                return;
            }

            ref var held = ref m_Held[index];
            held.active = 1;
            held.note = note;
            held.vel = math.saturate(velocity);
            held.dir = NextRandom() < p.reverseProbability ? -1f : 1f;
            held.startFraction = -1f; // the first tile freezes the live scrub position
            held.grainWall = (int)period;
            held.remaining = (int)gate;
            held.nextSpawn = 0;
            SpawnHeld(index);
            held.nextSpawn = math.max(1, held.grainWall / 2);
        }

        // Starts the note's single grain. A bypassed voice starts nothing (its pool is drained,
        // so a note would freeze in it and fire the moment the voice is re-enabled). When every
        // slot is busy, the note is dropped.
        void StartGrain(int note, float velocity, int owner, float dir, float wallSamples)
        {
            if (freeCount == 0)
            {
                telemetry.droppedNotes++;
                return;
            }

            var slot = m_Free[--freeCount];
            m_Active[activeCount++] = slot;

            ref var grain = ref m_Grains[slot];
            grain.active = true;
            grain.phase = 0f;
            grain.owner = owner;

            // The note being played: the shared filter's cutoff follows it while cutoffFromNote is on.
            m_Note = note;

            // The pitch: the base speed scaled by the note's interval from the C4 reference.
            grain.speed = p.speed * math.pow(2f, (note - Chord.ReferenceNote) / 12f);

            // The window is the note's (or tile's) length in *source* samples, as the caller
            // computed it. The grain reads its window at 'speed', so the real-time note length
            // is samples / speed: multiplying by the speed keeps the note's duration in wall
            // time (a high note must not play out faster). Clamped to the source and the
            // grain's start position picked on the first Next.
            grain.samples = math.max(1f, wallSamples * grain.speed);
            grain.inc = 0f;

            grain.dir = dir != 0f ? dir : (NextRandom() < p.reverseProbability ? -1f : 1f);

            // The level: the amplitude times the note's velocity (set on the first Next,
            // alongside the gain rebuild below — the window table's calibration is unknown before it).
            grain.vel = math.saturate(velocity);
            grain.gain = 0f;
        }

        // Spawns the held note's next tile. The tile always keeps its full window, even when the
        // gate is nearly spent: a window squeezed into the gate's last sliver ramps to full level
        // and is cut within milliseconds — a tick at every gate-off (worst when the gate is a
        // little over one tile, e.g. a short gate on a small length scale). The full window
        // instead plays out past the gate, its Hann fade the note's natural release tail.
        void SpawnHeld(int index)
        {
            if (freeCount == 0)
            {
                telemetry.droppedNotes++;
                return;
            }

            ref var held = ref m_Held[index];
            StartGrain(held.note, held.vel, index, held.dir, held.grainWall);
        }

        int FindFreeHeld()
        {
            for (var i = 0; i < HeldCount; i++)
                if (m_Held[i].active == 0) return i;
            return -1;
        }

        // One stereo sample. 'source' is the voice's mono source.
        public void Next(in SampleSource source, out float left, out float right)
        {
            left = 0f;
            right = 0f;

            var bypassTarget = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(bypassTarget))
            {
                // Fully bypassed: drain the pool. A grain started in the last sliver of the fade-out
                // (or while bypassed, before the NoteOn guard) would freeze here — grains only
                // advance and free inside this method — and fire all at once, a spike, when the
                // voice is re-enabled. Held notes die with it for the same reason.
                Drain();
                for (var i = 0; i < HeldCount; i++) m_Held[i].active = 0;
                
                telemetry.grainCount = 0;
                return;
            }
            

            var length = source.Length;
            var buffer = source.ActiveBuffer;
            var src = (buffer.IsCreated && length > 0) ? (float*)buffer.GetUnsafeReadOnlyPtr() : null;
            sourceLength = (src != null) ? length : 0;
            if (sourceLength <= 0) return;

            EnsureWindowTable(p.windowShape, m_Window);
            m_GainInvMean = 0.5f / m_TableMean;
            m_GainAmplitude = math.saturate(p.amplitude);

            // The swept position, cutoff and pan: each Sweep's base swung by its LFO's value,
            // as the fields' [Modulated] declare. One generated step advances every route's
            // phase, evaluates its waveform and writes the telemetry; the position and pan
            // apply directly, the cutoff's base is derived (the tracked note rides on the
            // declared value), so it applies the raw LFO itself.
            var live = StepLfos(p, ref telemetry, ref rng, LfoTime.PerSample(this.sampleRate));
            var position = live.position;

            var cutoffBase = p.cutoff.value + (p.cutoffFromNote ? NoteCutoff() : 0f);
            var cutoff = ApplyCutoff(cutoffBase, p, live.cutoffLfo);
            m_FilterL.p.mode = p.mode;
            m_FilterL.p.cutoffHz = cutoff;
            m_FilterL.p.resonanceQ = p.resonanceQ;
            m_FilterR.p.mode = p.mode;
            m_FilterR.p.cutoffHz = cutoff;
            m_FilterR.p.resonanceQ = p.resonanceQ;

            // Advance the held notes: each spawns its next tile when the previous one is half
            // played (the overlap the windows sum flat at), and retires when its gate closes —
            // the in-flight tiles then play their windows out, the note's release tail.
            var heldCount = 0;
            for (var i = 0; i < HeldCount; i++)
            {
                ref var held = ref m_Held[i];
                if (held.active == 0) continue;
                if (held.nextSpawn > 0) held.nextSpawn--;
                else if (held.remaining > 0)
                {
                    SpawnHeld(i);
                    held.nextSpawn = math.max(1, held.grainWall / 2);
                }

                if (--held.remaining <= 0) held.active = 0;
                else heldCount++;
            }

            telemetry.heldNotes = heldCount;

            // The live pan this sample: the depth is the full swing in pan units (as the
            // field's [Modulated] declares, and as the engines' point pans apply it), so the
            // slider's band matches the actual sweep.
            var panValue = live.pan;
            var theta = (panValue * 0.5f + 0.5f) * (0.5f * math.PI);
            var gl = math.cos(theta);
            var gr = math.sin(theta);

            // Keep the sounding grains' gains on the current settings, so the amplitude slider
            // takes effect at once instead of on the next note.
            var gainScale = m_GainAmplitude * m_GainInvMean;
            for (var j = 0; j < activeCount; j++)
                m_Grains[m_Active[j]].gain = gainScale * m_Grains[m_Active[j]].vel;

            var sum = 0f;
            var sounding = 0;
            var minPos = float.MaxValue;
            var maxPos = float.MinValue;
            var k = 0;
            while (k < activeCount)
            {
                ref var grain = ref m_Grains[m_Active[k]];

                // Size the window on the grain's first sample: the source's length is only known here,
                // so a note triggered before any render (the arp's first step) still gets its window.
                if (grain.inc == 0f)
                {
                    var last = math.max(0f, sourceLength - 1f);
                    var samples = math.min(grain.samples, math.max(1f, sourceLength));
                    grain.samples = samples;
                    grain.inc = grain.speed / samples;

                    var span = math.min(samples, last);
                    // A held note's tiles all read the scrub position its first tile captured
                    // (frozen at the note's start); a one-shot grain reads the live position.
                    var fraction = position;
                    if (grain.owner >= 0)
                    {
                        ref var held = ref m_Held[grain.owner];
                        if (held.startFraction < 0f) held.startFraction = position;
                        fraction = held.startFraction;
                    }

                    var start = fraction * last;
                    grain.start = grain.dir > 0f
                        ? math.clamp(start, 0f, math.max(0f, last - span))
                        : math.clamp(start + span, span, last);
                }

                var phase = grain.phase;
                var w = m_Window[(int)(phase * (WindowTableSize - 1))];
                var readPos = grain.start + grain.dir * phase * grain.samples;
                sum += ReadLinear(src, sourceLength, readPos) * w * grain.gain;

                // The span the sounding grains read from, in 0..1 of the source, for the waveform's scrub band.
                var nPos = math.clamp(readPos / sourceLength, 0f, 1f);
                if (nPos < minPos) minPos = nPos;
                if (nPos > maxPos) maxPos = nPos;

                phase += grain.inc;
                grain.phase = phase;
                sounding++;

                // The window envelope is zero at the end, so freeing the slot now is click-free.
                if (phase >= 1f)
                {
                    Free(k);
                }
                else k++;
            }

            var mix = m_Fade.Next(bypassTarget);
            left = m_FilterL.Process(sum * gl) * mix;
            right = m_FilterR.Process(sum * gr) * mix;

            telemetry.grainCount = sounding;
            telemetry.grainUpdates += sounding;
            if (sounding > telemetry.peakGrains) telemetry.peakGrains = sounding;
            telemetry.cutoff = cutoff; // the note-tracked value, over the generated declared-value write
            telemetry.grainSpan = new float3(sounding > 0 ? minPos : 0f, sounding > 0 ? maxPos : 0f, 0f);
        }

        // The note's contribution to the voice's cutoff (Hz) while it tracks the note: the note's
        // frequency scaled by the base speed (a high note reads the source faster, so its cutoff is
        // higher), *added* to the voice's set cutoff, not replacing it. Nothing before the first
        // note. The cutoff LFO sweeps around the sum.
        float NoteCutoff()
        {
            var noteHz = ChordLfo.NoteHz(m_Note);
            return noteHz <= 0f ? 0f : noteHz * p.speed;
        }

        // Frees the grain at position k of the active list and returns its slot to the free stack.
        void Free(int k)
        {
            var slot = m_Active[k];
            m_Grains[slot].active = false;
            m_Free[freeCount++] = slot;
            m_Active[k] = m_Active[--activeCount];
        }

        // Clears the whole pool for a fully-bypassed voice, so nothing accumulates in the dark.
        void Drain()
        {
            while (activeCount > 0)
            {
                var slot = m_Active[--activeCount];
                m_Grains[slot].active = false;
                m_Grains[slot].gain = 0f;
                m_Free[freeCount++] = slot;
            }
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

        // The engine's xorshift white noise in [-1, 1): one generator shared by every grain's
        // randomness and the LFO's smoothing (the generated StepLfos walks it too), so all
        // randomness draws from the same stream.
        float NextRandom() => LfoMath.NextUniform(ref rng);
    }
}
