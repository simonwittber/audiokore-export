using System.Collections.Generic;

namespace Dffrnt.AudioKore.Sources
{
    public enum Scale : byte
    {
        Major,
        Minor
    }

    [System.Serializable]
    public struct NoteOn
    {
        public int noteNumber;
        public float velocity;
        public int sequence;

        public NoteOn(int noteNumber, float velocity, int sequence)
        {
            this.noteNumber = noteNumber;
            this.velocity = velocity;
            this.sequence = sequence;
        }
    }

    [System.Serializable]
    public class PitchSet
    {
        [UnityEngine.Range(0, 11)] public int root;
        public Scale scale = Scale.Major;

        public List<NoteOn> notes = new List<NoteOn>();

        public int NextSequence()
        {
            var max = -1;
            foreach (var note in notes)
                if (note.sequence > max) max = note.sequence;
            return max + 1;
        }
    }
}
