using System;
using System.IO;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using Plan = SplatXR.QuestDetailViewBaker.Plan;
using Pose = SplatXR.QuestDetailViewBaker.Pose;

namespace SplatXR.Tests
{
    internal sealed class QuestDetailBakerTests
    {
        private string folder, package, output, id;
        private const int N = 2049;

        [SetUp]
        public void SetUp()
        {
            folder = Path.Combine(Path.GetTempPath(), "SplatXRDetail_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            package = Path.Combine(folder, "scene.sxrq");
            output = Path.ChangeExtension(package, ".sxrv");
            var data = new QuestSplatData[N];
            for (int i = 0; i < N; ++i)
            {
                var point = new Vector3((i % 41 - 20) * .043f, (i / 41 % 39 - 19) * .041f, 1.9f + .3f * (i % 3));
                var rgb = new Vector3(i % 2, (i % 27) / 26f, .32f);
                data[i] = new QuestSplatData(point, rgb, .78f, new Vector3(.001f, 0, 0),
                    new Vector3(.001f, 0, .001f));
            }
            var tree = QuestLodBuilder.Build(data);
            using var stream = new FileStream(package, FileMode.CreateNew, FileAccess.Write);
            id = QuestScenePackage.Write(stream, data, tree, QuestLodDetail.Bake(data, tree));
        }

        [TearDown]
        public void TearDown()
        {
            if (package != null) File.Delete(package);
            if (output != null) File.Delete(output);
            if (folder != null && Directory.Exists(folder)) Directory.Delete(folder);
        }

        private static Plan Inputs(float x = 0, float yaw = 0, double cap = 0) =>
            new Plan(new Pose { Position = new Vector3(x, 0, 0), Euler = Vector3.up * yaw },
                85, 256, 256, .064f, .05f, 500, .1f, .12f, 5, 720, 1400, cap);

        [Test]
        public void TwoViewsReadBackAndDoNotModifyTheSource()
        {
            byte[] initial = File.ReadAllBytes(package);
            var results = QuestDetailViewBaker.Export(package, new[] { Inputs(), Inputs(.12f, 5) }, false);
            CollectionAssert.AreEqual(initial, File.ReadAllBytes(package));
            using var stream = File.OpenRead(output);
            var baked = QuestDetailViews.Read(stream, id, N);
            Assert.AreEqual(2, baked.Items.Length);
            for (int i = 0; i < 2; ++i)
            {
                var item = baked.Items[i];
                var report = results[i];
                Assert.IsTrue(report.AutoBudgetApplied);
                Assert.Greater(report.EffectiveDiskBudget, 0);
                Assert.LessOrEqual(report.EstimatedDiskPixels, report.EffectiveDiskBudget + .001);
                Assert.LessOrEqual(item.Ids.Length, 720);
                Assert.Greater(item.Ids.Length, 0);
                Assert.AreEqual(item.Ids.Length, report.OriginalCount + item.ProxyCount);
                Assert.AreEqual(report.ProxyCount, item.ProxyCount);
                CollectionAssert.AreEqual(report.SpatialIds, item.Ids);
            }
        }

        [Test]
        public void ResultsDoNotDependOnThePrecedingPoseOrOnOutputReplacement()
        {
            var a = Inputs(.04f, 2, 1e8);
            var b = Inputs(-.1f, -3);
            var initial = QuestDetailViewBaker.Export(package, new[] { a }, false)[0];
            Assert.IsFalse(initial.AutoBudgetApplied);
            Assert.AreEqual(1e8, initial.EffectiveDiskBudget);
            byte[] bytes = File.ReadAllBytes(output);
            var second = QuestDetailViewBaker.Export(package, new[] { b, a }, true);
            CollectionAssert.AreEqual(initial.SpatialIds, second[1].SpatialIds);
            QuestDetailViewBaker.Export(package, new[] { a }, true);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(output));
        }

        [Test]
        public void ExistingCompanionSurvivesFailureAndCancellation()
        {
            var plans = new[] { Inputs() };
            byte[] before = { 1, 2, 3 };
            File.WriteAllBytes(output, before);
            Assert.Throws<IOException>(() => QuestDetailViewBaker.Export(package, plans, false));
            using var cancel = new CancellationTokenSource();
            Assert.Catch<OperationCanceledException>(() => QuestDetailViewBaker.Export(package, plans, true,
                (step, t) => { if (t > .15f) cancel.Cancel(); }, cancel.Token));
            Assert.Throws<InvalidOperationException>(() => QuestDetailViewBaker.Export(package,
                new[] { Inputs(0, 180f) }, true));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(output));
            Assert.AreEqual(2, Directory.GetFiles(folder).Length);
        }

        [Test]
        public void RespectsScratchLimitBeforeProducingAnOutput()
        {
            var plan = Inputs();
            plan.Settings.MaxScratchMiB = 1;
            Assert.Throws<InvalidOperationException>(() =>
                QuestDetailViewBaker.Export(package, new[] { plan }, false));
            Assert.IsFalse(File.Exists(output));
            Assert.AreEqual(1, Directory.GetFiles(folder).Length);
        }

        [Test]
        public void OddResolutionAndExplicitCoverageChecksKeepBlocksDisjoint()
        {
            var plan = new Plan(new Pose(), 85, 251, 247, .064f, .05f, 500, .1f, .12f, 5, 720, 1400);
            var result = QuestDetailViewBaker.Export(package, new[] { plan }, false)[0];
            Assert.AreEqual(QuestAnchorFit.ProfileId, result.Profile);
            Assert.Greater(result.ExpandedBlocks, 0);
            Assert.GreaterOrEqual(result.ExpandedGroups, result.ExpandedBlocks);
            Assert.LessOrEqual(result.ExpandedGroups, 4 * result.ExpandedBlocks);
            Assert.AreEqual(result.ProxyCount, QuestAnchorBlocks.Validate(N, result.SpatialIds));
            Assert.LessOrEqual(result.Count, 720);
            Assert.LessOrEqual(result.EstimatedDiskPixels, result.EffectiveDiskBudget + .001);
        }

        [Test]
        public void DoesNotAcceptInvalidProjectionOrNonPackageInput()
        {
            Assert.Throws<ArgumentException>(() => Inputs(float.NaN));
            Assert.Throws<ArgumentException>(() => Inputs(yaw: float.PositiveInfinity));
            Assert.Throws<ArgumentException>(() => Inputs(cap: -10));
            Assert.Throws<ArgumentException>(() => QuestDetailViewBaker.Export(output, new[] { Inputs() }, false));
            Assert.Throws<ArgumentException>(() => QuestDetailViewBaker.Export(package, Array.Empty<Plan>(), false));
            Assert.IsFalse(File.Exists(output));
        }
    }
}
