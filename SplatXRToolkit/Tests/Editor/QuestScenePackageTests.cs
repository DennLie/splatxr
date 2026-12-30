using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestScenePackageTests
    {
        private string folder;
        private const string Header = "x,y,z,opacity,r,g,b,xx,xy,xz,yy,yz,zz\n";
        private const string Row = "1,2,3,1,1,0,0,1,0,0,4,0,9\n";

        [SetUp]
        public void SetUp()
        {
            folder = Path.Combine(Path.GetTempPath(), "SplatXR-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (string file in Directory.GetFiles(folder)) File.Delete(file);
            Directory.Delete(folder);
        }

        private string FileName(string name) => Path.Combine(folder, name);

        private string Raw(int n, float? firstX = null)
        {
            string path = FileName("input.splat");
            using var writer = new BinaryWriter(File.Create(path));
            for (int i = 0; i < n; ++i)
            {
                writer.Write(i == 0 && firstX.HasValue ? firstX.Value : 1f + (n - 1 - i) % 97);
                writer.Write(2f);
                writer.Write(3f);
                writer.Write(1f);
                writer.Write(2f);
                writer.Write(3f);
                writer.Write(new byte[] { 255, 0, 0, 255, 255, 128, 128, 128 });
            }
            return path;
        }

        private byte[] Export(string input, string name = "out.sxrq")
        {
            string path = FileName(name);
            QuestSceneBaker.Bake(input, path, Quaternion.identity, 1, Vector3.zero, null, null);
            return File.ReadAllBytes(path);
        }

        [Test]
        public void CompressedFolderExportsAllFilesAtomicallyAndNeverChangesSources()
        {
            string id = CatalogFiles();
            Export(Raw(8), "Another.sxrq");
            string target = FileName("Portable");
            string extra = FileName("notes.txt");
            File.WriteAllText(extra, "Notes");
            string[] names = { "gallery.sxrq", "gallery.sxrv", "gallery.sxrh", "Another.sxrq" };
            byte[][] source = Array.ConvertAll(names, n => File.ReadAllBytes(FileName(n)));
            try
            {
                var files = QuestSceneCompressor.Export(folder, target);
                Assert.AreEqual(4, files);
                Assert.AreEqual(4, Directory.GetFiles(target).Length);
                for (int i = 0; i < names.Length; ++i)
                {
                    string path = Path.Combine(target, names[i]);
                    Assert.AreEqual(0x43525853, BitConverter.ToInt32(File.ReadAllBytes(path), 0));
                    using var decoded = QuestSceneFiles.OpenFile(path);
                    using var output = new MemoryStream();
                    decoded.CopyTo(output);
                    CollectionAssert.AreEqual(source[i], output.ToArray());
                    CollectionAssert.AreEqual(source[i], File.ReadAllBytes(FileName(names[i])));
                }
                Assert.Throws<IOException>(() => QuestSceneCompressor.Export(folder, target));
                using var input = QuestSceneFiles.OpenFile(Path.Combine(target, "gallery.sxrq"));
                Assert.AreEqual(id, QuestScenePackage.Read(input).ContentId);
                Assert.AreEqual("Notes", File.ReadAllText(extra));
            }
            finally
            {
                if (Directory.Exists(target))
                {
                    foreach (string file in Directory.GetFiles(target)) File.Delete(file);
                    Directory.Delete(target);
                }
            }
        }

        [Test]
        public void CompressedFolderAbortsAndRemovesOnlyItsOwnTemporaryFiles()
        {
            CatalogFiles();
            string target = FileName("Portable");
            Assert.Throws<OperationCanceledException>(() =>
                QuestSceneCompressor.Export(folder, target, (name, i, count) => i == 1));
            Assert.IsEmpty(Directory.GetDirectories(folder));
            string colors = FileName("gallery.sxrh");
            var bytes = File.ReadAllBytes(colors);
            bytes[bytes.Length - 1] ^= 128;
            File.WriteAllBytes(colors, bytes);
            Assert.Throws<InvalidDataException>(() => QuestSceneCompressor.Export(folder, target));
            Assert.IsEmpty(Directory.GetDirectories(folder));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(colors));
            File.Delete(colors);
            File.Move(FileName("gallery.sxrv"), FileName("orphan.sxrv"));
            Assert.Throws<InvalidDataException>(() => QuestSceneCompressor.Export(folder, target));
            Assert.IsEmpty(Directory.GetDirectories(folder));
            Assert.IsTrue(File.Exists(FileName("orphan.sxrv")));
        }

        [TestCase(4)]
        [TestCase(8)]
        [TestCase(12)]
        [TestCase(16)]
        [TestCase(32)]
        public void PlaneReorderingMatchesLayoutAndLeavesUnusedBufferBytesAlone(int width)
        {
            // Derive the reference independently. A round trip alone could
            // hide two matching errors or a changed on-disk lane order.
            int full = (1 << 20) / width;
            foreach (int rows in new[] { 1, 3, 4, 5, 7, 8, 9, 15, 16, 17, 127, 128, 129,
                8191, 8192, full - 1, full })
            {
                int count = rows * width;
                var records = new byte[count + 37];
                var planes = new byte[count + 37];
                var actual = new byte[count + 37];
                var random = new System.Random(width * 65537 + rows);
                random.NextBytes(records);
                random.NextBytes(planes);
                var encoded = (byte[])planes.Clone();
                for (int row = 0; row < rows; ++row)
                    for (int lane = 0; lane < width; ++lane)
                        planes[lane * rows + row] = records[row * width + lane];
                QuestSceneCompression.Shuffle(records, encoded, count, width, false);
                Assert.IsTrue(encoded.AsSpan().SequenceEqual(planes), $"encode rows={rows}");
                random.NextBytes(actual);
                Array.Copy(records, count, actual, count, 37);
                QuestSceneCompression.Shuffle(actual, encoded, count, width, true);
                Assert.IsTrue(actual.AsSpan().SequenceEqual(records), $"decode rows={rows}");
                Assert.IsTrue(encoded.AsSpan().SequenceEqual(planes), $"mutated input rows={rows}");
            }
        }

        private static byte[] Compressed(byte[] raw)
        {
            using var source = new MemoryStream(raw);
            using var output = new MemoryStream();
            QuestSceneCompression.Write(source, output);
            Assert.AreEqual(source.Length, source.Position);
            return output.ToArray();
        }

        [Test]
        public void CompressedPackageStreamsAcrossBoundariesWithoutSeeking()
        {
            var raw = Export(Raw(33500));
            var compact = Compressed(raw);
            Assert.Less(compact.Length, raw.Length);
            foreach (var bytes in new[] { raw, compact })
            {
                using var source = new MemoryStream();
                source.WriteByte(42);
                source.Write(bytes, 0, bytes.Length);
                source.WriteByte(21);
                source.Position = 1;
                using (var stream = QuestSceneCompression.OpenRead(source, bytes.Length, raw.Length, true))
                {
                    Assert.IsFalse(stream.CanSeek);
                    Assert.AreEqual(raw.Length, stream.Length);
                    Assert.Zero(stream.Position);
                    using var output = new MemoryStream();
                    stream.CopyTo(output, 65539);
                    Assert.AreEqual(stream.Length, stream.Position);
                    Assert.AreEqual(-1, stream.ReadByte());
                    Assert.IsTrue(raw.AsSpan().SequenceEqual(output.ToArray()));
                }
                Assert.AreEqual(21, source.ReadByte());
            }
            using var decoded = QuestSceneCompression.OpenRead(new MemoryStream(compact), compact.Length, raw.Length);
            Assert.AreEqual(33500, QuestScenePackage.Read(decoded).OriginalCount);
        }

        [Test]
        public void CompressedPackageRejectsDamagedPayloadTruncationExcessAndCancellation()
        {
            var raw = Export(Raw(503));
            var compact = Compressed(raw);
            void Read(byte[] data, long limit)
            {
                using var decoded = QuestSceneCompression.OpenRead(new MemoryStream(data), data.Length, limit);
                decoded.CopyTo(Stream.Null);
            }
            Assert.Throws<InvalidDataException>(() => Read(compact, raw.Length - 1));
            foreach (int i in new[] { 0, 4, 8, 16, 24, 49, 100, compact.Length / 2, compact.Length - 1 })
            {
                var broken = (byte[])compact.Clone();
                broken[i] ^= 128;
                Assert.Throws<InvalidDataException>(() => Read(broken, raw.Length));
            }
            var plus = (byte[])compact.Clone();
            Array.Resize(ref plus, compact.Length + 1);
            Assert.Throws<InvalidDataException>(() => Read(plus, raw.Length));
            Array.Resize(ref plus, compact.Length - 1);
            Assert.Throws<InvalidDataException>(() => Read(plus, raw.Length));
            raw[raw.Length - 1] ^= 1;
            Assert.Throws<InvalidDataException>(() => Compressed(raw));
            using var cancel = new CancellationTokenSource();
            using var stream = QuestSceneCompression.OpenRead(new MemoryStream(compact),
                compact.Length, raw.Length, cancellation: cancel.Token);
            Assert.GreaterOrEqual(stream.ReadByte(), 0);
            cancel.Cancel();
            Assert.Throws<OperationCanceledException>(() => stream.CopyTo(Stream.Null));
            Assert.Throws<OperationCanceledException>(() => QuestSceneCompression.Write(
                new MemoryStream(raw), Stream.Null, cancel.Token));
        }

        [Test]
        public void CompressedCatalogPreservesEachUnpackedPayloadIdentity()
        {
            string id = CatalogFiles();
            string views = CatalogId(FileName("gallery.sxrv"));
            string colors = CatalogId(FileName("gallery.sxrh"));
            foreach (string ext in new[] { ".sxrq", ".sxrv", ".sxrh" })
            {
                string file = FileName("gallery" + ext);
                File.WriteAllBytes(file, Compressed(File.ReadAllBytes(file)));
            }
            var catalog = ScriptableObject.CreateInstance<QuestSceneCatalog>();
            try
            {
                QuestSceneCatalogEditor.Rebuild(catalog, folder);
                Assert.AreEqual(1, catalog.Count);
                Assert.AreEqual(id, catalog[0].SceneId);
                Assert.AreEqual(views, catalog[0].ViewId);
                Assert.AreEqual(colors, catalog[0].ColorId);
                string broken = FileName("gallery.sxrv");
                byte[] damaged = File.ReadAllBytes(broken);
                damaged[damaged.Length - 1] ^= 1;
                File.WriteAllBytes(broken, damaged);
                Assert.Throws<InvalidDataException>(() => QuestSceneCatalogEditor.Rebuild(catalog, folder));
                Assert.AreEqual(views, catalog[0].ViewId);
            }
            finally { UnityEngine.Object.DestroyImmediate(catalog); }
        }

        [Test]
        public void BalancedPackagePreservesGeometryColorsAndSourceIds()
        {
            var input = Raw(768);
            var legacy = Export(input);
            var alternate = FileName("balanced.sxrq");
            QuestSceneBaker.Bake(input, alternate, Quaternion.identity, 1, Vector3.zero, null, null,
                balanceCellSize: true);
            var bytes = File.ReadAllBytes(alternate);
            Assert.AreEqual(legacy.Length, bytes.Length);
            var previous = QuestScenePackage.Read(new MemoryStream(legacy));
            var current = QuestScenePackage.Read(new MemoryStream(bytes));
            Assert.AreNotEqual(previous.ContentId, current.ContentId);
            CollectionAssert.AreEqual(previous.SourceIds, current.SourceIds);
            CollectionAssert.AreEqual(previous.Records, current.Records);
            CollectionAssert.AreEqual(previous.Centers, current.Centers);
            int first = 32 + 4 * current.OriginalCount;
            int last = first + 12 * 3;
            Assert.IsTrue(legacy.AsSpan(0, first).SequenceEqual(bytes.AsSpan(0, first)));
            Assert.IsTrue(legacy.AsSpan(last, bytes.Length - last - 32)
                .SequenceEqual(bytes.AsSpan(last, bytes.Length - last - 32)));
        }

        private sealed class ShortReads : MemoryStream
        {
            public ShortReads(byte[] bytes) : base(bytes) { }
            public long BytesRead { get; private set; }
            public override int Read(byte[] data, int offset, int count)
            {
                int n = base.Read(data, offset, Math.Min(count, 97));
                BytesRead += n;
                return n;
            }
        }

        [Test]
        public void ExpectedPayloadRequiresTheRightSceneInOnePass()
        {
            var bytes = Export(Raw(257));
            using var sha = SHA256.Create();
            string id = BitConverter.ToString(sha.ComputeHash(bytes, 0, bytes.Length - 32)).Replace("-", "").ToLowerInvariant();
            using var input = new ShortReads(bytes);
            Assert.AreEqual(id, QuestScenePackage.Read(input, expectedId: id).ContentId);
            Assert.AreEqual(input.Length, input.BytesRead);
            string whole = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            Assert.Throws<InvalidDataException>(() => QuestScenePackage.Read(new MemoryStream(bytes), expectedId: whole));
            bytes[bytes.Length - 1] ^= 1;
            Assert.Throws<InvalidDataException>(() => QuestScenePackage.Read(new MemoryStream(bytes), expectedId: id));
        }

        [TestCase(1)]
        [TestCase(255)]
        [TestCase(256)]
        [TestCase(257)]
        [TestCase(16512)]
        public void PreparedRecordsKeepEveryOriginalAndItsSourceIndex(int count)
        {
            string src = Raw(count);
            var expected = QuestSceneBaker.Decode(src, Quaternion.identity, 1, Vector3.zero);
            byte[] bytes = Export(src);
            Assert.AreEqual(QuestScenePackage.ByteLength(count), bytes.LongLength);
            using var input = new ShortReads(bytes);
            var scene = Task.Run(() => QuestScenePackage.Read(input)).GetAwaiter().GetResult();
            Assert.AreEqual(count, scene.OriginalCount);
            Assert.AreEqual(QuestScenePackage.RecordCount(count), scene.Records.Length);
            Assert.AreEqual(input.Length, input.Position);
            var used = new bool[count];
            for (int i = 0; i < count; ++i)
            {
                int id = scene.SourceIds[i];
                Assert.IsFalse(used[id]);
                used[id] = true;
                var packed = new QuestPackedSplatData(expected[id]);
                Assert.AreEqual(packed, scene.Records[i]);
                Assert.AreEqual(packed.Center, scene.Centers[i]);
                Assert.AreEqual(-(1f + (count - 1 - id) % 97), packed.Center.x);
            }
        }

        [Test]
        public void BinaryCsvAndRawShareTheSameAxesCovariancesAndGpuOutput()
        {
            string csv = FileName("in.csv"), binary = FileName("in.bytes");
            File.WriteAllText(csv, Header + Row);
            using (var stream = File.Create(binary))
                QuestSplatBinary.Write(stream, null, new[] { new Vector3(1, 2, 3) }, new[] { Vector3.right },
                    new[] { 1f }, new[] { Vector3.right }, new[] { new Vector3(4, 0, 9) });
            string raw = Raw(1);
            byte[] reference = Export(raw);
            CollectionAssert.AreEqual(reference, Export(csv, "csv.sxrq"));
            CollectionAssert.AreEqual(reference, Export(binary, "bin.sxrq"));
            foreach (string name in new[] { raw, csv, binary })
            {
                var s = QuestSceneBaker.Decode(name, Quaternion.AngleAxis(45, Vector3.forward), 2f, Vector3.right)[0];
                Assert.AreEqual(Math.Sqrt(2) - 1, s.CenterOpacity.x, 1e-5);
                Assert.AreEqual(3 * Math.Sqrt(2), s.CenterOpacity.y, 1e-5);
                Assert.AreEqual(6f, s.CenterOpacity.z, 1e-5);
                Assert.AreEqual(10f, s.CovA.x, 1e-5);
                Assert.AreEqual(6f, s.CovA.y, 1e-5); // R C R^T then reflect X
                Assert.AreEqual(10f, s.CovB.x, 1e-5);
                Assert.AreEqual(36f, s.CovB.z, 1e-5);
            }
        }

        [Test]
        public void FullDeterminantCatchesIndefiniteAndOutOfRangeInput()
        {
            string path = FileName("invalid.csv");
            foreach (string values in new[] { "1,.9,.9,1,-.9,1", "-1,0,0,1,0,1", "1,2,0,1,0,1" })
            {
                File.WriteAllText(path, Header + "1,2,3,1,1,0,0," + values + "\n");
                Assert.Throws<InvalidDataException>(() => Export(path));
            }
            Assert.Throws<ArgumentException>(() => QuestSceneBaker.Decode(path, Quaternion.identity, 0, Vector3.zero));
            Assert.Throws<ArgumentException>(() => QuestSceneBaker.Decode(path, default, 1, Vector3.zero));
            Assert.Throws<ArgumentException>(() => QuestSceneBaker.Decode(path, Quaternion.identity, 1, Vector3.positiveInfinity));
            Assert.AreEqual(1, Directory.GetFiles(folder).Length);
        }

        [Test]
        public void CancelledBakeAndExistingDestinationAreSafe()
        {
            string src = Raw(14), path = FileName("out.sxrq");
            Assert.Throws<OperationCanceledException>(() => QuestSceneBaker.Bake(src, path, Quaternion.identity,
                1, Vector3.zero, null, (_, progress) => { if (progress >= .8f) throw new OperationCanceledException(); }));
            Assert.AreEqual(1, Directory.GetFiles(folder).Length);
            File.WriteAllText(path, "keep");
            Assert.Throws<IOException>(() => Export(src));
            Assert.AreEqual("keep", File.ReadAllText(path));
        }

        [TestCase(1)]
        [TestCase(12500)]
        [TestCase(50191)]
        public void StreamingTwoSlotsPreservesDataAcrossShortReadsAndReuse(int n)
        {
            byte[] bytes = Export(Raw(n));
            using var whole = new MemoryStream(bytes);
            var expected = QuestScenePackage.Read(whole);
            var feed = new QuestPackedFeed(2);
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token = stop.Token;
            var worker = Task.Run(() =>
            {
                using var input = new ShortReads(bytes);
                return QuestScenePackage.Read(input, token, expectedId: expected.ContentId, feed: feed);
            });
            var first = new QuestPackedSplatData[2][];
            int block = 0, target = 0;
            try
            {
                while (target < expected.Records.Length)
                {
                    if (worker.IsFaulted || worker.IsCanceled) worker.GetAwaiter().GetResult();
                    token.ThrowIfCancellationRequested();
                    if (!feed.TryGet(out var records, out int offset, out int count))
                    {
                        Thread.Sleep(1);
                        continue;
                    }
                    Assert.AreEqual(target, offset);
                    Assert.AreEqual(Math.Min(QuestPackedFeed.Block, expected.Records.Length - offset), count);
                    Assert.LessOrEqual(records.Length, QuestPackedFeed.Block);
                    if (block < 2) first[block] = records;
                    else Assert.AreSame(first[block & 1], records);
                    Assert.IsTrue(feed.TryGet(out var same, out int retry, out int length));
                    Assert.AreSame(records, same);
                    Assert.AreEqual(offset, retry);
                    Assert.AreEqual(count, length);
                    for (int j = 0; j < count; ++j)
                        if (!records[j].Equals(expected.Records[offset + j])) Assert.Fail($"Record {offset + j}");
                    ++block;
                    target += count;
                    feed.Release();
                }
                var actual = worker.GetAwaiter().GetResult();
                Assert.IsFalse(feed.TryGet(out _, out _, out _));
                Assert.AreEqual(expected.Records.Length, feed.Total);
                Assert.IsNull(actual.Records);
                Assert.AreSame(feed, actual.Feed);
                Assert.AreEqual(expected.ContentId, actual.ContentId);
                CollectionAssert.AreEqual(expected.Centers, actual.Centers);
                CollectionAssert.AreEqual(expected.SourceIds, actual.SourceIds);
                Assert.NotNull(actual.Selection);
            }
            finally { stop.Cancel(); }
        }

        [Test]
        public void StreamedReadCanBeCancelledWithTwoUnconsumedBlocks()
        {
            var feed = new QuestPackedFeed(2);
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var token = stop.Token;
            using var input = new MemoryStream(Export(Raw(25100)));
            var worker = Task.Run(() => QuestScenePackage.Read(input, token, feed: feed), token);
            try
            {
                Assert.IsTrue(SpinWait.SpinUntil(() => feed.TryGet(out _, out _, out _), 5000));
                Assert.Greater(feed.Total, QuestPackedFeed.Block * 2);
                Assert.IsFalse(worker.Wait(60));
            }
            finally { stop.Cancel(); }
            Assert.IsTrue(SpinWait.SpinUntil(() => worker.IsCompleted, 2000));
            Assert.Catch<OperationCanceledException>(() => worker.GetAwaiter().GetResult());
        }

        [Test]
        public void StreamedDataStillRequiresValidRadiiWeightsAndDigest()
        {
            byte[] bytes = Export(Raw(2));
            const int first = 32 + 8 + 12;
            int radii = first + 32 * QuestScenePackage.RecordCount(2);
            foreach (int offset in new[] { first, first + 12, radii, bytes.Length - 36, bytes.Length - 32 })
            {
                var copy = (byte[])bytes.Clone();
                if (offset == bytes.Length - 32) copy[offset] ^= 1;
                else
                {
                    BitConverter.GetBytes(float.NaN).CopyTo(copy, offset);
                    using var sha = SHA256.Create();
                    sha.ComputeHash(copy, 0, copy.Length - 32).CopyTo(copy, copy.Length - 32);
                }
                var feed = new QuestPackedFeed();
                Assert.Throws<InvalidDataException>(() =>
                    QuestScenePackage.Read(new MemoryStream(copy), feed: feed), $"byte {offset}");
                Assert.AreEqual(offset >= radii, feed.TryGet(out _, out _, out _));
            }
        }

        [Test]
        public void RejectsIncompleteChangedOrUnsupportedPackage()
        {
            byte[] bytes = Export(Raw(257));
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() => QuestScenePackage.Read(new MemoryStream(bytes), cts.Token));
            Assert.Throws<InvalidDataException>(() => QuestScenePackage.Read(new MemoryStream(bytes), recordLimit: 257));
            Assert.Throws<InvalidDataException>(() => QuestScenePackage.Read(new MemoryStream(bytes, 0, bytes.Length - 1)));
            Assert.Throws<EndOfStreamException>(() => QuestScenePackage.Read(new MemoryStream(new byte[15])));
            foreach (int i in new[] { 0, 8, 12, 16, 20, 24, 28, 2000, bytes.Length - 32 })
            {
                bytes[i] ^= 1;
                Assert.Throws<InvalidDataException>(() => QuestScenePackage.Read(new MemoryStream(bytes)), "byte " + i);
                bytes[i] ^= 1;
            }
            Assert.Throws<InvalidDataException>(() => QuestScenePackage.RecordCount(int.MaxValue));
            Assert.Throws<InvalidDataException>(() => QuestScenePackage.RecordCount(0));
        }

        [Test]
        public void InvalidPayloadIsRejectedEvenWithMatchingDigest()
        {
            byte[] bytes = Export(Raw(2));
            const int first = 32 + 8 + 12;
            int radii = first + 32 * QuestScenePackage.RecordCount(2);
            foreach (int offset in new[] { 36, 40, first, first + 12, first + 20, radii, bytes.Length - 36 })
            {
                byte[] copy = (byte[])bytes.Clone();
                if (offset == 36) Array.Copy(copy, 32, copy, 36, 4);
                else Array.Copy(BitConverter.GetBytes(float.NaN), 0, copy, offset, 4);
                using var sha = SHA256.Create();
                sha.ComputeHash(copy, 0, copy.Length - 32).CopyTo(copy, copy.Length - 32);
                Assert.Throws<InvalidDataException>(() => QuestScenePackage.Read(new MemoryStream(copy)), "byte " + offset);
            }
        }

        private static string CatalogId(string file)
        {
            byte[] data = File.ReadAllBytes(file);
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(data, 0, data.Length - 32)).Replace("-", "").ToLowerInvariant();
        }

        private string CatalogFiles()
        {
            Export(Raw(2), "gallery.sxrq");
            string id = CatalogId(FileName("gallery.sxrq"));
            var view = new QuestDetailView(Vector3.zero, Quaternion.identity, 85, 129, 129, .064f,
                .01f, 1300, .11f, 6, 1000, 2, new[] { 1 });
            using (var file = File.Create(FileName("gallery.sxrv")))
                new QuestDetailViews(id, 2, new[] { view }).Write(file);
            var data = new QuestSplatHarmonics.Block[4];
            for (int i = 1; i < 4; ++i)
            {
                data[i].X = data[i].Y = data[i].Z = 0x80808080;
                data[i].W = 0x7b808080;
            }
            using (var file = File.Create(FileName("gallery.sxrh")))
                QuestSplatHarmonics.Write(file, id, 2, 1, new float[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 }, data);
            return id;
        }

        [Test]
        public void CatalogKeepsOrdinalFileNamesAndAllThreePayloadIdsAfterSerialization()
        {
            string id = CatalogFiles();
            Export(Raw(3), "Atrium (2).sxrq");
            File.WriteAllText(FileName("notes.txt"), "not part of the catalog");
            var catalog = ScriptableObject.CreateInstance<QuestSceneCatalog>();
            QuestSceneCatalog copy = null;
            try
            {
                QuestSceneCatalogEditor.Rebuild(catalog, folder);
                copy = UnityEngine.Object.Instantiate(catalog);
                Assert.AreEqual(2, copy.Count);
                var a = copy[0];
                Assert.AreEqual("Atrium (2).sxrq", a.FileName);
                Assert.AreEqual(3, a.OriginalCount);
                Assert.IsFalse(a.HasViews || a.HasColors);
                Assert.IsNull(a.ViewId);
                Assert.IsNull(a.ColorId);
                var b = copy[1];
                Assert.AreEqual("gallery.sxrq", b.FileName);
                Assert.AreEqual(2, b.OriginalCount);
                Assert.IsTrue(b.HasViews && b.HasColors);
                Assert.AreEqual(id, b.SceneId);
                Assert.AreEqual(CatalogId(FileName("gallery.sxrv")), b.ViewId);
                Assert.AreEqual(CatalogId(FileName("gallery.sxrh")), b.ColorId);
                Assert.IsFalse(JsonUtility.ToJson(copy).Contains(folder));
                Assert.AreEqual("not part of the catalog", File.ReadAllText(FileName("notes.txt")));
            }
            finally
            {
                if (copy) UnityEngine.Object.DestroyImmediate(copy);
                UnityEngine.Object.DestroyImmediate(catalog);
            }
        }

        [TestCase("sxrq")]
        [TestCase("sxrv")]
        [TestCase("sxrh")]
        public void CatalogRejectsDamagedPayloadsAndKeepsTheOldList(string ext)
        {
            string id = CatalogFiles();
            var catalog = ScriptableObject.CreateInstance<QuestSceneCatalog>();
            try
            {
                QuestSceneCatalogEditor.Rebuild(catalog, folder);
                Export(Raw(3), "A.sxrq");
                string path = FileName("gallery." + ext);
                byte[] blob = File.ReadAllBytes(path);
                blob[blob.Length - 33] ^= 1;
                File.WriteAllBytes(path, blob);
                Assert.Throws<InvalidDataException>(() => QuestSceneCatalogEditor.Rebuild(catalog, folder));
                Assert.AreEqual(1, catalog.Count);
                Assert.AreEqual(id, catalog[0].SceneId);
                CollectionAssert.AreEqual(blob, File.ReadAllBytes(path));
            }
            finally { UnityEngine.Object.DestroyImmediate(catalog); }
        }

        [TestCase("sxrv")]
        [TestCase("sxrh")]
        public void CatalogRefusesIntactCompanionsFromAnotherScene(string ext)
        {
            CatalogFiles();
            // Write the alternate scene in one pass. No second exclusive open on the fresh file.
            string other = Raw(2, firstX: 2.25f);
            Export(other, "other.sxrq");
            File.Copy(FileName("gallery." + ext), FileName("other." + ext));
            var catalog = ScriptableObject.CreateInstance<QuestSceneCatalog>();
            try
            {
                Assert.Throws<InvalidDataException>(() => QuestSceneCatalogEditor.Rebuild(catalog, folder));
                Assert.AreEqual(0, catalog.Count);
            }
            finally { UnityEngine.Object.DestroyImmediate(catalog); }
        }

        [Test]
        public void CatalogRejectsAnEmptyFolderOrInterruptedBuildBeforeReplacingEntries()
        {
            var catalog = ScriptableObject.CreateInstance<QuestSceneCatalog>();
            try
            {
                Assert.Throws<InvalidDataException>(() => QuestSceneCatalogEditor.Rebuild(catalog, folder));
                Export(Raw(3), "A.sxrq");
                QuestSceneCatalogEditor.Rebuild(catalog, folder);
                Export(Raw(4), "B.sxrq");
                Assert.Throws<OperationCanceledException>(() =>
                    QuestSceneCatalogEditor.Rebuild(catalog, folder, (file, i, count) => i == 1));
                Assert.AreEqual(1, catalog.Count);
                Assert.AreEqual("A.sxrq", catalog[0].FileName);
            }
            finally { UnityEngine.Object.DestroyImmediate(catalog); }
        }

        [Test]
        public void CatalogAllowsCancelAfterReadingTheLastFile()
        {
            var catalog = ScriptableObject.CreateInstance<QuestSceneCatalog>();
            try
            {
                Export(Raw(3), "A.sxrq");
                QuestSceneCatalogEditor.Rebuild(catalog, folder);
                Export(Raw(4), "B.sxrq");
                Assert.Throws<OperationCanceledException>(() =>
                    QuestSceneCatalogEditor.Rebuild(catalog, folder, (file, i, count) => i == count));
                Assert.AreEqual(1, catalog.Count);
                Assert.AreEqual("A.sxrq", catalog[0].FileName);
            }
            finally { UnityEngine.Object.DestroyImmediate(catalog); }
        }

        [Test]
        public void CatalogWarnsAboutOrphansButAllowsIndependentScenesWithoutCompanions()
        {
            CatalogFiles();
            File.Move(FileName("gallery.sxrv"), FileName("gallery_1.sxrv"));
            var catalog = ScriptableObject.CreateInstance<QuestSceneCatalog>();
            try
            {
                var ignored = QuestSceneCatalogEditor.Rebuild(catalog, folder);
                CollectionAssert.AreEqual(new[] { "gallery_1.sxrv" }, ignored);
                Assert.AreEqual(1, catalog.Count);
                Assert.IsFalse(catalog[0].HasViews);
                Assert.IsTrue(catalog[0].HasColors);
                Assert.IsTrue(File.Exists(FileName("gallery_1.sxrv")));
            }
            finally { UnityEngine.Object.DestroyImmediate(catalog); }
        }

        [Test]
        public void CatalogRejectsCaseMismatchThatWouldFailOnTheDevice()
        {
            CatalogFiles();
            File.Move(FileName("gallery.sxrh"), FileName("temporary"));
            File.Move(FileName("temporary"), FileName("gallery.SXRH"));
            var catalog = ScriptableObject.CreateInstance<QuestSceneCatalog>();
            try
            {
                var e = Assert.Throws<InvalidDataException>(() => QuestSceneCatalogEditor.Rebuild(catalog, folder));
                StringAssert.Contains("gallery.SXRH", e.Message);
                Assert.AreEqual(0, catalog.Count);
            }
            finally { UnityEngine.Object.DestroyImmediate(catalog); }
        }
    }
}
