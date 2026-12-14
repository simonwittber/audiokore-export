using System.Collections.Generic;
using Dffrnt.AudioKore.Dsp;
using UnityEngine;

namespace Dffrnt.AudioKore.Notes
{
    // A serializable, named collection of chord progressions. Authored as an asset
    // and referenced by instruments; the instrument pulls a progression by name and
    // bakes it into a blittable ChordSequencer.Params for playback.
    //
    // Entries are stored as a managed ChordEntry[] (all-primitive, so
    // it serializes). Baking copies them into the sequencer's inline fixed storage
    // that rides the params pipe.
    [CreateAssetMenu(fileName = "ChordLibrary", menuName = "Dffrnt/AudioKore/Chord Library")]
    public class ChordLibrary : ScriptableObject
    {
        [System.Serializable]
        public class NamedProgression
        {
            public string name = "Progression";
            public StepDirection direction = StepDirection.Forward;

            // One chord per entry, each with its own note length in beats.
            public ChordEntry[] entries = new ChordEntry[4];
        }

        public List<NamedProgression> progressions = new List<NamedProgression>();

        public bool Contains(string name) => Find(name) != null;

        public NamedProgression Find(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            for (var i = 0; i < progressions.Count; i++)
                if (progressions[i] != null && progressions[i].name == name)
                    return progressions[i];
            return null;
        }

        public IEnumerable<string> Names
        {
            get
            {
                foreach (var p in progressions)
                    if (p != null) yield return p.name;
            }
        }

        // Bake the named progression into a blittable Params. Returns false (and
        // leaves 'result' as a disabled default) if the name isn't found.
        public bool TryBake(string name, out ChordSequencer.Params result)
        {
            var np = Find(name);
            if (np == null)
            {
                result = ChordSequencer.Params.Default;
                result.enabled = false;
                return false;
            }

            result = default;
            result.LoadEntries(np.entries, np.direction, enabled: true);
            return true;
        }
    }
}
