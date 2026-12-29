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
