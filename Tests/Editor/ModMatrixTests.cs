using System.Collections.Generic;
using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Editor.Widgets;
using NUnit.Framework;

namespace Dffrnt.AudioKore.Tests
{
    public class ModMatrixTests
    {
        // Runs one sample with the given source value and returns what the target moves by.
        static float OffsetOf(ModMatrix.Params p, int source, float value, int target)
        {
            var matrix = new ModMatrix(p);
            matrix.SetSource(source, value);
            matrix.Compute();
            return matrix.Offset(target);
        }

        [Test]
        public void ARouteMovesItsTargetByDepthTimesSource()
        {
            var p = ModMatrix.Params.Default;
            p.SetRoute(0, 0, (int)GranularTexture.ModTarget.Position, 0.2f);
            Assert.AreEqual(0.1f, OffsetOf(p, 0, 0.5f, (int)GranularTexture.ModTarget.Position), 1e-6f);
        }

        [Test]
        public void EmptySlotsMoveNothing()
        {
            var p = ModMatrix.Params.Default;
            Assert.AreEqual(0f, OffsetOf(p, 0, 1f, (int)GranularTexture.ModTarget.Position));

            p.SetRoute(0, ModMatrix.Empty, (int)GranularTexture.ModTarget.Position, 1f);
            p.SetRoute(1, 0, ModMatrix.Empty, 1f);
            Assert.AreEqual(0f, OffsetOf(p, 0, 1f, (int)GranularTexture.ModTarget.Position));
        }

        [Test]
        public void RoutesToOneTargetAddUp()
        {
            var p = ModMatrix.Params.Default;
            p.SetRoute(0, 0, (int)GranularTexture.ModTarget.HighDelay, 0.2f);
            p.SetRoute(1, 1, (int)GranularTexture.ModTarget.HighDelay, 0.3f);

            var matrix = new ModMatrix(p);
            matrix.SetSource(0, 1f);
            matrix.SetSource(1, -1f);
            matrix.Compute();
            Assert.AreEqual(0.2f - 0.3f, matrix.Offset((int)GranularTexture.ModTarget.HighDelay), 1e-6f);
        }

        [Test]
        public void ReachAddsTheDepthsOfTheRoutesToThatTarget()
        {
            var p = ModMatrix.Params.Default;
            p.SetRoute(0, 0, (int)GranularTexture.ModTarget.Length, 0.1f);
            p.SetRoute(1, 1, (int)GranularTexture.ModTarget.Length, -0.2f);
            p.SetRoute(2, 0, (int)GranularTexture.ModTarget.Position, 0.5f);

            Assert.AreEqual(0.3f, ModMatrix.Reach(p, (int)GranularTexture.ModTarget.Length), 1e-6f);
            Assert.AreEqual(0f, ModMatrix.Reach(p, (int)GranularTexture.ModTarget.Sub), 1e-6f);
        }

        [Test]
        public void EveryTargetHasAUniqueQualifiedName()
        {
            var names = new HashSet<string>();
            foreach (var target in ModCatalog.Shared.Targets)
            {
                var name = ModLabels.Target(target.id);
                Assert.IsNotNull(name, $"target {target.id} has no name");
                Assert.IsTrue(names.Add(name), name);
                Assert.IsTrue(name.Contains(" "), $"{name} should name its node, such as \"Filter Cutoff\"");
            }
        }

        [Test]
        public void EveryTargetStartsInsideItsRange()
        {
            var p = GranularTexture.Params.Default;
            foreach (var target in ModCatalog.Shared.Targets)
            {
                var value = GranularTexture.BaseValue(p, target.id);
                Assert.GreaterOrEqual(value, target.min - 1e-5f, target.id.ToString());
                Assert.LessOrEqual(value, target.max + 1e-5f, target.id.ToString());
            }
        }
    }
}
