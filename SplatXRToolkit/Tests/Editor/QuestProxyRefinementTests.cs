using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestProxyRefinementTests
    {
        private static QuestSplatData Point(Vector3 center, Vector3 rgb, float alpha = .1f) =>
            new QuestSplatData(new Vector4(center.x, center.y, center.z, alpha), rgb,
                new Vector4(1, 0, 0, 0), new Vector4(1, 0, 1, 0));

        private static QuestSplatData[] Bands(int size)
        {
            var data = new QuestSplatData[4 * size];
            for (int i = 0; i < data.Length; ++i)
            {
                var rgb = i <= size ? Vector3.right : i < 2 * size ? Vector3.up :
                    i < 3 * size ? Vector3.forward : Vector3.one;
                data[i] = Point(Vector3.zero, rgb);
            }
            return data;
        }

        [TestCase(1, 4)]
        [TestCase(2, 16)]
        [TestCase(3, 64)]
        public void RefitsUnevenColorBoundaryWithoutReorderingSource(int level, int size)
        {
            var data = Bands(size);
            var original = (QuestSplatData[])data.Clone();
            var tree = QuestLodBuilder.Build(data);
            Assert.IsTrue(tree.IsValid(data.Length));
            Assert.AreEqual(4, tree.Cells[0].Size(level));
            CollectionAssert.AreEqual(original, data);
            // Equal positions are split by original ID. The fifth red point of
            // the 4-wide example stays in bin 1 but contributes to proxy 0.
            for (int i = 0; i < data.Length; ++i)
                Assert.AreEqual(i / 4, tree.OriginalIds[i] / 4);
            var colors = new[] { Vector3.right, Vector3.up, Vector3.forward, Vector3.one };
            int start = tree.Cells[0].Offset(level);
            for (int i = 0; i < 4; ++i)
            {
                int count = i == 0 ? size + 1 : i == 1 ? size - 1 : size;
                var proxy = tree.Proxies[start + i];
                Assert.Less(((Vector3)proxy.Color - colors[i]).magnitude, 5e-6f);
                Assert.AreEqual(1 - System.Math.Pow(.9, count), proxy.CenterOpacity.w, 1e-6);
                Assert.AreEqual(Vector3.zero, (Vector3)proxy.CenterOpacity);
            }
        }

        [Test]
        public void PreservesSeparateSurfacesWhenMaterialsRepeatAcrossAGap()
        {
            var data = Bands(4);
            for (int i = 0; i < data.Length; ++i)
                data[i] = Point(new Vector3(100 * (i / 4), 0, 0), i % 4 == 0 ? Vector3.right : Vector3.up);
            var tree = QuestLodBuilder.Build(data);
            for (int i = 0; i < 4; ++i)
            {
                var proxy = tree.Proxies[i];
                Assert.AreEqual(100 * i, proxy.CenterOpacity.x, 1e-5);
                Assert.AreEqual(.25f, proxy.Color.x, 1e-6f);
                Assert.AreEqual(.75f, proxy.Color.y, 1e-6f);
            }
        }

        [Test]
        public void ATransparentMemberLeavesAllFourBaseGroupsUnchanged()
        {
            var data = Bands(4);
            data[15] = Point(Vector3.zero, Vector3.one, 0f);
            var tree = QuestLodBuilder.Build(data);
            Assert.AreEqual(.25f, tree.Proxies[1].Color.x, 1e-6);
            Assert.AreEqual(.75f, tree.Proxies[1].Color.y, 1e-6);
            Assert.AreEqual(1 - System.Math.Pow(.9, 3), tree.Proxies[3].CenterOpacity.w, 1e-6);
        }

        [Test]
        public void IncompleteSiblingSetIsFittedFromItsOwnOriginals()
        {
            var data = Bands(4);
            System.Array.Resize(ref data, 15);
            var tree = QuestLodBuilder.Build(data);
            Assert.IsTrue(tree.IsValid(15));
            Assert.AreEqual(.25f, tree.Proxies[1].Color.x, 1e-6);
            Assert.AreEqual(1 - System.Math.Pow(.9, 3), tree.Proxies[3].CenterOpacity.w, 1e-6);
            var one = tree.Proxies[tree.Cells[0].Offset(2)];
            Assert.AreEqual(8f / 15, one.Color.x, 1e-6);
            Assert.AreEqual(6f / 15, one.Color.y, 1e-6);
            Assert.AreEqual(7f / 15, one.Color.z, 1e-6);
        }

        [TestCase(1, 4)]
        [TestCase(2, 16)]
        [TestCase(3, 64)]
        public void OversubscribedLastBinFallsBackBeforeExhaustingScratch(int level, int size)
        {
            // Three half-red groups prefer the all-red final proxy for their
            // red members. Together they would put 2.5 times the nominal
            // membership into the last bin, past the end of its scratch space.
            var data = new QuestSplatData[4 * size];
            for (int i = 0; i < data.Length; ++i)
                data[i] = Point(Vector3.zero, i >= 3 * size || i % 2 == 0 ? Vector3.right : Vector3.up);
            var tree = QuestLodBuilder.Build(data);
            int start = tree.Cells[0].Offset(level);
            for (int i = 0; i < 3; ++i)
                Assert.AreEqual(.5f, tree.Proxies[start + i].Color.x, 1e-6);
            Assert.AreEqual(1, tree.Proxies[start + 3].Color.x, 1e-6);
        }

        [Test]
        public void ConsecutiveCellsReuseScratchWithoutLeakingColorsOrMembers()
        {
            var input = new QuestSplatData[513];
            for (int i = 0; i < input.Length; ++i)
                input[i] = Point(new Vector3(i / 256 * 32, 0, 0),
                    i >= 256 ? Vector3.forward : i % 16 <= 4 ? Vector3.right : Vector3.up);
            var tree = QuestLodBuilder.Build(input);
            var copy = QuestLodBuilder.Build(input);
            CollectionAssert.AreEqual(tree.OriginalIds, copy.OriginalIds);
            CollectionAssert.AreEqual(tree.Proxies.ToArray(), copy.Proxies.ToArray());
            Assert.IsTrue(tree.IsValid(input.Length));
            for (int i = tree.Cells[1].ProxyStart; i < tree.Proxies.Length; ++i)
                Assert.Less(((Vector3)tree.Proxies[i].Color - Vector3.forward).magnitude, 5e-6f);
            Assert.AreEqual(input[512], tree.Proxies[tree.Cells[2].Offset(3)]);
        }
    }
}
