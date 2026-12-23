using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestSourcePlyTests
    {
        private const string Prefix = "ply\nformat binary_little_endian 1.0\n";
        private const string Columns = "x y z f_dc_0 f_dc_1 f_dc_2 scale_0 scale_1 scale_2 rot_0 rot_1 rot_2 rot_3 opacity";
        private static string Header(int count) => Prefix + $"element vertex {count}\nproperty float " +
            Columns.Replace(" ", "\nproperty float ") + "\n";

        private static MemoryStream Make(string header, Action<BinaryWriter> payload = null)
        {
            var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.ASCII, true))
            {
                writer.Write(Encoding.ASCII.GetBytes(header + "end_header\r\n"));
                payload?.Invoke(writer);
            }
            return stream; // Reader must start at zero even if called immediately after writing.
        }

        private static readonly Action<Vector3, Vector3, float, Vector3, Quaternion> Ignore =
            (p, rgb, a, scale, q) => { };

        [Test]
        public void ReadsShuffledPropertiesAcrossBatchesWithoutConsumingTrailingElements()
        {
            const int count = 1801;
            string header = Prefix + $"comment export\nobj_info GS\nelement vertex {count}\n" +
                "property uchar label\nproperty double z\nproperty float rot_2\nproperty int16 id\n" +
                "property float scale_1\nproperty uint extra\nproperty float f_dc_0\nproperty float y\n" +
                "property float32 x\nproperty float f_dc_2\nproperty float scale_0\nproperty float opacity\n" +
                "property float rot_3\nproperty float f_dc_1\nproperty float rot_0\nproperty float scale_2\n" +
                "property float rot_1\nelement face 1\nproperty list uchar int vertex_indices\n";
            using var data = Make(header.Replace("\n", "\r\n"), w =>
            {
                for (int i = 0; i < count; ++i)
                {
                    w.Write((byte)10); w.Write(-3.0); w.Write(3f); w.Write((short)12);
                    w.Write((float)Math.Log(2)); w.Write(8u); w.Write(-2f); w.Write(4f);
                    w.Write((float)i); w.Write(2f); w.Write(0f); w.Write(i == 0 ? -1000f : (float)Math.Log(3));
                    w.Write(4f); w.Write(0f); w.Write(0f); w.Write((float)Math.Log(.5)); w.Write(0f);
                }
                w.Write((byte)0);
            });
            using var stream = new ShortReads(data.ToArray());
            stream.Position = 17;
            int calls = 0, rows = 0;
            int result = QuestSourcePly.Read(stream, n => { ++calls; Assert.AreEqual(count, n); },
                (p, rgb, a, scale, q) =>
                {
                    Assert.AreEqual(1, calls);
                    Assert.AreEqual(new Vector3(rows, 4, -3), p);
                    Assert.AreEqual(rows == 0 ? 0f : .75f, a, 1e-6f);
                    if (rows++ != 0) return;
                    Assert.AreEqual(-.06418958f, rgb.x, 1e-6f);
                    Assert.AreEqual(.5f, rgb.y);
                    Assert.AreEqual(1.06418958f, rgb.z, 1e-6f);
                    Assert.AreEqual(new Vector3(1, 2, .5f), scale);
                    Assert.AreEqual(new Quaternion(0, .6f, .8f, 0), q);
                }, message => Assert.Fail(message));
            Assert.AreEqual(count, result);
            Assert.AreEqual(count, rows);
            Assert.AreEqual(0, stream.ReadByte());
            Assert.AreEqual(stream.Length, stream.Position);
        }

        private sealed class ShortReads : MemoryStream
        {
            public ShortReads(byte[] data) : base(data) { }
            public override int Read(byte[] buffer, int offset, int count) =>
                base.Read(buffer, offset, Math.Min(count, 97));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void PrioritizesLinearOpacityAndAggregatesBothWarnings(bool first)
        {
            string header = Header(3).Replace("property float opacity\n", first ?
                "property float opacity_linear\nproperty float opacity\n" :
                "property float opacity\nproperty float opacity_linear\n");
            for (int i = 0; i < 45; ++i) header += $"property float f_rest_{i}\n";
            using var stream = Make(header, w =>
            {
                foreach (float a in new[] { -.1f, .25f, 1.1f })
                {
                    for (int i = 0; i < 13; ++i) w.Write(i == 9 ? float.MaxValue : 0f);
                    w.Write(first ? a : 5f);
                    w.Write(first ? 5f : a);
                    for (int i = 0; i < 45; ++i) w.Write((float)i);
                }
            });
            var opacity = new float[3];
            int rows = 0, warnings = 0;
            Assert.AreEqual(3, QuestSourcePly.Read(stream, n => Assert.AreEqual(3, n), (p, rgb, a, s, q) =>
            {
                Assert.AreEqual(1f, q.w);
                opacity[rows++] = a;
            }, text =>
            {
                ++warnings;
                StringAssert.Contains("2 opacity_linear", text);
                StringAssert.Contains("spherical harmonics", text);
            }));
            Assert.AreEqual(1, warnings);
            CollectionAssert.AreEqual(new[] { 0f, .25f, 1f }, opacity);
        }

        [Test]
        public void RejectsUnsupportedOrIncompleteHeadersAndShortPayloadBeforeBegin()
        {
            string good = Header(1);
            foreach (string header in new[]
            {
                good.Replace("binary_little_endian", "ascii"), good.Replace("binary_little_endian", "binary_big_endian"),
                good.Replace("element vertex", "element chunk 1\nelement vertex"),
                good.Replace("element vertex 1", "element vertex 0"), good + "element vertex 2\n",
                good.Replace("float x", "uchar x"), good + "property float x\n",
                good + "property list uchar float normals\n", good + "property unknown extra\n",
                Header(int.MaxValue), Header(2)
            })
            {
                using var stream = Make(header, w => w.Write(new byte[56]));
                Assert.Throws<InvalidDataException>(() =>
                    QuestSourcePly.Read(stream, n => Assert.Fail("Unexpected allocation."), Ignore));
                Assert.IsTrue(stream.CanRead);
            }
            foreach (string name in Columns.Split(' '))
            {
                using var stream = Make(good.Replace($"property float {name}\n", ""), w => w.Write(new byte[56]));
                var error = Assert.Throws<InvalidDataException>(() =>
                    QuestSourcePly.Read(stream, n => Assert.Fail("Missing property."), Ignore));
                StringAssert.Contains(name, error.Message);
            }
        }

        [Test]
        public void InfiniteLogitsFromDecompressedPlyMapToExactAlphaEndpoints()
        {
            using var stream = Make(Header(3), w =>
            {
                foreach (float logit in new[] { float.NegativeInfinity, 0f, float.PositiveInfinity })
                {
                    for (int i = 0; i < 13; ++i) w.Write(i == 9 ? 1f : 0f);
                    w.Write(logit);
                }
            });
            var alpha = new float[3];
            int rows = 0;
            Assert.AreEqual(3, QuestSourcePly.Read(stream, n => Assert.AreEqual(3, n),
                (p, rgb, a, scale, q) => alpha[rows++] = a, text => Assert.Fail(text)));
            Assert.AreEqual(3, rows);
            CollectionAssert.AreEqual(new[] { 0f, .5f, 1f }, alpha);
        }

        [TestCase(float.NegativeInfinity)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NaN)]
        public void LinearOpacityMustRemainFinite(float value)
        {
            using var stream = Make(Header(1).Replace("opacity", "opacity_linear"), w =>
            {
                for (int i = 0; i < 13; ++i) w.Write(i == 9 ? 1f : 0f);
                w.Write(value);
            });
            Assert.Throws<InvalidDataException>(() => QuestSourcePly.Read(stream, n => Assert.AreEqual(1, n), Ignore));
        }

        [TestCase(0, float.NaN)]
        [TestCase(3, float.PositiveInfinity)]
        [TestCase(6, 1000f)]
        [TestCase(8, -1000f)]
        [TestCase(9, 0f)]
        [TestCase(12, float.NaN)]
        [TestCase(13, float.NaN)]
        public void RejectsInvalidValuesWithOneBasedRecordNumber(int field, float value)
        {
            using var stream = Make(Header(2), w =>
            {
                var row = new float[14];
                row[9] = 1f;
                foreach (float v in row) w.Write(v);
                row[field] = value;
                foreach (float v in row) w.Write(v);
            });
            int rows = 0;
            var error = Assert.Throws<InvalidDataException>(() =>
                QuestSourcePly.Read(stream, n => Assert.AreEqual(2, n), (p, rgb, a, s, q) => ++rows));
            Assert.AreEqual(1, rows);
            StringAssert.Contains("vertex 2", error.Message);
            Assert.IsTrue(stream.CanRead);
        }
    }
}
