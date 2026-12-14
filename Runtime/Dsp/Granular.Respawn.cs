using Dffrnt.AudioKore.Sources;
using Unity.Collections;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // STARTING GRAINS. Each new grain takes a free slot here. TrySpawn picks its source and position,
    // then Spawn picks its length, pitch, direction, and the level and pan of its spawn point.
    public unsafe partial struct Granular
    {
        // Starts a new grain in a free slot. When every slot is busy, the spawn is dropped and counted in telemetry.
        // 'baseParams' is the Params to build from (normally p; the stochastic events pass a copy with their own length/spread).
        // 'pointIndex' picks which of the three spawn points this grain uses (its x is the position, its y the source);
        // 'handover' lets a normal grain take the outgoing preset's chord/position/notes;
        // 'advance' feeds the chord voice turn (0 here for the stochastic events).
        // Returns the slot, or -1 when the pool was full.
        int BeginGrain(int pointIndex, bool handover, int advance, in Params baseParams)
        {
            if (freeCount == 0)
            {
                telemetry.droppedSpawns++;
                return -1;
            }

            var slot = m_Free[--freeCount];
            m_Active[activeCount++] = slot;
            ref var grain = ref m_Grains[slot];
            grain.active = true;
            grain.phase = 0f;

            var settings = baseParams;
            var referenceNotes = baseParams.sources.ReferenceNotesOr(baseParams.referenceNote);
            var pointX = baseParams.sources.PointX(pointIndex);
            var pointY = baseParams.sources.PointY(pointIndex);
            if (handover && altChance > 0f && NextRandom() < altChance)
            {
                settings.chord = altChord;
                pointX = altPoints[pointIndex];
                settings.sources.pointLevels = altPointLevels;
                referenceNotes = altReferenceNotes;
            }
            else if (chordFadeChance > 0f && NextRandom() < chordFadeChance)
            {
                settings.chord = chordFadeFrom;
            }

            var source = PickSource(pointY);
            grain.source = source;
            grain.point = pointIndex;
            settings.referenceNote = referenceNotes[source];

            // The point's x is a position on the shared timeline. Turn it into a fraction of the chosen source, which repeats to fill the timeline.
            // It may land just past the clip's last sample, and Spawn keeps the grain inside the clip.
            var length = m_Lengths[source];
            var position = SourcePosition(pointX, TimelineLength(m_Lengths), length);

            Spawn(ref grain, length, advance, settings, position, sampleRate, ref rng);

            // Next refreshes every grain's gain if the amplitude, the point levels or the window changed this sample, so this only has to be right otherwise.
            // The pan gains are set by the play loop each sample from the point's pan, and this grain joins it on its first pass.
            grain.gain = math.min(1f, m_GainAmplitude * settings.sources.EffectivePointLevels[pointIndex] * grain.ampGain) * m_GainInvMean;
            return slot;
        }

        // Normal grains spawn at one of the three points in turn (round-robin); the stochastic events use a random point.
        void TrySpawn() => BeginGrain(m_Spawns % 3, true, m_Spawns++, p);

        // A one-shot glinting grain: short, bright, at a random point (see Sparkle in the idea notes).
        // Spawns one grain with a tightened length and a small level lift.
        void TrySparkle()
        {
            var baseParams = p;
            baseParams.grainMs = 5f + 25f * NextRandom(); // 5..30 ms
            baseParams.spreadMs = 0f; // no jitter: the glint sits exactly where it lands
            baseParams.reverseProbability = 0f; // forward only

            var slot = BeginGrain((int)(NextRandom() * 3), false, 0, baseParams);
            if (slot < 0) return;
            ref var grain = ref m_Grains[slot];
            grain.boost *= 1.25f;
            grain.gain *= 1.25f;
        }

        // A percussive burst: a few short, tightly-placed grains on a random chord note (see Sting in the idea notes).
        void TrySting()
        {
            var baseParams = p;
            baseParams.grainMs = 15f + 35f * NextRandom(); // 15..50 ms
            baseParams.spreadMs = 4f; // a tight cluster around the event position
            baseParams.reverseProbability = 0f; // forward only

            // A random chord note anchors the burst; the grains take turns around it.
            var voices = math.max(1, p.chord.Count);
            var anchor = voices > 1 ? (int)(NextRandom() * voices) : 0;

            var count = 2 + (int)(NextRandom() * 3); // 2..4 grains
            var pointIndex = (int)(NextRandom() * 3); // the burst's point
            for (var i = 0; i < count; i++)
            {
                BeginGrain(pointIndex, false, anchor + i, baseParams);
            }
        }

        // Picks a source by its chance for a blend height y. With only one source there is nothing to pick, so no random number is drawn.
        int PickSource(float y)
        {
            var only = -1;
            var present = 0;
            for (var s = 0; s < Sources; s++)
            {
                if (m_Lengths[s] <= 0) continue;
                only = s;
                present++;
            }
            if (present <= 1) return math.max(0, only);

            var chances = PointChances(y, m_Lengths, p.sourceCount);
            var u = NextRandom();
            var last = only;
            var sum = 0f;
            for (var s = 0; s < Sources; s++)
            {
                if (chances[s] <= 0f) continue;
                last = s;
                sum += chances[s];
                if (u < sum) return s;
            }
            return last; // rounding left a sliver at the top
        }

        // Starts a fresh grain from p at 'position' (a fraction of the grain's source, 0..1).
        // 'voice' is the spawn count, so the chord voices take turns in order.
        static void Spawn(ref Grain grain, int sourceLength, int voice, in Params p, float position, float sampleRate, ref uint rng)
        {
            var last = math.max(0, sourceLength - 1);

            var grainMs = math.clamp(p.grainMs * math.exp(LogLengthSpread(p.grainMsSpreadOctaves) * (NextRandom(ref rng) * 2f - 1f)), MinGrainMs, MaxGrainMs);

            // A sub grain plays the chord's lowest note, folded down below the sub ceiling (see Params.SubNote).
            var voices = p.VoiceCount;
            var isSub = NextRandom(ref rng) < p.subProbability;
            var reference = p.referenceNote == 0 ? 60 : p.referenceNote;
            var semitone = isSub ? p.SubNote() - reference : p.PitchOffset(voice % voices);

            // Thicken: some other grains play their own note whole octaves up or down.
            // No random numbers are drawn while it is off, so the grain pattern is unchanged then.
            var shift = 0;
            if (!isSub && p.thickenProbability > 0f && NextRandom(ref rng) < p.thickenProbability) shift = ThickenSemitones(NextRandom(ref rng), p.thickenOctaves, p.thickenInterval);

            var rate = p.rate * math.pow(2f, (semitone + shift) / 12f);
            grain.rate = rate;

            // Normal grains read grainMs of source, so pitch also changes how long they last.
            // A sub grain is pitched far down, which would stretch it by the same factor, so it reads a shorter stretch of source
            // instead and lasts exactly grainMs.
            // A thicken grain reads a stretch scaled by its shift, so it lasts as long as the same grain would without it.
            var lengthScale = isSub ? rate : math.exp2(shift / 12f);
            var samples = math.max(1f, grainMs * 0.001f * sampleRate * lengthScale);
            grain.samples = samples;

            // A grain reads a FIXED source window [start, start+samples]. Pitch = how fast
            // the read head crosses that window: phase advances by rate/samples per output
            // sample, so it reaches the window end (phase = 1) after samples/rate output
            // samples. Higher rate -> crosses faster -> higher pitch AND shorter grain.
            // The head never leaves the window.
            grain.inc = rate / samples;

            var dir = NextRandom(ref rng) < p.reverseProbability ? -1f : 1f;
            grain.dir = dir;

            // The window is exactly 'samples' wide regardless of pitch. Forward, the head starts at the
            // window's beginning; reverse, it starts at the window's END, so a reversed grain plays back
            // from position+length to position. Either way the window stays inside the buffer.
            var span = math.min(samples, last);

            var center = position * last;
            var jitter = (NextRandom(ref rng) * 2f - 1f) * p.spreadMs * 0.001f * sampleRate;
            var start = center + jitter;

            grain.start = dir > 0f
                ? math.clamp(start, 0f, last - span)
                : math.clamp(start + span, span, last);

            // The grain's pan comes from its spawn point, set by the play loop each sample.
            grain.boost = 1f;
            grain.ampU = NextRandom(ref rng) * 2f - 1f;
            grain.ampGain = math.exp(LogLevelSpread(p.amplitudeSpreadDb) * grain.ampU);
        }

        // Maps u (0..1) evenly onto the octave shifts -range..-1 and +1..+range (range is clamped to 1..MaxThickenOctaves).
        public static int PickOctave(float u, int range)
        {
            range = math.clamp(range, 1, MaxThickenOctaves);
            var index = math.min((int)(u * 2 * range), 2 * range - 1);
            return index < range ? index - range : index - range + 1;
        }

        // The semitone shift of a thicken grain, from u (0..1).
        // Octave: +-12 per octave step. Fifth: +7 or -5 (a fifth up, a fourth down), plus 12 per further octave step.
        // OctaveAndFifth: the lower half of u picks an octave shift, the upper half a fifth shift.
        public static int ThickenSemitones(float u, int range, ThickenInterval interval)
        {
            if (interval == ThickenInterval.OctaveAndFifth)
            {
                var half = u * 2f;
                return half < 1f ? 12 * PickOctave(half, range) : FifthShift(PickOctave(half - 1f, range));
            }
            var octave = PickOctave(u, range);
            return interval == ThickenInterval.Fifth ? FifthShift(octave) : 12 * octave;
        }

        // Step +1 is a fifth up (+7), -1 a fourth down (-5); each further step adds an octave in the same direction.
        static int FifthShift(int step) => step > 0 ? 7 + 12 * (step - 1) : -5 - 12 * (-step - 1);
    }
}
