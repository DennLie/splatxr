using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public sealed class QuestHarmonicBakerTests
    {
        private string folder;
        private string Source => Path.Combine(folder, "input.ply");
        private string Scene => Path.Combine(folder, "output.sxrq");
        private string Color => Path.ChangeExtension(Scene, ".sxrh");
        private static readonly Quaternion Turn = Quaternion.Euler(17, 83, -23);
        private static readonly Vector3 Offset = new Vector3(3, -5, 1);

        [SetUp] public void Setup()
        {
            folder = Path.Combine(Path.GetTempPath(), "SplatXR-SH-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
        }

        [TearDown] public void Cleanup()
        {
            foreach (string file in Directory.GetFiles(folder)) File.Delete(file);
            Directory.Delete(folder);
        }

        private void Ply(int n, int fields, bool hole = false, float? bad = null)
        {
            using var w = new BinaryWriter(File.Create(Source));
            string header = $"ply\nformat binary_little_endian 1.0\nelement vertex {n}\n";
            foreach (string name in "x y z f_dc_0 f_dc_1 f_dc_2 opacity_linear scale_0 scale_1 scale_2 rot_0 rot_1 rot_2 rot_3".Split(' '))
                header += $"property float {name}\n";
            for (int j = fields - 1; j >= 0; --j)
                header += $"property float f_rest_{(hole && j == 0 ? 99 : j)}\n";
            w.Write(Encoding.ASCII.GetBytes(header + "end_header\n"));
            for (int i = 0; i < n; ++i)
            {
                foreach (float x in new[] { (float)(1 + (i * 37) % n), 2f, 4f, -2f, i * .001f, 1f, 1f, -2f, -3f, -4f, 1f, 0f, 0f, 0f })
                    w.Write(x);
                for (int j = fields - 1; j >= 0; --j)
                    w.Write(j == 0 && bad.HasValue ? bad.Value : Weight(i, j));
            }
        }

        private static float Weight(int id, int column) => ((id % 17) * 2 + column - 31) / 64f;

        private string Bake(bool colors = true, Action<string, float> progress = null) =>
            QuestSceneBaker.Bake(Source, Scene, Turn, 1.7f, Offset, null, progress, directionalColors: colors);

        private QuestScenePackage Read()
        {
            using var file = File.OpenRead(Scene);
            return QuestScenePackage.Read(file);
        }

        [TestCase(3)]
        [TestCase(8)]
        [TestCase(15)]
        public void DirectionalPlyKeepsOrderReflectionChannelAndBasis(int width)
        {
            Ply(273, 3 * width);
            Bake();
            var scene = Read();
            Assert.AreEqual(273, scene.OriginalCount);
            Assert.IsTrue(scene.SourceIds.Where((id, i) => id != i).Any());
            using var src = File.OpenRead(Color);
            var view = QuestSplatHarmonics.Read(src, scene.ContentId, 273);
            Assert.AreEqual(view.PaletteStart + 3 * 17, view.Blocks.Length);
            var m = Matrix4x4.Rotate(Turn.normalized);
            for (int i = 0; i < 9; ++i)
                Assert.AreEqual(m[i % 3, i / 3] * (i % 3 == 0 ? -1 : 1), view.Basis[i], 1e-6f);
            var raw = MemoryMarshal.AsBytes(view.Blocks.AsSpan());
            for (int i = 0; i < scene.OriginalCount; ++i)
            {
                int id = scene.SourceIds[i];
                var row = view.Blocks[i / 2];
                uint rg = (i & 1) == 0 ? row.X : row.Z, ba = (i & 1) == 0 ? row.Y : row.W;
                Assert.AreEqual(scene.Records[i].RedGreen, rg);
                Assert.AreEqual(scene.Records[i].BlueOpacity & 65535u, ba & 65535u);
                Assert.Less(Mathf.HalfToFloat((ushort)rg), 0);
                for (int c = 0; c < 3; ++c)
                {
                    int start = 16 * (view.PaletteStart + 3 * (int)(ba >> 16) + c);
                    float step = Mathf.Pow(2, raw[start + 15] - 127);
                    for (int j = 0; j < 15; ++j)
                        Assert.AreEqual(j < width ? Weight(id, width * c + j) : 0f, step * (raw[start + j] - 128));
                }
            }
        }

        [Test]
        public void DirectionalOptInLeavesDefaultSceneAndDcOnlyInputAlone()
        {
            Ply(32, 45);
            Bake(false);
            byte[] baseline = File.ReadAllBytes(Scene);
            Assert.IsFalse(File.Exists(Color));
            File.Delete(Scene);
            Bake();
            CollectionAssert.AreEqual(baseline, File.ReadAllBytes(Scene));
            File.Delete(Color);
            File.Delete(Scene);
            Ply(1, 0);
            Bake();
            Assert.IsTrue(File.Exists(Scene));
            Assert.IsFalse(File.Exists(Color));
        }

        [TestCase(2, false)]
        [TestCase(9, true)]
        [TestCase(45, true)]
        [TestCase(48, false)]
        public void DirectionalRejectsGapsAndUnsupportedCountsOnlyIfRequested(int fields, bool gap)
        {
            Ply(1, fields, gap);
            Assert.Throws<InvalidDataException>(() => Bake());
            Assert.AreEqual(1, Directory.GetFiles(folder).Length);
            Bake(false);
            Assert.IsTrue(File.Exists(Scene));
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(-129f)]
        public void InvalidCoefficientsAreNeverSilentlyClamped(float bad)
        {
            Ply(1, 9, bad: bad);
            Assert.Throws<InvalidDataException>(() => Bake());
            Assert.AreEqual(1, Directory.GetFiles(folder).Length);
        }

        private static byte[] Fit(int count, float gain)
        {
            var writer = new QuestHarmonicBaker(3);
            var order = new int[count];
            var source = new QuestSplatData[count];
            var weights = new float[45];
            for (int i = 0; i < count; ++i)
            {
                order[i] = count - i - 1;
                // Two rare groups plus many low-energy entries. No extra
                // slots are available to fix a bad split after the import.
                weights[1] = i == 0 ? -1f : i == 1 ? 1f : gain * (i % 23 - 11);
                writer.Add(count, weights);
            }
            using var stream = new MemoryStream();
            writer.Write(stream, new string('b', 64), order, source, Quaternion.identity);
            return stream.ToArray();
        }

        [Test]
        public void ExcessColorsUseTheWholePaletteDeterministicallyAndRetainRareDirections()
        {
            const int count = 303;
            byte[] first = Fit(count, .00001f);
            CollectionAssert.AreEqual(first, Fit(count, .00001f));
            var h = QuestSplatHarmonics.Read(new MemoryStream(first), new string('b', 64), count);
            Assert.AreEqual(h.PaletteStart + 9, h.Blocks.Length);
            for (int i = 0; i < count; ++i)
            {
                var b = h.Blocks[i / 2];
                int index = (int)(((i & 1) == 0 ? b.Y : b.W) >> 16);
                var r = h.Blocks[h.PaletteStart + 3 * index];
                float actual = ((int)((r.X >> 8) & 255) - 128) * Mathf.Pow(2, (r.W >> 24) - 127f);
                Assert.AreEqual(i == count - 1 ? -1f : i == count - 2 ? 1f : 0f, actual, .001f);
            }
        }

        [Test]
        public void MalformedCollectOrPartialUploadCannotProduceDirectionalFiles()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new QuestHarmonicBaker(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new QuestHarmonicBaker(65537));
            var writer = new QuestHarmonicBaker();
            var coefficients = new float[45];
            writer.Add(2, coefficients);
            Assert.Throws<InvalidDataException>(() => writer.Add(1, coefficients));
            Assert.Throws<InvalidDataException>(() => writer.Add(2, new float[44]));
            using var stream = new MemoryStream();
            Assert.Throws<InvalidDataException>(() => writer.Write(stream, new string('a', 64), new[] { 0, 1 },
                new QuestSplatData[2], Quaternion.identity));
            Assert.AreEqual(0, stream.Length);
        }

        [TestCase("OUTPUT.SXRV", true)]
        [TestCase("output.sxrh", false)]
        [TestCase("output.sxrv", false)]
        public void LateCompanionPreventsPublishingAnUnrelatedScene(string file, bool colors)
        {
            Ply(12, 24);
            string sibling = Path.Combine(folder, file);
            Assert.Throws<IOException>(() => Bake(colors, (_, fraction) =>
            {
                if (fraction >= 1f) File.WriteAllText(sibling, "unrelated");
            }));
            Assert.AreEqual("unrelated", File.ReadAllText(sibling));
            Assert.IsFalse(File.Exists(Scene));
            CollectionAssert.AreEquivalent(new[] { Source, sibling }, Directory.GetFiles(folder));
        }

        [Test]
        public void FailureDoesNotReplaceAnExistingSidecarOrPublishHalfAScene()
        {
            Ply(12, 24);
            File.WriteAllText(Color, "user");
            Assert.Throws<IOException>(() => Bake());
            Assert.AreEqual("user", File.ReadAllText(Color));
            Assert.IsFalse(File.Exists(Scene));
            Assert.AreNotEqual(Scene, QuestSceneBakerWindow.AvailablePath(folder, Scene));
            File.Delete(Color);
            Assert.Throws<OperationCanceledException>(() => Bake(true, (_, fraction) =>
            {
                if (fraction >= 1f) throw new OperationCanceledException();
            }));
            Assert.AreEqual(1, Directory.GetFiles(folder).Length);
        }
    }
}
