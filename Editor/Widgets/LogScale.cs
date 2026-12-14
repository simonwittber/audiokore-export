using UnityEngine;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // The log mapping of a logarithmic slider between min and max, with the position in 0..1.
    // A small floor on the log-space minimum means a zero minimum can't give -inf or NaN, so an exact 0 sits at position 0.
    // Every log slider and readout uses this, so they all place a value the same way.
    public readonly struct LogScale
    {
        public const float Floor = 1e-4f;

        readonly float m_Min;
        readonly float m_Max;
        readonly float m_LogMin;
        readonly float m_LogMax;

        public LogScale(float min, float max)
        {
            m_Min = min;
            m_Max = max;
            m_LogMin = Mathf.Log(Mathf.Max(min, Floor));
            m_LogMax = Mathf.Log(max);
        }

        // The scale's real-unit limits (what the slider's [LogRange] declared).
        public float min => m_Min;
        public float max => m_Max;

        // The slider position (0..1) of a value. Values outside min..max are clamped first.
        public float ToNormal(float value) =>
            Mathf.InverseLerp(m_LogMin, m_LogMax, Mathf.Log(Mathf.Max(Floor, Mathf.Clamp(value, m_Min, m_Max))));

        // The value at a slider position (0..1). Positions outside 0..1 are clamped first.
        public float FromNormal(float position) => Mathf.Exp(Mathf.Lerp(m_LogMin, m_LogMax, Mathf.Clamp01(position)));
    }
}
