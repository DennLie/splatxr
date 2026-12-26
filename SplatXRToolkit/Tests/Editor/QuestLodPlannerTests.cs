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

        [TestCase(false)]
        [TestCase(true)]
        public void PulseHistoryRestoresInputsWithoutHidingOtherViews(bool skip)
        {
            var clip = Matrix4x4.identity;
            clip.SetRow(3, new Vector4(0, 0, 1, 0));
            var projection = Matrix4x4.identity;
            var eye = new QuestLodEye(clip, projection);
            Assert.IsTrue(eye.SameProjection(new QuestLodEye(clip, projection)));
            projection.m02 = .00001f;
            Assert.IsFalse(eye.SameProjection(new QuestLodEye(clip, projection)));
            var view = new QuestLodView
            {
                Near = .05f, Far = 100f, HalfSize = new Vector2(32f, 32f),
                SplatBudget = 5, StabilizeLod = true, SkipPixelEstimate = skip, Left = eye
            };
            var planner = new QuestLodPlanner(Cells, 128, new Vector4[2]);
            int First(float depth)
            {
                planner.Begin(view, Matrix4x4.identity);
                planner.Consider(0, new Bounds(new Vector3(0, 0, depth), .05f * Vector3.one), Matrix4x4.identity, true, false);
                planner.Consider(1, new Bounds(Vector3.forward, .05f * Vector3.one), Matrix4x4.identity, true, false);
                planner.Refine();
                Assert.IsTrue(planner.Range(0, out _, out int count, out _));
                return count;
            }

            Assert.AreEqual(4, First(.9f));
            Assert.AreEqual(4, First(1.18f));
            planner.SavePulseHistory();
            Assert.AreEqual(1, First(3f));
            Assert.AreEqual(1, First(1.18f));
            planner.RestorePulseHistory();
            Assert.AreEqual(4, First(1.18f));
            Assert.AreEqual(1, First(3f));
            planner.SavePulseHistory();
            Assert.AreEqual(1, First(.9f));
            // The seeded view lost its refinement. The saved input was
            // still fine, so this near tie distinguishes input from output.
            planner.RestorePulseHistory();
            Assert.AreEqual(4, First(1.18f));
            planner.RestorePulseHistory();
            view.ResetHistory = true;
            Assert.AreEqual(1, First(1.18f));
        }

        [TestCase(511, 1)]
        [TestCase(512, 1)]
        [TestCase(1025, 65)]
        public void StableRefinementMatchesExactHeapAcrossViews(int count, int tail) =>
            CompareHeaps(count, tail, true);

        [TestCase(false)]
        [TestCase(true)]
        public void StableRefinementRetainsCloseChoicesAndReleasesStaleOnes(bool skip)
        {
            var clip = Matrix4x4.identity;
            clip.SetRow(3, new Vector4(0, 0, 1, 0));
            var view = new QuestLodView
            {
                Near = .05f, Far = 100f, HalfSize = new Vector2(32f, 32f), SplatBudget = 5,
                StabilizeLod = true, SkipPixelEstimate = skip, Left = new QuestLodEye(clip, Matrix4x4.identity)
            };
            var planner = new QuestLodPlanner(Cells, 128, new Vector4[2]);
            void Check(float first, int expected)
            {
                planner.Begin(view, Matrix4x4.identity);
                planner.Consider(0, new Bounds(new Vector3(0, 0, first), .05f * Vector3.one), Matrix4x4.identity, true, false);
                planner.Consider(1, new Bounds(Vector3.forward, .05f * Vector3.one), Matrix4x4.identity, true, false);
                planner.Refine();
                Assert.IsTrue(planner.Range(0, out _, out int a, out _));
                Assert.IsTrue(planner.Range(1, out _, out int b, out _));
                Assert.AreEqual(expected, a);
                Assert.AreEqual(5 - a, b);
                Assert.IsFalse(planner.OverBudget);
            }

            Check(.9f, 4);
            Check(1.18f, 4);
            Check(3f, 1);
            Check(.9f, 1);
            view.StabilizeLod = false;
            Check(.97f, 4);
            Check(1.18f, 1);
            view.StabilizeLod = true;
            Check(.97f, 4);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void StableRefinementTapersContinuouslyAtThePaddedEdge(bool vertical)
        {
            var clip = Matrix4x4.identity;
            var eye = new QuestLodEye(clip, Matrix4x4.identity);
            var view = new QuestLodView { Near = .05f, Far = 100f, HalfSize = new Vector2(50f, 50f) };
            foreach (float sign in new[] { -1f, 1f })
            {
                float last = 1f;
                for (int i = 0; i <= 160; ++i)
                {
                    float d = .01f * i;
                    Vector3 center = Vector3.forward + (vertical ? Vector3.up : Vector3.right) * (d * sign);
                    view.StabilizeLod = false;
                    var plain = eye.Project(center, .05f, view);
                    view.StabilizeLod = true;
                    var stable = eye.Project(center, .05f, view);
                    Assert.AreEqual(plain.VisibleArea(.01f, 4, view.HalfSize),
                        stable.VisibleArea(.01f, 4, view.HalfSize));
                    float weight = stable.AngularScale * (1f + d * d) / 2500f;
                    Assert.That(weight, Is.InRange(last - .06f, last + .00001f));
                    if (i <= 25) Assert.AreEqual(1f, weight, .0001f);
                    last = weight;
                }
                Assert.That(last, Is.InRange(.01f, .65f));
            }
        }

        [Test]
        public void StableRefinementDoesNotDivideByZeroAtCameraOrigin()
        {
            var clip = Matrix4x4.identity;
            clip.SetRow(3, new Vector4(0, 0, 1, 0));
            var eye = new QuestLodEye(clip, Matrix4x4.identity);
            var view = new QuestLodView
            {
                Near = 0f, Far = 100f, HalfSize = new Vector2(32f, 32f),
                SkipPixelEstimate = true, StabilizeLod = true
            };
            var projection = eye.Project(Vector3.zero, 0f, view);
            Assert.IsTrue(float.IsFinite(projection.AngularScale));
        }

        [TestCase(true, 0.6f)]
        [TestCase(false, 0.6f)]
        [TestCase(true, 0f)]
        [TestCase(false, 0f)]
        public void PriorityOnlyProjectionMatchesPixelPathAcrossBothEyes(bool stable, float reduction)
        {
            var view = new QuestLodView
            {
                Near = .05f, Far = 500f, HalfSize = new Vector2(528, 600),
                StabilizeLod = stable, PeripheralReduction = reduction
            };
            foreach (float offset in new[] { -.043f, 0f, .039f })
            foreach (float scale in new[] { -.7f, 0f, .00001f, 1f, 1.24f })
            {
                var projection = Matrix4x4.identity;
                projection.m00 = scale;
                projection.m11 = scale == 0 ? 0f : -.85f;
                projection.m02 = offset;
                projection.m12 = .5f * offset;
                var clip = projection;
                clip.m01 = .027f;
                clip.m03 = .032f;
                clip.m13 = -.004f;
                clip.m30 = .042f;
                clip.m32 = 1f;
                clip.m33 = 0f;
                var eye = new QuestLodEye(clip, projection);
                foreach (float z in new[] { -1f, 0f, .049f, .05f, .051f, 2f, 501f })
                foreach (float x in new[] { -1.32f, -.7f, 0f, .2679492f, .7f, 1.27f })
                foreach (float extent in new[] { 0f, .017f, 1.5f })
                {
                    var center = new Vector3(x, x * z * .61f, z);
                    var full = eye.Project(center, extent, view);
                    float actual = eye.ProjectPriority(center, extent, view);
                    Assert.IsTrue(actual >= 0f && actual < float.PositiveInfinity);
                    Assert.AreEqual(full.AngularScale, actual);
                    Assert.IsTrue(full.AngularScale == eye.ProjectPriority(center, extent, view),
                        "The expression must also match before assignment to a float.");
                }
            }

            // An uninitialized eye can be present in a default view.
            Assert.AreEqual(0f, default(QuestLodEye).ProjectPriority(Vector3.zero, .01f, view));
        }

        [TestCase(511, 1)]
        [TestCase(512, 1)]
        [TestCase(512, 7)]
        [TestCase(1025, 65)]
        public void CountRefinementMatchesExactHeapAcrossViews(int count, int tail) =>
            CompareHeaps(count, tail, false);

        private static void CompareHeaps(int count, int tail, bool stabilize)
        {
            int originals = (count - 1) * 256 + tail;
            var cells = new QuestLodCell[count];
            var weights = new Vector4[count];
            var detail = new float[count * 3];
            for (int i = 0; i < count; ++i)
            {
                cells[i] = new QuestLodCell(i * 256, i + 1 == count ? tail : 256, i * 84);
                weights[i] = new Vector4(.012f, .017f, .022f, .027f) * (1 + i % 9);
                bool boost = i % 3 == 2 && i + 1 < count;
                detail[i * 3] = 1;
                detail[i * 3 + 1] = boost ? 1.5f : 1f;
                detail[i * 3 + 2] = boost ? 5f : 1f;
            }
            var plain = new QuestLodPlanner(cells, originals, weights, detail);
            var reference = new QuestLodPlanner(cells, originals, weights, detail);
            var clip = Matrix4x4.identity;
            clip.SetRow(3, new Vector4(0, 0, 1, 0));
            int minimum = (count - 1) * 4 + cells[count - 1].Size(3);
            int frame = 0;
            foreach (int budget in new[] { minimum - 1, minimum, minimum + 6, minimum + 12, 57 * count, 35 * count, originals - 1, minimum + 48 })
            {
                var view = new QuestLodView
                {
                    Near = .05f, Far = 100f, HalfSize = new Vector2(505, 528),
                    SplatBudget = budget, PeripheralReduction = .7f, StabilizeLod = stabilize,
                    PrioritizeLocalDetail = frame >= 2 && frame < 7,
                    Left = new QuestLodEye(clip, Matrix4x4.identity)
                };
                plain.Begin(view, Matrix4x4.identity);
                // A finite but unreachable pixel cap forces the original global heap.
                view.PixelBudget = float.MaxValue;
                reference.Begin(view, Matrix4x4.identity);
                for (int i = 0; i < count; ++i)
                {
                    // Ties including zero scores, clamped priorities, motion and returning cells.
                    float size = i % 11 == 0 ? 0f : i % 13 == 0 ? 100f : .03f * (1 + i % 17);
                    var center = new Vector3(frame * .05f, 0, .1f + i % 9);
                    var bounds = new Bounds(center, Vector3.one * size);
                    bool visible = frame != 5 || i % 6 != 0;
                    plain.Consider(i, bounds, Matrix4x4.identity, visible, false);
                    reference.Consider(i, bounds, Matrix4x4.identity, visible, false);
                }
                plain.Refine();
                reference.Refine();
                Assert.AreEqual(reference.PlannedCount, plain.PlannedCount);
                Assert.AreEqual(reference.EstimatedPixels, plain.EstimatedPixels);
                Assert.AreEqual(reference.OverBudget, plain.OverBudget);
                for (int i = 0; i < count; ++i)
                {
                    bool a = reference.Range(i, out int aStart, out int aSize, out bool aProxy);
                    bool b = plain.Range(i, out int bStart, out int bSize, out bool bProxy);
                    if (a != b || aStart != bStart || aSize != bSize || aProxy != bProxy)
                        Assert.Fail($"Different choice in cell {i} on frame {frame}");
                }
                ++frame;
            }
        }

        [TestCase(511, 1, 0, false)]
        [TestCase(512, 256, 0, false)]
        [TestCase(521, 1, 0, false)]
        [TestCase(768, 2, 0, false)]
        [TestCase(768, 19, 0, false)]
        [TestCase(768, 65, 33, false)]
        [TestCase(1025, 253, 5, false)]
        [TestCase(511, 19, 0, true)]
        [TestCase(512, 256, 0, true)]
        [TestCase(768, 65, 33, true)]
        [TestCase(1025, 253, 5, true)]
        public void DeferredCostsMatchEagerHeapWhenCameraAndLimitsChange(int count, int tail, int extra, bool skip)
        {
            // Use one complete list of centers per pass, just like QuestSplatSelection.
            var cells = new QuestLodCell[count];
            var weights = new Vector4[count];
            var bounds = new Bounds[count];
            int originals = 0, proxies = 0, coarse = 0;
            for (int i = 0; i < count; ++i)
            {
                int n = i == count - 1 ? tail : i == 7 && extra != 0 ? extra : 256;
                var cell = cells[i] = new QuestLodCell(originals, n, proxies);
                originals += n;
                proxies += cell.Size(1) + cell.Size(2) + cell.Size(3);
                coarse += cell.Size(3);
                weights[i] = new Vector4(.019f, .001f, .012f, .04f) * (1 + i % 17);
                bounds[i] = new Bounds(new Vector3((i % 23 - 11) * .15f, (i % 7 - 3) * .05f,
                    .04f + .2f * (i % 31)), Vector3.one * (.02f + .015f * (i % 19)));
            }
            var actual = new QuestLodPlanner(cells, originals, weights);
            var expected = new QuestLodPlanner(cells, originals, weights);
            var clip = Matrix4x4.identity;
            clip.SetRow(3, new Vector4(0, 0, 1, 0));
            int frame = 0;
            foreach (int limit in new[] { coarse, coarse + 11, coarse + 12, 31 * count, coarse + 1,
                originals - 1, coarse - 1, 20 * count, 35 * count, 0, coarse, 0, originals })
            {
                Vector3 shift = new Vector3(frame * .03f, -.02f, .01f);
                var model = Matrix4x4.TRS(shift, Quaternion.Euler(0, frame * 3f, 0),
                    new Vector3(.9f, .7f, 1.2f));
                var view = new QuestLodView
                {
                    Near = .05f, Far = 100f, HalfSize = new Vector2(510, 528),
                    SplatBudget = limit, PixelBudget = frame == 8 || frame == 9 ? 9500000f : 0f,
                    PeripheralReduction = .7f, Left = new QuestLodEye(clip, Matrix4x4.identity),
                    Right = new QuestLodEye(clip * Matrix4x4.Translate(Vector3.left * .064f), Matrix4x4.identity)
                };
                // Exercise both changes of the switch on the same planner.
                // Keep it requested when the pixel budget starts to bind.
                view.SkipPixelEstimate = skip && frame != 1 && frame != 11;
                bool skipped = view.SkipPixelEstimate && view.PixelBudget == 0;
                actual.Begin(view, model, bounds);
                view.SkipPixelEstimate = false;
                // Force the reference down the general heap path. The limit never binds.
                if (view.PixelBudget == 0 && limit > 0 && limit < originals)
                    view.PixelBudget = float.MaxValue;
                expected.Begin(view, model);
                for (int i = 0; i < count; ++i)
                {
                    bool hidden = frame == 5 && i % 4 == 0;
                    bool left = !hidden && (i + frame) % 3 != 0;
                    bool right = !hidden && (i + frame) % 3 != 1;
                    actual.Consider(i, bounds[i], model, left, right);
                    expected.Consider(i, bounds[i], model, left, right);
                }
                actual.Refine();
                expected.Refine();
                Assert.AreEqual(expected.PlannedCount, actual.PlannedCount, $"count on frame {frame}");
                Assert.AreEqual(expected.OverBudget, actual.OverBudget, $"overflow on frame {frame}");
                Assert.AreEqual(skipped ? 0f : expected.EstimatedPixels, actual.EstimatedPixels, $"pixels on frame {frame}");
                for (int i = 0; i < count; ++i)
                {
                    bool a = actual.Range(i, out int aStart, out int aCount, out bool aProxy);
                    bool e = expected.Range(i, out int eStart, out int eCount, out bool eProxy);
                    if (a != e || aStart != eStart || aCount != eCount || aProxy != eProxy)
                        Assert.Fail($"Range differs on frame {frame}, cell {i}");
                }
                ++frame;
            }
        }

        [Test]
        public void DetailToggleReordersEqualCellsWithoutChangingCoverageOrCost()
        {
            var cells = new[] { new QuestLodCell(0, 256, 0), new QuestLodCell(256, 256, 84) };
            var detail = new[] { 1f, 1f, 1f, 1f, 2f, 3f };
            var planner = new QuestLodPlanner(cells, 512, new Vector4[2], detail);
            var clip = Matrix4x4.identity;
            clip.SetRow(3, new Vector4(0, 0, 1, 0));
            var view = new QuestLodView
            {
                Near = .05f, Far = 100f, HalfSize = new Vector2(32f, 32f),
                SplatBudget = 20, PixelBudget = 193, Left = new QuestLodEye(clip, Matrix4x4.identity)
            };
            foreach (bool on in new[] { false, true, true, false })
            {
                view.PrioritizeLocalDetail = on;
                planner.Begin(view, Matrix4x4.identity);
                for (int i = 0; i < cells.Length; ++i)
                    planner.Consider(i, new Bounds(Vector3.forward * 3, Vector3.one), Matrix4x4.identity, true, false);
                planner.Refine();
                Assert.IsTrue(planner.Range(0, out _, out int first, out bool firstProxy));
                Assert.IsTrue(planner.Range(1, out _, out int second, out bool secondProxy));
                Assert.AreEqual(on ? 4 : 16, first);
                Assert.AreEqual(on ? 16 : 4, second);
                Assert.IsTrue(firstProxy && secondProxy);
                Assert.AreEqual(20, planner.PlannedCount);
                Assert.AreEqual(192, planner.EstimatedPixels, .001f);
                Assert.IsFalse(planner.OverBudget);
            }
        }

        [Test]
        public void SelectionStorageFollowsActualPlanAndReusesLargestAllocation()
        {
            // Each cell has 64 originals and 16 + 4 + 1 proxies. Even a budget
            // of one needs two slots if both cells are visible.
            var tree = new QuestLodTree(new int[128], Cells, new QuestSplatData[42]);
            var centers = new Vector3[170];
            for (int i = 0; i < centers.Length; ++i) centers[i] = Vector3.forward;
            var selection = new QuestSplatSelection(centers, new float[centers.Length], tree, new Vector4[2]);
            int Run(int budget, Plane[] planes = null)
            {
                var clip = Matrix4x4.identity;
                clip.SetRow(3, new Vector4(0, 0, 1, 0));
                var view = new QuestLodView
                {
                    SplatBudget = budget, HalfSize = new Vector2(10, 10), Near = 0.05f, Far = 100f,
                    Left = new QuestLodEye(clip, Matrix4x4.identity)
                };
                return selection.Select(Matrix4x4.identity, Vector3.zero, planes, null, 0f,
                    false, default, default, Quaternion.identity, view);
            }
            Assert.AreEqual(0, Run(1, new[] { new Plane(Vector3.forward, -5f) }));
            Assert.AreEqual(0, selection.Order.Length);
            Assert.AreEqual(2, Run(1));
            Assert.IsTrue(selection.OverBudget);
            Assert.AreEqual(2, selection.Order.Length);
            Assert.AreEqual(148, selection.Order[0]);
            Assert.AreEqual(169, selection.Order[1]);
            Assert.AreEqual(5, Run(5));
            Assert.AreEqual(8, selection.Order.Length);
            var prior = selection.Order;
            Assert.AreEqual(2, Run(2));
            Assert.AreSame(prior, selection.Order);
            Assert.AreEqual(128, Run(0));
            Assert.AreEqual(128, selection.Order.Length);
            for (int i = 0; i < 128; ++i) Assert.AreEqual(i, selection.Order[i]);
            Assert.AreEqual(0, selection.ProxyCount);
            prior = selection.Order;
            Assert.AreEqual(2, Run(1));
            Assert.AreSame(prior, selection.Order);
        }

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

        [TestCase(0f, 0f, 1f)]
        [TestCase(0.25f, 0f, 1f)]
        [TestCase(0.48407837f, 0f, 0.65f)]
        [TestCase(0.8f, 0f, 0.3f)]
        [TestCase(-0.8f, 0f, 0.3f)]
        [TestCase(0.45f, 0.6f, 1f)]
        public void PeripheralWeightChangesOnlyRefinement(float offset, float extent, float expected)
        {
            var projection = Matrix4x4.identity;
            projection.m00 = 0.8f;
            projection.m02 = 0.4f;
            var clip = projection;
            clip.m03 = -projection.m02;
            var eye = new QuestLodEye(clip, projection);
            var view = new QuestLodView { Near = 0.05f, Far = 100f, HalfSize = new Vector2(32f, 32f) };
            var center = new Vector3(offset, 0, 1);
            var baseline = eye.Project(center, extent, view);
            view.PeripheralReduction = 0.7f;
            var focused = eye.Project(center, extent, view);
            Assert.AreEqual(expected, focused.AngularScale / baseline.AngularScale, 0.0001f);
            Assert.AreEqual(baseline.VisibleArea(0.01f, 4, view.HalfSize),
                focused.VisibleArea(0.01f, 4, view.HalfSize));
        }

        [TestCase(0f, false, 1)]
        [TestCase(0.7f, false, 4)]
        [TestCase(0.7f, true, 1)]
        public void CenterInEitherEyeWinsRefinementWithoutDroppingOtherCell(
            float reduction, bool stereo, int firstCount)
        {
            Matrix4x4 clip = Matrix4x4.identity;
            clip.SetRow(3, new Vector4(0, 0, 1, 0));
            var left = new QuestLodEye(clip, Matrix4x4.identity);
            clip.m03 = -0.82f;
            var view = new QuestLodView
            {
                Near = 0.05f, Far = 100f, HalfSize = new Vector2(32f, 32f), SplatBudget = 5,
                Left = left, Right = new QuestLodEye(clip, Matrix4x4.identity), PeripheralReduction = reduction
            };
            var planner = new QuestLodPlanner(Cells, 128, new Vector4[2]);
            planner.Begin(view, Matrix4x4.identity);
            planner.Consider(0, new Bounds(new Vector3(0, 0, 1.6f), 0.05f * Vector3.one), Matrix4x4.identity, true, stereo);
            planner.Consider(1, new Bounds(new Vector3(0.82f, 0, 1), 0.05f * Vector3.one), Matrix4x4.identity, true, stereo);
            planner.Refine();
            Assert.IsTrue(planner.Range(0, out _, out int a, out _));
            Assert.IsTrue(planner.Range(1, out _, out int b, out _));
            Assert.AreEqual(firstCount, a);
            Assert.AreEqual(5 - firstCount, b);
            Assert.IsFalse(planner.OverBudget);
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

        [TestCase(0f, 0f)]
        [TestCase(0.5f, 0.15625f)]
        [TestCase(1f, 0.5f)]
        [TestCase(1.5f, 0.84375f)]
        [TestCase(2f, 1f)]
        public void NearPlaneScalesCostByVolumeInFront(float depth, float fraction)
        {
            Matrix4x4 clip = Matrix4x4.identity;
            clip.SetRow(3, new Vector4(0, 0, 1, 0));
            var eye = new QuestLodEye(clip, Matrix4x4.identity);
            var view = new QuestLodView { Near = 1f, Far = 100f, HalfSize = new Vector2(32f, 32f) };
            var projection = eye.Project(Vector3.forward * depth, 1f, view);
            // At zero weight each of the ten quads only costs the shader's 9.6-pixel floor.
            Assert.AreEqual(96f * fraction, projection.VisibleArea(0f, 10, view.HalfSize), 0.001f);
        }

        [Test]
        public void PointCellExactlyOnNearPlaneKeepsFullCost()
        {
            var eye = new QuestLodEye(Matrix4x4.identity, Matrix4x4.identity);
            var view = new QuestLodView { Near = 1f, Far = 100f, HalfSize = new Vector2(32f, 32f) };
            var point = eye.Project(Vector3.zero, 0f, view);
            Assert.AreEqual(9.6f, point.VisibleArea(0f, 1, view.HalfSize), 0.001f);
        }

        [Test]
        public void NearPlaneBudgetUsesEachEyeAndRetainsCoverage()
        {
            Matrix4x4 clip = Matrix4x4.identity;
            clip.SetRow(3, new Vector4(0, 0, 1, 0));
            var left = new QuestLodEye(clip, Matrix4x4.identity);
            clip.m33 = 1f;
            var view = new QuestLodView
            {
                Near = 1f, Far = 100f, HalfSize = new Vector2(32f, 32f), PixelBudget = 310f,
                Left = left, Right = new QuestLodEye(clip, Matrix4x4.identity)
            };
            var planner = new QuestLodPlanner(Cells, 128, new Vector4[2]);
            var bounds = new Bounds(Vector3.forward, 2f * Vector3.forward);
            // Half of the bounding sphere is in front of the left eye's near
            // plane. The right eye sees the entire sphere in this synthetic view.
            void Check(bool stereo, int expected, float cost)
            {
                planner.Begin(view, Matrix4x4.identity);
                planner.Consider(0, bounds, Matrix4x4.identity, true, stereo);
                planner.Refine();
                Assert.IsTrue(planner.Range(0, out _, out int count, out _));
                Assert.AreEqual(expected, count);
                Assert.AreEqual(cost, planner.EstimatedPixels, 0.001f);
                Assert.IsFalse(planner.OverBudget);
            }

            Check(false, 64, 64 * 9.6f * 0.5f);
            Check(true, 16, 16 * 9.6f * 1.5f);
            Check(false, 64, 64 * 9.6f * 0.5f);
            view.PixelBudget = 0f;
            Check(true, 64, 64 * 9.6f * 1.5f);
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
