using System;
using System.IO;
using NUnit.Framework;

namespace SplatXR.Tests
{
    public class QuestSceneBakerWindowTests
    {
        [Test]
        public void AcceptsDocumentedSourceFormats()
        {
            foreach (string ext in new[] { ".PLY", ".splat", ".Csv", ".bytes", ".TB29", ".TbSh" })
                Assert.IsTrue(QuestSceneBakerWindow.Supported("source" + ext));
            Assert.IsFalse(QuestSceneBakerWindow.Supported("source.sxrq"));
            Assert.IsFalse(QuestSceneBakerWindow.Supported("source.ply.meta"));
        }

        [Test]
        public void RejectsAssetAndPackageTreesButAllowsBuildAndExternalFolders()
        {
            string project = Path.GetFullPath("Project");
            bool Allowed(string child) => QuestSceneBakerWindow.OutputAllowed(Path.Combine(project, child), project);
            Assert.IsFalse(QuestSceneBakerWindow.OutputAllowed("", project));
            Assert.IsFalse(Allowed("Assets"));
            Assert.IsFalse(Allowed("Assets/Subdir/"));
            Assert.IsFalse(Allowed("Packages"));
            Assert.IsFalse(Allowed("Build/../Packages/Library"));
            Assert.IsTrue(Allowed("Build/QuestScenes"));
            Assert.IsTrue(Allowed("AssetsExport"));
            Assert.IsTrue(Allowed("../Outputs"));
        }

        [Test]
        public void AvoidsViewAndColorSiblingsWithCaseInsensitiveNames()
        {
            string folder = Path.Combine(Path.GetTempPath(), $"QuestWindow_{Guid.NewGuid():N}");
            Directory.CreateDirectory(folder);
            try
            {
                string view = Path.Combine(folder, "room.1.sxrv");
                File.WriteAllText(view, "keep");
                Directory.CreateDirectory(Path.Combine(folder, "ROOM.1 (2).SXRV"));
                File.WriteAllText(Path.Combine(folder, "Room.1 (3).SXRH"), "keep");
                File.WriteAllText(Path.Combine(folder, "ROOM.1 (4).SXRQ"), "keep");
                File.WriteAllText(Path.Combine(folder, "room.1 (5).sxrv.part"), "temporary");
                string next = QuestSceneBakerWindow.AvailablePath(folder, "room.1.ply");
                Assert.AreEqual("room.1 (5).sxrq", Path.GetFileName(next));
                Assert.AreEqual("keep", File.ReadAllText(view));
            }
            finally { Directory.Delete(folder, true); }
        }

        [TestCase(".hidden.splat", "Scan.hidden.sxrq")]
        [TestCase(".ply", "Scan.sxrq")]
        public void DotSourcesProduceVisibleSceneNames(string source, string expected)
        {
            string folder = Path.Combine(Path.GetTempPath(), $"QuestWindow_{Guid.NewGuid():N}");
            Directory.CreateDirectory(folder);
            try
            {
                string name = Path.GetFileName(QuestSceneBakerWindow.AvailablePath(folder, source));
                Assert.AreEqual(expected, name);
                Assert.IsTrue(QuestSceneLibrary.ValidName(name));
                // Check the actual filename used by the catalog, including collisions.
                File.WriteAllText(Path.Combine(folder, name), "reserved");
                QuestSceneCatalogEditor.FindFiles(folder, out var names);
                CollectionAssert.AreEqual(new[] { name }, names);
                string next = QuestSceneBakerWindow.AvailablePath(folder, source);
                Assert.AreEqual(Path.GetFileNameWithoutExtension(expected) + " (2).sxrq", Path.GetFileName(next));
            }
            finally { Directory.Delete(folder, true); }
        }

        [Test]
        public void SameNameSourcesSkipExistingFilesAndDirectories()
        {
            string folder = Path.Combine(Path.GetTempPath(), $"QuestWindow_{Guid.NewGuid():N}");
            Directory.CreateDirectory(folder);
            string Next(string name) => QuestSceneBakerWindow.AvailablePath(folder, name);
            try
            {
                string first = Next("room.ply");
                Assert.AreEqual("room.sxrq", Path.GetFileName(first));
                File.WriteAllText(first, "keep");
                string second = Next("room.splat");
                Assert.AreEqual("room (2).sxrq", Path.GetFileName(second));
                Directory.CreateDirectory(second);
                Assert.AreEqual("room (3).sxrq", Path.GetFileName(Next("room.csv")));
                Assert.AreEqual("keep", File.ReadAllText(first));
            }
            finally { Directory.Delete(folder, true); }
        }
    }
}
