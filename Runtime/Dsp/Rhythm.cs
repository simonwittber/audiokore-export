using UnityEngine;

namespace Dffrnt.AudioKore.Dsp
{
    // The tempo that the grid clocks run on: the rhythm LFO's steps and the chord LFO's steps (see GranularTexture).
    public static partial class Rhythm
    {
        [System.Serializable]
        public partial struct Params
        {
            [Range(20f, 300f)] public float bpm;

            public static Params Default => new Params { bpm = 120f };
        }
    }
}
