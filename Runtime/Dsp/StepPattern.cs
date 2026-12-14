using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Sixteen steps, each with a level from 0 (off) to 255 (full).
    // The levels are packed one byte per step, eight steps to each long, so the pattern serializes like Chord does.
    // Each byte stores how far the step is cut (255 minus its level), so an empty pattern plays every step at full level.
    // Presets saved before the rhythm existed have empty data, so this keeps them playing every step.
    [System.Serializable]
    public struct StepPattern
    {
        public const int Steps = 16;
        const int k_StepsPerLong = 8;

        // First field, so the card's ON/OFF button finds it. A bypassed pattern outputs 0, so the routes it feeds do nothing.
        public bool bypass;

        public long low;   // steps 0 to 7, one cut byte each
        public long high;  // steps 8 to 15, one cut byte each

        // The grid the steps run on, with the same choices as the clock's subdivision.
        public Subdivision subdivision;

        // How far the whole output is turned down: 0 is full output, 1 is none, 2 is full output upside down.
        // Stored as a cut, like the steps, so presets saved before it existed keep full output.
        [UnityEngine.Range(0f, 2f)] public float fade;

        // The output scale the editor's Amount slider shows: 1 is full output, 0 is none, -1 is full output inverted.
        public float Amount => 1f - math.clamp(fade, 0f, 2f);

        // How long the output takes to slide from one step's level to the next, as a share of the step: 0 jumps, 1 slides across the whole step.
        // Zero is the stepped output presets had before it existed.
        [UnityEngine.Range(0f, 1f)] public float glide;

        // Every step at full level (no cuts stored), at full output, stepped, on sixteenth notes.
        public static StepPattern Default => new StepPattern { subdivision = Subdivision.Sixteenth };

        // The fade, the glide and every step's level slide. The grid and bypass snap to 'b'.
        // Levels are whole numbers, so a step that has not arrived moves at least one level each call and never passes its target.
        public static StepPattern Lerp(in StepPattern a, in StepPattern b, float k)
        {
            var t = b;
            t.fade = math.lerp(a.fade, b.fade, k);
            t.glide = math.lerp(a.glide, b.glide, k);

            for (var step = 0; step < Steps; step++)
            {
                var from = a.Value(step);
                var to = b.Value(step);
                if (from == to) continue;

                var moved = (to - from) * k;
                var change = moved > 0f ? (int)math.ceil(moved) : (int)math.floor(moved);
                t.SetValue(step, math.abs(change) >= math.abs(to - from) ? to : from + change);
            }
            return t;
        }

        // The level of a step, 0 (off) to 255 (full).
        public int Value(int step)
        {
            var index = step & (Steps - 1);
            var bits = index < k_StepsPerLong ? low : high;
            var cut = (int)((bits >> ((index & (k_StepsPerLong - 1)) * 8)) & 0xFF);
            return 255 - cut;
        }

        // The level of a step as 0..1.
        public float Level(int step) => Value(step) / 255f;

        // What the pattern sends to the modulation matrix: the step's level scaled by the amount (below 0 it runs the other way), or 0 when bypassed.
        public float Output(int step) => bypass ? 0f : Level(step) * Amount;

        // The same, part way from the previous step's level to this step's: 'progress' runs 0 (still at the previous level) to 1 (arrived).
        public float Output(int step, int previousStep, float progress) =>
            bypass ? 0f : math.lerp(Level(previousStep), Level(step), math.saturate(progress)) * Amount;

        // How far through its slide the output is, given the samples since the step began and the samples in a step.
        public float GlideProgress(int samplesIntoStep, double samplesPerStep)
        {
            var slide = math.clamp(glide, 0f, 1f) * samplesPerStep;
            // Written so a zero or not-a-number slide (no glide, or no tempo) counts as arrived.
            return !(slide > 0.0) ? 1f : (float)math.min(1.0, samplesIntoStep / slide);
        }

        // Sets the level of a step, clamped to 0..255. The other steps keep their levels.
        public void SetValue(int step, int value)
        {
            var index = step & (Steps - 1);
            var shift = (index & (k_StepsPerLong - 1)) * 8;
            var cleared = ~(0xFFL << shift);
            var bits = index < k_StepsPerLong ? low : high;
            var cut = 255 - math.clamp(value, 0, 255);
            bits = (bits & cleared) | ((long)cut << shift);

            if (index < k_StepsPerLong) low = bits;
            else high = bits;
        }
    }
}
