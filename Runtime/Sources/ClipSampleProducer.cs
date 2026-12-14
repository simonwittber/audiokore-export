using Dffrnt.AudioKore.Dsp;
using Unity.Collections;
using UnityEngine;

namespace Dffrnt.AudioKore.Sources
{
    [System.Serializable]
    public class ClipSampleProducer : SampleProducer
    {
        public AudioClip clip;

        [System.NonSerialized] float[] m_Cached;
        [System.NonSerialized] AudioClip m_CachedClip;
        [System.NonSerialized] int m_CachedRate;

        public override int Length(int sampleRate)
        {
            var mono = Cached(sampleRate);
            return mono != null && mono.Length > 0 ? mono.Length : 1;
        }

        public override void Produce(NativeArray<float> destination, int sampleRate)
        {
            if (!destination.IsCreated) return;

            var mono = Cached(sampleRate);
            var count = mono != null ? Mathf.Min(mono.Length, destination.Length) : 0;

            for (var i = 0; i < count; i++) destination[i] = mono[i];
            for (var i = count; i < destination.Length; i++) destination[i] = 0f;
        }

        public override int VersionHash(int sampleRate)
        {
            var id = clip != null ? clip.GetHashCode() : 0;
            return (id * 397) ^ sampleRate;
        }

        float[] Cached(int sampleRate)
        {
            if (m_Cached != null && m_CachedClip == clip && m_CachedRate == sampleRate) return m_Cached;

            m_Cached = AudioClipLoader.ReadAsMono(clip, sampleRate);
            m_CachedClip = clip;
            m_CachedRate = sampleRate;
            return m_Cached;
        }
    }
}
