using Unity.Collections;

namespace Dffrnt.AudioKore.Dsp
{
    // A node that reserves slices of the root's shared arena. The root creates the arena, calls
    // Allocate on each stateful node in turn, Seals it, and then Binds each node so its views
    // resolve against the stable buffer.
    //
    // Release frees any resources the node owns outside the arena; the arena itself is freed by
    // the root, once, from its own copy.
    public interface IStatefulNode
    {
        void Allocate(int sampleRate, int blockFrames, ref AudioMemory memory);
        void Bind(AudioMemory memory);
        void Release();
    }
}
