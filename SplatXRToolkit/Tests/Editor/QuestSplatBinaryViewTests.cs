using System;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace SplatXR.Tests
{
    public class QuestSplatBinaryViewTests
    {
        private string path;

        [Test]
        public void StreamingWeightsMatchContiguousRangesAcrossChunkAndLevelBoundaries()
        {
            // Cross a 16k upload chunk boundary and finish with a partial cell.
            const int count = 16385;
            var cells = new QuestLodCell[65];
            int proxyCount = 0;
            for (int i = 0; i < cells.Length; i++)
            {
                var cell = cells[i] = new QuestLodCell(256 * i, i == 64 ? 1 : 256, proxyCount);
                proxyCount += cell.Size(1) + cell.Size(2) + cell.Size(3);
            }
            float Value(int index) => (index % 137) * 0.001f;
            var weights = new QuestSplatRenderer.CellWeights(cells);
            for (int i = 0; i < count + proxyCount; i++) weights.Add(Value(i));
            for (int i = 0; i < cells.Length; i++)
            for (int level = 0; level < 4; level++)
            {
                int start = cells[i].Offset(level) + (level > 0 ? count : 0);
                float sum = 0;
                for (int j = 0; j < cells[i].Size(level); j++) sum += Value(start + j);
                Assert.AreEqual(sum, weights.Values[i][level]);
            }
        }

        private TextAsset Import(bool truncate = false)
        {
            using var stream = new MemoryStream();
            QuestSplatBinary.Write(stream, "",
                new[] { new Vector3(1, -2, 3), new Vector3(-4, 5, 6), new Vector3(7, 8, 9) },
                new[] { Vector3.right, Vector3.up, Vector3.forward },
                new[] { 0.125f, 0.5f, 0.75f },
                new[] { new Vector3(4, 1, -2), new Vector3(5, -2, 1), new Vector3(6, -1, -3) },
                new[] { new Vector3(7, -1, 8), new Vector3(8, 2, 9), new Vector3(9, -2, 10) });
            if (truncate) stream.SetLength(stream.Length - 1);
            path = $"Assets/SplatXR-View-{Guid.NewGuid():N}.bytes";
            File.WriteAllBytes(path, stream.ToArray());
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var file = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
            Assert.IsNotNull(file);
            return file;
        }

        [TearDown]
        public void RemoveFixture()
        {
            if (path != null) AssetDatabase.DeleteAsset(path);
            path = null;
        }

        [Test]
        public void RandomAccessMatchesManagedPositionsAndReflectedGpuRecords()
        {
            var file = Import();
            Assert.IsTrue(SplatCsvLoader.Load(file, out var positions, out var colors, out var opacities,
                out var covA, out var covB));
            Assert.IsTrue(QuestSplatBinary.TryOpen(file, out var view));
            Assert.AreEqual(3, view.Count);
            foreach (int i in new[] { 2, 0, 1, 2, 0 })
            {
                Assert.AreEqual(positions[i], view.GetPosition(i));
                var expected = new QuestSplatData(positions[i], colors[i], opacities[i], covA[i], covB[i]);
                var actual = view[i];
                Assert.AreEqual(expected.CenterOpacity, actual.CenterOpacity);
                Assert.AreEqual(expected.Color, actual.Color);
                Assert.AreEqual(expected.CovA, actual.CovA);
                Assert.AreEqual(expected.CovB, actual.CovB);
            }
        }

        [Test]
        public void MissingAndCsvInputsSilentlyClearAnOpenView()
        {
            var file = Import();
            var csv = new TextAsset("header\n1,2,3,0.5,4,5,6,7,8,9,10,11,12");
            try
            {
                Assert.AreEqual(0, default(QuestSplatBinary.View).Count);
                Assert.IsTrue(QuestSplatBinary.TryOpen(file, out var view));
                Assert.IsFalse(QuestSplatBinary.TryOpen(null, out view));
                Assert.AreEqual(0, view.Count);
                Assert.IsTrue(QuestSplatBinary.TryOpen(file, out view));
                Assert.IsFalse(QuestSplatBinary.TryOpen(csv, out view));
                Assert.AreEqual(0, view.Count);
                LogAssert.NoUnexpectedReceived();
            }
            finally { UnityEngine.Object.DestroyImmediate(csv); }
        }

        [Test]
        public void TruncatedLastColumnSilentlyRejectsEntireView()
        {
            var file = Import(truncate: true);
            Assert.IsTrue(QuestSplatBinary.IsBinary(file));
            Assert.IsFalse(QuestSplatBinary.TryOpen(file, out var view));
            Assert.AreEqual(0, view.Count);
            LogAssert.NoUnexpectedReceived();
        }
    }
}
