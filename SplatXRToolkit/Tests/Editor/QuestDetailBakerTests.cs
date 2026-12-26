using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using Plan = SplatXR.QuestDetailViewBaker.Plan;
using Pose = SplatXR.QuestDetailViewBaker.Pose;

namespace SplatXR.Tests
{
    internal sealed class QuestDetailBakerTests
    {
        private string folder, package, output, id;
        private const int N = 2049;

        [SetUp]
        public void SetUp()
        {
            folder = Path.Combine(Path.GetTempPath(), "SplatXRDetail_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            package = Path.Combine(folder, "scene.sxrq");
            output = Path.ChangeExtension(package, ".sxrv");
            var data = new QuestSplatData[N];
            for (int i = 0; i < N; ++i)
            {
                var point = new Vector3((i % 41 - 20) * .043f, (i / 41 % 39 - 19) * .041f, 1.9f + .3f * (i % 3));
                var rgb = new Vector3(i % 2, (i % 27) / 26f, .32f);
                data[i] = new QuestSplatData(point, rgb, .78f, new Vector3(.001f, 0, 0),
                    new Vector3(.001f, 0, .001f));
            }
            var tree = QuestLodBuilder.Build(data);
            using var stream = new FileStream(package, FileMode.CreateNew, FileAccess.Write);
            id = QuestScenePackage.Write(stream, data, tree, QuestLodDetail.Bake(data, tree));
        }

        [TearDown]
        public void TearDown()
        {
            if (package != null) File.Delete(package);
            if (output != null) File.Delete(output);
            if (folder != null && Directory.Exists(folder)) Directory.Delete(folder);
        }

        private static Plan Inputs(float x = 0, float yaw = 0, double cap = 0) =>
            new Plan(new Pose { Position = new Vector3(x, 0, 0), Euler = Vector3.up * yaw },
                85, 256, 256, .064f, .05f, 500, .1f, .12f, 5, 720, 1400, cap);

        private static byte[] ProbeRecords(int count)
        {
            int n = count + (count + 3) / 4 + (count + 15) / 16 + (count + 63) / 64;
            var raw = new byte[n * 32];
            for (int i = 0; i < n; ++i) SetProbe(raw, i, 0, 2, .02f, 1);
            return raw;
        }

        private static void SetProbe(byte[] raw, int index, float x, float depth, float radius, float alpha)
        {
            var record = raw.AsSpan(32 * index, 32);
            var position = MemoryMarshal.Cast<byte, float>(record);
            var bits = MemoryMarshal.Cast<byte, ushort>(record);
            position[0] = x;
            position[2] = depth;
            bits[6] = bits[7] = bits[8] = Mathf.FloatToHalf(.95f);
            bits[9] = Mathf.FloatToHalf(alpha);
            bits[10] = bits[12] = Mathf.FloatToHalf(radius);
            bits[14] = Mathf.FloatToHalf(-.001f);
        }

        private static QuestAnchorFit.Settings ProbeSettings() =>
            new QuestAnchorFit.Settings
            {
                Width = 128, Height = 128, IPD = .064f, Near = .05f, Far = 20f,
                Head = new QuestAnchorFit.View(System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitX,
                    System.Numerics.Vector3.UnitY, System.Numerics.Vector3.UnitZ, 90)
            };

        [Test]
        public void LiveDetailProtectsExposedUnseenAndIncompleteCells()
        {
            const int count = 769;
            var raw = ProbeRecords(count);
            for (int i = 0; i < 256; ++i)
            {
                float x = (i % 16 - 7.5f) * .018f;
                SetProbe(raw, i, x, 1, .04f, 1);
                SetProbe(raw, i + 256, x, 2, .026f, 1);
                SetProbe(raw, i + 512, x + 5, 2, .026f, 1);
                float y = (i / 16 - 7.5f) * .018f;
                for (int j = i; j < 768; j += 256)
                    MemoryMarshal.Cast<byte, float>(raw.AsSpan(32 * j, 32))[1] = y;
            }
            SetProbe(raw, 768, 0, 3, .04f, 1);
            var prior = (byte[])raw.Clone();
            var front = ProbeSettings();
            front.Guards = Array.Empty<QuestAnchorFit.View>();
            float[] Probe(params QuestAnchorFit.Settings[] views) => QuestAnchorFit.DetailFactors(raw, count, views);
            var factors = Probe(front);
            Assert.AreEqual(4, factors.Length);
            Assert.AreEqual(1f, factors[0]);
            Assert.That(factors[1], Is.InRange(.05f, .3f));
            Assert.AreEqual(1f, factors[2]);
            Assert.AreEqual(1f, factors[3]);
            CollectionAssert.AreEqual(factors, Probe(front));
            var side = front.Snapshot();
            var h = front.Head;
            side.Head = new QuestAnchorFit.View(h.Right * .75f, h.Right, h.Up, h.Forward, 90);
            Assert.AreEqual(1f, Probe(front, side)[1]);
            CollectionAssert.AreEqual(Probe(front, side), Probe(side, front));
            CollectionAssert.AreEqual(prior, raw);
        }

        [Test]
        public void LiveDetailChecksCameraMemoryAndCancellation()
        {
            var raw = ProbeRecords(514);
            var cfg = ProbeSettings();
            var cameras = new[] { cfg };
            Assert.Throws<ArgumentNullException>(() => QuestAnchorFit.DetailFactors(raw, 514, null));
            Assert.Throws<ArgumentException>(() =>
                QuestAnchorFit.DetailFactors(raw, 514, Array.Empty<QuestAnchorFit.Settings>()));
            Assert.Throws<InvalidDataException>(() => QuestAnchorFit.DetailFactors(raw.AsSpan(1), 514, cameras));
            using var cancel = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() =>
                QuestAnchorFit.DetailFactors(raw, 514, cameras, (_, f) => { if (f > 0) cancel.Cancel(); }, cancel.Token));
            cfg.MaxScratchMiB = 1;
            Assert.Throws<InvalidOperationException>(() => QuestAnchorFit.DetailFactors(raw, 514, cameras));
            cfg.Height = 0;
            Assert.Throws<ArgumentOutOfRangeException>(() => QuestAnchorFit.DetailFactors(raw, 514, cameras));
        }

        [Test]
        public void LiveDetailCopyOnlyScalesThePrioritiesOfCompleteCells()
        {
            byte[] raw = File.ReadAllBytes(package);
            using var input = new MemoryStream(raw);
            var scene = QuestScenePackage.Read(input);
            var factors = Enumerable.Repeat(1f, (N + 255) / 256).ToArray();
            using var equal = new MemoryStream();
            Assert.AreEqual(id, scene.CopyWithLiveDetail(input, equal, factors, default, out int touched));
            Assert.Zero(touched);
            CollectionAssert.AreEqual(raw, equal.ToArray());
            for (int i = 0; i < N / 256; ++i) factors[i] = i == 0 ? .001f : .45f;
            using var copy = new MemoryStream();
            string updated = scene.CopyWithLiveDetail(input, copy, factors, default, out touched);
            Assert.Greater(touched, 0);
            Assert.AreNotEqual(id, updated);
            copy.Position = 0;
            var parsed = QuestScenePackage.Read(copy);
            Assert.AreEqual(updated, parsed.ContentId);
            byte[] calibrated = copy.ToArray();
            int offset = 32 + 4 * N, end = offset + 12 * (N / 256);
            Assert.IsTrue(calibrated.AsSpan(0, offset).SequenceEqual(raw.AsSpan(0, offset)));
            int count = raw.Length - end - 32;
            Assert.IsTrue(calibrated.AsSpan(end, count).SequenceEqual(raw.AsSpan(end, count)));
            int changed = 0;
            for (int i = 0; i < N / 256; ++i)
            {
                int start = offset + 12 * i;
                if (!raw.AsSpan(start, 12).SequenceEqual(calibrated.AsSpan(start, 12))) ++changed;
                for (int j = start; j < start + 12; j += 4)
                    Assert.AreEqual(Math.Max(.5f, BitConverter.ToSingle(raw, j) * factors[i]),
                        BitConverter.ToSingle(calibrated, j), 1e-6f);
            }
            Assert.AreEqual(changed, touched);
            CollectionAssert.AreEqual(raw, File.ReadAllBytes(package));
        }

        [Test]
        public void LiveDetailRejectsInvalidMultipliersAndCorruptSources()
        {
            byte[] raw = File.ReadAllBytes(package);
            using var input = new MemoryStream(raw);
            var scene = QuestScenePackage.Read(input);
            var factors = Enumerable.Repeat(1f, (N + 255) / 256).ToArray();
            void Copy(float[] weights)
            {
                using var buffer = new MemoryStream();
                scene.CopyWithLiveDetail(input, buffer, weights, default, out _);
            }
            Assert.Throws<ArgumentException>(() => Copy(Array.Empty<float>()));
            Assert.Throws<ArgumentException>(() => scene.CopyWithLiveDetail(input, input, factors, default, out _));
            foreach (float bad in new[] { 0f, -1f, 1.01f, float.NaN, float.PositiveInfinity })
            {
                factors[1] = bad;
                Assert.Throws<InvalidDataException>(() => Copy(factors));
            }
            factors[1] = 1f;
            factors[factors.Length - 1] = .8f;
            Assert.Throws<InvalidDataException>(() => Copy(factors));
            factors[factors.Length - 1] = 1f;
            raw[raw.Length - 1] ^= 128;
            Assert.Throws<InvalidDataException>(() => Copy(factors));
        }

        private void OccludedPair(bool companion)
        {
            const int count = 512;
            var points = new QuestSplatData[count];
            for (int i = 0; i < count; ++i)
            {
                float v = i < 256 ? .025f : .002f;
                points[i] = new QuestSplatData(Vector3.forward * (i < 256 ? 1f : 2f), Vector3.one, .92f,
                    new Vector3(v, 0, 0), new Vector3(v, 0, v));
            }
            var tree = QuestLodBuilder.Build(points);
            using (var stream = File.Create(package))
                id = QuestScenePackage.Write(stream, points, tree, new[] { 1f, 2f, 3f, 1f, 2f, 3f });
            if (!companion) return;
            QuestDetailView Item(int n, QuestDetailView parent = null) =>
                new QuestDetailView(Vector3.zero, Quaternion.identity, 90, 160, 160, .064f, .05f, 50f,
                    .12f, 0, 0, count, Enumerable.Range(0, n).ToArray(), parent);
            var view = Item(count);
            using (var stream = File.Create(output))
                new QuestDetailViews(id, count, new[] { view, Item(256, view) }).Write(stream);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void LiveExportPreservesOptionalListsAndUsesEachCameraOnce(bool companion)
        {
            OccludedPair(companion);
            var raw = File.ReadAllBytes(package);
            byte[] lists = companion ? File.ReadAllBytes(output) : null;
            string dest = Path.Combine(folder, "new");
            try
            {
                float last = -1;
                var fit = QuestProxyColorBaker.ExportLive(package, dest,
                    companion ? null : new[] { ProbeSettings() }, false,
                    (_, f) => { Assert.That(f, Is.InRange(last, 1f)); last = f; });
                Assert.AreEqual(1f, last);
                Assert.AreEqual(1, fit.Views);
                Assert.AreEqual(1, fit.Changed);
                Assert.AreEqual(Path.Combine(dest, "scene.sxrq"), fit.File);
                QuestScenePackage after;
                using (var reader = File.OpenRead(fit.File)) after = QuestScenePackage.Read(reader);
                Assert.AreNotEqual(id, after.ContentId);
                CollectionAssert.AreEqual(raw, File.ReadAllBytes(package));
                string views = Path.ChangeExtension(fit.File, ".sxrv");
                Assert.AreEqual(companion, File.Exists(views));
                if (!companion) return;
                CollectionAssert.AreEqual(lists, File.ReadAllBytes(output));
                var updated = File.ReadAllBytes(views);
                int length = lists.Length - 80 - 32;
                Assert.AreEqual(lists.Length, updated.Length);
                Assert.IsTrue(lists.AsSpan(80, length).SequenceEqual(updated.AsSpan(80, length)));
                using var stream = File.OpenRead(views);
                Assert.AreEqual(2, QuestDetailViews.Read(stream, after.ContentId, 512, default).Items.Length);
            }
            finally
            {
                RemoveColorCopy(dest);
            }
        }

        [Test]
        public void LiveExportRejectsAbsentCamerasBrokenPairsAndExistingOutput()
        {
            OccludedPair(false);
            string dest = Path.Combine(folder, "new");
            Assert.Throws<InvalidOperationException>(() => QuestProxyColorBaker.ExportLive(package, dest, null, true));
            var cfg = new[] { ProbeSettings() };
            Assert.Throws<IOException>(() => QuestProxyColorBaker.ExportLive(package, folder, cfg, true));
            File.WriteAllBytes(output, new byte[128]);
            Assert.Throws<InvalidDataException>(() => QuestProxyColorBaker.ExportLive(package, dest, cfg, true));
            Assert.IsFalse(Directory.Exists(dest));
            Assert.IsEmpty(Directory.GetDirectories(folder));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void LiveExportCanCancelBeforePublication(bool companion)
        {
            OccludedPair(companion);
            string dest = Path.Combine(folder, "new");
            using var cancel = new CancellationTokenSource();
            var cfg = new[] { ProbeSettings() };
            Assert.Throws<OperationCanceledException>(() => QuestProxyColorBaker.ExportLive(package, dest, cfg, false,
                (_, f) => { if (f >= 1f) cancel.Cancel(); }, cancel.Token));
            Assert.IsEmpty(Directory.GetDirectories(folder));
            Assert.AreEqual(companion, File.Exists(output));
            using var stream = File.OpenRead(package);
            Assert.AreEqual(id, QuestScenePackage.Read(stream).ContentId);
        }

        [Test]
        public void ColorFitKeepsOriginalsAndOutOfRangeChannelsUntouched()
        {
            const int count = 8;
            var raw = ProbeRecords(count);
            for (int i = 0; i < 4; ++i) SetProbe(raw, i, 0, 2, .22f, .42f);
            SetProbe(raw, count, 0, 2, .22f, .85f);
            SetProbe(raw, count + 1, 0, -2, .22f, .85f);
            var bits = MemoryMarshal.Cast<byte, ushort>(raw.AsSpan(32 * count));
            bits[6] = Mathf.FloatToHalf(.48f);
            bits[7] = Mathf.FloatToHalf(-.1f);
            bits[8] = Mathf.FloatToHalf(1.5f);
            var pristine = (byte[])raw.Clone();
            int[] slots = { count, count + 1 };
            var fit = QuestAnchorFit.RefineColors(raw, count, slots, ProbeSettings(), .12f, 5);
            Assert.AreEqual(6, fit.Poses);
            Assert.AreEqual(1, fit.Changed);
            Assert.Less(fit.After, fit.Before);
            Assert.That(Mathf.HalfToFloat(fit.Rgb[0]), Is.InRange(.49f, .681f));
            Assert.AreEqual(bits[7], fit.Rgb[1]);
            Assert.AreEqual(bits[8], fit.Rgb[2]);
            Assert.Zero(fit.Support[1]);
            for (int j = 0; j < 3; ++j) Assert.AreEqual(bits[16 + 6 + j], fit.Rgb[3 + j]);
            var exact = QuestAnchorFit.RefineColors(raw, count, Enumerable.Range(0, count).ToArray(),
                ProbeSettings(), 0, 0);
            Assert.Zero(exact.Changed);
            Assert.AreEqual(2, exact.Poses);
            CollectionAssert.AreEqual(pristine, raw);
        }

        [Test]
        public void ColorFitRejectsOverlapsAndHonorsCancellationAndMemoryLimits()
        {
            var raw = ProbeRecords(8);
            var cfg = ProbeSettings();
            cfg.Width = 129;
            cfg.Height = 125;
            int[] slots = { 8, 9 };
            Assert.Throws<InvalidDataException>(() =>
                QuestAnchorFit.RefineColors(raw, 8, new[] { 8, 1 }, cfg, .1f, 4));
            Assert.Throws<InvalidDataException>(() =>
                QuestAnchorFit.RefineColors(raw.AsSpan(1), 8, slots, cfg, .1f, 4));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                QuestAnchorFit.RefineColors(raw, 8, slots, cfg, .1f, float.NaN));
            using var cancel = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() =>
                QuestAnchorFit.RefineColors(raw, 8, slots, cfg, .1f, 4,
                    (_, f) => { if (f > .2f) cancel.Cancel(); }, cancel.Token));
            cfg.MaxScratchMiB = 1;
            Assert.Throws<InvalidOperationException>(() =>
                QuestAnchorFit.RefineColors(raw, 8, slots, cfg, .1f, 4));
        }

        [Test]
        public void ColorCopyChecksTheSourceDigestAndThePalette()
        {
            QuestScenePackage original;
            var raw = File.ReadAllBytes(package);
            using (var stream = new MemoryStream(raw)) original = QuestScenePackage.Read(stream);
            var palette = new ushort[3 * (original.Records.Length - N)];
            using var input = new MemoryStream(raw);
            using var buffer = new MemoryStream();
            Assert.Throws<ArgumentException>(() => original.CopyWithProxyColors(input, input, palette, default));
            Assert.Throws<ArgumentException>(() => original.CopyWithProxyColors(input, buffer, new ushort[1], default));
            palette[2] = 0x7c00;
            Assert.Throws<InvalidDataException>(() => original.CopyWithProxyColors(input, buffer, palette, default));
            palette[2] = 0;
            raw[raw.Length - 1] ^= 128;
            using var invalid = new MemoryStream();
            Assert.Throws<InvalidDataException>(() => original.CopyWithProxyColors(input, invalid, palette, default));
        }

        [Test]
        public void ColorExportRetainsCompactMasksAndCameraBytes()
        {
            var result = QuestDetailViewBaker.Export(package, new[] { Inputs() }, false, keepCompleteGroups: true)[0];
            var ids = result.SpatialIds;
            Assert.Greater(result.ProxyCount, 1);
            QuestDetailView Item(int[] slots, QuestDetailView parent = null) =>
                new QuestDetailView(Vector3.zero, Quaternion.identity, 85, 256, 256, .064f, .05f, 500, .12f, 5, 0,
                    N, slots, parent);
            var root = Item(ids);
            var child = Item(ids.Take(ids.Length - 1).ToArray(), root);
            using (var stream = File.Create(output))
                new QuestDetailViews(id, N, new[] { root, child }).Write(stream);
            string destination = Path.Combine(folder, "new");
            var before = File.ReadAllBytes(output);
            // Simulate an exporter whose unit quaternion is within the allowed
            // tolerance. Loading for display normalizes it, copying must not.
            int w = 80 + 6 * sizeof(float);
            BitConverter.GetBytes(1.00002f).CopyTo(before, w);
            BitConverter.GetBytes(1.00002f).CopyTo(before, w + 68 + ids.Length * sizeof(int));
            using (var sha = System.Security.Cryptography.SHA256.Create())
                sha.ComputeHash(before, 0, before.Length - 32).CopyTo(before, before.Length - 32);
            File.WriteAllBytes(output, before);
            try
            {
                var fit = QuestProxyColorBaker.Export(package, destination, 720, false);
                Assert.AreEqual(1, fit.Views);
                Assert.Greater(fit.Changed, 0);
                var after = File.ReadAllBytes(Path.ChangeExtension(fit.File, ".sxrv"));
                Assert.AreEqual(before.Length, after.Length);
                Assert.AreEqual(2, BitConverter.ToInt32(after, 4));
                // Only the package reference and trailing file checksum may change.
                Assert.IsTrue(before.AsSpan(0, 16).SequenceEqual(after.AsSpan(0, 16)));
                Assert.IsFalse(before.AsSpan(16, 64).SequenceEqual(after.AsSpan(16, 64)));
                int length = before.Length - 80 - 32;
                Assert.IsTrue(before.AsSpan(80, length).SequenceEqual(after.AsSpan(80, length)));
            }
            finally
            {
                RemoveColorCopy(destination);
            }
        }

        private string MakeDirectionalFile(string parent, int n)
        {
            string path = Path.ChangeExtension(package, ".sxrh");
            var data = new QuestSplatHarmonics.Block[(n + 1) / 2 + 3];
            for (int i = 0; i < n; ++i)
            {
                if ((i & 1) == 0) data[i / 2].X = (uint)(i + 1);
                else data[i / 2].Z = (uint)(i + 1);
            }
            for (int i = data.Length - 3; i < data.Length; ++i)
                data[i].W = 121u << 24 | (uint)i;
            using var file = File.Create(path);
            QuestSplatHarmonics.Write(file, parent, n, 1, new float[] { -1,0,0, 0,1,0, 0,0,1 }, data);
            return path;
        }

        [TestCase(true, true)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        public void DirectionalExportRebindsOnlyTheParentAndChecksum(bool live, bool views)
        {
            if (live) OccludedPair(views);
            else QuestDetailViewBaker.Export(package, new[] { Inputs(), Inputs(.04f, 2) }, false,
                lowerBudgets: new[] { 400 }, keepCompleteGroups: true);
            int n = live ? 512 : N;
            string source = MakeDirectionalFile(id, n);
            string dest = Path.Combine(folder, "new");
            try
            {
                var old = File.ReadAllBytes(source);
                var cfg = views ? null : new[] { ProbeSettings() };
                var fit = live ? QuestProxyColorBaker.ExportLive(package, dest, cfg, false) :
                    QuestProxyColorBaker.Export(package, dest, 400, true);
                string target = Path.ChangeExtension(fit.File, ".sxrh");
                Assert.IsTrue(File.Exists(target));
                var copy = File.ReadAllBytes(target);
                Assert.AreEqual(old.Length, copy.Length);
                Assert.IsTrue(old.AsSpan(0, 16).SequenceEqual(copy.AsSpan(0, 16)));
                Assert.IsTrue(old.AsSpan(80, old.Length - 112).SequenceEqual(copy.AsSpan(80, copy.Length - 112)));
                CollectionAssert.AreEqual(old, File.ReadAllBytes(source));
                using var post = File.OpenRead(fit.File);
                string next = QuestScenePackage.Read(post).ContentId;
                Assert.AreNotEqual(next, id);
                using var colors = File.OpenRead(target);
                Assert.AreEqual(next, QuestSplatHarmonics.Read(colors, next, n).ContentId);
                Assert.AreEqual(views, File.Exists(Path.ChangeExtension(fit.File, ".sxrv")));
            }
            finally
            {
                File.Delete(source);
                RemoveColorCopy(dest);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void DirectionalExportRejectsBrokenOrMismatchedInput(bool corrupt)
        {
            OccludedPair(true);
            string source = MakeDirectionalFile(corrupt ? id : new string('a', 64), 512);
            string dest = Path.Combine(folder, "new");
            try
            {
                var data = File.ReadAllBytes(source);
                if (corrupt)
                {
                    data[data.Length - 1] ^= 16;
                    File.WriteAllBytes(source, data);
                }
                Assert.Throws<InvalidDataException>(() =>
                    QuestProxyColorBaker.ExportLive(package, dest, null, false));
                Assert.IsEmpty(Directory.GetDirectories(folder));
                CollectionAssert.AreEqual(data, File.ReadAllBytes(source));
            }
            finally
            {
                File.Delete(source);
                RemoveColorCopy(dest);
            }
        }

        [Test]
        public void DirectionalExportCleansAllStagedFilesOnCancel()
        {
            OccludedPair(true);
            string source = MakeDirectionalFile(id, 512);
            string dest = Path.Combine(folder, "new");
            try
            {
                using var cancel = new CancellationTokenSource();
                Assert.Throws<OperationCanceledException>(() =>
                    QuestProxyColorBaker.ExportLive(package, dest, null, false,
                        (_, f) => { if (f >= 1f) cancel.Cancel(); }, cancel.Token));
                Assert.IsEmpty(Directory.GetDirectories(folder));
                Assert.IsTrue(File.Exists(source));
            }
            finally
            {
                File.Delete(source);
                RemoveColorCopy(dest);
            }
        }

        private void RemoveColorCopy(string path)
        {
            if (!Directory.Exists(path)) return;
            File.Delete(Path.Combine(path, "scene.sxrq"));
            File.Delete(Path.Combine(path, "scene.sxrv"));
            File.Delete(Path.Combine(path, "scene.sxrh"));
            Directory.Delete(path);
        }

        [TestCase(true, 2)]
        [TestCase(false, 1)]
        public void ColorExportMatchesTheNewSceneAndPreservesAllLists(bool all, int views)
        {
            QuestDetailViewBaker.Export(package, new[] { Inputs(), Inputs(.04f, 2) }, false,
                lowerBudgets: new[] { 400 }, keepCompleteGroups: true);
            string destination = Path.Combine(folder, "new");
            var sceneBytes = File.ReadAllBytes(package);
            var detailBytes = File.ReadAllBytes(output);
            try
            {
                float last = -1;
                var fit = QuestProxyColorBaker.Export(package, destination, 400, all,
                    (_, f) => { Assert.That(f, Is.InRange(last, 1f)); last = f; });
                Assert.AreEqual(views, fit.Views);
                Assert.Greater(fit.Changed, 0);
                Assert.AreEqual(Path.Combine(destination, "scene.sxrq"), fit.File);
                Assert.AreEqual(1f, last);
                QuestScenePackage before, after;
                using (var stream = File.OpenRead(package)) before = QuestScenePackage.Read(stream);
                using (var stream = File.OpenRead(fit.File)) after = QuestScenePackage.Read(stream);
                Assert.AreNotEqual(before.ContentId, after.ContentId);
                CollectionAssert.AreEqual(before.SourceIds, after.SourceIds);
                var a = MemoryMarshal.AsBytes(before.Records.AsSpan());
                var b = MemoryMarshal.AsBytes(after.Records.AsSpan());
                int changed = 0;
                for (int i = 0; i < before.Records.Length; ++i)
                {
                    if (a.Slice(32 * i, 32).SequenceEqual(b.Slice(32 * i, 32))) continue;
                    Assert.GreaterOrEqual(i, N);
                    Assert.IsTrue(a.Slice(32 * i, 12).SequenceEqual(b.Slice(32 * i, 12)));
                    Assert.IsTrue(a.Slice(32 * i + 18, 14).SequenceEqual(b.Slice(32 * i + 18, 14)));
                    ++changed;
                }
                Assert.AreEqual(fit.Changed, changed);
                using var original = File.OpenRead(output);
                using var refined = File.OpenRead(Path.ChangeExtension(fit.File, ".sxrv"));
                var oldViews = QuestDetailViews.Read(original, id, N);
                var newViews = QuestDetailViews.Read(refined, after.ContentId, N);
                Assert.AreEqual(4, oldViews.Items.Length);
                Assert.AreEqual(oldViews.Items.Length, newViews.Items.Length);
                for (int i = 0; i < oldViews.Items.Length; ++i)
                {
                    Assert.IsTrue(oldViews.Items[i].SameCapture(newViews.Items[i]));
                    CollectionAssert.AreEqual(oldViews.Items[i].SpatialIds(), newViews.Items[i].SpatialIds());
                }
                Assert.Throws<IOException>(() => QuestProxyColorBaker.Export(package, destination, 400, all));
            }
            finally
            {
                RemoveColorCopy(destination);
            }
            CollectionAssert.AreEqual(sceneBytes, File.ReadAllBytes(package));
            CollectionAssert.AreEqual(detailBytes, File.ReadAllBytes(output));
        }

        [Test]
        public void ColorExportAbortsWithoutPublishingPartialFiles()
        {
            QuestDetailViewBaker.Export(package, new[] { Inputs() }, false, keepCompleteGroups: true);
            string destination = Path.Combine(folder, "new");
            using var cancel = new CancellationTokenSource();
            try
            {
                Assert.Throws<ArgumentOutOfRangeException>(() => QuestProxyColorBaker.Export(package, destination, 0, false));
                Assert.Throws<InvalidOperationException>(() => QuestProxyColorBaker.Export(package, destination, 1, false));
                Assert.Throws<OperationCanceledException>(() =>
                    QuestProxyColorBaker.Export(package, destination, 720, true,
                        (_, f) => { if (f >= .95f) cancel.Cancel(); }, cancel.Token));
                Assert.IsFalse(Directory.Exists(destination));
                Assert.IsEmpty(Directory.GetDirectories(folder));
                var bytes = File.ReadAllBytes(output);
                bytes[bytes.Length - 1] ^= 128;
                File.WriteAllBytes(output, bytes);
                Assert.Throws<InvalidDataException>(() => QuestProxyColorBaker.Export(package, destination, 720, true));
                Assert.IsFalse(Directory.Exists(destination));
            }
            finally
            {
                RemoveColorCopy(destination);
            }
        }

        [Test]
        public void VisibilityUsesBothEyesAndCanRevealARearSplatAfterMoving()
        {
            var options = ProbeSettings();
            var data = ProbeRecords(2);
            var ids = new[] { 0, 1 };
            int[] Keep(float radius = 0) =>
                QuestAnchorFit.FilterVisibility(data, 2, ids, options, radius, .025f).SpatialIds;
            SetProbe(data, 0, 0, 1, 1.6f, 1);
            var copy = data.ToArray();
            CollectionAssert.AreEqual(new[] { 0 }, Keep());
            CollectionAssert.AreEqual(ids, Keep(.7f));
            CollectionAssert.AreEqual(copy, data);
            SetProbe(data, 0, 0, 1, .7f, .5f);
            CollectionAssert.AreEqual(ids, Keep());

            // The rear is hidden for a head-centered camera, but not for both eyes.
            SetProbe(data, 0, 0, 1, .20f, 1);
            options.IPD = 0;
            CollectionAssert.AreEqual(new[] { 0 }, Keep());
            options.IPD = .256f;
            CollectionAssert.AreEqual(ids, Keep());
        }

        [Test]
        public void VisibilityProtectsClipPlanesAndDetailOnATurn()
        {
            var options = ProbeSettings();
            var data = ProbeRecords(2);
            var ids = new[] { 0, 1 };
            int[] Keep() => QuestAnchorFit.FilterVisibility(data, 2, ids, options, 0, .025f, degrees: 15).SpatialIds;
            SetProbe(data, 0, 0, .065f, 1.6f, 1);
            CollectionAssert.AreEqual(ids, Keep());
            options.Near = .2f;
            SetProbe(data, 0, 0, .203f, .7f, 1);
            CollectionAssert.AreEqual(ids, Keep());
            SetProbe(data, 0, 0, 20.05f, .4f, 1);
            CollectionAssert.AreEqual(ids, Keep());
            SetProbe(data, 0, .59f, 1, .025f, .011f);
            CollectionAssert.AreEqual(ids, Keep());
        }

        [Test]
        public void VisibilityGuardsWeakLayersAndRefusesInvalidIndices()
        {
            var options = ProbeSettings();
            const int count = 160;
            byte[] data = ProbeRecords(count);
            for (int i = 0; i < count; ++i) SetProbe(data, i, 0, 1 + .001f * i, .14f, .011f);
            int[] ids = Enumerable.Range(0, count).ToArray();
            var film = QuestAnchorFit.FilterVisibility(data, count, ids, options, 0, .016f);
            Assert.GreaterOrEqual(film.Count, 140);
            CollectionAssert.AreEqual(film.SpatialIds.OrderBy(x => x), film.SpatialIds);
            Assert.Throws<InvalidDataException>(() =>
                QuestAnchorFit.FilterVisibility(data, count, new[] { 1, 1 }, options, 0, .025f));
            Assert.Throws<InvalidDataException>(() =>
                QuestAnchorFit.FilterVisibility(data, count, new[] { 0, count }, options, 0, .025f));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                QuestAnchorFit.FilterVisibility(data, count, ids, options, 0, float.NaN));
            options.Budget = count - 1;
            Assert.Throws<ArgumentException>(() =>
                QuestAnchorFit.FilterVisibility(data, count, ids, options, 0, .025f));
        }

        [Test]
        public void VisibilityFilterWritesIndependentSubsetsAndKeepsTheOriginalExport()
        {
            var plan = Inputs();
            int[] lower = { 430, 230 };
            var source = File.ReadAllBytes(package);
            var unfiltered = QuestDetailViewBaker.Export(package, new[] { plan }, false,
                lowerBudgets: lower, keepCompleteGroups: true);
            var before = File.ReadAllBytes(output);
            var filtered = QuestDetailViewBaker.Export(package, new[] { plan }, true,
                lowerBudgets: lower, keepCompleteGroups: true, filterOccluded: true);
            Assert.AreEqual(720, plan.Settings.Budget);
            Assert.AreEqual(256, plan.Settings.Width);
            Assert.AreEqual(256, plan.Settings.Height);
            Assert.AreEqual(720, filtered[0].RequestedBudget);
            Assert.LessOrEqual(filtered.Last().Count, lower.Last());
            using (var stream = File.OpenRead(output))
            {
                var views = QuestDetailViews.Read(stream, id, N);
                Assert.AreEqual(filtered.Length, views.Items.Length);
                int prior = int.MaxValue;
                for (int i = 0; i < filtered.Length; ++i)
                {
                    var item = filtered[i];
                    var view = views.Items[i];
                    var group = unfiltered.Single(x => x.RequestedBudget == item.RequestedBudget);
                    Assert.AreEqual("visibility", item.Profile);
                    Assert.AreEqual(group.Count, item.BaseCount);
                    Assert.LessOrEqual(item.Count, item.BaseCount);
                    Assert.AreEqual(item.OriginalCount + item.ProxyCount, item.Count);
                    Assert.Greater(item.EstimatedQuadPixels, 0);
                    Assert.AreEqual((float)item.EstimatedQuadPixels, view.QuadPixels);
                    Assert.AreEqual(256, view.Width);
                    Assert.AreEqual(256, view.Height);
                    Assert.IsNull(view.Parent);
                    var ids = view.SpatialIds();
                    Assert.Less(item.Count, prior);
                    CollectionAssert.AreEqual(group.SpatialIds.Where(ids.Contains), ids);
                    CollectionAssert.AreEqual(item.SpatialIds, ids);
                    prior = item.Count;
                }
            }
            var again = QuestDetailViewBaker.Export(package, new[] { plan }, true,
                lowerBudgets: lower, keepCompleteGroups: true, filterOccluded: true);
            for (int i = 0; i < filtered.Length; ++i)
                CollectionAssert.AreEqual(filtered[i].SpatialIds, again[i].SpatialIds);
            QuestDetailViewBaker.Export(package, new[] { plan }, true,
                lowerBudgets: lower, keepCompleteGroups: true);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(output));
            CollectionAssert.AreEqual(source, File.ReadAllBytes(package));
        }

        [Test]
        public void VisibilityFilterRejectsIncompatiblePlansAndProtectsPreviousResults()
        {
            var plan = Inputs();
            QuestDetailViewBaker.Export(package, new[] { plan }, false, keepCompleteGroups: true);
            var before = File.ReadAllBytes(output);
            Assert.Throws<ArgumentException>(() => QuestDetailViewBaker.Export(package,
                new[] { plan }, true, filterOccluded: true));
            using var cancel = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => QuestDetailViewBaker.Export(package,
                new[] { plan }, true, (phase, progress) =>
                {
                    if (phase.Contains("Visibility probe")) cancel.Cancel();
                }, cancel.Token, keepCompleteGroups: true, filterOccluded: true));
            plan.Settings.MaxScratchMiB = 1;
            Assert.Throws<InvalidOperationException>(() => QuestDetailViewBaker.Export(package,
                new[] { plan }, true, keepCompleteGroups: true, filterOccluded: true));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(output));
            Assert.AreEqual(2, Directory.GetFiles(folder).Length);
        }

        [Test]
        public void CompleteGroupsRepresentEveryVisibleCellAtTheMinimumBudget()
        {
            // Eight full cells occupy four slots each at the coarsest level.
            // One additional slot represents the last, one-point cell.
            QuestDetailViewBaker.Export(package, new[] { Inputs() }, false, lowerBudgets: new[] { 33 },
                keepCompleteGroups: true);

            using var stream = File.OpenRead(output);
            var views = QuestDetailViews.Read(stream, id, N);
            Assert.AreEqual(2, views.Items.Length);
            int[] slots = views.Items[1].SpatialIds();
            Assert.AreEqual(33, slots.Length);
            for (int cell = 0; cell < 8; ++cell)
                for (int p = 0; p < 4; ++p)
                    Assert.AreEqual(N + 84 * cell + 80 + p, slots[4 * cell + p],
                        $"Missing coverage in cell {cell}, region {p}.");
        }

        [Test]
        public void UnaffordableGroupsLeaveThePreviousCompanionIntact()
        {
            QuestDetailViewBaker.Export(package, new[] { Inputs() }, false);
            var prior = File.ReadAllBytes(output);
            var error = Assert.Throws<InvalidOperationException>(() =>
                QuestDetailViewBaker.Export(package, new[] { Inputs() }, true,
                    lowerBudgets: new[] { 32 }, keepCompleteGroups: true));
            StringAssert.Contains("32", error.Message);
            CollectionAssert.AreEqual(prior, File.ReadAllBytes(output));
            Assert.AreEqual(2, Directory.GetFiles(folder).Length);
        }

        [Test]
        public void CompleteGroupsDoNotInheritThePreviousCamera()
        {
            var a = Inputs();
            var b = Inputs(.9f, -20);
            var expected = QuestDetailViewBaker.Export(package, new[] { a }, false, keepCompleteGroups: true)[0];
            var results = QuestDetailViewBaker.Export(package, new[] { b, a }, true, keepCompleteGroups: true);
            Assert.AreEqual(2, results.Length);
            var actual = results[1];
            Assert.AreEqual(720, actual.RequestedBudget);
            CollectionAssert.AreEqual(expected.SpatialIds, actual.SpatialIds);
            Assert.AreEqual(expected.EstimatedQuadPixels, actual.EstimatedQuadPixels);
            Assert.AreEqual(actual.Count, actual.OriginalCount + actual.ProxyCount);
            var tiers = QuestDetailViewBaker.Export(package, new[] { b, a }, true,
                lowerBudgets: new[] { 430, 230 }, keepCompleteGroups: true);
            Assert.AreEqual(6, tiers.Length);
            CollectionAssert.AreEqual(expected.SpatialIds, tiers[3].SpatialIds);
        }

        [Test]
        public void CompleteGroupsStoreOneListWhenEverythingAlreadyFits()
        {
            var plan = new Plan(new Pose(), 85, 256, 256, .064f, .05f, 500, .1f, .12f, 5, 4000, 4000);
            var results = QuestDetailViewBaker.Export(package, new[] { plan }, false,
                lowerBudgets: new[] { 3000, N }, keepCompleteGroups: true);
            using var stream = File.OpenRead(output);
            var views = QuestDetailViews.Read(stream, id, N);
            Assert.AreEqual(1, views.Items.Length);
            Assert.AreEqual(1, results.Length);
            Assert.AreEqual(N, results[0].OriginalCount);
            Assert.Zero(results[0].ProxyCount);
            CollectionAssert.AreEqual(Enumerable.Range(0, N), views.Items[0].SpatialIds());
        }

        [Test]
        public void CompleteGroupsRejectIncompatibleControlsAndInvalidLimitsBeforeWriting()
        {
            void Invalid(Plan plan, bool pack, params int[] limits)
            {
                Assert.Throws<ArgumentException>(() => QuestDetailViewBaker.Export(package, new[] { plan },
                    false, lowerBudgets: limits, compactSubsets: pack, keepCompleteGroups: true));
                Assert.IsFalse(File.Exists(output));
            }

            Invalid(Inputs(), true, 430);
            Invalid(Inputs(cap: 1e5), false);
            Invalid(new Plan(new Pose(), 85, 256, 256, .064f, .05f, 500, .1f, .12f, 5,
                720, 1400, temporaryParent: 900), false);
            Invalid(Inputs(), false, 0);
            Invalid(Inputs(), false, -1);
            Invalid(Inputs(), false, 721);
            Invalid(Inputs(), false, 720);
            Invalid(Inputs(), false, 430, 430);
        }

        // The next whole selection contains 783 visible records. With a 720
        // limit there is no intermediate level. With 790 the same jump fits.
        [TestCase(720, 647)]
        [TestCase(790, 783)]
        public void CompleteGroupsRecoverOnlyAffordableCapacityAfterStereoClipping(int limit, int expected)
        {
            Plan Edge(int candidates) => new Plan(new Pose { Euler = Vector3.up * 38 },
                85, 256, 256, .064f, .05f, 500, .1f, .12f, 5, limit, candidates);
            var baseline = QuestDetailViewBaker.Export(package, new[] { Edge(limit) }, false, keepCompleteGroups: true)[0];
            var plan = Edge(1440);
            var improved = QuestDetailViewBaker.Export(package, new[] { plan }, true, keepCompleteGroups: true)[0];
            Assert.AreEqual(647, baseline.Count);
            Assert.AreEqual(expected, improved.Count);
            Assert.LessOrEqual(improved.Count, limit);
            Assert.AreEqual(improved.Count, improved.OriginalCount + improved.ProxyCount);
            Assert.Greater(improved.EstimatedQuadPixels, 0);
            using var stream = File.OpenRead(output);
            var item = QuestDetailViews.Read(stream, id, N).Items.Single();
            Assert.AreEqual(improved.ProxyCount, item.ProxyCount);
            CollectionAssert.AreEqual(improved.SpatialIds, item.SpatialIds());
        }

        [Test]
        public void EmptyAndCancelledGroupExportsDoNotReplaceAnExistingFile()
        {
            var plans = new[] { Inputs() };
            QuestDetailViewBaker.Export(package, plans, false, keepCompleteGroups: true);
            var prior = File.ReadAllBytes(output);
            Assert.Throws<InvalidOperationException>(() => QuestDetailViewBaker.Export(package,
                new[] { Inputs(0, 180f) }, true, keepCompleteGroups: true));

            using var cancel = new CancellationTokenSource();
            Assert.Catch<OperationCanceledException>(() => QuestDetailViewBaker.Export(package, plans, true,
                (step, t) => { if (t > .15f && t < .9f) cancel.Cancel(); }, cancel.Token,
                new[] { 230 }, keepCompleteGroups: true));
            CollectionAssert.AreEqual(prior, File.ReadAllBytes(output));
            Assert.AreEqual(2, Directory.GetFiles(folder).Length);
        }

        [Test]
        public void TwoViewsReadBackAndDoNotModifyTheSource()
        {
            byte[] initial = File.ReadAllBytes(package);
            var results = QuestDetailViewBaker.Export(package, new[] { Inputs(), Inputs(.12f, 5) }, false);
            CollectionAssert.AreEqual(initial, File.ReadAllBytes(package));
            using var stream = File.OpenRead(output);
            var baked = QuestDetailViews.Read(stream, id, N);
            Assert.AreEqual(2, baked.Items.Length);
            for (int i = 0; i < 2; ++i)
            {
                var item = baked.Items[i];
                var report = results[i];
                Assert.IsTrue(report.AutoBudgetApplied);
                Assert.Greater(report.EffectiveDiskBudget, 0);
                Assert.LessOrEqual(report.EstimatedDiskPixels, report.EffectiveDiskBudget + .001);
                Assert.LessOrEqual(item.Count, 720);
                Assert.Greater(item.Count, 0);
                Assert.AreEqual(item.Count, report.OriginalCount + item.ProxyCount);
                Assert.AreEqual(report.ProxyCount, item.ProxyCount);
                CollectionAssert.AreEqual(report.SpatialIds, item.SpatialIds());
            }
        }

        [Test]
        public void ResultsDoNotDependOnThePrecedingPoseOrOnOutputReplacement()
        {
            var a = Inputs(.04f, 2, 1e8);
            var b = Inputs(-.1f, -3);
            var initial = QuestDetailViewBaker.Export(package, new[] { a }, false)[0];
            Assert.IsFalse(initial.AutoBudgetApplied);
            Assert.AreEqual(1e8, initial.EffectiveDiskBudget);
            byte[] bytes = File.ReadAllBytes(output);
            var second = QuestDetailViewBaker.Export(package, new[] { b, a }, true);
            CollectionAssert.AreEqual(initial.SpatialIds, second[1].SpatialIds);
            QuestDetailViewBaker.Export(package, new[] { a }, true);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(output));
        }

        [Test]
        public void ExistingCompanionSurvivesFailureAndCancellation()
        {
            var plans = new[] { Inputs() };
            byte[] before = { 1, 2, 3 };
            File.WriteAllBytes(output, before);
            Assert.Throws<IOException>(() => QuestDetailViewBaker.Export(package, plans, false));
            using var cancel = new CancellationTokenSource();
            Assert.Catch<OperationCanceledException>(() => QuestDetailViewBaker.Export(package, plans, true,
                (step, t) => { if (t > .15f) cancel.Cancel(); }, cancel.Token));
            Assert.Throws<InvalidOperationException>(() => QuestDetailViewBaker.Export(package,
                new[] { Inputs(0, 180f) }, true));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(output));
            Assert.AreEqual(2, Directory.GetFiles(folder).Length);
        }

        [Test]
        public void RespectsScratchLimitBeforeProducingAnOutput()
        {
            var plan = Inputs();
            plan.Settings.MaxScratchMiB = 1;
            Assert.Throws<InvalidOperationException>(() =>
                QuestDetailViewBaker.Export(package, new[] { plan }, false));
            Assert.IsFalse(File.Exists(output));
            Assert.AreEqual(1, Directory.GetFiles(folder).Length);
        }

        [Test]
        public void OddResolutionAndExplicitCoverageChecksKeepBlocksDisjoint()
        {
            var plan = new Plan(new Pose(), 85, 251, 247, .064f, .05f, 500, .1f, .12f, 5, 720, 1400);
            var result = QuestDetailViewBaker.Export(package, new[] { plan }, false)[0];
            Assert.AreEqual(QuestAnchorFit.ProfileId, result.Profile);
            Assert.Greater(result.ExpandedBlocks, 0);
            Assert.GreaterOrEqual(result.ExpandedGroups, result.ExpandedBlocks);
            Assert.LessOrEqual(result.ExpandedGroups, 4 * result.ExpandedBlocks);
            Assert.AreEqual(result.ProxyCount, QuestAnchorBlocks.Validate(N, result.SpatialIds));
            Assert.LessOrEqual(result.Count, 720);
            Assert.LessOrEqual(result.EstimatedDiskPixels, result.EffectiveDiskBudget + .001);
        }

        [Test]
        public void PackingPreservesEveryPreparedSlotAndRestartsAtEachPose()
        {
            var plans = new[] { Inputs(), Inputs(.02f) };
            int[] lower = { 500, 300 };
            var plain = QuestDetailViewBaker.Export(package, plans, false, lowerBudgets: lower);
            var legacy = File.ReadAllBytes(output);
            Assert.AreEqual(1, BitConverter.ToInt32(legacy, 4));
            var compact = QuestDetailViewBaker.Export(package, plans, true, lowerBudgets: lower, compactSubsets: true);
            var bytes = File.ReadAllBytes(output);
            Assert.AreEqual(2, BitConverter.ToInt32(bytes, 4));
            Assert.Less(bytes.Length, legacy.Length);
            using var stream = new MemoryStream(bytes);
            var file = QuestDetailViews.Read(stream, id, N);
            Assert.AreEqual(6, file.Items.Length);
            for (int i = 0; i < file.Items.Length; ++i)
            {
                Assert.AreEqual(i % 3 == 0, file.Items[i].Parent == null);
                CollectionAssert.AreEqual(plain[i].SpatialIds, compact[i].SpatialIds);
                CollectionAssert.AreEqual(plain[i].SpatialIds, file.Items[i].SpatialIds());
                Assert.AreEqual(plain[i].ProxyCount, file.Items[i].ProxyCount);
            }
        }

        [Test]
        public void LowerLevelsReuseTheParentAndStayWithinBothLimits()
        {
            var plan = Inputs();
            var high = QuestDetailViewBaker.Export(package, new[] { plan }, false)[0];
            float previous = 0f;
            int[] lower = { 500, 300 };
            var results = QuestDetailViewBaker.Export(package, new[] { plan }, true,
                (step, t) =>
                {
                    Assert.That(t, Is.InRange(previous, 1f));
                    previous = t;
                    // Configuration belongs to the calling thread.
                    lower[1] = -1;
                }, lowerBudgets: lower);
            Assert.AreEqual(720, plan.Settings.Budget);
            Assert.AreEqual(3, results.Length);
            CollectionAssert.AreEqual(high.SpatialIds, results[0].SpatialIds);
            using var stream = File.OpenRead(output);
            var file = QuestDetailViews.Read(stream, id, N);
            Assert.AreEqual(3, file.Items.Length);
            for (int i = 0; i < file.Items.Length; ++i)
            {
                var item = results[i];
                CollectionAssert.AreEqual(item.SpatialIds, file.Items[i].SpatialIds());
                Assert.IsTrue(file.Items[0].SameCapture(file.Items[i]));
                Assert.AreEqual(new[] { 720, 500, 300 }[i], item.RequestedBudget);
                Assert.LessOrEqual(item.Count, item.RequestedBudget);
                Assert.Greater(item.Count, 0);
                Assert.GreaterOrEqual(item.OriginalCount, item.InsertedOriginals);
                Assert.AreEqual(item.ProxyCount, QuestAnchorBlocks.Validate(N, item.SpatialIds));
                if (i == 0) continue;
                var parent = results[i - 1];
                Assert.AreEqual(parent.Count, item.ParentCount);
                Assert.IsFalse(item.AutoBudgetApplied);
                Assert.AreEqual(parent.EstimatedDiskPixels * item.RequestedBudget / parent.Count,
                    item.EffectiveDiskBudget, .0001);
                Assert.LessOrEqual(item.EstimatedDiskPixels, item.EffectiveDiskBudget + .001);
                CollectionAssert.IsSubsetOf(item.SpatialIds, parent.SpatialIds);
            }
        }

        [Test]
        public void LowerLimitsPreserveViewGroupingAndCancellationIsAtomic()
        {
            var plans = new[] { Inputs(), Inputs(.12f, 4) };
            var limits = new[] { 450 };
            var results = QuestDetailViewBaker.Export(package, plans, false, lowerBudgets: limits);
            Assert.AreEqual(4, results.Length);
            byte[] before = File.ReadAllBytes(output);
            using (var stream = new MemoryStream(before))
            {
                var file = QuestDetailViews.Read(stream, id, N);
                Assert.IsTrue(file.Items[0].SameCapture(file.Items[1]));
                Assert.IsTrue(file.Items[2].SameCapture(file.Items[3]));
                Assert.IsFalse(file.Items[0].SameCapture(file.Items[2]));
            }
            using var stop = new CancellationTokenSource();
            Assert.Catch<OperationCanceledException>(() =>
                QuestDetailViewBaker.Export(package, plans, true,
                    (message, value) => { if (message.Contains("450 splats")) stop.Cancel(); }, stop.Token, limits));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(output));
            Assert.AreEqual(2, Directory.GetFiles(folder).Length);
        }

        private static byte[] TwoContributors(bool includeDimEdge = false)
        {
            byte[] data = new byte[(includeDimEdge ? 6 : 5) * 32];
            void Set(int i, float x, float r, float light, float alpha)
            {
                var record = data.AsSpan(i * 32, 32);
                var center = MemoryMarshal.Cast<byte, float>(record);
                var bits = MemoryMarshal.Cast<byte, ushort>(record);
                center[0] = x;
                center[2] = 3;
                bits[6] = bits[7] = bits[8] = Mathf.FloatToHalf(light);
                bits[9] = Mathf.FloatToHalf(alpha);
                bits[10] = bits[12] = Mathf.FloatToHalf(r);
                bits[14] = Mathf.FloatToHalf(-.001f);
            }
            int index = 0;
            if (includeDimEdge) Set(index++, 1.5f, .6f, .03f, .01f);
            Set(index++, 1, .015f, .1f, .01f);
            Set(index++, 0, .5f, 1, .99f);
            for (int i = index; i < index + 3; ++i) Set(i, 0, .4f, .4f, .7f);
            return data;
        }

        private static Plan WithParent(int limit, int temporary = 0, int pool = 1400) =>
            new Plan(default, 85, 256, 256, .064f, .05f, 500, .1f, .12f, 5,
                limit, pool, 100000000, temporary);

        [Test]
        public void TemporaryParentSavesOnlyTheRequestedSubsets()
        {
            var original = QuestDetailViewBaker.Export(package, new[] { WithParent(720) }, false,
                lowerBudgets: new[] { 500, 300 });
            Assert.AreEqual(3, original.Length);
            var plan = WithParent(500, 720);
            var trimmed = QuestDetailViewBaker.Export(package, new[] { plan }, true,
                lowerBudgets: new[] { 300 });
            Assert.AreEqual(2, trimmed.Length);
            Assert.AreEqual(500, plan.Settings.Budget);
            using var stream = File.OpenRead(output);
            var file = QuestDetailViews.Read(stream, id, N);
            Assert.AreEqual(2, file.Items.Length);
            for (int i = 0; i < trimmed.Length; ++i)
            {
                var wanted = original[i + 1];
                Assert.AreEqual(wanted.RequestedBudget, trimmed[i].RequestedBudget);
                Assert.AreEqual(wanted.ParentCount, trimmed[i].ParentCount);
                Assert.AreEqual(wanted.EstimatedScratchBytes, trimmed[i].EstimatedScratchBytes);
                Assert.AreEqual(wanted.EstimatedQuadPixels, trimmed[i].EstimatedQuadPixels);
                Assert.AreEqual(wanted.EffectiveDiskBudget, trimmed[i].EffectiveDiskBudget);
                CollectionAssert.AreEqual(wanted.SpatialIds, trimmed[i].SpatialIds);
                CollectionAssert.AreEqual(wanted.SpatialIds, file.Items[i].SpatialIds());
            }
        }

        [Test]
        public void TemporaryParentDoesNotDiscardASmallSceneThatAlreadyFits()
        {
            var ordinary = QuestDetailViewBaker.Export(package, new[] { WithParent(3000, 0, 3000) },
                false, lowerBudgets: new[] { 300 });
            var plans = new[] { WithParent(2500, 3000, 3000) };
            var reduced = QuestDetailViewBaker.Export(package, plans, true, lowerBudgets: new[] { 300 });
            Assert.AreEqual(2, reduced.Length);
            Assert.AreEqual(2500, reduced[0].RequestedBudget);
            Assert.LessOrEqual(reduced[0].Count, N);
            Assert.Zero(reduced[0].ParentCount);
            CollectionAssert.AreEqual(ordinary[0].SpatialIds, reduced[0].SpatialIds);
            CollectionAssert.AreEqual(ordinary[1].SpatialIds, reduced[1].SpatialIds);
        }

        [Test]
        public void TemporaryParentCanRefineASingleListWithoutChangingThePlan()
        {
            var original = QuestDetailViewBaker.Export(package, new[] { WithParent(1400) },
                false, lowerBudgets: new[] { 720 });
            var plan = WithParent(720, 1400);
            var list = QuestDetailViewBaker.Export(package, new[] { plan }, true);
            Assert.AreEqual(1, list.Length);
            Assert.AreEqual(2, original.Length);
            Assert.AreEqual(720, list[0].RequestedBudget);
            CollectionAssert.AreEqual(original[1].SpatialIds, list[0].SpatialIds);
            var bytes = File.ReadAllBytes(output);
            QuestDetailViewBaker.Export(package, new[] { plan }, true);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(output));
            Assert.AreEqual(720, plan.Settings.Budget);
        }

        [Test]
        public void InvalidTemporaryParentLeavesTheCompanionUntouched()
        {
            QuestDetailViewBaker.Export(package, new[] { Inputs() }, false);
            var before = File.ReadAllBytes(output);
            foreach (int candidate in new[] { -1, 200, 720, 1401 })
                Assert.Throws<ArgumentException>(() => WithParent(720, candidate));
            var plans = new[] { WithParent(720, 1400) };
            Assert.Throws<ArgumentException>(() => QuestDetailViewBaker.Export(package, plans, true,
                lowerBudgets: Enumerable.Range(1, 31).Reverse().ToArray()));
            Assert.Throws<ArgumentException>(() => QuestDetailViewBaker.Export(package, plans, true,
                lowerBudgets: new[] { 721 }));
            Assert.Catch<OperationCanceledException>(() => QuestDetailViewBaker.Export(package, plans, true,
                token: new CancellationToken(true)));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(output));
        }

        [Test]
        public void AutomaticAreaLimitCanKeepTheOnlyAffordableChild()
        {
            var order = new[] { 0, 1, 2 };
            var settings = new QuestAnchorFit.Settings { Width = 128, Height = 128, Budget = 2 };
            var result = QuestAnchorFit.BuildLevels(TwoContributors(true), 3, order, order, settings, new[] { 1 });
            Assert.IsTrue(result[0].AutoBudgetApplied);
            CollectionAssert.AreEqual(new[] { 1, 2 }, result[0].SpatialIds);
            CollectionAssert.AreEqual(new[] { 1 }, result[1].SpatialIds);
            Assert.LessOrEqual(result[1].EstimatedDiskPixels, result[1].EffectiveDiskBudget);
        }

        [Test]
        public void SkippedLevelsUseNoAdditionalScratchButStillRequireDecreasingLimits()
        {
            var data = TwoContributors();
            var order = new[] { 0, 1 };
            var settings = new QuestAnchorFit.Settings
            {
                Width = 128, Height = 128, Budget = 280000, MaxScratchMiB = 2, AutoDiskBudget = false
            };
            var result = QuestAnchorFit.BuildLevels(data, 2, order, order, settings, new[] { 180000, 120000 });
            Assert.AreEqual(1, result.Length);
            Assert.AreEqual(QuestAnchorFit.EstimateScratchBytes(2, 2, 2, settings), result[0].EstimatedScratchBytes);
            Assert.Throws<ArgumentException>(() =>
                QuestAnchorFit.BuildLevels(data, 2, order, order, settings, new[] { 180000, 190000 }));
        }

        [TestCase(true, true)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(false, false)]
        public void SmallLevelHonorsCountOnlyOrKeepsTheAffordableCandidate(bool countOnly, bool protect)
        {
            // The broad opaque record wins every score penalty but cannot fit
            // half the parent area. The faint one to the right does fit.
            var data = TwoContributors();
            var order = new[] { 0, 1 };
            var settings = new QuestAnchorFit.Settings
            {
                Width = 128, Height = 128, Budget = 2, MaxDiskPixels = countOnly ? 0 : 72000000,
                AutoDiskBudget = false, ProtectCoverage = protect
            };
            var pair = QuestAnchorFit.BuildLevels(data, 2, order, order, settings, new[] { 1 });
            Assert.AreEqual(2, pair.Length);
            CollectionAssert.AreEqual(order, pair[0].SpatialIds);
            CollectionAssert.AreEqual(new[] { countOnly ? 1 : 0 }, pair[1].SpatialIds);
            if (countOnly) Assert.Zero(pair[1].EffectiveDiskBudget);
            else
            {
                Assert.AreEqual(pair[0].EstimatedDiskPixels / 2, pair[1].EffectiveDiskBudget);
                Assert.LessOrEqual(pair[1].EstimatedDiskPixels, pair[1].EffectiveDiskBudget);
            }
        }

        [TestCase(0, 128, 128)]
        [TestCase(1, 129, 127)]
        public void LowerLevelPrefersAVisibleContrastToAHighOpacityDarkPatch(int bright, int width, int height)
        {
            // At identical depth the two footprints have little overlap.
            // Against a dark background, the smaller alpha can still be
            // responsible for most of the visible difference.
            var data = new byte[32 * 5];
            for (int i = 0; i < 5; ++i)
            {
                var record = data.AsSpan(i * 32, 32);
                var center = MemoryMarshal.Cast<byte, float>(record);
                var bits = MemoryMarshal.Cast<byte, ushort>(record);
                center[0] = i == 0 ? -.7f : .7f;
                center[2] = 3;
                bits[6] = bits[7] = bits[8] = Mathf.FloatToHalf(i == bright ? 1f : .01f);
                bits[9] = Mathf.FloatToHalf(i == bright ? .65f : .95f);
                bits[10] = bits[12] = Mathf.FloatToHalf(.085f);
                bits[14] = Mathf.FloatToHalf(-.001f);
            }
            var settings = new QuestAnchorFit.Settings
            {
                Width = width, Height = height, Budget = 2,
                AutoDiskBudget = false, ProtectCoverage = false
            };
            var order = new[] { 0, 1 };
            var levels = QuestAnchorFit.BuildLevels(data, 2, order, order, settings, new[] { 1 });
            CollectionAssert.AreEqual(order, levels[0].SpatialIds, "parent changed");
            CollectionAssert.AreEqual(new[] { bright }, levels[1].SpatialIds, "contrast was discarded");
            Assert.Zero(levels[1].EffectiveDiskBudget);
        }

        static byte[] ThreeContributors((float x, float radius, float intensity, float alpha) first,
            (float x, float radius, float intensity, float alpha) second,
            (float x, float radius, float intensity, float alpha) third)
        {
            var data = new byte[32 * 6];
            void Set(int i, float x, float radius, float intensity, float alpha)
            {
                var record = data.AsSpan(i * 32, 32);
                var center = MemoryMarshal.Cast<byte, float>(record);
                var bits = MemoryMarshal.Cast<byte, ushort>(record);
                center[0] = x;
                center[2] = 3;
                bits[6] = bits[7] = bits[8] = Mathf.FloatToHalf(intensity);
                bits[9] = Mathf.FloatToHalf(alpha);
                bits[10] = bits[12] = Mathf.FloatToHalf(radius);
                bits[14] = Mathf.FloatToHalf(-.001f);
            }

            Set(0, first.x, first.radius, first.intensity, first.alpha);
            Set(1, second.x, second.radius, second.intensity, second.alpha);
            Set(2, third.x, third.radius, third.intensity, third.alpha);
            for (int i = 3; i < 6; ++i) Set(i, 0, .1f, .1f, .1f);
            return data;
        }

        [Test]
        public void WideFootprintTailDoesNotMaskTheOnlyLocalDetailInASmallerLevel()
        {
            // The broad white splat eventually fades out near the right
            // border. Its tail alone should not stand in for the local spot.
            byte[] data = ThreeContributors((0, 1.3f, 1, .95f), (0, .02f, .1f, .95f), (2, .055f, .5f, .55f));
            var order = new[] { 2, 0, 1 };
            var settings = new QuestAnchorFit.Settings { Width = 96, Height = 96, Budget = 3,
                AutoDiskBudget = false, ProtectCoverage = true };
            var levels = QuestAnchorFit.BuildLevels(data, 3, order, order, settings, new[] { 2 });
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, levels[0].SpatialIds, "parent changed");
            CollectionAssert.AreEqual(new[] { 0, 2 }, levels[1].SpatialIds, "local spot discarded");
        }

        [Test]
        public void DimCoverageDoesNotReplaceABrightLocalContributorAtOddResolution()
        {
            // The broad grey patch prevents black pixels but cannot replace
            // the bright, overlapping spot. Only two entries can survive.
            byte[] data = ThreeContributors((1.9f, .45f, .4f, .95f), (0, .13f, .3f, .95f),
                (1.9f, .24f, 1, .95f));
            var settings = new QuestAnchorFit.Settings { Width = 191, Height = 193, Budget = 3,
                AutoDiskBudget = false, ProtectCoverage = true };
            var order = new[] { 0, 2, 1 };
            var levels = QuestAnchorFit.BuildLevels(data, 3, order, order, settings, new[] { 2 });
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, levels[0].SpatialIds, "parent changed");
            CollectionAssert.AreEqual(new[] { 0, 2 }, levels[1].SpatialIds, "bright spot discarded");
        }

        [TestCase(96)]
        [TestCase(128)]
        public void NarrowBrightFeatureSurvivesReductionAtCoarserResolutions(int pixels)
        {
            // Several sparse probes see the thin spot, although its support
            // occupies less than eight probes across the stereo pair.
            var data = ThreeContributors((1.9f, .45f, .4f, .95f), (0, .1f, .3f, .95f),
                (1.9f, .18f, 1, .95f));
            var settings = new QuestAnchorFit.Settings { Width = pixels, Height = pixels, Budget = 3,
                AutoDiskBudget = false, ProtectCoverage = true };
            var order = new[] { 0, 2, 1 };
            var shorter = QuestAnchorFit.BuildLevels(data, 3, order, order, settings, new[] { 2 });
            var longer = QuestAnchorFit.BuildLevels(data, 3, order, order, settings, new[] { 2, 1 });
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, shorter[0].SpatialIds);
            CollectionAssert.AreEqual(new[] { 0, 2 }, shorter[1].SpatialIds);
            CollectionAssert.AreEqual(shorter[1].SpatialIds, longer[1].SpatialIds,
                "Adding smaller lists must not change earlier selections.");
        }

        [Test]
        public void MultipleLevelsFitWithOneCoverageMapAndRejectTooLittleMemory()
        {
            byte[] data = ThreeContributors((1.9f, .45f, .4f, .95f), (0, .1f, .3f, .95f),
                (1.9f, .18f, 1, .95f));
            var settings = new QuestAnchorFit.Settings { Width = 255, Height = 257, Budget = 3,
                MaxScratchMiB = 3, AutoDiskBudget = false, ProtectCoverage = true };
            var order = new[] { 0, 2, 1 };
            var levels = QuestAnchorFit.BuildLevels(data, 3, order, order, settings, new[] { 2, 1 });
            Assert.AreEqual(3, levels.Length);
            Assert.That(levels[0].EstimatedScratchBytes, Is.InRange(2L * 1048576, 3L * 1048576));
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, levels[0].SpatialIds);
            CollectionAssert.AreEqual(new[] { 0, 2 }, levels[1].SpatialIds);
            CollectionAssert.IsSubsetOf(levels[2].SpatialIds, levels[1].SpatialIds);
            settings.MaxScratchMiB = 2;
            Assert.Throws<InvalidOperationException>(() =>
                QuestAnchorFit.BuildLevels(data, 3, order, order, settings, new[] { 2, 1 }));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void MoreLevelsKeepIndependentResultsAndOnlyGrowByOutputSize(bool protect)
        {
            var plan = Inputs();
            plan.Settings.ProtectCoverage = protect;
            var pair = QuestDetailViewBaker.Export(package, new[] { plan }, false,
                lowerBudgets: new[] { 500 });
            var all = QuestDetailViewBaker.Export(package, new[] { plan }, true,
                lowerBudgets: new[] { 500, 301, 257, 117, 67, 25 });
            Assert.AreEqual(7, all.Length);
            CollectionAssert.AreEqual(pair[0].SpatialIds, all[0].SpatialIds);
            CollectionAssert.AreEqual(pair[1].SpatialIds, all[1].SpatialIds);
            long extra = all[0].EstimatedScratchBytes - pair[0].EstimatedScratchBytes;
            Assert.That(extra, Is.InRange(4L * (301 + 257 + 117 + 67 + 25), 32768L));
            for (int i = 1; i < all.Length; ++i)
            {
                var parent = all[i - 1];
                var child = all[i];
                Assert.AreNotSame(parent.SpatialIds, child.SpatialIds);
                Assert.AreEqual(parent.Count, child.ParentCount);
                Assert.LessOrEqual(child.Count, child.RequestedBudget);
                CollectionAssert.IsSubsetOf(child.SpatialIds, parent.SpatialIds);
                Assert.LessOrEqual(child.EstimatedDiskPixels, child.EffectiveDiskBudget + .001);
            }
        }

        [Test]
        public void ChildRankingIsCancelableAndDoesNotMutateTheInput()
        {
            byte[] data = TwoContributors();
            var before = (byte[])data.Clone();
            var settings = new QuestAnchorFit.Settings { Width = 128, Height = 128, Budget = 2,
                AutoDiskBudget = false };
            var order = new[] { 0, 1 };
            using var stop = new CancellationTokenSource();
            Assert.Catch<OperationCanceledException>(() =>
                QuestAnchorFit.BuildLevels(data, 2, order, order, settings, new[] { 1 },
                    (label, value) => { if (label.Contains("lower level contrast")) stop.Cancel(); }, stop.Token));
            CollectionAssert.AreEqual(before, data);
            CollectionAssert.AreEqual(new[] { 0, 1 }, order);
            Assert.AreEqual(2, settings.Budget);
        }

        [Test]
        public void InvalidLevelRequestsDoNotWriteAnOutput()
        {
            foreach (int[] limits in new[] {
                new[] { 0 }, new[] { -1 }, new[] { 720 }, new[] { 500, 500 }, new[] { 400, 500 }
            })
                Assert.Throws<ArgumentException>(() =>
                    QuestDetailViewBaker.Export(package, new[] { Inputs() }, false, lowerBudgets: limits));
            Assert.Throws<ArgumentException>(() =>
                QuestDetailViewBaker.Export(package, new[] { Inputs(), Inputs(.1f) }, false,
                    lowerBudgets: Enumerable.Range(1, 16).Reverse().ToArray()));
            Assert.IsFalse(File.Exists(output));
        }

        [TestCase(4)]
        [TestCase(16)]
        [TestCase(64)]
        public void CulledSiblingsDoNotTrapLargeProxiesAtTheImageEdge(int stride)
        {
            // One cell with four siblings. Equal distances keep all ties in
            // spatial order. Some children have no surviving nominal parent.
            int n = 4 * stride;
            int first = n + (stride == 4 ? 0 : stride == 16 ? 16 : 80);
            var data = new byte[32 * (n + n / 4 + (n + 15) / 16 + (n + 63) / 64)];
            var values = MemoryMarshal.Cast<byte, float>(data.AsSpan());
            var bits = MemoryMarshal.Cast<byte, ushort>(data.AsSpan());
            for (int i = 0; i < data.Length / 32; ++i)
            {
                values[8 * i + 2] = 3;
                bits[16 * i + 6] = (ushort)(i < n ? 0x3c00 : 0x3800);
                bits[16 * i + 7] = bits[16 * i + 8] = bits[16 * i + 9] = 0x3800;
                bits[16 * i + 10] = bits[16 * i + 12] = 0x3000;
                bits[16 * i + 14] = 0xb000;
            }
            var options = new QuestAnchorFit.Settings
            {
                Width = 64, Height = 64, Budget = n, AutoDiskBudget = false, ProtectCoverage = false
            };
            for (int mask = 1; mask <= 15; ++mask)
            {
                int[] parents = Enumerable.Range(first, 4).Where((p, i) => (mask & (1 << i)) != 0).ToArray();
                int[] visible = Enumerable.Range(0, n).Where(j => j % 3 != 0).ToArray();
                var result = QuestAnchorFit.Build(data, n, parents, visible, options);
                CollectionAssert.AreEqual(visible, result.SpatialIds);
                Assert.AreEqual(1, result.ExpandedBlocks);
                Assert.AreEqual(parents.Length, result.ExpandedGroups);
                var sparse = QuestAnchorFit.Build(data, n, parents, new[] { 0 }, options);
                CollectionAssert.AreEqual(parents, sparse.SpatialIds);
            }
        }

        [Test]
        public void DoesNotAcceptInvalidProjectionOrNonPackageInput()
        {
            Assert.Throws<ArgumentException>(() => Inputs(float.NaN));
            Assert.Throws<ArgumentException>(() => Inputs(yaw: float.PositiveInfinity));
            Assert.Throws<ArgumentException>(() => Inputs(cap: -10));
            Assert.Throws<ArgumentException>(() => QuestDetailViewBaker.Export(output, new[] { Inputs() }, false));
            Assert.Throws<ArgumentException>(() => QuestDetailViewBaker.Export(package, Array.Empty<Plan>(), false));
            Assert.IsFalse(File.Exists(output));
        }
    }
}
