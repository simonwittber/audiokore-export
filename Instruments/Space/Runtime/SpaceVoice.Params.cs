using Dffrnt.AudioKore.Dsp;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Space
{
    public unsafe partial struct SpaceVoice
    {
        [System.Serializable]
        public partial struct Params
        {
            public const float MinSpeed = 0.25f;
            public const float MaxSpeed = 2f;
            public const float MinCutoff = 40f;
            public const float MaxCutoff = 20000f;
            public const float MinQ = 0.05f;
            public const float MaxQ = 20f;
            public const float MinLengthScale = 0.1f;
            public const float MaxLengthScale = 4f;

            public bool bypass;
            [UnityEngine.Tooltip("Solo: this voice's raw output alone feeds the limiter and crossover — skipping the echo and distortion — and every other layer falls silent.")]
            public bool solo;
            [UnityEngine.Tooltip("Fade: this voice fades in or out over the instrument's fade length (in beats, set on the instrument card) instead of switching. The card's F button lights while the voice is faded out.")]
            public bool fade;
            [Row]
            [Label("♪"), LabelWidth(18)]
            [UnityEngine.Range(-24, 24)]
            [UnityEngine.Tooltip("The semitones this voice shifts every note it plays by (on top of the arp's own transpose), clamped to the MIDI range.")]
            public int transpose;
            [Row]
            [Label("📍"), LabelWidth(18), HorizontalLine(padding:5)]
            [Modulated(ModKind.Span, 0f, 1f, false, 1f)]
            [UnityEngine.Tooltip("The voice's place on the source timeline (0..1), swept by its position LFO (the depth is the total span; half reaches each side). Its grains start here.")]
            [Telemetry]
            public Sweep position;
            [Row, HorizontalLine(padding:5)]
            [Label("🌫"), LabelWidth(18)]
            [UnityEngine.Tooltip("The type of the voice's filter: low-pass, high-pass, band-pass or notch.")]
            public FilterMode mode;
            [Label("Q")]
            [UnityEngine.Range(MinQ, MaxQ)]
            [UnityEngine.Tooltip("The resonance of the voice's filter.")]
            public float resonanceQ;
            [Label("🎵")]
            [UnityEngine.Tooltip("The note the arpeggiator is playing adds its frequency — scaled by the base speed — to the voice's cutoff instead of replacing it, so higher notes sound brighter.")]
            public bool cutoffFromNote;
            [Row]
            [Label("🎚"), LabelWidth(18)]
            [Modulated(ModKind.Octaves, MinCutoff, MaxCutoff, true, SpaceEngine.MaxCutoffLfoOctaves)]
            [UnityEngine.Tooltip("The cutoff of the voice's grains (Hz), swept by its cutoff LFO. The playing note is added to it when '🎵' is on.")]
            [Telemetry]
            public Sweep cutoff;
            [Row, HorizontalLine(padding:5)]
            [Label("⚡"), LabelWidth(18)]
            [UnityEngine.Tooltip("The base pitch of the grains (0.25x .. 2x); each note's pitch scales it by its interval from C4.")]
            [UnityEngine.Range(MinSpeed, MaxSpeed)]
            public float speed;
            [Row]
            [Label("📏"), LabelWidth(18)]
            [UnityEngine.Tooltip("How long each grain lasts: a plain note is one grain stretched by this; an arp note tiles its gate with grains this long — the note still starts and stops where the pattern's bar does.")]
            [ShowField]
            [UnityEngine.Range(MinLengthScale, MaxLengthScale)]
            public float lengthScale;
            [Row]
            [Label("◀"), LabelWidth(18)]
            [UnityEngine.Tooltip("The chance a grain plays its window backwards.")]
            [UnityEngine.Range(0f, 1f)]
            public float reverseProbability;
            [Label("🌊"), LabelWidth(18)]
            [UnityEngine.Tooltip("The grain window shape: staccato (-1) .. legato (+1).")]
            [UnityEngine.Range(-1f, 1f)]
            public float windowShape;
            [Row, HorizontalLine(padding:5)]
            [Label("⚖"), LabelWidth(18)]
            [Modulated(ModKind.Absolute, -1f, 1f, false, 1f)]
            [UnityEngine.Tooltip("The pan of the voice's output (-1 left .. +1 right, 0 centre), swept by its pan LFO.")]
            [Telemetry]
            public Sweep pan;
            
            [Row]
            [Label("🔊"), LabelWidth(18)]
            [UnityEngine.Tooltip("The level the voice's grains are played at (each note's velocity scales it).")]
            [UnityEngine.Range(0f, 1f)]
            public float amplitude;

            public static Params Default => new Params
            {
                position = new Sweep { value = 0.5f, rate = 1f, type = SpaceLfoType.Sin },
                resonanceQ = 0.707f,
                cutoff = new Sweep { value = 8000f, rate = 1f, type = SpaceLfoType.Sin },
                speed = 1f,
                lengthScale = 1f,
                reverseProbability = 0f,
                windowShape = 0f,
                pan = new Sweep { depth = 0f, rate = 0.1f, type = SpaceLfoType.Sin },
                amplitude = 0.8f
            };

        }
    }
}
