using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Sources;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Tests
{
    public class PresetCrossfadeTests
    {
        const int SampleRate = 48000;
        const int Block = 256;

        AudioMemory m_Memory;
        NativeArray<float> m_Source;

        [SetUp]
        public void SetUp()
        {
            m_Memory = new AudioMemory(1024, Allocator.Persistent);
            var length = SampleRate / 2;
            m_Source = new NativeArray<float>(length, Allocator.Persistent);
            // Noise, so overlapping grains add up evenly instead of reinforcing and cancelling like copies of one sine would.
            var random = new System.Random(1234);
            for (var i = 0; i < length; i++) m_Source[i] = 0.3f * (float)(random.NextDouble() * 2.0 - 1.0);
        }

        [TearDown]
        public void TearDown()
        {
            m_Memory.Dispose();
            m_Source.Dispose();
        }

        SampleSource Source => new SampleSource(m_Source, default, 0, m_Source.Length);

        GranularTexture Build(GranularTexture.Params p)
        {
            var texture = new GranularTexture(SampleRate, ref m_Memory, p);
            m_Memory.Seal();
            texture.Bind(m_Memory);
            return texture;
        }

        // Renders in blocks like the instrument does, and returns the RMS of the left channel.
        static float Render(ref GranularTexture texture, SampleSource source, float seconds)
        {
            var frames = (int)(seconds * SampleRate);
            double sum = 0;
            for (var i = 0; i < frames; i++)
            {
                if (i % Block == 0) texture.BeginBlock();
                texture.Next(source, out var l, out _);
                sum += l * l;
            }
            return (float)System.Math.Sqrt(sum / System.Math.Max(1, frames));
        }

        static GranularTexture.Params Dry()
        {
            var p = GranularTexture.Params.Default;
            p.mid.chorus.bypass = true;
            p.high.delay.bypass = true;
            p.high.flanger.bypass = true;
            p.reverb.bypass = true;
            // No auto pan: these tests measure the left channel, which swings while the points' grains oscillate.
            p.granular.sources.pointPanRates = float3.zero;
            return p;
        }

        [Test]
        public void ProgressFollowsTheRequestedTimeAndEndsOnTheTarget()
        {
            var a = GranularTexture.Params.Default;
            var b = a;
            b.granular.sources.pointPanRates.x = 0.123f;
            b.high.delay.delayMs = 400f;

            var texture = Build(a);
            Render(ref texture, Source, 0.1f);

            texture.StartCrossfade(b, 1f);
            Render(ref texture, Source, 0.5f);
            Assert.AreEqual(0.5f, texture.CrossfadeProgress, 0.02f);

            Render(ref texture, Source, 0.55f);
            Assert.AreEqual(1f, texture.CrossfadeProgress);
            Assert.AreEqual(0.123f, texture.p.granular.sources.pointPanRates.x);
            Assert.AreEqual(400f, texture.p.high.delay.delayMs);
        }

        [Test]
        public void OldEffectsChainStopsOnceItsTailHasDiedAway()
        {
            var a = Dry();
            var texture = Build(a);
            Render(ref texture, Source, 0.1f);
            Assert.IsFalse(texture.OldTailActive);

            texture.StartCrossfade(a, 0.2f);
            Render(ref texture, Source, 0.1f);
            Assert.IsTrue(texture.OldTailActive, "the old chain carries the outgoing sound during the fade");

            // Dry chains have no tail: after the fade plus the silence hold time, the old chain is switched off.
            Render(ref texture, Source, 0.6f);
            Assert.IsFalse(texture.OldTailActive);
        }

        [Test]
        public void ASwitchDuringAFadeStartsWithinAboutAHundredMilliseconds()
        {
            var a = GranularTexture.Params.Default;
            var texture = Build(a);
            Render(ref texture, Source, 0.1f);

            texture.StartCrossfade(a, 10f);
            Render(ref texture, Source, 0.2f);
            Assert.Less(texture.CrossfadeProgress, 0.1f);

            // The running fade is finished in ~50 ms, then the old tail is cut in ~50 ms, then the new fade begins.
            var b = a;
            b.granular.sources.pointPanRates.x = 0.2f;
            texture.StartCrossfade(b, 1f);
            Assert.AreEqual(0f, texture.CrossfadeProgress, "waiting to start");
            Render(ref texture, Source, 0.15f);
            Assert.Greater(texture.CrossfadeProgress, 0f);
            Assert.Less(texture.CrossfadeProgress, 0.2f);
            Assert.AreEqual(0.2f, texture.p.granular.sources.pointPanRates.x);
        }

        [Test]
        public void GlideWhileASwitchWaitsUpdatesTheWaitingTarget()
        {
            var a = GranularTexture.Params.Default;
            var texture = Build(a);
            Render(ref texture, Source, 0.1f);
            texture.StartCrossfade(a, 10f);
            Render(ref texture, Source, 0.1f);

            var b = a;
            b.granular.sources.pointPanRates.x = 0.2f;
            texture.StartCrossfade(b, 1f);
            var c = b;
            c.granular.sources.pointPanRates.x = 0.4f;
            texture.Glide(c, 0.01f); // a live edit arriving before the switch has started
            Render(ref texture, Source, 0.15f);
            Assert.AreEqual(0.4f, texture.p.granular.sources.pointPanRates.x);
        }

        [Test]
        public void LevelStaysSteadyAcrossAFadeBetweenEqualPresets()
        {
            var a = Dry();
            var texture = Build(a);
            Render(ref texture, Source, 0.5f);
            var before = Render(ref texture, Source, 0.5f);

            // Equal presets: the split into two chains and the grain hand-over must not dip or bump the level.
            texture.StartCrossfade(a, 1f);
            for (var i = 0; i < 4; i++)
            {
                var during = Render(ref texture, Source, 0.25f);
                var db = 20f * (float)System.Math.Log10(during / before);
                Assert.AreEqual(0f, db, 1.5f, $"quarter {i + 1} of the fade");
            }
        }

        [Test]
        public void NewGrainsMoveToTheIncomingPresetWithTheFade()
        {
            // The outgoing preset is silent, so the level shows how many grains already use the incoming one.
            // The compressor and band effects are off so the level follows the grains directly.
            var loud = Dry();
            loud.compressor.bypass = true;
            var silent = loud;
            silent.granular.amplitude = 0f;

            var texture = Build(silent);
            Assert.AreEqual(0f, Render(ref texture, Source, 0.15f), 1e-6f);

            // Over a 1 s fade, the first quarter has about 1/8 of the grains on average and the last quarter about 7/8.
            // Grain power adds, so the level ratio should be about sqrt(7) = 2.6.
            texture.StartCrossfade(loud, 1f);
            var early = Render(ref texture, Source, 0.25f);
            Render(ref texture, Source, 0.5f);
            var late = Render(ref texture, Source, 0.25f);
            var after = Render(ref texture, Source, 0.25f);

            Assert.Greater(early, 0f);
            Assert.Greater(late, early * 1.8f);
            Assert.Greater(after, late);
        }

    }
}
