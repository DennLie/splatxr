using System;
using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public sealed class QuestLodCascadeTests
    {
        private sealed class Scene
        {
            internal readonly QuestLodCascade Mix;
            internal readonly QuestLodBlend.Pose Pose;
            internal readonly int[] Order;
            private readonly int[] input;
            private readonly ushort[] keys;
            private readonly int[] bins = new int[8448];
            private readonly int originals;
            private readonly QuestLodCell[] cells;

            internal Scene(int groups = 1, byte opacity = 2, float x = 0f)
            {
                originals = groups * 256;
                var centers = new Vector3[originals + groups * 84];
                var alpha = new byte[groups * 21];
                input = new int[originals];
                Order = new int[originals + QuestLodCascade.MaxExtra];
                keys = new ushort[originals];
                cells = new QuestLodCell[groups];
                for (int i = 0; i < groups; ++i) cells[i] = new QuestLodCell(i * 256, 256, i * 84);
                for (int i = originals; i < centers.Length; ++i)
                {
                    centers[i] = new Vector3(0, 0, 1);
                    QuestLodBlend.SetClass(alpha, i - originals, opacity);
                }
                Mix = new QuestLodCascade(cells, originals, centers, alpha);
                var l = new Matrix4x4 { m00 = 1, m03 = x - .032f, m11 = 1, m32 = 1 };
                var r = l;
                r.m03 += .064f;
                Pose = new QuestLodBlend.Pose(l, r, Matrix4x4.identity, Matrix4x4.identity, .01f, 20f);
            }

            // Give every input and parent the same distance. The scatter must
            // keep each parent before its four children in source order.
            internal int Begin(int width, int frame, bool visible = true, int cap = 40960)
            {
                var job = Mix.Capture(Pose, cap, frame, visible);
                int depth = width == 256 ? 0 : width == 64 ? 1 : width == 16 ? 2 : 3;
                Array.Clear(bins, 0, bins.Length);
                int n = 0;
                for (int cell = 0; cell < cells.Length; ++cell)
                {
                    int start = cells[cell].Offset(depth) + (depth > 0 ? originals : 0);
                    job.Observe(cell, start, width, n);
                    for (int i = 0; i < width; ++i, ++n)
                        input[n] = QuestSplatSelection.RecordKey(1f, start + i, n, keys, bins);
                }
                int extra = job.Finish(n, Order.Length, Matrix4x4.identity, bins, input);
                if (extra == 0) return 0;
                Assert.AreEqual(n + extra, bins[keys[0]]);
                bins[keys[0]] = 0;
                job.Scatter(input, keys, bins, Order, n);
                for (int i = 0; i < n + extra; ++i)
                    Order[i] = job.Decode(Order[i] & QuestLodCascade.IdMask);
                return extra;
            }

            internal int Submit(int frame)
            {
                var next = Mix.Weights(frame);
                Mix.Record(frame, next, Pose);
                return next.Fresh;
            }

            internal void Seed(int width)
            {
                Assert.Zero(Begin(width, 1, false));
                Mix.Publish(1);
                Submit(1);
            }
        }

        [Test]
        public void ReplaceInvalidatesPendingBootstrapBeforeFirstRecord()
        {
            var s = new Scene();
            s.Mix.Replace();
            s.Begin(4, 1, false);
            s.Mix.Replace();
            Assert.IsFalse(s.Mix.CanPublishAt(2));
            Assert.Throws<InvalidOperationException>(() => s.Mix.Publish(2));
            Assert.Throws<InvalidOperationException>(() => s.Begin(16, 2));
            s.Mix.Discard();
            s.Seed(64);
        }

        [Test]
        public void RetireOnlyAfterARealThirdSubmission()
        {
            var s = new Scene();
            s.Seed(64);
            Assert.AreEqual(64, s.Begin(256, 2));
            s.Mix.Publish(2);
            Assert.AreEqual(1, s.Submit(2));
            Assert.AreEqual(1, s.Submit(2));
            Assert.AreEqual(2, s.Mix.Weights(7).Fresh);
            Assert.AreEqual(2, s.Submit(100));
            Assert.Zero(s.Begin(256, 101));
            Assert.IsFalse(s.Mix.CanPublishAt(101));
            Assert.AreEqual(3, s.Submit(101));
            Assert.IsFalse(s.Mix.CanPublishAt(101));
            Assert.IsTrue(s.Mix.CanPublishAt(102));
            s.Mix.Publish(102);
            Assert.Zero(s.Mix.Extras);
            Assert.Zero(s.Mix.Active(s.Mix.Weights(102)));
        }

        [TestCase(4, 16, 4)]
        [TestCase(16, 64, 16)]
        [TestCase(64, 256, 64)]
        public void SkipWhenMissingOneSlotAndKeepStableTiesWhenFull(int from, int to, int parents)
        {
            var s = new Scene();
            s.Seed(from);
            Assert.Zero(s.Begin(to, 2, true, to + parents - 1));
            s.Mix.Discard();
            Assert.AreEqual(parents, s.Begin(to, 3, true, to + parents));
            int parent = from == 4 ? 336 : from == 16 ? 320 : 256;
            int child = to == 16 ? 320 : to == 64 ? 256 : 0;
            for (int i = 0; i < parents; ++i)
            {
                Assert.AreEqual(parent + i, s.Order[5 * i] & QuestLodCascade.IdMask);
                for (int j = 0; j < 5; ++j) Assert.Less(s.Order[5 * i + j], 0);
            }
            Assert.AreEqual(to, QuestLodCascade.Compact(s.Order, to + parents));
            for (int i = 0; i < to; ++i) Assert.AreEqual(child + i, s.Order[i]);
        }

        [Test]
        public void SixteenFullUpgradesUseEveryMarkerAndLeaveTheNextCellClean()
        {
            var s = new Scene(17);
            s.Seed(64);
            int extra = s.Begin(256, 2);
            Assert.AreEqual(1024, extra);
            s.Mix.Publish(2);
            Assert.AreEqual(16, s.Mix.Active(s.Mix.Weights(2)));
            for (int i = 0; i < 5120; ++i) Assert.Less(s.Order[i], 0);
            Assert.AreEqual(4096, s.Order[5120]);
            Assert.AreEqual(4352, QuestLodCascade.Compact(s.Order, 4352 + extra));
            for (int i = 0; i < 4352; ++i) Assert.AreEqual(i, s.Order[i]);
        }

        [TestCase(0, 0f)]
        [TestCase(2, .30f)] // The right eye lies outside the cone.
        public void SkipTransparentOrMonocularParent(int opacity, float shift)
        {
            var s = new Scene(1, (byte)opacity, shift);
            s.Seed(64);
            Assert.Zero(s.Begin(256, 2));
        }
    }
}
