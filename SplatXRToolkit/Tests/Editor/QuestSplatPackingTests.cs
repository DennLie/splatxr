using System;
using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestSplatPackingTests
    {
        [Test]
        public void LayoutPreservesReflectedCenterAndHdrColor()
        {
            var source = new QuestSplatData(new Vector3(12345.678f, -2f, 1e-10f),
                new Vector3(-0.125f, 4.25f, 42.5f), 0.875f, Vector3.zero, Vector3.zero);
            var p = new QuestPackedSplatData(source);
            Assert.AreEqual(32, QuestPackedSplatData.Stride);
            Assert.AreEqual(32, Marshal.SizeOf<QuestPackedSplatData>());
            Assert.AreEqual(16, Marshal.OffsetOf<QuestPackedSplatData>(nameof(p.BlueOpacity)).ToInt32());
            Assert.AreEqual((Vector3)source.CenterOpacity, p.Center);
            Assert.AreEqual(-0.125f, Low(p.RedGreen));
            Assert.AreEqual(4.25f, High(p.RedGreen));
            Assert.AreEqual(42.5f, Low(p.BlueOpacity));
            Assert.AreEqual(0.875f, High(p.BlueOpacity));
            Assert.AreEqual(0, Project(p, Vector3.one));
        }

        [Test]
        public void RoundingKeepsOneByteOpacityAtTheCutoffVisible()
        {
            const float cutoff = 1f / 255f;
            var visible = new QuestSplatData(default, default, cutoff, default, default);
            var hidden = new QuestSplatData(default, default, cutoff - 1e-7f, default, default);
            Assert.GreaterOrEqual(High(new QuestPackedSplatData(visible).BlueOpacity), cutoff);
            Assert.Less(High(new QuestPackedSplatData(hidden).BlueOpacity), cutoff);
        }

        [TestCase(1e-37f)]
        [TestCase(1e-30f)]
        [TestCase(1e-20f)]
        [TestCase(1e-10f)]
        [TestCase(1f)]
        [TestCase(1e10f)]
        [TestCase(1e24f)]
        [TestCase(1e35f)]
        public void ProjectionMatchesFullPrecisionInEveryExponentBin(float variance)
        {
            var source = new QuestSplatData(default, default, 1,
                new Vector3(4, 2, -1) * variance, new Vector3(5, 1.5f, 10.25f) * variance);
            var packed = new QuestPackedSplatData(source);
            foreach (var t in new[] { Vector3.right, Vector3.up, Vector3.forward, Vector3.one, new Vector3(2, 1, -3) })
            {
                Vector4 a = source.CovA, b = source.CovB;
                double expected = t.x * t.x * a.x + t.y * t.y * b.x + t.z * t.z * b.z +
                    2.0 * (t.x * t.y * a.y + t.x * t.z * a.z + t.y * t.z * b.y);
                Assert.AreEqual(expected, Project(packed, t), expected * 0.002);
            }
        }

        [Test]
        public void SingularPivotsPreserveThinSplatsWithoutDividingByZero()
        {
            var line = new QuestSplatData(default, default, 1, new Vector3(1, 2, -3), new Vector3(4, -6, 9));
            var yz = new QuestSplatData(default, default, 1, Vector3.zero, new Vector3(4, -2, 1));
            Assert.AreEqual(0, Project(new QuestPackedSplatData(line), new Vector3(2, 1, 0)));
            Assert.AreEqual(4, Project(new QuestPackedSplatData(line), Vector3.one));
            Assert.AreEqual(1, Project(new QuestPackedSplatData(yz), Vector3.one));
        }

        // Mirror the shader's unpackCholesky and evaluate |t L|^2 in double.
        private static double Project(QuestPackedSplatData p, Vector3 t)
        {
            uint x = p.L00L10, y = p.L11L20, z = p.L22L21;
            uint bin = ((x >> 15) & 1u) | ((y >> 14) & 2u) | ((z >> 13) & 4u);
            double scale = Math.Pow(2, 18.0 * bin - 72);
            double u = (t.x * Low(x & 0x7fff) + t.y * High(x) + t.z * High(y)) * scale;
            double v = (t.y * Low(y & 0x7fff) + t.z * High(z)) * scale;
            double w = t.z * Low(z & 0x7fff) * scale;
            return u * u + v * v + w * w;
        }

        private static float Low(uint pair) => Mathf.HalfToFloat((ushort)(pair & 0xffff));
        private static float High(uint pair) => Mathf.HalfToFloat((ushort)(pair >> 16));
    }
}
