using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestLodBuilderTests
    {
        private static QuestSplatData Splat(Vector3 p, Vector3 rgb, float alpha, float variance = 1) =>
            new QuestSplatData(new Vector4(p.x, p.y, p.z, alpha), rgb,
                new Vector4(variance, 0, 0, 0), new Vector4(variance, 0, variance, 0));

        [Test]
        public void DetailBakeRespectsSpatialGroupsAndLeavesShortCellNeutral()
        {
            var input = new QuestSplatData[257];
            for (int i = 0; i < input.Length; ++i)
                input[i] = Splat(Vector3.zero, (i / 16) % 2 == 0 ? Vector3.zero : Vector3.one, 1);
            var tree = QuestLodBuilder.Build(input);
            var detail = QuestLodDetail.Bake(input, tree);
            float density = Mathf.Sqrt(256f / 72f);
            Assert.AreEqual(6, detail.Length);
            Assert.AreEqual(density, detail[0], 1e-5f);
            Assert.AreEqual(density, detail[1], 1e-5f);
            Assert.AreEqual(5 * density, detail[2], 1e-5f);
            for (int j = 3; j < 6; ++j) Assert.AreEqual(1f, detail[j]);

            // The same RGB values vary inside groups of four after a permutation.
            for (int i = 0; i < 256; ++i) tree.OriginalIds[i] = (i % 16) * 16 + i / 16;
            detail = QuestLodDetail.Bake(input, tree);
            for (int j = 0; j < 3; ++j) Assert.AreEqual(5 * density, detail[j], 1e-5f);
        }

        [Test]
        public void DegenerateOrInvalidSourceCannotGenerateInvalidPriorities()
        {
            var input = new QuestSplatData[256];
            for (int i = 0; i < input.Length; ++i)
                input[i] = Splat(Vector3.zero, Vector3.one * .25f, 1, 0);
            var tree = QuestLodBuilder.Build(input);
            var neutral = new[] { 1f, 1f, 1f };
            CollectionAssert.AreEqual(neutral, QuestLodDetail.Bake(input, tree));
            for (int i = 0; i < input.Length; ++i)
                input[i] = Splat(Vector3.zero, Vector3.one * .25f, .5f);
            var expected = Mathf.Sqrt(256f / 72f) / .7f;
            foreach (float f in QuestLodDetail.Bake(input, tree)) Assert.AreEqual(expected, f, 1e-5f);
            input[7] = Splat(Vector3.zero, Vector3.right * float.NaN, 1);
            CollectionAssert.AreEqual(neutral, QuestLodDetail.Bake(input, tree));
            input[7] = Splat(Vector3.zero, Vector3.one, 1, float.PositiveInfinity);
            CollectionAssert.AreEqual(neutral, QuestLodDetail.Bake(input, tree));
        }

        [Test]
        public void PartitionsShuffledCentersIntoNestedGroupsWithExactTail()
        {
            var input = new QuestSplatData[513];
            for (int i = 0; i < input.Length; i++)
                input[i] = Splat(new Vector3(0, 0, (i * 127) % input.Length), Vector3.right, 1);
            var copy = (QuestSplatData[])input.Clone();
            var tree = QuestLodBuilder.Build(input);
            Assert.IsTrue(tree.IsValid(input.Length));
            CollectionAssert.AreEqual(copy, input);
            Assert.AreEqual(3, tree.Cells.Length);
            Assert.AreEqual(256, tree.Cells[0].Count);
            Assert.AreEqual(256, tree.Cells[1].Count);
            Assert.AreEqual(1, tree.Cells[2].Count);
            Assert.AreEqual(2 * (64 + 16 + 4) + 3, tree.Proxies.Length);
            for (int i = 0; i < input.Length; i++)
                Assert.AreEqual(i / 4, (int)input[tree.OriginalIds[i]].CenterOpacity.z / 4);
            for (int level = 1; level <= 3; level++)
                Assert.AreEqual(input[tree.OriginalIds[512]], tree.Proxies[tree.Cells[2].Offset(level)]);
        }

        [Test]
        public void TiedPositionsAreDeterministicAndCoarseColorUsesOriginalWeights()
        {
            var input = new QuestSplatData[16];
            for (int i = 0; i < input.Length; i++)
                input[i] = i < 8 ? Splat(Vector3.zero, Vector3.right, 1) : Splat(Vector3.zero, Vector3.up, 0.1f);
            var tree = QuestLodBuilder.Build(input);
            var repeat = QuestLodBuilder.Build(input);
            CollectionAssert.AreEqual(tree.OriginalIds, repeat.OriginalIds);
            CollectionAssert.AreEqual(tree.Proxies.ToArray(), repeat.Proxies.ToArray());
            Assert.AreEqual(1 - System.Math.Pow(0.9, 4), tree.Proxies[2].CenterOpacity.w, 1e-6);
            var coarse = tree.Proxies[tree.Cells[0].Offset(2)];
            Assert.AreEqual(10f / 11f, coarse.Color.x, 1e-6);
            Assert.AreEqual(1f / 11f, coarse.Color.y, 1e-6);
            Assert.AreEqual(1, coarse.CenterOpacity.w, 1e-6);
        }

        [Test]
        public void MixtureIncludesCenterSpreadAndPreservesReflectedCoordinates()
        {
            var tree = QuestLodBuilder.Build(new[]
            {
                Splat(new Vector3(-3, 4, -1), Vector3.right, 0.5f),
                Splat(new Vector3(-1, 2, -3), Vector3.up, 0.5f)
            });
            foreach (var proxy in tree.Proxies)
            {
                Assert.AreEqual(new Vector3(-2, 3, -2), (Vector3)proxy.CenterOpacity);
                Assert.AreEqual(new Vector4(2, -1, -1, 0), proxy.CovA);
                Assert.AreEqual(new Vector4(2, 1, 2, 0), proxy.CovB);
                Assert.AreEqual(new Vector4(0.5f, 0.5f, 0, 0), proxy.Color);
                Assert.That(proxy.CenterOpacity.w, Is.InRange(0.0f, 0.75f));
            }
        }

        [Test]
        public void AreaAndOpacityWeightAppearanceAndTransparentSplatsDoNotContribute()
        {
            var tree = QuestLodBuilder.Build(new[]
            {
                Splat(Vector3.zero, Vector3.right, 0.25f, 4),
                Splat(Vector3.zero, Vector3.up, 0.5f),
                Splat(Vector3.one, Vector3.forward, 0, 1000)
            });
            var proxy = tree.Proxies[0];
            Assert.AreEqual(2f / 3f, proxy.Color.x, 1e-6);
            Assert.AreEqual(1f / 3f, proxy.Color.y, 1e-6);
            Assert.AreEqual(3, proxy.CovA.x, 1e-6);
            Assert.AreEqual(0.375f, proxy.CenterOpacity.w, 1e-6);
        }

        [Test]
        public void ParallelThinSurfacesDoNotMergeAcrossAnEmptyGap()
        {
            var a = new Vector4(100, 0, 0, 0);
            var b = new Vector4(0.0001f, 0, 1, 0);
            var tree = QuestLodBuilder.Build(new[]
            {
                new QuestSplatData(new Vector4(0, 0, 0, 0.5f), Vector3.right, a, b),
                new QuestSplatData(new Vector4(0, 0.1f, 0, 0.8f), Vector3.up, a, b),
                new QuestSplatData(new Vector4(0, 0, 0, 0.5f), Vector3.right, a, b)
            });
            var proxy = tree.Proxies[0];
            Assert.AreEqual(0, proxy.CenterOpacity.y);
            Assert.AreEqual(0.75f, proxy.CenterOpacity.w, 1e-6);
            Assert.AreEqual(Vector3.right, (Vector3)proxy.Color);
            Assert.AreEqual(b, proxy.CovB);
        }

        [Test]
        public void CrossingNeedlesCannotProduceAnOversizedSheet()
        {
            var x = new QuestSplatData(new Vector4(0, 0, 0, 1), Vector3.right,
                new Vector4(1, 0, 0, 0), new Vector4(0.0001f, 0, 0.0001f, 0));
            var y = new QuestSplatData(new Vector4(0, 0, 0, 0.5f), Vector3.up,
                new Vector4(0.0001f, 0, 0, 0), new Vector4(1, 0, 0.0001f, 0));
            var tree = QuestLodBuilder.Build(new[] { x, y });
            foreach (var proxy in tree.Proxies) Assert.AreEqual(x, proxy);
        }
    }
}
