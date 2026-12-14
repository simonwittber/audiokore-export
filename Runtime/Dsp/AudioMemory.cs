using System;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Dffrnt.AudioKore.Dsp
{
    public readonly struct AudioMemoryPointer<T> where T : unmanaged
    {
        public readonly int offset;
        public readonly int count;

        public AudioMemoryPointer(int offset, int count)
        {
            this.offset = offset;
            this.count = count;
        }

        public bool IsValid => count > 0;
    }

    // A bump-allocated arena over a single native float buffer.
    //
    // Setup phase: nodes sub-allocate slices with AllocateArray. The buffer grows as
    // needed (the ctor size is a reserve hint that avoids realloc churn if sized well).
    //
    // Sealed phase: the owner calls Seal() once all nodes are built. After sealing the
    // arena never grows or reallocates, so it is safe to copy across the driver ->
    // realtime -> instrument boundary and View() resolves against a stable buffer. Any
    // AllocateArray after Seal throws -- a hard, obvious failure instead of a silent
    // audio-thread reallocation.
    public struct AudioMemory : IDisposable
    {
        public NativeList<float> buffer;
        bool m_Sealed;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
        AtomicSafetyHandle m_SafetyHandle;
        bool m_HandleCreated;
#endif

        public bool IsCreated => buffer.IsCreated;

        // Inspector / diagnostics. During setup Used grows toward Capacity; once
        // sealed they are fixed. Capacity is the reserve; Used is what nodes took.
        public int CapacityFloats => buffer.IsCreated ? buffer.Capacity : 0;
        public int UsedFloats => buffer.IsCreated ? buffer.Length : 0;
        public int FreeFloats => CapacityFloats - UsedFloats;
        public long CapacityBytes => (long)CapacityFloats * sizeof(float);
        public long UsedBytes => (long)UsedFloats * sizeof(float);
        public float UsedFraction => CapacityFloats > 0 ? UsedFloats / (float)CapacityFloats : 0f;
        public bool IsSealed => m_Sealed;

        public AudioMemory(int reserveFloats, Allocator allocator)
        {
            if (reserveFloats <= 0) throw new ArgumentOutOfRangeException(nameof(reserveFloats));
            buffer = new NativeList<float>(reserveFloats, allocator);
            m_Sealed = false;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            m_SafetyHandle = AtomicSafetyHandle.Create();
            m_HandleCreated = true;
#endif
        }

        static int FloatsFor<T>() where T : unmanaged
        {
            var bytes = UnsafeUtility.SizeOf<T>();
            return (bytes + sizeof(float) - 1) / sizeof(float);
        }

        public AudioMemoryPointer<T> AllocateArray<T>(int count) where T : unmanaged
        {
            if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
            if (m_Sealed)
                throw new InvalidOperationException(
                    "AudioMemory: cannot allocate after Seal(). All node buffers must be reserved during setup.");

            var floats = FloatsFor<T>() * count;
            var offset = buffer.Length;
            buffer.Resize(offset + floats, NativeArrayOptions.ClearMemory);
            return new AudioMemoryPointer<T>(offset, count);
        }

        // Lock the arena: no further allocation. Call once after all nodes are built.
        // From here the buffer never reallocates, making copies and View() stable.
        public void Seal() => m_Sealed = true;

        public unsafe NativeArray<T> View<T>(AudioMemoryPointer<T> pointer) where T : unmanaged
        {
            // Resolve against the buffer's raw base pointer rather than
            // AsArray().GetSubArray(). The base pointer is stable once sealed, so this
            // works even when AudioMemory has been copied by value into a node (a
            // copied NativeList struct can return a stale AsArray()).
            //
            // No safety handle is attached: GetTempMemoryHandle is scoped to the
            // current managed frame on the main thread, so it is invalid on worker
            // threads (bake) and audio threads. The View array's lifetime is managed
            // by the caller (a single Process call), and the underlying memory is
            // owned by the arena's Persistent NativeList.
            var basePtr = (float*)buffer.GetUnsafePtr() + pointer.offset;
            var array = NativeArrayUnsafeUtility.ConvertExistingDataToNativeArray<T>(
                basePtr, pointer.count, Allocator.None);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            NativeArrayUnsafeUtility.SetAtomicSafetyHandle(ref array, m_SafetyHandle);
#endif
            return array;
        }

        public void Dispose()
        {
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            if (m_HandleCreated)
            {
                AtomicSafetyHandle.Release(m_SafetyHandle);
                m_HandleCreated = false;
            }
#endif
            if (buffer.IsCreated) buffer.Dispose();
        }
    }
}
