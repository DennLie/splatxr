using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SplatXR.Tests
{
    public class PlyOpacityTests
    {
        private const string Header = "ply\nformat binary_little_endian 1.0\n";
        private string input;
        private string output;

        [SetUp]
        public void SetUp()
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            input = path + ".ply";
            output = path + ".csv";
        }

        [TearDown]
        public void TearDown()
        {
            File.Delete(input);
            File.Delete(output);
        }

        private void WritePly(string header, params float[] values)
        {
            using var writer = new BinaryWriter(File.Create(input));
            writer.Write(Encoding.ASCII.GetBytes(header + "end_header\n"));
            foreach (float value in values) writer.Write(value);
        }

        private float Alpha(int vertex)
        {
            string[] row = File.ReadAllLines(output)[vertex + 1].Split(',');
            Assert.AreEqual(13, row.Length);
            return float.Parse(row[3], CultureInfo.InvariantCulture);
        }

        [Test]
        public void StandardOpacityUsesSigmoidAndIgnoresTrailingFaceProperties()
        {
            WritePly(Header + "element vertex 2\nproperty float x\nproperty float opacity\n" +
                     "element face 0\nproperty list uchar int vertex_indices\n",
                     123f, 0f, 456f, Mathf.Log(3f));
            PlyToUsplatConverter.Convert(input, output);
            Assert.AreEqual(0.5f, Alpha(0));
            Assert.AreEqual(0.75f, Alpha(1), 1e-6f);
        }

        [TestCase("opacity_linear", "opacity", 0.25f, 4f)]
        [TestCase("opacity", "opacity_linear", 4f, 0.25f)]
        public void LinearOpacityHasPrecedenceRegardlessOfPropertyOrder(string first, string second, float a, float b)
        {
            WritePly(Header + $"element vertex 1\nproperty float {first}\nproperty float {second}\n", a, b);
            PlyToUsplatConverter.Convert(input, output);
            Assert.AreEqual(0.25f, Alpha(0));
        }

        [UnityTest]
        public IEnumerator AsyncLinearImportClampsAndReportsTheTotalAboveOne()
        {
            WritePly(Header + "element vertex 5\nproperty float32 opacity_linear\n", -0.5f, 0.3f, 1f, 1.2f, 5f);
            LogAssert.Expect(LogType.Warning, new Regex("clamped 2 opacity_linear values above 1"));
            var task = PlyToUsplatConverter.ConvertAsync(input, output);
            while (!task.IsCompleted) yield return null;
            task.GetAwaiter().GetResult();
            Assert.AreEqual(0f, Alpha(0));
            Assert.AreEqual(0.3f, Alpha(1), 1e-6f);
            Assert.AreEqual(1f, Alpha(2));
            Assert.AreEqual(1f, Alpha(3));
            Assert.AreEqual(1f, Alpha(4));
        }

        [TestCase(Header + "element chunk 1\nproperty float min_x\nelement vertex 1\nproperty uint packed_color\n")]
        [TestCase(Header + "element vertex 1\nproperty float x\n")]
        [TestCase(Header + "element vertex 1\nproperty uchar opacity\n")]
        [TestCase(Header + "element vertex 2\nproperty float opacity\n")]
        [TestCase("ply\nformat ascii 1.0\nelement vertex 1\nproperty float opacity\n")]
        [TestCase("ply\nformat binary_big_endian 1.0\nelement vertex 1\nproperty float opacity\n")]
        public void UnsupportedOrTruncatedInputPreservesExistingCsv(string header)
        {
            WritePly(header, 0f);
            File.WriteAllText(output, "previous import");
            Assert.Throws<InvalidDataException>(() => PlyToUsplatConverter.Convert(input, output));
            Assert.AreEqual("previous import", File.ReadAllText(output));
        }
    }
}
