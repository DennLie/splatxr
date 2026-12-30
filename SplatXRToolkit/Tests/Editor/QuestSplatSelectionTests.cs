using System;
using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestSplatSelectionTests
    {
        static int Select(QuestSplatSelection selection, Plane[] left = null, Plane[] right = null,
            float padding = 0f)
        {
            return selection.Select(Matrix4x4.identity, Vector3.zero, left, right, padding,
                false, Vector3.zero, Vector3.zero, Quaternion.identity);
        }

        static void AssertOrder(QuestSplatSelection selection, int count, params int[] expected)
        {
            Assert.That(count, Is.EqualTo(expected.Length));
            for (int i = 0; i < count; ++i)
                Assert.That(selection.Order[i], Is.EqualTo(expected[i]), $"Draw slot {i}");
        }

        // The large crossing cell wins the first 256 slots. Only one
        // original in it survives the plane; the central cell costs 64.
        private static QuestSplatSelection NewVisiblePair(out QuestLodView view)
        {
            var cells = new[] { new QuestLodCell(0, 256, 0), new QuestLodCell(256, 256, 84) };
            var points = new Vector3[680];
            for (int i = 0; i < points.Length; ++i)
            {
                bool center = i < 256 || (i >= 512 && i < 596);
                int local = i < 512 ? i % 256 : (i - 512) % 84;
                points[i] = center
                    ? new Vector3((local & 1) == 0 ? -.04f : .04f, 0, local == 1 ? 2.00000024f : 2f)
                    : new Vector3(local == 0 ? .2f : 30f, 0, 2f);
            }
            var vp = new Matrix4x4 { m00 = 1, m11 = 1, m32 = 1 };
            view = new QuestLodView
            {
                SplatBudget = 320, StabilizeLod = true, SkipPixelEstimate = true,
                Near = .05f, Far = 100, HalfSize = new Vector2(320, 320),
                Left = new QuestLodEye(vp, Matrix4x4.identity), Right = new QuestLodEye(vp, Matrix4x4.identity)
            };
            return new QuestSplatSelection(points, new float[points.Length], 512, cells, new Vector4[2], null, false);
        }

        private static int VisiblePair(QuestSplatSelection s, QuestLodView view,
            bool precise = true, bool refine = true, bool crop = false)
        {
            var left = new[] { new Plane(new Vector3(-1, 0, 0), 1f) };
            var right = new[] { new Plane(new Vector3(-1, 0, 0), 1.03f) };
            return s.Select(Matrix4x4.identity, default, left, right, 0, crop,
                new Vector3(-100, -100, -100), new Vector3(100, 100, 100),
                Quaternion.identity, view, precise, 1, null, refine);
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void VisibleCellsAndExactDistanceAreIndependent(bool fill, bool exact)
        {
            var s = NewVisiblePair(out var v);
            v.FillVisible = fill;
            v.ExactDistance = exact;
            int n = VisiblePair(s, v);
            Assert.AreEqual(fill ? 257 : 65, n);
            Assert.AreEqual(fill ? 192 : 0, s.FilledVisibleCount);
            Assert.AreEqual(fill ? 0 : 64, s.ProxyCount);
            Assert.AreEqual(exact, s.UsedExactDistance);
            Assert.AreEqual(exact ? 36864 + 512 * 16 : 0, s.ExactScratchBytes);
            int start = fill ? 0 : 512;
            Assert.AreEqual(256, s.Order[0]);
            Assert.AreEqual(start + (exact ? 1 : 0), s.Order[1]);
            Assert.AreEqual(start + (exact ? 0 : 1), s.Order[2]);
            for (int i = 3; i < n; ++i) Assert.AreEqual(start + i - 1, s.Order[i]);
            var parked = s.ExchangeOrder(null);
            Assert.IsFalse(s.UsedExactDistance);
            Assert.Zero(s.FilledVisibleCount);
            Assert.AreEqual(n, VisiblePair(s, v));
            for (int i = 0; i < n; ++i) Assert.AreEqual(parked[i], s.Order[i]);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ColdFillDoesNotDependOnExactSortCapacity(bool exact)
        {
            // 191 original cells and four 64-proxy cells total 49,152.
            // Culling a single original frees the last slot for one upgrade.
            const int n = 195, budget = 49152 + 191;
            var cells = new QuestLodCell[n];
            var points = new Vector3[n * 340];
            for (int i = 0; i < n; ++i) cells[i] = new QuestLodCell(i * 256, 256, i * 84);
            for (int i = 0; i < points.Length; ++i)
                points[i] = new Vector3((i & 1) == 0 ? -.04f : .04f, 0, 2f);
            points[0].x = 1.1f;
            var s = new QuestSplatSelection(points, new float[points.Length], n * 256,
                cells, new Vector4[n], null, false);
            var eye = new QuestLodEye(new Matrix4x4 { m00 = 1, m11 = 1, m32 = 1 }, Matrix4x4.identity);
            var v = new QuestLodView
            {
                SplatBudget = budget, StabilizeLod = true, SkipPixelEstimate = true,
                FillVisible = true, ExactDistance = exact, Near = .05f, Far = 100,
                Left = eye, Right = eye, HalfSize = new Vector2(320, 320)
            };
            Assert.AreEqual(budget, VisiblePair(s, v));
            Assert.AreEqual(192, s.FilledVisibleCount);
            Assert.AreEqual(192, s.ProxyCount);
            Assert.AreEqual(exact, s.UsedExactDistance);
        }

        [Test]
        public void FirstFillAfterLiveOptInIsNotBlockedByAdmissionHysteresis()
        {
            var s = NewVisiblePair(out var v);
            Assert.AreEqual(65, VisiblePair(s, v));
            v.FillVisible = true;
            Assert.AreEqual(257, VisiblePair(s, v));
            s.SavePulseHistory();
            var moved = v;
            moved.SplatBudget = 64;
            VisiblePair(s, moved);
            s.RestorePulseHistory();
            Assert.AreEqual(257, VisiblePair(s, v));
            v.FillVisible = false;
            Assert.AreEqual(65, VisiblePair(s, v));
            v.DiscardLastLevels = true;
            v.FillVisible = true;
            Assert.AreEqual(257, VisiblePair(s, v));
        }

        [Test]
        public void LiveQualityRechecksEveryGuardAndReturnsToTheLegacyLayout()
        {
            var s = NewVisiblePair(out var v);
            v.ExactDistance = v.FillVisible = true;
            Assert.AreEqual(257, VisiblePair(s, v));
            Assert.AreEqual(257, VisiblePair(s, v, refine: false));
            Assert.IsFalse(s.UsedExactDistance);
            Assert.Zero(s.ExactScratchBytes);
            Assert.AreEqual(192, s.FilledVisibleCount);
            for (int mode = 0; mode < 6; ++mode)
            {
                var guarded = v;
                guarded.ResetHistory = true;
                if (mode == 0) guarded.PixelBudget = 10000000;
                if (mode == 1) guarded.StabilizeLod = false;
                if (mode == 2) guarded.SkipPixelEstimate = false;
                if (mode == 3) guarded.SplatBudget = 0;
                int n = VisiblePair(s, guarded, precise: mode != 4, crop: mode == 5);
                Assert.IsFalse(s.UsedExactDistance);
                Assert.Zero(s.FilledVisibleCount);
                Assert.Zero(s.ExactScratchBytes);
                int[] expected = s.Order.AsSpan(0, n).ToArray();
                guarded.FillVisible = guarded.ExactDistance = false;
                Assert.AreEqual(n, VisiblePair(s, guarded, precise: mode != 4, crop: mode == 5));
                for (int i = 0; i < n; ++i) Assert.AreEqual(expected[i], s.Order[i]);
            }
        }

        [Test]
        public void SupplementalHistoryReplaysAndExactScratchCanBeRetiredAfterJoining()
        {
            var s = NewVisiblePair(out var v);
            v.FillVisible = v.ExactDistance = true;
            int count = VisiblePair(s, v);
            Assert.AreEqual(257, count);
            int[] accepted = s.Order.AsSpan(0, count).ToArray();
            s.SavePulseHistory();
            var pulse = v;
            pulse.SplatBudget = 64;
            Assert.LessOrEqual(VisiblePair(s, pulse), 64);
            s.RestorePulseHistory();
            Assert.AreEqual(count, VisiblePair(s, v));
            v.DiscardLastLevels = true;
            Assert.AreEqual(count, VisiblePair(s, v));
            s.ReleaseExactScratch();
            Assert.IsFalse(s.UsedExactDistance);
            Assert.Zero(s.ExactScratchBytes);
            for (int i = 0; i < count; ++i) Assert.AreEqual(accepted[i], s.Order[i]);
        }

        [Test]
        public void LiveQualityFieldsAreSeparateSerializedOptIns()
        {
            var owner = new GameObject("Live quality defaults");
            owner.SetActive(false);
            try
            {
                var renderer = owner.AddComponent<BaseRendererSplatXR>();
                var serialized = new UnityEditor.SerializedObject(renderer);
                var fill = serialized.FindProperty("questFillVisible");
                var exact = serialized.FindProperty("questExactDistance");
                Assert.IsNotNull(fill);
                Assert.IsNotNull(exact);
                Assert.IsFalse(fill.boolValue || exact.boolValue);
                exact.boolValue = true;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                Assert.IsTrue(renderer.questExactDistance);
                Assert.IsFalse(renderer.questFillVisible);
                Assert.IsFalse(renderer.QuestUsesExactDistance);
                Assert.Zero(renderer.QuestFilledVisibleCount);
                Assert.Zero(renderer.QuestExactScratchBytes);
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }

        [Test]
        public void LiveQualityKeepsTheOriginalCallSignatures()
        {
            var select = typeof(QuestSplatSelection).GetMethod("Select").GetParameters();
            var render = typeof(QuestSplatRenderer).GetMethod("Render").GetParameters();
            Assert.AreEqual(15, select.Length);
            Assert.AreEqual("cascade", select[select.Length - 1].Name);
            Assert.AreEqual("blendOriginals", render[render.Length - 1].Name);
        }

        [TestCase(31, false)]
        [TestCase(32, true)]
        [TestCase(33, false)]
        [TestCase(65, true)]
        public void GroupedCellsMatchOrdinaryBlocksAcrossBothEyes(int fullCells, bool shear)
        {
            int n = fullCells * 256 + 3;
            var cells = new QuestLodCell[fullCells + 1];
            for (int i = 0; i <= fullCells; ++i)
                cells[i] = new QuestLodCell(i * 256, i < fullCells ? 256 : 3, i * 84);
            var positions = new Vector3[n + fullCells * 84 + 3];
            var radii = new float[positions.Length];
            for (int i = 0; i < positions.Length; ++i)
            {
                int cell = i < n ? i / 256 : (i - n) / 84;
                float x = cell < 32 ? -8f : cell < 64 ? 16f : .25f;
                positions[i] = new Vector3(x + (i % 5) * .125f, cell % 7 - 3, (i % 11) * .0625f);
                radii[i] = i % 23 == 0 ? .25f : .0625f;
            }
            // Put a large support at a group boundary, distant from the minimum center.
            radii[31 * 256 - 1] = 2f;
            var grouped = new QuestSplatSelection(positions, radii, n, cells, new Vector4[cells.Length], null, true);
            Assert.IsFalse(grouped.BuildBounds(7));
            while (!grouped.BuildBounds(13)) { }
            var originals = new Vector3[n];
            var support = new float[n];
            Array.Copy(positions, originals, n);
            Array.Copy(radii, support, n);
            var flat = new QuestSplatSelection(originals, support);
            var matrix = Matrix4x4.identity;
            if (shear)
            {
                matrix.m00 = -1.5f;
                matrix.m01 = .375f;
                matrix.m12 = .25f;
                matrix.m03 = -.5f;
            }
            Plane[] Side(Vector3 normal, float distance) => new[]
            {
                new Plane(Vector3.up, 2.125f), new Plane(Vector3.down, 2),
                new Plane(Vector3.forward, 1), new Plane(Vector3.back, 1),
                new Plane(normal, distance), new Plane(-normal, 64f)
            };
            var left = Side(Vector3.left, -6);
            var right = Side(Vector3.right, -9);
            var reject = new[] { new Plane(Vector3.up, -50) };
            void Compare(Plane[] l, Plane[] r, float scale, bool crop)
            {
                int Query(QuestSplatSelection s) => s.Select(matrix, Vector3.up, l, r, .125f,
                    crop, new Vector3(-32, -2, -.125f), new Vector3(32, 3, 1), Quaternion.identity,
                    new QuestLodView { SplatBudget = n, SkipPixelEstimate = true }, true, scale);
                int count = Query(flat);
                Assert.AreEqual(count, Query(grouped));
                Assert.AreEqual(0, grouped.ProxyCount);
                for (int i = 0; i < count; ++i)
                    if (flat.Order[i] != grouped.Order[i])
                        Assert.Fail($"Changed order at {i} of {count}.");
            }

            Compare(left, right, 1, false);
            Compare(reject, left, 4, true);
            Compare(right, reject, 1, false);
            Compare(reject, reject, 1, false);
            Compare(null, null, 1, false);
            Compare(right, null, 3.5f, true);
            Compare(left, right, 1, false);
        }

        [Test]
        public void CoarseRangesKeepProxyOnlyCoverageThroughTheLastGroup()
        {
            const int count = 65, n = count * 256;
            var cells = new QuestLodCell[count];
            var positions = new Vector3[n + count * 84];
            var radii = new float[positions.Length];
            var expected = new int[count];
            for (int i = 0; i < count; ++i)
            {
                cells[i] = new QuestLodCell(i * 256, 256, i * 84);
                int slot = n + cells[i].Offset(3) + i % 4;
                // Only this proxy's support touches the plane at x = 1.
                positions[slot] = .5f * Vector3.right;
                radii[slot] = .25f;
                expected[i] = slot;
            }
            var selection = new QuestSplatSelection(positions, radii, n, cells, new Vector4[count], null, false);
            var left = new[] { new Plane(Vector3.left, -10) };
            var right = new[] { new Plane(Vector3.right, -1) };
            int Query(float scale) => selection.Select(Matrix4x4.identity, Vector3.zero, left, right, 0,
                false, Vector3.zero, Vector3.zero, Quaternion.identity,
                new QuestLodView { SplatBudget = count * 4, SkipPixelEstimate = true }, true, scale);
            Assert.AreEqual(0, Query(1));
            AssertOrder(selection, Query(2), expected);
            Assert.AreEqual(count, selection.ProxyCount);
            Assert.AreEqual(0, Query(1));
        }

        [TestCase(1f, 1f, 1f, false)]
        [TestCase(-1.5f, .5f, 2f, false)]
        [TestCase(.75f, 1.25f, -.5f, false)]
        [TestCase(1f, 1f, 1f, true)]
        [TestCase(-1.5f, .5f, 2f, true)]
        [TestCase(.75f, 1.25f, -.5f, true)]
        public void PreciseStereoCrossingsMatchIndividualTestsWhenMasksChange(float sx, float sy, float sz,
            bool refine)
        {
            // Two clipped ranges separated by full blocks. The tail has no
            // preceding draw slot to reserve when both frusta reject it.
            var points = new Vector3[1024 + 7];
            var radii = new float[points.Length];
            for (int i = 0; i < points.Length; ++i)
            {
                float x = i / 256 == 1 ? -5f : i / 256 == 2 ? 5f : (i % 17 - 8) * .125f;
                points[i] = new Vector3(x, (i % 7 - 3) * .25f, (i % 13 + 1) * .125f);
                radii[i] = (i % 4) * .0625f;
            }
            var selector = new QuestSplatSelection(points, radii);
            var matrix = Matrix4x4.TRS(new Vector3(.125f, 0, -.25f), Quaternion.identity, new Vector3(sx, sy, sz));
            var l = new Plane(Vector3.left, -.375f);
            var r = new Plane(Vector3.right, -.375f);
            var up = new Plane(Vector3.up, 0);
            var down = new Plane(Vector3.down, 0);
            var rejected = new[] { new Plane(Vector3.up, -10f) };
            int Tests(Plane[] left, Plane[] right, bool crop, float padding, float support)
                => selector.Select(matrix, new Vector3(.125f, .25f, -.5f), left, right, padding, crop,
                    Vector3.one * -12, Vector3.one * 12, Quaternion.identity, preciseDistance: true,
                    radiusScale: support, refineDistance: refine);

            void Compare(Plane[] left, Plane[] right, float padding = 0, float support = 1)
            {
                int count = Tests(left, right, true, padding, support);
                Assert.Greater(count, 0);
                Assert.Less(count, points.Length);
                var expected = new int[count];
                Array.Copy(selector.Order, expected, count);
                AssertOrder(selector, Tests(left, right, false, padding, support), expected);
            }

            Compare(new[] { l }, new[] { r });
            Compare(new[] { l, up }, new[] { r, down });
            Compare(rejected, new[] { r }, .03125f, 2f);
            Compare(new[] { l }, rejected);
            Compare(new[] { r }, new[] { l }, .0625f, .5f);
            Compare(new[] { l }, null);
        }

        [TestCase(1f)]
        [TestCase(2f)]
        public void PreciseRangesMatchIndividualSelectionAfterRejectedAndClippedBlocks(float radiusScale)
        {
            // A rejected block, a clipped block, a full block and a short tail.
            // Neither the first full range nor the tail starts at draw slot zero.
            var centers = new Vector3[773];
            var radii = new float[centers.Length];
            for (int i = 0; i < centers.Length; ++i)
            {
                float z = i < 256 ? -4f : i < 512 ? (i % 2 == 0 ? -.03f : 1f) : 2f;
                centers[i] = new Vector3((i % 17) * .125f, (i % 7) * .125f, z);
                radii[i] = .02f;
            }
            var matrix = Matrix4x4.TRS(new Vector3(1f, 2f, 0), Quaternion.identity, new Vector3(-2, .5f, 1));
            var camera = new Vector3(.25f, .75f, -1.5f);
            var planes = new[] { new Plane(Vector3.forward, 0f) };
            var selection = new QuestSplatSelection(centers, radii);
            int Run(bool crop) => selection.Select(matrix, camera, planes, null, 0f, crop,
                -Vector3.one * 10, Vector3.one * 10, Quaternion.identity, preciseDistance: true, radiusScale: radiusScale);

            // An all-containing crop forces individual tests on the same input.
            int count = Run(true);
            Assert.AreEqual((radiusScale == 1f ? 128 : 256) + 261, count);
            var expected = new int[count];
            for (int i = 0; i < count; ++i) expected[i] = (int)selection.Order[i];
            AssertOrder(selection, Run(false), expected);
            AssertOrder(selection, Run(true), expected);
        }

        [Test]
        public void EmptySourceProducesNoDraws()
        {
            var selection = new QuestSplatSelection(Array.Empty<Vector3>(), Array.Empty<float>());
            AssertOrder(selection, Select(selection));
        }

        [Test]
        public void SortKeepsInputOrderForTiesAndNearDetailDespiteDistantOutlier()
        {
            var centers = new[]
            {
                Vector3.right, 3f * Vector3.left, 100000f * Vector3.forward,
                3f * Vector3.right, Vector3.left
            };
            var selection = new QuestSplatSelection(centers, new float[centers.Length]);
            AssertOrder(selection, Select(selection), 2, 1, 3, 0, 4);
        }

        [Test]
        public void RoomSortDistinguishesNearTiesAndKeepsExactTiesStable()
        {
            var centers = new[]
            {
                Vector3.right, 1.0002f * Vector3.left, 100000f * Vector3.forward,
                1.0002f * Vector3.right, Vector3.left
            };
            var selection = new QuestSplatSelection(centers, new float[centers.Length]);
            AssertOrder(selection, Select(selection), 2, 0, 1, 3, 4);
            var count = selection.Select(Matrix4x4.identity, Vector3.zero, null, null, 0,
                false, default, default, Quaternion.identity, preciseDistance: true);
            AssertOrder(selection, count, 2, 1, 3, 0, 4);
            AssertOrder(selection, Select(selection), 2, 0, 1, 3, 4);
        }

        [Test]
        public void DetachedOutputIsRegrownWithoutLod()
        {
            var points = new[] { Vector3.right, 2 * Vector3.up, Vector3.forward };
            var selection = new QuestSplatSelection(points, new float[points.Length]);
            AssertOrder(selection, Select(selection), 1, 0, 2);
            var prior = selection.ExchangeOrder(null);
            AssertOrder(selection, Select(selection), 1, 0, 2);
            Assert.AreNotSame(prior, selection.Order);
            var spare = new[] { -1 };
            selection.ExchangeOrder(spare);
            AssertOrder(selection, Select(selection), 1, 0, 2);
            Assert.AreEqual(-1, spare[0]);
            CollectionAssert.AreEqual(new[] { 1, 0, 2 }, prior);
        }

        [Test]
        public void RefinementSeparatesRoomTiesOnlyWhenRequested()
        {
            var points = new[] { Vector3.right, 1.00004f * Vector3.up, -Vector3.right,
                1.00004f * Vector3.left, 4000f * Vector3.forward };
            var selection = new QuestSplatSelection(points, new float[points.Length]);
            int Run(bool room, bool refine) => selection.Select(Matrix4x4.identity, Vector3.zero,
                null, null, 0f, false, default, default, Quaternion.identity,
                preciseDistance: room, refineDistance: refine);
            AssertOrder(selection, Run(true, false), 4, 0, 1, 2, 3);
            var spare = selection.Order;
            AssertOrder(selection, Run(true, true), 4, 1, 3, 0, 2);
            AssertOrder(selection, Run(false, true), 4, 0, 1, 2, 3);
            AssertOrder(selection, Run(true, false), 4, 0, 1, 2, 3);
            Assert.AreSame(spare, selection.Order);
            selection.ExchangeOrder(null);
            AssertOrder(selection, Run(true, true), 4, 1, 3, 0, 2);
        }

        [Test]
        public void RefinedKeysCoverTheRangeWithoutReversingDistance()
        {
            // Exhaust the 16-bit mantissa in the central band, and the nine bits
            // used at either end. Check both edges of each representable bin.
            int previous = 0;
            for (int exponent = 0; exponent < 255; ++exponent)
            {
                int width = exponent >= 119 && exponent < 149 ? 128 : 16384;
                for (int m = 0; m < (1 << 23); m += width)
                {
                    int bits = (exponent << 23) | m;
                    int lo = QuestSplatSelection.RefinedKey(BitConverter.Int32BitsToSingle(bits));
                    int hi = QuestSplatSelection.RefinedKey(BitConverter.Int32BitsToSingle(bits + width - 1));
                    if (lo < previous || lo != hi || lo >= 1 << 21 ||
                        (exponent >= 119 && exponent < 149 && lo != bits / 128 - (118 << 16)))
                        Assert.Fail($"Unexpected key at {bits}: {previous}, {lo}, {hi}.");
                    previous = hi;
                }
            }
            Assert.That(QuestSplatSelection.RefinedKey(float.PositiveInfinity), Is.InRange(previous, (1 << 21) - 1));
        }

        [Test]
        public void RoomSortIsMonotoneAcrossExponentAndPrecisionBoundaries()
        {
            ushort previous = 0;
            for (int exponent = 0; exponent < 255; ++exponent)
            {
                for (int mantissa = 0; mantissa < 4096; ++mantissa)
                {
                    float d2 = BitConverter.Int32BitsToSingle((exponent << 23) | (mantissa << 11));
                    ushort key = QuestSplatSelection.PreciseDistanceKey(d2);
                    if (key < previous || key - previous > 1)
                        Assert.Fail($"Unexpected step at {d2}, from {previous} to {key}.");
                    previous = key;
                }
            }
            Assert.AreEqual(ushort.MaxValue, previous);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void SlicedBoundsMatchSynchronousSelectionAndHidePartialResults(bool lod)
        {
            var cells = new[] { new QuestLodCell(0, 256, 0), new QuestLodCell(256, 1, 84) };
            var indices = new int[257];
            for (int i = 0; i < indices.Length; ++i) indices[i] = i;
            var tree = lod ? new QuestLodTree(indices, cells, new QuestSplatData[87]) : null;
            var centers = new Vector3[lod ? 344 : 257];
            var radii = new float[centers.Length];
            for (int i = 0; i < centers.Length; ++i)
            {
                centers[i] = (i - 128) * Vector3.right;
                radii[i] = (i % 7) * .125f;
            }
            var weights = new[] { Vector4.one, Vector4.one };
            var direct = new QuestSplatSelection(centers, radii, tree, weights);
            var sliced = new QuestSplatSelection(centers, radii, tree, weights, deferBounds: true);
            Assert.Throws<ArgumentOutOfRangeException>(() => sliced.BuildBounds(0));
            Assert.IsFalse(sliced.BuildBounds(1));
            Assert.Throws<InvalidOperationException>(() => Select(sliced));
            Assert.IsTrue(sliced.BuildBounds(int.MaxValue));
            Assert.IsTrue(sliced.BuildBounds(1));
            Assert.AreEqual(direct.LocalBounds, sliced.LocalBounds);
            var left = new[] { new Plane(Vector3.right, -75f) };
            int count = Select(direct, left);
            Assert.AreEqual(count, Select(sliced, left));
            for (int i = 0; i < count; ++i) Assert.AreEqual(direct.Order[i], sliced.Order[i]);
        }

        [Test]
        public void BlockRoundingDoesNotCullAPointJustInsideTheFrustum()
        {
            // Converting the extrema to a center and extents can round the upper
            // endpoint down, even though the point itself passes the plane test.
            var centers = new[] { -8f * Vector3.right, 4e-7f * Vector3.right };
            var selection = new QuestSplatSelection(centers, new float[centers.Length]);
            var left = new[] { new Plane(Vector3.right, -3.5e-7f) };
            AssertOrder(selection, Select(selection, left), 1);
            Assert.That(selection.LocalBounds.max.x, Is.GreaterThanOrEqualTo(centers[1].x));
        }

        [Test]
        public void LocalBoundsIncludeTheLastPartialBlockAndSupportAtBothEnds()
        {
            var centers = new Vector3[257];
            var radii = new float[centers.Length];
            centers[0] = new Vector3(-3, 5, 0);
            radii[0] = 2;
            centers[256] = new Vector3(7, -1, 4);
            radii[256] = 3;
            var selection = new QuestSplatSelection(centers, radii);
            var bounds = selection.LocalBounds;
            Assert.IsTrue(bounds.Contains(new Vector3(-5, 7, -2)));
            Assert.IsTrue(bounds.Contains(new Vector3(10, -4, 7)));
            AssertOrder(selection, Select(selection, new[] { new Plane(Vector3.right, -10f) }), 256);
            AssertOrder(selection, Select(selection, new[] { new Plane(Vector3.right, -10.001f) }));
        }

        [Test]
        public void LocalBoundsIncludeAllProxyLevelsEvenWhenDrawingOriginals()
        {
            var tree = new QuestLodTree(new[] { 0 }, new[] { new QuestLodCell(0, 1, 0) },
                new QuestSplatData[3]);
            var centers = new[] { Vector3.zero, 4f * Vector3.right, 5f * Vector3.up, 6f * Vector3.back };
            var selection = new QuestSplatSelection(centers, new[] { 1f, 2f, 3f, 4f }, tree,
                new[] { Vector4.one });
            AssertOrder(selection, Select(selection), 0);
            var bounds = selection.LocalBounds;
            Assert.IsTrue(bounds.Contains(6f * Vector3.right));
            Assert.IsTrue(bounds.Contains(8f * Vector3.up));
            Assert.IsTrue(bounds.Contains(10f * Vector3.back));
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void DiagonalDistanceOrderMatchesTheGeneralPathWithCrop(bool precise, bool refine)
        {
            var centers = new Vector3[769];
            for (int i = 0; i < centers.Length; ++i)
                centers[i] = new Vector3((i * 13 % 47 - 17) * .125f, (i * 17 % 29) * .25f,
                    (i * 7 % 83 - 33) * .0625f);
            centers[583] = centers[1];
            var selection = new QuestSplatSelection(centers, new float[centers.Length]);
            var eye = new Vector3(4, -2, 1);
            var matrix = Matrix4x4.TRS(new Vector3(3, -1, 5), Quaternion.identity,
                new Vector3(-2, .5f, 3));
            int Run(bool crop) => selection.Select(matrix, eye, null, null, 0,
                crop, -10 * Vector3.one, 10 * Vector3.one, Quaternion.identity, preciseDistance: precise,
                refineDistance: refine);
            Assert.AreEqual(centers.Length, Run(true));
            var expected = (int[])selection.Order.Clone();
            AssertOrder(selection, Run(false), expected);

            // A small but nonzero shear must not enter the diagonal path.
            matrix = Matrix4x4.identity;
            matrix.m01 = 1e-6f;
            var points = new[] { new Vector3(1, -1, 0), new Vector3(1, 1, 0) };
            var shear = new QuestSplatSelection(points, new float[2]);
            int count = shear.Select(matrix, Vector3.zero, null, null, 0, false,
                default, default, Quaternion.identity, preciseDistance: precise, refineDistance: refine);
            AssertOrder(shear, count, 1, 0);
        }

        [Test]
        public void UsesWorldPositionForBothFrustumAndCameraDistance()
        {
            var centers = new[] { 2f * Vector3.left, Vector3.right, 4f * Vector3.right };
            var selection = new QuestSplatSelection(centers, new float[centers.Length]);
            var left = new[] { new Plane(Vector3.right, -7f) };
            int count = selection.Select(Matrix4x4.Translate(10f * Vector3.right), 12f * Vector3.right,
                left, Array.Empty<Plane>(), 0f, false, Vector3.zero, Vector3.zero, Quaternion.identity);
            AssertOrder(selection, count, 0, 2, 1);
        }

        [Test]
        public void StereoUnionRetainsPaddedTangentAndRejectsSplatsOutsideBothEyes()
        {
            var centers = new[]
            {
                0.625f * Vector3.left, 2f * Vector3.right, Vector3.zero, 3f * Vector3.left
            };
            var selection = new QuestSplatSelection(centers, new[] { 0.25f, 0f, 0.25f, 0f });
            var left = new[] { new Plane(Vector3.left, -1f) };
            var right = new[] { new Plane(Vector3.right, -1f) };
            AssertOrder(selection, Select(selection, left, right, 0.125f), 3, 1, 0);
            AssertOrder(selection, Select(selection, left, Array.Empty<Plane>()), 3);
            AssertOrder(selection, Select(selection, Array.Empty<Plane>(), right), 3, 1, 0, 2);
        }

        [Test]
        public void ShearExtendsSpherePastEitherIndividualAxisScale()
        {
            var matrix = Matrix4x4.identity;
            matrix.m00 = 2f;
            matrix.m01 = 2f;
            matrix.m11 = 0.5f;
            // A unit sphere reaches x = sqrt(8). Neither transformed basis vector reaches x = 2.5.
            var centers = new[] { Vector3.zero, 3f * Vector3.left, new Vector3(3f, 0f, -10f) };
            var selection = new QuestSplatSelection(centers, new[] { 1f, 1f, 1f });
            var left = new[] { new Plane(Vector3.right, -2.5f), new Plane(Vector3.forward, 0f) };
            int count = selection.Select(matrix, Vector3.zero, left, null, 0f,
                false, Vector3.zero, Vector3.zero, Quaternion.identity);
            AssertOrder(selection, count, 0);
        }

        [Test]
        public void RotatedCropUsesCentersInLocalSpaceEvenForLargeSplats()
        {
            var centers = new[]
            {
                new Vector3(2.5f, 2.5f, 0f), new Vector3(2.5f, 1.5f, 0f), new Vector3(2f, 2f, 0.25f)
            };
            var selection = new QuestSplatSelection(centers, new[] { 0f, 2f, 0f });
            // Inverse rotation of a 45 degree crop around Z.
            const double halfAngle = -Math.PI / 8;
            var rotation = new Quaternion(0f, 0f, (float)Math.Sin(halfAngle), (float)Math.Cos(halfAngle));
            int count = selection.Select(Matrix4x4.Translate(6f * Vector3.right), Vector3.zero, null, null,
                0f, true, new Vector3(1f, 1.75f, -0.25f), new Vector3(3f, 2.25f, 0.25f),
                rotation);
            AssertOrder(selection, count, 0, 2);
        }

        [Test]
        public void ChangedViewReusesOutputAndIncludesPartialLastBlock()
        {
            var centers = new Vector3[769];
            for (int i = 0; i < centers.Length; ++i)
                centers[i] = (i - 384) * Vector3.right;
            var selection = new QuestSplatSelection(centers, new float[centers.Length]);
            int[] order = selection.Order;
            AssertOrder(selection, Select(selection, new[] { new Plane(Vector3.right, -382f) }), 768, 767, 766);
            AssertOrder(selection, Select(selection, new[] { new Plane(Vector3.left, -383f) }), 0, 1);
            AssertOrder(selection, Select(selection, new[] { new Plane(Vector3.right, -500f) }));
            Assert.That(selection.Order, Is.SameAs(order));
        }
    }
}
