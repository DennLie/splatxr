using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestSplatDataTests
    {
        [Test]
        public void PackedRecordMatchesShaderStrideAndReflectsCovariance()
        {
            var data = new QuestSplatData(new Vector3(1, 2, 3), Vector3.right, 0.75f,
                new Vector3(4, 1, -2), new Vector3(5, 3, 9));
            Assert.AreEqual(64, Marshal.SizeOf<QuestSplatData>());
            Assert.AreEqual(new Vector4(-1, 2, 3, 0.75f), data.CenterOpacity);
            Assert.AreEqual(new Vector4(1, 0, 0, 0), data.Color);
            Assert.AreEqual(new Vector4(4, -1, 2, 0), data.CovA);
            Assert.AreEqual(new Vector4(5, 3, 9, 0), data.CovB);
            Assert.AreEqual(12f, data.Radius, 0.0001f);
        }

        [Test]
        public void DrawBoundsEncloseAllTransformedCornersWithPadding()
        {
            var bounds = new Bounds(Vector3.one, new Vector3(6, 8, 2));
            var transform = Matrix4x4.TRS(Vector3.up, Quaternion.Euler(12, 35, 18), new Vector3(-2, 1, 4));
            var world = QuestSplatRenderer.WorldBounds(bounds, transform, 0.1f);
            for (int i = 0; i < 8; ++i)
            {
                var corner = new Vector3((i & 1) == 0 ? bounds.min.x : bounds.max.x,
                    (i & 2) == 0 ? bounds.min.y : bounds.max.y, (i & 4) == 0 ? bounds.min.z : bounds.max.z);
                Vector3 p = transform.MultiplyPoint3x4(corner);
                Assert.IsTrue(world.Contains(p + Vector3.one * 0.099f));
                Assert.IsTrue(world.Contains(p - Vector3.one * 0.099f));
            }
        }
    }
}
