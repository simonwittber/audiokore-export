using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;

namespace Dffrnt.AudioKore.Tests
{
    public class ChordLfoHandoverTests
    {
        [Test]
        public void HandoverChanceFallsSteadilyOverTheFade()
        {
            // 0 before the change; starts at 1 and falls as a smoothstep to 0 across the fade
            // (the sampled points sit on both a linear and a smoothstep curve).
            Assert.AreEqual(0f, ChordLfo.HandoverChance(-1f, 0.3f));
            Assert.AreEqual(1f, ChordLfo.HandoverChance(0f, 0.3f), 1e-6f);
            Assert.AreEqual(0.5f, ChordLfo.HandoverChance(0.15f, 0.3f), 1e-6f);
            Assert.AreEqual(0f, ChordLfo.HandoverChance(0.3f, 0.3f), 1e-6f);
            Assert.AreEqual(0f, ChordLfo.HandoverChance(0f, 0f));
        }
    }
}
