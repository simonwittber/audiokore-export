using Dffrnt.AudioKore.Notes;
using Dffrnt.AudioKore.Sources;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Composite DSP node: a full granular texture voice chain.
    //
    //   clip -> Granular (LFO on scrub position) -> Compressor -> Crossover ->
    //           High band (Delay -> Flanger) + Mid band (Chorus) + Low band (Compressor -> SubCrunch) ->
    //           per-band trim -> global Reverb -> EQ -> (+ slicer layer) -> Widener -> Limiter
    //
    // The slicer layer is a separate chain: the 4th source cut into slices on the rhythm's tempo -> its own Filter (cutoff on the matrix).
    // It is summed in before the EQ, so the EQ, widener and limiter see both the grains and the slices.
    //
    // It follows the leaf-node contract so it can nest inside an instrument (or a
    // bigger composite): it does NOT own an arena. The owner allocates the arena,
    // passes it by ref during setup, calls Seal(), then Bind(). The composite forwards
    // each phase to its arena-backed children (Granular, Delay, Reverb).
    // The reverb exists once and is global: its settings come from the preset library, not from a preset.
    //
    // The EQ is mono/stateless-per-channel, so we keep a Left/Right
    // pair of it to process a stereo signal.
    //
    // Preset crossfade (StartCrossfade): Chorus, Flanger and Delay exist twice (the band chains): the old chain's input fades out
    // while the new one's fades in, so the old preset's tail rings out on its own settings.
    // The other stages, including the grains, exist once and glide from the old settings to the new ones over the fade,
    // easing in and out (smoothstep) so they start and stop gently.
    // Grains already playing keep what they were spawned with and finish; new grains use the gliding settings.
    // The chord and position cannot glide, so each new grain picks the outgoing or incoming one, with a chance that moves over the fade.
    public unsafe partial struct GranularTexture : IDspNode
    {
        // Shortest crossfade, and how fast an interrupted one is finished and the old tail cut.
        public const float MinCrossfadeSeconds = 0.05f;
        const float k_CutSeconds = 0.05f;

        // An old effects tail counts as finished once it stays below about -90 dB for this long.
        const float k_SilenceLevel = 3e-5f;
        const float k_SilenceSeconds = 0.25f;

        const uint k_ChordLfoSeed = 0x3C6EF372u;

        // The sources a route can read from. The values are the ids presets store (see Publish).
        public enum ModSource : int
        {
            RhythmLfo = 0, // the rhythm LFO: the level of the step playing now
            Lfo1 = 1,
            Lfo2 = 2,
            Lfo3 = 3,
            RhythmLfo2 = 4, // the second rhythm LFO: the level of its step playing now
            Lfo4 = 5,
        }

        // The range of most targets: a plain slider from 0 to 1, in slider travel units. Used by the catalog and by the offsets alike.
        public const float TravelMin = 0f;
        public const float TravelMax = 1f;

        // The targets a route can move. The values are the ids presets store (see Publish).
        public enum ModTarget : int
        {
            Position = 0,        // the spawn points' anchor: their average x
            Length = 1,          // grain length range
            Sub = 4,             // chance a new grain is a sub grain
            Thicken = 5,         // chance a new grain is a thicken grain
            // Id 6 was the retired source slider and must stay empty: the three spawn points replaced it.

            // Ids 7-9 were the retired saturation targets and must stay empty: the saturation stage was removed from the chain.
            // Ids 10-11 were the retired crossover targets and must stay empty: the crossover is a library setting, not modulated.
            GranularLevel = 12,  // the grains' level (the centre of the grain level range)
            SliceLevel = 13,     // the slicer layer's level

            // Mid band (chorus). Ids 28-29 (filter cutoff/resonance) and 33 (waveshaper mix) were the retired
            // mid-band filter and waveshaper targets and must stay empty: those stages were removed from the chain.
            MidChorusDepth = 30,
            MidChorusRate = 31,
            MidChorusMix = 32,
            MidTrim = 34,

            // Low band (compressor, sidechained to the slicer, then the crunch). Ids 35-37 (filter
            // cutoff/resonance, waveshaper mix) were the retired low-band filter and waveshaper targets and must stay empty.
            LowMakeup = 38,
            LowTrim = 39,

            Gate = 40,           // the gate: above 0 opens it, 0 or below closes it (closed grains stop respawning)

            // Ids 41-44 were the retired formant targets and must stay empty: the formant stage was removed from the chain.
            SliceCutoff = 45,    // the slicer layer's filter cutoff
            ChordTranspose = 46, // the chord LFO's transpose in semitones
            Sparkle = 47,        // the one-shot glinting grain rate
            Sting = 48,          // the percussive grain-burst rate

            // High band (delay -> flanger). Ids 18-24 were the retired reverb targets and ids 49-50 (filter
            // cutoff/resonance) were the retired high-band filter target, and all must stay empty.
            HighDelay = 51,
            HighFeedback = 52,
            HighDamping = 53,
            HighPingPong = 54,
            HighDelayMix = 55,
            HighFlangerMix = 56,
            HighTrim = 57,

            Point0 = 58,   // spawn point 1's x on the shared timeline
            Point1 = 59,   // spawn point 2's x
            Point2 = 60,   // spawn point 3's x
            // Ids 2, 3 and 14 were the retired per-point pan targets and must stay empty: the auto pan
            // (each point's rate and depth) is not modulated.
            Point0Level = 61, // spawn point 1's level (0..1)
            Point1Level = 62, // spawn point 2's level
            Point2Level = 63, // spawn point 3's level
        }

        // The one description of every mod target: its id and slider range. Publish and the Modulate methods
        // both read from this, so a target's range is written down once.
        public static readonly ModEndpoint[] Targets =
        {
            new ModEndpoint((int)ModTarget.Position, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.Length, Granular.MinGrainMs, Granular.MaxGrainMs, true),
            new ModEndpoint((int)ModTarget.Sub, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.Thicken, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.MidChorusDepth, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.MidChorusRate, Chorus.MinRateHz, Chorus.MaxRateHz, true),
            new ModEndpoint((int)ModTarget.MidChorusMix, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.MidTrim, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.LowMakeup, 0f, 24f),
            new ModEndpoint((int)ModTarget.LowTrim, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.HighDelay, 0f, Delay.MaxDelayMs),
            new ModEndpoint((int)ModTarget.HighFeedback, 0f, Delay.MaxFeedback),
            new ModEndpoint((int)ModTarget.HighDamping, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.HighPingPong, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.HighDelayMix, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.HighFlangerMix, TravelMin, Flanger.MaxMix),
            new ModEndpoint((int)ModTarget.HighTrim, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.Gate, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.SliceCutoff, StateVariableFilter.MinCutoffHz, StateVariableFilter.MaxCutoffHz, true),
            new ModEndpoint((int)ModTarget.ChordTranspose, -ChordLfo.MaxTranspose, ChordLfo.MaxTranspose),
            new ModEndpoint((int)ModTarget.Sparkle, 0f, Granular.MaxSparkleRate),
            new ModEndpoint((int)ModTarget.Sting, 0f, Granular.MaxStingRate),
            new ModEndpoint((int)ModTarget.GranularLevel, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.SliceLevel, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.Point0, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.Point1, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.Point2, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.Point0Level, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.Point1Level, TravelMin, TravelMax),
            new ModEndpoint((int)ModTarget.Point2Level, TravelMin, TravelMax),
        };

        // The published endpoint of a target id, so the right slider range and scale are applied to it.
        public static ModEndpoint TargetInfo(int id)
        {
            for (var i = 0; i < Targets.Length; i++)
            {
                if (Targets[i].id == id) return Targets[i];
            }
            return default;
        }

        // Publishes this node's sources and targets to the modulation catalog: ids and slider ranges only.
        // The names and slider paths for the editor are kept in the editor (see ModLabels).
        public static void Publish(ModCatalog catalog)
        {
            catalog.Source((int)ModSource.RhythmLfo);
            catalog.Source((int)ModSource.Lfo1);
            catalog.Source((int)ModSource.Lfo2);
            catalog.Source((int)ModSource.Lfo3);
            catalog.Source((int)ModSource.RhythmLfo2);
            catalog.Source((int)ModSource.Lfo4);

            foreach (var t in Targets) catalog.Target(t.id, t.min, t.max, t.logarithmic);
        }

        // How far a target can move from its routes: each route's depth times how far its source swings.
        // The editor uses it to size the band, and the granular region uses it to size the swing.
        public static float Reach(in Params p, ModTarget target) => Reach(p, (int)target);

        public static float Reach(in Params p, int target)
        {
            var reach = 0f;
            for (var s = 0; s < ModMatrix.Slots; s++)
            {
                var route = p.modMatrix[s];
                if (route.TargetId != target || route.SourceId < 0) continue;
                reach += math.abs(route.depth) * SourceSwing(in p, route.SourceId);
            }
            return reach;
        }

        // How far a source swings: the rhythm level runs between 0 and the amount (0 when bypassed), and an LFO runs -depth..depth.
        static float SourceSwing(in Params p, int source)
        {
            switch (source)
            {
                case (int)ModSource.RhythmLfo: return p.rhythmLfo.bypass ? 0f : math.abs(p.rhythmLfo.Amount);
                case (int)ModSource.Lfo1: return p.lfo1.depth;
                case (int)ModSource.Lfo2: return p.lfo2.depth;
                case (int)ModSource.Lfo3: return p.lfo3.depth;
                case (int)ModSource.RhythmLfo2: return p.rhythmLfo2.bypass ? 0f : math.abs(p.rhythmLfo2.Amount);
                case (int)ModSource.Lfo4: return p.lfo4.depth;
                default: return 1f;
            }
        }

        // A clock on the rhythm's tempo, on the given subdivision. The births and the chord LFO each run one.
        static Clock.Params GridClock(float bpm, Subdivision subdivision) => new Clock.Params
        {
            bpm = bpm,
            beatsPerBar = 4,
            subdivision = subdivision,
            playing = true,
        };

        // The setting a target moves, in its slider's own units, before any matrix offset. The editor uses it to place the band and marker.
        public static float BaseValue(in Params p, int target)
        {
            switch (target)
            {
                case (int)ModTarget.Position: return p.granular.sources.Anchor;
                case (int)ModTarget.Length: return p.granular.grainMs;
                case (int)ModTarget.Sub: return p.granular.subProbability;
                case (int)ModTarget.Thicken: return p.granular.thickenProbability;
                case (int)ModTarget.HighDelay: return p.high.delay.delayMs;
                case (int)ModTarget.HighFeedback: return p.high.delay.feedback;
                case (int)ModTarget.HighDamping: return p.high.delay.damping;
                case (int)ModTarget.HighPingPong: return p.high.delay.pingPong;
                case (int)ModTarget.HighDelayMix: return p.high.delay.mix;
                case (int)ModTarget.HighFlangerMix: return p.high.flanger.mix;
                case (int)ModTarget.HighTrim: return p.high.trim;
                case (int)ModTarget.MidChorusDepth: return p.mid.chorus.depth;
                case (int)ModTarget.MidChorusRate: return p.mid.chorus.rateHz;
                case (int)ModTarget.MidChorusMix: return p.mid.chorus.mix;
                case (int)ModTarget.MidTrim: return p.mid.trim;
                case (int)ModTarget.LowMakeup: return p.low.compressor.makeupDb;
                case (int)ModTarget.LowTrim: return p.low.trim;
                case (int)ModTarget.Gate: return p.granular.gateClosed ? 0f : 1f;
                case (int)ModTarget.SliceCutoff: return p.slicer.toneFilter.cutoffHz;
                case (int)ModTarget.ChordTranspose: return p.chordLfo.transpose;
                case (int)ModTarget.Sparkle: return p.granular.sparkleRate;
                case (int)ModTarget.Sting: return p.granular.stingRate;
                case (int)ModTarget.GranularLevel: return p.granular.amplitude;
                case (int)ModTarget.SliceLevel: return p.slicer.slicer.amplitude;
                case (int)ModTarget.Point0: return p.granular.sources.PointX(0);
                case (int)ModTarget.Point1: return p.granular.sources.PointX(1);
                case (int)ModTarget.Point2: return p.granular.sources.PointX(2);
                case (int)ModTarget.Point0Level: return p.granular.sources.EffectivePointLevels.x;
                case (int)ModTarget.Point1Level: return p.granular.sources.EffectivePointLevels.y;
                case (int)ModTarget.Point2Level: return p.granular.sources.EffectivePointLevels.z;
                default: return 0f;
            }
        }

        // A target's offset moved through its own slider range and scale, both from the Targets table.
        static float Move(float value, in ModMatrix mod, ModTarget target)
            => Move(value, mod, (int)target);

        static float Move(float value, in ModMatrix mod, int target)
        {
            var t = TargetInfo(target);
            return t.logarithmic
                ? SliderTravel.ModulateLog(value, mod.Offset(target), t.min, t.max)
                : SliderTravel.Modulate(value, mod.Offset(target), t.min, t.max);
        }

        // Each effect's settings for this sample: the preset's values (p) with the matrix offsets applied, written into the node's own
        // settings (s). Only the modulated fields are written, and a target with no route gets its preset value exactly (see SliderTravel.Modulate).
        // High band: delay -> flanger.
        static void ModulateHighDelay(ref Delay.Params s, in Delay.Params p, in ModMatrix mod)
        {
            s.delayMs = Move(p.delayMs, mod, ModTarget.HighDelay);
            s.feedback = Move(p.feedback, mod, ModTarget.HighFeedback);
            s.damping = Move(p.damping, mod, ModTarget.HighDamping);
            s.pingPong = Move(p.pingPong, mod, ModTarget.HighPingPong);
            s.mix = Move(p.mix, mod, ModTarget.HighDelayMix);
        }

        static void ModulateHighFlanger(ref Flanger.Params s, in Flanger.Params p, in ModMatrix mod)
        {
            s.mix = Move(p.mix, mod, ModTarget.HighFlangerMix);
        }

        // Mid band: chorus.
        static void ModulateMidChorus(ref Chorus.Params s, in Chorus.Params p, in ModMatrix mod)
        {
            s.depth = Move(p.depth, mod, ModTarget.MidChorusDepth);
            s.rateHz = Move(p.rateHz, mod, ModTarget.MidChorusRate);
            s.mix = Move(p.mix, mod, ModTarget.MidChorusMix);
        }

        // Low band: compressor (sidechained to the slicer).
        static void ModulateLowCompressor(ref Compressor.Params s, in Compressor.Params p, in ModMatrix mod)
        {
            s.makeupDb = Move(p.makeupDb, mod, ModTarget.LowMakeup);
        }

        // The high band chain: delay -> flanger.
        [System.Serializable]
        public partial struct HighBandParams
        {
            public Delay.Params delay;
            public Flanger.Params flanger;
            [UnityEngine.Range(0f, 1f)] public float reverbSend;
            [UnityEngine.Range(-48f, 12f)] public float trim;

            public static HighBandParams Default => new HighBandParams
            {
                delay = new Delay.Params { delayMs = 250f, feedback = 0.4f, damping = 0.4f, pingPong = 1f, mix = 0.5f },
                flanger = Flanger.Params.Default,
                reverbSend = 0.5f,
                trim = 0f,
            };

        }

        // The mid band chain: chorus.
        [System.Serializable]
        public partial struct MidBandParams
        {
            public Chorus.Params chorus;
            [UnityEngine.Range(0f, 1f)] public float reverbSend;
            [UnityEngine.Range(-48f, 12f)] public float trim;

            public static MidBandParams Default => new MidBandParams
            {
                chorus = Chorus.Params.Default,
                reverbSend = 0.5f,
                trim = 0f,
            };

        }

        // The low band chain: compressor (sidechained to the slicer) -> crunch.
        [System.Serializable]
        public partial struct LowBandParams
        {
            public Compressor.Params compressor;
            public SubCrunch.Params crunch;
            [UnityEngine.Range(0f, 1f)] public float reverbSend;
            [UnityEngine.Range(-48f, 12f)] public float trim;

            public static LowBandParams Default => new LowBandParams
            {
                compressor = new Compressor.Params { thresholdDb = -18f, ratio = 4f, attackMs = 5f, releaseMs = 120f, makeupDb = 3f, amount = 1f },
                crunch = SubCrunch.Params.Default,
                reverbSend = 0.5f,
                trim = 0f,
            };

        }

        [System.Serializable]
        public partial struct Params
        {
            public Granular.Params granular;

            // The rhythm clock (timing and grains per step). It is shared by the library; the steps are this preset's rhythm LFO below.
            public Rhythm.Params rhythm;

            // The rhythm LFO: a 16-step pattern, per preset. Each step's level, scaled by its amount, is a matrix source.
            public StepPattern rhythmLfo;

            // A second rhythm LFO: its own 16-step pattern on the same tempo. Each step's level, scaled by its amount, is a matrix source.
            public StepPattern rhythmLfo2;

            // Four LFOs, per preset, each free-running or following the clock. Each is a matrix source.
            public Lfo.Params lfo1;
            public Lfo.Params lfo2;
            public Lfo.Params lfo3;
            public Lfo.Params lfo4;

            // Routes from modulation sources (such as the rhythm level) to the targets they move. See ModMatrix.
            public ModMatrix.Params modMatrix;

            public ChordLfo.Params chordLfo;        // steps through up to eight chords for the grains, dwelling on each

            public Compressor.Params compressor;    // evens out the raw grain level before the effects

            // The global crossover splits the sound into three bands so each is coloured independently.
            // It belongs to the preset library, so every preset shares it:
            // it is not saved with a preset, not blended between presets, and not moved by the matrix.
            [System.NonSerialized] public Crossover.Params crossover;

            public HighBandParams high;             // high band chain: delay -> flanger
            public MidBandParams mid;               // mid band chain: chorus
            public LowBandParams low;               // low band chain: compressor (sidechained to the slicer) -> crunch

            public SliceLayer.Params slicer;        // a separate layer: the 4th source in slices on the rhythm's tempo, summed in before the EQ

            // The global reverb, after the effects chain. It belongs to the preset library, so every preset shares it:
            // it is not saved with a preset, not blended between presets, and not moved by the matrix.
            [System.NonSerialized] public Reverb.Params reverb;

            // The global EQ, after the reverb. It belongs to the preset library, so every preset shares it:
            // it is not saved with a preset, not blended between presets, and not moved by the matrix.
            [System.NonSerialized] public Equalizer.Params eq;

            // The chain's last stages, blended between presets like the rest of Params.
            public StereoWidener.Params widener;    // mid/side width with bass mono, after the EQ
            public Limiter.Params limiter;          // last stage: keeps the output under its ceiling

            // The newer modulators start bypassed in a fresh preset, so adding them does not change what a preset sounds like.
            static StepPattern RhythmLfo2Default { get { var s = StepPattern.Default; s.bypass = true; return s; } }
            static Lfo.Params Lfo4Default { get { var l = new Lfo.Params { shape = LfoShape.Sine, rateHz = 0.17f, depth = 1f }; l.bypass = true; return l; } }

            public static Params Default => new Params
            {
                granular = Granular.Params.Default,
                rhythm = Rhythm.Params.Default,
                rhythmLfo = StepPattern.Default,
                rhythmLfo2 = RhythmLfo2Default,
                lfo1 = new Lfo.Params { shape = LfoShape.Sine, rateHz = 0.1f, depth = 1f },
                lfo2 = new Lfo.Params { shape = LfoShape.Saw, rateHz = 0.13f, depth = 1f },
                lfo3 = new Lfo.Params { shape = LfoShape.Square, rateHz = 0.07f, depth = 1f, pulseWidth = 0.5f },
                lfo4 = Lfo4Default,
                modMatrix = ModMatrix.Params.Default,
                chordLfo = ChordLfo.Params.Default,
                compressor = new Compressor.Params { thresholdDb = -18f, ratio = 2.5f, attackMs = 10f, releaseMs = 150f, makeupDb = 0f, amount = 1f },
                crossover = Crossover.Params.Default,
                high = HighBandParams.Default,
                mid = MidBandParams.Default,
                low = LowBandParams.Default,
                slicer = SliceLayer.Params.Default,

                reverb = Reverb.Params.Default,

                widener = StereoWidener.Params.Default,
                limiter = Limiter.Params.Default,
            };

            // Per-field one-pole lerp: every float field is blended from 'a' toward
            // 'b' by factor 'k'; discrete fields snap to 'b' (via the opening copy).
        }

        // Runtime-only per-node telemetry (never serialized). The node writes the
        // current post-modulation values here so the editor can show how each
        // modulated parameter is actually moving. This is OUTPUT (audio -> editor),
        // kept separate from Params, which is INPUT (editor -> audio).
        public struct Telemetry
        {
            public Granular.Telemetry granular;  // grain count and each source's scrub range
            public float compressorGain; // current compressor gain, linear (1 = no reduction)
            public float limiterGain;    // current limiter gain, linear (1 = no limiting)

            // The modulation matrix: each source's value and each target's summed movement, for the live view.
            public ModMatrix.Telemetry mod;
            public float grainMs; // the live grain Length centre
            public float subLive, thickenLive; // the actual sub/thicken chance in use this sample, after modulation
            public int chordSlot;   // chord LFO slot playing (0-based), or -1 when it is bypassed
            public float highDelayMs;    // the high band's modulated delay length
            public float lowCompressorGain; // current low-band compressor gain, linear (1 = no reduction)

            // Post-band level for each band (left and right, linear), for the per-band meters.
            public float highPeakL, highPeakR;
            public float midPeakL, midPeakR;
            public float lowPeakL, lowPeakR;
            public Equalizer.Params eq; // EQ settings in use this block (after the param slew)
            public float crossfade;     // progress of the preset crossfade, 0..1 (1 = none running)

            // The rhythm step playing now (0..15) and its level (0..1), which is the rhythm's modulation source.
            public int rhythmStep;
            public float rhythmLevel;
            // The second rhythm LFO's step (0..15) and level (0..1), its modulation source.
            public int rhythmStep2;
            public float rhythmLevel2;
            public bool gateOpen; // whether the gate is open now, so grains may respawn

            // The slicer layer, for the waveform overlay on its source: the slice triggered on the last step (-1 for a rest)
            // and the grid's slice count.
            public int sliceActive;
            public int sliceCount;
        }

        public Params p;

        public Telemetry telemetry;

        // The latest sample straight after the EQ (left and right averaged), for a host-side spectrum display.
        public float postEqSample;

        // The three per-band chains, one per crossover band. Each exists twice (A/B) so a preset
        // change crossfades the new band's settings against the old ones while the old tail rings out.
        //
        // High:  delay -> flanger
        // Mid:   chorus
        // Low:   compressor (sidechained to the slicer through the key) -> crunch
        struct HighBandChain
        {
            public Delay delay;
            public Flanger flanger;

            public bool active;       // false once the chain is silent and unused, so it is skipped
            public int quietSamples;  // how long the output has stayed below k_SilenceLevel

            public HighBandChain(int sampleRate, ref AudioMemory memory, in HighBandParams p)
            {
                this = default;
                var sr = math.max(1f, sampleRate);

                // Delay lines live in the arena. Size for the max delay time (Delay.Params
                // caps delayMs at 2000ms) so modulation can never read past the buffer.
                var lineLen = (int)(2f * sampleRate) + 2;
                var lineL = memory.AllocateArray<float>(lineLen);
                var lineR = memory.AllocateArray<float>(lineLen);
                delay = new Delay(sampleRate, lineL, lineR, p.delay);
                flanger = new Flanger(sampleRate, ref memory, p.flanger);
            }

            public void Bind(AudioMemory memory)
            {
                delay.Bind(memory);
                flanger.Bind(memory);
            }

            public void Sync(in HighBandParams p)
            {
                delay.p = p.delay;
                flanger.p = p.flanger;
            }

            // Each stage's settings for this sample: the preset's values (p) with the matrix offsets applied.
            public void Process(in HighBandParams p, in ModMatrix mod, float l, float r, out float outL, out float outR)
            {
                ModulateHighDelay(ref delay.p, p.delay, mod);
                delay.Process(l, r, out l, out r);

                ModulateHighFlanger(ref flanger.p, p.flanger, mod);
                flanger.Process(l, r, out outL, out outR);
            }
        }

        struct MidBandChain
        {
            public Chorus chorus;

            public bool active;
            public int quietSamples;

            public MidBandChain(int sampleRate, ref AudioMemory memory, in MidBandParams p)
            {
                this = default;
                var sr = math.max(1f, sampleRate);
                chorus = new Chorus(sampleRate, ref memory, p.chorus);
            }

            public void Bind(AudioMemory memory)
            {
                chorus.Bind(memory);
            }

            public void Sync(in MidBandParams p)
            {
                chorus.p = p.chorus;
            }

            public void Process(in MidBandParams p, in ModMatrix mod, float l, float r, out float outL, out float outR)
            {
                ModulateMidChorus(ref chorus.p, p.chorus, mod);
                chorus.Process(l, r, out outL, out outR);
            }
        }

        struct LowBandChain
        {
            public Compressor compressor;
            public SubCrunch crunch;

            public bool active;
            public int quietSamples;

            public LowBandChain(int sampleRate, in LowBandParams p)
            {
                this = default;
                var sr = math.max(1f, sampleRate);
                compressor = new Compressor(sampleRate, p.compressor);
                crunch = new SubCrunch(sampleRate, p.crunch);
            }

            public void Bind(AudioMemory memory) { }

            public void Sync(in LowBandParams p)
            {
                compressor.p = p.compressor;
                crunch.p = p.crunch;
            }

            // The low band's compressor ducks its own audio off 'key', the slicer layer's level.
            // The crunch sits last, after the compressor, so the ducking/pump chases the clean sub and the crunch is a finish on top.
            public void Process(in LowBandParams p, in ModMatrix mod, float key, float l, float r, out float outL, out float outR)
            {
                ModulateLowCompressor(ref compressor.p, p.compressor, mod);
                compressor.Process(key, l, r, out outL, out outR);

                crunch.p = p.crunch;
                crunch.Process(outL, outR, out outL, out outR);
            }
        }

        Granular m_Granular;
        Clock m_GranularClock;  // runs the grains' spawn grid on the granular's own subdivision, at the rhythm's tempo
        Clock m_RhythmLfoClock; // runs the rhythm LFO's steps on its own subdivision, at the rhythm's tempo
        int m_RhythmLfoStep;    // the rhythm LFO's step playing now, 0 to 15
        int m_RhythmPreviousStep;     // the step before it, which the output slides from while the glide is on
        int m_RhythmStepElapsed;      // samples since the playing step began
        StepPattern m_RhythmLfoLive;  // the rhythm LFO's pattern as it sounds: blended with the outgoing preset's during a crossfade
        Clock m_RhythmLfo2Clock; // runs the second rhythm LFO's steps on its own subdivision, at the rhythm's tempo
        int m_RhythmLfo2Step;    // the second rhythm LFO's step playing now, 0 to 15
        int m_RhythmLfo2PreviousStep;
        int m_RhythmStep2Elapsed;
        StepPattern m_RhythmLfo2Live;
        Clock m_ChordClock; // runs the chord LFO on its own subdivision, at the rhythm's tempo
        Clock m_SliceClock; // runs the slicer layer on its own subdivision, at the rhythm's tempo
        bool m_Gated;       // a route drives the gate, so the gate controls respawning
        Compressor m_Compressor;
        SliceLayer m_Slice;    // the slicer layer: exists once, and glides between presets like the grains
        Reverb m_Reverb;   // the one global reverb, after all the band chains, so its tail is never cut by a preset change
        Equalizer m_EqL;
        Equalizer m_EqR;
        StereoWidener m_Widener;
        Limiter m_Limiter;

        // The modulation matrix: routes every source to its target, once per sample.
        ModMatrix m_Mod;
        Lfo m_Lfo1;                // matrix source: LFO 1, free-running or following the clock
        Lfo m_Lfo2;                // matrix source: LFO 2, free-running or following the clock
        Lfo m_Lfo3;                // matrix source: LFO 3, free-running or following the clock
        Lfo m_Lfo4;                // matrix source: LFO 4, free-running or following the clock
        ChordLfo m_ChordLfo;     // picks the grains' chord
        ChordLfo m_ChordLfoFrom;   // picks the chord for grains that still use the preset being faded out
        ChordLfo.Params m_ChordLfoBase;      // the chord LFO's settings for this block, before the matrix acts on them
        ChordLfo.Params m_ChordLfoFromBase;  // the outgoing preset's chord LFO settings, for the fade
        Chord m_ChordFadeFrom;     // the chord the chord LFO left, which new grains keep picking while a chord change hands over
        bool m_ChordFading;        // true while a chord change is handing over
        float m_ChordFadeElapsed;  // seconds since the chord change
        float m_ChordFadeSeconds;  // how long the handover takes
        Granular.Params m_GrainBase; // the grains' settings for this block, before the LFOs act on them
        Granular.SourceParams m_SourcesBase; // the source settings for this block, before the source LFO acts on them

        // The crossover splits the sound into three bands, each into its own chain.
        // m_ToIsB says which A/B side plays p; the other plays m_From, or is silent. Each chain's
        // untouched copy and arena range let it be reset to silence before it is reused.
        Crossover m_Crossover;
        HighBandChain m_HighA, m_HighB;
        HighBandChain m_HighCleanA, m_HighCleanB;
        int m_HighRangeStartA, m_HighRangeCountA, m_HighRangeStartB, m_HighRangeCountB;
        MidBandChain m_MidA, m_MidB;
        MidBandChain m_MidCleanA, m_MidCleanB;
        int m_MidRangeStartA, m_MidRangeCountA, m_MidRangeStartB, m_MidRangeCountB;
        LowBandChain m_LowA, m_LowB;
        LowBandChain m_LowCleanA, m_LowCleanB;
        int m_LowRangeStartA, m_LowRangeCountA, m_LowRangeStartB, m_LowRangeCountB;
        bool m_ToIsB;
        AudioMemory m_Memory;
        float m_SampleRate;

        // Crossfade state. m_Fade runs 0..1 (1 = none running); m_From is the preset being faded out.
        // A switch waits (m_HasPending) until any running fade has finished and the old chain's tail has been cut.
        Params m_From;
        float m_Fade;
        float m_FadeStep;
        bool m_HasPending;
        Params m_Pending;
        float m_PendingSeconds;
        bool m_Cutting;
        float m_CutGain;

        // SETUP phase: allocate every arena-backed child into the shared arena.
        public GranularTexture(int sampleRate, ref AudioMemory memory, Params p)
        {
            this = default;
            this.p = p;
            var sr = math.max(1f, sampleRate);

            m_SampleRate = sr;
            m_From = p;
            m_Fade = 1f;
            m_CutGain = 1f;

            m_Granular = new Granular(sampleRate, ref memory, p.granular);
            m_GranularClock = new Clock(sampleRate, GridClock(p.rhythm.bpm, p.granular.subdivision));
            m_RhythmLfoClock = new Clock(sampleRate, GridClock(p.rhythm.bpm, p.rhythmLfo.subdivision));
            m_RhythmLfoStep = StepPattern.Steps - 1; // so the first step to start is step 0
            m_RhythmPreviousStep = m_RhythmLfoStep;
            m_RhythmLfoLive = p.rhythmLfo;
            m_RhythmLfo2Clock = new Clock(sampleRate, GridClock(p.rhythm.bpm, p.rhythmLfo2.subdivision));
            m_RhythmLfo2Step = StepPattern.Steps - 1;
            m_RhythmLfo2PreviousStep = m_RhythmLfo2Step;
            m_RhythmLfo2Live = p.rhythmLfo2;
            m_ChordClock = new Clock(sampleRate, GridClock(p.rhythm.bpm, p.chordLfo.subdivision));
            m_SliceClock = new Clock(sampleRate, GridClock(p.rhythm.bpm, p.slicer.subdivision));

            m_Compressor = new Compressor(sampleRate, p.compressor);

            m_Slice = new SliceLayer(sampleRate, ref memory, p.slicer);
            m_Reverb = new Reverb(sampleRate, ref memory, p.reverb);

            m_Crossover = new Crossover(sampleRate, p.crossover);

            // Each band's A/B buffers are allocated back to back, so one arena range covers each pair.
            m_HighRangeStartA = memory.UsedFloats;
            m_HighA = new HighBandChain(sampleRate, ref memory, p.high);
            m_HighRangeCountA = memory.UsedFloats - m_HighRangeStartA;
            m_HighRangeStartB = memory.UsedFloats;
            m_HighB = new HighBandChain(sampleRate, ref memory, p.high);
            m_HighRangeCountB = memory.UsedFloats - m_HighRangeStartB;

            m_MidRangeStartA = memory.UsedFloats;
            m_MidA = new MidBandChain(sampleRate, ref memory, p.mid);
            m_MidRangeCountA = memory.UsedFloats - m_MidRangeStartA;
            m_MidRangeStartB = memory.UsedFloats;
            m_MidB = new MidBandChain(sampleRate, ref memory, p.mid);
            m_MidRangeCountB = memory.UsedFloats - m_MidRangeStartB;

            // The low band has no arena-backed stages, so it allocates nothing.
            m_LowRangeStartA = memory.UsedFloats;
            m_LowA = new LowBandChain(sampleRate, p.low);
            m_LowRangeCountA = memory.UsedFloats - m_LowRangeStartA;
            m_LowRangeStartB = memory.UsedFloats;
            m_LowB = new LowBandChain(sampleRate, p.low);
            m_LowRangeCountB = memory.UsedFloats - m_LowRangeStartB;
            m_HighA.active = true;
            m_MidA.active = true;
            m_LowA.active = true;

            m_EqL = new Equalizer(sampleRate, p.eq);
            m_EqR = new Equalizer(sampleRate, p.eq);

            m_Widener = new StereoWidener(sampleRate, p.widener);
            m_Limiter = new Limiter(sampleRate, ref memory, p.limiter);

            m_Mod = new ModMatrix(p.modMatrix);
            m_Lfo1 = new Lfo(sr, p.lfo1, 0x51ED270Bu);
            m_Lfo2 = new Lfo(sr, p.lfo2, 0x2B7E1516u);
            m_Lfo3 = new Lfo(sr, p.lfo3, 0x6A09E667u);
            m_Lfo4 = new Lfo(sr, p.lfo4, 0x8E5B4C1Du);
            m_ChordLfo = new ChordLfo(p.chordLfo, k_ChordLfoSeed);
            m_ChordLfoFrom = m_ChordLfo;
            m_GrainBase = p.granular;
            m_SourcesBase = p.granular.sources;
        }

        // BIND phase: capture the sealed arena in each arena-backed child.
        public void Bind(AudioMemory memory)
        {
            m_Memory = memory;
            m_Granular.Bind(memory);
            m_Limiter.Bind(memory);
            m_Slice.Bind(memory);
            m_Reverb.Bind(memory);
            m_HighA.Bind(memory);
            m_HighB.Bind(memory);
            m_MidA.Bind(memory);
            m_MidB.Bind(memory);
            m_LowA.Bind(memory);
            m_LowB.Bind(memory);
            m_HighCleanA = m_HighA; m_HighCleanA.active = false;
            m_HighCleanB = m_HighB; m_HighCleanB.active = false;
            m_MidCleanA = m_MidA; m_MidCleanA.active = false;
            m_MidCleanB = m_MidB; m_MidCleanB.active = false;
            m_LowCleanA = m_LowA; m_LowCleanA.active = false;
            m_LowCleanB = m_LowB; m_LowCleanB.active = false;
        }

        // Progress of the preset crossfade, 0..1 (1 = none running); 0 while a switch waits to start.
        public float CrossfadeProgress => m_HasPending ? 0f : m_Fade;

        // True while any of the previous preset's band chains is still ringing out.
        public bool OldTailActive
        {
            get
            {
                var fromHigh = m_ToIsB ? m_HighA : m_HighB;
                var fromMid = m_ToIsB ? m_MidA : m_MidB;
                var fromLow = m_ToIsB ? m_LowA : m_LowB;
                return fromHigh.active || fromMid.active || fromLow.active;
            }
        }

        // The per-block settings glide: moves p toward 'target' by k (0..1).
        // While a crossfade waits to start, the waiting target is replaced instead.
        public void Glide(in Params target, float k)
        {
            if (m_HasPending) m_Pending = target;
            else p = Params.Lerp(p, target, k);
        }

        // Crossfades from the current settings to 'target' over 'seconds' (at least MinCrossfadeSeconds).
        // If a crossfade is still running it is finished first, and the oldest effects tail is cut, each over about 50 ms.
        public void StartCrossfade(in Params target, float seconds)
        {
            m_Pending = target;
            m_PendingSeconds = seconds;
            m_HasPending = true;
            if (m_Fade < 1f) m_FadeStep = math.max(m_FadeStep, 1f / (k_CutSeconds * m_SampleRate));
        }

        // Runs once the previous fade has finished and the old chain is free.
        void BeginCrossfade()
        {
            m_HasPending = false;

            m_From = p;
            p = m_Pending;

            // The free band chains are reset to silence and take the incoming preset.
            // The modulation matrix is shared, so both sides move together and need no hand-over.
            m_ToIsB = !m_ToIsB;
            if (m_ToIsB)
            {
                ResetChain(ref m_HighB, m_HighCleanB, m_HighRangeStartB, m_HighRangeCountB);
                ResetChain(ref m_MidB, m_MidCleanB, m_MidRangeStartB, m_MidRangeCountB);
                ResetChain(ref m_LowB, m_LowCleanB, m_LowRangeStartB, m_LowRangeCountB);
            }
            else
            {
                ResetChain(ref m_HighA, m_HighCleanA, m_HighRangeStartA, m_HighRangeCountA);
                ResetChain(ref m_MidA, m_MidCleanA, m_MidRangeStartA, m_MidRangeCountA);
                ResetChain(ref m_LowA, m_LowCleanA, m_LowRangeStartA, m_LowRangeCountA);
            }

            // The outgoing chord LFO keeps going for the outgoing grains; the incoming preset's starts fresh.
            m_ChordLfoFrom = m_ChordLfo;
            m_ChordLfo = new ChordLfo(p.chordLfo, k_ChordLfoSeed);

            m_Fade = 0f;
            m_FadeStep = 1f / (math.max(MinCrossfadeSeconds, m_PendingSeconds) * m_SampleRate);
            SyncParams();
        }

        void ResetChain(ref HighBandChain chain, in HighBandChain clean, int start, int count)
        {
            chain = clean;
            chain.active = true;
            if (count > 0) UnsafeUtility.MemClear((float*)m_Memory.buffer.GetUnsafePtr() + start, (long)count * sizeof(float));
        }

        void ResetChain(ref MidBandChain chain, in MidBandChain clean, int start, int count)
        {
            chain = clean;
            chain.active = true;
            if (count > 0) UnsafeUtility.MemClear((float*)m_Memory.buffer.GetUnsafePtr() + start, (long)count * sizeof(float));
        }

        void ResetChain(ref LowBandChain chain, in LowBandChain clean, int start, int count)
        {
            chain = clean;
            chain.active = true;
            // No arena range to clear (the low band has no arena-backed stages).
        }

        // Before a waiting switch can start: the running fade must finish, then a still-ringing old chain is cut over ~50 ms.
        void AdvancePending()
        {
            if (m_Fade < 1f) return;
            if (OldTailActive)
            {
                m_Cutting = true;
                return;
            }
            BeginCrossfade();
        }

        // Settings for the stages that exist once: during a crossfade they glide from the old preset to the new one.
        // On/off settings switch at the end of the fade; choice settings are blended by the Lerp above.
        Params SharedParams()
        {
            if (m_Fade >= 1f) return p;
            var k = Ease(m_Fade);
            var shared = k < 0.5f ? Params.Lerp(p, m_From, 1f - k) : Params.Lerp(m_From, p, k);

            // A bypassed preset counts as silent, so the grains fade to or from nothing; bypass itself switches on once the fade is over.
            var fromAmplitude = m_From.granular.bypass ? 0f : m_From.granular.amplitude;
            var toAmplitude = p.granular.bypass ? 0f : p.granular.amplitude;
            shared.granular.amplitude = math.lerp(fromAmplitude, toAmplitude, k);
            shared.granular.bypass = false;
            return shared;
        }

        // Smoothstep: zero speed at both ends of the fade.
        static float Ease(float t) => t * t * (3f - 2f * t);

        // Push the latest params down to every child. Call once per block.
        void SyncParams()
        {
            var shared = SharedParams();

            m_GrainBase = shared.granular;
            m_GrainBase.bypass = p.granular.bypass && m_Fade >= 1f;

            // Chord and reference note cannot be blended: new grains use the incoming ones,
            // or with a chance that falls over the fade, the outgoing ones.
            m_GrainBase.chord = p.granular.chord;
            m_GrainBase.referenceNote = p.granular.referenceNote;
            m_Granular.p = m_GrainBase;

            // The spawn points blend. The reference notes cannot, so they hand over like the chord:
            // new grains use the incoming ones, or with a falling chance the outgoing ones.
            // A reference note left at 0 falls back to the preset's own reference note.

            m_SourcesBase = shared.granular.sources;
            m_SourcesBase.referenceNotes = p.granular.sources.ReferenceNotesOr(p.granular.referenceNote);
            m_Granular.p.sources = m_SourcesBase;
            m_Granular.altReferenceNotes = m_From.granular.sources.ReferenceNotesOr(m_From.granular.referenceNote);
            m_Granular.altChance = m_Fade >= 1f ? 0f : 1f - Ease(m_Fade);
            m_Compressor.p = shared.compressor;
            m_Slice.p = shared.slicer;
            m_EqL.p = shared.eq;
            m_EqR.p = shared.eq;
            m_Widener.p = shared.widener;
            m_Limiter.p = shared.limiter;
            m_Reverb.p = p.reverb;

            // The crossover is shared (exists once) and glides like the other shared stages.
            var cross = shared.crossover;
            cross.bypass = p.crossover.bypass && m_Fade >= 1f;
            m_Crossover.p = cross;

            // Each band's two A/B sides take the matching preset.
            if (m_ToIsB)
            {
                m_HighB.Sync(p.high); m_HighA.Sync(m_From.high);
                m_MidB.Sync(p.mid);   m_MidA.Sync(m_From.mid);
                m_LowB.Sync(p.low);   m_LowA.Sync(m_From.low);
            }
            else
            {
                m_HighA.Sync(p.high); m_HighB.Sync(m_From.high);
                m_MidA.Sync(p.mid);   m_MidB.Sync(m_From.mid);
                m_LowA.Sync(p.low);   m_LowB.Sync(m_From.low);
            }

            // Refresh each modulation wire's LFO from the serialized params.
            // Each LFO outputs an offset around the matching set value (position, length, delay), see Next.
            m_Mod.Sync(p.modMatrix);
            m_RhythmLfoLive = shared.rhythmLfo;
            m_RhythmLfo2Live = shared.rhythmLfo2;
            m_Gated = Reach(p, ModTarget.Gate) > 0f;
            m_Lfo1.p = p.lfo1;
            m_Lfo2.p = p.lfo2;
            m_Lfo3.p = p.lfo3;
            m_Lfo4.p = p.lfo4;
            m_ChordLfoBase = p.chordLfo;
            m_ChordLfoFromBase = m_From.chordLfo;
            m_ChordLfo.p = p.chordLfo;
            m_ChordLfoFrom.p = m_From.chordLfo;

            telemetry.eq = shared.eq;
        }

        // Call once at the top of a render block before the per-sample loop.
        public void BeginBlock()
        {
            SyncParams();
        }

        // PROCESS phase: one stereo sample through the whole chain, with a single source in the first slot.
        public void Next(in SampleSource source, out float left, out float right) => Next(new SourceSet(source), out left, out right);

        // PROCESS phase: one stereo sample through the whole chain. An empty source (length 0) is never played.
        public void Next(in SourceSet sources, out float left, out float right)
        {
            var clock = SectionTimes.Now;
            if (m_HasPending) AdvancePending();
            if (m_Fade < 1f) m_Fade = math.min(1f, m_Fade + m_FadeStep);
            var fade = m_Fade;
            telemetry.crossfade = CrossfadeProgress;

            // The rhythm LFO steps on its own subdivision, at the rhythm's tempo. Its level is the rhythm source.
            m_RhythmLfoClock.p = GridClock(p.rhythm.bpm, p.rhythmLfo.subdivision);
            var clockPosition = m_RhythmLfoClock.SamplePosition; // the LFOs set to follow the clock take their phase from this
            var rhythmSpan = m_RhythmLfoClock.Advance(1);
            if (rhythmSpan.StepAt(0))
            {
                m_RhythmPreviousStep = m_RhythmLfoStep;
                m_RhythmLfoStep = (m_RhythmLfoStep + 1) & (StepPattern.Steps - 1);
                m_RhythmStepElapsed = 0;
            }

            m_RhythmLfo2Clock.p = GridClock(p.rhythm.bpm, p.rhythmLfo2.subdivision);
            var rhythm2Span = m_RhythmLfo2Clock.Advance(1);
            if (rhythm2Span.StepAt(0))
            {
                m_RhythmLfo2PreviousStep = m_RhythmLfo2Step;
                m_RhythmLfo2Step = (m_RhythmLfo2Step + 1) & (StepPattern.Steps - 1);
                m_RhythmStep2Elapsed = 0;
            }

            m_ChordClock.p = GridClock(p.rhythm.bpm, p.chordLfo.subdivision);
            var chordSpan = m_ChordClock.Advance(1);
            var chordStep = chordSpan.StepAt(0);

            m_SliceClock.p = GridClock(p.rhythm.bpm, p.slicer.subdivision);
            var sliceStep = m_SliceClock.Advance(1).StepAt(0);
            var glideProgress = m_RhythmLfoLive.GlideProgress(m_RhythmStepElapsed, m_RhythmLfoClock.SamplesPerStep);
            var stepLevel = m_RhythmLfoLive.Output(m_RhythmLfoStep, m_RhythmPreviousStep, glideProgress);
            if (m_RhythmStepElapsed < int.MaxValue) m_RhythmStepElapsed++;

            var glide2Progress = m_RhythmLfo2Live.GlideProgress(m_RhythmStep2Elapsed, m_RhythmLfo2Clock.SamplesPerStep);
            var stepLevel2 = m_RhythmLfo2Live.Output(m_RhythmLfo2Step, m_RhythmLfo2PreviousStep, glide2Progress);
            if (m_RhythmStep2Elapsed < int.MaxValue) m_RhythmStep2Elapsed++;

            // The modulation matrix: every source is set for this sample, then each route is summed into its target.
            m_Mod.SetSource((int)ModSource.RhythmLfo, stepLevel);
            m_Mod.SetSource((int)ModSource.Lfo1, NextLfo(ref m_Lfo1, clockPosition));
            m_Mod.SetSource((int)ModSource.Lfo2, NextLfo(ref m_Lfo2, clockPosition));
            m_Mod.SetSource((int)ModSource.Lfo3, NextLfo(ref m_Lfo3, clockPosition));
            m_Mod.SetSource((int)ModSource.RhythmLfo2, stepLevel2);
            m_Mod.SetSource((int)ModSource.Lfo4, NextLfo(ref m_Lfo4, clockPosition));
            m_Mod.Compute();

            // 1) Granular source. The matrix offsets move each parameter in its own slider travel.
            // The position target moves the anchor, so all three spawn points shift in unison; the point targets move one point each.
            var src = m_SourcesBase;
            var anchorOffset = Move(src.Anchor, m_Mod, ModTarget.Position) - src.Anchor;
            src.point0.x += anchorOffset + Move(src.PointX(0), m_Mod, ModTarget.Point0) - src.PointX(0);
            src.point1.x += anchorOffset + Move(src.PointX(1), m_Mod, ModTarget.Point1) - src.PointX(1);
            src.point2.x += anchorOffset + Move(src.PointX(2), m_Mod, ModTarget.Point2) - src.PointX(2);
            // The point level targets move each point's own level (the GranularLevel target moves all of them together).
            src.pointLevels = new float3(
                Move(src.EffectivePointLevels.x, m_Mod, ModTarget.Point0Level),
                Move(src.EffectivePointLevels.y, m_Mod, ModTarget.Point1Level),
                Move(src.EffectivePointLevels.z, m_Mod, ModTarget.Point2Level));
            m_Granular.p.sources = src;
            m_Granular.p.grainMs = Move(m_GrainBase.grainMs, m_Mod, ModTarget.Length);
            m_Granular.p.subProbability = Move(m_GrainBase.subProbability, m_Mod, ModTarget.Sub);
            m_Granular.p.thickenProbability = Move(m_GrainBase.thickenProbability, m_Mod, ModTarget.Thicken);
            m_Granular.p.sparkleRate = Move(m_GrainBase.sparkleRate, m_Mod, ModTarget.Sparkle);
            m_Granular.p.stingRate = Move(m_GrainBase.stingRate, m_Mod, ModTarget.Sting);
            m_Granular.p.amplitude = Move(m_GrainBase.amplitude, m_Mod, ModTarget.GranularLevel);
            telemetry.grainMs = m_Granular.p.grainMs;
            telemetry.subLive = m_Granular.p.subProbability;
            telemetry.thickenLive = m_Granular.p.thickenProbability;
            // The chord LFO overrides the grains' chord; bypassed, or on an empty slot, it returns Granular's own chord.
            m_ChordLfo.p.transpose = (int)Move(m_ChordLfoBase.transpose, m_Mod, ModTarget.ChordTranspose);
            var previousSlot = m_ChordLfo.Slot;
            var previousChord = m_Granular.p.chord;
            m_Granular.p.chord = m_ChordLfo.Next(m_GrainBase.chord, chordStep);
            telemetry.chordSlot = m_ChordLfo.Slot;

            // A change to another chord starts a handover: new grains keep picking the chord it left until the fade ends.
            if (previousSlot >= 0 && m_ChordLfo.Slot != previousSlot && m_ChordLfo.p.fadeSteps > 0)
            {
                m_ChordFadeFrom = previousChord;
                m_ChordFadeElapsed = 0f;
                m_ChordFadeSeconds = m_ChordLfo.p.fadeSteps * (float)m_ChordClock.SamplesPerStep / m_SampleRate;
                m_ChordFading = true;
            }
            m_Granular.chordFadeFrom = m_ChordFadeFrom;
            m_Granular.chordFadeChance = ChordFadeChance();

            // The outgoing preset's grains get the same swing around their own points.
            var fromSources = m_From.granular.sources;
            var fromAnchorOffset = Move(fromSources.Anchor, m_Mod, ModTarget.Position) - fromSources.Anchor;
            m_Granular.altPoints = new float3(
                fromSources.PointX(0) + fromAnchorOffset + Move(fromSources.PointX(0), m_Mod, ModTarget.Point0) - fromSources.PointX(0),
                fromSources.PointX(1) + fromAnchorOffset + Move(fromSources.PointX(1), m_Mod, ModTarget.Point1) - fromSources.PointX(1),
                fromSources.PointX(2) + fromAnchorOffset + Move(fromSources.PointX(2), m_Mod, ModTarget.Point2) - fromSources.PointX(2));
            // The outgoing preset's point levels go with its points, so the handover grains sound the way it did.
            // The pan belongs to the points, so the handover grains take the points' pan like any other grain.
            m_Granular.altPointLevels = fromSources.pointLevels;
            m_ChordLfoFrom.p.transpose = (int)Move(m_ChordLfoFromBase.transpose, m_Mod, ModTarget.ChordTranspose);
            m_Granular.altChord = m_ChordLfoFrom.Next(m_From.granular.chord, chordStep);

            // A route to the gate drives it: open while the matrix offset is above 0. With no route, the gate's toggle decides.
            m_Granular.gated = m_Gated || p.granular.gateClosed;
            m_Granular.gateOpen = m_Gated ? m_Mod.Offset((int)ModTarget.Gate) > 0f : !p.granular.gateClosed;
            // The grains ride their own clock: the granular's subdivision at the rhythm's tempo.
            m_GranularClock.p = GridClock(p.rhythm.bpm, p.granular.subdivision);
            m_Granular.stepsPerSecond = (float)(m_SampleRate / m_GranularClock.SamplesPerStep);
            telemetry.gateOpen = !m_Granular.gated || m_Granular.gateOpen;
            sections.Mark(Section.Control, clock);
            m_Granular.Next(sources, out var l, out var r);
            clock = SectionTimes.Now;

            // 1) Compressor, keyed on the louder channel so either side's peaks are caught.
            m_Compressor.Process(math.max(math.abs(l), math.abs(r)), l, r, out l, out r);
            clock = sections.Mark(Section.Dynamics, clock);

            // 2) Crossover: split the grains into low / mid / high bands; the bands recombine to the input exactly.
            m_Crossover.Process(l, r, out var loL, out var loR, out var miL, out var miR, out var hiL, out var hiR);

            // 3) The slicer layer runs before the low band so its level can key the low band's compressor.
            // Part of it (its reverb send) goes into the reverb below, and all of it is summed in before the EQ.
            var sliceCutoff = Move(m_Slice.p.toneFilter.cutoffHz, m_Mod, ModTarget.SliceCutoff);
            m_Slice.p.slicer.amplitude = Move(m_Slice.p.slicer.amplitude, m_Mod, ModTarget.SliceLevel);
            m_Slice.Next(sources.s3, sliceStep, sliceCutoff, out var sliceL, out var sliceR);
            var sliceSend = math.saturate(m_Slice.p.reverbSend);
            var sliceKey = math.max(math.abs(sliceL), math.abs(sliceR));

            // 4) The three band chains: the incoming preset's bands and, while they ring, the outgoing preset's.
            // Each chain is linear, so splitting each band's input by fade and fade-1 keeps the dry sound whole across the fade.
            float hiL2, hiR2, midL2, midR2, loL2, loR2;
            if (m_ToIsB)
            {
                ProcessHighChain(ref m_HighB, ref m_HighA, fade, hiL, hiR, p.high, m_From.high, out hiL2, out hiR2);
                ProcessMidChain(ref m_MidB, ref m_MidA, fade, miL, miR, p.mid, m_From.mid, out midL2, out midR2);
                ProcessLowChain(ref m_LowB, ref m_LowA, fade, sliceKey, loL, loR, p.low, m_From.low, out loL2, out loR2);
            }
            else
            {
                ProcessHighChain(ref m_HighA, ref m_HighB, fade, hiL, hiR, p.high, m_From.high, out hiL2, out hiR2);
                ProcessMidChain(ref m_MidA, ref m_MidB, fade, miL, miR, p.mid, m_From.mid, out midL2, out midR2);
                ProcessLowChain(ref m_LowA, ref m_LowB, fade, sliceKey, loL, loR, p.low, m_From.low, out loL2, out loR2);
            }

            // 5) Per-band trim (dB), the per-band level for the meters, then sum the bands back to unity.
            var tlHigh = math.pow(10f, p.high.trim / 20f);
            var tlMid = math.pow(10f, p.mid.trim / 20f);
            var tlLow = math.pow(10f, p.low.trim / 20f);
            telemetry.highPeakL = math.abs(hiL2 * tlHigh); telemetry.highPeakR = math.abs(hiR2 * tlHigh);
            telemetry.midPeakL = math.abs(midL2 * tlMid); telemetry.midPeakR = math.abs(midR2 * tlMid);
            telemetry.lowPeakL = math.abs(loL2 * tlLow); telemetry.lowPeakR = math.abs(loR2 * tlLow);
            // The applied gain, scaled by the amount, so 1 means no ducking reaches the output.
            var lowComp = m_ToIsB ? m_LowB : m_LowA;
            telemetry.lowCompressorGain = math.lerp(1f, lowComp.compressor.GainReduction, math.saturate(p.low.compressor.amount));
            hiL2 *= tlHigh; hiR2 *= tlHigh;
            midL2 *= tlMid; midR2 *= tlMid;
            loL2 *= tlLow; loR2 *= tlLow;
            var bandL = hiL2 + midL2 + loL2;
            var bandR = hiR2 + midR2 + loR2;
            clock = sections.Mark(Section.Effects, clock);

            // 6) The global reverb, on the bands and the slicer's send, so a preset change never cuts or restarts its tail.
            // Each band feeds the reverb its own share (1 + its reverb send, blended by the crossfade fade) plus the
            // slicer's send, so a band with no send is dry and one with a send colours the reverb.
            // The wet mix is gated by the total send, so with no send anywhere the reverb plays no wet at all.
            // The slicer's send counts only with its level, so a bypassed (silent) layer cannot keep the reverb open.
            var hiSend  = math.saturate(math.lerp(m_From.high.reverbSend, p.high.reverbSend, fade));
            var midSend = math.saturate(math.lerp(m_From.mid.reverbSend,  p.mid.reverbSend,  fade));
            var loSend  = math.saturate(math.lerp(m_From.low.reverbSend,  p.low.reverbSend,  fade));
            var reverbSend = hiSend + midSend + loSend + sliceSend * m_Slice.Level;
            // Gate the wet mix by the total send. Use the preset's own mix as the base each sample (Next runs per sample,
            // so scaling m_Reverb.p.mix in place would compound across the block and decay the reverb to nothing).
            m_Reverb.p.mix = math.saturate(p.reverb.mix * reverbSend);
            var reverbInL = hiL2 * (1f + hiSend) + midL2 * (1f + midSend) + loL2 * (1f + loSend) + sliceL * sliceSend;
            var reverbInR = hiR2 * (1f + hiSend) + midR2 * (1f + midSend) + loR2 * (1f + loSend) + sliceR * sliceSend;
            m_Reverb.Process(reverbInL, reverbInR, out bandL, out bandR);
            bandL += sliceL;
            bandR += sliceR;

            // 7) EQ, on the bands and the slicer together.
            bandL = m_EqL.Process(bandL);
            bandR = m_EqR.Process(bandR);
            postEqSample = (bandL + bandR) * 0.5f;

            // 8) Stereo widener (mid/side). It never changes the mid, so the post-EQ mono sample above is unaffected.
            m_Widener.Process(bandL, bandR, out bandL, out bandR);

            // 9) Limiter: keeps peaks under the ceiling, so the hard clamp below should never bite.
            m_Limiter.Process(bandL, bandR, out bandL, out bandR);

            left = math.clamp(bandL, -1f, 1f);
            right = math.clamp(bandR, -1f, 1f);
            clock = sections.Mark(Section.Finish, clock);

            // Telemetry: the modulation wires write straight into the child params.
            PublishGranularTelemetry();
            m_Mod.Publish(ref telemetry.mod);
            telemetry.rhythmStep = m_RhythmLfoStep;
            telemetry.rhythmLevel = stepLevel;
            telemetry.rhythmStep2 = m_RhythmLfo2Step;
            telemetry.rhythmLevel2 = stepLevel2;
            telemetry.sliceActive = m_Slice.activeSlice;
            telemetry.sliceCount = math.clamp((int)m_Slice.p.slicer.sliceCount, 1, SliceLayer.MaxSlices);
            telemetry.compressorGain = p.compressor.bypass ? 1f : math.lerp(1f, m_Compressor.GainReduction, math.saturate(p.compressor.amount));
            telemetry.limiterGain = m_Limiter.GainReduction;
            sections.Mark(Section.TextureTelemetry, clock);
        }

        // Timing of this block's sections, added up per sample while the block renders.
        // TakeSections returns the block's totals (grain sections included) and starts the next block from zero.
        public SectionTimes sections;

        public SectionTimes TakeSections()
        {
            var taken = sections;
            taken[Section.GrainSetup] = m_Granular.sections[Section.GrainSetup];
            taken[Section.Grains] = m_Granular.sections[Section.Grains];
            taken[Section.GrainTelemetry] = m_Granular.sections[Section.GrainTelemetry];
            sections.Clear();
            m_Granular.sections.Clear();
            return taken;
        }

        // The per-source telemetry as is, plus the overall grain count and scrub range for the views that show one clip.
        void PublishGranularTelemetry()
        {
            telemetry.granular = m_Granular.telemetry;
        }

        // One LFO sample. A free LFO runs at its own rate.
        // One set to follow the clock takes its phase from the clock position, so a cycle lasts one step of its subdivision at the rhythm's tempo.
        float NextLfo(ref Lfo lfo, ulong clockPosition)
        {
            if (!lfo.p.clockSync) return lfo.Next();
            var cycle = Clock.StepSamples(m_SampleRate, p.rhythm.bpm, lfo.p.subdivision);
            return lfo.NextAt((float)math.frac(clockPosition / cycle));
        }

        // Moves a chord handover on by one sample and returns how much new grains still pick the old chord.
        float ChordFadeChance()
        {
            if (!m_ChordFading) return 0f;

            m_ChordFadeElapsed += 1f / m_SampleRate;
            var chance = ChordLfo.HandoverChance(m_ChordFadeElapsed, m_ChordFadeSeconds);
            if (chance <= 0f) m_ChordFading = false;
            return chance;
        }

        void ProcessHighChain(ref HighBandChain to, ref HighBandChain from, float fade, float inL, float inR, in HighBandParams toP, in HighBandParams fromP, out float outL, out float outR)
        {
            to.Process(toP, m_Mod, inL * fade, inR * fade, out var toL, out var toR);
            telemetry.highDelayMs = to.delay.p.delayMs;

            if (!from.active) { outL = toL; outR = toR; return; }
            var keep = 1f - fade;
            from.Process(fromP, m_Mod, inL * keep, inR * keep, out var fromL, out var fromR);
            TailCut(ref from, ref fromL, ref fromR);
            outL = toL + fromL;
            outR = toR + fromR;
        }

        void ProcessMidChain(ref MidBandChain to, ref MidBandChain from, float fade, float inL, float inR, in MidBandParams toP, in MidBandParams fromP, out float outL, out float outR)
        {
            to.Process(toP, m_Mod, inL * fade, inR * fade, out var toL, out var toR);
            if (!from.active) { outL = toL; outR = toR; return; }
            var keep = 1f - fade;
            from.Process(fromP, m_Mod, inL * keep, inR * keep, out var fromL, out var fromR);
            TailCut(ref from, ref fromL, ref fromR);
            outL = toL + fromL;
            outR = toR + fromR;
        }

        void ProcessLowChain(ref LowBandChain to, ref LowBandChain from, float fade, float key, float inL, float inR, in LowBandParams toP, in LowBandParams fromP, out float outL, out float outR)
        {
            to.Process(toP, m_Mod, key, inL * fade, inR * fade, out var toL, out var toR);
            if (!from.active) { outL = toL; outR = toR; return; }
            var keep = 1f - fade;
            from.Process(fromP, m_Mod, key, inL * keep, inR * keep, out var fromL, out var fromR);
            TailCut(ref from, ref fromL, ref fromR);
            outL = toL + fromL;
            outR = toR + fromR;
        }

        // Cutting the old tail so a waiting switch can start, then stopping a silent tail. One per band chain.
        void TailCut(ref HighBandChain chain, ref float l, ref float r)
        {
            if (m_Cutting)
            {
                m_CutGain = math.max(0f, m_CutGain - 1f / (k_CutSeconds * m_SampleRate));
                l *= m_CutGain;
                r *= m_CutGain;
                if (m_CutGain <= 0f)
                {
                    chain.active = false;
                    m_Cutting = false;
                    m_CutGain = 1f;
                }
            }
            else if (m_Fade >= 1f)
            {
                if (math.max(math.abs(l), math.abs(r)) < k_SilenceLevel)
                {
                    if (++chain.quietSamples > k_SilenceSeconds * m_SampleRate) chain.active = false;
                }
                else
                {
                    chain.quietSamples = 0;
                }
            }
        }

        void TailCut(ref MidBandChain chain, ref float l, ref float r)
        {
            if (m_Cutting)
            {
                m_CutGain = math.max(0f, m_CutGain - 1f / (k_CutSeconds * m_SampleRate));
                l *= m_CutGain;
                r *= m_CutGain;
                if (m_CutGain <= 0f)
                {
                    chain.active = false;
                    m_Cutting = false;
                    m_CutGain = 1f;
                }
            }
            else if (m_Fade >= 1f)
            {
                if (math.max(math.abs(l), math.abs(r)) < k_SilenceLevel)
                {
                    if (++chain.quietSamples > k_SilenceSeconds * m_SampleRate) chain.active = false;
                }
                else
                {
                    chain.quietSamples = 0;
                }
            }
        }

        void TailCut(ref LowBandChain chain, ref float l, ref float r)
        {
            if (m_Cutting)
            {
                m_CutGain = math.max(0f, m_CutGain - 1f / (k_CutSeconds * m_SampleRate));
                l *= m_CutGain;
                r *= m_CutGain;
                if (m_CutGain <= 0f)
                {
                    chain.active = false;
                    m_Cutting = false;
                    m_CutGain = 1f;
                }
            }
            else if (m_Fade >= 1f)
            {
                if (math.max(math.abs(l), math.abs(r)) < k_SilenceLevel)
                {
                    if (++chain.quietSamples > k_SilenceSeconds * m_SampleRate) chain.active = false;
                }
                else
                {
                    chain.quietSamples = 0;
                }
            }
        }


    }
}
