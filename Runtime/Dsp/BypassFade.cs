using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Reusable click-free bypass for DSP nodes. Holds a smoothed wet/dry mix that
    // glides toward the target when bypass toggles, so enabling/disabling a node
    // never produces a step discontinuity (click).
    //
    // Usage inside a node's Process:
    //   var target = p.bypass ? 0f : 1f;
    //   if (m_Fade.CanSkip(target)) { outL = inL; outR = inR; return; }  // fully bypassed
    //   ... compute wet outputs ...
    //   var mix = m_Fade.Next(target);
    //   outL = math.lerp(inL, wetL, mix);
    //   outR = math.lerp(inR, wetR, mix);
    //
    // CanSkip lets a fully-bypassed node skip all DSP in the common steady state, so
    // bypass actually saves CPU rather than just muting.
    public struct BypassFade
    {
        float m_Mix;        // current wet/dry, 0 = dry (bypassed), 1 = wet (active)
        float m_Coeff;      // one-pole glide coefficient
        bool m_Init;

        // Initialise for a given fade time. ~15ms is fast but click-free.
        public void Configure(float sampleRate, float fadeMs = 15f)
        {
            m_Coeff = 1f - math.exp(-1f / (math.max(0.1f, fadeMs) * 0.001f * math.max(1f, sampleRate)));
            if (!m_Init)
            {
                // Start fully active so a node that is never bypassed behaves normally
                // from the first sample.
                m_Mix = 1f;
                m_Init = true;
            }
        }

        // True when the node is fully dry AND the target is dry, i.e. it is safe to skip
        // all wet processing this sample (steady-state bypass). Snaps the last sliver to
        // exactly 0 so the skip actually engages.
        public bool CanSkip(float target)
        {
            if (target <= 0f && m_Mix <= 1e-4f)
            {
                m_Mix = 0f;
                return true;
            }
            return false;
        }

        // Advance the mix one sample toward target and return it.
        public float Next(float target)
        {
            m_Mix += (target - m_Mix) * m_Coeff;
            return m_Mix;
        }

        // Jump straight to 'target' with no glide, e.g. so a node built bypassed starts silent instead of fading out.
        public void Snap(float target) => m_Mix = math.saturate(target);

        public float Mix => m_Mix;
    }
}
