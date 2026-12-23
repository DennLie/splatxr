using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestRawSplatTests
    {
        private static byte[] Row() => new byte[]
        {
            0, 0, 32, 192,  0, 0, 160, 63,  0, 0, 0, 62, // -2.5, 1.25, 0.125
            0, 0, 0, 0,     0, 0, 0, 64,    0, 0, 0, 63, // 0, 2, 0.5
            17, 128, 255, 64, 151, 81, 198, 35
        };

        private static void Ignore(Vector3 p, Vector3 rgb, float alpha, Vector3 sigma, Quaternion q) { }

        [Test]
        public void ReadsLittleEndianFileCoordinatesAndNormalizesWxyz()
        {
            using var stream = new MemoryStream(Row()) { Position = 19 };
            int calls = 0;
            int count = QuestRawSplat.Read(stream, n =>
            {
                Assert.AreEqual(0, calls++);
                Assert.AreEqual(1, n);
            }, (p, rgb, a, sigma, q) =>
            {
                Assert.AreEqual(1, calls++);
                Assert.AreEqual(new Vector3(-2.5f, 1.25f, 0.125f), p);
                Assert.AreEqual(new Vector3(0, 2, 0.5f), sigma);
                Assert.AreEqual(new Vector3(17 / 255f, 128 / 255f, 1), rgb);
                Assert.AreEqual(64 / 255f, a);
                double norm = Math.Sqrt(23 * 23 + 47 * 47 + 70 * 70 + 93 * 93);
                Assert.AreEqual(-47 / norm, q.x, 1e-6);
                Assert.AreEqual(70 / norm, q.y, 1e-6);
                Assert.AreEqual(-93 / norm, q.z, 1e-6);
                Assert.AreEqual(23 / norm, q.w, 1e-6);
            });
            Assert.AreEqual(1, count);
            Assert.AreEqual(2, calls);
            Assert.AreEqual(32, stream.Position);
            Assert.IsTrue(stream.CanRead);
        }

        private sealed class ShortStream : MemoryStream
        {
            private readonly long length;
            public ShortStream(byte[] data, long length) : base(data) => this.length = length;
            public override long Length => length;
            public override int Read(byte[] data, int offset, int count) => base.Read(data, offset, Math.Min(count, 7));
        }

        [Test]
        public void PreservesOrderAndEndpointValuesAcrossShortReadsAndMultipleBuffers()
        {
            const int count = 4100;
            var data = new byte[count * 32];
            var row = Row();
            for (int i = 0; i < count; ++i)
            {
                row[24] = (byte)(i % 251);
                row[27] = (byte)(i % 2 == 0 ? 0 : 255);
                row[28] = (byte)(i % 2 == 0 ? 0 : 255);
                row[29] = row[30] = row[31] = 128;
                row.CopyTo(data, 32 * i);
            }
            int seen = 0, starts = 0;
            using var stream = new ShortStream(data, data.Length);
            int read = QuestRawSplat.Read(stream, n => { starts++; Assert.AreEqual(count, n); },
                (p, rgb, a, sigma, q) =>
                {
                    Assert.AreEqual((seen % 251) / 255f, rgb.x, "red at " + seen);
                    Assert.AreEqual((float)(seen % 2), a, "alpha at " + seen);
                    Assert.AreEqual(seen % 2 == 0 ? -1f : 1f, q.w, 1e-6, "rotation at " + seen);
                    ++seen;
                });
            Assert.AreEqual(1, starts);
            Assert.AreEqual(count, seen);
            Assert.AreEqual(count, read);
            Assert.AreEqual(data.Length, stream.Position);
        }

        private static void RejectBeforeBegin(byte[] data, long? length = null)
        {
            using var stream = new ShortStream(data, length ?? data.Length);
            Assert.Throws<InvalidDataException>(() => QuestRawSplat.Read(stream, n => Assert.Fail("Unexpected begin"), Ignore));
            Assert.IsTrue(stream.CanRead);
        }

        [Test]
        public void RejectsWrongLengthsAndLeavesThePolicyLimitToBegin()
        {
            foreach (int n in new[] { 0, 1, 31, 33, 63 }) RejectBeforeBegin(new byte[n]);
            RejectBeforeBegin(Row(), (int.MaxValue + 1L) * 32);
            using var stream = new ShortStream(Row(), (long)int.MaxValue * 32);
            Assert.Throws<OperationCanceledException>(() => QuestRawSplat.Read(stream, n =>
            {
                Assert.AreEqual(int.MaxValue, n);
                Assert.AreEqual(32, stream.Position);
                throw new OperationCanceledException();
            }, Ignore));
            Assert.IsTrue(stream.CanRead);
        }

        [Test]
        public void AcceptsThirtyTwoRawSplatsStartingAtTheOrigin()
        {
            var data = new byte[32 * 32];
            var row = Row();
            for (int i = 0; i < 32; ++i) row.CopyTo(data, 32 * i);
            Array.Clear(data, 0, 12);
            using var stream = new MemoryStream(data);
            int seen = 0;
            int read = QuestRawSplat.Read(stream, n => Assert.AreEqual(32, n), (p, rgb, a, sigma, q) =>
            {
                if (seen++ == 0) Assert.AreEqual(Vector3.zero, p);
            });
            Assert.AreEqual(32, seen);
            Assert.AreEqual(32, read);
        }

        [Test]
        public void RejectsPlyZipAndKsplatEvenWhenAligned()
        {
            foreach (string prefix in new[] { "ply\n", "ply\r\n", "\ufeffply\n", "PK\x03\x04", "PK\x05\x06",
                                               "PK\x07\x08", "PK\x01\x02", "KSPLAT", "ksplat" })
            {
                var data = Row();
                Encoding.UTF8.GetBytes(prefix).CopyTo(data, 0);
                RejectBeforeBegin(data);
            }
            // Version 0.1, one section containing eight uncompressed splats.
            var sectioned = new byte[4096 + 1024 + 8 * 44];
            sectioned[1] = sectioned[4] = sectioned[8] = 1;
            sectioned[12] = sectioned[16] = 8;
            RejectBeforeBegin(sectioned);
            sectioned[20] = 2;
            RejectBeforeBegin(sectioned);
            var old = new byte[1024 + 8 * 44];
            old[4] = 8;
            RejectBeforeBegin(old);
            var buckets = new byte[1024 + 2048 * 24 + 8 * 12];
            buckets[3] = 1;
            buckets[5] = 8;
            buckets[9] = 1;
            buckets[12] = 8;
            buckets[20] = 12;
            RejectBeforeBegin(buckets);
        }

        private static void RejectBadRecord(byte[] row)
        {
            var data = new byte[64];
            Row().CopyTo(data, 0);
            row.CopyTo(data, 32);
            int seen = 0;
            using var stream = new MemoryStream(data);
            Assert.Throws<InvalidDataException>(() => QuestRawSplat.Read(stream, n => Assert.AreEqual(2, n),
                (p, rgb, a, sigma, q) => ++seen));
            Assert.AreEqual(1, seen);
            Assert.IsTrue(stream.CanRead);
        }

        [Test]
        public void RejectsNonFiniteComponentsNegativeScalesAndMissingRotationsBeforeEmission()
        {
            foreach (int offset in new[] { 0, 4, 8, 12, 16, 20 })
            foreach (float f in new[] { float.NaN, float.NegativeInfinity, float.PositiveInfinity, -1f })
            {
                if (offset < 12 && f == -1f) continue;
                var data = Row();
                BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), BitConverter.SingleToInt32Bits(f));
                RejectBadRecord(data);
            }
            var zero = Row();
            zero[28] = zero[29] = zero[30] = zero[31] = 128;
            RejectBadRecord(zero);
            RejectBadRecord(new byte[32]);
        }

        [Test]
        public void DetectsTruncationOrGrowthAndPropagatesConsumerErrors()
        {
            using var shortBody = new ShortStream(Row(), 64);
            Assert.Throws<InvalidDataException>(() => QuestRawSplat.Read(shortBody, n => { }, Ignore));
            using var growing = new MemoryStream();
            growing.Write(Row(), 0, 32);
            Assert.Throws<InvalidDataException>(() => QuestRawSplat.Read(growing, n => { },
                (p, rgb, a, sigma, q) => growing.SetLength(64)));
            using var stream = new MemoryStream(Row());
            Assert.Throws<OperationCanceledException>(() => QuestRawSplat.Read(stream, n => { },
                (p, rgb, a, sigma, q) => throw new OperationCanceledException()));
            Assert.IsTrue(stream.CanRead);
        }
    }
}
