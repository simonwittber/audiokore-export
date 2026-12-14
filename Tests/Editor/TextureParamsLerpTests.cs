using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;

namespace Dffrnt.AudioKore.Tests
{
    public class TextureParamsLerpTests
    {
        [Test]
        public void LerpHalfLerpsFloats()
        {
            var current = GranularTexture.Params.Default;
            current.granular.amplitude = 0f;
            current.granular.amplitudeSpreadDb = 0f;
            current.high.trim = -12f;

            var target = GranularTexture.Params.Default;
            target.granular.amplitude = 1f;
            target.granular.amplitudeSpreadDb = 6f;
            target.high.trim = 12f;

            var g = GranularTexture.Params.Lerp(current, target, 0.5f);

            Assert.AreEqual(0.5f, g.granular.amplitude, 1e-5f);
            Assert.AreEqual(3f, g.granular.amplitudeSpreadDb, 1e-5f);
            Assert.AreEqual(0f, g.high.trim, 1e-3f);
        }

        [Test]
        public void BypassSnapsAndGrainRateBlends()
        {
            var current = GranularTexture.Params.Default;
            current.granular.bypass = false;
            current.granular.grainsPerStep = 1f;

            var target = GranularTexture.Params.Default;
            target.granular.bypass = true;
            target.granular.grainsPerStep = 10f;
            target.granular.subdivision = Subdivision.Eighth;

            var g = GranularTexture.Params.Lerp(current, target, 0.25f);

            Assert.IsTrue(g.granular.bypass);
            Assert.AreEqual(3.25f, g.granular.grainsPerStep, 1e-4f);
            Assert.AreEqual(Subdivision.Eighth, g.granular.subdivision); // a whole choice, so it snaps to the target's grid
        }
    }
}
