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
