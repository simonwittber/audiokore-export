using Unity.Collections;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Notes
{
    // One scheduled note-on/off, keyed on an absolute device-clock sample time
    // (RealtimeContext.dspTime). seq breaks ties so events at the same sample resolve
    // in the order they were scheduled (deterministic note-off-before-note-on, etc).
    public struct ScheduledEvent
    {
        public ulong dueSample;
        public uint seq;
        public NoteEvent note;
    }

    // Cross-thread note scheduler: a lock-free MPSC inbox any thread can push into,
    // feeding a single-consumer binary min-heap the audio thread drains each block.
    //
    // Producers (gameplay, main-thread sequencers) call Schedule(dueSample, note) from
    // any thread -- it only ever TryEnqueues into the lock-free ring, never touching
    // the heap. The audio thread calls Ingest() once at the top of Process to move
    // pending events into the heap, then TryPopDue(blockEnd) to drain everything due
    // before the block ends, applying each at (dueSample - dspTime) samples in.
    //
    // Keyed on absolute samples: callers convert musical time -> sample via Clock.
    // NOTE: this struct is copied by value across the driver -> realtime -> instrument
    // boundary. All mutable state therefore lives in fixed-size native storage whose
    // pointers never change:
    //   - m_Inbox: NativeRingQueue is internally pointer-stable and lock-free.
    //   - m_Heap: a pre-sized NativeArray + a count stored in a NativeReference, so
    //     no copy ever reallocates or writes back a diverging handle. The heap is
    //     bounded; pushes beyond capacity are dropped rather than growing.
    // Seq also lives in shared native memory so tie-break ordering is consistent.
    public struct NoteScheduler
    {
        NativeRingQueue<ScheduledEvent> m_Inbox;   // lock-free MPSC producer side
        NativeArray<ScheduledEvent> m_Heap;        // fixed-capacity min-heap storage
        NativeReference<int> m_Count;              // heap element count (shared)
        NativeReference<uint> m_Seq;               // insertion counter (shared)

        public NoteScheduler(int inboxCapacity, int heapCapacity, Allocator allocator)
        {
            m_Inbox = new NativeRingQueue<ScheduledEvent>(inboxCapacity, allocator);
            m_Heap = new NativeArray<ScheduledEvent>(heapCapacity, allocator);
            m_Count = new NativeReference<int>(0, allocator);
            m_Seq = new NativeReference<uint>(0, allocator);
        }

        public bool IsCreated => m_Inbox.IsCreated && m_Heap.IsCreated && m_Count.IsCreated;

        public int PendingCount => m_Count.Value;

        int Capacity => m_Heap.Length;

        public void Dispose()
        {
            if (m_Inbox.IsCreated) m_Inbox.Dispose();
            if (m_Heap.IsCreated) m_Heap.Dispose();
            if (m_Count.IsCreated) m_Count.Dispose();
            if (m_Seq.IsCreated) m_Seq.Dispose();
        }

        // --- Producer side (any thread) --------------------------------------

        // Queue a note to fire at an absolute device-clock sample. Thread-safe and
        // lock-free. Returns false if the inbox is full (event dropped).
        public bool Schedule(ulong dueSample, in NoteEvent note)
        {
            return m_Inbox.TryEnqueue(new ScheduledEvent { dueSample = dueSample, note = note });
        }

        // --- Consumer side (audio thread only) -------------------------------

        // Move all pending inbox events into the heap. Call once at the top of the
        // block before draining. Assigns each a monotonic seq for stable tie-breaking.
        public void Ingest()
        {
            while (m_Inbox.TryDequeue(out var ev))
            {
                var seq = m_Seq.Value;
                ev.seq = seq;
                m_Seq.Value = seq + 1;
                HeapPush(ev);
            }
        }

        // Pop the next event due strictly before blockEnd (absolute sample). Returns
        // false when nothing remains due this block. Call in a loop each block.
        public bool TryPopDue(ulong blockEnd, out ScheduledEvent ev)
        {
            if (m_Count.Value == 0 || m_Heap[0].dueSample >= blockEnd)
            {
                ev = default;
                return false;
            }
            ev = HeapPop();
            return true;
        }

        // Drop every queued/heaped event (transport stop / reset). Audio thread only.
        public void Clear()
        {
            while (m_Inbox.TryDequeue(out _)) { }
            m_Count.Value = 0;
        }

        // --- Binary min-heap over the fixed array (m_Heap[0..m_Count)) --------
        // Ordered by (dueSample, seq). Never grows: a push at capacity is dropped.

        static bool Less(in ScheduledEvent a, in ScheduledEvent b)
        {
            if (a.dueSample != b.dueSample) return a.dueSample < b.dueSample;
            return a.seq < b.seq;
        }

        void HeapPush(in ScheduledEvent ev)
        {
            var count = m_Count.Value;
            if (count >= Capacity) return; // full: drop rather than realloc

            m_Heap[count] = ev;
            var i = count;
            count++;
            m_Count.Value = count;

            while (i > 0)
            {
                var parent = (i - 1) >> 1;
                if (!Less(m_Heap[i], m_Heap[parent])) break;
                Swap(i, parent);
                i = parent;
            }
        }

        ScheduledEvent HeapPop()
        {
            var root = m_Heap[0];
            var last = m_Count.Value - 1;
            m_Heap[0] = m_Heap[last];
            m_Count.Value = last;

            var n = last;
            var i = 0;
            while (true)
            {
                var l = 2 * i + 1;
                var r = 2 * i + 2;
                var smallest = i;
                if (l < n && Less(m_Heap[l], m_Heap[smallest])) smallest = l;
                if (r < n && Less(m_Heap[r], m_Heap[smallest])) smallest = r;
                if (smallest == i) break;
                Swap(i, smallest);
                i = smallest;
            }

            return root;
        }

        void Swap(int a, int b)
        {
            (m_Heap[a], m_Heap[b]) = (m_Heap[b], m_Heap[a]);
        }
    }
}
