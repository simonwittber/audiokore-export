using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Generation;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Space
{
    public unsafe partial struct PadEngine
    {
        [System.Serializable]
        public partial struct Params
        {
            public const float MinCutoff = 40f;
            public const float MaxCutoff = 20000f;
            public const float MinQ = 0.05f;
            public const float MaxQ = 20f;

            public bool bypass;
            [UnityEngine.Tooltip("Solo: this engine's raw output alone feeds the limiter and crossover — skipping the A/B blend, the arp duck and the voice echo/distortion — and every other layer falls silent.")]
            public bool solo;
            [UnityEngine.Tooltip("Fade: this engine fades in or out over the instrument's fade length (in beats, set on the instrument card) instead of switching. The card's F button lights while the engine is faded out.")]
            public bool fade;
            [Row]
            [UnityEngine.Tooltip("The engine's own chord: what the tables bake when the chord LFO is bypassed, resting, or all empty. An empty chord bakes silence. Every chord change re-bakes both tables (a short stall, by design).")]
            public Notes.Chord chord;
            [Row]
            [UnityEngine.Tooltip("Steps through up to eight chords, dwelling on each for its dwell steps. Every chord it picks is baked whole into the new voice's wavetables.")]
            public ChordLfo.Params chordLfo;
            [Row]
            [UnityEngine.Tooltip("The chord transitions' shape: every chord change releases the old chord's voices and attacks a new one, so the chords move smoothly between each other. Each voice holds at the sustain until the next change releases it.")]
            public Adsr.Params envelope;
            [Row]
            [Label("📊"), LabelWidth(18)]
            [UnityEngine.Range(MinTableSize, MaxTableSize)]
            [UnityEngine.Tooltip("The wavetables' loop length in samples, snapped down to a power of two (both tones share it). Longer loops resolve the chord's lowest notes more cleanly and take longer to bake.")]
            public int tableSize;
            [Row]
            public PadTone toneA;
            public PadTone toneB;
            [Row]
            [Modulated(ModKind.Span, 0f, 1f, false, 1f)]
            [Telemetry]
            [UnityEngine.Tooltip("The blend of the two waves: 0 = tone A only, 1 = tone B only — swept by its LFO (equal-power, so the loudness holds through the morph).")]
            [Label("☯"), LabelWidth(18)]
            public Sweep crossfade;
            [Row]
            [Label("♪"), LabelWidth(18)]
            [UnityEngine.Range(-MaxTranspose, MaxTranspose)]
            [UnityEngine.Tooltip("The semitones the baked chord's playback is shifted by (the tables themselves always bake the chord at its true pitches).")]
            public int transpose;
            [Row, HorizontalLine(padding: 5f)]
            [Label("🌫"), LabelWidth(18)]
            [UnityEngine.Tooltip("The type of the engine's filter: low-pass, high-pass, band-pass or notch.")]
            public FilterMode mode;
            [Label("Q")]
            [UnityEngine.Range(MinQ, MaxQ)]
            [UnityEngine.Tooltip("The resonance of the engine's filter.")]
            public float resonanceQ;
            [Row]
            [Label("🎚"), LabelWidth(18)]
            [Modulated(ModKind.Octaves, MinCutoff, MaxCutoff, true, SpaceEngine.MaxCutoffLfoOctaves)]
            [UnityEngine.Tooltip("The cutoff of the engine's filter (Hz), swept by its cutoff LFO.")]
            [Telemetry]
            public Sweep cutoff;
            [Row, HorizontalLine(padding: 5f)]
            [Label("⚖"), LabelWidth(18)]
            [Modulated(ModKind.Absolute, -1f, 1f, false, 1f)]
            [UnityEngine.Tooltip("The pan of the engine's output (-1 left .. +1 right, 0 centre), swept by its pan LFO.")]
            [Telemetry]
            public Sweep pan;
            [Row]
            [Label("🔊"), LabelWidth(18)]
            [UnityEngine.Range(0f, 1f)]
            [UnityEngine.Tooltip("The engine's level.")]
            public float amplitude;

            public static Params Default => new Params
            {
                chordLfo = ChordLfo.Params.Default,
                envelope = new Adsr.Params
                {
                    attackSeconds = 0.8f,
                    decaySeconds = 0.5f,
                    sustainLevel = 0.85f,
                    releaseSeconds = 1.5f,
                    curve = 0.5f
                },
                tableSize = MaxTableSize,
                toneA = PadTone.Default,
                toneB = PadTone.Default,
                crossfade = new Sweep { value = 0.5f, rate = 0.1f, type = SpaceLfoType.Sin },
                mode = FilterMode.Lowpass,
                resonanceQ = 0.707f,
                cutoff = new Sweep { value = 8000f, rate = 1f, type = SpaceLfoType.Sin },
                pan = new Sweep { depth = 0f, rate = 0.1f, type = SpaceLfoType.Sin },
                amplitude = 0.8f
            };
        }
    }
}
