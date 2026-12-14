using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    public enum AdsrStage : byte
    {
        Idle,
        Attack,
        Decay,
        Sustain,
        Release
    }

    // Classic linear/exponential ADSR gain envelope.
    //
    // Gate the envelope on with NoteOn()/Gate(true) and off with NoteOff()/Gate(false).
    // Attack/Decay/Release are times in seconds; Sustain is a level in [0, 1].
    // Curve shapes the segments: 0 is linear, 1 is strongly exponential (analog-ish),
    // giving snappy attacks and natural-sounding decays/releases.
    public partial struct Adsr : IDspNode
    {
        // The release segment's floor: below this a release is a one-sample cut from
        // wherever the envelope stood (a click at every gate close), so a zero-length
        // release plays at this instead. Tight, inaudible as a ramp, never a cut.
        public const float MinReleaseSeconds = 0.004f;

        [System.Serializable]
        public partial struct Params
        {
            [Row]
            [Label("A"), LabelWidth(24), UnityEngine.Range(0f, 1f)] public float attackSeconds;
            [Label("D"), LabelWidth(24), UnityEngine.Range(0f, 1f)] public float decaySeconds;
            [Label("S"), LabelWidth(24), UnityEngine.Range(0f, 1f)] public float sustainLevel;
            [Label("R"), LabelWidth(24), UnityEngine.Range(0f, 8f)] public float releaseSeconds;
            [Label("📈"), LabelWidth(18), UnityEngine.Range(0f, 1f)] public float curve;

            public static Params Default => new Params
            {
                attackSeconds = 0.01f,
                decaySeconds = 0.1f,
                sustainLevel = 0.7f,
                releaseSeconds = 0.2f,
                curve = 0.5f
            };

        }

        public Params p;

        AdsrStage stage;
        float value;        // current envelope output in [0, 1]
        float releaseFrom;  // level captured when release began

        float sampleRate;

        public Adsr(float sampleRate, Params p)
        {
            this = default;
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;
            stage = AdsrStage.Idle;
            value = 0f;
            releaseFrom = 0f;
        }

        public AdsrStage Stage => stage;
        public float Value => value;
        public bool IsActive => stage != AdsrStage.Idle;

        public void NoteOn() => Gate(true);
        public void NoteOff() => Gate(false);

        public void Gate(bool on)
        {
            if (on)
            {
                stage = AdsrStage.Attack;
            }
            else if (stage != AdsrStage.Idle)
            {
                releaseFrom = value;
                stage = AdsrStage.Release;
            }
        }

        // Immediately silence and reset the envelope, e.g. when stealing a voice.
        public void Reset()
        {
            stage = AdsrStage.Idle;
            value = 0f;
            releaseFrom = 0f;
        }

        public float Next()
        {
            switch (stage)
            {
                case AdsrStage.Attack:
                {
                    var step = Rate(p.attackSeconds);
                    value += step;
                    if (step <= 0f || value >= 1f)
                    {
                        value = 1f;
                        stage = AdsrStage.Decay;
                    }
                    break;
                }
                case AdsrStage.Decay:
                {
                    var sustain = math.saturate(p.sustainLevel);
                    var step = Rate(p.decaySeconds);
                    value -= step;
                    if (step <= 0f || value <= sustain)
                    {
                        value = sustain;
                        stage = AdsrStage.Sustain;
                    }
                    break;
                }
                case AdsrStage.Sustain:
                {
                    value = math.saturate(p.sustainLevel);
                    break;
                }
                case AdsrStage.Release:
                {
                    // A zero-length release would cut from the current level to zero in
                    // one sample — a click at every gate close (SampleSlicer's cut fade
                    // is the same ~4 ms insurance). Floor it: the slider's 0 stays
                    // "tightest possible", never a cut.
                    var step = Rate(math.max(p.releaseSeconds, MinReleaseSeconds));
                    value -= step;
                    if (step <= 0f || value <= 0f)
                    {
                        value = 0f;
                        stage = AdsrStage.Idle;
                    }
                    break;
                }
                default:
                    value = 0f;
                    break;
            }

            return Shape(value);
        }

        // Per-segment linear increment. A zero-length segment returns 0, which the
        // callers treat as "jump to the end of this stage immediately".
        float Rate(float seconds)
        {
            if (seconds <= 0f) return 0f;
            return 1f / (seconds * sampleRate);
        }

        // Optional exponential shaping of the linear ramp. curve 0 leaves it linear.
        float Shape(float linear)
        {
            if (p.curve <= 0f) return linear;
            var exponent = math.lerp(1f, 3f, math.saturate(p.curve));
            return math.pow(math.saturate(linear), exponent);
        }
    }
}
