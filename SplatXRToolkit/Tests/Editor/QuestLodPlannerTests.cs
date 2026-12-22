using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestLodPlannerTests
    {
        private static readonly QuestLodCell[] Cells =
        {
            new QuestLodCell(0, 64, 0), new QuestLodCell(64, 64, 21)
        };

        private static QuestLodPlanner Plan(int budget, float pixels = 0f, bool secondVisible = true,
            bool stereo = false, Vector4 weights = default)
        {
            var planner = new QuestLodPlanner(Cells, 128, new[] { weights, weights });
            Matrix4x4 clip = Matrix4x4.identity;
            clip.SetRow(3, new Vector4(0, 0, 1, 0));
            var eye = new QuestLodEye(clip, Matrix4x4.identity);
            var view = new QuestLodView
            {
                SplatBudget = budget, PixelBudget = pixels, HalfSize = new Vector2(10, 10),
                Near = 0.05f, Far = 1000f, Left = eye, Right = eye
            };
            planner.Begin(view, Matrix4x4.identity);
            planner.Consider(0, new Bounds(Vector3.forward, Vector3.one), Matrix4x4.identity, true, stereo);
            planner.Consider(1, new Bounds(100f * Vector3.forward, Vector3.one), Matrix4x4.identity,
                secondVisible, secondVisible && stereo);
            planner.Refine();
            return planner;
        }

        [Test]
        public void PreservesCoarseCoverageAndPrioritizesNearDetail()
        {
            var plan = Plan(65);
            Assert.IsTrue(plan.Range(0, out int a, out int n, out bool proxyA));
            Assert.IsTrue(plan.Range(1, out int b, out int m, out bool proxyB));
            Assert.AreEqual(0, a);
            Assert.AreEqual(64, n);
            Assert.IsFalse(proxyA);
            Assert.AreEqual(169, b);
            Assert.AreEqual(1, m);
            Assert.IsTrue(proxyB);
            Assert.IsFalse(plan.OverBudget);
        }

        [Test]
        public void ReportsInfeasibleBudgetWithoutDroppingCells()
        {
            var plan = Plan(1);
            Assert.IsTrue(plan.OverBudget);
            for (int i = 0; i < 2; ++i)
            {
                Assert.IsTrue(plan.Range(i, out _, out int count, out bool proxy));
                Assert.AreEqual(1, count);
                Assert.IsTrue(proxy);
            }
        }

        [Test]
        public void HiddenCellCostsNothingAndTwoEyesShareOneOrder()
        {
            var mono = Plan(0, 180f, false);
            var stereo = Plan(0, 180f, false, true);
            Assert.IsFalse(mono.Range(1, out _, out _, out _));
            Assert.IsTrue(mono.Range(0, out _, out int n, out _));
            Assert.IsTrue(stereo.Range(0, out _, out int s, out _));
            Assert.AreEqual(16, n);
            Assert.AreEqual(4, s);
            Assert.AreEqual(76.8f, stereo.EstimatedPixels, 0.001f);
        }

        [Test]
        public void SkipsIntermediateLevelWhenItsEllipsesWouldExceedCost()
        {
            var plan = Plan(16, 200f, false, false, new Vector4(10, 0, 10, 0));
            Assert.IsTrue(plan.Range(0, out int start, out int count, out bool proxy));
            Assert.AreEqual(128, start);
            Assert.AreEqual(16, count);
            Assert.IsTrue(proxy);
            Assert.IsFalse(plan.OverBudget);
        }

        [Test]
        public void BehindAndOffscreenCentersKeepCoverageWithoutUnboundedPixelCosts()
        {
            Matrix4x4 clip = Matrix4x4.identity;
            clip.SetRow(3, new Vector4(0, 0, 1, 0));
            var planner = new QuestLodPlanner(Cells, 128, new[] { Vector4.one, Vector4.one });
            planner.Begin(new QuestLodView
            {
                Near = 0.1f, Far = 100f, Left = new QuestLodEye(clip, Matrix4x4.identity),
                HalfSize = new Vector2(360, 360), PixelBudget = 100f, SplatBudget = 2
            }, Matrix4x4.identity);
            planner.Consider(0, new Bounds(Vector3.back, Vector3.one), Matrix4x4.identity, true, false);
            planner.Consider(1, new Bounds(new Vector3(100, 0, 1), Vector3.one), Matrix4x4.identity, true, false);
            planner.Refine();
            Assert.AreEqual(0, planner.EstimatedPixels);
            Assert.IsFalse(planner.OverBudget);
            Assert.IsTrue(planner.Range(1, out _, out int count, out _));
            Assert.AreEqual(1, count);
        }

        [Test]
        public void SelectionIncludesOnlyOneLevelAndNoCroppedOrDuplicateIds()
        {
            var ids = new int[128];
            var centers = new Vector3[170];
            for (int i = 0; i < 128; ++i)
            {
                ids[i] = i;
                centers[i] = i < 64 ? Vector3.forward : 100f * Vector3.forward;
            }
            for (int i = 128; i < 170; ++i)
                centers[i] = i < 149 ? Vector3.forward : 100f * Vector3.forward;
            var tree = new QuestLodTree(ids, Cells, new QuestSplatData[42]);
            Assert.IsTrue(tree.IsValid(128));
            var selection = new QuestSplatSelection(centers, new float[centers.Length], tree, new Vector4[2]);
            int count = selection.Select(Matrix4x4.identity, Vector3.zero, null, null, 0, true,
                new Vector3(-1, -1, 90), new Vector3(1, 1, 110), Quaternion.identity,
                new QuestLodView { SplatBudget = 4 });
            Assert.AreEqual(4, count);
            Assert.AreEqual(4, selection.ProxyCount);
            for (int i = 0; i < count; ++i) Assert.AreEqual(165 + i, selection.Order[i]);
        }

        [Test]
        public void BakeDetectsStaleSourcesEvenAtSameCount()
        {
            var a = new TextAsset("header\n0,0,2,1,1,0,0,1,0,0,1,0,1\n");
            var b = new TextAsset("header\n0,0,3,1,1,0,0,1,0,0,1,0,1\n");
            QuestLodAsset asset = null;
            try
            {
                asset = QuestLodBaker.Bake(a);
                Assert.IsNotNull(asset.Read(a, 1));
                Assert.IsNull(asset.Read(b, 1));
                Assert.IsNull(asset.Read(a, 2));
            }
            finally
            {
                if (asset != null) Object.DestroyImmediate(asset);
                Object.DestroyImmediate(a);
                Object.DestroyImmediate(b);
            }
        }
    }
}
