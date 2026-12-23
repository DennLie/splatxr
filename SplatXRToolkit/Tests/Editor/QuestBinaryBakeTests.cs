using System;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SplatXR.Tests
{
    public class QuestBinaryBakeTests
    {
        private string folder;
        private string csvPath;
        private const string Data = "header\n1,2,3,0.5,4,5,6,7,8,9,10,11,12\n";

        [SetUp]
        public void Setup()
        {
            string guid = AssetDatabase.CreateFolder("Assets", $"QuestBake_{Guid.NewGuid():N}");
            folder = AssetDatabase.GUIDToAssetPath(guid);
            Assert.IsTrue(folder.StartsWith("Assets/QuestBake_", StringComparison.Ordinal));
            csvPath = folder + "/Source.csv";
            File.WriteAllText(csvPath, Data);
            AssetDatabase.ImportAsset(csvPath, ImportAssetOptions.ForceSynchronousImport);
        }

        [TearDown]
        public void TearDown()
        {
            if (folder != null && folder.StartsWith("Assets/QuestBake_", StringComparison.Ordinal))
                AssetDatabase.DeleteAsset(folder);
        }

        [Test]
        public void PreservesCsvAndUsesBinaryForBothRendererAndLod()
        {
            var csv = AssetDatabase.LoadAssetAtPath<TextAsset>(csvPath);
            var binary = QuestLodBaker.BakeBinary(csv);
            Assert.AreEqual(csvPath, QuestLodBaker.CsvPath(binary));
            Assert.AreEqual(Data, File.ReadAllText(csvPath));
            Assert.AreEqual(100, binary.GetData<byte>().Length);
            Assert.IsTrue(SplatCsvLoader.Load(binary, out var positions, out _, out _, out _, out _));
            Assert.AreEqual(new Vector3(1, 2, 3), positions[0]);
            var lod = QuestLodBaker.Bake(binary);
            try
            {
                Assert.IsNotNull(lod.Read(binary, 1));
                Assert.IsNull(lod.Read(csv, 1));
            }
            finally { Object.DestroyImmediate(lod); }
        }

        [Test]
        public void DetailPrioritiesSurviveAssetReimportAndInvalidValuesFallBack()
        {
            var data = new System.Text.StringBuilder("header\n");
            for (int i = 0; i < 257; ++i)
                data.Append(i % 2 == 0 ? "0,0,2,1,1,0,0,1,0,0,1,0,1\n" : "0,0,2,1,0,1,0,1,0,0,1,0,1\n");
            File.WriteAllText(csvPath, data.ToString());
            AssetDatabase.ImportAsset(csvPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var binary = QuestLodBaker.BakeBinary(AssetDatabase.LoadAssetAtPath<TextAsset>(csvPath));
            var lod = QuestLodBaker.Bake(binary);
            var priority = lod.Read(binary, 257).Detail;
            Assert.IsNotNull(priority);
            Assert.Greater(priority[0], 1);
            string path = folder + "/Detail.asset";
            AssetDatabase.CreateAsset(lod, path);
            AssetDatabase.SaveAssetIfDirty(lod);
            Resources.UnloadAsset(lod);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var loaded = AssetDatabase.LoadAssetAtPath<QuestLodAsset>(path);
            Assert.IsTrue(loaded.HasDetailPriorities);
            var tree = loaded.Read(binary, 257);
            CollectionAssert.AreEqual(priority, tree.Detail);

            // A malformed optional table must never invalidate a usable hierarchy.
            tree.Detail[1] = float.NaN;
            var fallback = loaded.Read(binary, 257);
            Assert.IsNull(fallback.Detail);
            CollectionAssert.AreEqual(tree.OriginalIds, fallback.OriginalIds);
            CollectionAssert.AreEqual(tree.Proxies.ToArray(), fallback.Proxies.ToArray());
            loaded.Initialize(binary, tree);
            Assert.IsFalse(loaded.HasDetailPriorities);
            Assert.IsNull(loaded.Read(binary, 257).Detail);
        }

        [Test]
        public void RejectsUnusableDetailTablesBeforeSelection()
        {
            var cells = new[] { new QuestLodCell(0, 256, 0), new QuestLodCell(256, 4, 84) };
            Assert.IsTrue(QuestLodAsset.ValidDetail(cells, new[] { 1f, 2f, 5f, 1f, 1f, 1f }));
            Assert.IsFalse(QuestLodAsset.ValidDetail(cells, null));
            Assert.IsFalse(QuestLodAsset.ValidDetail(cells, new float[3]));
            foreach (var bad in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 0f, .25f, 3f })
                Assert.IsFalse(QuestLodAsset.ValidDetail(cells, new[] { bad, 2f, 4f, 1f, 1f, 1f }));
            Assert.IsFalse(QuestLodAsset.ValidDetail(cells, new[] { 1f, 2f, 6f, 1f, 1f, 1f }));
            Assert.IsFalse(QuestLodAsset.ValidDetail(cells, new[] { 1f, 2f, 3f, 1f, 1f, 2f }));
        }

        [Test]
        public void RebakeResolvesMovedSourceAndLeavesPreviousSnapshotAlone()
        {
            var old = QuestLodBaker.BakeBinary(AssetDatabase.LoadAssetAtPath<TextAsset>(csvPath));
            string moved = folder + "/New.csv";
            Assert.IsEmpty(AssetDatabase.MoveAsset(csvPath, moved));
            Assert.AreEqual(moved, QuestLodBaker.CsvPath(old));
            File.WriteAllText(moved, Data.Replace("1,2,3,", "9,2,3,"));
            AssetDatabase.ImportAsset(moved, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var updated = QuestLodBaker.BakeBinary(old);
            Assert.AreNotEqual(AssetDatabase.GetAssetPath(old), AssetDatabase.GetAssetPath(updated));
            Assert.IsTrue(SplatCsvLoader.Load(old, out var original, out _, out _, out _, out _));
            Assert.IsTrue(SplatCsvLoader.Load(updated, out var latest, out _, out _, out _, out _));
            Assert.AreEqual(1, original[0].x);
            Assert.AreEqual(9, latest[0].x);
        }
    }
}
