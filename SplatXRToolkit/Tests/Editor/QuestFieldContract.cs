using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public sealed class QuestFieldContract
    {
        [Test]
        public void PackedShaderAndPublicGameInputBothSupportRoomMotion()
        {
            var a = typeof(SplatAudioResponse).Assembly;
            Assert.IsNotNull(a.GetType("SplatXR.QuestSplatField"), "Expected a distinct field of moving splats");
            Assert.IsNotNull(typeof(SplatAudioResponse).GetMethod("SetFieldFrame"));
            Assert.IsNotNull(typeof(QuestSubmission).GetField("GameField"));
            var shader = Shader.Find("SplatXR/SplatShader");
            Assert.IsTrue(shader);
            foreach (string k in new[] { "FLOW", "CELLS", "ORBIT", "BURST" })
                Assert.IsTrue(shader.keywordSpace.FindKeyword("SPLATXR_FIELD_" + k).isValid, k);
        }

        [Test]
        public void OptionalFragmentsArePreparedFromTheLoadedLibraryAndCountedSeparately()
        {
            Assert.IsNotNull(typeof(QuestSceneLibrary).GetMethod("PrepareFieldFragments"));
            Assert.IsNotNull(typeof(QuestSceneLibrary).GetMethod("ClearFieldFragments"));
            Assert.IsNotNull(typeof(QuestSubmission).GetField("FragmentCount"));
            Shader shader = Shader.Find("SplatXR/QuestFieldFragments");
            Assert.IsTrue(shader);
            Assert.IsTrue(shader.isSupported);
        }

        [Test]
        public void FragmentSeedsOnlyUseOriginalSlotsAndKeepTheClosestSampleInEachDirection()
        {
            var origin = new Vector3(1, 2, 3);
            var positions = new[] { origin + Vector3.right * 5, origin, origin + Vector3.forward,
                origin + Vector3.right * 2, origin - Vector3.right, origin + new Vector3(1, -1, 1),
                Vector3.positiveInfinity, origin + Vector3.forward * .12f };
            int[] a = QuestFieldFragments.Select(positions, 7, origin);
            int[] b = QuestFieldFragments.Select(positions, 7, origin);
            Assert.AreEqual(QuestFieldFragments.Limit, a.Length);
            Assert.Less(a.Length * 8, 65535);
            CollectionAssert.AreEqual(a, b);
            CollectionAssert.AreEquivalent(new[] { 2, 3, 4, 5 }, System.Array.FindAll(a, id => id >= 0));
            Assert.IsEmpty(QuestFieldFragments.Select(null, 2, origin));
            Assert.IsEmpty(QuestFieldFragments.Select(positions, 9, origin));
            Assert.IsEmpty(QuestFieldFragments.Select(positions, 1, Vector3.positiveInfinity));
            Assert.IsFalse(QuestFieldFragments.Supports(QuestFieldPattern.Off));
            Assert.IsFalse(QuestFieldFragments.Supports(QuestFieldPattern.Heartbeat));
            Assert.IsTrue(QuestFieldFragments.Supports(QuestFieldPattern.VoxelWave));
            Assert.IsTrue(QuestFieldFragments.Supports(QuestFieldPattern.Fireworks));
        }

        [Test]
        public void TwentyFourProgramsAreFiniteBoundedAndDeterministic()
        {
            var point = new Vector3(-2, .5f, 4);
            var variants = System.Enum.GetValues(typeof(QuestFieldPattern));
            Assert.AreEqual(25, variants.Length);
            var visited = new bool[4, 6];
            foreach (QuestFieldPattern pattern in variants)
            {
                if (pattern == QuestFieldPattern.Off) continue;
                var bands = new Vector3(-1, .2f, 4);
                var a = QuestSplatField.Sample(pattern, point, 1.25, bands, 2, 1.2f, 2, .5f);
                Assert.IsTrue(a.Active);
                Assert.IsFalse(visited[a.Family, (int)a.Clock.y]);
                visited[a.Family, (int)a.Clock.y] = true;
                Assert.AreEqual(pattern, a.Pattern);
                Assert.AreEqual(1.25f, a.Clock.x);
                Assert.AreEqual(1f, a.Clock.z);
                Assert.AreEqual(4f, a.Clock.w);
                Assert.AreEqual(new Vector4(0, .2f, 1, 1), a.Signal);
                Assert.AreEqual(new Vector4(-2, .5f, 4, .5f), a.Origin);
                Assert.AreEqual(a, QuestSplatField.Sample(pattern, point, 6400001.25, bands, 2, 1.2f, 2, .5f));
                Assert.IsFalse(QuestSplatField.Sample(pattern, point, 3, Vector3.zero, 0).Active);
                Assert.IsFalse(QuestSplatField.Sample(pattern, point, 3, bands, 1, 0).Active);
                Assert.AreEqual(a, a.WithPalette(Vector3.positiveInfinity, Vector3.one));
                var field = a.WithPalette(Vector3.up * 2, Vector3.one);
                Assert.AreEqual(new Vector4(0, 1, 0, 0), field.Cool);
                Assert.AreEqual(a.Clock, field.Clock);
                Assert.AreEqual(.5f * (field.Cool + field.Warm), field.Mid);
                var three = a.WithPalette(Vector3.zero, new Vector3(1, .2f, -1), Vector3.one);
                Assert.AreEqual(new Vector4(1, .2f, 0, 0), three.Mid);
                Assert.AreEqual(a, a.WithPalette(Vector3.zero, Vector3.positiveInfinity, Vector3.one));
                Assert.AreEqual(field.Signal, three.Signal);
                foreach (Vector4 v in new[] { a.Cool, a.Mid, a.Warm })
                    for (int i = 0; i < 3; ++i) Assert.That(v[i], Is.InRange(0f, 1f));
                var light = QuestLightWave.Shell(point, .5f, .2f, Vector3.one, .8f);
                var plain = QuestSplatColor.Global(Vector3.forward, .5f);
                var mixed = plain.WithField(field).WithWave(light);
                Assert.AreEqual(mixed, plain.WithWave(light).WithField(field));
                Assert.AreEqual(plain, mixed.WithWave(default).WithField(default));
                Assert.IsTrue(default(QuestSplatColor).WithField(field).Active);
            }
        }

        [Test]
        public void RejectsInvalidClocksDimensionsAndAnchors()
        {
            const QuestFieldPattern p = QuestFieldPattern.Fireworks;
            Vector3 a = Vector3.one;
            Assert.IsFalse(QuestSplatField.Sample((QuestFieldPattern)25, a, 1, a, 0).Active);
            Assert.IsFalse(QuestSplatField.Sample((QuestFieldPattern)(-1), a, 1, a, 0).Active);
            Assert.IsFalse(QuestSplatField.Sample(QuestFieldPattern.Off, a, 1, a, 0).Active);
            foreach (float bad in new[] { float.NaN, float.NegativeInfinity, float.PositiveInfinity })
            {
                var invalid = new Vector3(bad, 0, 0);
                Assert.IsFalse(QuestSplatField.Sample(p, invalid, 1, a, 1).Active);
                Assert.IsFalse(QuestSplatField.Sample(p, a, 1, invalid, 1).Active);
                Assert.IsFalse(QuestSplatField.Sample(p, a, 1, a, bad).Active);
                Assert.IsFalse(QuestSplatField.Sample(p, a, bad, a, 1).Active);
                Assert.IsFalse(QuestSplatField.Sample(p, a, 1, a, 1, bad).Active);
                Assert.IsFalse(QuestSplatField.Sample(p, a, 1, a, 1, 1, bad).Active);
                Assert.IsFalse(QuestSplatField.Sample(p, a, 1, a, 1, 1, 1, bad).Active);
            }
            Assert.IsFalse(QuestSplatField.Sample(p, a, -1, a, 1).Active);
            Assert.IsFalse(QuestSplatField.Sample(p, a, 1, a, 1, size: 0).Active);
            Assert.IsFalse(QuestSplatField.Sample(p, a, 1, a, 1, radius: -1).Active);
        }

        [Test]
        public void PublishedEyeIsConvertedThroughTheActualSortBasis()
        {
            var field = QuestSplatField.Sample(QuestFieldPattern.Shockwave, Vector3.one, 4, Vector3.one, 0);
            var camera = new Vector3(3.2f, 0, 4.1f);
            var world = Matrix4x4.TRS(new Vector3(5, 2, -1), Quaternion.Euler(12, -30, 8), new Vector3(-2, 2, 2));
            foreach (float scale in new[] { .2f, 1f, -3f })
            {
                var order = world * Matrix4x4.Scale(Vector3.one * scale);
                Assert.IsTrue(field.TryOrderEye(order, camera, scale, out var local));
                Assert.Less((world.MultiplyPoint3x4(local) - camera).magnitude, .00001f);
                Assert.AreEqual(2, local.w, 1e-5);
            }
            Assert.IsFalse(field.TryOrderEye(world, camera, 0, out _));
            Assert.IsFalse(field.TryOrderEye(world, Vector3.positiveInfinity, 1, out _));
            Assert.IsFalse(field.TryOrderEye(Matrix4x4.Scale(new Vector3(2, 1, 1)), camera, 1, out _));
            Assert.IsFalse(default(QuestSplatField).TryOrderEye(world, camera, 1, out _));
        }
    }
}
