using Dffrnt.AudioKore.Dsp;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Space
{
    public unsafe partial struct SpaceEngine
    {
        [System.Serializable]
        
        public partial struct Params
        {

            public bool bypass;
            [Label("🚪"), LabelWidth(18)]
            [UnityEngine.Tooltip("A closed gate starts no new grains (sounding grains play out).")]
            public bool gateClosed; // a closed gate starts no new grains (sounding grains play out)
            [UnityEngine.Tooltip("Solo: this engine's raw output alone feeds the limiter and crossover — skipping the A/B blend, the arp duck and the voice echo/distortion — and every other layer falls silent.")]
            public bool solo;
            [UnityEngine.Tooltip("Fade: this engine fades in or out over the instrument's fade length (in beats, set on the instrument card) instead of switching. The card's F button lights while the engine is faded out.")]
            public bool fade;
            [Row]
            [Label("🥞"), LabelWidth(18)]
            [UnityEngine.Tooltip("How many grains sound from each enabled point at once (the mean). The spawn rate is derived from it — one grain per point per length/speed milliseconds — so pitch (speed) and tempo change the grains' pitch and length, never the cloud's density.")]
            [LogRange(MinOverlap, MaxOverlap)]
            public float overlap; // the mean number of grains sounding from each point
            
            [Label("📏"), LabelWidth(18)]
            [UnityEngine.Tooltip("The centre of the grain length range (ms).")]
            [LogRange(MinLengthMs, MaxLengthMs)] 
            public float lengthMs; // centre of the grain length range
            
            [Label("🎲"), LabelWidth(18)]
            [UnityEngine.Tooltip("Each grain's length is within +/- this many octaves of the centre.")]
            [UnityEngine.Range(0f, MaxLengthSpreadOctaves)] 
            public float lengthSpreadOctaves; // each grain's length is within +/- this many octaves
            

            [Row]
            [Label("⚡"), LabelWidth(18)]
            [UnityEngine.Tooltip("The base pitch of the grains (0.25x .. 2x).")]
            [UnityEngine.Range(MinSpeed, MaxSpeed)] 
            public float speed; // base pitch, 0.25x .. 2x
            [Row]
            [Label("⬇"), LabelWidth(18)]
            [UnityEngine.Tooltip("The chance a grain drops to a quarter of the speed.")]
            [UnityEngine.Range(0f, 1f)] 
            public float sub; // chance a grain drops to 0.25x the current speed
            [Label("💪"), LabelWidth(18)]
            [UnityEngine.Tooltip("The chance a grain is shifted a whole octave (0.5x / 2x).")]
            [UnityEngine.Range(0f, 1f)] 
            public float thicken; // chance a grain is shifted a whole octave (0.5x / 2x)
            [Row]
            [Label("🛸"), LabelWidth(18)]
            [UnityEngine.Tooltip("How fast sounding grains glide to a changed chord's notes (ms). A change retargets the whole cloud at once, so the chord moves as one instead of rippling in grain by grain. 0 snaps.")]
            [UnityEngine.Range(0f, 250f)] 
            public float glideMs; // the pitch glide's time to a changed chord's notes

        
            [Row]
            [Label("🤪"), LabelWidth(18)]
            [UnityEngine.Tooltip("The jitter of the grain start position around its point (ms).")]
            [UnityEngine.Range(0f, MaxJitterMs)]
            public float jitterMs; // the grain start position's jitter around its point
            [Label("◀"), LabelWidth(18)]
            [UnityEngine.Tooltip("The chance a grain plays its window backwards.")]
            [UnityEngine.Range(0f, 1f)] 
            public float reverseProbability;
            [Label("🌊"), LabelWidth(18)]
            [UnityEngine.Tooltip("The grain window shape: staccato (-1) .. legato (+1).")]
            [UnityEngine.Range(-1f, 1f)] 
            public float windowShape; // staccato (-1) .. legato (+1)
            [Row]
            [Label("🔊"), LabelWidth(18)]
            [UnityEngine.Tooltip("The centre of the grain level range.")]
            [UnityEngine.Range(0f, 1f)] 
            public float amplitude; // centre of the grain level range
            [Label("🎲"), LabelWidth(18)]
            [UnityEngine.Tooltip("Each grain's level is within +/- this many dB of the centre.")]
            [UnityEngine.Range(0f, MaxLevelSpreadDb)] 
            public float amplitudeSpreadDb; // each grain's level is within +/- this many dB
            [Row]
            public Notes.Chord chord;
            [Row]
            [UnityEngine.Tooltip("Steps through up to eight chords, dwelling on each for its dwell steps.")]
            public ChordLfo.Params chordLfo;
            [Row]
            public Points points;

            [VectorPad]
            [Modulated(ModKind.Span, 0f, 1f, false, 1f)]
            [Telemetry]
            [Label("X"), LabelWidth(18)]
            [UnityEngine.Tooltip("The vector mixer: its position crossfades the four points (1 bottom-left, 2 bottom-right, 3 top-left, 4 top-right). Every enabled point keeps spawning at its overlap — the pad only mixes them, so the cloud's size never changes. The X LFO sweeps around the pad's place.")]
            public Sweep vectorX;
            [Modulated(ModKind.Span, 0f, 1f, false, 1f)]
            [Telemetry]
            [Label("Y"), LabelWidth(18)]
            [UnityEngine.Tooltip("The vector mixer's vertical axis: dragged with vectorX on the pad, swept by its own LFO around the pad's place.")]
            public Sweep vectorY; // the vector mixer's vertical axis (dragged with vectorX on the pad)


            public static Params Default => new Params
            {
                overlap = 4f,
                lengthMs = 120f,
                lengthSpreadOctaves = 0f,
                speed = 1f,
                sub = 0f,
                thicken = 0f,
                glideMs = 50f,
                jitterMs = 50f,
                reverseProbability = 0f,
                windowShape = 0f,
                amplitude = 0.8f,
                amplitudeSpreadDb = 0f,
                chordLfo = ChordLfo.Params.Default,
                points = Points.Default,
                vectorX = 0.5f,
                vectorY = 0.5f
            };


        }
    }
}
