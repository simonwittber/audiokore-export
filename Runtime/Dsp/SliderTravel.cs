using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Applies a modulation offset measured in "slider travel": 0.2 moves a value by 20% of its slider's range.
    // This lets one LFO depth mean the same thing for any target (clip position, delay time, filter cutoff, ...).
    // The result is clamped to the slider's limits.
    public static class SliderTravel
    {
        // For a linear slider ([Range]).
        public static float Offset(float value, float travel, float min, float max)
            => math.clamp(value + travel * (max - min), min, max);

        // For a logarithmic slider ([LogRange]): the offset is applied in log space, so it sounds even at any setting.
        // min must be above 0.
        public static float OffsetLog(float value, float travel, float min, float max)
        {
            var logMin = math.log(min);
            var logMax = math.log(max);
            var logValue = math.log(math.clamp(value, min, max));
            return math.exp(math.clamp(logValue + travel * (logMax - logMin), logMin, logMax));
        }

        // The same as Offset, but with no travel the value is returned untouched, so an unrouted target changes nothing.
        public static float Modulate(float value, float travel, float min, float max)
            => travel == 0f ? value : Offset(value, travel, min, max);

        // The same as OffsetLog, but with no travel the value is returned untouched.
        public static float ModulateLog(float value, float travel, float min, float max)
            => travel == 0f ? value : OffsetLog(value, travel, min, max);
    }
}
