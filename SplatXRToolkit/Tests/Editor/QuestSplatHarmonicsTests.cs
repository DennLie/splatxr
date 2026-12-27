using System;
using System.IO;
using System.Threading;
using NUnit.Framework;
using Harmonics = SplatXR.QuestSplatHarmonics;
using Block = SplatXR.QuestSplatHarmonics.Block;

namespace SplatXR.Tests
{
    public sealed class QuestSplatHarmonicsTests
    {
        private const string Scene = "d0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde";
        private static float[] Basis() => new float[] { -1, 0, 0, 0, 1, 0, 0, 0, 1 };
        private static Block[] Data()
        {
            var a = new Block[8];
            a[0].X = 0x3c00b800;
            a[0].Y = 0x00013800;
            a[0].Z = 0x34003c00;
            a[0].W = 0x00003800;
            a[1].Y = 0x00013c00;
            for (int i = 2; i < a.Length; ++i)
            {
                a[i].X = a[i].Y = a[i].Z = 0x80808080;
                a[i].W = 0x74808080;
            }
            return a;
        }

        private static MemoryStream Good(int n = 3)
        {
            var output = new MemoryStream();
            Harmonics.Write(output, Scene, n, 2, Basis(), Data());
            output.Position = 0;
            return output;
        }

        [Test]
        public void ExpectedHarmonicsRequireTheirOwnPayloadAndTrailer()
        {
            using var input = Good();
            var bytes = input.ToArray();
            string id = BitConverter.ToString(bytes, bytes.Length - 32).Replace("-", "").ToLowerInvariant();
            Assert.AreEqual(Scene, Harmonics.Read(input, Scene, 3, expectedId: id).ContentId);
            Assert.AreEqual(input.Length, input.Position);
            Assert.Throws<InvalidDataException>(() => Harmonics.Read(new MemoryStream(bytes), Scene, 3, expectedId: Scene));
            bytes[bytes.Length - 1] ^= 1;
            Assert.Throws<InvalidDataException>(() => Harmonics.Read(new MemoryStream(bytes), Scene, 3, expectedId: id));
        }

        [Test] public void HarmonicsRoundTripRetainsOddTailAndReflection()
        {
            using var stream = Good();
            Assert.AreEqual(128 + 8 * 16 + 32, stream.Length);
            var view = Harmonics.Read(stream, Scene, 3);
            Assert.AreEqual(3, view.Count);
            Assert.AreEqual(2, view.PaletteStart);
            Assert.AreEqual(Scene, view.ContentId);
            CollectionAssert.AreEqual(Basis(), view.Basis);
            CollectionAssert.AreEqual(Data(), view.Blocks);
        }

        [Test] public void HarmonicsEvenTailCanAddressTheLastPaletteEntry()
        {
            var data = Data();
            data[1].W = 0x00013c00;
            using var stream = new MemoryStream();
            Harmonics.Write(stream, Scene, 4, 2, Basis(), data);
            stream.Position = 0;
            var view = Harmonics.Read(stream, Scene, 4);
            Assert.AreEqual(2, view.PaletteStart);
            CollectionAssert.AreEqual(data, view.Blocks);
        }

        [Test] public void HarmonicsRequireTheExactParentAndCount()
        {
            using var badParent = Good();
            Assert.Throws<InvalidDataException>(() => Harmonics.Read(badParent, new string('a', 64), 3));
            using var badCount = Good();
            Assert.Throws<InvalidDataException>(() => Harmonics.Read(badCount, Scene, 4));
            Assert.Throws<InvalidDataException>(() => Harmonics.Write(new MemoryStream(), new string('g', 64), 3, 2, Basis(), Data()));
        }

        [Test] public void HarmonicsRejectChangesAcrossEverySection()
        {
            using var stream = Good();
            byte[] copy = stream.ToArray();
            foreach (int i in new[] { 0, 4, 8, 12, 16, 80, 119, 128, 160, copy.Length - 1 })
            {
                copy[i] ^= 1;
                Assert.Throws<InvalidDataException>(() => Harmonics.Read(new MemoryStream(copy), Scene, 3));
                copy[i] ^= 1;
            }
            Assert.Throws<InvalidDataException>(() => Harmonics.Read(new MemoryStream(copy, 0, copy.Length - 1), Scene, 3));
            Assert.Throws<InvalidDataException>(() => Harmonics.Read(new MemoryStream(new byte[8]), Scene, 3));
            Array.Resize(ref copy, copy.Length + 1);
            Assert.Throws<InvalidDataException>(() => Harmonics.Read(new MemoryStream(copy), Scene, 3));
        }

        [Test] public void HarmonicsRejectUnsafeInputsBeforeWriting()
        {
            void Bad(Block[] data, int palette = 2, float[] basis = null)
            {
                using var output = new MemoryStream();
                Assert.Throws<InvalidDataException>(() => Harmonics.Write(output, Scene, 3, palette, basis ?? Basis(), data));
                Assert.AreEqual(0, output.Length);
            }
            var b = Basis();
            b[0] = float.NaN;
            Bad(Data(), 2, b);
            b = Basis();
            b[4] = 0;
            b[3] = 1;
            Bad(Data(), 2, b);
            Bad(Data(), 0);
            Bad(Data(), 65537);
            Bad(new Block[7]);
            var data = Data();
            data[1].Z = 1;
            Bad(data);
            data = Data(); data[0].Y = 2u << 16;
            Bad(data);
            data = Data(); data[0].W = 2u << 16;
            Bad(data);
            data = Data(); data[0].Z = 0xfc00;
            Bad(data);
            data = Data(); data[1].Y = 0x7e00;
            Bad(data);
            data = Data(); data[2].W = 0xff808080;
            Bad(data);
            data = Data(); data[7].W = 0x00808080;
            Bad(data);
        }

        [Test] public void HarmonicsHonorCancellationAndStreamBoundaries()
        {
            using var stream = Good();
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            Assert.Throws<OperationCanceledException>(() => Harmonics.Read(stream, Scene, 3, stop.Token));
            stream.Position = 1;
            Assert.Throws<ArgumentException>(() => Harmonics.Read(stream, Scene, 3));
            Assert.Throws<ArgumentException>(() => Harmonics.Write(stream, Scene, 3, 2, Basis(), Data()));
        }
    }
}
