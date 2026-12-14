using Dffrnt.AudioKore.Driver;
using UnityEngine;
using UnityEngine.Audio;

namespace Dffrnt.AudioKore
{
    // The scene's Space driver: a thin MonoBehaviour that only references a settings asset, where
    // all of the instrument's data (clips, live settings, presets) lives. It builds the audio job
    // from that asset each frame. A driver with no settings assigned is silent.
    //
    // The per-source sample buffers, the telemetry / timing handles, BuildParams, CreateInstance
    // and the clip baking are generated (Instrument.SpaceInstrument.Driver.g.cs, from
    // InstrumentSourceGenerator); this partial keeps the settings field and its read-only views.
    [AddComponentMenu("Dffrnt/AudioKore Space")]
    [ExecuteAlways] // not inherited from the generic base: Update must run in edit mode too (the edit-mode play preview)
    public partial class SpaceInstrumentDriver : InstrumentDriver<SpaceInstrument, SpaceInstrument.Params>
    {
        // All of the instrument's data. Left unassigned until one is created, so a freshly added driver is silent.
        [Tooltip("The settings asset this driver reads its clips, settings and presets from.")]
        public InstrumentSettings<SpaceInstrument.Params> settings;

        // Thin read-only views into the settings.
        public SpaceInstrument.Params parameters => settings?.parameters ?? SpaceInstrument.Params.Default;
        public SpaceInstrument.Params[] presets => settings?.presets;

        public int OutputSampleRate => SampleRate;

        // The source clip for the i-th [Source] field (the settings' clips array, in declaration order).
        public AudioClip GetSourceClip(int index)
            => settings != null && settings.clips != null && index >= 0 && index < settings.clips.Length
                ? settings.clips[index]
                : null;
    }
}
