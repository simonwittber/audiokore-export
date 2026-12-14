using Unity.Mathematics;

namespace Dffrnt.AudioKore.Space
{
    public unsafe partial struct SpaceVoice
    {
        public struct Telemetry
        {
            public int grainCount;
            public int droppedNotes;
            public int heldNotes;
            public long grainUpdates;
            public int peakGrains;
            // The live (LFO-swept) pan (-1..1) of the voice's output, paired with the params' pan
            // field by the generated TryLive resolver (the pan slider's live marker).
            public float pan;
            // The live (LFO-swept) start position (0..1 of the source) the voice's new grains take,
            // paired with the params' position field the same way (the position slider's marker).
            public float position;
            // The live (LFO-swept) cutoff (Hz) of the voice's filter, paired with the params' cutoff
            // field the same way (the cutoff slider's marker and swing band).
            public float cutoff;
            // The span of source positions (0..1) the sounding grains are reading from, for the waveform's scrub band: x = min, y = max.
            public float3 grainSpan;
        }
    }
}
