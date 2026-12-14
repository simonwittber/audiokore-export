using Dffrnt.AudioKore.Dsp;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Space
{
    public unsafe partial struct SpaceEngine
    {
        // The part of a chord's notes a spawn point plays its grains at (their pitch).
        public enum SpaceNoteMode : byte
        {
            Whole,  // all of the chord, round-robin through its notes
            None,   // no chord: grains at the base speed
            Bottom, // only the chord's lowest note
            Top     // only the chord's highest note
        }

        // Which of the chord's notes a spawn point's cutoff tracks — independent of what it plays
        // (noteMode): a point can follow the chord's highest note with its filter while its grains
        // play no chord at all.
        public enum SpaceAutoCutoffMode : byte
        {
            None,    // the cutoff slider alone sets the cutoff
            Highest, // the chord's highest note is added to the cutoff slider
            Lowest   // the chord's lowest note is added to the cutoff slider
        }

        // One spawn point: where its grains start (position) and how they sound (cutoff / resonance / auto pan).
        [System.Serializable]
        public struct Point
        {
            public const float MinQ = 0.05f;
            public const float MaxQ = 20f;
            public const float MinCutoff = 40f;
            public const float MaxCutoff = 20000f;
            // The speed slider's span: eight octaves, wide enough that tuning the point to a
            // chosen C note (the ♪ button measures the source where the grains read and sets
            // the speed from it) usually fits without clamping.
            public const float MinSpeed = 0.0625f;
            public const float MaxSpeed = 8f;

            [Header]
            [CardSwitch(false)]
            [UnityEngine.Tooltip("When off, this point starts no grains (the point's card hides).")]
            public bool enabled;
            [Header]
            [UnityEngine.Tooltip("Which of the chord's notes this point's grains play (their pitch): the whole chord (round-robin), none, the bottom note, or the top note. Independent of 'Auto cutoff' — None here with an Auto cutoff mode still tracks the chord with the filter, without shifting pitch.")]
            public SpaceNoteMode noteMode;
            [Header]
            [UnityEngine.Tooltip("The chord's highest (or lowest) note frequency is added on top of the cutoff slider's value — scaled by the base speed and the point's grain speed — without changing the grains' pitch. The cutoff LFO still sweeps around the sum.")]
            public SpaceAutoCutoffMode autoCutoffMode;

            [Row("🌫", "Filter")]
            [Label("☰"), LabelWidth(18)]
            [UnityEngine.Tooltip("The type of the point's filter: low-pass, high-pass, band-pass or notch.")]
            public FilterMode mode;
            [Label("Q")]
            [UnityEngine.Range(MinQ, MaxQ)]
            [UnityEngine.Tooltip("The resonance of the point's filter.")]
            public float resonanceQ;
            
            [Row]
            [Label("🎚"), LabelWidth(18)]
            [Modulated(ModKind.Octaves, MinCutoff, MaxCutoff, true, MaxCutoffLfoOctaves)]
            [UnityEngine.Tooltip("The cutoff of the grains this point starts (Hz), swept by its cutoff LFO. The chord's highest or lowest note is added on top when 'Auto cutoff' is not None.")]
            [Telemetry]
            public Sweep cutoff;
            

            [Row, HorizontalLine(padding: 3f)]
            [Label("⚖"), LabelWidth(18)]
            [Modulated(ModKind.Absolute, -1f, 1f, false, 1f)]
            [UnityEngine.Tooltip("The pan (-1 left .. +1 right) the point's grains oscillate around, swept by its pan LFO.")]
            [Telemetry]
            public Sweep pan;
            [HorizontalLine(padding: 3f)]
            [Row]
            [Label("📍"), LabelWidth(18)]
            [Modulated(ModKind.Span, 0f, 1f, false, 1f)]
            [UnityEngine.Tooltip("The point's place on the source timeline (0..1), swept by its position LFO (the depth is the total span; half reaches each side). Its grains start here.")]
            [Telemetry]
            public Sweep position;

            [UnityEngine.Tooltip("The speed multiplier of this point's grains (1 = the base speed). The ♪ button tunes the point: it measures the source's pitch where the grains are reading now and sets the speed so the point's material sounds as the chosen C note before the chord's transposition.")]
            [Row]
            [ShowField]
            [LogRange(MinSpeed, MaxSpeed)]
            public float speed;
            [Row]
            [UnityEngine.Range(0f, 1f)]
            [Label("👻"), LabelWidth(18)]
            [UnityEngine.Tooltip("The level of this point's continuous noise layer: the engine's shared noise stream added straight into the point's signal (before its pan and filter, so the cutoff shapes its brightness). One smooth hiss bed — no grain envelopes.")]
            public float noise;
            [Label("🔊"), LabelWidth(18)]
            [UnityEngine.Range(0f, 1f)]
            [UnityEngine.Tooltip("The level of this point's grains (the engine's 🔊 amplitude and its 🎲 spread sit on top of this).")]
            public float amplitude;

            public static Point Default => new Point
            {
                enabled = true,
                cutoff = new Sweep { value = 8000f, rate = 1f, type = SpaceLfoType.Sin },
                resonanceQ = 0.707f,
                pan = new Sweep { depth = 0.5f, rate = 0.03f, type = SpaceLfoType.Sin },
                position = new Sweep { value = 0.5f, rate = 1f, type = SpaceLfoType.Sin },
                speed = 1f,
                noise = 0f,
                amplitude = 1f
            };

            // Floats blend; the choices (enabled, note mode, auto cutoff) snap to 'b'.
            public static Point Lerp(in Point a, in Point b, float k)
            {
                var t = b;
                t.cutoff = Sweep.Lerp(a.cutoff, b.cutoff, k);
                t.resonanceQ = math.lerp(a.resonanceQ, b.resonanceQ, k);
                t.pan = Sweep.Lerp(a.pan, b.pan, k);
                t.position = Sweep.Lerp(a.position, b.position, k);
                t.speed = math.lerp(a.speed, b.speed, k);
                t.noise = math.lerp(a.noise, b.noise, k);
                t.amplitude = math.lerp(a.amplitude, b.amplitude, k);
                // The choices (enabled, note mode, auto cutoff) snap to 'b'.
                return t;
            }
        }
    }
}
