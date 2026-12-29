using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestCompactSourceTests
    {
        private static void Put(byte[] bytes, int index, int value) =>
            BitConverter.GetBytes(value).CopyTo(bytes, index);

        private static void Checksum(byte[] bytes, int start)
        {
            uint crc = uint.MaxValue;
            for (int p = start; p < bytes.Length; ++p)
            {
                crc ^= bytes[p];
                for (int i = 0; i < 8; ++i) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u);
            }
            BitConverter.GetBytes(~crc).CopyTo(bytes, start - 4);
        }

        // Two constant rows. All entropy contexts assign every slot to
        // symbol zero, so neither of the independent lanes needs a refill.
        private static byte[] Base(string count = "2", string predictors = "1,1")
        {
            var header = Encoding.UTF8.GetBytes(
                "{\"attribution\":\"A\\nB\",\"bins\":[12,12,12,12],\"bounds\":[[0,0,0],[0,0,0]]," +
                "\"changes\":\"\",\"count\":" + count + ",\"name\":\"\",\"predictive\":[" + predictors +
                "],\"source_manifest\":\"" + new string('a',64) + "\"}");
            using var stream = new MemoryStream();
            using var file = new BinaryWriter(stream);
            file.Write(Encoding.ASCII.GetBytes("TB29\u0001\0\0\0"));
            file.Write(header.Length); file.Write(0); file.Write(0);
            file.Write(header);
            foreach (float x in new[] { 0f, 128f, 0f, 127.5f })
                for (int j = 0; j < 12; ++j) file.Write(x);
            void Table(int rows, int bins)
            {
                for (int i = 0; i < rows; ++i)
                    for (int k = 0; k < bins; ++k) file.Write((ushort)(k == 0 ? 4096 : 0));
            }
            Table(1,17); Table(17,17); Table(119,17); Table(119,17); Table(1,4);
            foreach (int rows in new[] { 1,12,12,1,17,12,12,4,4,4 }) Table(rows,12);
            file.Write(65536); file.Write(65536);
            var bytes = stream.ToArray();
            Put(bytes,12,bytes.Length - 20);
            Checksum(bytes,20);
            return bytes;
        }

        private static byte[] Wrapped()
        {
            byte[] data = Base();
            using var stream = new MemoryStream();
            using var file = new BinaryWriter(stream);
            file.Write(Encoding.ASCII.GetBytes("TBSH29\u0001\0"));
            file.Write(data.Length); file.Write(8); file.Write(23040); file.Write(2); file.Write(0);
            file.Write(data);
            for (int i = 0; i < 256; ++i)
                for (int j = 0; j < 45; ++j) file.Write(Mathf.FloatToHalf(i == 17 ? j : 0));
            file.Write((byte)17); file.Write((byte)0);
            var bytes = stream.ToArray();
            Checksum(bytes,28);
            return bytes;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ReadsAllRowsInOrderAndTransposesSh(bool directional)
        {
            int started = 0, rows = 0, colors = 0;
            using var input = new MemoryStream(directional ? Wrapped() : Base());
            QuestCompactSource.Read(input, directional, n => started = n, (p, rgb, a, scale, q) =>
            {
                Assert.AreEqual(0f,p.sqrMagnitude);
                Assert.AreEqual(.5f,rgb.x);
                Assert.AreEqual(128f/255f,a);
                Assert.AreEqual(1f,scale.y);
                Assert.AreEqual(1f,q.w);
                ++rows;
            }, (total, coeff) =>
            {
                Assert.AreEqual(2,total);
                for (int c = 0; c < 3; ++c)
                    for (int j = 0; j < 15; ++j)
                        Assert.AreEqual(colors == 0 ? 3*j+c : 0, coeff[15*c+j]);
                ++colors;
            });
            Assert.AreEqual(2,started);
            Assert.AreEqual(2,rows);
            Assert.AreEqual(directional ? 2 : 0,colors);
        }

        [Test]
        public void WarnsWhenDirectionalColorsAreOff()
        {
            using var input = new MemoryStream(Wrapped());
            string warning = null;
            QuestCompactSource.Read(input,true,n => {},(p,c,a,s,q) => {},warning: text => warning = text);
            StringAssert.Contains("Directional Colors",warning);
        }

        private static void Reject(byte[] bytes, bool sh, string expected)
        {
            int callbacks = 0;
            using var input = new MemoryStream(bytes);
            var ex = Assert.Throws<InvalidDataException>(() =>
                QuestCompactSource.Read(input,sh,n => ++callbacks,(p,c,a,s,q) => ++callbacks,(n,x) => ++callbacks));
            StringAssert.Contains(expected,ex.Message);
            Assert.AreEqual(0,callbacks);
        }

        [Test]
        public void RejectsWrongFormatsCountsAndPredictors()
        {
            Reject(Base(),true,"8-bit");
            Reject(Wrapped(),false,"header");
            Reject(Base("9400001"),false,"9400000");
            Reject(Base("0"),false,"9400000");
            Reject(Base("2","\"small\",1"),false,"prediction mode");
            byte[] data = Base();
            Put(data,8,16385);
            Reject(data,false,"metadata length");
            Put(data,12,int.MaxValue);
            Reject(data,false,"body length");
            Array.Resize(ref data,19);
            Reject(data,false,"too short");
        }

        [TestCase(8, int.MaxValue, "embedded TB29 size")]
        [TestCase(16, 23042, "palette entries")]
        [TestCase(20, 9400001, "label count")]
        [TestCase(20, 3, "wrapper length")]
        public void RejectsWrongWrapperLengths(int offset, int value, string message)
        {
            byte[] data = Wrapped();
            Put(data,offset,value);
            Reject(data,true,message);
        }

        [TestCase("checksum", "checksum")]
        [TestCase("utf8", "UTF-8")]
        [TestCase("book", "codebook")]
        [TestCase("rotation", "rotation")]
        [TestCase("frequency", "Incomplete frequency")]
        [TestCase("overflow", "Frequency table overflow")]
        [TestCase("initial", "initial state")]
        [TestCase("terminal", "final state")]
        [TestCase("truncated", "Truncated")]
        [TestCase("trailing", "Trailing")]
        [TestCase("residual", "residual")]
        public void RejectsCorruptionBeforeEmittingAnyRow(string change, string expected)
        {
            byte[] data = Base();
            int books = 20 + BitConverter.ToInt32(data,8), tables = books + 4*12*4;
            switch (change)
            {
                case "checksum": data[20] ^= 1; break;
                case "utf8": data[20] = 255; break;
                case "book": Put(data,books,0x7fc00000); break;
                case "rotation": Put(data,books + 3*12*4,0); break;
                case "frequency": data[tables+1] = 0; break;
                case "overflow": data[tables] = 1; break;
                case "initial": Put(data,data.Length-4,0); break;
                case "terminal": Put(data,data.Length-4,65537); break;
                case "truncated": Array.Resize(ref data,data.Length-4); break;
                case "trailing": Array.Resize(ref data,data.Length+2); break;
                case "residual":
                    data[tables + 2*17 + 1] = 0;
                    data[tables + 2*17 + 2*16 + 1] = 16;
                    Put(data,data.Length-8,65537);
                    break;
            }
            Put(data,12,data.Length-20);
            if (change != "checksum") Checksum(data,20);
            Reject(data,false,expected);
        }

        [Test]
        public void RejectsCorruptWrapperAndCoefficientsEvenWhenChecksumsAreRecomputed()
        {
            byte[] data = Wrapped();
            Put(data,12,9);
            Reject(data,true,"8-bit");
            Put(data,12,8);
            data[data.Length-1] ^= 1;
            Reject(data,true,"checksum");
            Put(data,28 + BitConverter.ToInt32(data,8),0x7c00);
            Checksum(data,28);
            Reject(data,true,"coefficient");
            data[48] ^= 1;
            Checksum(data,28);
            Reject(data,true,"Base checksum");
        }

        private sealed class Oversize : MemoryStream
        {
            public override long Length => 128L * 1024 * 1024 + 1;
        }

        [Test]
        public void RejectsOversizeBeforeReading()
        {
            using var stream = new Oversize();
            var ex = Assert.Throws<InvalidDataException>(() => QuestCompactSource.Read(stream,true,null,null));
            StringAssert.Contains("128 MiB",ex.Message);
        }

        [Test]
        public void BakerSelectsEmbeddedColorsAndRejectsBadInputBeforePublication()
        {
            string dir = Path.Combine(Path.GetTempPath(), "Compact_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir,"scene.TbSh");
                var bytes = Wrapped();
                File.WriteAllBytes(path,bytes);
                var colors = new QuestHarmonicBaker();
                var rows = QuestSceneBaker.Decode(path,Quaternion.identity,1,Vector3.zero,colors:colors);
                Assert.AreEqual(2,rows.Length);
                Assert.IsTrue(colors.HasData);
                bytes[bytes.Length-1] ^= 1;
                File.WriteAllBytes(path,bytes);
                Assert.Throws<InvalidDataException>(() => QuestSceneBaker.Bake(path,Path.Combine(dir,"scene.sxrq"),
                    Quaternion.identity,1,Vector3.zero,null,null,directionalColors:true));
                CollectionAssert.AreEquivalent(new[] {path},Directory.GetFiles(dir));
            }
            finally { Directory.Delete(dir,true); }
        }
    }
}
