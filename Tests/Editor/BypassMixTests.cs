using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;

namespace Dffrnt.AudioKore.Tests
{
    public class BypassMixTests
    {
        [Test]
        public void BypassedSideCountsAsMixZero()
        {
            var mix = BypassMix.Lerp(false, 0.6f, true, 0.9f, 0.5f, out var bypass);
            Assert.IsFalse(bypass);
            Assert.AreEqual(0.3f, mix, 1e-5f);

            mix = BypassMix.Lerp(true, 0.9f, false, 0.6f, 0.25f, out bypass);
            Assert.IsFalse(bypass);
            Assert.AreEqual(0.15f, mix, 1e-5f);
        }

        [Test]
        public void FullyFadedResultIsBypassedAndKeepsTheStoredMix()
        {
            var mix = BypassMix.Lerp(false, 0.6f, true, 0.9f, 1f, out var bypass);
            Assert.IsTrue(bypass);
            Assert.AreEqual(0.9f, mix); // b's own mix, ready for when it is switched back on

            mix = BypassMix.Lerp(true, 0.2f, true, 0.4f, 0.5f, out bypass);
            Assert.IsTrue(bypass);
            Assert.AreEqual(0.4f, mix);
        }

        [Test]
        public void SlewingTowardBypassFadesThenBypasses()
        {
            // The instrument's per-block glide calls Lerp(current, target, small k) repeatedly.
            var current = Delay.Params.Default;
            current.mix = 0.5f;
            var target = current;
            target.bypass = true;

            var previous = current.mix;
            var steps = 0;
            while (!current.bypass && steps < 1000)
            {
                current = Delay.Params.Lerp(current, target, 0.1f);
                if (!current.bypass)
                {
                    Assert.Less(current.mix, previous);
                    previous = current.mix;
                }
                steps++;
            }
            Assert.IsTrue(current.bypass);
            Assert.Greater(steps, 10); // it faded over many blocks rather than switching at once
            Assert.AreEqual(0.5f, current.mix);
        }

        [Test]
        public void ReverbAndChorusUseTheSameBlend()
        {
            var reverbA = Reverb.Params.Default;
            var reverbB = reverbA;
            reverbB.bypass = true;
            var reverb = Reverb.Params.Lerp(reverbA, reverbB, 0.5f);
            Assert.IsFalse(reverb.bypass);
            Assert.AreEqual(reverbA.mix * 0.5f, reverb.mix, 1e-5f);

            var chorusA = Chorus.Params.Default;
            chorusA.bypass = true;
            var chorusB = Chorus.Params.Default;
            var chorus = Chorus.Params.Lerp(chorusA, chorusB, 0.5f);
            Assert.IsFalse(chorus.bypass);
            Assert.AreEqual(chorusB.mix * 0.5f, chorus.mix, 1e-5f);
        }
    }
}
