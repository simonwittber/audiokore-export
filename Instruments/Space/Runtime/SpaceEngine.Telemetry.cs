using Unity.Mathematics;

namespace Dffrnt.AudioKore.Space
{
    public unsafe partial struct SpaceEngine
    {
        public struct Telemetry
        {
            public int grainCount;
            public int droppedSpawns;
            public long grainUpdates;
            public int peakGrains;
            // The span of source positions (0..1) the sounding grains are reading from, for the waveform's scrub band: x = min, y = max.
            public float3 grainSpan;
            // The vector pad's live (LFO-swept) position (0..1 per axis), paired with the params'
            // vectorX/vectorY fields by the generated TryLive resolver — the pad's marker and the
            // axes' sliders' live markers read them here.
            public float vectorX;
            public float vectorY;
            // Per-point live values, mirroring the params tree field-for-field: the generated
            // TryLive resolver pairs them with the params by path, and the settings sliders'
            // modulation markers read them through it.
            public PointsTelemetry points;

            // The chord LFO's playing slot, 0-based (-1 when none: bypassed, resting, or every
            // slot empty) — the card's chord grid highlights this cell while it plays.
            public int chordSlot;
        }

        // The per-point telemetry, shaped like the params' Points (p0/p1/p2/p3).
        public struct PointsTelemetry
        {
            public PointTelemetry p0;
            public PointTelemetry p1;
            public PointTelemetry p2;
            public PointTelemetry p3;
        }

        // One spawn point's live values, named after the params fields they sweep (the Sweep
        // structs collapse to one live number each): position the LFO-swept start (0..1 of the
        // source), cutoff the LFO-swept cutoff (Hz), pan the LFO-swept pan (-1..1).
        public struct PointTelemetry
        {
            public float position;
            public float cutoff;
            public float pan;
        }
    }
}
