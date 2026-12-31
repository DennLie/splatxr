using System;
using NUnit.Framework;
using UnityEngine;
using Blend = SplatXR.QuestLodBlend;
using Order = SplatXR.QuestScanOrder;
using Result = SplatXR.QuestScanOrder.Result;

namespace SplatXR.Tests
{
    public sealed class QuestLodBlendTests
    {
        private static void Check(bool value, string what) => Assert.IsTrue(value, what);
        private static Matrix4x4 Identity => new Matrix4x4 { m00 = 1, m11 = 1, m22 = 1, m33 = 1 };
        private static Blend.Pose Pose(float x = 0, float c = 1, float s = 0, bool fallback = false)
        {
            Matrix4x4 left = new Matrix4x4 { m00 = c, m02 = -s, m03 = -c*x+.032f, m11 = 1,
                                             m30 = s, m32 = c, m33 = -s*x };
            Matrix4x4 right = left;
            right.m03 -= .064f;
            return new Blend.Pose(left, right, Identity, Identity, .05f, 500, fallback);
        }

        // Feed the real selector one or more complete mock ranges. Mirror
        // the histogram prefix pass so we can inspect every sorted tie.
        private sealed class Fixture
        {
            internal readonly int N;
            internal readonly QuestLodCell[] Cells;
            internal readonly Vector3[] Centers;
            internal readonly byte[] Alpha;
            internal readonly Blend Live;
            internal readonly int[] Width;
            internal readonly int[] Ids, Output, Hist;
            internal readonly ushort[] Keys;
            internal int Base, Extra;
            internal Blend.Pose Current;

            internal Fixture(int n, int partial = -1)
            {
                N = n * 256;
                Cells = new QuestLodCell[n];
                Centers = new Vector3[N + n * 84];
                Alpha = new byte[n * 21];
                Width = new int[n];
                Ids = new int[n * 256];
                Output = new int[Ids.Length + 80];
                Hist = new int[65536];
                Keys = new ushort[Ids.Length];
                Current = Pose();
                for (int i = 0; i < n; ++i) Cells[i] = new QuestLodCell(256*i, i == partial ? 255 : 256, 84*i);
                for (int i = N; i < Centers.Length; ++i)
                {
                    Centers[i].z = 1;
                    Blend.SetClass(Alpha,i-N,2);
                }
                Live = new Blend(Cells, N, Centers, Alpha);
            }

            internal void Build(int cap = 99999, int capacity = 99999, float x = 0,
                                int frame = 0, bool allowSubmit = false)
            {
                Array.Clear(Hist, 0, Hist.Length);
                var w = Live.Capture(Current, cap, frame, allowSubmit);
                int n = 0;
                for (int i = 0; i < Width.Length; ++i)
                {
                    int width = Math.Abs(Width[i]);
                    if (width == 0) continue;
                    int level = width == 4 ? 3 : width == 16 ? 2 : width == 64 ? 1 : 0;
                    int first = Cells[i].Offset(level) + (level == 0 ? 0 : N);
                    // Negative width models a crossing range without full containment.
                    if (Width[i] > 0 && level > 0) w.Observe(i, first, width, n);
                    for (int j = first; j < first + width; ++j)
                    {
                        Ids[n] = j;
                        ref readonly Vector3 p = ref Centers[j];
                        float u = p.x-x;
                        ushort k = QuestSplatSelection.PreciseDistanceKey(u*u + p.y*p.y + p.z*p.z);
                        Keys[n++] = k;
                        ++Hist[k];
                    }
                }
                Matrix4x4 folded = Identity;
                folded.m03 = -x;
                Base = n;
                Extra = w.Finish(n, Math.Min(capacity, Output.Length), folded, Hist);
                int pos = 0;
                for (int i = Hist.Length - 1; i >= 0; --i)
                {
                    int count = Hist[i];
                    Hist[i] = pos;
                    pos += count;
                }
                Check(pos == n + Extra && Extra <= 80, "histogram or cap");
                if (Extra > 0) w.Scatter(Ids, Keys, Hist, Output, n);
                else for (int i = 0; i < n; ++i) Output[Hist[Keys[i]]++] = Ids[i];
                Check(w.Finished, "not ready after scatter");
            }

            internal Blend.Packet Draw(int frame, bool allow = true)
            {
                var packet = Live.Weights(frame, allow);
                Live.Record(frame, packet, Current);
                return packet;
            }

            internal Blend.Packet Step(int frame, int cap = 99999, int capacity = 99999)
            {
                Build(cap, capacity);
                Live.Publish();
                return Draw(frame);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void JoinedGroupReplaysMixedCellsWithExactTiesAndRejectsChangedInputs(bool varied)
        {
            var f = new Fixture(9);
            int[] coarse = { 4, 16, 4, 0, 16, 4, 16, 4, 4 };
            int[] next = { 4, 64, 16, 0, 64, 16, 16, 16, 4 };
            if (varied)
                for (int id = f.N; id < f.Centers.Length; ++id)
                    f.Centers[id] = new Vector3(.01f * (id % 9 - 4), 0, 1 + .003f * (id % 23));
            coarse.CopyTo(f.Width, 0);
            f.Step(1);
            next.CopyTo(f.Width, 0);
            var packet = f.Step(2);
            int n = f.Base + f.Extra;
            Check(packet.Count == 5 && f.Extra == 44, "two 16-to-64 and three 4-to-16 changes");
            var a = new QuestScanOrder(n);
            var b = new QuestScanOrder(n);
            var left = new QuestScanOrder.Source(f.Centers, f.N, n, true);
            var right = new QuestScanOrder.Source(f.Centers, f.N, n, true);
            QuestScanOrder.Result Replay() => b.CaptureBlendScatter(right, f.Output.AsSpan(0, n),
                f.Ids, f.Keys, f.Hist, 2, Identity, default, f.Live.JoinedGroupWorker, packet);
            Check(a.Capture(left, f.Output.AsSpan(0, n), 2, packet) == QuestScanOrder.Result.Ok, "reference");
            Check(Replay() == QuestScanOrder.Result.Ok, "joined");
            Check(left.Ids.AsSpan().SequenceEqual(right.Ids) && left.Local.AsSpan().SequenceEqual(right.Local),
                "canonical order and inverse");
            long generation = right.Generation;
            int first = f.Output[0];
            f.Output[0] = -1;
            Check(Replay() == QuestScanOrder.Result.InvalidSelection && generation == right.Generation, "bad GPU ID");
            f.Output[0] = first;
            packet.Token++;
            Check(Replay() == QuestScanOrder.Result.Stale && generation == right.Generation, "stale packet");
            packet.Token--;
            for (int i = 0; i < 8; ++i)
            {
                var eye = new Vector3(i * .013f, -.012f * i, .001f);
                var m = Identity;
                m.m03 = -.03f * i;
                Check(a.Build(new[] { new QuestScanOrder.Member(0, left, m) }, eye, n) == QuestScanOrder.Result.Ok &&
                    b.Build(new[] { new QuestScanOrder.Member(0, right, m) }, eye, n) == QuestScanOrder.Result.Ok &&
                    a.Targets.SequenceEqual(b.Targets) && a.Packed.AsSpan().SequenceEqual(b.Packed), "moving eye");
            }
            f.Build(frame: 3);
            Check(Replay() == QuestScanOrder.Result.Stale && generation == right.Generation, "worker in flight");
            f.Live.Discard();
        }

        [Test]
        public void JoinedBlendPreservesParentTiesWhenTheRoomAndPropChangeSlots()
        {
            var f = new Fixture(2);
            for (int i = 0; i < f.Centers.Length; i++) f.Centers[i].z = 1 + (i & 1);
            f.Width[0] = 4;
            f.Width[1] = 3; // Three clipped originals exercise the scalar tail.
            f.Step(1);
            f.Width[0] = 16;
            var packet = f.Step(2);
            const int n = 23;
            Assert.AreEqual(n, f.Base + f.Extra);
            var order = new Order(n + 1);
            var a = new Order.Source(f.Centers, f.N, n + 1, true);
            var b = new Order.Source(f.Centers, f.N, n + 1, true);
            Result Publish(int version) => order.CaptureBlendScatter(a, f.Output.AsSpan(0, n), f.Ids, f.Keys,
                f.Hist, version, Identity, default, f.Live.JoinedGroupWorker, packet);
            Assert.AreEqual(Result.Ok, Publish(2));
            Assert.AreEqual(Result.Ok, order.Build(new[] { new Order.Member(0, a, Identity) }, default, n));
            for (int i = 0; i < n; ++i) Assert.AreEqual((uint)f.Output[i], order.Packed[i]);
            var eye = new Vector3(0, 0, 1.5f); // All distances now tie, unlike the selector's GPU order.
            var one = new[] { 0 };
            var key = new[] { QuestSplatSelection.PreciseDistanceKey(.25f) };
            var ends = new int[65536];
            for (int k = 0; k <= key[0]; ++k) ends[k] = 1;
            Order.Member[] last = null;
            for (int frame = 0; frame < 5; ++frame)
            {
                // Both capacities permit swapping Local with the same writer's scratch.
                if (frame < 3)
                    Assert.AreEqual(Result.Ok, order.CaptureScatter(b, one, one, key, ends, frame, Identity, eye));
                else if (frame == 3) Assert.AreEqual(Result.Ok, order.PrepareMotion(b));
                else Assert.AreEqual(Result.Ok, Publish(3)); // Must not overwrite the cached room's first key.
                if (last != null) Assert.AreEqual(Result.Stale, order.Build(last, eye, n + 1));
                int slot = frame >= 2 ? 2 : 0;
                last = new[] { new Order.Member(2 - slot, b, Identity), new Order.Member(slot, a, Identity) };
                Assert.AreEqual(Result.Ok, order.Build(last, eye, n + 1));
                Assert.AreEqual(frame == 1 || frame == 4, order.ReusedRoomKeys);
                int start = slot == 0 ? 0 : 1;
                uint owner = (uint)slot << 24;
                Assert.AreEqual((uint)(2 - slot) << 24, order.Packed[slot == 0 ? n : 0]);
                for (int i = 0; i < n; i++)
                {
                    int id = i >= 20 ? 256 + i - 20 : i % 5 == 0 ? f.N + 80 + i / 5 : f.N + 64 + i - i / 5 - 1;
                    Assert.AreEqual(owner | (uint)id, order.Packed[start + i]);
                }
                var packed = (uint[])order.Packed.Clone();
                Assert.AreEqual(Result.Ok, order.Build(last, eye, n + 1, Order.Mode.Duo));
                Assert.AreEqual(start, order.Offset(slot));
                Assert.AreEqual(-1, order.Offset(1));
                for (int i = 0; i < n; ++i)
                    Assert.AreEqual(owner | (uint)f.Output[i], packed[order.Targets[start + i]]);
                Assert.AreEqual(slot == 0 ? n : 0, order.Targets[order.Offset(2 - slot)]);
            }
        }

        [Test]
        public void RejectedSecondGroupAndDamagedBucketsPreserveThePublishedUnion()
        {
            var f = new Fixture(2);
            f.Width[0] = 4; f.Width[1] = 16;
            f.Step(1);
            f.Width[0] = 16; f.Width[1] = 64;
            var p = f.Step(2);
            Assert.AreEqual(2, p.Count);
            int n = f.Base + f.Extra;
            var order = new Order(n);
            var src = new Order.Source(f.Centers, f.N, n, true);
            Result Replay(Blend.Packet q, int version = 3) => order.CaptureBlendScatter(src, f.Output.AsSpan(0, n),
                f.Ids, f.Keys, f.Hist, version, Identity, default, f.Live.JoinedGroupWorker, q);
            Assert.AreEqual(Result.Ok, Replay(p, 2));
            var member = new Order.Member(0, src, Identity);
            var ids = (int[])src.Ids.Clone();
            var local = (int[])src.Local.Clone();
            var q = p;
            ++q.Parent;
            Assert.AreEqual(Result.Stale, Replay(q));
            q = p; q.Count = Blend.MaxGroups + 1;
            Assert.AreEqual(Result.Stale, Replay(q));
            void Reject(Blend.Group g)
            {
                var bad = p; bad[1] = g;
                Assert.AreEqual(Result.InvalidBlend, Replay(bad));
            }
            var g = p[1]; g.Quarter = 0; Reject(g);
            g.Quarter = 5; Reject(g);
            g = p[1]; g.Compensate = !g.Compensate; Reject(g);
            Reject(p[0]);
            int index = f.Base - 1;
            f.Ids[index]++;
            Assert.AreEqual(Result.InvalidBlend, Replay(p));
            f.Ids[index]--;
            f.Hist[1]++;
            Assert.AreEqual(Result.InvalidSelection, Replay(p));
            Check(member.Current && src.Matches(2, p.Endpoint()), "the previous member still owns the endpoint");
            Check(src.Ids.AsSpan().SequenceEqual(ids) && src.Local.AsSpan().SequenceEqual(local), "atomic capture");
            Assert.AreEqual(Result.Ok, order.Build(new[] { member }, default, n));
            for (int i = 0; i < n; ++i) Assert.AreEqual((uint)f.Output[i], order.Packed[order.Targets[i]]);
        }

        [Test]
        public void PublishedSelectorAlternatesBlendReplayAndRefinedFallbackAcrossGenerations()
        {
            var f = new Fixture(1);
            var selector = new QuestSplatSelection(f.Centers, new float[f.Centers.Length], f.N, f.Cells,
                null, null, false, f.Alpha);
            var order = new Order(81);
            var src = new Order.Source(f.Centers, f.N, 80, true);
            int[] spare = null;
            var prior = default(Blend.Packet);
            for (int frame = 1; frame <= 7; ++frame)
            {
                int cap = frame == 1 ? 4 : frame < 6 ? 20 : 80;
                bool refined = frame == 3;
                var worker = f.Live.Capture(f.Current, cap);
                var view = new QuestLodView { SplatBudget = cap, SkipPixelEstimate = true };
                int n = selector.Select(Identity, default, null, null, 0, false, default, default,
                    Quaternion.identity, view, true, blend: worker, refineDistance: refined);
                Check(worker.Finished && f.Live.JoinedGroupWorker == null, "finished but unpublished");
                f.Live.Publish();
                var packet = f.Live.Weights(frame);
                Assert.AreEqual(frame == 5 ? 16 : cap, n);
                Assert.AreEqual(frame == 1 || frame == 5 ? 0 : 1, packet.Count);
                var old = new Order.Member(0, src, Identity);
                if (packet.Count == 0)
                    Assert.AreEqual(Result.Ok, selector.CaptureGroup(order, src, selector.Order.AsSpan(0, n),
                        frame, Identity, default));
                else
                {
                    Assert.AreEqual(frame < 5 ? frame - 1 : frame - 5, packet[0].Quarter);
                    spare = selector.ExchangeOrder(spare);
                    Result Replay(Blend.Packet p) => selector.CaptureBlendGroup(order, src, spare.AsSpan(0, n),
                        frame, Identity, default, f.Live.JoinedGroupWorker, p);
                    Assert.AreEqual(Result.Stale, Replay(prior));
                    Assert.AreEqual(refined ? Result.Stale : Result.Ok, Replay(packet));
                    if (refined)
                        Assert.AreEqual(Result.Ok, order.Capture(src, spare.AsSpan(0, n), frame, packet));
                    Check(!src.Ranked && !src.HasTraversal, "mixed order must support immediate movement");
                    prior = packet;
                }
                Check(!old.Current && src.Matches(frame, packet.Count == 0 ? default : packet), "wrong generation");
                Assert.AreEqual((long)frame, src.Generation);
                var active = new[] { new Order.Member(0, src, Identity) };
                Assert.AreEqual(Result.Ok, order.Build(active, default, n, Order.Mode.Duo));
                for (int i = 0; i < n; ++i) Assert.AreEqual(i, order.Targets[i]);
                f.Live.Record(frame, packet, f.Current);
            }
            f.Build(); // A newer job was joined but discarded before replacing the visible union.
            f.Live.Discard();
            Assert.IsNull(f.Live.JoinedGroupWorker);
            int clean = f.Live.Compact(spare, src.Count);
            f.Live.Replace();
            Assert.AreEqual(64, clean);
            Assert.IsNull(f.Live.JoinedGroupWorker);
            Assert.AreEqual(Result.Ok, order.Capture(src, spare.AsSpan(0, clean), 8));
            for (int i = 0; i < clean; ++i) Assert.AreEqual(f.N + i, src.Ids[i]);
        }

        private static void Place(Fixture f, int cell, float x)
        {
            for (int i = 0; i < 84; ++i) f.Centers[f.N + cell * 84 + i].x = x;
        }

        [TestCase(false, false, .40f, 20, 0)]
        [TestCase(true, false, .40f, 20, 0)]
        [TestCase(false, true, .40f, 20, 0)]
        [TestCase(true, true, .40f, 20, 1)]
        [TestCase(true, true, .40f, 19, 0)]
        [TestCase(true, true, .55f, 20, 0)] // One eye lies outside 30 degrees.
        [TestCase(false, false, .10f, 20, 1)]
        public void FallbackRequiresTwoEligiblePosesAndSpareBudget(
            bool before, bool after, float x, int cap, int expected)
        {
            var f = new Fixture(1);
            Place(f, 0, x);
            f.Current = Pose(fallback: before);
            f.Width[0] = 4;
            f.Step(1);
            f.Current = Pose(fallback: after);
            f.Width[0] = 16;
            var packet = f.Step(2, cap);
            Assert.AreEqual(expected, packet.Count);
            Assert.AreEqual(expected * 4, f.Extra);
            Assert.LessOrEqual(f.Base + f.Extra, cap);
        }

        [Test]
        public void FallbackUsesOnlyOneIdleSlotAndDoesNotBlockTheNextList()
        {
            var f = new Fixture(3) { Current = Pose(fallback: true) };
            for (int i = 0; i < 3; ++i)
            {
                Place(f, i, .45f - i * .05f);
                f.Width[i] = 4;
            }
            f.Step(1);
            for (int i = 0; i < 3; ++i) f.Width[i] = 16;
            var a = f.Step(2);
            Assert.AreEqual(1, a.Count);
            Assert.AreEqual(f.N + 2 * 84 + 64, a[0].NewBase);
            Assert.AreEqual(1, a[0].Quarter);
            f.Current = Pose(fallback: false);
            f.Build(frame: 2, allowSubmit: true);
            Assert.IsTrue(f.Live.CanPublishAt(3));
            f.Live.Publish();
            var b = f.Draw(3);
            Assert.AreEqual(1, b.Count);
            Assert.AreEqual(2, b[0].Quarter);
            Assert.AreEqual(a[0].NewBase, b[0].NewBase);
            Assert.AreEqual(3, f.Draw(4)[0].Quarter);
            Assert.AreEqual(4, f.Draw(5)[0].Quarter);
        }

        [Test]
        public void SmallCentralUpgradePrecedesLargerOuterUpgrade()
        {
            var f = new Fixture(2) { Current = Pose(fallback: true) };
            Place(f, 0, .4f);
            f.Width[0] = 16;
            f.Width[1] = 4;
            f.Step(1);
            f.Width[0] = 64;
            f.Width[1] = 16;
            var a = f.Step(2);
            Assert.AreEqual(1, a.Count);
            Assert.AreEqual(f.N + 84 + 64, a[0].NewBase);
            Assert.AreEqual(4, f.Extra);
        }

        [Test]
        public void OuterOpaquePairsCannotReorderCentralCandidates()
        {
            var f = new Fixture(2) { Current = Pose(fallback: true) };
            for (int i = 0; i < 2; ++i)
            {
                Place(f, i, i == 0 ? .8f : .4f);
                int start = 84 * i;
                f.Centers[f.N + start + 80].x = .07f + .07f * i;
                f.Centers[f.N + start + 64].x = .07f + .07f * i;
                Blend.SetClass(f.Alpha, start + 64, 1);
                f.Width[i] = 4;
            }
            f.Step(1);
            f.Width[0] = f.Width[1] = 16;
            var a = f.Step(2, 36);
            Assert.AreEqual(1, a.Count);
            Assert.AreEqual(f.N + 64, a[0].NewBase);
        }

        [Test]
        public void FiveIndependentGroupsRetainTheirOwnRemovalOffsets()
        {
            var f = new Fixture(5);
            for (int i = 0; i < 5; ++i) f.Width[i] = 16;
            f.Step(1);
            for (int i = 0; i < 5; ++i) f.Width[i] = 64;
            f.Build();
            f.Live.Publish();
            var first = f.Live.Weights(2);
            Check(first.Count == 5 && f.Extra == 80, "five active slots");
            var snapshot = (int[])f.Output.Clone();
            var expected = (int[])f.Ids.Clone();
            int total=f.Base+f.Extra;
            for (int i=0;i<5;++i)
            {
                var weights = f.Draw(2 + i);
                int q = Math.Min(4,i+1);
                Check(f.Draw(2+i)[0].Quarter==q,"duplicate draw");
                for (int j=0;j<weights.Count;++j) Check(weights[j].Quarter == q, "terminal mask");
            }
            f.Width[0]=4;
            f.Build(); // the new job must not invalidate published positions
            int n=f.Live.Compact(snapshot,total);
            Check(n==320,"restore clean count");
            for(int i=0;i<n;++i)Check(snapshot[i]==expected[i],"restore stable depth ties");
            f.Live.Discard();
            f.Live.Replace();
            Check(f.Live.Compact(snapshot,n)==n,"clean order already restored");

            var m = new Fixture(3);
            m.Width[0] = m.Width[1] = m.Width[2] = 4;
            m.Step(1);
            m.Width[0] = 16; m.Step(2);
            m.Width[1] = 16; m.Step(3);
            m.Width[2] = 16;
            m.Build();
            m.Live.Publish();
            var split=m.Draw(4);
            Check(split.Count==3 && split[0].Quarter==3 && split[1].Quarter==2 && split[2].Quarter==1, "overlap");
            for (int i=0;i<=3;++i)
            {
                var packet=m.Draw(4+i);
                for(int g=0;g<split.Count;++g)
                    Check(packet[g].Quarter==Math.Min(4,split[g].Quarter+i),"independent phases");
            }
            n=m.Live.Compact(m.Output,m.Base+m.Extra);
            Check(n==m.Base,"strip overlapped order");
            for(int i=0;i<n;++i)Check(m.Output[i]==m.Ids[i],"restore overlaps");
        }

        [Test]
        public void AdvanceOnlyOnDrawAndRejectStaleHistory()
        {
            Check(Blend.AlphaClass(0x1c04ffffu) == 0 && Blend.AlphaClass(0x1c050000u) == 1 &&
                  Blend.AlphaClass(0x37ff0000u) == 1 && Blend.AlphaClass(0x38000000u) == 2 &&
                  Blend.AlphaClass(0x3c000000u) == 2 && Blend.AlphaClass(0xfc000000u) == 0, "half cut");
            var f = new Fixture(2);
            f.Width[0] = 4;
            f.Width[1] = 16;
            Check(f.Step(1).Count == 0, "baseline");
            f.Width[0] = 16;
            f.Width[1] = 64;
            f.Build();
            var parked = f.Live.Publish();
            Check(parked.Count == 2 && parked[0].Quarter == 4 && parked[1].Quarter == 4, "parked");
            Check(f.Base == 80 && f.Extra == 20, "two sizes");
            int p = 0;
            for (int b = 0; b < 2; ++b)
            {
                int old = f.N + 84*b + (b == 0 ? 80 : 64);
                int incoming = f.N + 84*b + (b == 0 ? 64 : 0);
                for (int i = 0; i < f.Width[b]/4; ++i)
                {
                    Check(f.Output[p++] == old+i, "tie order parent");
                    for (int k = 0; k < 4; ++k)
                        Check(f.Output[p++] == incoming + 4*i+k, "tie order child");
                }
            }
            Check(f.Live.Weights(2)[0].Quarter == 1 && f.Live.Weights(12)[0].Quarter == 1,
                "previews must not advance");
            Check(f.Draw(20)[0].Quarter == 1 && f.Draw(20)[1].Quarter == 1, "same frame");
            f.Build();
            Check(f.Draw(30)[0].Quarter == 2, "one step after frame gap");
            f.Live.Discard();
            f.Build();
            Check(f.Draw(33)[1].Quarter == 3, "pending order is independent");
            f.Live.Publish();
            Check(f.Draw(34)[0].Quarter == 4 && f.Draw(40)[1].Quarter == 4, "late worker cannot revive");
            var stale = f.Live.Weights(41);
            Check(f.Step(41).Count == 0 && f.Extra == 0, "natural cleanup");
            bool rejected = false;
            try { f.Live.Record(42, stale, f.Current); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "stale submission");
            f.Live.Replace();
            Check(f.Draw(43).Count == 0, "detail has no mask");
            f.Live.Replace(parked);
            Check(f.Draw(44)[0].Quarter == 4 && f.Draw(45)[1].Quarter == 4, "held endpoint persists");
            Check(f.Step(46).Count == 0, "no cross-fallback blending");

            var d = new Fixture(1);
            d.Width[0] = 4;
            d.Step(1);
            d.Width[0] = 16;
            d.Build();
            d.Live.Discard();
            Check(d.Step(2)[0].Quarter == 1, "discarded worker not baseline");
            Check(d.Step(3)[0].Quarter == 2 && d.Step(4)[0].Quarter == 3 &&
                  d.Step(5).Count == 0, "fresh publication each step");
            d.Width[0] = 4;
            Check(d.Step(6).Count == 0, "downgrade");
            d.Width[0] = 16;
            Check(d.Step(7).Count == 1, "new upgrade");
            d.Width[0] = 4;
            Check(d.Step(8).Count == 0 && d.Extra == 0, "reversal cancels");
            d.Width[0] = 16;
            d.Step(9);
            d.Width[0] = 64;
            Check(d.Step(10).Count == 0, "no three-way blend");
            d.Width[0] = 4;
            d.Step(11);
            d.Width[0] = 16;
            d.Step(12);
            Check(d.Draw(13, false)[0].Quarter == 4 && d.Draw(14)[0].Quarter == 4, "effect termination");
            d.Width[0] = 4;
            d.Step(15);
            d.Width[0] = 16;
            d.Build();
            d.Live.Replace();
            Check(!d.Live.CanPublish, "intervening fallback invalidates old request");
            d.Live.Discard();
            Check(d.Step(16).Count == 0, "fresh fallback");
            d.Width[0] = 4;
            d.Build();
            d.Live.Publish(); // intentionally never drawn
            d.Width[0] = 16;
            d.Build();
            d.Live.Publish();
            Check(d.Draw(18).Count == 0 && d.Extra == 0, "no unsubmitted baseline");
        }

        [Test]
        public void BothEyesAndTheRemainingBudgetConstrainTransitions()
        {
            var f = new Fixture(12);
            for (int i = 0; i < 12; ++i) f.Width[i] = i < 6 ? 16 : 4;
            f.Step(1);
            for (int i = 0; i < 12; ++i) f.Width[i] *= 4;
            int baseCount = 6 * (64 + 16);
            f.Build(baseCount + 80);
            Check(f.Extra == 80, "peak");
            f.Live.Discard();
            f.Build(baseCount + 80, baseCount + 13);
            Check(f.Extra == 12, "small steps still fit instead");
            f.Live.Discard();
            f.Build(baseCount + 3);
            Check(f.Extra == 0, "never steal from base");
            f.Live.Discard();
            var t = f.Step(2, baseCount + 80);
            Check(t.Count == 5 && t[4].NewCount == 64 && t[4].NewBase == f.N + 4*84, "strong priority");
            Check(f.Step(3, baseCount+16).Count == 1 && f.Extra == 16, "shrinking cap");
            Check(f.Step(4, baseCount).Count == 0 && f.Extra == 0, "shrinking cap no room");

            var r = new Fixture(8, 7);
            for (int i = 0; i < 8; ++i) r.Width[i] = 4;
            r.Width[0] = -4;
            r.Width[1] = 0;
            r.Width[2] = 256;
            r.Step(1);
            for (int i = 0; i < 8; ++i) r.Width[i] = 16;
            r.Width[3] = -16;
            r.Width[4] = 64;
            for (int i = 0; i < 4; ++i) Blend.SetClass(r.Alpha,5*84 + 80+i,0);
            for (int i = 0; i < 16; ++i) r.Centers[r.N+6*84+64+i].x = .25f; // one eye outside
            Check(r.Step(2).Count == 0, "clip, entry, originals, jump, alpha, stereo, partial");

            var g = new Fixture(1);
            g.Width[0] = 4;
            g.Current = Pose(3);
            g.Step(1);
            g.Width[0] = 16;
            g.Current = Pose();
            Check(g.Step(2).Count == 0, "prior pose outside cone");
            g.Width[0] = 4;
            g.Step(3);
            g.Width[0] = 16;
            g.Current = Pose(3);
            Check(g.Step(4).Count == 0, "current pose outside cone");
            g.Current = Pose();
            g.Width[0] = 4;
            g.Step(5);
            g.Width[0] = 16;
            for (int i = 0; i < 16; ++i) Blend.SetClass(g.Alpha,64+i,(byte)(i < 4 ? 0 : 2));
            for (int i = 0; i < 4; ++i) Blend.SetClass(g.Alpha,80+i,(byte)(i == 0 ? 2 : 0));
            Check(g.Step(6).Count == 0, "must have matching support");
        }

        [Test]
        public void FailedQueueAndInvalidProjectionDoNotAdvanceWeights()
        {
            var f = new Fixture(1);
            f.Width[0] = 4;
            f.Step(1);
            f.Width[0] = 16;
            f.Step(2);
            f.Step(3);
            f.Build(frame:4, allowSubmit:true);
            Check(f.Extra == 0 && !f.Live.CanPublish, "predicted third step must be confirmed");
            Check(f.Live.Weights(4)[0].Quarter == 3 && !f.Live.CanPublish, "failed queue");
            Check(f.Draw(6)[0].Quarter == 3 && f.Live.CanPublish, "late successful third step");
            Assert.IsFalse(f.Live.CanPublishAt(6));
            Assert.IsTrue(f.Live.CanPublishAt(7));
            f.Live.Publish();
            Check(f.Draw(7).Count == 0, "ready after retry");
            f.Width[0] = 4;
            f.Step(8);
            f.Width[0] = 16;
            f.Step(9);
            f.Step(10);
            f.Build(frame:11, allowSubmit:false);
            Check(f.Extra == 4 && f.Live.CanPublish, "hidden retains slot");
            f.Live.Publish();
            Check(f.Draw(15)[0].Quarter == 3, "hidden skips no quarter");
            f.Build(frame:16, allowSubmit:true);
            f.Live.Discard();
            Check(!f.Live.CanPublish, "discard clears eligibility");
            Matrix4x4 eye = Identity;
            eye.m32 = 1;
            eye.m33 = 0;
            foreach (float n in new[] {0, -.01f, float.NaN, float.PositiveInfinity, 500})
                Check(!new Blend.Pose(eye, eye, Identity, Identity, n, 500).Valid, "near");
            foreach (float z in new[] {0, -.01f, float.NaN, float.PositiveInfinity, .05f})
                Check(!new Blend.Pose(eye, eye, Identity, Identity, .05f, z).Valid, "far");
            foreach (float fx in new[] {0, float.NaN, float.PositiveInfinity, float.Epsilon})
            {
                var proj = Identity;
                proj.m00 = fx;
                Check(!new Blend.Pose(eye, eye, proj, Identity, .05f, 500).Valid, "focal");
            }
            Check(!new Blend.Pose(Identity, eye, Identity, Identity, .05f, 500).Valid, "orthographic");
            var invalid = eye;
            invalid.m33 = float.NaN;
            Check(!new Blend.Pose(eye, invalid, Identity, Identity, .05f, 500).Valid, "bad right");
            var view = new Blend.Pose(eye, eye, Identity, Identity, .05f, float.MaxValue);
            foreach (float z in new[] {0, -.01f, .05f, float.NaN, float.NegativeInfinity, float.PositiveInfinity, float.MaxValue})
            {
                float d = 0;
                Check(!view.Inside(new Vector3 { z = z },ref d), "bad depth");
            }
            float worst = 0;
            Check(view.Inside(new Vector3 {x=1e29f, z=1e30f},ref worst) && worst>0, "huge finite z");
            Check(!view.Inside(new Vector3 {x=1e30f, z=1e30f},ref worst), "huge off axis");
            Check(!view.Inside(new Vector3 {x=float.NaN, z=1},ref worst), "bad x");
        }

        [Test]
        public void HiddenSelectionsUseTheVisibleParentAndCannotOverwriteNewerSubmissions()
        {
            var f = new Fixture(1);
            f.Width[0] = 4;
            f.Step(7);
            f.Width[0] = 64;
            f.Build();
            f.Live.Publish();
            f.Width[0] = 16;
            f.Build();
            f.Live.Publish();
            f.Build();
            f.Live.Publish();
            var q = f.Draw(500);
            Assert.AreEqual(1, q.Count);
            Assert.AreEqual(1, q[0].Quarter);
            Assert.AreEqual(4, f.Extra);
            // Complete a new hidden job before drawing the current list.
            f.Build();
            f.Live.Publish();
            f.Build();
            Assert.AreEqual(2, f.Draw(501)[0].Quarter);
            Assert.IsFalse(f.Live.CanPublish);
            f.Live.Discard();
            Assert.AreEqual(3, f.Step(502)[0].Quarter);
        }

        [TestCase(4, 0)]
        [TestCase(4, 1)]
        [TestCase(4, 2)]
        [TestCase(16, 0)]
        [TestCase(16, 1)]
        [TestCase(16, 2)]
        public void CompensationDependsOnEveryOldProxyAndPersistsAcrossFrames(int previous, int lastClass)
        {
            var f = new Fixture(1);
            Blend.SetClass(f.Alpha, previous == 4 ? 83 : 79, (byte)lastClass);
            f.Width[0] = previous;
            f.Step(1);
            f.Width[0] = previous * 4;
            for (int i = 1; i <= 3; ++i)
            {
                var weights = f.Step(i + 1);
                Assert.AreEqual(1, weights.Count);
                Assert.AreEqual(i, weights[0].Quarter);
                Assert.AreEqual(lastClass < 2, weights[0].Compensate);
                Assert.AreEqual(previous * 4, weights[0].NewCount);
            }
        }
    }
}
