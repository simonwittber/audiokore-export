using Dffrnt.AudioKore.Sources;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    public partial struct TableOscillator : IDspNode
    {
        [System.Serializable]
        public partial struct Params
        {
            public float pitchSemitones;
            public float rate;
            [UnityEngine.Range(0f, 1f)] public float amplitude;

            public static Params Default => new Params
            {
                pitchSemitones = 0f,
                rate = 1f,
                amplitude = 0.8f
            };

        }

        public Params p;

        double phase;
        float sampleRate;

        public TableOscillator(float sampleRate, Params p)
        {
            this.sampleRate = math.max(1f, sampleRate);
            this.p = p;

            phase = 0.0;
        }

        public float Next(in SampleSource source)
        {
            var length = source.Length;
            if (length <= 0) return 0f;

            var increment = p.rate * math.pow(2f, p.pitchSemitones / 12f);

            var sample = source.Read((float)phase) * p.amplitude;

            phase += increment;
            while (phase >= length) phase -= length;
            while (phase < 0.0) phase += length;

            return sample;
        }
    }
}
