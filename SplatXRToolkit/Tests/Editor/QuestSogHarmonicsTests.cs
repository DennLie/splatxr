using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public sealed class QuestSogHarmonicsTests
    {
        private string folder;
        private string Source => Path.Combine(folder, "input.ply");
        private string Side => Path.ChangeExtension(Source, ".sogsh");
        private static readonly ushort[] Labels = { 1, 0, 1 };

        [SetUp] public void Setup()
        {
            folder = Path.Combine(Path.GetTempPath(), "SplatXR-SOGSH-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
        }

        [TearDown] public void Cleanup()
        {
            File.Delete(Source);
            File.Delete(Side);
            Directory.Delete(folder);
        }

        private static float Weight(int slot, int channel, int k) => (slot * 17 + channel * 4 - k - 6) / 64f;

        private static byte[] Ply(string declaration = "", int embeddedWidth = 0)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            string header = $"ply\nformat binary_little_endian 1.0\n{declaration}element vertex 3\n";
            foreach (string field in "x y z f_dc_0 f_dc_1 f_dc_2 opacity scale_0 scale_1 scale_2 rot_0 rot_1 rot_2 rot_3".Split(' '))
                header += $"property float {field}\n";
            for (int j = 0; j < embeddedWidth * 3; ++j) header += $"property float f_rest_{j}\n";
            writer.Write(Encoding.ASCII.GetBytes(header + "end_header\n"));
            for (int i = 0; i < Labels.Length; ++i)
            {
                foreach (float f in new[] { 1f + i, 2, 3, -2, 0, 1, 1, -3, -4, -5, 1, 0, 0, 0 }) writer.Write(f);
                for (int c = 0; c < 3; ++c)
                for (int k = 0; k < embeddedWidth; ++k)
                    writer.Write(Weight(Labels[i], c, k));
            }
            return stream.ToArray();
        }

        private static byte[] Payload(int degree)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(Encoding.ASCII.GetBytes("SXRSOGSH"));
            writer.Write(1);
            writer.Write(Labels.Length);
            writer.Write(3); // Third palette slot is deliberately unreferenced.
            writer.Write(degree);
            writer.Write(new byte[40]);
            int width = (degree + 1) * (degree + 1) - 1;
            for (int slot = 0; slot < 3; ++slot)
            for (int c = 0; c < 3; ++c)
            for (int k = 0; k < 15; ++k)
                writer.Write(k < width ? Weight(slot, c, k) : 0f);
            foreach (ushort id in Labels) writer.Write(id);
            return stream.ToArray();
        }

        private static string Bind(byte[] side, out byte[] ply)
        {
            using var sha = SHA256.Create();
            byte[] digest = sha.ComputeHash(side.Take(24).Concat(side.Skip(64)).ToArray());
            string pin = BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant();
            ply = Ply($"obj_info SplatXR-SOGSH 1 {pin}\n");
            BitConverter.GetBytes(ply.LongLength).CopyTo(side, 24);
            sha.ComputeHash(ply).CopyTo(side, 32);
            return pin;
        }

        private byte[] Baked()
        {
            var colors = new QuestHarmonicBaker();
            var source = QuestSceneBaker.Decode(Source, Quaternion.identity, 1f, Vector3.zero, colors: colors);
            Assert.IsTrue(colors.HasData);
            using var stream = new MemoryStream();
            colors.Write(stream, new string('d', 64), new[] { 2, 0, 1 }, source, Quaternion.identity);
            return stream.ToArray();
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void MatchesEmbeddedCoefficientsAfterBakerPermutation(int degree)
        {
            byte[] side = Payload(degree);
            Bind(side, out byte[] ply);
            File.WriteAllBytes(Source, ply);
            File.WriteAllBytes(Side, side);
            byte[] external = Baked();
            File.WriteAllBytes(Source, Ply(embeddedWidth: (degree + 1) * (degree + 1) - 1));
            CollectionAssert.AreEqual(external, Baked());
        }

        [Test]
        public void OnlyAnExplicitDeclarationAndOptInOpenTheFile()
        {
            Bind(Payload(1), out byte[] ply);
            File.WriteAllBytes(Source, ply);
            Assert.AreEqual(3, QuestSceneBaker.Decode(Source, Quaternion.identity, 1f, Vector3.zero).Length);
            Assert.Catch<IOException>(() => Baked());
            Directory.CreateDirectory(Side);
            try { Assert.Catch<IOException>(() => Baked()); }
            finally { Directory.Delete(Side); }
            File.WriteAllBytes(Source, Ply("comment obj_info SplatXR-SOGSH 1 fake\n"));
            File.WriteAllBytes(Side, new byte[1]);
            var colors = new QuestHarmonicBaker();
            QuestSceneBaker.Decode(Source, Quaternion.identity, 1f, Vector3.zero, colors: colors);
            Assert.IsFalse(colors.HasData);
        }

        [Test]
        public void InvalidDuplicateOrMixedDeclarationsFail()
        {
            string tag = "obj_info SplatXR-SOGSH 1 " + new string('a', 64) + "\n";
            foreach (byte[] bytes in new[] { Ply(tag + tag), Ply(tag.Replace(" 1 ", " 2 ")),
                         Ply("obj_info SplatXR-SOGSH 1 " + new string('A', 64) + "\n"),
                         Ply("obj_info SplatXR-SOGSH 1 invalid\n"), Ply(tag, 3) })
            {
                File.WriteAllBytes(Source, bytes);
                Assert.Throws<InvalidDataException>(() => Baked());
            }
        }

        private static void Reject(byte[] side, byte[] ply, string pin)
        {
            using var table = new MemoryStream(side);
            using var input = new MemoryStream(ply);
            int calls = 0;
            Assert.Throws<InvalidDataException>(() =>
                QuestSogHarmonics.Read(table, input, 3, pin, (n, v) => ++calls));
            Assert.AreEqual(0, calls);
            Assert.AreEqual(0, input.Position);
        }

        [Test]
        public void RecomputedDigestsCannotOverrideFormatBounds()
        {
            foreach (var (offset, value) in new[] { (8, 2), (12, 0), (12, int.MaxValue), (16, 0),
                         (16, 65537), (16, int.MaxValue), (20, 0), (20, 4) })
            {
                byte[] side = Payload(3);
                BitConverter.GetBytes(value).CopyTo(side, offset);
                string pin = Bind(side, out byte[] ply);
                Reject(side, ply, pin);
            }
        }

        [Test]
        public void EntirePaletteAndEveryIndexAreCheckedBeforeDelivery()
        {
            foreach (float bad in new[] { float.NaN, float.NegativeInfinity, -128f, 128f, 1f })
            {
                byte[] side = Payload(1);
                int k = bad == 1 ? 3 : 0;
                BitConverter.GetBytes(bad).CopyTo(side, 64 + 2 * 180 + 4 * k);
                string pin = Bind(side, out byte[] ply);
                Reject(side, ply, pin);
            }
            byte[] invalid = Payload(3);
            invalid[invalid.Length - 2] = 3;
            string digest = Bind(invalid, out byte[] parent);
            Reject(invalid, parent, digest);
        }

        [Test]
        public void DamagedHeadersLabelsAndForeignParentAreRejected()
        {
            byte[] side = Payload(2);
            string pin = Bind(side, out byte[] ply);
            foreach (int i in new[] { 0, 8, 12, 16, 20, 24, 32, 63, 64, side.Length - 2 })
            {
                byte[] copy = (byte[])side.Clone();
                copy[i] ^= 1;
                Reject(copy, ply, pin);
            }
            Reject(side.Take(63).ToArray(), ply, pin);
            Reject(side.Take(side.Length - 1).ToArray(), ply, pin);
            Reject(side.Concat(new byte[] { 0 }).ToArray(), ply, pin);
            byte[] other = Payload(2);
            other[64] ^= 1;
            Bind(other, out byte[] changed);
            Reject(side, changed, pin);
            ply[ply.Length - 1] ^= 1;
            Reject(side, ply, pin);
        }

        private sealed class ShortReads : MemoryStream
        {
            public ShortReads(byte[] data) : base(data) {}
            public override int Read(byte[] buffer, int offset, int count) =>
                base.Read(buffer, offset, Math.Min(5, count));
        }

        [Test]
        public void ShortReadsKeepSourceOrderAndZeroPadMissingDegrees()
        {
            byte[] side = Payload(1);
            string pin = Bind(side, out byte[] ply);
            using var table = new ShortReads(side);
            using var input = new ShortReads(ply);
            int i = 0;
            QuestSogHarmonics.Read(table, input, 3, pin, (n, v) =>
            {
                Assert.AreEqual(3, n);
                for (int j = 0; j < 45; ++j)
                    Assert.AreEqual(j % 15 < 3 ? Weight(Labels[i], j / 15, j % 15) : 0, v[j]);
                ++i;
            });
            Assert.AreEqual(3, i);
            Assert.AreEqual(0, input.Position);
        }
    }
}
