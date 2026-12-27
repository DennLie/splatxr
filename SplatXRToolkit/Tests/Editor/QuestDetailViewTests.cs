using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public sealed class QuestDetailViewTests
    {
        private const int Source = 259;
        private static readonly string Id = new string('a', 64);

        private static QuestDetailView View(int[] ids, float x = 0f, float radius = .15f,
            float fov = 90f, int n = Source, QuestDetailView parent = null)
        {
            return new QuestDetailView(new Vector3(x, 0f, 0f), Quaternion.identity, fov, 1056, 1056,
                .064f, .01f, 1500f, radius, 6f, 130000f, n, ids, parent);
        }

        private static QuestDetailViews Make() => new QuestDetailViews(Id, Source, new[]
        {
            View(new[] { Source, 16, Source + 8, 255, Source + 84 }),
            View(new[] { 0, 3, 5, Source + 64 + 4, 257, 258 }, .2f),
        });

        [Test]
        public void ExpectedViewsRequireTheirOwnPayloadAndTrailer()
        {
            using var output = new MemoryStream();
            Make().Write(output);
            byte[] bytes = output.ToArray();
            string id = BitConverter.ToString(bytes, bytes.Length - 32).Replace("-", "").ToLowerInvariant();
            output.Position = 0;
            Assert.AreEqual(Id, QuestDetailViews.Read(output, Id, Source, expectedId: id).ContentId);
            Assert.AreEqual(output.Length, output.Position);
            Assert.Throws<InvalidDataException>(() => QuestDetailViews.Read(new MemoryStream(bytes), Id, Source, expectedId: Id));
            bytes[bytes.Length - 1] ^= 1;
            Assert.Throws<InvalidDataException>(() => QuestDetailViews.Read(new MemoryStream(bytes), Id, Source, expectedId: id));
        }

        [Test]
        public void NearbyOrderToleranceUsesWorldDistanceAndLocalEyeSeparation()
        {
            var view = View(new[] { 0 });
            Assert.IsTrue(view.CanHoldOrder(.0079f * Vector3.up, 1, .039));
            Assert.IsFalse(view.CanHoldOrder(.0081f * Vector3.up, 1, 0));
            Assert.IsFalse(view.CanHoldOrder(.0081f * Vector3.up, 10, 0));
            Assert.IsTrue(view.CanHoldOrder(.0039f * Vector3.up, .5f, 0));
            Assert.IsFalse(view.CanHoldOrder(.0041f * Vector3.up, .5f, 0));
            Assert.IsFalse(view.CanHoldOrder(new Vector3(.006f, .006f, 0), 1, 0));
            var narrow = View(new[] { 0 }, radius: .01f);
            Assert.IsTrue(narrow.CanHoldOrder(.002f * Vector3.forward, 1, 0));
            Assert.IsFalse(narrow.CanHoldOrder(.003f * Vector3.forward, 1, 0));
        }

        [Test]
        public void NearbyOrderRequiresARecentRequestAndValidInputs()
        {
            var view = View(new[] { 0 });
            var step = .001f * Vector3.right;
            Assert.IsFalse(view.CanHoldOrder(step, 1, .04));
            Assert.IsFalse(view.CanHoldOrder(step, 1, -.001));
            Assert.IsFalse(view.CanHoldOrder(step, 1, double.NaN));
            Assert.IsFalse(view.CanHoldOrder(step, 0, .001));
            Assert.IsFalse(view.CanHoldOrder(step, float.PositiveInfinity, 0));
            Assert.IsFalse(view.CanHoldOrder(float.NaN * Vector3.up, 1, .001));
        }

        [Test]
        public void PresortChoosesOneFittingLevelAndKeepsTheSpatialListsIntact()
        {
            var top = View(new[] { 0, 1, 2, 3 });
            var tier = View(new[] { 0, 1, 3 }, parent: top);
            var tiny = View(new[] { 1, 3 }, parent: tier);
            var next = View(new[] { 8, 9 }, .2f);
            var views = new QuestDetailViews(Id, Source, new[] { top, tier, tiny, next });
            var centers = new Vector3[QuestScenePackage.RecordCount(Source)];
            centers[0] = Vector3.up;
            centers[1] = 4 * Vector3.up;
            centers[3] = 2 * Vector3.up;
            centers[9] = 4 * Vector3.up;
            var saved = Serialize(views);
            var sorted = views.WithTransitionOrders(centers, 3, default);
            int[] Order(QuestDetailView v) => sorted.TransitionOrder(v, Matrix4x4.identity, v.Position);
            Assert.IsNull(views.TransitionOrder(tier, Matrix4x4.identity, tier.Position));
            Assert.IsNull(Order(top));
            Assert.IsNull(Order(tiny));
            CollectionAssert.AreEqual(new[] { 1, 3, 0 }, Order(tier));
            CollectionAssert.AreEqual(new[] { 9, 8 }, Order(next));
            Assert.IsNull(Order(View(new[] { 8, 9 }, .2f)), "wrong source");
            CollectionAssert.AreEqual(new[] { 0, 1, 3 }, tier.SpatialIds());
            CollectionAssert.AreEqual(saved, Serialize(sorted));
        }

        [Test]
        public void PresortRespectsMemoryAndCancellation()
        {
            var views = Make();
            var centers = new Vector3[QuestScenePackage.RecordCount(Source)];
            var limited = views.WithTransitionOrders(centers, 6, default, 10);
            Assert.NotNull(limited.TransitionOrder(views.Items[0], Matrix4x4.identity, Vector3.zero));
            Assert.IsNull(limited.TransitionOrder(views.Items[1], Matrix4x4.identity, views.Items[1].Position));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                views.WithTransitionOrders(centers, 6, default, QuestDetailViews.MaxWords + 1));
            Assert.Throws<ArgumentException>(() => views.WithTransitionOrders(new Vector3[Source], 6, default));
            Assert.Throws<OperationCanceledException>(() =>
                views.WithTransitionOrders(centers, 6, new CancellationToken(true)));
        }

        [Test]
        public void TransitionDistanceUsesTheScaledCaptureOrigin()
        {
            var views = Make();
            var centers = new Vector3[QuestScenePackage.RecordCount(Source)];
            var sorted = views.WithTransitionOrders(centers, 6, default);
            var item = sorted.Items[1];
            var m = Matrix4x4.TRS(new Vector3(3, -5, 1), Quaternion.Euler(35, 40, 0), 2 * Vector3.one);
            var origin = m.MultiplyPoint3x4(item.Position);
            Assert.NotNull(sorted.TransitionOrder(item, m, origin + .063f * Vector3.up));
            Assert.IsNull(sorted.TransitionOrder(item, m, origin + .065f * Vector3.up));
            Assert.IsNull(sorted.TransitionOrder(item, m, item.Position));
            Assert.IsNull(sorted.TransitionOrder(null, m, origin));
        }

        private static byte[] Serialize(QuestDetailViews views)
        {
            using var buffer = new MemoryStream();
            views.Write(buffer);
            return buffer.ToArray();
        }

        private static QuestDetailViews Read(byte[] data, string id = null, int n = Source)
        {
            using var buffer = new MemoryStream(data);
            return QuestDetailViews.Read(buffer, id ?? Id, n);
        }

        // Build from plain headers without using the encoder under test.
        private static byte[] SubsetFixture()
        {
            var bytes = Serialize(new QuestDetailViews(Id, Source, new[]
            {
                View(new[] { Source, 16, Source + 8, 255, Source + 84 }),
                View(new[] { 0 }), View(new[] { 0 }),
            }));
            BitConverter.GetBytes(2).CopyTo(bytes, 4);
            BitConverter.GetBytes(-3).CopyTo(bytes, 232);
            BitConverter.GetBytes(0b10011).CopyTo(bytes, 236);
            BitConverter.GetBytes(-2).CopyTo(bytes, 304);
            BitConverter.GetBytes(0b10010).CopyTo(bytes, 308);
            Sign(bytes);
            return bytes;
        }

        private static void Sign(byte[] bytes)
        {
            using var sha = SHA256.Create();
            sha.ComputeHash(bytes, 0, bytes.Length - 32).CopyTo(bytes, bytes.Length - 32);
        }

        [Test]
        public void CompactLevelsAreSubsetsInSpatialOrderWithExactProxyCounts()
        {
            var bytes = SubsetFixture();
            var levels = Read(bytes);
            Assert.AreEqual(5, levels.Capacity);
            CollectionAssert.AreEqual(new[] { Source, 16, Source + 84 }, levels.Items[1].SpatialIds());
            CollectionAssert.AreEqual(new[] { 16, Source + 84 }, levels.Items[2].SpatialIds());
            Assert.AreEqual(2, levels.Items[1].ProxyCount);
            Assert.AreEqual(1, levels.Items[2].ProxyCount);
            CollectionAssert.AreEqual(bytes, Serialize(levels));
        }

        [TestCase(4, 1)]
        [TestCase(4, 3)]
        [TestCase(144, -1)]
        [TestCase(168, 0x3f800000)]
        [TestCase(232, int.MinValue)]
        [TestCase(232, -5)]
        [TestCase(232, 0)]
        [TestCase(236, 0b111000)]
        [TestCase(236, 0b10001)]
        [TestCase(304, -3)]
        [TestCase(308, 0b10100)]
        public void RejectsMalformedSubsetsEvenWithValidDigest(int offset, int replacement)
        {
            var bytes = SubsetFixture();
            BitConverter.GetBytes(replacement).CopyTo(bytes, offset);
            Sign(bytes);
            Assert.Throws<InvalidDataException>(() => Read(bytes));
        }

        [TestCase(31)]
        [TestCase(32)]
        [TestCase(33)]
        [TestCase(64)]
        [TestCase(257)]
        public void SubsetExpansionStopsAtLastSetBit(int n)
        {
            var ids = new int[n];
            for (int i = 0; i < n; ++i) ids[i] = 2 * i;
            var root = View(ids, n: 2 * n);
            var prefix = new int[Math.Min(32, n - 1)];
            Array.Copy(ids, prefix, prefix.Length);
            var centers = new Vector3[2 * n];
            foreach (var expected in new[]
            {
                new[] { ids[0] }, new[] { ids[Math.Min(31, n - 1)] },
                new[] { ids[0], ids[n - 1] }, prefix,
            })
            {
                var child = View(expected, n: 2 * n, parent: root);
                CollectionAssert.AreEqual(expected, child.SpatialIds());
                var order = new QuestAnchorOrder(expected.Length + 1);
                order.Order[expected.Length] = -1;
                child.SetSource(order, centers);
                Assert.AreEqual(expected.Length, order.Count);
                Assert.IsTrue(order.Order.AsSpan(0, order.Count).SequenceEqual(expected));
                Assert.AreEqual(-1, order.Order[order.Count]);
            }
        }

        [TestCase(32)]
        [TestCase(33)]
        [TestCase(64)]
        [TestCase(97)]
        public void SubsetWorkerResetsTieOrderAcrossWordBoundaries(int n)
        {
            var ids = new int[n];
            for (int i = 0; i < n; ++i) ids[i] = i;
            var root = View(ids);
            var expected = new[] { 0, 3, 30, 31, n - 1 };
            if (n == 32) Array.Resize(ref expected, 4);
            var child = View(expected, parent: root);
            var bytes = Serialize(new QuestDetailViews(Id, Source, new[] { root, child }));
            var levels = Read(bytes);
            Assert.AreEqual((n + 31) / 32, levels.Items[1].Storage.Length);
            var order = new QuestAnchorOrder(n);
            var centers = new Vector3[Source];
            foreach (int i in new[] { 0, 1, 0, 1 })
            {
                var wanted = i == 0 ? ids : expected;
                levels.Items[i].SetSource(order, centers);
                Assert.AreEqual(wanted.Length, order.Sort(Matrix4x4.identity, Vector3.up));
                Assert.IsFalse(order.Reused);
                Assert.IsTrue(order.Order.AsSpan(0, wanted.Length).SequenceEqual(wanted));
                order.Sort(Matrix4x4.identity, Vector3.up);
                Assert.IsTrue(order.Reused);
            }
        }

        [Test]
        public void EncoderRejectsNonNestedOrRelocatedLevels()
        {
            var root = View(new[] { 2, 4, 9, 12, 16 });
            var mid = View(new[] { 2, 9, 16 }, parent: root);
            var child = View(new[] { 2, 16 }, parent: mid);
            Assert.Throws<InvalidDataException>(() => View(new[] { 2, 4 }, parent: mid));
            Assert.Throws<InvalidDataException>(() => View(new[] { 9, 2 }, parent: mid));
            Assert.Throws<InvalidDataException>(() => View(new[] { 4, 13 }, parent: root));
            Assert.Throws<InvalidDataException>(() => View(new[] { 2, 16 }, x: .01f, parent: mid));
            Assert.Throws<InvalidDataException>(() => new QuestDetailViews(Id, Source, new[] { root, child }));
            Assert.Throws<InvalidDataException>(() => new QuestDetailViews(Id, Source, new[] { mid }));
        }

        [Test]
        public void PackedWordsBoundTheFileEvenWithMoreThanFourMillionLogicalEntries()
        {
            const int n = 170000;
            var ids = new int[n];
            for (int i = 0; i < n; ++i) ids[i] = i;
            var levels = new QuestDetailView[32];
            var root = View(ids, n: n);
            Array.Fill(levels, root);
            Assert.Throws<InvalidDataException>(() => new QuestDetailViews(Id, n, levels));
            for (int i = 1; i < levels.Length; ++i)
                levels[i] = View(ids.AsSpan(0, n - i).ToArray(), n: n, parent: levels[i - 1]);
            var bytes = Serialize(new QuestDetailViews(Id, n, levels));
            Assert.Less(bytes.Length, 2 * 1024 * 1024);
            var file = Read(bytes, n: n);
            Assert.AreEqual(n - 31, file.Items[31].Count);
            Assert.IsTrue(file.Items[31].SpatialIds().AsSpan().SequenceEqual(ids.AsSpan(0, n - 31)));
        }

        [Test]
        public void CompanionRoundTripsMultipleViewsAndPartialCells()
        {
            var original = Make();
            var bytes = Serialize(original);
            var result = Read(bytes);
            Assert.AreEqual(Id, result.ContentId);
            Assert.AreEqual(2, result.Items.Length);
            Assert.AreEqual(6, result.Capacity);
            Assert.AreEqual(3, result.Items[0].ProxyCount);
            Assert.AreEqual(1, result.Items[1].ProxyCount);
            Assert.AreEqual(.2f, result.Items[1].Position.x);
            foreach (var i in new[] { 0, 1 }) CollectionAssert.AreEqual(original.Items[i].SpatialIds(), result.Items[i].SpatialIds());
            CollectionAssert.AreEqual(bytes, Serialize(result));
        }

        [Test]
        public void RejectsWrongSceneDamagedLengthAndCancellation()
        {
            var bytes = Serialize(Make());
            Assert.Throws<InvalidDataException>(() => Read(bytes, new string('b', 64)));
            Assert.Throws<InvalidDataException>(() => Read(bytes, Id, Source + 1));
            Assert.Throws<InvalidDataException>(() => Read(new byte[8]));
            using var canceled = new MemoryStream(bytes);
            Assert.Throws<OperationCanceledException>(() =>
                QuestDetailViews.Read(canceled, Id, Source, new CancellationToken(true)));
            bytes[100] ^= 0x80;
            Assert.Throws<InvalidDataException>(() => Read(bytes));
            Assert.Throws<InvalidDataException>(() => new QuestDetailViews(Id, 260, Make().Items));
        }

        [TestCase(0, 1)]
        [TestCase(4, 2)]
        [TestCase(12, 0)]
        [TestCase(12, 33)]
        [TestCase(80, 0x7FC00000)]
        [TestCase(108, 0x7FC00000)]
        [TestCase(112, 0)]
        [TestCase(144, int.MaxValue)]
        [TestCase(148, -1)]
        [TestCase(152, 3)]
        public void RejectsInvalidFieldsEvenWhenTheChecksumMatches(int offset, int replacement)
        {
            var bytes = Serialize(Make());
            BitConverter.GetBytes(replacement).CopyTo(bytes, offset);
            using var sha = SHA256.Create();
            sha.ComputeHash(bytes, 0, bytes.Length - 32).CopyTo(bytes, bytes.Length - 32);
            Assert.Throws<InvalidDataException>(() => Read(bytes));
        }

        [Test]
        public void RejectsDuplicateAndOverlappingGroupsAndUnknownIds()
        {
            foreach (var ids in new[] { Array.Empty<int>(), new[] { 1, 1 }, new[] { 1, 0 }, new[] { -1 },
                new[] { Source + 87 }, new[] { Source, 3 }, new[] { 1, Source + 64 }, new[] { Source + 84, 257 },
                new[] { Source + 80, Source + 65 }, new[] { Source + 86, Source + 84 } })
                Assert.Throws<InvalidDataException>(() => View(ids));
        }

        [Test]
        public void NeighboringProxyCanContainAnOriginalFromAnyOfFourSlots()
        {
            foreach (var ids in new[] {
                new[] { Source, 15 }, new[] { 0, Source + 3 },
                new[] { Source + 64, 63 }, new[] { 0, Source + 67 },
                new[] { Source + 80, 255 }, new[] { 0, Source + 83 },
                new[] { Source, Source + 65 }, new[] { Source + 64, Source + 63 } })
                Assert.Throws<InvalidDataException>(() => View(ids));

            Assert.AreEqual(2, View(new[] { Source + 1, Source + 3, 16 }).ProxyCount);
            Assert.AreEqual(2, View(new[] { 63, Source + 68, Source + 69, 128 }).ProxyCount);
            Assert.AreEqual(2, View(new[] { Source + 82, Source + 83, 256 }).ProxyCount);
        }

        [Test]
        public void IncompleteRefinementBlocksDoNotExtendAcrossTheTail()
        {
            // 271 = 256 + 15. The last group of four proxies is short.
            Assert.AreEqual(1, View(new[] { 271 + 84, 260 }, n: 271).ProxyCount);
            Assert.AreEqual(1, View(new[] { 256, 271 + 87 }, n: 271).ProxyCount);
            Assert.Throws<InvalidDataException>(() => View(new[] { 272 + 84, 260 }, n: 272));
            Assert.Throws<InvalidDataException>(() => View(new[] { 256, 272 + 87 }, n: 272));
        }

        [TestCase(1)]
        [TestCase(3)]
        [TestCase(65)]
        [TestCase(255)]
        [TestCase(256)]
        [TestCase(257)]
        [TestCase(1025)]
        public void ProxiesHaveTheSameSpansAsTheBaker(int n)
        {
            int id = n;
            for (int first = 0; first < n; first += 256)
                for (int step = 4; step <= 64; step *= 4)
                    for (int i = first; i < Mathf.Min(first + 256, n); i += step)
                    {
                        int start = QuestAnchorBlocks.Start(n, id++, out int length, out int stride);
                        Assert.AreEqual(step, stride);
                        Assert.AreEqual(i, start);
                        Assert.AreEqual(Math.Min(n - i, step), length);
                    }
            Assert.AreEqual(QuestScenePackage.RecordCount(n), id);
        }

        [TestCase(1)]
        [TestCase(5)]
        [TestCase(64)]
        [TestCase(65)]
        [TestCase(255)]
        [TestCase(256)]
        [TestCase(257)]
        [TestCase(12345)]
        public void TemporaryCoarseOrderCoversAllOriginalsOnce(int n)
        {
            foreach (int step in new[] { 4, 16, 64 })
            {
                var ids = new int[(n + step - 1) / step];
                QuestAnchorBlocks.Coarse(n, step, ids);
                Assert.AreEqual(ids.Length, QuestAnchorBlocks.Validate(n, ids));
                int next = 0;
                foreach (int id in ids)
                {
                    Assert.AreEqual(next, QuestAnchorBlocks.Start(n, id, out int count, out int stride));
                    Assert.AreEqual(step, stride);
                    next += count;
                }
                Assert.AreEqual(n, next);
                if (step == 64) Assert.AreEqual(QuestScenePackage.RecordCount(n) - 1, ids[ids.Length - 1]);
                Assert.Throws<ArgumentException>(() => QuestAnchorBlocks.Coarse(n, step, new int[ids.Length + 1]));
            }
            Assert.Throws<ArgumentException>(() => QuestAnchorBlocks.Coarse(n, 0, Array.Empty<int>()));
        }

        [TestCase(1, 1, 64)]
        [TestCase(4, 2, 4)]
        [TestCase(300, 100, 4)]
        [TestCase(301, 100, 16)]
        [TestCase(1201, 100, 64)]
        [TestCase(720000, 720000, 4)]
        [TestCase(720001, 720001, 16)]
        [TestCase(2880001, 300000, 64)]
        public void TemporaryLevelRespectsCompleteCellsAndHeadroom(int n, int capacity, int expected)
        {
            Assert.AreEqual(expected, QuestAnchorBlocks.CoarseStride(n, capacity));
        }

        private static Matrix4x4 Clip(float x, float degrees = 0f, float shift = 0f, float fov = 70f)
        {
            Matrix4x4 p = Matrix4x4.Perspective(fov, 1, .1f, 1000f);
            p.m02 = shift;
            return p * Matrix4x4.Scale(new Vector3(1, 1, -1)) *
                Matrix4x4.TRS(new Vector3(x, 0, 0), Quaternion.Euler(0, degrees, 0), Vector3.one).inverse;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void PicksLargestAvailableListForTheSameCaptureAndRestoresIt(bool reversed)
        {
            var low = View(new[] { 1, 4 });
            var mid = View(new[] { 1, 4, 8 });
            var high = View(new[] { 1, 4, 8, 21 });
            var views = new QuestDetailViews(Id, Source, reversed ? new[] { mid, high, low } : new[] { high, low, mid });
            QuestDetailView Choose(int limit, QuestDetailView shown, out bool valid) =>
                QuestDetailMatch.Find(views, Matrix4x4.identity, Vector3.zero, Clip(-.032f), Clip(.032f),
                    true, .1f, 1000f, limit, shown, out valid);

            Assert.AreSame(high, Choose(4, null, out _));
            Assert.AreSame(mid, Choose(3, high, out bool fits));
            Assert.IsFalse(fits);
            Assert.AreSame(low, Choose(2, mid, out fits));
            Assert.IsFalse(fits);
            Assert.IsNull(Choose(1, low, out fits));
            Assert.IsFalse(fits);
            Assert.AreSame(high, Choose(5, low, out fits));
            Assert.IsTrue(fits);
            Assert.IsNull(Choose(0, high, out _));
            Assert.IsNull(Choose(Source, low, out _));
        }

        [Test]
        public void LargerListCannotStealPreferenceAcrossDifferentLensesOrPositions()
        {
            var low = View(new[] { 1, 4 });
            var shifted = View(new[] { 1, 4, 8, 21 }, .001f);
            var narrow = View(new[] { 1, 4, 8, 21, 60 }, fov: 80f);
            var broad = View(new[] { 1, 4, 8, 21, 61 }, radius: .18f);
            var high = View(new[] { 1, 4, 8 });
            var views = new QuestDetailViews(Id, Source, new[] { shifted, broad, low, narrow, high });
            var choice = QuestDetailMatch.Find(views, Matrix4x4.identity, Vector3.zero, Clip(-.032f),
                Clip(.032f), true, .1f, 1000f, 11, low, out bool valid);
            Assert.IsTrue(valid);
            Assert.AreSame(high, choice);
        }

        [Test]
        public void ANewLevelInheritsThePosePreferenceButDoesNotValidateTheOldList()
        {
            var a = View(new[] { 0, 1, 3 }, 0, .11f);
            var small = View(new[] { 0, 1 }, 0, .11f);
            var b = View(new[] { 1, 2 }, .2f, .11f);
            var views = new QuestDetailViews(Id, Source, new[] { b, a, small });
            QuestDetailView Choose(float x, out bool valid) =>
                QuestDetailMatch.Find(views, Matrix4x4.identity, x * Vector3.right,
                    Clip(x - .032f), Clip(x + .032f), true, .1f, 1000f, 2, a, out valid);
            Assert.AreSame(small, Choose(.101f, out bool fits));
            Assert.IsFalse(fits);
            Assert.AreSame(b, Choose(.105f, out fits));
            Assert.IsFalse(fits);
        }

        [Test]
        public void EqualSizedListsKeepTheChosenVariant()
        {
            var a = View(new[] { 0, 4 });
            var b = View(new[] { 1, 4 });
            var views = new QuestDetailViews(Id, Source, new[] { a, b });
            Assert.AreSame(b, QuestDetailMatch.Find(views, Matrix4x4.identity, Vector3.zero, Clip(-.032f),
                Clip(.032f), true, .1f, 1000f, 4, b));
        }

        [TestCase(1, 0, 0)]
        [TestCase(0, 1, 0)]
        [TestCase(0, 0, 1)]
        public void TurnsCanSwitchInsideTheOverlapAndResistSmallReversals(int x, int y, int z)
        {
            Quaternion Turn(float angle) => Quaternion.AngleAxis(angle, new Vector3(x, y, z));
            var a = View(new[] { 0, 1 });
            var b = new QuestDetailView(Vector3.zero, Turn(6), 90, 1056, 1056, .064f, .01f, 1500f,
                .15f, 6f, 130000f, Source, new[] { 1, 2 });
            var views = new QuestDetailViews(Id, Source, new[] { a, b });
            QuestDetailView Choose(float angle, QuestDetailView shown, out bool valid)
            {
                var origin = Matrix4x4.Rotate(Turn(-angle));
                return QuestDetailMatch.Find(views, Matrix4x4.identity, Vector3.zero,
                    Clip(-.032f) * origin, Clip(.032f) * origin, true, .1f, 1000f, 2, shown, out valid);
            }

            Assert.AreSame(a, Choose(3.1f, a, out _));
            Assert.AreSame(b, Choose(3.4f, a, out bool valid));
            Assert.IsTrue(valid, "start the new order while the current one can still be displayed");
            Assert.AreSame(b, Choose(2.9f, b, out _));
            Assert.AreSame(a, Choose(2.6f, b, out valid));
            Assert.IsTrue(valid);
            Assert.AreSame(b, Choose(6.5f, a, out valid));
            Assert.IsFalse(valid);
            Assert.IsNull(Choose(12.5f, b, out valid));
            Assert.IsFalse(valid);
        }

        [Test]
        public void TurnPreferenceAccountsForTheMoreRotatedEye()
        {
            var a = View(new[] { 1, 4 });
            var b = new QuestDetailView(Vector3.zero, Quaternion.Euler(0, 6, 0), 90, 1056, 1056,
                .064f, .01f, 1500f, .15f, 6, 130000, Source, new[] { 1, 2 });
            var views = new QuestDetailViews(Id, Source, new[] { a, b });
            QuestDetailView Choose(float left, float right) =>
                QuestDetailMatch.Find(views, Matrix4x4.identity, Vector3.zero, Clip(-.032f, left),
                    Clip(.032f, right), true, .1f, 1000f, 2, a);
            Assert.AreSame(a, Choose(2.6f, 2.6f));
            Assert.AreSame(b, Choose(2.6f, 4.2f));
            Assert.AreSame(b, Choose(4.2f, 2.6f));
            Assert.IsNull(Choose(2.6f, 15f));
        }

        [Test]
        public void UsesBothFrustaAndRejectsChangedProjectionAndClipRange()
        {
            var views = Make();
            var l = Clip(-.032f, 0, .1f);
            var r = Clip(.032f, 0, -.1f);
            QuestDetailView Match(Matrix4x4 right, float near = .1f, float far = 1000f, int budget = 18) =>
                QuestDetailMatch.Find(views, Matrix4x4.identity, Vector3.zero, l, right, true, near, far, budget);
            Assert.AreSame(views.Items[0], Match(r));
            Assert.AreSame(views.Items[0], Match(Clip(.032f, 3)));
            Assert.IsNull(Match(Clip(.032f, 7)));
            Assert.IsNull(Match(Clip(.032f, 0, -.55f)));
            Assert.IsNull(Match(Clip(.032f, 0, 0, 110)));
            Assert.IsNull(Match(l));
            Matrix4x4 Custom(float near, float far) => Matrix4x4.Perspective(70, 1, near, far) *
                Matrix4x4.Scale(new Vector3(1, 1, -1)) * Matrix4x4.Translate(new Vector3(-.032f, 0, 0));
            Assert.AreSame(views.Items[0], Match(Custom(.2f, 900)));
            Assert.IsNull(Match(Custom(.005f, 900)));
            Assert.IsNull(Match(Custom(.1f, 2000)));
            var damaged = r;
            damaged.m23 = float.NaN;
            Assert.IsNull(Match(damaged));
            Assert.IsNull(Match(default));
            Assert.IsNull(Match(Matrix4x4.Ortho(-1, 1, -1, 1, .1f, 20)));
            Assert.IsNull(Match(r, .005f));
            Assert.IsNull(Match(r, far: 1600));
            Assert.IsNull(Match(r, budget: 4));
            Assert.IsNull(Match(r, budget: 0));
            Assert.IsNull(Match(r, budget: Source));
        }

        [Test]
        public void RejectsDiagonalRotationOutsideThePreparedCone()
        {
            QuestDetailView Match(float degrees) => QuestDetailMatch.Find(Make(), Matrix4x4.identity,
                Vector3.zero, Clip(0) * Matrix4x4.Rotate(Quaternion.AngleAxis(degrees, Vector3.one.normalized)),
                default, false, .1f, 1000f, 18);
            Assert.IsNotNull(Match(5.9f));
            Assert.IsNull(Match(7f));
        }

        [Test]
        public void MatchesTranslatedRotatedAndUniformlyScaledPackageOnlyInsideItsEnvelope()
        {
            var views = Make();
            var model = Matrix4x4.TRS(new Vector3(1, 2, -3), Quaternion.Euler(5, 85, 2), 2 * Vector3.one);
            var cameraFrame = Matrix4x4.TRS(new Vector3(1, 2, -3), Quaternion.Euler(5, 85, 2), Vector3.one);
            QuestDetailView Match(float x, QuestDetailView last = null) =>
                QuestDetailMatch.Find(views, model, model.MultiplyPoint3x4(new Vector3(x, 0, 0)),
                    Clip(2f * x) * cameraFrame.inverse, default, false, .1f, 1000f, 8, last);
            Assert.AreSame(views.Items[0], Match(0));
            Assert.AreSame(views.Items[1], Match(.2f));
            Assert.AreSame(views.Items[1], Match(.1f, views.Items[1]));
            var chosen = QuestDetailMatch.Find(views, model, model.MultiplyPoint3x4(new Vector3(.145f, 0, 0)),
                Clip(.29f) * cameraFrame.inverse, default, false, .1f, 1000f, 8, views.Items[0], out bool valid);
            Assert.AreSame(views.Items[1], chosen);
            Assert.IsTrue(valid);
            Assert.IsNull(Match(.4f));
            model.m01 += .1f;
            Assert.IsNull(Match(.1f));
            model = Matrix4x4.Scale(new Vector3(-1, 1, 1));
            Assert.IsNull(Match(.1f));
        }

        [Test]
        public void StableSortingUsesSpatialOrderAcrossTiesAndReplacesTheCachedInput()
        {
            var centers = new[] { Vector3.right, Vector3.left, Vector3.up, Vector3.back, Vector3.forward * 2 };
            int[] mask = { 2, 1, 3, 4 };
            var sorter = new QuestAnchorOrder(5);
            sorter.SetSource(mask, centers, 4);
            Assert.AreEqual(4, sorter.Sort(Matrix4x4.identity, Vector3.zero));
            Assert.IsFalse(sorter.Reused);
            CollectionAssert.AreEqual(new[] { 4, 2, 1, 3 }, new ArraySegment<int>(sorter.Order, 0, 4));
            sorter.Sort(Matrix4x4.identity, Vector3.zero);
            Assert.IsTrue(sorter.Reused);
            sorter.Sort(Matrix4x4.identity, .2f * Vector3.right);
            Assert.IsFalse(sorter.Reused);
            CollectionAssert.AreEqual(new[] { 4, 1, 2, 3 }, new ArraySegment<int>(sorter.Order, 0, 4));
            sorter.SetSource(new[] { 0, 4 }, centers, 2);
            sorter.Sort(Matrix4x4.identity, .2f * Vector3.right);
            Assert.IsFalse(sorter.Reused);
            CollectionAssert.AreEqual(new[] { 4, 0 }, new ArraySegment<int>(sorter.Order, 0, 2));
            Assert.Throws<ArgumentException>(() => sorter.SetSource(new[] { 6 }, centers, 1));
        }
    }
}
