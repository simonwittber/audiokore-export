using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;
using Unity.Mathematics;
using Unity.Scripting.LifecycleManagement;

namespace Dffrnt.AudioKore.Tests
{
    // The shared LFO engine's waveforms, evaluated directly at known phases.
    [NoAutoStaticsCleanup] // keeps the deterministic rng seed across play-mode entries
    public class LfoMathTests
    {
        static uint rng = 1u;

        static float At(SpaceLfoType type, double phase)
        {
            float state = 0f;
            return LfoMath.Value(type, LfoMath.WrapPhase(phase), ref state, ref rng, 1f, 1000f);
        }

        [Test]
        public void ClippedSineFlattensAtTheRails()
        {
            // The 1.5x boost pushes past the rails wherever |sin| > 2/3: the peaks pin at +-1...
            Assert.AreEqual(1f, At(SpaceLfoType.Clipped, math.PI / 2), 1e-4f);
            Assert.AreEqual(-1f, At(SpaceLfoType.Clipped, 3 * math.PI / 2), 1e-4f);
            // ... across the whole clipped shoulder, not just at the exact peak...
            Assert.AreEqual(1f, At(SpaceLfoType.Clipped, math.PI / 3), 1e-4f);       // sin 0.866 -> 1.30
            Assert.AreEqual(1f, At(SpaceLfoType.Clipped, 2 * math.PI / 3), 1e-4f);
            // ... and where |sin| < 2/3 the wave is just the 1.5x sine...
            Assert.AreEqual(0.75f, At(SpaceLfoType.Clipped, math.PI / 6), 1e-4f);    // sin 0.5
            Assert.AreEqual(-0.75f, At(SpaceLfoType.Clipped, 11 * math.PI / 6), 1e-4f);
            // ... passing through zero exactly where the plain sine does.
            Assert.AreEqual(0f, At(SpaceLfoType.Clipped, 0.0), 1e-4f);
            Assert.AreEqual(0f, At(SpaceLfoType.Clipped, math.PI), 1e-4f);
        }

        [Test]
        public void PeriodicShapesKeepTheirValues()
        {
            // A regression guard for the shared engine at the canonical points.
            Assert.AreEqual(1f, At(SpaceLfoType.Sin, math.PI / 2), 1e-4f);
            Assert.AreEqual(0f, At(SpaceLfoType.Tri, math.PI / 2), 1e-4f);   // a quarter through: mid-ramp
            Assert.AreEqual(0f, At(SpaceLfoType.Saw, math.PI), 1e-4f);       // half through: mid-ramp
            Assert.AreEqual(1f, At(SpaceLfoType.Square, math.PI / 2), 1e-4f);
            Assert.AreEqual(-1f, At(SpaceLfoType.Square, 3 * math.PI / 2), 1e-4f);
        }

        [Test]
        public void PulseCutsAtTheWidth()
        {
            // Half width: high through the first half of the cycle, low after (cut on the raw
            // phase, not the sine's sign like Square).
            Assert.AreEqual(1f, At(SpaceLfoType.Pulse, math.PI / 2), 1e-4f);
            Assert.AreEqual(-1f, At(SpaceLfoType.Pulse, math.PI), 1e-4f);    // exactly the split: low
            Assert.AreEqual(-1f, At(SpaceLfoType.Pulse, 3 * math.PI / 2), 1e-4f);

            // The width moves the split: a quarter-width is high only through the first quarter
            // (probed strictly inside and outside it — at the split itself the wave is low).
            float state = 0f;
            Assert.AreEqual(1f, LfoMath.Value(SpaceLfoType.Pulse, LfoMath.WrapPhase(math.PI * 0.4),
                ref state, ref rng, 1f, 1000f, pulseWidth: 0.25f), 1e-4f);
            Assert.AreEqual(-1f, LfoMath.Value(SpaceLfoType.Pulse, LfoMath.WrapPhase(math.PI * 0.6),
                ref state, ref rng, 1f, 1000f, pulseWidth: 0.25f), 1e-4f);

            // A stale asset's zero width floors at the UI's band instead of pinning the wave low.
            Assert.AreEqual(1f, LfoMath.Value(SpaceLfoType.Pulse, 0.0, ref state, ref rng, 1f, 1000f, pulseWidth: 0f), 1e-4f);
        }
    }
}
