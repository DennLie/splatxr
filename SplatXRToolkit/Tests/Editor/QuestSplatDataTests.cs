using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestSplatDataTests
    {
        [Test]
        public void PulseEnvelopeDoesNotDependOnPhaseOrMaterialScale()
        {
            var shader = Shader.Find("SplatXR/SplatEffectPulse");
            Assert.IsNotNull(shader);
            var source = new Material(shader);
            try
            {
                QuestSplatRenderer.Motion Capture() =>
                    QuestSplatRenderer.Motion.Capture(QuestSplatRenderer.Effect.Pulse, source);
                source.SetFloat("_EffectActive", .5f);
                source.SetFloat("_EffectTime", .25f);
                source.SetFloat("_InflationIntensity", 2f);
                Assert.AreEqual(QuestSplatRenderer.Effect.Static, Capture().Kind);
                source.SetFloat("_EffectActive", 1f);
                var motion = Capture();
                Assert.AreEqual(QuestSplatRenderer.Effect.Pulse, motion.Kind);
                Assert.AreEqual(1.6f, motion.RadiusScale, 1e-6f);
                foreach (float t in new[] { -.25f, 0f, .75f, 1f, 1.25f })
                {
                    source.SetFloat("_EffectTime", t);
                    source.SetFloat("_ScaleFactor", t);
                    Assert.IsTrue(motion.Matches(Capture()));
                    Assert.AreEqual(.2f, motion.PulsePadding(Matrix4x4.identity), 1e-5f);
                }
                source.SetFloat("_InflationIntensity", .5f);
                Assert.IsFalse(motion.Matches(Capture()));
                Assert.AreEqual(1.15f, Capture().RadiusScale, 1e-6f);
                source.SetFloat("_EffectActive", 0f);
                Assert.AreEqual(QuestSplatRenderer.Effect.Static, Capture().Kind);
            }
            finally { Object.DestroyImmediate(source); }
        }

        [Test]
        public void PulseEnclosesDisplacedSupportThroughScaleReflectionAndShear()
        {
            var motion = new QuestSplatRenderer.Motion(QuestSplatRenderer.Effect.Pulse, pulseIntensity: 2f);
            var model = Matrix4x4.TRS(Vector3.up, Quaternion.Euler(12, 35, 18), new Vector3(-2, 1, 4));
            model.m01 += .7f;
            var rest = new Bounds(new Vector3(3, -2, 1), Vector3.one * .5f);
            foreach (float scale in new[] { 0f, .01f, -3f })
            {
                var matrix = model * Matrix4x4.Scale(Vector3.one * scale);
                float padding = motion.PulsePadding(model);
                var expanded = QuestSplatRenderer.WorldBounds(rest, matrix, padding, motion);
                for (int i = 0; i < 8; ++i)
                {
                    var sign = new Vector3((i & 1) == 0 ? 1 : -1,
                        (i & 2) == 0 ? 1 : -1, (i & 4) == 0 ? 1 : -1);
                    Vector3 scaled = scale * rest.center;
                    Vector3 axis = scaled.magnitude < .001f ? Vector3.up : scaled.normalized;
                    foreach (float wave in new[] { -2f, 2f })
                    {
                        Vector3 point = scaled + axis * (.1f * wave) +
                            Vector3.Scale(sign, rest.extents) * (scale * (1f + .3f * wave));
                        Assert.IsTrue(expanded.Contains(model.MultiplyPoint3x4(point)));
                    }
                }
            }
        }

        [Test]
        public void PulseUsesBothRadiusAndDisplacementInStereoUnion()
        {
            var motion = new QuestSplatRenderer.Motion(QuestSplatRenderer.Effect.Pulse, pulseIntensity: 2f);
            var selection = new QuestSplatSelection(new[] { new Vector3(-.34f, 0, 0) }, new[] { .1f });
            var left = new[] { new Plane(Vector3.right, -1) };
            var right = new[] { new Plane(Vector3.right, 0) };
            int Run(float pad, float scale) => selection.Select(Matrix4x4.identity, Vector3.zero, left, right,
                pad, false, default, default, Quaternion.identity, radiusScale: scale);
            float margin = motion.PulsePadding(Matrix4x4.identity);
            Assert.AreEqual(0, Run(margin, 1f));
            Assert.AreEqual(0, Run(0f, motion.RadiusScale));
            Assert.AreEqual(1, Run(margin, motion.RadiusScale));
            Assert.AreEqual(0, Run(0f, 1f));
        }

        [Test]
        public void DirectionalMotionExpandsOnlyAffectedFrustumPlanes()
        {
            var motion = new QuestSplatRenderer.Motion(QuestSplatRenderer.Effect.Rain,
                Vector3.zero, 5f, .2f, .25f);
            var planes = new[] { new Plane(Vector3.up, 1f), new Plane(Vector3.down, 2f),
                new Plane(Vector3.right, 3f) };
            motion.Expand(planes);
            Assert.AreEqual(6f + Mathf.Sqrt(8f) * .25f, planes[0].distance, 1e-5f);
            Assert.AreEqual(2f + Mathf.Sqrt(8f) * .25f, planes[1].distance, 1e-5f);
            Assert.AreEqual(3f, planes[2].distance);
            Assert.AreEqual(1f, motion.RadiusScale);
        }

        [Test]
        public void RainSupportsReversedHeightScaleAndStreakThroughShear()
        {
            var motion = new QuestSplatRenderer.Motion(QuestSplatRenderer.Effect.Rain,
                new Vector3(-2, 1, 3), -4f, 1.8f, .23f);
            var bounds = new Bounds(Vector3.one, new Vector3(6, 8, 2));
            var transform = Matrix4x4.TRS(Vector3.up, Quaternion.Euler(12, 35, 18), new Vector3(-2, 1, 4));
            transform.m01 += .7f;
            Bounds result = QuestSplatRenderer.WorldBounds(bounds, transform, .001f, motion);
            for (int i = 0; i < 32; ++i)
            {
                var sign = new Vector3((i & 1) == 0 ? 1 : -1,
                    (i & 2) == 0 ? 1 : -1, (i & 4) == 0 ? 1 : -1);
                Vector3 p = bounds.center + Vector3.Scale(sign, bounds.extents) * 1.8f;
                Vector3 w = transform.MultiplyPoint3x4(p);
                if ((i & 8) != 0) w += motion.Offset;
                w += (i & 16) != 0 ? motion.Extension : -motion.Extension;
                Assert.IsTrue(result.Contains(w), $"Corner {i}");
            }
        }

        [Test]
        public void EnlargedRainSupportSurvivesBlockAndSplatTestsAndResets()
        {
            var selection = new QuestSplatSelection(new[] { new Vector3(-1.5f, 0, 0) }, new[] { 1f });
            var left = new[] { new Plane(Vector3.right, 0f) };
            int Run(float scale) => selection.Select(Matrix4x4.identity, Vector3.zero, left, null,
                0, false, default, default, Quaternion.identity, radiusScale: scale);
            Assert.AreEqual(0, Run(1));
            Assert.AreEqual(1, Run(2));
            Assert.AreEqual(0, Run(1));
        }

        [Test]
        public void PageCapacityIncludesProxiesAndUsesWholeRecords()
        {
            const long limit = 128L * 1024 * 1024;
            const int count = 3224604 + 1058074;
            int packed = QuestSplatRenderer.RecordsPerPage(count, QuestPackedSplatData.Stride, limit, 4);
            Assert.AreEqual(4194304, packed);
            Assert.AreEqual(88374, count - packed);
            int full = QuestSplatRenderer.RecordsPerPage(count, 64, limit, 4);
            Assert.AreEqual(2097152, full);
            Assert.AreEqual(88374, count - 2 * full);
            Assert.AreEqual(7, QuestSplatRenderer.RecordsPerPage(14, 32, 255, 4));
            Assert.AreEqual(7, QuestSplatRenderer.RecordsPerPage(21, 32, 255, 4));
            Assert.AreEqual(4194304, QuestSplatRenderer.RecordsPerPage(4194304, 32, limit, 2));
            Assert.AreEqual(1, QuestSplatRenderer.RecordsPerPage(1, 64, long.MaxValue, 2));
        }

        [Test]
        public void PageCapacityRejectsMissingSlotsOrOversizedSourcesBeforeAllocation()
        {
            Assert.Throws<System.NotSupportedException>(() => QuestSplatRenderer.RecordsPerPage(1, 32, 31, 4));
            Assert.Throws<System.NotSupportedException>(() => QuestSplatRenderer.RecordsPerPage(1, 32, 32, 1));
            Assert.Throws<System.NotSupportedException>(() => QuestSplatRenderer.RecordsPerPage(8, 32, 255, 3));
            Assert.Throws<System.NotSupportedException>(() => QuestSplatRenderer.RecordsPerPage(22, 32, 255, 8));
            Assert.Throws<System.NotSupportedException>(() => QuestSplatRenderer.RecordsPerPage(int.MaxValue, 64, 1L << 31, 4));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => QuestSplatRenderer.RecordsPerPage(1, 0, 64, 4));
        }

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
