using System.Runtime.InteropServices;
using Dffrnt.AudioKore.Dsp;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Notes
{
    // A composable step-pattern note generator. Meant to be embedded in an instrument
    // and driven on the audio thread from Clock.StepAt boundaries: call OnStep() once
    // per subdivision to advance the pattern and (probabilistically) emit its chord.
    //
    // Each step can hold up to 8 simultaneous notes, each with its own velocity, packed
    // into two longs (8 x 8-bit MIDI notes, 8 x 8-bit velocities). This gives per-note
    // velocity chords at 8 bytes of note data -- smaller than parallel arrays and fully
    // blittable, so the whole pattern rides the params pipe for runtime authoring.
    //
    // The pattern is stored inline as an array-of-struct: a fixed byte buffer holding
    // MaxSteps Step values, reinterpreted as Step*, keeping steps[i] ergonomics while
    // staying copyable through the pipe.
    public unsafe partial struct PatternSequencer : IDspNode
    {
        public const int MaxSteps = 32;
        public const int MaxNotesPerStep = 8;
        const int StepBytes = 24; // sizeof(Step): long + long + float + float
        const byte EmptyNote = 0xFF;

        // One step: up to 8 notes with per-note velocity (packed), plus a shared gate
        // (fraction of the step the notes are held) and trigger probability. All fields
        // are primitive, so a managed Step[] serializes (used by PatternLibrary assets).
        [System.Serializable]
        [StructLayout(LayoutKind.Sequential)]
        public struct Step
        {
            public long notes;       // 8 x 8-bit MIDI note (0xFF = empty slot)
            public long velocities;  // 8 x 8-bit velocity (0..255)
            public float gate;       // 0..1 fraction of the step duration
            public float probability;// 0..1 trigger chance

            // --- packed slot access ---

            public static int GetNoteAt(long packedNotes, int slot)
            {
                var b = (byte)((packedNotes >> (slot * 8)) & 0xFF);
                return b == EmptyNote ? -1 : b;
            }

            public static float GetVelocityAt(long packedVels, int slot)
                => ((packedVels >> (slot * 8)) & 0xFF) / 255f;

            public int NoteAt(int slot) => GetNoteAt(notes, slot);
            public float VelocityAt(int slot) => GetVelocityAt(velocities, slot);

            // Write a note+velocity into a slot. note < 0 clears the slot.
            public void SetNote(int slot, int note, float velocity = 1f)
            {
                if (slot < 0 || slot >= MaxNotesPerStep) return;
                var shift = slot * 8;
                byte nb = note < 0 ? EmptyNote : (byte)math.clamp(note, 0, 127);
                byte vb = (byte)math.clamp((int)math.round(math.saturate(velocity) * 255f), 0, 255);
                notes = (notes & ~(0xFFL << shift)) | ((long)nb << shift);
                velocities = (velocities & ~(0xFFL << shift)) | ((long)vb << shift);
            }

            public int NoteCount
            {
                get
                {
                    var n = 0;
                    for (var i = 0; i < MaxNotesPerStep; i++)
                        if (GetNoteAt(notes, i) >= 0) n++;
                    return n;
                }
            }

            // --- factories ---

            public static Step Rest
            {
                get
                {
                    var s = new Step { notes = 0, velocities = 0, gate = 0f, probability = 0f };
                    for (var i = 0; i < MaxNotesPerStep; i++) s.SetNote(i, -1);
                    return s;
                }
            }

            public static Step On(int note, float velocity = 1f, float gate = 0.9f, float probability = 1f)
            {
                var s = Rest;
                s.gate = math.saturate(gate);
                s.probability = math.saturate(probability);
                s.SetNote(0, note, velocity);
                return s;
            }

            // A chord: up to MaxNotesPerStep notes, one shared velocity/gate/prob.
            public static Step Chord(float velocity, float gate, float probability, params int[] notes)
            {
                var s = Rest;
                s.gate = math.saturate(gate);
                s.probability = math.saturate(probability);
                var count = math.min(notes != null ? notes.Length : 0, MaxNotesPerStep);
                for (var i = 0; i < count; i++) s.SetNote(i, notes[i], velocity);
                return s;
            }
        }

        // The result of advancing one step. The packed notes/velocities carry the
        // whole chord; the caller expands slots 0..MaxNotesPerStep-1 (skip note < 0).
        public struct StepResult
        {
            public bool trigger;
            public long notes;
            public long velocities;
            public int durationSamples;

            public int NoteAt(int slot) => Step.GetNoteAt(notes, slot);
            public float VelocityAt(int slot) => Step.GetVelocityAt(velocities, slot);
        }

        [System.Serializable]
        public unsafe partial struct Params
        {
            public bool enabled;
            [UnityEngine.Range(1, MaxSteps)] public int length;
            public StepDirection direction;

            // Inline array-of-struct storage: MaxSteps Steps packed as raw bytes.
            fixed byte data[MaxSteps * StepBytes];

            public Step* Steps
            {
                get { fixed (byte* p = data) return (Step*)p; }
            }

            public Step Get(int i) => Steps[math.clamp(i, 0, MaxSteps - 1)];

            public void Set(int i, in Step step)
            {
                if (i < 0 || i >= MaxSteps) return;
                Steps[i] = step;
            }

            // Fill this Params from a managed Step[] (e.g. baked from a PatternLibrary
            // asset). Copies up to MaxSteps steps; extra slots become rests. length is
            // the provided step count (minimum 1).
            public void LoadSteps(Step[] steps, StepDirection dir, bool enabled = true)
            {
                var s = Steps;
                var count = steps != null ? math.min(steps.Length, MaxSteps) : 0;
                for (var i = 0; i < MaxSteps; i++)
                    s[i] = i < count ? steps[i] : Step.Rest;
                length = math.max(1, count);
                direction = dir;
                this.enabled = enabled;
            }

            public static Params Default
            {
                get
                {
                    var p = new Params
                    {
                        enabled = true,
                        length = 8,
                        direction = StepDirection.Forward
                    };
                    var s = p.Steps;
                    for (var i = 0; i < MaxSteps; i++) s[i] = Step.Rest;
                    int[] arp = { 60, 62, 64, 67, 69, 67, 64, 62 };
                    for (var i = 0; i < arp.Length && i < MaxSteps; i++)
                        s[i] = Step.On(arp[i]);
                    return p;
                }
            }

            // Pattern changes are discrete: the packed note/velocity longs and the
            // fixed-step buffer have no meaningful in-between, so this snaps.
            public static Params Lerp(in Params a, in Params b, float k) => b;
        }

        public Params p;

        int step;      // current step index
        int pingDir;   // +1/-1 for ping-pong
        bool started;  // first OnStep selects the starting step rather than advancing
        uint rng;

        public PatternSequencer(Params p, uint seed = 0x9E3779B9u)
        {
            this = default;
            this.p = p;
            step = 0;
            pingDir = 1;
            started = false;
            rng = seed == 0u ? 1u : seed;
        }

        public int ActiveStep => step; // current step index being played

        // Advance the pattern one step and resolve whether/what to trigger. Pass the
        // number of samples in one step (from the clock) so the gate can produce a
        // note duration. The first call selects the starting step without advancing.
        public StepResult OnStep(int samplesPerStep)
        {
            if (!p.enabled) return default;

            AdvanceIndex();

            var s = p.Get(step);

            // Empty step, or probability roll fails -> no trigger.
            if (s.NoteCount == 0) return default;
            if (s.probability < 1f && NextRandom() > s.probability) return default;

            var gate = math.saturate(s.gate);
            var duration = (int)math.max(1f, gate * samplesPerStep);

            return new StepResult
            {
                trigger = true,
                notes = s.notes,
                velocities = s.velocities,
                durationSamples = duration
            };
        }

        // Reset playback position (transport restart). Does not clear the pattern.
        public void Rewind()
        {
            started = false;
            step = 0;
            pingDir = 1;
        }

        void AdvanceIndex()
        {
            var count = math.clamp(p.length, 1, MaxSteps);

            if (!started)
            {
                started = true;
                step = p.direction == StepDirection.Reverse ? count - 1 : 0;
                pingDir = 1;
                return;
            }

            switch (p.direction)
            {
                case StepDirection.Reverse:
                    step--; if (step < 0) step = count - 1;
                    break;
                case StepDirection.PingPong:
                    if (count == 1) { step = 0; break; }
                    step += pingDir;
                    if (step >= count) { step = count - 2; pingDir = -1; }
                    else if (step < 0) { step = 1; pingDir = 1; }
                    break;
                case StepDirection.Random:
                    step = (int)(NextRandom() * count);
                    if (step >= count) step = count - 1;
                    break;
                default: // Forward
                    step++; if (step >= count) step = 0;
                    break;
            }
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
