using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SplatXR.Tests
{
    public class SplatCsvLoaderTests
    {
        private const string Row = "1,2,3,0.5,4,5,6,7,8,9,10,11,12";
        private TextAsset csv;

        [TearDown]
        public void TearDown()
        {
            if (csv != null) Object.DestroyImmediate(csv);
        }

        [Test]
        public void MissingAssetReturnsFalseAndNullOutputs()
        {
            Assert.IsFalse(SplatCsvLoader.Load(null, out var positions, out var colors, out var opacities,
                out var covA, out var covB));
            Assert.IsNull(positions);
            Assert.IsNull(colors);
            Assert.IsNull(opacities);
            Assert.IsNull(covA);
            Assert.IsNull(covB);
        }

        [TestCase("")]
        [TestCase("header")]
        [TestCase("header\r\n")]
        [TestCase("header\n\t \r\n\n ")]
        public void NoRowsReturnsEmptyArrays(string text)
        {
            csv = new TextAsset(text);
            Assert.IsTrue(SplatCsvLoader.Load(csv, out var positions, out var colors, out var opacities,
                out var covA, out var covB));
            Assert.IsEmpty(positions);
            Assert.IsEmpty(colors);
            Assert.IsEmpty(opacities);
            Assert.IsEmpty(covA);
            Assert.IsEmpty(covB);
        }

        [TestCase("")]
        [TestCase("\n")]
        [TestCase("\r\n")]
        [TestCase("\r\n\r\n")]
        [SetCulture("de-DE")]
        public void ReadsAllColumnsWithInvariantNumbersAndOptionalFinalNewline(string ending)
        {
            csv = new TextAsset("header\r\n +1.25 , -2.5e+1, 3E-2 ,0.25,4,5,6,7,8,9,10,11,12,ignored\r\n" + Row + ending);
            Assert.IsTrue(SplatCsvLoader.Load(csv, out var positions, out var colors, out var opacities,
                out var covA, out var covB));
            CollectionAssert.AreEqual(new[] { new Vector3(1.25f, -25, 0.03f), new Vector3(1, 2, 3) }, positions);
            CollectionAssert.AreEqual(new[] { 0.25f, 0.5f }, opacities);
            CollectionAssert.AreEqual(new[] { new Vector3(4, 5, 6), new Vector3(4, 5, 6) }, colors);
            CollectionAssert.AreEqual(new[] { new Vector3(7, 8, 9), new Vector3(7, 8, 9) }, covA);
            CollectionAssert.AreEqual(new[] { new Vector3(10, 11, 12), new Vector3(10, 11, 12) }, covB);
        }

        [Test]
        public void SkipsMalformedRowsAndReportsPhysicalLineNumberIncludingBlanks()
        {
            csv = new TextAsset("header\n\u2003\r\n" + Row + "\n1,2,3\n" +
                                "1,2,,4,5,6,7,8,9,10,11,12,13\n" + Row + "\n" +
                                "1,2,3,4,5,6,7,8,9,10,11,12,bad") { name = "mixed" };
            LogAssert.Expect(LogType.Warning, "[SplatXR] Skipped 3 malformed line(s) in mixed (first at line 4). " +
                                              "Each line needs 13 comma-separated numbers.");
            Assert.IsTrue(SplatCsvLoader.Load(csv, out var positions, out var colors, out var opacities,
                out var covA, out var covB));
            Assert.AreEqual(2, positions.Length);
            Assert.AreEqual(2, colors.Length);
            Assert.AreEqual(2, opacities.Length);
            Assert.AreEqual(2, covA.Length);
            Assert.AreEqual(2, covB.Length);
        }
    }
}
