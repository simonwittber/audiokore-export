using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Sources;
using NUnit.Framework;
using Unity.Collections;

namespace Dffrnt.AudioKore.Tests
{
    public class SliceLayerTests
    {
        const int SampleRate = 48000;
        const int StepSamples = 4800;   // a rhythm step every 100 ms
        const int SliceCount = 100;     // 2 s of source, so each slice is 20 ms (960 samples)
        const int SliceSamples = 960;

        // Three tones: low, mid, and high, so the low band has content for the slicer duck and the cutoff tests.
        static float Tone(int i)
        {
            var t = (double)i / SampleRate;
            return 0.3f * (float)(System.Math.Sin(2.0 * System.Math.PI * 80.0 * t) + System.Math.Sin(2.0 * System.Math.PI * 800.0 * t) + System.Math.Sin(2.0 * System.Math.PI * 6000.0 * t));
        }

        static SliceLayer.Params ActiveParams(float cutoffHz)
        {
            var p = SliceLayer.Params.Default;
            p.bypass = false;
            p.slicer.sliceCount = SliceCount;
            p.slicer.attackMs = 0f;
            p.slicer.releaseMs = 0f;
            p.toneFilter.cutoffHz = cutoffHz;
            return p;
        }

        // Runs the layer for 'steps' rhythm steps, a step starting every StepSamples, and returns every sample.
        static float[] Run(SliceLayer.Params p, int steps)
        {
            var table = new NativeArray<float>(SampleRate * 2, Allocator.Persistent);
            var memory = new AudioMemory(1000000, Allocator.Persistent);
            try
            {
                for (var i = 0; i < table.Length; i++) table[i] = Tone(i);
                var source = new SampleSource(table, default, 0, table.Length);

                var layer = new SliceLayer(SampleRate, ref memory, p);
                memory.Seal();
                layer.Bind(memory);

                var output = new float[steps * StepSamples];
                for (var i = 0; i < output.Length; i++)
                {
                    layer.Next(source, i % StepSamples == 0, p.toneFilter.cutoffHz, out var left, out _);
                    output[i] = left;
                }
                return output;
            }
            finally
            {
                table.Dispose();
                memory.Dispose();
            }
        }

        // The summed absolute level of 'count' samples from 'start'.
        static float Level(float[] samples, int start, int count)
        {
            var total = 0f;
            for (var i = start; i < start + count; i++) total += System.Math.Abs(samples[i]);
            return total;
        }

        [Test]
        public void ABypassedLayerIsSilent()
        {
            var p = ActiveParams(8000f);
            p.bypass = true;
            var output = Run(p, 3);

            Assert.AreEqual(0f, Level(output, 0, output.Length), 0f);
        }

        [Test]
        public void AnActiveLayerPlaysTheFirstSlice()
        {
            var output = Run(ActiveParams(20000f), 2);

            Assert.Greater(Level(output, 0, SliceSamples), 1f);
        }

        [Test]
        public void EveryStepFiresASlice()
        {
            var output = Run(ActiveParams(20000f), 3);

            Assert.Greater(Level(output, StepSamples, SliceSamples), 1f, "the second step plays a slice");
            Assert.Greater(Level(output, 2 * StepSamples, SliceSamples), 1f, "the third step plays a slice");
        }

        [Test]
        public void ALowCutoffRemovesTheHighTone()
        {
            var open = Level(Run(ActiveParams(20000f), 2), 0, SliceSamples);
            var closed = Level(Run(ActiveParams(300f), 2), 0, SliceSamples);

            Assert.Less(closed, open * 0.8f);
        }

        // The whole texture, with the grains bypassed so only the slicer layer sounds. The 4th source feeds the layer.
        static float[] RenderTexture(GranularTexture.Params p)
        {
            var table = new NativeArray<float>(SampleRate * 2, Allocator.Persistent);
            var memory = new AudioMemory(4000000, Allocator.Persistent);
            try
            {
                for (var i = 0; i < table.Length; i++) table[i] = Tone(i);
                var source = new SampleSource(table, default, 0, table.Length);
                var sources = new SourceSet(source, default, default, source);

                var texture = new GranularTexture(SampleRate, ref memory, p);
                memory.Seal();
                texture.Bind(memory);

                const int block = 512;
                var output = new float[(SampleRate / 2) / block * block]; // half a second is enough to see the difference
                for (var start = 0; start < output.Length; start += block)
                {
                    texture.BeginBlock();
                    for (var i = start; i < start + block; i++)
                    {
                        texture.Next(sources, out var left, out _);
                        output[i] = left;
                    }
                }
                return output;
            }
            finally
            {
                table.Dispose();
                memory.Dispose();
            }
        }

        static GranularTexture.Params SliceTexture()
        {
            var p = GranularTexture.Params.Default;
            p.granular.bypass = true;
            p.rhythmLfo.subdivision = Subdivision.Sixteenth;
            p.slicer = ActiveParams(2000f);
            p.slicer.subdivision = Subdivision.Sixteenth;
            p.lfo1.rateHz = 5f;
            return p;
        }

        [Test]
        public void ASlowerSubdivisionFiresLessOften()
        {
            var fast = SliceTexture();
            var slow = SliceTexture();
            slow.slicer.subdivision = Subdivision.Whole;

            var fastOutput = RenderTexture(fast);
            var slowOutput = RenderTexture(slow);

            Assert.Greater(Level(fastOutput, 0, fastOutput.Length), Level(slowOutput, 0, slowOutput.Length) * 2f);
        }

        [Test]
        public void AClockSyncedLfoMovesTheCutoffDifferentlyFromAFreeOne()
        {
            var free = SliceTexture();
            free.modMatrix.SetRoute(0, (int)GranularTexture.ModSource.Lfo1, (int)GranularTexture.ModTarget.SliceCutoff, 1f);
            var synced = free;
            synced.lfo1.clockSync = true;
            synced.lfo1.subdivision = Subdivision.Quarter; // 2 Hz at 120 bpm, against the free LFO's 5 Hz

            var a = RenderTexture(free);
            var b = RenderTexture(synced);
            var difference = 0f;
            for (var i = 0; i < a.Length; i++) difference += System.Math.Abs(a[i] - b[i]);

            Assert.Greater(difference / a.Length, 1e-4f);
        }

        [Test]
        public void TheTextureSumsInTheSlicerLayer()
        {
            var bypassed = SliceTexture();
            bypassed.slicer.bypass = true;

            var silent = RenderTexture(bypassed);
            var sounding = RenderTexture(SliceTexture());

            // The bypassed grains fade out over their first milliseconds and leave a short reverb tail, so the check compares levels.
            const int settled = 4800;
            var silentLevel = Level(silent, settled, silent.Length - settled);
            var soundingLevel = Level(sounding, settled, sounding.Length - settled);
            Assert.Greater(soundingLevel, 1f);
            Assert.Less(silentLevel, soundingLevel * 0.1f);
        }

        [Test]
        public void ASliceReverbSendAddsToTheReverb()
        {
            var dry = SliceTexture();
            dry.reverb.mix = 1f;
            var sent = dry;
            sent.slicer.reverbSend = 1f;

            var a = RenderTexture(dry);
            var b = RenderTexture(sent);
            var difference = 0f;
            for (var i = 0; i < a.Length; i++) difference += System.Math.Abs(a[i] - b[i]);

            Assert.Greater(difference / a.Length, 1e-4f);
        }

        [Test]
        public void TheLoopPercentageLatchesSlicesByChance()
        {
            // 0%: every slice plays once and falls silent — the tail after the last trigger is
            // silence. 100%: every slice latches, so the tone keeps sounding through the tail.
            var once = ActiveParams(8000f);
            once.slicer.loop = 0f;
            var latched = ActiveParams(8000f);
            latched.slicer.loop = 1f;

            const int steps = 10;
            var a = Run(once, steps);
            var b = Run(latched, steps);

            // The last trigger fires at (steps - 1) * StepSamples and its slice lasts
            // SliceSamples; from there the 0% run has only the filter's ring-out left,
            // while the 100% run keeps the tone latching.
            var tailStart = (steps - 1) * StepSamples + SliceSamples;
            var aTail = Level(a, tailStart, a.Length - tailStart);
            var bTail = Level(b, tailStart, b.Length - tailStart);
            Assert.Less(aTail, 0.01f * bTail,
                $"with the loop at 0% every slice plays once (0% tail {aTail:0.000}, 100% tail {bTail:0.000})");
            Assert.Greater(bTail, 1f, "with the loop at 100% every slice latches");
        }

        // The low band's compressor keys off the slicer: with the amount on and the slicer sounding,
        // its gain dips below 1; with the amount off it stays at 1.
        [Test]
        public void TheSlicerDucksTheLowBand()
        {
            var p = SliceTexture();
            p.granular.bypass = false;
            p.mid.chorus.bypass = true;
            p.high.delay.bypass = true;
            p.high.flanger.bypass = true;
            p.low.compressor.makeupDb = 0f;
            p.low.compressor.thresholdDb = -40f;
            p.low.compressor.ratio = 20f;

            var minGainDucked = MinLowGain(p, 1f);
            var minGainOff = MinLowGain(p, 0f);

            Assert.Less(minGainDucked, 0.9f, "the slicer's level should duck the low band");
            Assert.AreEqual(1f, minGainOff, 1e-6f, "with no amount the low band is untouched");
        }

        // Renders the texture and returns the lowest low-band compressor gain seen.
        static float MinLowGain(GranularTexture.Params p, float amount)
        {
            var q = p;
            q.low.compressor.amount = amount;
            var table = new NativeArray<float>(SampleRate, Allocator.Persistent); // one second: long enough for the duck
            var memory = new AudioMemory(4000000, Allocator.Persistent);
            try
            {
                for (var i = 0; i < table.Length; i++) table[i] = Tone(i);
                var source = new SampleSource(table, default, 0, table.Length);
                var sources = new SourceSet(source, default, default, source);

                var texture = new GranularTexture(SampleRate, ref memory, q);
                memory.Seal();
                texture.Bind(memory);

                var minGain = 1f;
                const int block = 512;
                for (var start = 0; start < table.Length; start += block)
                {
                    texture.BeginBlock();
                    for (var i = start; i < start + block; i++)
                    {
                        texture.Next(sources, out _, out _);
                        minGain = System.Math.Min(minGain, texture.telemetry.lowCompressorGain);
                    }
                }
                return minGain;
            }
            finally
            {
                table.Dispose();
                memory.Dispose();
            }
        }

        [Test]
        public void ARoutedSliceCutoffChangesTheSound()
        {
            var plain = SliceTexture();
            var routed = SliceTexture();
            routed.modMatrix.SetRoute(0, (int)GranularTexture.ModSource.Lfo1, (int)GranularTexture.ModTarget.SliceCutoff, 1f);

            var a = RenderTexture(plain);
            var b = RenderTexture(routed);
            var difference = 0f;
            for (var i = 0; i < a.Length; i++) difference += System.Math.Abs(a[i] - b[i]);

            Assert.Greater(difference / a.Length, 1e-4f);
        }
    }
}
