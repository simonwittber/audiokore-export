using Unity.Collections;

namespace Dffrnt.AudioKore.Sources
{
    public struct SwappableSource
    {
        NativeArray<float> m_SlotA;
        NativeArray<float> m_SlotB;
        int m_ActiveSlot;
        int m_Length;
        int m_Version;
        bool m_HasBaked;

        public int Length => m_Length;
        public bool IsCreated => m_SlotA.IsCreated && m_SlotB.IsCreated;

        public SampleSource AsSource() => new SampleSource(m_SlotA, m_SlotB, m_ActiveSlot, m_Length);

        public void Allocate(int length)
        {
            m_Length = length > 0 ? length : 1;

            if (!m_SlotA.IsCreated) m_SlotA = new NativeArray<float>(m_Length, Allocator.Persistent);
            if (!m_SlotB.IsCreated) m_SlotB = new NativeArray<float>(m_Length, Allocator.Persistent);
        }

        public TableSwap BakeInitial(SampleProducer producer, int sampleRate)
        {
            producer.Produce(m_SlotA, sampleRate);
            m_ActiveSlot = 0;
            m_Version = producer.VersionHash(sampleRate);
            m_HasBaked = true;

            return new TableSwap { slot = 0, length = m_Length };
        }

        public bool NeedsRebake(SampleProducer producer, int sampleRate, bool force)
        {
            if (!m_HasBaked || force) return true;
            return producer.VersionHash(sampleRate) != m_Version;
        }

        public bool CanRebake(SampleProducer producer, int sampleRate)
        {
            return IsCreated && producer.Length(sampleRate) == m_Length;
        }

        public TableSwap Rebake(SampleProducer producer, int sampleRate)
        {
            var target = 1 - m_ActiveSlot;
            var buffer = target == 0 ? m_SlotA : m_SlotB;

            producer.Produce(buffer, sampleRate);

            return new TableSwap { slot = target, length = m_Length };
        }

        public void Commit(TableSwap swap, SampleProducer producer, int sampleRate)
        {
            m_ActiveSlot = swap.slot;
            m_Version = producer.VersionHash(sampleRate);
            m_HasBaked = true;
        }

        public void Dispose()
        {
            if (m_SlotA.IsCreated) m_SlotA.Dispose();
            if (m_SlotB.IsCreated) m_SlotB.Dispose();
        }
    }
}
