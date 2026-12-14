using System.Collections.Generic;
using Dffrnt.AudioKore.Dsp;
using UnityEngine;

namespace Dffrnt.AudioKore.Notes
{
    // A serializable, named collection of step patterns. Authored as an asset and
    // referenced by instruments; the instrument pulls a pattern by name and bakes it
    // into a blittable PatternSequencer.Params for playback.
    //
    // Steps are stored as a managed PatternSequencer.Step[] (all-primitive, so it
    // serializes). Baking copies them into the sequencer's inline fixed storage that
    // rides the params pipe.
    [CreateAssetMenu(fileName = "PatternLibrary", menuName = "Dffrnt/AudioKore/Pattern Library")]
    public class PatternLibrary : ScriptableObject
    {
        [System.Serializable]
        public class NamedPattern
        {
            public string name = "Pattern";
            public StepDirection direction = StepDirection.Forward;

            // Musical key of the pattern. Editor-only guidance for now: it highlights
            // in-scale notes and the tonic on the picker. Notes are still stored as raw
            // MIDI; the key does not transpose or constrain them (that is harmony
            // context, later). root is a pitch class 0..11 (0 = C).
            [UnityEngine.Range(0, 11)] public int root = 0;
            public Sources.Scale scale = Sources.Scale.Major;

            public PatternSequencer.Step[] steps = System.Array.Empty<PatternSequencer.Step>();
        }

        public List<NamedPattern> patterns = new List<NamedPattern>();

        public bool Contains(string name) => Find(name) != null;

        public NamedPattern Find(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            for (var i = 0; i < patterns.Count; i++)
                if (patterns[i] != null && patterns[i].name == name)
                    return patterns[i];
            return null;
        }

        public IEnumerable<string> Names
        {
            get
            {
                foreach (var p in patterns)
                    if (p != null) yield return p.name;
            }
        }

        // Bake the named pattern into a blittable Params. Returns false (and leaves
        // 'result' as a disabled default) if the name isn't found.
        public bool TryBake(string name, out PatternSequencer.Params result)
        {
            var np = Find(name);
            if (np == null)
            {
                result = PatternSequencer.Params.Default;
                result.enabled = false;
                return false;
            }

            result = default;
            result.LoadSteps(np.steps, np.direction, enabled: true);
            return true;
        }
    }
}
