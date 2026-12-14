using Dffrnt.AudioKore.Sources;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // How a new trigger interacts with slices already playing.
    public enum RetriggerMode : byte
    {
        Cut,  // fade out the currently playing voice(s) and start fresh (monophonic feel)
        Mix   // layer the new slice over any that are still ringing (polyphonic)
    }

    // How the source is divided into slices.
    public enum SliceMode : byte
    {
        Grid,   // equal-length slices: length / sliceCount (the original behaviour)
        Onset   // slices snap to detected note onsets (boundaries supplied by the owner)
    }

    // Divides a SampleSource into 'sliceCount' equal slices and plays them back as
    // one-shot voices on trigger. Each voice reads its slice start->end once (or
    // loops), repitched in semitones, with short attack/release fades to avoid clicks
    // at slice edges. A pool of voices allows layering; RetriggerMode chooses whether
    // a new trigger cuts the current voice or mixes in alongside it.
    //
    // The slicer owns its read cursors, so it can be driven directly (Trigger on a
    // gate) or sequenced (Advance + Trigger on Clock.StepAt). It reads the table
    // itself, like TableOscillator, rather than being a source others read. Voice
    // storage comes from AudioMemory, matching Granular's allocation pattern.
    public unsafe partial struct SampleSlicer : IDspNode
    {
        public const int MaxVoices = 16;
        public const int MaxBoundaries = 256; // cap on onset-derived slices

        [System.Serializable]
        public partial struct Params
        {
            // Grid mode divides into sliceCount equal slices; Onset mode uses the
            // boundary table filled by the owner (falls back to Grid if none supplied).
            public SliceMode sliceMode;

            [UnityEngine.Range(1, 256)] public int sliceCount;
            [UnityEngine.Range(-24f, 24f)] public float pitchSemitones;
            [UnityEngine.Range(0.25f, 4f)] public float rate;
            [UnityEngine.Range(0f, 1f)] public float amplitude;

            // Edge fades, in milliseconds, applied to the head and tail of each slice.
            [UnityEngine.Range(0f, 100f)] public float attackMs;
            [UnityEngine.Range(0f, 100f)] public float releaseMs;

            [UnityEngine.Range(0f, 1f)]
            [UnityEngine.Tooltip("The chance a triggered slice loops: 0% plays each slice once, 100% latches every slice (repeats it until cut). In between, each triggered slice loops on its own chance.")]
            public float loop;                 // probability a slice loops (0 = one-shot, 1 = latch)
            public RetriggerMode retrigger;   // Cut or Mix on a new trigger
            public StepDirection direction;   // used by Advance()

            public static Params Default => new Params
            {
                sliceMode = SliceMode.Grid,
                sliceCount = 16,
                pitchSemitones = 0f,
                rate = 1f,
                amplitude = 0.8f,
                attackMs = 3f,
                releaseMs = 8f,
                loop = 0f,
                retrigger = RetriggerMode.Cut,
                direction = StepDirection.Forward
            };

        }

        struct Voice
        {
            public bool active;
            public int slice;       // which slice this voice is playing
            public double phase;    // read position in samples, absolute in the source
            public double start;    // slice start sample
            public double end;      // slice end sample
            public float env;       // release envelope multiplier for Cut fade-out
            public bool releasing;  // fading out after a Cut, free when env hits 0
            public bool loop;       // this voice latches: repeat its slice until cut (the trigger rolled the layer's loop chance)
            public ulong age;       // for oldest-voice stealing
        }

        public Params p;

        float sampleRate;
        int index;      // current slice index for Advance()
        int pingDir;    // ping-pong direction for Advance()
        bool started;   // first Advance() selects rather than advances
        ulong ageCounter;
        uint rng;

        AudioMemory m_Memory;   // captured arena (bind after seal -> pointer-stable)
        AudioMemoryPointer<Voice> voices;

        // Onset-mode slice starts, in source samples, ascending. boundaryCount entries
        // are live; slice i spans [boundaries[i], boundaries[i+1]) with the source length
        // as the implicit final end. Zero when no onsets have been supplied.
        AudioMemoryPointer<int> boundaries;
        int boundaryCount;

        public SampleSlicer(float sampleRate, ref AudioMemory memory, Params p, uint seed = 0x9E3779B9u)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            index = 0;
            pingDir = 1;
            started = false;
            ageCounter = 0;
            rng = seed == 0u ? 1u : seed;
            boundaryCount = 0;

            voices = memory.AllocateArray<Voice>(MaxVoices);
            boundaries = memory.AllocateArray<int>(MaxBoundaries);
        }

        // Supply onset-derived slice starts (from OnsetDetector.BuildBoundaries). Copies
        // up to MaxBoundaries ascending sample positions into the arena. Call on the audio
        // thread (or before the source is live) — writes into the sealed arena buffer.
        // Passing a null/empty span clears onset boundaries (Onset mode then falls back
        // to Grid until new boundaries arrive).
        public void SetBoundaries(int* starts, int count)
        {
            var dst = (int*)m_Memory.View(boundaries).GetUnsafePtr();
            var n = math.clamp(count, 0, MaxBoundaries);
            for (var i = 0; i < n; i++) dst[i] = starts[i];
            boundaryCount = n;
        }

        // Managed-friendly overload (usable from non-unsafe callers and tests). Copies
        // up to MaxBoundaries entries from the array.
        public void SetBoundaries(Unity.Collections.NativeArray<int> starts)
        {
            var dst = (int*)m_Memory.View(boundaries).GetUnsafePtr();
            var n = math.clamp(starts.Length, 0, MaxBoundaries);
            for (var i = 0; i < n; i++) dst[i] = starts[i];
            boundaryCount = n;
        }

        // True when Onset mode is selected AND usable boundaries have been supplied.
        bool UsingOnsets => p.sliceMode == SliceMode.Onset && boundaryCount > 0;

        // Number of selectable slices in the active mode.
        int SliceCount() => UsingOnsets ? boundaryCount : math.max(1, p.sliceCount);

        // Capture the arena after all setup allocation is done (after Seal), so the
        // stored copy's buffer pointer is stable. Call before Trigger / Next / Reset.
        public void Bind(AudioMemory memory) => m_Memory = memory;

        public int Index => index;

        public int ActiveVoices()
        {
            var v = m_Memory.View(voices);
            var n = 0;
            for (var i = 0; i < MaxVoices; i++) if (v[i].active) n++;
            return n;
        }

        // Advance the current slice index per the direction mode. The first call
        // selects the starting slice rather than moving, so a trigger on the first
        // clock boundary plays slice 0 rather than slice 1.
        public void Advance()
        {
            var count = SliceCount();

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
                    index--; if (index < 0) index = count - 1;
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
                default:
                    index++; if (index >= count) index = 0;
                    break;
            }
        }

        // Fire the current slice (as chosen by Advance()).
        public void Trigger(in SampleSource source) => Trigger(source, index);

        // Fire a specific slice. Honors RetriggerMode: Cut fades existing voices out
        // first; Mix layers alongside them.
        public void Trigger(in SampleSource source, int slice)
        {
            var length = source.Length;
            if (length <= 0) return;

            var count = SliceCount();
            slice = math.clamp(slice, 0, count - 1);

            double start, end;
            if (UsingOnsets)
            {
                // Slice spans [boundaries[slice], boundaries[slice+1]); last slice ends at
                // the source length. Boundaries are ascending sample positions.
                var b = (int*)m_Memory.View(boundaries).GetUnsafePtr();
                start = b[slice];
                end = slice + 1 < boundaryCount ? b[slice + 1] : length;
                if (end <= start) end = length; // guard against a stray boundary
            }
            else
            {
                var sliceLen = length / (double)count;
                start = slice * sliceLen;
                end = start + sliceLen;
            }

            var v = (Voice*)m_Memory.View(voices).GetUnsafePtr();

            if (p.retrigger == RetriggerMode.Cut)
                for (var i = 0; i < MaxVoices; i++)
                    if (v[i].active) v[i].releasing = true; // fade out, don't hard-stop

            var slot = FindFreeOrOldest(v);

            v[slot] = new Voice
            {
                active = true,
                slice = slice,
                phase = start,
                start = start,
                end = end,
                env = 1f,
                releasing = false,
                loop = NextRandom() < p.loop, // the layer's loop chance, rolled per trigger
                age = ageCounter++
            };
        }

        // Silence everything immediately (voice-stealing / transport stop).
        public void Reset()
        {
            var v = m_Memory.View(voices);
            for (var i = 0; i < MaxVoices; i++) v[i] = default;
            started = false;
            index = 0;
        }

        // Mix one stereo sample from all active voices.
        public void Next(in SampleSource source, out float left, out float right)
        {
            left = 0f;
            right = 0f;

            var length = source.Length;
            if (length <= 0) return;

            var increment = p.rate * math.pow(2f, p.pitchSemitones / 12f);
            var attackSamples = p.attackMs * 0.001f * sampleRate;   // 0 => no fade-in
            var releaseSamples = p.releaseMs * 0.001f * sampleRate; // 0 => no fade-out
            var cutFade = 1f / math.max(1f, 0.005f * sampleRate);   // ~5ms cut fade

            var v = (Voice*)m_Memory.View(voices).GetUnsafePtr();
            var sum = 0f;

            for (var i = 0; i < MaxVoices; i++)
            {
                if (!v[i].active) continue;
                ref var voice = ref v[i];

                var sample = source.Read((float)voice.phase);

                // Head/tail fades within the slice. Zero-length fades stay at unity.
                var into = voice.phase - voice.start;
                var remaining = voice.end - voice.phase;
                var fadeIn = attackSamples > 0f ? math.saturate((float)(into / attackSamples)) : 1f;
                var fadeOut = releaseSamples > 0f ? math.saturate((float)(remaining / releaseSamples)) : 1f;
                var edge = math.min(fadeIn, fadeOut);

                if (voice.releasing)
                {
                    voice.env -= cutFade;
                    if (voice.env <= 0f) { voice.active = false; continue; }
                }

                sum += sample * edge * voice.env;

                voice.phase += increment;
                if (voice.phase >= voice.end)
                {
                    if (voice.loop) voice.phase = voice.start;
                    else voice.active = false;
                }
                else if (voice.phase < voice.start)
                {
                    voice.phase = voice.start;
                }
            }

            var outSample = sum * p.amplitude;
            left = outSample;
            right = outSample;
        }

        static int FindFreeOrOldest(Voice* v)
        {
            var oldest = 0;
            var oldestAge = ulong.MaxValue;
            for (var i = 0; i < MaxVoices; i++)
            {
                if (!v[i].active) return i;
                if (v[i].age < oldestAge) { oldestAge = v[i].age; oldest = i; }
            }
            return oldest;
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
