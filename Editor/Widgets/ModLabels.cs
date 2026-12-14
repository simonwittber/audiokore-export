using Dffrnt.AudioKore.Dsp;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // The names and slider paths of the modulation sources and targets, for the editor.
    // A node publishes ids and ranges to the catalog (see ModCatalog); this is where its names and slider paths are kept.
    // Names carry their node (for example "Filter Cutoff"), so the same word on two nodes stays distinct.
    public static class ModLabels
    {
        // The name of a source, or null for an id no node publishes.
        public static string Source(int id)
        {
            switch (id)
            {
                case (int)GranularTexture.ModSource.RhythmLfo: return "Rhythm LFO";
                case (int)GranularTexture.ModSource.Lfo1: return "LFO 1";
                case (int)GranularTexture.ModSource.Lfo2: return "LFO 2";
                case (int)GranularTexture.ModSource.Lfo3: return "LFO 3";
                case (int)GranularTexture.ModSource.RhythmLfo2: return "Rhythm LFO 2";
                case (int)GranularTexture.ModSource.Lfo4: return "LFO 4";
                default: return null;
            }
        }

        // The name of a target, or null for an id no node publishes.
        public static string Target(int id)
        {
            switch (id)
            {
                case (int)GranularTexture.ModTarget.Position: return "Granular Position";
                case (int)GranularTexture.ModTarget.Length: return "Granular Length";
                case (int)GranularTexture.ModTarget.Sub: return "Granular Sub";
                case (int)GranularTexture.ModTarget.Thicken: return "Granular Thicken";
                // Id 6 was the retired source slider and must stay empty: the three spawn points replaced it.
                case (int)GranularTexture.ModTarget.HighDelay: return "High Delay Time";
                case (int)GranularTexture.ModTarget.HighFeedback: return "High Delay Feedback";
                case (int)GranularTexture.ModTarget.HighDamping: return "High Delay Damping";
                case (int)GranularTexture.ModTarget.HighPingPong: return "High Delay Ping Pong";
                case (int)GranularTexture.ModTarget.HighDelayMix: return "High Delay Mix";
                case (int)GranularTexture.ModTarget.HighFlangerMix: return "High Flanger Mix";
                case (int)GranularTexture.ModTarget.HighTrim: return "High Trim";
                case (int)GranularTexture.ModTarget.MidChorusDepth: return "Mid Chorus Depth";
                case (int)GranularTexture.ModTarget.MidChorusRate: return "Mid Chorus Rate";
                case (int)GranularTexture.ModTarget.MidChorusMix: return "Mid Chorus Mix";
                case (int)GranularTexture.ModTarget.MidTrim: return "Mid Trim";
                case (int)GranularTexture.ModTarget.LowMakeup: return "Low Comp Makeup";
                case (int)GranularTexture.ModTarget.LowTrim: return "Low Trim";
                case (int)GranularTexture.ModTarget.Gate: return "Granular Gate";
                case (int)GranularTexture.ModTarget.SliceCutoff: return "Slicer Cutoff";
                case (int)GranularTexture.ModTarget.ChordTranspose: return "Chord Transpose";
                case (int)GranularTexture.ModTarget.Sparkle: return "Granular Sparkle";
                case (int)GranularTexture.ModTarget.Sting: return "Granular Sting";
                case (int)GranularTexture.ModTarget.GranularLevel: return "Granular Level";
                case (int)GranularTexture.ModTarget.SliceLevel: return "Slicer Level";
                case (int)GranularTexture.ModTarget.Point0: return "Granular Point 1";
                case (int)GranularTexture.ModTarget.Point1: return "Granular Point 2";
                case (int)GranularTexture.ModTarget.Point2: return "Granular Point 3";
                case (int)GranularTexture.ModTarget.Point0Level: return "Granular Point 1 Level";
                case (int)GranularTexture.ModTarget.Point1Level: return "Granular Point 2 Level";
                case (int)GranularTexture.ModTarget.Point2Level: return "Granular Point 3 Level";
                default: return null;
            }
        }

        // The field a target's slider sits in, relative to the preset's texture (such as "filter.cutoffHz"),
        // or null when the slider is not on a card (the position and point targets move the spawn points on the waveform).
        public static string TargetPath(int id)
        {
            switch (id)
            {
                case (int)GranularTexture.ModTarget.Length: return "granular.grainMs";
                case (int)GranularTexture.ModTarget.Sub: return "granular.subProbability";
                case (int)GranularTexture.ModTarget.Thicken: return "granular.thickenProbability";
                case (int)GranularTexture.ModTarget.Sparkle: return "granular.sparkleRate";
                case (int)GranularTexture.ModTarget.Sting: return "granular.stingRate";
                case (int)GranularTexture.ModTarget.GranularLevel: return "granular.amplitude";
                case (int)GranularTexture.ModTarget.SliceLevel: return "slicer.slicer.amplitude";
                case (int)GranularTexture.ModTarget.HighDelay: return "high.delay.delayMs";
                case (int)GranularTexture.ModTarget.HighFeedback: return "high.delay.feedback";
                case (int)GranularTexture.ModTarget.HighDamping: return "high.delay.damping";
                case (int)GranularTexture.ModTarget.HighPingPong: return "high.delay.pingPong";
                case (int)GranularTexture.ModTarget.HighDelayMix: return "high.delay.mix";
                case (int)GranularTexture.ModTarget.HighFlangerMix: return "high.flanger.mix";
                case (int)GranularTexture.ModTarget.HighTrim: return "high.trim";
                case (int)GranularTexture.ModTarget.MidChorusDepth: return "mid.chorus.depth";
                case (int)GranularTexture.ModTarget.MidChorusRate: return "mid.chorus.rateHz";
                case (int)GranularTexture.ModTarget.MidChorusMix: return "mid.chorus.mix";
                case (int)GranularTexture.ModTarget.MidTrim: return "mid.trim";
                case (int)GranularTexture.ModTarget.LowMakeup: return "low.compressor.makeupDb";
                case (int)GranularTexture.ModTarget.LowTrim: return "low.trim";
                case (int)GranularTexture.ModTarget.SliceCutoff: return "slicer.toneFilter.cutoffHz";
                case (int)GranularTexture.ModTarget.ChordTranspose: return "chordLfo.transpose";
                default: return null;
            }
        }
    }
}
