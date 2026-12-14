using Dffrnt.AudioKore.Sources;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // PLAYING. Each sample, the spawn clock may start new grains, and every active grain adds its slice of a source to the output.
    // A grain that reaches the end of its window frees its slot. Starting a grain is in Granular.Respawn.cs.
    public unsafe partial struct Granular
    {
        // PROCESS phase: one stereo sample with a single source in the first slot.
        public void Next(in SampleSource source, out float left, out float right) => Next(new SourceSet(source), out left, out right);

        public void Next(in SourceSet sources, out float left, out float right)
        {
            left = 0f;
            right = 0f;

            // Click-free bypass. Granular is a generator, so bypass fades to silence and (once silent) skips grain synthesis entirely.
            var bypassTarget = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(bypassTarget)) return;

            var clock = SectionTimes.Now;

            // Only the first 'sourceCount' sources are played. The rest are treated as empty.
            var sourceCount = math.clamp(p.sourceCount, 1, Sources);
            m_Lengths = sources.Lengths;
            for (var s = sourceCount; s < Sources; s++) m_Lengths[s] = 0;
            if (math.cmax(m_Lengths) <= 0) return;

            var src = stackalloc float*[Sources];
            src[0] = SourcePointer(sources.s0.ActiveBuffer, ref m_Lengths.x);
            src[1] = SourcePointer(sources.s1.ActiveBuffer, ref m_Lengths.y);
            src[2] = SourcePointer(sources.s2.ActiveBuffer, ref m_Lengths.z);
            src[3] = SourcePointer(sources.s3.ActiveBuffer, ref m_Lengths.w);

            var g = m_Grains;
            var window = m_Window;

            telemetry.liveSubdivision = p.subdivision;
            telemetry.liveGrainsPerStep = p.grainsPerStep;
            telemetry.liveStepsPerSecond = stepsPerSecond;

            // The spawn clock runs only while the gate is open, so a closed gate holds the rate's place instead of Starting grains.
            // The grains ride the owner's clock (stepsPerSecond), and the rate is clamped so an old or out-of-range value
            // cannot stop the grains or flood the pool.
            if (Spawning)
            {
                var grainsPerSecond = math.clamp(math.max(MinGrainsPerStep, p.grainsPerStep) * stepsPerSecond, 0f, MaxGrainsPerSecond);
                m_SpawnClock += grainsPerSecond / sampleRate;
                while (m_SpawnClock >= 1f)
                {
                    m_SpawnClock -= 1f;
                    TrySpawn();
                }

                // Stochastic one-shots ride the same gate. Each rate is clamped and only draws randomness when it is on (non-zero),
                // so a rate of 0 leaves the rng stream and the grain pattern exactly as before.
                m_SparkleClock += math.clamp(p.sparkleRate, 0f, MaxSparkleRate) / sampleRate;
                while (m_SparkleClock >= 1f)
                {
                    m_SparkleClock -= 1f;
                    TrySparkle();
                }

                m_StingClock += math.clamp(p.stingRate, 0f, MaxStingRate) / sampleRate;
                while (m_StingClock >= 1f)
                {
                    m_StingClock -= 1f;
                    TrySting();
                }
            }

            EnsureWindowTable(p.windowShape, window);
            // The window mean normalises a grain to the source's *average* level, which leaves its peaks at 1/mean
            // (2x for a Hann window), so the cloud constantly rides the limiter and the hard clamp. Halving the gain
            // (-6 dB) calibrates a grain to the source's peak level instead, so a typical source stays under the ceiling.
            var invMean = 0.5f / m_TableMean;

            var sumL = 0f;
            var sumR = 0f;

            // The auto pan belongs to the points, not the grains: each point swings left and right of its
            // centre at its rate, and every grain started from it sits at the point's pan for this sample,
            // so the grains of a point move together in the stereo field. The shared phase keeps running
            // even while no grains sound, so the motion never restarts.
            var panStep = 2f * math.PI / sampleRate;
            m_PanPhases = m_PanPhases + new float3(p.sources.PointPanRate(0), p.sources.PointPanRate(1), p.sources.PointPanRate(2)) * panStep;
            var pointPans = math.clamp(
                new float3(p.sources.PointPanCenter(0), p.sources.PointPanCenter(1), p.sources.PointPanCenter(2))
                + new float3(p.sources.PointPanDepth(0), p.sources.PointPanDepth(1), p.sources.PointPanDepth(2)) * math.sin(m_PanPhases),
                -1f, 1f);

            // The level centre and the per-point levels are read live each sample and the spread refreshes
            // every grain's gain when any of them changes. Any of the sliders therefore takes effect at once
            // instead of on the next grain.
            var amplitude = math.saturate(p.amplitude);
            var pointLevels = p.sources.EffectivePointLevels;
            // Each grain keeps its whole level in grain.gain, so the grain loop does not rebuild it every sample.
            var spreadChanged = p.amplitudeSpreadDb != cachedAmplitudeSpreadDb;
            var levelsChanged = math.any(pointLevels != m_GainPointLevels);
            if (spreadChanged || levelsChanged || amplitude != m_GainAmplitude || invMean != m_GainInvMean)
            {
                var logSpread = LogLevelSpread(p.amplitudeSpreadDb);
                for (var j = 0; j < activeCount; j++)
                {
                    ref var grain = ref g[m_Active[j]];
                    if (spreadChanged) grain.ampGain = math.exp(logSpread * grain.ampU);
                    var pointLevel = grain.point <= 1 ? (grain.point == 0 ? pointLevels.x : pointLevels.y) : pointLevels.z;
                    grain.gain = math.min(1f, amplitude * pointLevel * grain.ampGain) * invMean;
                }
                cachedAmplitudeSpreadDb = p.amplitudeSpreadDb;
                m_GainPointLevels = pointLevels;
                m_GainAmplitude = amplitude;
                m_GainInvMean = invMean;
            }

            clock = sections.Mark(Section.GrainSetup, clock);

            // Track the span of source positions the grains read from, per source, so the editor can show the scrub range.
            var trackRange = (m_RangeCounter++ & (RangeTrackInterval - 1)) == 0;

            // Plain memory rather than a float4, because each grain indexes these by its source.
            var minPos = stackalloc float[Sources];
            var maxPos = stackalloc float[Sources];
            for (var s = 0; s < Sources; s++)
            {
                minPos[s] = float.MaxValue;
                maxPos[s] = 0f;
            }

            // Only the sounding grains are visited. Freeing one moves the last sounding grain into its place, so k stays put.
            var sounding = 0;
            var k = 0;
            while (k < activeCount)
            {
                ref var grain = ref g[m_Active[k]];

                // A grain whose source has gone empty is freed. New grains pick a source that is still there.
                var source = grain.source;
                var length = m_Lengths[source];
                if (length <= 0)
                {
                    Free(k);
                    continue;
                }

                var phase = grain.phase;
                var w = window[(int)(phase * (WindowTableSize - 1))];

                // phase is the grain's progress across its fixed window [0,1). The read
                // head is start + phase*samples, so it never leaves the window; pitch is
                // in the advance speed (grain.inc = rate/samples), not the read formula.
                var readPos = grain.start + grain.dir * phase * grain.samples;
                var sample = ReadLinear(src[source], length, readPos) * w * grain.gain;

                // The grain sits at its point's pan for this sample (all grains of a point move together in the stereo field).
                var pan = grain.point <= 1 ? (grain.point == 0 ? pointPans.x : pointPans.y) : pointPans.z;
                var theta = (pan * 0.5f + 0.5f) * (0.5f * math.PI);
                grain.gainL = math.cos(theta) * grain.boost;
                grain.gainR = math.sin(theta) * grain.boost;

                sumL += sample * grain.gainL;
                sumR += sample * grain.gainR;
                if (trackRange)
                {
                    minPos[source] = math.min(minPos[source], readPos);
                    maxPos[source] = math.max(maxPos[source], readPos);
                }

                phase += grain.inc;
                grain.phase = phase;
                sounding++;

                // Grain reached the end of its window. The window envelope is zero here, so
                // freeing the slot now is click-free. The slot is reused by the next spawn.
                if (phase >= 1f) Free(k);
                else k++;
            }

            clock = sections.Mark(Section.Grains, clock);

            telemetry.grainUpdates += sounding;
            if (sounding > telemetry.peakGrains) telemetry.peakGrains = sounding;

            // Each grain was already divided by its window's mean gain above.
            // Only the grains that sound count, so a burst of grains is as loud as a full cloud.
            var norm = math.rsqrt(math.max(1, sounding));
            var mix = m_Fade.Next(bypassTarget);
            left = sumL * norm * mix;
            right = sumR * norm * mix;

            // Publish telemetry. Positions are normalized to 0..1 of each source so the editor can draw them over a 0..1 waveform.
            telemetry.position = p.sources.Anchor;
            telemetry.pointPositions = new float3(p.sources.point0.x, p.sources.point1.x, p.sources.point2.x);
            telemetry.grainCount = sounding;
            for (var s = 0; s < Sources && trackRange; s++)
            {
                var last = math.max(1f, m_Lengths[s] - 1);
                var used = maxPos[s] >= minPos[s];
                telemetry.minGrainPosition[s] = used ? math.saturate(minPos[s] / last) : 0f;
                telemetry.maxGrainPosition[s] = used ? math.saturate(maxPos[s] / last) : 0f;
            }

            sections.Mark(Section.GrainTelemetry, clock);
        }

        // Frees the grain at position k of the active list and returns its slot to the free stack.
        void Free(int k)
        {
            var slot = m_Active[k];
            m_Grains[slot].active = false;
            m_Free[freeCount++] = slot;
            m_Active[k] = m_Active[--activeCount];
        }

        internal static float ReadLinear(float* buffer, int length, float position)
        {
            // Most reads are already inside the buffer, so the divide and floor only run when a read has to wrap.
            if (position >= length || position < 0f)
            {
                position -= math.floor(position / length) * length;
                if (position >= length || position < 0f) position = 0f;
            }

            var floored = (int)position;
            var fraction = position - floored;
            var next = floored + 1 < length ? floored + 1 : 0;

            return math.lerp(buffer[floored], buffer[next], fraction);
        }

        static float Hann(float phase01)
        {
            return 0.5f * (1f - math.cos(2f * math.PI * phase01));
        }

        internal static float Window(float phase01, float shape)
        {
            var hann = Hann(phase01);

            if (shape < 0f)
            {
                var k = 1f - 7f * shape;
                return math.pow(hann, k);
            }

            if (shape > 0f)
            {
                var taper = math.lerp(1f, 0.05f, shape);
                var half = taper * 0.5f;

                if (phase01 < half) return Hann(phase01 / taper);
                if (phase01 > 1f - half) return Hann((phase01 - (1f - taper)) / taper);

                return 1f;
            }

            return hann;
        }

        void EnsureWindowTable(float shape, float* window)
        {
            if (m_TableValid && m_TableShape == shape) return;

            var sum = 0f;
            for (var i = 0; i < WindowTableSize; i++)
            {
                var w = Window((i + 0.5f) / WindowTableSize, shape);
                window[i] = w;
                sum += w;
            }

            m_TableMean = math.max(1e-3f, sum / WindowTableSize);
            m_TableShape = shape;
            m_TableValid = true;
        }

        // The read pointer of a source. A source with no buffer (not created, or disposed) counts as empty: its length is cleared,
        // so no grain reads a null pointer.
        static unsafe float* SourcePointer(NativeArray<float> buffer, ref int length)
        {
            if (length <= 0) return null;
            var pointer = buffer.IsCreated ? (float*)buffer.GetUnsafeReadOnlyPtr() : null;
            if (pointer == null) length = 0;
            return pointer;
        }

        // For tests: grain i's playback rate, length in output samples, and pan gains.
        // Returns false when the slot is free, in which case the other values are not meaningful.
        internal bool GrainInfo(int i, out float rate, out float lengthSamples, out float gainL, out float gainR)
        {
            var grain = m_Grains[i];
            rate = grain.rate;
            lengthSamples = 1f / grain.inc;
            gainL = grain.gainL;
            gainR = grain.gainR;
            return grain.active;
        }
    }
}
