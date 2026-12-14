namespace Dffrnt.AudioKore.Dsp
{
    // The live capture ring's write head, published by the audio thread once per block: how
    // many frames have been captured in total and where the write cursor sits in the ring.
    // The ring itself is a NativeArray<float> of 2 x ring samples (left at [0..ring), right at
    // [ring..2ring)); the main thread reads behind the cursor for a snapshot of the last N
    // seconds of the instrument's rendered output.
    public struct CaptureHead
    {
        public long frames; // total frames captured since the instance was created
        public int write;   // next write position in the ring (per channel)
        public int ring;    // the ring's per-channel length
    }
}
