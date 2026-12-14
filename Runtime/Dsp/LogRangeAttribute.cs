using UnityEngine;

namespace Dffrnt.AudioKore
{
    // Draws a float field as a logarithmic slider between min and max. Use for
    // perceptually-log parameters like frequency (cutoff, EQ bands) where a linear
    // slider wastes most of its travel on the low end.
    public class LogRangeAttribute : PropertyAttribute
    {
        public readonly float min;
        public readonly float max;

        public LogRangeAttribute(float min, float max)
        {
            this.min = Mathf.Max(1e-4f, min);
            this.max = Mathf.Max(this.min + 1e-4f, max);
        }
    }
}
