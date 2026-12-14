using UnityEngine.Audio;

namespace Dffrnt.AudioKore
{
    public interface IInstrument<TParams> where TParams : unmanaged
    {
        void Allocate(int sampleRate, int blockFrames);
        void Release();

        // dspTime is the device-clock sample count at the start of this block.
        // Instruments that carry a Clock use it to stay
        // phase-locked with every other instrument via Clock.AdvanceTo. Sample rate is
        // fixed at Allocate; instruments capture it there rather than per block.
        void Render(ChannelBuffer output, int frames, ulong dspTime, in TParams parameters);
    }
}
