using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public sealed class QuestBrushBakerTests
    {
        string folder, source, destination;

        [SetUp]
        public void SetUp()
        {
            folder = Path.Combine(Path.GetTempPath(), "SplatXR-Brush-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            source = Path.Combine(folder, "Test.room.sxrq");
            destination = Path.ChangeExtension(source, ".sxrb");
        }

        [TearDown]
        public void TearDown()
        {
            foreach (string file in Directory.GetFiles(folder)) File.Delete(file);
            if (Directory.Exists(Portable))
            {
                File.Delete(PortableCopy(source));
                File.Delete(PortableCopy(destination));
                Directory.Delete(Portable);
            }
            Directory.Delete(folder);
        }

        // Exercise the real .splat importer, spatial permutation, X reflection and packing.
        void Prepare(int count = 600)
        {
            string path = Path.Combine(folder, "input.splat");
            using (var file = new BinaryWriter(File.Create(path)))
            {
                for (int i = 0; i < count; ++i)
                {
                    file.Write(1f + (i % 25) * .03f);
                    file.Write((i / 25) * .03f);
                    file.Write(4f);
                    file.Write(.041f);
                    file.Write(.009f);
                    file.Write(.002f);
                    file.Write(new byte[] { 221, (byte)(i % 100), 37, 235, 255, 128, 128, 128 });
                }
            }
            QuestSceneBaker.Bake(path, source, Quaternion.identity, 1, Vector3.zero, null, null);
        }

        string Portable => Path.Combine(folder, "Portable");
        string PortableCopy(string path) => Path.Combine(Portable, Path.GetFileName(path));

        [Test]
        public void SceneBakeCannotAdoptACompanionOwnedByAnotherImport()
        {
            Prepare();
            var other = Path.Combine(folder, "Owner.sxrq");
            var reserved = Path.Combine(folder, "owner.SXRB");
            File.WriteAllText(reserved, "keep");
            Assert.Throws<IOException>(() => QuestSceneBaker.Bake(Path.Combine(folder, "input.splat"),
                other, Quaternion.identity, 1, Vector3.zero, null, null));
            Assert.IsFalse(File.Exists(other));
            Assert.AreEqual("keep", File.ReadAllText(reserved));
            NoPartialFiles();
        }

        [Test]
        public void WindowReservesBrushFilesAndDirectories()
        {
            var dir = Path.Combine(folder, "TEST.ROOM (2).sxrb");
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.ChangeExtension(destination, ".SXRB"), "keep");
                string next = QuestSceneBakerWindow.AvailablePath(folder, "Test.room.splat");
                Assert.AreEqual("Test.room (3).sxrq", Path.GetFileName(next));
            }
            finally { Directory.Delete(dir); }
        }

        [Test]
        public void PortableFolderPreservesCheckedBrushBytesAndOriginalSceneIdentity()
        {
            Prepare();
            var info = QuestBrushBaker.Export(source, maxAnchors: 192, isolatedObject: true);
            var original = File.ReadAllBytes(destination);
            Assert.AreEqual(2, QuestSceneCompressor.Export(folder, Portable));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(PortableCopy(destination)));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(destination));
            var entries = QuestSceneCatalogEditor.Inspect(Portable, out var missing);
            Assert.IsEmpty(missing);
            Assert.AreEqual(1, entries.Length);
            Assert.AreEqual(info.SceneId, entries[0].SceneId);
            using var brush = File.OpenRead(PortableCopy(destination));
            Assert.AreEqual(info.Count, QuestBrushArchive.Read(brush, brush.Length,
                entries[0].SceneId, info.PayloadSha256, info.ArchiveSha256).Length);
        }

        [TestCase("case")]
        [TestCase("orphan")]
        [TestCase("wrongScene")]
        [TestCase("corrupt")]
        [TestCase("oversize")]
        public void PortableFolderRejectsInvalidBrushBeforePublishing(string problem)
        {
            Prepare();
            var info = QuestBrushBaker.Export(source);
            var bytes = File.ReadAllBytes(destination);
            File.Delete(destination);
            string file = destination;
            switch (problem)
            {
                case "case": file = Path.ChangeExtension(destination, ".SXRB"); break;
                case "orphan": file = Path.Combine(folder, "other.sxrb"); break;
                case "wrongScene": bytes[16] ^= 1; break;
                case "corrupt": bytes[bytes.Length - 1] ^= 7; break;
                case "oversize": Array.Resize(ref bytes, QuestBrushArchive.MaxStoredBytes + 1); break;
            }
            File.WriteAllBytes(file, bytes);
            Assert.Throws<InvalidDataException>(() => QuestSceneCompressor.Export(folder, Portable));
            Assert.IsEmpty(Directory.GetDirectories(folder));
            Assert.AreEqual(Hash(bytes), Hash(File.ReadAllBytes(file)));
            Assert.AreEqual(info.SceneId, QuestScenePackage.Read(new MemoryStream(File.ReadAllBytes(source))).ContentId);
        }

        [Test]
        public void CancellingTheBrushCopyLeavesNoPortableFolderOrStagingBytes()
        {
            Prepare();
            var info = QuestBrushBaker.Export(source);
            Assert.Throws<OperationCanceledException>(() =>
                QuestSceneCompressor.Export(folder, Portable, (name, i, count) => name.Contains(".sxrb")));
            Assert.IsEmpty(Directory.GetDirectories(folder));
            Assert.AreEqual(info.ArchiveSha256, Hash(File.ReadAllBytes(destination)));
        }

        static string Hash(byte[] bytes)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        void NoPartialFiles() => Assert.IsEmpty(Directory.GetFiles(folder, "*.part"));

        [TestCase(false)]
        [TestCase(true)]
        public void ExactOriginalPositionsAndIdenticalOutputWithAndWithoutCompression(bool isolated)
        {
            Prepare();
            var raw = File.ReadAllBytes(source);
            var scene = QuestScenePackage.Read(new MemoryStream(raw));
            var centers = new HashSet<Vector3>();
            for (int i = 0; i < scene.OriginalCount; ++i) centers.Add(scene.Records[i].Center);
            var info = QuestBrushBaker.Export(source, maxAnchors: 192, isolatedObject: isolated);
            Assert.AreEqual(destination, info.File);
            Assert.AreEqual(scene.ContentId, info.SceneId);
            Assert.AreEqual(192, info.Count);
            Assert.Greater(info.Ground, 0);
            Assert.Greater(info.Body, 0);
            Assert.Greater(info.Detail, 0);
            var bytes = File.ReadAllBytes(destination);
            Assert.AreEqual(bytes.Length, info.StoredBytes);
            Assert.AreEqual(Hash(bytes), info.ArchiveSha256);
            var rows = QuestBrushArchive.Read(new MemoryStream(bytes), bytes.Length, info.SceneId,
                info.PayloadSha256, info.ArchiveSha256, info.Count);
            Assert.AreEqual(info.Count, rows.Length);
            foreach (var row in rows)
            {
                Assert.IsTrue(centers.Remove(new Vector3(row.X, row.Y, row.Z)));
                Assert.Greater(row.Size, 0f);
                Assert.Greater((int)(row.Pigment >> 24), 0);
            }
            CollectionAssert.AreEqual(raw, File.ReadAllBytes(source));
            var portable = Path.Combine(folder, "Copy.sxrq");
            using (var output = File.Create(portable)) QuestSceneCompression.Write(new MemoryStream(raw), output);
            var again = QuestBrushBaker.Export(portable, maxAnchors: 192, isolatedObject: isolated);
            Assert.AreEqual(info.PayloadSha256, again.PayloadSha256);
            Assert.AreEqual(info.SceneId, again.SceneId);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(again.File));
            NoPartialFiles();
        }

        [Test]
        public void AOnePointSceneUsesItsOwnPrincipalDirectionAndPigment()
        {
            Prepare(1);
            var result = QuestBrushBaker.Export(source);
            Assert.AreEqual(1, result.Count);
            using var input = File.OpenRead(destination);
            var rows = QuestBrushArchive.Read(input, result.StoredBytes, result.SceneId,
                result.PayloadSha256, result.ArchiveSha256, 1);
            Assert.AreEqual(255, (int)(rows[0].Tangent & 255));
            Assert.AreEqual(221, (int)(rows[0].Pigment & 255));
            Assert.AreEqual(0, (int)(rows[0].Ground >> 24));
        }

        [Test]
        public void NeverReplaceExistingOrLateCaseVariantDestination()
        {
            Prepare();
            string other = Path.ChangeExtension(source, ".SXRB");
            Assert.Throws<IOException>(() => QuestBrushBaker.Export(source, (_, p) =>
            {
                if (p == 1f) File.WriteAllText(other, "keep");
            }));
            Assert.Throws<IOException>(() => QuestBrushBaker.Export(source));
            Assert.AreEqual("keep", File.ReadAllText(other));
            NoPartialFiles();
        }

        [Test]
        public void CancellationAndSourceDamageLeaveNoCompanion()
        {
            Prepare();
            using var stop = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() =>
                QuestBrushBaker.Export(source, (_, p) => { if (p >= .4f) stop.Cancel(); }, stop.Token));
            Assert.Throws<ArgumentOutOfRangeException>(() => QuestBrushBaker.Export(source, maxAnchors: 0));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                QuestBrushBaker.Export(source, maxAnchors: QuestBrushArchive.MaxAnchors + 1));
            byte[] corrupt = File.ReadAllBytes(source);
            corrupt[corrupt.Length - 1] ^= 1;
            File.WriteAllBytes(source, corrupt);
            Assert.Throws<InvalidDataException>(() => QuestBrushBaker.Export(source));
            Assert.IsFalse(File.Exists(destination));
            NoPartialFiles();
        }

        [Test]
        public void DifferentScenePayloadAndArchiveAreRejectedIndependently()
        {
            Prepare();
            var result = QuestBrushBaker.Export(source);
            byte[] data = File.ReadAllBytes(destination);
            string different = new string('0', 64);
            void Read(string scene, string payload, string archive)
            {
                using var input = new MemoryStream(data);
                QuestBrushSet.Read(input, data.Length, scene, payload, archive, result.Count, 32);
            }
            Assert.Throws<InvalidDataException>(() => Read(different, result.PayloadSha256, result.ArchiveSha256));
            Assert.Throws<InvalidDataException>(() => Read(result.SceneId, different, result.ArchiveSha256));
            Assert.Throws<InvalidDataException>(() => Read(result.SceneId, result.PayloadSha256, different));
            data[data.Length - 1] ^= 1;
            Assert.Throws<InvalidDataException>(() => Read(result.SceneId, result.PayloadSha256, result.ArchiveSha256));
        }
    }
}
