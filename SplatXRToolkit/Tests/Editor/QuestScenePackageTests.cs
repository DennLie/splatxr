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

        private string Raw(int n)
        {
            string path = FileName("input.splat");
            using var writer = new BinaryWriter(File.Create(path));
            for (int i = 0; i < n; ++i)
            {
                writer.Write(1f + (n - 1 - i) % 97);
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
    }
}
