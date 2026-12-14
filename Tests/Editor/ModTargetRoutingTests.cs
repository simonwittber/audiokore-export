using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Notes;
using Dffrnt.AudioKore.Sources;
using NUnit.Framework;
using Unity.Collections;

namespace Dffrnt.AudioKore.Tests
{
    public class ModTargetRoutingTests
    {
        const int SampleRate = 48000;
        const int Block = 512;

        // Renders half a second of a steady tone through the texture and returns the left channel.
        static float[] Render(GranularTexture.Params p)
        {
            var table = new NativeArray<float>(SampleRate * 2, Allocator.Persistent);
            var memory = new AudioMemory(4000000, Allocator.Persistent);
            try
            {
                for (var i = 0; i < table.Length; i++) table[i] = Tone(i) * 0.5f;
                var source = new SampleSource(table, default, 0, table.Length);

                var texture = new GranularTexture(SampleRate, ref memory, p);
                memory.Seal();
                texture.Bind(memory);

                var output = new float[(SampleRate / 2) / Block * Block]; // half a second is enough to see the difference // whole blocks only
                for (var start = 0; start < output.Length; start += Block)
                {
                    texture.BeginBlock();
                    for (var i = start; i < start + Block; i++)
                    {
                        texture.Next(source, out var left, out _);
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

        // A 220 Hz + 8000 Hz tone so all three bands (low/mid/high) carry energy.
        static float Tone(int i) => (float)(System.Math.Sin(2.0 * System.Math.PI * 220.0 * i / SampleRate)
            + System.Math.Sin(2.0 * System.Math.PI * 8000.0 * i / SampleRate));

        static float MeanDifference(float[] a, float[] b)
        {
            var total = 0f;
            for (var i = 0; i < a.Length; i++) total += System.Math.Abs(a[i] - b[i]);
            return total / a.Length;
        }

        // Renders half a second of a steady tone through the texture with a fourth source for the slicer layer.
        static float[] Render4(GranularTexture.Params p)
        {
            var table = new NativeArray<float>(SampleRate * 2, Allocator.Persistent);
            var slice = new NativeArray<float>(SampleRate * 2, Allocator.Persistent);
            var memory = new AudioMemory(4000000, Allocator.Persistent);
            try
            {
                for (var i = 0; i < table.Length; i++)
                {
                    table[i] = Tone(i) * 0.5f;
                    slice[i] = Tone(i + 1) * 0.5f; // shifted so the slices are distinct from the grains
                }
                var source = new SampleSource(table, default, 0, table.Length);
                var set = new SourceSet(source, source, source, new SampleSource(slice, default, 0, slice.Length));

                var texture = new GranularTexture(SampleRate, ref memory, p);
                memory.Seal();
                texture.Bind(memory);

                var output = new float[(SampleRate / 2) / Block * Block]; // half a second is enough to see the difference
                for (var start = 0; start < output.Length; start += Block)
                {
                    texture.BeginBlock();
                    for (var i = start; i < start + Block; i++)
                    {
                        texture.Next(set, out var left, out _);
                        output[i] = left;
                    }
                }
                return output;
            }
            finally
            {
                table.Dispose();
                slice.Dispose();
                memory.Dispose();
            }
        }

        static GranularTexture.Params Plain()
        {
            var p = GranularTexture.Params.Default;
            p.granular.bypass = false;
            return p;
        }

        // A chord LFO with one filled slot, so its transpose has something to move.
        static GranularTexture.Params WithChordLfo()
        {
            var p = Plain();
            p.chordLfo.chord1 = default;
            p.chordLfo.chord1.Set(0, 60, 100);
            return p;
        }

        [Test]
        public void ARoutedChordTransposeChangesTheSound()
        {
            var plain = WithChordLfo();
            var routed = WithChordLfo();
            routed.modMatrix.SetRoute(0, (int)GranularTexture.ModSource.Lfo1, (int)GranularTexture.ModTarget.ChordTranspose, 1f);

            Assert.Greater(MeanDifference(Render(plain), Render(routed)), 1e-3f);
        }

        [Test]
        public void AZeroDepthChordTransposeRouteLeavesTheSoundUnchanged()
        {
            var plain = WithChordLfo();
            var zero = WithChordLfo();
            zero.modMatrix.SetRoute(0, (int)GranularTexture.ModSource.Lfo1, (int)GranularTexture.ModTarget.ChordTranspose, 0f);

            Assert.AreEqual(0f, MeanDifference(Render(plain), Render(zero)), 1e-9f);
        }

        [Test]
        public void ARoutedHighFlangerMixChangesTheSound()
        {
            var plain = Plain();
            plain.high.flanger.bypass = false;
            plain.high.flanger.mix = 0f;
            var routed = plain;
            routed.modMatrix.SetRoute(0, (int)GranularTexture.ModSource.Lfo1, (int)GranularTexture.ModTarget.HighFlangerMix, 1f);

            Assert.Greater(MeanDifference(Render(plain), Render(routed)), 1e-3f);
        }

        [Test]
        public void ARoutedGranularLevelChangesTheSound()
        {
            var plain = Plain();
            var routed = Plain();
            routed.modMatrix.SetRoute(0, (int)GranularTexture.ModSource.Lfo1, (int)GranularTexture.ModTarget.GranularLevel, 1f);

            Assert.Greater(MeanDifference(Render(plain), Render(routed)), 1e-3f);
        }

        // The slicer layer on with its own source, so its level has something to move.
        static GranularTexture.Params WithSlice()
        {
            var p = Plain();
            p.slicer.bypass = false;
            return p;
        }

        [Test]
        public void ARoutedSliceLevelChangesTheSound()
        {
            var plain = WithSlice();
            var routed = WithSlice();
            routed.modMatrix.SetRoute(0, (int)GranularTexture.ModSource.Lfo1, (int)GranularTexture.ModTarget.SliceLevel, 1f);

            Assert.Greater(MeanDifference(Render4(plain), Render4(routed)), 1e-3f);
        }

        [Test]
        public void AZeroMixLeavesTheSoundDry()
        {
            // A bypassed effect still fades out over its first 15 ms, so both cases start with the mix at zero.
            var off = Plain();
            off.low.crunch.mix = 0f;
            off.high.flanger.mix = 0f;
            var crunch = off;
            crunch.low.crunch.bypass = false;
            var flanger = off;
            flanger.high.flanger.bypass = false;

            var reference = Render(off);
            Assert.AreEqual(0f, MeanDifference(reference, Render(crunch)), 1e-6f, "crunch");
            Assert.AreEqual(0f, MeanDifference(reference, Render(flanger)), 1e-6f, "flanger");
        }
    }
}
