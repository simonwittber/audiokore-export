using Dffrnt.AudioKore.Dsp;
using Unity.Mathematics;

namespace Dffrnt.AudioKore
{
    // The waveform a swept value's LFO can take. Random is a smooth random walk: white noise
    // through a one-pole filter whose speed follows the rate.
    public enum SpaceLfoType : byte
    {
        Sin,
        Tri,
        Saw,
        Square,
        Random,
        // A sine boosted 1.5x and hard-clipped to +-1: the tops flatten into a shoulder between
        // the sine's glide and a square's hold at each extreme. (Appended last: the values are
        // serialized in presets and must not move.)
        Clipped,
        // Like Square, but the high/low split is set by the sweep's pulseWidth instead of fixed
        // at 50/50. (Appended last: the values are serialized in presets and must not move.)
        Pulse
    }

    // One LFO-swept value: the base value, how far the LFO swings it (depth), how fast (rate) and
    // with which waveform (type). One field per LFO route, so a point's pan, position and cutoff
    // are each a single declaration — and the settings UI draws each as one unit.
    //
    // The unit's internal layout comes from these fields' attributes, read by the card builder's
    // SweepRow with the same semantics as the card walk: [Row] on an inner field starts a new line
    // (an optional caption leads it), [Label] captions the control inline, [Tooltip] shows on
    // hover. The value's range and log-ness are per use, so they ride on the field's [Modulated]
    // attribute (passed from the engine's own consts) — DSP truth, not layout — and the value
    // always leads the unit's first line. The rate's range is universal.
    [System.Serializable]
    public struct Sweep
    {
        public const float MinRate = 0.0001f;
        public const float MaxRate = 4f;

        public float value;

        // [Row] starts the LFO's controls on a line of their own, under the value.
        [Row]
        [Label("D")]
        [UnityEngine.Tooltip("How far the LFO swings the value.")]
        public float depth;
        [Label("⏱")]
        [UnityEngine.Tooltip("The LFO rate, in cycles per second.")]
        public float rate;
        [UnityEngine.Tooltip("The LFO waveform.")]
        public SpaceLfoType type;

        // Pulse only: the fraction of each cycle spent high (0.5 = the same as Square). The
        // waveform ignores it; a stale asset that predates the field reads zero, which the
        // evaluation floors — it only matters once Pulse is picked.
        [UnityEngine.Range(0.01f, 0.99f)]
        [UnityEngine.Tooltip("Pulse only: the fraction of each cycle spent high.")]
        public float pulseWidth;

        // Floats blend; the waveform snaps to 'b'.
        public static Sweep Lerp(in Sweep a, in Sweep b, float k) => new Sweep
        {
            value = math.lerp(a.value, b.value, k),
            depth = math.lerp(a.depth, b.depth, k),
            rate = math.lerp(a.rate, b.rate, k),
            type = b.type,
            pulseWidth = math.lerp(a.pulseWidth, b.pulseWidth, k)
        };

        // A bare float stands in for a flat sweep: the value, no LFO. Lets a plain scalar (a
        // tempo, a grain count's frequency) occupy a swept field wherever no modulation is wanted.
        public static implicit operator Sweep(float value) => new Sweep
        {
            value = value,
            rate = 1f,
            type = SpaceLfoType.Sin,
            pulseWidth = 0.5f
        };
    }
}
