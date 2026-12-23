using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestSourceTableTests
    {
        private const string Header = "x,y,z,opacity,f_dc_0,f_dc_1,f_dc_2,cov6_0,cov6_1,cov6_2,cov6_3,cov6_4,cov6_5";
        private const string Row = "-1.25,+2,3e-1,.5,-2,3,7,8,-9,10,11,12,13";
        private const string GuidText = "0123456789abcdefABCDEF0123456789";

        private sealed class ShortReads : MemoryStream
        {
            public ShortReads(byte[] data) : base(data) { }
            public override int Read(byte[] data, int offset, int count) => base.Read(data, offset, Math.Min(count, 7));
        }

        [TestCase(Header, "")]
        [TestCase("x,y,z,opacity,f_dc_0,f_dc_1,f_dc_2,cov0,cov1,cov2,cov3,cov4,cov5", "\n")]
        [TestCase("X, y,z,opacity,r,g,b,xx,xy,xz,yy,yz,zz", "\r\n")]
        [SetCulture("de-DE")]
        public void CsvPreservesSourceValuesAcrossBufferBoundaries(string header, string ending)
        {
            var csv = new StringBuilder("prefix\uFEFF").Append(header);
            for (int i = 0; i < 2049; ++i) csv.Append("\r\n").Append(Row);
            using var stream = new ShortReads(Encoding.UTF8.GetBytes(csv.Append(ending).ToString()));
            stream.Position = 6;
            int begins = 0, rows = 0;
            int count = QuestSourceTable.ReadCsv(stream, n =>
            {
                ++begins;
                Assert.AreEqual(2049, n);
                Assert.AreEqual(0, rows);
            }, (p, rgb, alpha, a, b) =>
            {
                if (rows++ != 0) return;
                Assert.AreEqual(1, begins);
                Assert.AreEqual(new Vector3(-1.25f, 2, .3f), p);
                Assert.AreEqual(new Vector3(-2, 3, 7), rgb);
                Assert.AreEqual(.5f, alpha);
                Assert.AreEqual(new Vector3(8, -9, 10), a);
                Assert.AreEqual(new Vector3(11, 12, 13), b);
            });
            Assert.AreEqual(1, begins);
            Assert.AreEqual(2049, rows);
            Assert.AreEqual(rows, count);
            Assert.AreEqual(stream.Length, stream.Position);
        }

        [TestCase("")]
        [TestCase(Header + "\n")]
        [TestCase(Row + "\n" + Row)]
        [TestCase("y,x,z,opacity,r,g,b,xx,xy,xz,yy,yz,zz\n" + Row)]
        [TestCase(Header + "\n" + Row + ",")]
        [TestCase(Header + "\n" + Row + ",99")]
        [TestCase(Header + "\n" + Row + "\n\n" + Row)]
        [TestCase(Header + "\n" + Row + "\n1,2,3")]
        [TestCase(Header + "\n1,2,3,4,5,6,7,8,9,10,11, ,13")]
        [TestCase(Header + "\n" + Row + "\0")]
        public void InvalidCsvStructureFailsBeforeBegin(string csv)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
            Assert.Throws<InvalidDataException>(() => QuestSourceTable.ReadCsv(stream, n => Assert.Fail(),
                (p, rgb, alpha, a, b) => Assert.Fail()));
        }

        [Test]
        public void OverlongLineAndInvalidUtf8FailBeforeBegin()
        {
            InvalidCsvStructureFailsBeforeBegin(Header + "\n" + new string('1', 65536) + Row);
            byte[] data = Encoding.UTF8.GetBytes(Header + "\n" + Row);
            data[data.Length - 1] = 0xff;
            using var stream = new ShortReads(data);
            Assert.Throws<InvalidDataException>(() => QuestSourceTable.ReadCsv(stream, n => Assert.Fail(),
                (p, rgb, alpha, a, b) => Assert.Fail()));
        }

        [Test]
        public void RejectsBinaryBeyondTheWriterLimitWithoutAllocatingPayload()
        {
            var data = Binary(1, "");
            const int count = 42000000;
            BitConverter.GetBytes(count).CopyTo(data, 13);
            Assert.IsFalse(QuestSplatBinary.ReadHeader(data.AsSpan(1), 48L + 52L * count, out _));
        }

        [Test]
        public void BadNumericFieldFailsAtThePhysicalLine()
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Header + "\n" + Row + "\n" + Row + "bad\n" + Row));
            int received = 0;
            var error = Assert.Throws<InvalidDataException>(() => QuestSourceTable.ReadCsv(stream,
                n => Assert.AreEqual(3, n), (p, rgb, alpha, a, b) => ++received));
            StringAssert.Contains("line 3", error.Message);
            Assert.AreEqual(1, received);
        }

        private static byte[] Binary(int count, string guid)
        {
            var p = new Vector3[count];
            var rgb = new Vector3[count];
            var alpha = new float[count];
            var a = new Vector3[count];
            var b = new Vector3[count];
            for (int i = 0; i < count; ++i)
            {
                p[i] = new Vector3(-i, i + 2, BitConverter.Int32BitsToSingle(int.MinValue));
                rgb[i] = new Vector3(4, -5, i + 6);
                alpha[i] = i / 4096f;
                a[i] = new Vector3(7, -i, 9);
                b[i] = new Vector3(10, -11, i + 12);
            }
            using var stream = new MemoryStream();
            stream.WriteByte(42);
            QuestSplatBinary.Write(stream, guid, p, rgb, alpha, a, b);
            return stream.ToArray();
        }

        [TestCase(1, "")]
        [TestCase(2049, GuidText)]
        public void BinaryMatchesWriterWithPartialReadsAndUnevenTail(int count, string guid)
        {
            using var stream = new ShortReads(Binary(count, guid)) { Position = 1 };
            int begins = 0, received = 0;
            int result = QuestSourceTable.ReadBinary(stream, n =>
            {
                ++begins;
                Assert.AreEqual(count, n);
            }, (p, rgb, alpha, a, b) =>
            {
                int i = received++;
                if (i > 0 && i < count - 1 && i != 1023 && i != 1024) return;
                Assert.AreEqual(1, begins);
                Assert.AreEqual(new Vector3(-i, i + 2, 0), p);
                Assert.AreEqual(int.MinValue, BitConverter.SingleToInt32Bits(p.z));
                Assert.AreEqual(new Vector3(4, -5, i + 6), rgb);
                Assert.AreEqual(i / 4096f, alpha);
                Assert.AreEqual(new Vector3(7, -i, 9), a);
                Assert.AreEqual(new Vector3(10, -11, i + 12), b);
            });
            Assert.AreEqual(1, begins);
            Assert.AreEqual(count, result);
            Assert.AreEqual(count, received);
            Assert.AreEqual(stream.Length, stream.Position);
        }

        [TestCase("short")]
        [TestCase("magic")]
        [TestCase("version")]
        [TestCase("endian")]
        [TestCase("count")]
        [TestCase("overflow")]
        [TestCase("guid")]
        [TestCase("partialGuid")]
        [TestCase("truncated")]
        [TestCase("trailing")]
        public void BadBinaryFailsBeforeBegin(string problem)
        {
            byte[] data = Binary(2, GuidText);
            switch (problem)
            {
                case "short": Array.Resize(ref data, 16); break;
                case "magic": data[1] = 0; break;
                case "version": data[9] = 2; break;
                case "endian": Array.Reverse(data, 9, 4); break;
                case "count": data[13] = 0; break;
                case "overflow": data[16] = 0x40; break;
                case "guid": data[17] = (byte)'x'; break;
                case "partialGuid": data[17] = 0; break;
                case "truncated": Array.Resize(ref data, data.Length - 1); break;
                case "trailing": Array.Resize(ref data, data.Length + 1); break;
            }
            using var stream = new ShortReads(data) { Position = 1 };
            Assert.Throws<InvalidDataException>(() => QuestSourceTable.ReadBinary(stream, n => Assert.Fail(),
                (p, rgb, alpha, a, b) => Assert.Fail()));
        }
    }
}
