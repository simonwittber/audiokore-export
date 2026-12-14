using Unity.Collections;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Sources
{
    public struct SampleSource
    {
        NativeArray<float> m_SlotA;
        NativeArray<float> m_SlotB;
        int m_LengthA;
        int m_LengthB;
        int m_ActiveSlot;

        public SampleSource(NativeArray<float> slotA, NativeArray<float> slotB, int activeSlot, int length)
        {
            m_SlotA = slotA;
            m_SlotB = slotB;
            m_ActiveSlot = activeSlot == 0 ? 0 : 1;
            m_LengthA = m_ActiveSlot == 0 ? length : 0;
            m_LengthB = m_ActiveSlot == 0 ? 0 : length;
        }

        NativeArray<float> Active => m_ActiveSlot == 0 ? m_SlotA : m_SlotB;

        public NativeArray<float> ActiveBuffer => Active;

        public int Length => m_ActiveSlot == 0 ? m_LengthA : m_LengthB;

        public bool IsCreated => Active.IsCreated && Length > 0;

        public void ApplySwap(TableSwap swap)
        {
            if (swap.slot == 0) m_LengthA = swap.length;
            else m_LengthB = swap.length;

            m_ActiveSlot = swap.slot == 0 ? 0 : 1;
        }

        public float Read(float position)
        {
            var buffer = Active;
            var length = Length;

            if (!buffer.IsCreated || length <= 0) return 0f;

            position -= math.floor(position / length) * length;
            if (position >= length || position < 0f) position = 0f;

            var floored = (int)math.floor(position);
            var fraction = position - floored;
            var next = floored + 1 < length ? floored + 1 : 0;

            return math.lerp(buffer[floored], buffer[next], fraction);
        }
    }
}
