using Dffrnt.AudioKore.Notes;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Polyphonic note-to-voice allocator. Owns the full per-sample voice lifecycle:
    // allocation, note-off matching, oldest-voice stealing, ADSR envelopes, and each
    // voice's oscillator phase (advanced from the note's frequency). Instruments do
    // not touch voice internals -- they call Advance() once per sample, then iterate
    // the active voices (read-only) and read each voice's normalized phase and gain to
    // produce sound:
    //
    //   voices.Advance();                    // tick env + phase, free idle voices
    //   float mix = 0f;
    //   foreach (var v in voices.Active())    // read-only active voices
    //       mix += osc.Sample((float)v.phase) * v.amp;
    //
    // The allocator captures its AudioMemory arena at construction and resolves voice
    // storage internally, so callers never pass memory. This is only safe because the
    // arena is sealed after setup (never reallocates), keeping the captured copy's
    // buffer pointer stable.
    public unsafe struct VoiceAllocator
    {
        public const int MaxVoices = 32;

        public struct Voice
        {
            public bool active;
            public int note;        // MIDI note this voice is playing
            public int slot;        // the slot this voice occupies, set at NoteOn: indexes per-voice side state (a host's oscillator instances, ...)
            public float freq;      // the note's frequency in Hz, captured at NoteOn: Advance()
                                   // ticks the phase with it instead of a pow() per voice per sample
            public float velocity;
            public Adsr env;        // per-voice envelope
            public double phase;    // normalized oscillator phase [0,1), advanced by Advance()
            public float amp;       // published gain (velocity * envelope) after Advance()
            public int remaining;   // samples left before an auto note-off (<=0 = held)
            public ulong age;       // for stealing
        }

        AudioMemory m_Memory;   // captured arena (sealed after setup -> pointer-stable)
        Adsr.Params m_EnvParams;
        float m_SampleRate;
        ulong m_AgeCounter;
        AudioMemoryPointer<Voice> m_Voices;
        AudioMemoryPointer<int> m_ActiveCountMem;
        // The active-voice count lives in the arena, not in the struct: copies of the allocator
        // (the tests pass one by value) share it, so every copy sees the live count.
        int* m_ActiveCount;

        // The slot the last NoteOn wrote (a free slot filled, or a voice stolen): the host
        // plucks/tunes that voice without having to diff the slots.
        public int LastSlot;

        public VoiceAllocator(float sampleRate, ref AudioMemory memory, Adsr.Params envParams)
        {
            this = default;
            m_SampleRate = math.max(1f, sampleRate);
            m_EnvParams = envParams;
            m_AgeCounter = 0;
            m_Voices = memory.AllocateArray<Voice>(MaxVoices);
            m_ActiveCountMem = memory.AllocateArray<int>(1);
        }

        // Capture the arena after all setup allocation is done (i.e. after Seal), so
        // the stored copy's buffer pointer is stable. Must be called before any
        // NoteOn/Advance/Active. Call from the instrument's Allocate() after Seal().
        public void Bind(AudioMemory memory)
        {
            m_Memory = memory;
            m_ActiveCount = (int*)memory.View(m_ActiveCountMem).GetUnsafePtr();
            *m_ActiveCount = 0;
        }

        Voice* Voices() => (Voice*)m_Memory.View(m_Voices).GetUnsafePtr();

        // Update the envelope shape applied to newly triggered voices. Already-sounding
        // voices keep advancing with their captured params.
        public void SetEnvelope(Adsr.Params envParams) => m_EnvParams = envParams;

        public int ActiveCount()
        {
            if (m_ActiveCount != null) return *m_ActiveCount; // the live count, shared through the arena

            var v = Voices();
            var n = 0;
            for (var i = 0; i < MaxVoices; i++) if (v[i].active) n++;
            return n;
        }

        // Start a note. durationSamples <= 0 holds until NoteOff; > 0 auto-releases
        // after that many samples (one-shot / fixed-length).
        public void NoteOn(int note, float velocity, int durationSamples = 0)
        {
            var v = Voices();
            var slot = FindSlot(v, note);
            LastSlot = slot;
            var wasActive = v[slot].active; // a steal or a repluck replaces a voice: not a new one

            var env = new Adsr(m_SampleRate, m_EnvParams);
            env.NoteOn();

            v[slot] = new Voice
            {
                active = true,
                note = note,
                slot = slot,
                freq = Note.ToFrequency(note),
                velocity = math.saturate(velocity),
                env = env,
                phase = 0.0,
                amp = 0f,
                remaining = durationSamples > 0 ? durationSamples : 0,
                age = m_AgeCounter++
            };
            if (!wasActive && m_ActiveCount != null) (*m_ActiveCount)++;
        }

        // Apply every scheduled event due at the given absolute sample: note-on
        // (velocity > 0) allocates a voice, note-off releases the matching note. This
        // is the standard scheduler->voices bridge; call once per sample in the render
        // loop so events land on their exact sample. Ingest the scheduler once per
        // block before the loop.
        public void DispatchDue(ref Notes.NoteScheduler scheduler, ulong sampleTime)
        {
            while (scheduler.TryPopDue(sampleTime + 1, out var ev))
            {
                var n = ev.note;
                if (n.IsNoteOn) NoteOn(n.note, n.velocity, n.durationSamples);
                else NoteOff(n.note);
            }
        }

        // Release the most recent still-held voice playing this note (enters the ADSR
        // release stage; the voice frees once the release completes).
        public void NoteOff(int note)
        {
            var v = Voices();

            var best = -1;
            var bestAge = 0UL;
            for (var i = 0; i < MaxVoices; i++)
            {
                if (!v[i].active || v[i].note != note) continue;
                if (v[i].env.Stage == AdsrStage.Release) continue; // already releasing
                if (best < 0 || v[i].age >= bestAge) { best = i; bestAge = v[i].age; }
            }

            if (best >= 0) v[best].env.NoteOff();
        }

        // Release every voice.
        public void AllNotesOff()
        {
            var v = Voices();
            for (var i = 0; i < MaxVoices; i++)
                if (v[i].active) v[i].env.NoteOff();
        }

        // Hard-silence every voice immediately.
        public void Reset()
        {
            var v = Voices();
            for (var i = 0; i < MaxVoices; i++) v[i] = default;
            if (m_ActiveCount != null) *m_ActiveCount = 0;
        }

        // Advance every active voice by one sample: tick its envelope and auto-off
        // duration, publish its gain (velocity * envelope) to Voice.amp, advance its
        // oscillator phase from the note frequency, and free it when the envelope goes
        // idle. Call once per sample before iterating Active().
        public void Advance()
        {
            var v = Voices();

            for (var i = 0; i < MaxVoices; i++)
            {
                ref var voice = ref v[i];
                if (!voice.active) continue;

                if (voice.remaining > 0)
                {
                    voice.remaining--;
                    if (voice.remaining == 0 && voice.env.Stage != AdsrStage.Release)
                        voice.env.NoteOff();
                }

                voice.amp = voice.env.Next() * voice.velocity;

                if (!voice.env.IsActive)
                {
                    voice.active = false;
                    if (m_ActiveCount != null) (*m_ActiveCount)--;
                    continue;
                }

                voice.phase += voice.freq / m_SampleRate; // freq captured at NoteOn: no pow() per voice per sample
                voice.phase -= math.floor(voice.phase);
            }
        }

        // Read-only iteration over currently-active voices. Yields copies -- the
        // instrument reads phase/amp/note to generate sound but cannot mutate voice
        // state (all mutation happens in Advance()).
        public ActiveVoices Active() => new ActiveVoices(Voices());

        public ref struct ActiveVoices
        {
            readonly Voice* m_Voices;
            public ActiveVoices(Voice* voices) => m_Voices = voices;
            public Enumerator GetEnumerator() => new Enumerator(m_Voices);

            public ref struct Enumerator
            {
                readonly Voice* m_Voices;
                int m_Index;

                public Enumerator(Voice* voices)
                {
                    m_Voices = voices;
                    m_Index = -1;
                }

                public bool MoveNext()
                {
                    for (m_Index++; m_Index < MaxVoices; m_Index++)
                        if (m_Voices[m_Index].active) return true;
                    return false;
                }

                public Voice Current => m_Voices[m_Index];
            }
        }

        // Read-only snapshot of the MIDI note a slot is playing, or -1 if inactive.
        public int NoteAt(int slot)
        {
            if (slot < 0 || slot >= MaxVoices) return -1;
            var v = Voices();
            return v[slot].active ? v[slot].note : -1;
        }

        // Where a note lands: a free slot first; else a voice already playing this note —
        // replucking it re-excites that string and keeps every other note ringing (dropping the
        // hit instead starves a repeating note stream once every lease is held: with a full
        // allocator the only candidates are steals, and a periodic walk keeps aiming at the one
        // voice that already holds the note); else the oldest voice.
        static int FindSlot(Voice* v, int note)
        {
            for (var i = 0; i < MaxVoices; i++)
                if (!v[i].active) return i;

            var same = -1;
            var sameAge = ulong.MaxValue;
            var oldest = 0;
            var oldestAge = ulong.MaxValue;
            for (var i = 0; i < MaxVoices; i++)
            {
                if (v[i].age < oldestAge) { oldestAge = v[i].age; oldest = i; }
                if (v[i].note == note && v[i].age < sameAge) { sameAge = v[i].age; same = i; }
            }
            return same >= 0 ? same : oldest;
        }
    }
}
