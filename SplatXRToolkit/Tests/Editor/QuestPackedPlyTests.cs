using System;
using System.IO;
using System.Text;
using NUnit.Framework;

namespace SplatXR.Tests
{
    public class QuestPackedPlyTests
    {
        private const uint NearZero = (512u << 20) | (512u << 10) | 512u;
        private const string Prefix = "ply\r\nformat binary_little_endian 1.0\r\ncomment synthetic data\r\n";

        private static MemoryStream Fixture(bool color = true, int sh = 0, bool reversed = false,
            Func<string, string> changeHeader = null, float min = 2, float maxLog = 1, uint rotation = NearZero)
        {
            string[] bounds = ("min_y min_x min_z max_x max_y max_z min_scale_x min_scale_y min_scale_z " +
                               "max_scale_x max_scale_y max_scale_z" +
                               (color ? " min_r min_g min_b max_r max_g max_b" : "")).Split(' ');
            string chunks = "element chunk 2\nproperty float " + string.Join("\nproperty float ", bounds) + "\n";
            string vertices = "element vertex 257\nproperty uint32 packed_color\nproperty uint packed_scale\n" +
                              "property uint packed_position\nproperty uint packed_rotation\n";
            string header = Prefix + (reversed ? vertices + chunks : chunks + vertices);
            if (sh != 0)
            {
                header += "element sh 257\n";
                for (int i = sh - 1; i >= 0; --i) header += $"property uchar f_rest_{i}\n";
            }
            if (changeHeader != null) header = changeHeader(header);
            var file = new MemoryStream();
            using var w = new BinaryWriter(file, Encoding.ASCII, leaveOpen: true);
            w.Write(Encoding.ASCII.GetBytes(header + "end_header\n"));
            void WriteChunks()
            {
                for (int j = 0; j < 2; j++)
                {
                    float[] values = { -4, min + j, 1, 4 + j, 6, 9, -1, 0, 0, maxLog, 0, 2, -1, 0, 1, 2, 1, 3 };
                    for (int i = 0; i < bounds.Length; ++i) w.Write(values[i]);
                }
            }
            if (!reversed) WriteChunks();
            for (int i = 0; i < 257; i++)
            {
                w.Write(0xff800040u);
                w.Write(2047u << 21);
                w.Write((1023u << 11) | 2047u);
                w.Write(((uint)i % 4 << 30) | rotation);
            }
            if (reversed) WriteChunks();
            w.Write(new byte[257 * sh]);
            return file;
        }

        [TestCase(false, 0, false)]
        [TestCase(true, 9, false)]
        [TestCase(true, 24, true)]
        [TestCase(true, 45, false)]
        public void DecodesReorderedPropertiesTwoChunksAndAllRotationTags(bool color, int sh, bool reversed)
        {
            using var file = Fixture(color, sh, reversed);
            file.Position = 5;
            Assert.IsTrue(QuestPackedPly.IsPacked(file));
            Assert.AreEqual(5, file.Position);
            int calls = 0, count = 0, warnings = 0;
            int result = QuestPackedPly.Read(file, n => { calls++; Assert.AreEqual(257, n); }, (p, rgb, a, s, q) =>
            {
                if (count < 4 || count == 256)
                {
                    Assert.AreEqual(1, calls);
                    Assert.AreEqual(count == 256 ? 3f : 2f, p.x);
                    Assert.AreEqual(6f, p.y);
                    Assert.AreEqual(9f, p.z);
                    Assert.AreEqual(color ? 2f : 1f, rgb.x);
                    Assert.AreEqual(128 / 255f, rgb.y);
                    Assert.AreEqual(color ? 1f : 0f, rgb.z);
                    Assert.AreEqual(64 / 255f, a);
                    Assert.AreEqual((float)Math.E, s.x, 1e-6f);
                    Assert.AreEqual(1f, s.y);
                    Assert.AreEqual(1f, s.z);
                    Assert.Greater(new[] { q.w, q.x, q.y, q.z }[count % 4], .999f);
                }
                count++;
            }, message =>
            {
                warnings++;
                StringAssert.Contains("Skipped", message);
                StringAssert.Contains("(SH) bands", message);
            });
            Assert.AreEqual(sh == 0 ? 0 : 1, warnings);
            Assert.AreEqual(257, result);
            Assert.AreEqual(result, count);
            Assert.AreEqual(file.Length, file.Position);
        }

        [Test]
        public void PlainFloatPlyWithPackedIdIsNotPlayCanvas()
        {
            using var file = new MemoryStream();
            using var writer = new BinaryWriter(file, Encoding.ASCII, leaveOpen: true);
            string[] columns = ("x y z f_dc_0 f_dc_1 f_dc_2 opacity scale_0 scale_1 scale_2 " +
                                "rot_0 rot_1 rot_2 rot_3").Split(' ');
            writer.Write(Encoding.ASCII.GetBytes(Prefix + "element vertex 1\nproperty float " +
                         string.Join("\nproperty float ", columns) + "\nproperty uint packed_id\nend_header\n"));
            foreach (string column in columns) writer.Write(column == "rot_0" ? 1f : 0f);
            writer.Write(77u);
            file.Position = 9;
            Assert.IsFalse(QuestPackedPly.IsPacked(file));
            Assert.AreEqual(9, file.Position);
        }

        [Test]
        public void ProbeRestoresPositionAndSizeVetoPreventsEmission()
        {
            using var plain = new MemoryStream(Encoding.ASCII.GetBytes(Prefix + "element vertex 1\nproperty float x\nend_header\n"));
            plain.Position = 3;
            Assert.IsFalse(QuestPackedPly.IsPacked(plain));
            Assert.AreEqual(3, plain.Position);
            using var file = Fixture();
            Assert.Throws<OperationCanceledException>(() => QuestPackedPly.Read(file, n => throw new OperationCanceledException(),
                (p, rgb, a, s, q) => Assert.Fail()));
            Assert.IsTrue(file.CanRead);
        }

        [TestCase("binary_little_endian", "binary_big_endian", 0)]
        [TestCase("packed_color", "packed_rotation", 0)]
        [TestCase("uint packed_position", "float packed_position", 0)]
        [TestCase("min_x", "min_y", 0)]
        [TestCase("element chunk 2", "element chunk 1", 0)]
        [TestCase("vertex 257", "vertex 2147483648", 0)]
        [TestCase("sh 257", "sh 256", 0)]
        [TestCase("f_rest_8", "f_rest_9", 0)]
        [TestCase("f_rest_8", "f_rest_8", -1)]
        [TestCase("f_rest_8", "f_rest_8", 1)]
        public void InvalidHeaderOrPayloadLengthFailsBeforeBegin(string token, string replacement, int delta)
        {
            using var file = Fixture(sh: 9, changeHeader: header => header.Replace(token, replacement));
            file.SetLength(file.Length + delta);
            Assert.Throws<InvalidDataException>(() =>
                QuestPackedPly.Read(file, n => Assert.Fail(), (p, rgb, a, s, q) => Assert.Fail()));
            Assert.IsTrue(file.CanRead);
        }

        [TestCase(float.NaN, 1f, NearZero)]
        [TestCase(float.PositiveInfinity, 1f, NearZero)]
        [TestCase(9f, 1f, NearZero)]
        [TestCase(2f, 100f, NearZero)]
        [TestCase(2f, 1f, 0u)]
        public void InvalidBoundsOrRotationRejectBadRecord(float min, float maxLog, uint rotation)
        {
            using var file = Fixture(min: min, maxLog: maxLog, rotation: rotation);
            Assert.Throws<InvalidDataException>(() =>
                QuestPackedPly.Read(file, n => { }, (p, rgb, a, s, q) => Assert.Fail()));
        }
    }
}
