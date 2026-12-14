using System.Collections.Generic;
using ScaleMode = Dffrnt.AudioKore.Notes.ScaleMode;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // The chord picker's remembered Key / Scale / Octave, for the session. Keyed by the chord
    // field's property path, so each chord button reopens where it left off. In-memory only: it
    // resets on a domain reload and never touches the serialized Chord or any instrument's params.
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    public static class ChordPickerStore
    {
        public struct State
        {
            public int root;        // pitch class 0..11
            public ScaleMode scale; // a diatonic mode or pentatonic
            public int octave;
        }

        // A fresh picker opens here: C, Ionian (major), octave 4 (the chord reference).
        public static readonly State Default = new State { root = 0, scale = ScaleMode.Ionian, octave = 4 };

        static readonly Dictionary<string, State> m_States = new Dictionary<string, State>();

        public static State Get(string key)
        {
            if (key != null && m_States.TryGetValue(key, out var s)) return s;
            return Default;
        }

        public static void Set(string key, State state)
        {
            if (key != null) m_States[key] = state;
        }
    }
}