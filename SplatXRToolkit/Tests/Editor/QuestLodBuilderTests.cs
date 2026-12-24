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
        public void OutOfRangeRgbDoesNotDisableAnEntireCell()
        {
            var input = new QuestSplatData[256];
            for (int i = 0; i < input.Length; ++i)
                input[i] = Splat(Vector3.zero, (i & 1) == 0 ? Vector3.zero : Vector3.one, .75f);
            var tree = QuestLodBuilder.Build(input);
            var expected = QuestLodDetail.Bake(input, tree);
            Assert.Greater(expected[0], 1f);
            input[0] = Splat(Vector3.zero, new Vector3(-5.9604645e-8f, 0, 0), .75f);
            input[1] = Splat(Vector3.zero, new Vector3(1, 4.2f, 1), .75f);
            var original = (QuestSplatData[])input.Clone();
            CollectionAssert.AreEqual(expected, QuestLodDetail.Bake(input, tree));
            CollectionAssert.AreEqual(original, input);
        }

        [Test]
        public void HdrContrastIsBoundedForScoringOnly()
        {
            var data = new QuestSplatData[256];
            for (int i = 0; i < data.Length; ++i)
                data[i] = Splat(Vector3.zero, new Vector3(1, .02f * (i % 3), 0), .5f);
            var tree = QuestLodBuilder.Build(data);
            var control = QuestLodDetail.Bake(data, tree);
            for (int i = 0; i < data.Length; i += 4)
                data[i] = Splat(Vector3.zero, new Vector3(float.MaxValue, .02f * (i % 3), float.MinValue), .5f);
            var actual = QuestLodDetail.Bake(data, tree);
            Assert.IsTrue(QuestLodAsset.ValidDetail(tree.Cells, actual));
            CollectionAssert.AreEqual(control, actual);
            Assert.AreEqual(float.MaxValue, data[0].Color.x);
            Assert.AreEqual(float.MinValue, data[0].Color.z);
        }

        [Test]
        public void NonFiniteColorRemainsNeutralEvenAlongsideHdr()
        {
            var data = new QuestSplatData[256];
            for (int i = 0; i < data.Length; ++i)
                data[i] = Splat(Vector3.zero, new Vector3(.9f, -1e-7f, 3f), .5f);
            var tree = QuestLodBuilder.Build(data);
            foreach (float invalid in new[] { float.NaN, float.NegativeInfinity, float.PositiveInfinity })
            for (int channel = 0; channel < 3; channel++)
            {
                var rgb = new Vector3(.2f, .8f, 1.5f);
                rgb[channel] = invalid;
                data[253] = Splat(Vector3.zero, rgb, .5f);
                CollectionAssert.AreEqual(new[] { 1f, 1f, 1f }, QuestLodDetail.Bake(data, tree));
            }
        }

        [Test]
        public void OutOfRangeOpacityStillRejectsDetail()
        {
            var data = new QuestSplatData[256];
            for (int i = 0; i < data.Length; ++i)
                data[i] = Splat(Vector3.zero, new Vector3(.7f, .2f, 2f), .5f);
            var tree = QuestLodBuilder.Build(data);
            foreach (float a in new[] { -.01f, 1.1f, float.NaN, float.PositiveInfinity })
            {
                data[255] = Splat(Vector3.zero, new Vector3(.1f, .3f, 2f), a);
                CollectionAssert.AreEqual(new[] { 1f, 1f, 1f }, QuestLodDetail.Bake(data, tree));
            }
        }

        [Test]
        public void HdrCellsKeepIndependentPrioritiesAndNeutralPartialTail()
        {
            var data = new QuestSplatData[513];
            for (int i = 0; i < data.Length; ++i)
                data[i] = Splat(Vector3.zero, Vector3.one * 1.5f, .5f);
            var tree = QuestLodBuilder.Build(data);
            for (int i = 0; i < 256; i += 2)
                data[tree.OriginalIds[i]] = Splat(Vector3.zero, Vector3.zero, .5f);
            var actual = QuestLodDetail.Bake(data, tree);
            Assert.IsTrue(QuestLodAsset.ValidDetail(tree.Cells, actual));
            for (int i = 0; i < 3; ++i)
            {
                Assert.Greater(actual[i], actual[3 + i]);
                Assert.AreEqual(1f, actual[6 + i]);
            }
        }

        private static QuestSplatData[] Graded(float units)
        {
            var data = new QuestSplatData[768];
            for (int i = 0; i < data.Length; ++i)
            {
                float extent = 1 << (i / 256);
                float x = 20 * (i / 256) + (i % 256 < 128 ? -extent : extent);
                data[i] = Splat(new Vector3(x * units, 0, 0),
                    Vector3.one * ((i & 1) == 0 ? 1.4f : -.01f), .5f,
                    units * units * extent * extent / 1024f);
            }
            return data;
        }

        [Test]
        public void BalancedCellsOffsetTheRadiusAdvantageWithoutReordering()
        {
            var data = Graded(1);
            var tree = QuestLodBuilder.Build(data);
            var order = (int[])tree.OriginalIds.Clone();
            var scores = QuestLodDetail.Bake(data, tree, true);
            Assert.IsTrue(QuestLodAsset.ValidDetail(tree.Cells, scores));
            CollectionAssert.AreEqual(order, tree.OriginalIds);
            for (int group = 0; group < 3; group++)
                Assert.AreEqual(group, order[256 * group] / 256);
            for (int i = 0; i < 3; ++i)
            {
                Assert.Greater(scores[i], scores[3 + i]);
                Assert.Greater(scores[3 + i], scores[6 + i]);
            }
        }

        [Test]
        public void BalancedCellsUseRelativeScale()
        {
            var unit = Graded(1);
            var tree = QuestLodBuilder.Build(unit);
            var scores = QuestLodDetail.Bake(unit, tree, true);
            foreach (float factor in new[] { .0001220703125f, .125f, 256f })
            {
                var current = QuestLodDetail.Bake(Graded(factor), tree, true);
                for (int i = 0; i < scores.Length; ++i)
                    Assert.AreEqual(scores[i], current[i], 1e-5f);
            }
        }

        [Test]
        public void ZeroExtentAndPartialCellsRetainFallback()
        {
            var data = new QuestSplatData[514];
            for (int i = 0; i < data.Length; ++i)
                data[i] = Splat(Vector3.zero, new Vector3(.1f, 1.4f, -1), .75f);
            var tree = QuestLodBuilder.Build(data);
            var prior = QuestLodDetail.Bake(data, tree);
            var actual = QuestLodDetail.Bake(data, tree, true);
            CollectionAssert.AreEqual(prior, actual);
            Assert.IsTrue(QuestLodAsset.ValidDetail(tree.Cells, actual));
            for (int j = 6; j < 9; ++j) Assert.AreEqual(1, actual[j]);
        }

        [Test]
        public void BalancedCellsBoundExtremeRatiosAndRejectNonFiniteInputs()
        {
            var data = Graded(1);
            var tree = QuestLodBuilder.Build(data);
            for (int i = 0; i < 256; ++i)
                data[i] = Splat(Vector3.right * (i % 2 == 0 ? 1e-12f : 0), Vector3.zero, .5f);
            data[257] = Splat(Vector3.right * 20, Vector3.up * float.NaN, .5f);
            data[767] = Splat(Vector3.right * 1e8f, Vector3.one, .5f);
            var actual = QuestLodDetail.Bake(data, tree, true);
            Assert.IsTrue(QuestLodAsset.ValidDetail(tree.Cells, actual));
            for (int j = 3; j < 6; ++j) Assert.AreEqual(1, actual[j]);
            Assert.Greater(actual[0], actual[6]);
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
