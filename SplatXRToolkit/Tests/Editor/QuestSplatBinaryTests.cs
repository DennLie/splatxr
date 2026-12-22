using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace SplatXR.Tests
{
    public class QuestSplatBinaryTests
    {
        private const string GuidText = "0123456789abcdefABCDEF0123456789";
        private static readonly Vector3[] Positions =
        {
            new Vector3(1f, -2f, BitConverter.Int32BitsToSingle(int.MinValue)), new Vector3(4, 5, 6)
        };
        private static readonly Vector3[] Colors = { new Vector3(7, 8, 9), new Vector3(10, 11, 12) };
        private static readonly float[] Opacities = { 0.125f, 0.75f };
        private static readonly Vector3[] CovA = { new Vector3(13, 14, 15), new Vector3(16, 17, 18) };
        private static readonly Vector3[] CovB = { new Vector3(19, 20, 21), new Vector3(22, 23, 1e-30f) };
        private string path;

        private static byte[] Encode(string guid = GuidText)
        {
            using var stream = new MemoryStream();
            QuestSplatBinary.Write(stream, guid, Positions, Colors, Opacities, CovA, CovB);
            Assert.IsTrue(stream.CanWrite);
            return stream.ToArray();
        }

        private TextAsset Import(byte[] bytes)
        {
            path = $"Assets/SplatXR-{Guid.NewGuid():N}.bytes";
            File.WriteAllBytes(path, bytes);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var file = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
            Assert.IsNotNull(file);
            return file;
        }

        [TearDown]
        public void RemoveFixture()
        {
            if (path != null) AssetDatabase.DeleteAsset(path);
            path = null;
        }

        [Test]
        public void WritesVersionOneLittleEndianHeaderAndContiguousColumns()
        {
            byte[] bytes = Encode();
            Assert.AreEqual(48 + 2 * 52, bytes.Length);
            using var reader = new BinaryReader(new MemoryStream(bytes));
            Assert.AreEqual("SXRQBIN\0", Encoding.ASCII.GetString(reader.ReadBytes(8)));
            Assert.AreEqual(1u, reader.ReadUInt32());
            Assert.AreEqual(2, reader.ReadInt32());
            Assert.AreEqual(GuidText, Encoding.ASCII.GetString(reader.ReadBytes(32)));
            float[] expected = { 1, -2, 0, 4, 5, 6, 7, 8, 9, 10, 11, 12, 0.125f, 0.75f,
                13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 1e-30f };
            foreach (float value in expected) Assert.AreEqual(value, reader.ReadSingle());
        }

        [TestCase(GuidText)]
        [TestCase("")]
        public void LoaderRoundTripPreservesAllColumnsAndSourceGuid(string guid)
        {
            byte[] bytes = Encode(guid);
            if (guid.Length == 0) CollectionAssert.AreEqual(new byte[32], new ArraySegment<byte>(bytes, 16, 32));
            var file = Import(bytes);
            Assert.IsTrue(QuestSplatBinary.IsBinary(file));
            Assert.AreEqual(guid.Length == 0 ? null : guid, QuestSplatBinary.SourceGuid(file));
            Assert.IsTrue(SplatCsvLoader.Load(file, out var positions, out var colors, out var opacities,
                out var covA, out var covB));
            CollectionAssert.AreEqual(Positions, positions);
            CollectionAssert.AreEqual(Colors, colors);
            CollectionAssert.AreEqual(Opacities, opacities);
            CollectionAssert.AreEqual(CovA, covA);
            CollectionAssert.AreEqual(CovB, covB);
            Assert.AreEqual(int.MinValue, BitConverter.SingleToInt32Bits(positions[0].z));
            Assert.AreEqual(BitConverter.SingleToInt32Bits(CovB[1].z), BitConverter.SingleToInt32Bits(covB[1].z));
        }

        [TestCase("header")]
        [TestCase("version")]
        [TestCase("count")]
        [TestCase("overflow")]
        [TestCase("guid")]
        [TestCase("truncated")]
        [TestCase("trailing")]
        public void InvalidBinaryIsRejectedBeforeReturningData(string fault)
        {
            var bytes = Encode();
            switch (fault)
            {
                case "header": Array.Resize(ref bytes, 8); break;
                case "version": bytes[8] = 2; break;
                case "count": bytes[12] = 0; break;
                case "overflow": bytes[15] = 0x40; break; // count * 52 wraps to the valid size in int32
                case "guid": bytes[16] = (byte)'x'; break;
                case "truncated": Array.Resize(ref bytes, bytes.Length - 1); break;
                case "trailing": Array.Resize(ref bytes, bytes.Length + 1); break;
            }
            var file = Import(bytes);
            Assert.IsTrue(QuestSplatBinary.IsBinary(file));
            Assert.IsNull(QuestSplatBinary.SourceGuid(file));
            LogAssert.Expect(LogType.Warning, new Regex(@"^\[SplatXR\] Invalid Quest splat binary"));
            Assert.IsFalse(SplatCsvLoader.Load(file, out var positions, out var colors, out var opacities,
                out var covA, out var covB));
            Assert.IsNull(positions);
            Assert.IsNull(colors);
            Assert.IsNull(opacities);
            Assert.IsNull(covA);
            Assert.IsNull(covB);
        }

        [Test]
        public void SimilarCsvHeaderStillUsesTextLoader()
        {
            var file = new TextAsset("SXRQBIN,columns\n1,2,3,0.5,4,5,6,7,8,9,10,11,12");
            try
            {
                Assert.IsFalse(QuestSplatBinary.IsBinary(file));
                Assert.IsNull(QuestSplatBinary.SourceGuid(file));
                Assert.IsTrue(SplatCsvLoader.Load(file, out var positions, out _, out _, out _, out _));
                CollectionAssert.AreEqual(new[] { new Vector3(1, 2, 3) }, positions);
            }
            finally { UnityEngine.Object.DestroyImmediate(file); }
        }

        [Test]
        public void InvalidInputLeavesDestinationUntouched()
        {
            using var stream = new MemoryStream();
            var empty = Array.Empty<Vector3>();
            Assert.Throws<ArgumentException>(() =>
                QuestSplatBinary.Write(stream, "bad", Positions, Colors, Opacities, CovA, CovB));
            Assert.Throws<ArgumentException>(() =>
                QuestSplatBinary.Write(stream, GuidText, Positions, Colors, new float[1], CovA, CovB));
            Assert.Throws<ArgumentException>(() =>
                QuestSplatBinary.Write(stream, GuidText, empty, empty, Array.Empty<float>(), empty, empty));
            Assert.AreEqual(0, stream.Length);
        }
    }
}
