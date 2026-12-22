using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestCullingBudgetTests
    {
        [TestCase(8)]
        [TestCase(9)]
        [TestCase(10)]
        [TestCase(11)]
        [TestCase(66)]
        public void TiedCellsRefineInIndexOrderAcrossPartialHeapLevels(int length)
        {
            var cells = new QuestLodCell[length];
            for (int i = 0; i < length; ++i) cells[i] = new QuestLodCell(64 * i, 64, 21 * i);
            var planner = new QuestLodPlanner(cells, 64 * length, new Vector4[length]);
            // All priorities are zero. Three full cells and one 16-splat level fit.
            planner.Begin(new QuestLodView { SplatBudget = length + 3 * 63 + 15 }, Matrix4x4.identity);
            for (int i = length - 1; i >= 0; --i) planner.Consider(i, default, Matrix4x4.identity, true, false);
            planner.Refine();
            for (int i = 0; i < length; ++i)
            {
                Assert.IsTrue(planner.Range(i, out _, out int count, out _));
                Assert.AreEqual(i < 3 ? 64 : i == 3 ? 16 : 1, count);
            }
        }

        [Test]
        public void ProxyOutsideOriginalCenterBoundsKeepsItsOwnSphereAndBothEyes()
        {
            var tree = new QuestLodTree(new int[256], new[] { new QuestLodCell(0, 256, 0) },
                new QuestSplatData[84]);
            var centers = new Vector3[340];
            var radii = new float[centers.Length];
            for (int i = 0; i < centers.Length; ++i) centers[i] = Vector3.right;
            centers[257] = 3f * Vector3.left;
            centers[258] = Vector3.left;
            radii[258] = 1f; // Tangent to x = 0.
            centers[259] = 0.75f * Vector3.left;
            var selection = new QuestSplatSelection(centers, radii, tree, new Vector4[1]);
            var a = new[] { new Plane(Vector3.right, 0f) };
            var b = new[] { new Plane(Vector3.left, -2f) };
            var inside = new[] { new Plane(Vector3.up, 0.25f) };

            void Check(Plane[] left, Plane[] right, int expected, bool farVisible, bool all)
            {
                int count = selection.Select(Matrix4x4.identity, Vector3.zero, left, right, 0, false,
                    default, default, Quaternion.identity, new QuestLodView { SplatBudget = 64 });
                Assert.AreEqual(expected, count);
                Assert.AreEqual(count, selection.ProxyCount);
                bool Has(int id) => System.Array.IndexOf(selection.Order, id, 0, count) >= 0;
                Assert.AreEqual(farVisible, Has(257));
                Assert.IsTrue(Has(258));
                Assert.AreEqual(all, Has(259));
            }

            Check(a, null, 62, false, false);
            Check(a, b, 63, true, false);
            Check(b, a, 63, true, false);
            Check(a, inside, 64, true, true);
            Check(inside, b, 64, true, true);
            Check(a, null, 62, false, false);
        }

        [Test]
        public void CellPlaneMasksFollowBothEyesAndAreResetOnEveryView()
        {
            var cells = new[] { new QuestLodCell(0, 2, 0), new QuestLodCell(2, 2, 3) };
            var tree = new QuestLodTree(new[] { 0, 1, 2, 3 }, cells, new QuestSplatData[6]);
            var centers = new Vector3[10];
            centers[0] = 4f * Vector3.left;
            centers[1] = 2f * Vector3.left;
            centers[2] = 2f * Vector3.right;
            centers[3] = 4f * Vector3.right;
            for (int i = 4; i < centers.Length; ++i)
                centers[i] = (i < 7 ? -3f : 3f) * Vector3.right;
            var selection = new QuestSplatSelection(centers, new float[10], tree, new Vector4[2]);
            var left = new Plane[6];
            for (int i = 0; i < 5; ++i) left[i] = new Plane(Vector3.up, 1f);
            left[5] = new Plane(Vector3.right, -3f);
            var right = new[] { new Plane(Vector3.left, -1f) };

            void Check(Plane[] a, Plane[] b, params int[] expected)
            {
                int count = selection.Select(Matrix4x4.identity, Vector3.zero, a, b, 0, false,
                    default, default, Quaternion.identity);
                Assert.AreEqual(expected.Length, count);
                for (int i = 0; i < count; ++i) Assert.AreEqual(expected[i], selection.Order[i]);
            }

            Check(left, right, 0, 3, 1); // First cell entirely inside right eye, second crosses left plane 5.
            right[0] = new Plane(Vector3.left, -3f);
            Check(left, right, 0, 3);
            Check(right, left, 0, 3);
            Check(left, null, 3);
            Check(null, null, 0, 3, 1, 2);
        }

        [Test]
        public void UnaffordableTopCellDoesNotBlockSmallerTailUpgrade()
        {
            var cells = new[] { new QuestLodCell(0, 256, 0), new QuestLodCell(256, 17, 84) };
            var plan = new QuestLodPlanner(cells, 273, new Vector4[2]);
            // Tied priorities. The first cell needs 12 more slots, the second just one.
            plan.Begin(new QuestLodView { SplatBudget = 6 }, Matrix4x4.identity);
            plan.Consider(0, default, Matrix4x4.identity, true, false);
            plan.Consider(1, default, Matrix4x4.identity, true, false);
            plan.Refine();
            Assert.IsTrue(plan.Range(0, out _, out int first, out _));
            Assert.IsTrue(plan.Range(1, out _, out int second, out _));
            Assert.AreEqual(4, first);
            Assert.AreEqual(2, second);
            Assert.IsFalse(plan.OverBudget);
        }

        [Test]
        public void ExhaustedBudgetStillAdmitsFreeRefinements()
        {
            var cells = new[] { new QuestLodCell(0, 64, 0), new QuestLodCell(64, 1, 21) };
            var plan = new QuestLodPlanner(cells, 65, new Vector4[2]);
            plan.Begin(new QuestLodView { SplatBudget = 2 }, Matrix4x4.identity);
            plan.Consider(0, default, Matrix4x4.identity, true, false);
            plan.Consider(1, default, Matrix4x4.identity, true, false);
            plan.Refine();
            Assert.IsTrue(plan.Range(1, out int start, out int count, out bool proxy));
            Assert.AreEqual(64, start);
            Assert.AreEqual(1, count);
            Assert.IsFalse(proxy);
            Assert.IsFalse(plan.OverBudget);
        }

        [Test]
        public void VisibleOriginalsFitUnlessPixelBudgetRestrictsThem()
        {
            var cells = new[] { new QuestLodCell(0, 64, 0), new QuestLodCell(64, 64, 21) };
            var plan = new QuestLodPlanner(cells, 128, new Vector4[2]);
            var view = new QuestLodView
            {
                Left = new QuestLodEye(Matrix4x4.identity, Matrix4x4.identity),
                HalfSize = new Vector2(32f, 32f), Near = 0.1f, Far = 10f, SplatBudget = 64
            };
            void Check(float pixels, int expected)
            {
                view.PixelBudget = pixels;
                plan.Begin(view, Matrix4x4.identity);
                plan.Consider(0, default, Matrix4x4.identity, false, false);
                plan.Consider(1, default, Matrix4x4.identity, true, false);
                plan.Refine();
                Assert.IsFalse(plan.Range(0, out _, out _, out _));
                Assert.IsTrue(plan.Range(1, out _, out int count, out bool proxy));
                Assert.AreEqual(expected, count);
                Assert.AreEqual(expected < 64, proxy);
                Assert.AreEqual(9.6f * expected, plan.EstimatedPixels, 0.001f);
                Assert.IsFalse(plan.OverBudget);
            }
            Check(0f, 64);
            Check(50f, 4);
            Check(0f, 64);
        }
    }
}
