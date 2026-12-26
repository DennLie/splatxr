using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SplatXR.Tests
{
    internal sealed class QuestPortalCameraTests
    {
        [TestCase(-.029f, -2f)]
        [TestCase(.029f, 2f)]
        [TestCase(-.035f, 0f)]
        [TestCase(.035f, 0f)]
        public void PortalViewRemainsAlignedToTheRenderedEye(float offset, float yaw)
        {
            var head = Matrix4x4.TRS(new Vector3(3.2f, 1.67f, -7.3f),
                Quaternion.Euler(5, 135, 14), Vector3.one);
            var expected = head * Matrix4x4.TRS(new Vector3(offset, .001f, -.002f),
                Quaternion.Euler(0, yaw, 0), Vector3.one);
            var view = Matrix4x4.Scale(new Vector3(1, 1, -1)) * expected.inverse;
            Assert.IsTrue(BlendingPortalCamera.TryEyePose(view, out var position, out var rotation));
            var obj = new GameObject("Portal matrix", typeof(Camera));
            try
            {
                var camera = obj.GetComponent<Camera>();
                camera.enabled = false;
                obj.transform.SetPositionAndRotation(position, rotation);
                var actual = camera.worldToCameraMatrix;
                for (int i = 0; i < 16; ++i) Assert.AreEqual(view[i], actual[i], .00002f, "index " + i);
            }
            finally
            {
                Object.DestroyImmediate(obj);
            }
        }

        [Test]
        public void PortalViewRejectsSingularNonRigidAndInvalidMatrices()
        {
            bool Try(Matrix4x4 m) => BlendingPortalCamera.TryEyePose(m, out _, out _);
            Assert.IsFalse(Try(default));
            Assert.IsFalse(Try(Matrix4x4.identity));
            var matrix = Matrix4x4.Scale(new Vector3(1, 1, -1));
            matrix.m10 = .05f;
            Assert.IsFalse(Try(matrix));
            matrix.m10 = 0;
            matrix.m21 = float.NaN;
            Assert.IsFalse(Try(matrix));
            matrix.m21 = 0;
            matrix.m03 = float.PositiveInfinity;
            Assert.IsFalse(Try(matrix));
            matrix.m03 = 0;
            matrix.m30 = .5f;
            Assert.IsFalse(Try(matrix));
        }

        [TestCase(false, true, 1042, 1092, 488, 512)]
        [TestCase(true, false, 1042, 1092, 1680, 1760)]
        [TestCase(true, true, 0, 0, 1680, 1760)]
        [TestCase(true, true, 1042, 1092, 1042, 1092)]
        [TestCase(true, true, 1344, 1408, 1344, 1408)]
        public void PortalViewRespectsAnExplicitResolutionMode(bool xr, bool match,
            int w, int h, int wantW, int wantH)
        {
            Assert.AreEqual(new Vector2Int(wantW, wantH), BlendingPortalCamera.TargetSize(xr, match, w, h));
        }
    }
}
