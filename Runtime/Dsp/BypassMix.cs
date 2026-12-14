using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Blends the bypass and mix of an effect with a wet/dry mix (Delay, Reverb, Chorus) so it fades in or out instead of
    // switching at the halfway point.
    // A bypassed side counts as mix 0 while blending; its stored mix is never changed.
    // The result stays on until its mix has faded to about zero, then becomes bypassed so the effect stops using CPU.
    public static class BypassMix
    {
        const float k_Silent = 1e-3f;

        // Returns the blended mix and sets 'bypass' for the result. Bypassed results keep b's stored mix for when it comes back on.
        public static float Lerp(bool aBypass, float aMix, bool bBypass, float bMix, float k, out bool bypass)
        {
            var mix = math.lerp(aBypass ? 0f : aMix, bBypass ? 0f : bMix, k);
            bypass = bBypass && mix < k_Silent;
            return bypass ? bMix : mix;
        }
    }
}
