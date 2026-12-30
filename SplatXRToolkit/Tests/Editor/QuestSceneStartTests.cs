using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestSceneStartTests
    {
        private const uint Solid = 0x3c000000;

        [Test]
        public void OpacityThresholdMatchesThePackedBaseShader()
        {
            foreach (float t in new[] { 0f, .003f, 1f / 255, .01f, .05f, .25f, .9f, .95f, .998f, 1f })
            {
                ushort first = QuestSceneStart.AlphaFloor(t);
                if (first <= 0x3c00) Assert.GreaterOrEqual(Mathf.HalfToFloat(first) * t, 1f / 255f);
                Assert.Less(Mathf.HalfToFloat((ushort)(first - 1)) * t, 1f / 255f);
            }
            Assert.Greater(QuestSceneStart.AlphaFloor(float.NaN), 0x3c00);
            Assert.Greater(QuestSceneStart.AlphaFloor(float.PositiveInfinity), 0x3c00);
            Assert.AreEqual(0x1c05, QuestSceneStart.AlphaFloor(1f));
        }

        [Test]
        public void FirstOrderMaskReusesThePermutationScratchWithoutStaleBits()
        {
            var bits = new uint[] { uint.MaxValue, uint.MaxValue, uint.MaxValue };
            var s = new QuestSceneStart.Samples();
            s.Begin(33, bits);
            for (int i = 0; i < 96; ++i)
            {
                Assert.IsFalse(s.Passes(i));
                bool opaque = i == 31 || i == 32 || i == 43 || i == 95;
                s.Observe(i, opaque ? Solid : 0x1c04ffff);
                Assert.AreEqual(opaque, s.Passes(i));
            }
            Assert.AreEqual(0x80000000u, bits[0]);
            Assert.AreEqual(0x801u, bits[1]);
            Assert.AreEqual(0x80000000u, bits[2]);
        }

        [Test]
        public void AnOpaqueReplacementCannotStandInForAnInvisibleSource()
        {
            var s = new QuestSceneStart.Samples();
            s.Begin(3, new uint[1]);
            s.Observe(0, 0);
            s.Observe(3, Solid);
            Assert.IsTrue(s.Passes(3));
            Assert.Throws<InvalidDataException>(() => s.Choose(new Vector3[4], null));
        }

        private static QuestSceneStart.Samples Observe(Vector3[] points, uint opacity = Solid)
        {
            var samples = new QuestSceneStart.Samples();
            samples.Begin(points.Length);
            for (int i = 0; i < points.Length; ++i) samples.Observe(i, opacity);
            return samples;
        }

        [Test]
        public void IgnoreTransparentSamplesAndRetainTheFirstPackedAlphaAboveCutoff()
        {
            var p = new[] { Vector3.forward, new Vector3(21, 1, -3) };
            var samples = Observe(p, 0x1c04ffff);
            Assert.Throws<InvalidDataException>(() => samples.Choose(p, null));
            samples.Observe(1, 0x1c050000);
            var view = samples.Choose(p, null);
            Assert.AreEqual(p[1], view.Probe);
            Assert.Less(view.Eye.z, view.Probe.z);
            Assert.AreEqual(view.Probe.x, view.Eye.x);
        }

        [Test]
        public void AViewWithinTheScanIsPreferredAndTheHorizonStaysLevel()
        {
            var p = new[] { new Vector3(7, 0, 4), Vector3.forward };
            var side = new QuestDetailView(new Vector3(5, 0, 4), Quaternion.Euler(12, 90, 8),
                85, 129, 129, .064f, .01f, 1300, .11f, 6, 1000, 2, new[] { 0 });
            var views = new QuestDetailViews(new string('a', 64), 2, new[] { side });
            var view = Observe(p).Choose(p, views);
            Assert.AreEqual(side.Position, view.Eye);
            Assert.AreEqual(p[0], view.Probe);
            Assert.That((view.Forward - Vector3.right).magnitude, Is.LessThan(.0001f));
        }

        [Test]
        public void EmptyPreparedViewDoesNotOverrideAnAlreadyUsableOrigin()
        {
            var p = new[] { new Vector3(0, 0, 1), new Vector3(.1f, 0, 1) };
            var side = new QuestDetailView(100 * Vector3.up, Quaternion.identity,
                85, 129, 129, .064f, .01f, 1300, .11f, 6, 1000, 2, new[] { 0 });
            var views = new QuestDetailViews(new string('b', 64), 2, new[] { side });
            var view = Observe(p).Choose(p, views);
            Assert.AreEqual(Vector3.zero, view.Eye);
            Assert.AreEqual(p[0], view.Probe);
        }

        [Test]
        public void TwoExtremePositionsDoNotChooseTheEntry()
        {
            var points = new Vector3[100];
            for (int i = 0; i < points.Length; ++i) points[i] = new Vector3(55 + i * .005f, 4, -1);
            points[0] = Vector3.forward;
            points[99] = new Vector3(100000f, 0, 0);
            var view = Observe(points).Choose(points, null);
            Assert.That(view.Probe.x, Is.InRange(55.1f, 55.4f));
            Assert.AreEqual(view.Probe.x, view.Eye.x);
            Assert.AreEqual(4, view.Eye.y);
            Assert.That(view.Probe.z - view.Eye.z, Is.InRange(.85f, 1.5f));
        }

        [Test]
        public void OneOpaqueOriginalAtTheTailSurvivesLargeTransparentGaps()
        {
            var points = new Vector3[QuestSceneStart.Samples.Limit * 3 + 1];
            var samples = Observe(points, 0u);
            points[points.Length - 1] = new Vector3(80, 10, 2);
            samples.Observe(points.Length - 1, Solid);
            Assert.AreEqual(points[points.Length - 1], samples.Choose(points, null).Probe);
        }

        [Test]
        public void FrameFallsBackToARealPointWhenTheGeometricCentreIsEmpty()
        {
            var p = new[] { new Vector3(-3, 0, 0), new Vector3(3, 0, 0) };
            var view = Observe(p).Choose(p, null);
            CollectionAssert.Contains(p, view.Probe);
            Assert.AreEqual(view.Forward, Vector3.forward);
            Assert.Greater(view.Probe.z - view.Eye.z, 6);
        }
    }
}
