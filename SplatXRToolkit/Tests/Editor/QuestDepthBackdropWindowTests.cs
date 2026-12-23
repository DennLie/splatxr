using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestDepthBackdropWindowTests
    {
        private static QuestSplatData Original(float z, float opacity = 1f) =>
            new QuestSplatData(new Vector3(1, 2, z), new Vector3(.3f, .4f, .5f), opacity,
                new Vector3(1, .2f, .1f), new Vector3(2, .4f, 3));

        [Test]
        public void NearPackageKeepsEveryOriginalBelowTheSplitExactlyOnce()
        {
            var source = new[] { Original(6), Original(-2, 0), Original(10), Original(5.999f, .001f), Original(0) };
            var copy = (QuestSplatData[])source.Clone();
            var near = QuestDepthBackdropWindow.NearOnly(source, 6);
            CollectionAssert.AreEqual(new[] { copy[1], copy[3], copy[4] }, near);
            using var stream = new MemoryStream();
            QuestDepthBackdropWindow.WriteNear(stream, near, null);
            stream.Position = 0;
            var scene = QuestScenePackage.Read(stream);
            Assert.AreEqual(near.Length, scene.OriginalCount);
            CollectionAssert.AreEquivalent(new[] { 0, 1, 2 }, scene.SourceIds);
            for (int i = 0; i < near.Length; ++i)
                Assert.AreEqual(new QuestPackedSplatData(near[scene.SourceIds[i]]), scene.Records[i]);
            CollectionAssert.AreEqual(copy, source);
        }

        [Test]
        public void AllFarNeedsNoPackageAndAllNearNeedsAnotherDepth()
        {
            var source = new[] { Original(6), Original(12) };
            Assert.IsEmpty(QuestDepthBackdropWindow.NearOnly(source, 6));
            Assert.Throws<InvalidDataException>(() => QuestDepthBackdropWindow.NearOnly(source, 13));
        }

        [Test]
        public void EffectBoxWinsOverDepthIncludingBothFacesAndLeavesOriginalsUnchanged()
        {
            var source = new[] { Original(8), Original(6), Original(4), Original(3.9f), Original(8.1f), Original(0) };
            var copy = (QuestSplatData[])source.Clone();
            // The source constructor reflects X before the box is evaluated.
            Assert.AreEqual(-1f, source[0].CenterOpacity.x);
            var box = new Bounds(new Vector3(-1, 2, 6), new Vector3(2, 2, 4));
            var (near, effect) = QuestDepthBackdropWindow.SplitLive(source, 6, box);
            CollectionAssert.AreEqual(new[] { copy[3], copy[5] }, near);
            CollectionAssert.AreEqual(new[] { copy[0], copy[1], copy[2] }, effect);
            for (int i = 0; i < source.Length; i++)
                Assert.AreEqual(i == 4, QuestDepthBackdropWindow.IsStatic(source[i].CenterOpacity, 6, box));
            CollectionAssert.AreEqual(copy, source);
        }

        [Test]
        public void InvalidEmptyAndAllLiveRegionsAreRejected()
        {
            var source = new[] { Original(8), Original(4) };
            var box = new Bounds(new Vector3(-1, 2, 8), Vector3.one);
            Assert.Throws<InvalidDataException>(() => QuestDepthBackdropWindow.SplitLive(source, 6, box));
            Assert.Throws<InvalidDataException>(() =>
                QuestDepthBackdropWindow.SplitLive(source, 6, new Bounds(Vector3.zero, Vector3.one)));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                QuestDepthBackdropWindow.SplitLive(source, 6, new Bounds(Vector3.zero, Vector3.zero)));
            Assert.IsFalse(QuestDepthBackdropWindow.ValidBox(new Bounds(Vector3.one, new Vector3(1, 1, -2))));
            Assert.IsFalse(QuestDepthBackdropWindow.ValidBox(new Bounds(new Vector3(float.NaN, 0, 0), Vector3.one)));
        }

        [Test]
        public void EffectAndNearPackagesPublishTogetherWithoutOverwritingExistingFiles()
        {
            string dir = Path.Combine(Path.GetTempPath(), "SplatXR-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string a = Path.Combine(dir, "near.sxrq"), b = Path.Combine(dir, "effect.sxrq");
            var near = new[] { Original(1) };
            var effect = new[] { Original(8), Original(9) };
            try
            {
                string nearId = null, effectId = null;
                void Publish(Action bake) => QuestDepthBackdropWindow.Publish(a, near, b, effect, (n, e) =>
                {
                    nearId = n;
                    effectId = e;
                    bake();
                }, null);
                Assert.Throws<OperationCanceledException>(() => Publish(() => throw new OperationCanceledException()));
                Assert.IsEmpty(Directory.GetFiles(dir));
                File.WriteAllText(b, "existing");
                Assert.Throws<IOException>(() => Publish(() => { }));
                CollectionAssert.AreEqual(new[] { b }, Directory.GetFiles(dir));
                Assert.AreEqual("existing", File.ReadAllText(b));
                File.Delete(b);
                Publish(() =>
                {
                    Assert.IsFalse(File.Exists(a));
                    Assert.IsFalse(File.Exists(b));
                });
                using var liveStream = File.OpenRead(a);
                using var fxStream = File.OpenRead(b);
                var live = QuestScenePackage.Read(liveStream);
                Assert.AreEqual(1, live.OriginalCount);
                StringAssert.IsMatch("^[0-9a-f]{64}$", nearId);
                StringAssert.IsMatch("^[0-9a-f]{64}$", effectId);
                Assert.AreNotEqual(nearId, effectId);
                Assert.AreEqual(nearId, live.ContentId);
                var package = QuestScenePackage.Read(fxStream);
                Assert.AreEqual(effectId, package.ContentId);
                Assert.AreEqual(2, package.OriginalCount);
                for (int i = 0; i < package.OriginalCount; i++)
                    Assert.AreEqual(new QuestPackedSplatData(effect[package.SourceIds[i]]), package.Records[i]);
                Assert.IsEmpty(Directory.GetFiles(dir, "*.part"));
            }
            finally
            {
                File.Delete(a);
                File.Delete(b);
                Directory.Delete(dir);
            }
        }

        [TestCase(0, 0, 1, 0)]
        [TestCase(1, 0, -1, 0)]
        [TestCase(2, 0, 0, 1)]
        public void CameraInverseActsAfterTheUsualXReflection(int axis, int x, int y, int z)
        {
            Vector3 angles = new Vector3(13, 61, -17), shift = new Vector3(4, -2, 7);
            var aligned = QuestDepthBackdropWindow.Alignment(axis, shift, angles);
            var point = aligned.rotation * new Vector3(x, y, z) + aligned.translation;
            point.x *= -1f;
            shift.x *= -1f;
            var expected = Quaternion.Inverse(Quaternion.Euler(angles)) * (Vector3.up + shift);
            Assert.Less((point - expected).magnitude, .00001f);
        }

        [Test]
        public void OptionalDetailViewKeepsCustomAnglesAndReportsRawTextureSizes()
        {
            Assert.AreEqual((110f, 75f), QuestDepthBackdropWindow.InitialFields(75f));
            Assert.AreEqual(92f, QuestDepthBackdropWindow.InitialFields(92f).outer);
            Assert.AreEqual(25f, QuestDepthBackdropWindow.InitialFields(25f).inner);
            Assert.AreEqual(35684352L, QuestDepthBackdropWindow.TextureBytes(1056, false));
            Assert.AreEqual(71368704L, QuestDepthBackdropWindow.TextureBytes(1056, true));
            Assert.AreEqual(256L * 1024 * 1024, QuestDepthBackdropWindow.TextureBytes(2048, true));
        }

        [Test]
        public void ZeroDisablesTheDetailViewAndEnabledValuesMustFitInsideTheOuterView()
        {
            Assert.True(QuestDepthBackdropWindow.ValidDetailFov(0, 25));
            Assert.True(QuestDepthBackdropWindow.ValidDetailFov(25, 25.01f));
            foreach (float invalid in new[] { -1f, 24.9f, 90f, 91f, float.NaN, float.PositiveInfinity })
            {
                Assert.False(QuestDepthBackdropWindow.ValidDetailFov(invalid, 90));
                Assert.Throws<ArgumentOutOfRangeException>(() => QuestDepthBackdropBaker.Bake(
                    new[] { Original(8) }, "", 2, new Vector3(4, 8, 16), 90, 256, .064f, null, detailFov: invalid));
            }
        }

        [Test]
        public void SquareCaptureLimitsAndDepthOrderAreChecked()
        {
            bool Valid(float x = 6, float y = 8, float fov = 75, int size = 1056, float eyes = .064f) =>
                QuestDepthBackdropWindow.ValidSettings(6, new Vector3(x, y, 16), fov, size, eyes);
            Assert.IsTrue(Valid(fov: 25, size: 256));
            Assert.IsTrue(Valid(fov: 130, size: 2048, eyes: .2f));
            Assert.IsFalse(Valid(x: 5.9f));
            Assert.IsFalse(Valid(y: 6));
            Assert.IsFalse(Valid(y: 16));
            Assert.IsFalse(Valid(eyes: 0));
            Assert.IsFalse(Valid(size: 2049));
            Assert.IsFalse(Valid(fov: float.NaN));
        }
    }
}
