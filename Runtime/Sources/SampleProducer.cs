using Unity.Collections;

namespace Dffrnt.AudioKore.Sources
{
    [System.Serializable]
    public abstract class SampleProducer
    {
        public abstract int Length(int sampleRate);

        public abstract void Produce(NativeArray<float> destination, int sampleRate);

        public abstract int VersionHash(int sampleRate);
    }
}
