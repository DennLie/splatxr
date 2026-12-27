using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestSplatColorTests
    {
        [Test]
        public void LightWaveKeepsTheOriginalPaletteAndSeparatesTheThreeSupports()
        {
            Vector3 p = new Vector3(1, -3, 5);
            var ball = QuestLightWave.Shell(p, 0, .5f, Vector3.up, .7f);
            var ring = QuestLightWave.Ring(p, 2, .5f, .25f, new Vector3(-1, .6f, 4), 2f);
            var plane = QuestLightWave.Band(p, Vector3.left * 10, .5f, Vector3.right, 1);
            Assert.IsTrue(ball.Active && ring.Active && plane.Active);
            Assert.AreEqual(new Vector4(1, -3, 5, 0), ball.Center);
            Assert.AreEqual(new Vector4(1, -3, 5, 2), ring.Center);
            Assert.AreEqual(new Vector4(0, 0, 0, 2), ball.Shape);
            Assert.AreEqual(new Vector4(0, 4, 0, 2), ring.Shape);
            Assert.AreEqual(new Vector4(-1, 0, 0, -2), plane.Shape);
            Assert.AreEqual(new Vector4(0, .6f, 1, 1), ring.Tint);
            Assert.AreEqual(new Vector4(0, 1, 0, .7f), ball.Tint);

            var tint = QuestSplatColor.Spot(p, 2, Vector3.forward, .45f);
            var both = tint.WithWave(ball);
            Assert.AreEqual(tint.Tint, both.Tint);
            Assert.AreEqual(tint.Sphere, both.Sphere);
            Assert.IsFalse(tint.Wave.Active);
            Assert.AreEqual(ball, both.Wave);
            Assert.AreEqual(tint, both.WithWave(default));
            Assert.IsTrue(default(QuestSplatColor).WithWave(ring).Active);
            Assert.IsFalse(default(QuestSplatColor).WithWave(ring).WithWave(default).Active);
        }

        [Test]
        public void LightWaveRejectsInvalidOrEmptyInputWithoutReversingItsShape()
        {
            var p = Vector3.zero;
            var c = Vector3.one;
            Assert.IsTrue(QuestLightWave.Ring(p, 1, .001f, 10000f, c, 1).Active);
            foreach (float bad in new[] { -.5f, 0, .0001f, 10001, float.NaN, float.NegativeInfinity, float.PositiveInfinity })
            {
                Assert.IsFalse(QuestLightWave.Shell(p, 1, bad, c, 1).Active);
                Assert.IsFalse(QuestLightWave.Band(p, c, bad, c, 1).Active);
                Assert.IsFalse(QuestLightWave.Ring(p, 1, bad, 1, c, 1).Active);
                Assert.IsFalse(QuestLightWave.Ring(p, 1, 1, bad, c, 1).Active);
            }
            foreach (float bad in new[] { -1, float.NaN, float.NegativeInfinity, float.PositiveInfinity })
            {
                Assert.IsFalse(QuestLightWave.Shell(p, bad, .25f, c, 1).Active);
                Assert.IsFalse(QuestLightWave.Ring(p, 1, .25f, 1, c, bad).Active);
            }
            foreach (Vector3 bad in new[] { Vector3.positiveInfinity, new Vector3(float.NaN, 1, 1), c * float.MaxValue })
            {
                Assert.IsFalse(QuestLightWave.Shell(bad, 1, 1, c, 1).Active);
                Assert.IsFalse(QuestLightWave.Ring(p, 1, 1, 1, bad, 1).Active);
                Assert.IsFalse(QuestLightWave.Band(p, bad, 1, c, 1).Active);
            }
            Assert.IsFalse(QuestLightWave.Band(p, p, 1, c, 1).Active);
            Assert.IsFalse(QuestLightWave.Band(p, c, 1, c, 0).Active);
            Assert.IsFalse(QuestLightWave.Band(p, c, 1, -c, 1).Active);
        }

        [Test]
        public void LightWaveIsAvailableOnAllPackedMaterials()
        {
            foreach (string name in new[] { "SplatShader", "SplatEffectPulse", "SplatEffectDigitalRain",
                "SplatEffectGrow", "SplatEffectDisintegrate", "SplatEffectRadialReveal" })
            {
                var shader = Shader.Find("SplatXR/" + name);
                Assert.IsNotNull(shader);
                int property = shader.FindPropertyIndex("_SplatWaveTint");
                Assert.GreaterOrEqual(property, 0, name);
                Assert.AreEqual(Vector4.zero, shader.GetPropertyDefaultVectorValue(property), name);
            }
        }

        [Test]
        public void PulseAccentScalesWithStrengthAndHasNoEffectOnMotion()
        {
            var c = new Vector3(-1, .2f, 3f);
            var baseline = new QuestLocalPulse(c, .5f, -.4f);
            var inner = new QuestLocalPulse(c, .5f, -.4f, Vector3.up, .75f);
            var outer = new QuestLocalPulse(c, 2f, .4f, Vector3.up, .75f);
            Assert.AreEqual(QuestSplatColor.Global(Vector3.up, .3f).Tint, inner.Tint);
            Assert.AreEqual(inner.Tint, outer.Tint);
            Assert.AreEqual(baseline.Sphere, inner.Sphere);
            Assert.AreEqual(baseline.Gain, inner.Gain);
            Assert.AreEqual(Vector4.zero, baseline.Tint);
            Assert.AreEqual(Vector4.zero, new QuestLocalPulse(c, .5f, 0f, Vector3.up, 1f).Tint);
            Assert.AreEqual(Vector4.zero, new QuestLocalPulse(c, -1, 1f, Vector3.up, 1f).Tint);
            Assert.AreEqual(Vector4.zero, new QuestLocalPulse(c, .5f, .4f, Vector3.positiveInfinity, 1f).Tint);
            foreach (float bad in new[] { -1f, 0f, float.NaN, float.NegativeInfinity, float.PositiveInfinity })
            {
                var hit = new QuestLocalPulse(c, .5f, -.4f, Vector3.one, bad);
                Assert.AreEqual(Vector4.zero, hit.Tint);
                Assert.AreEqual(baseline.Gain, hit.Gain);
            }
            Assert.AreEqual(1f, new QuestLocalPulse(c, .5f, -.4f, Vector3.one, 4f).Tint.w);
            Assert.AreEqual(1f, new QuestLocalPulse(c, .5f, 9f, Vector3.one, 1f).Tint.w);
        }

        [Test]
        public void ColorGainCanReachFullTintWithoutMoreMotion()
        {
            var c = new Vector3(.3f, .4f, .5f);
            var baseline = new QuestLocalPulse(c, .65f, .4f, Vector3.up, 1f);
            var vivid = new QuestLocalPulse(c, .65f, .4f, Vector3.up, 2.5f);
            Assert.AreEqual(.4f, baseline.Tint.w);
            Assert.AreEqual(1f, vivid.Tint.w);
            Assert.AreEqual(baseline.Sphere, vivid.Sphere);
            Assert.AreEqual(baseline.Gain, vivid.Gain);
            Assert.AreEqual(.5f, new QuestLocalPulse(c, .65f, -.2f, Vector3.up, 2.5f).Tint.w);
            Assert.AreEqual(.3f, new QuestLocalPulse(c, .65f, -3f, Vector3.up, .3f).Tint.w);
            Assert.AreEqual(1f, new QuestLocalPulse(c, .65f, -.75f, Vector3.up, float.MaxValue).Tint.w);
            Assert.AreEqual(0f, new QuestLocalPulse(c, .65f, 0f, Vector3.up, float.MaxValue).Tint.w);
            var second = new QuestLocalPulse(c, .5f, -.4f, Vector3.forward, 2.5f);
            Assert.IsTrue(QuestLocalPulse.TryPair(ref vivid, ref second));
            Assert.AreEqual(1f, second.Tint.w);
        }

        [Test]
        public void PulseAccentSurvivesRelocationAndExactCounterMotion()
        {
            var hit = new QuestLocalPulse(Vector3.one, .5f, -.4f, Vector3.forward, .7f);
            var a = default(QuestLocalPulse);
            var b = hit;
            Assert.IsTrue(QuestLocalPulse.TryPair(ref a, ref b));
            Assert.AreEqual(hit.Tint, a.Tint);
            Assert.AreEqual(Vector4.zero, b.Tint);
            b = new QuestLocalPulse(Vector3.one, .5f, .4f);
            Assert.IsTrue(QuestLocalPulse.TryPair(ref a, ref b));
            Assert.AreEqual(hit.Tint, a.Tint);
            Assert.IsTrue(b.Armed);
            a = new QuestLocalPulse(Vector3.one, .5f, -.4f);
            Assert.IsTrue(QuestLocalPulse.TryPair(ref a, ref b));
            Assert.IsFalse(a.Armed || b.Armed);
            a = new QuestLocalPulse(Vector3.one, .5f, 1f, Vector3.up, 1f);
            b = new QuestLocalPulse(Vector3.one, .5f, -1f, Vector3.forward, 1f);
            Assert.IsFalse(QuestLocalPulse.TryPair(ref a, ref b), "colored pairs still obey the envelope");
        }

        [Test]
        public void ColorDefaultsToNoOpAndRejectsBadInput()
        {
            Assert.IsFalse(default(QuestSplatColor).Active);
            foreach (float bad in new[] { float.NaN, float.NegativeInfinity, float.PositiveInfinity, -1f, 0f })
            {
                Assert.IsFalse(QuestSplatColor.Spot(Vector3.zero, bad, Vector3.one, 1).Active);
                Assert.IsFalse(QuestSplatColor.Global(Vector3.forward, bad).Active);
            }
            Assert.IsFalse(QuestSplatColor.Global(new Vector3(1, float.NaN, 0), 1).Active);
            Assert.IsFalse(QuestSplatColor.Global(new Vector3(1, 0, float.PositiveInfinity), 1).Active);
            Assert.IsFalse(QuestSplatColor.Spot(Vector3.positiveInfinity, 2, Vector3.one, 1).Active);
            Assert.IsFalse(QuestSplatColor.Spot(Vector3.zero, float.Epsilon, Vector3.one, 1).Active);
            Assert.IsFalse(QuestSplatColor.Spot(Vector3.zero, float.MaxValue, Vector3.one, 1).Active);
        }

        [Test]
        public void ColorNormalizesPaletteOncePerCue()
        {
            var white = QuestSplatColor.Global(Vector3.one, 2);
            Assert.IsTrue(white.Active);
            Assert.AreEqual(new Vector4(0, 0, 0, 1), white.Tint);
            Assert.AreEqual(Vector4.zero, white.Sphere);
            var position = new Vector3(1, -3, .7f);
            var cue = QuestSplatColor.Spot(position, .5f, Vector3.forward, .75f);
            Assert.IsTrue(cue.Active);
            Assert.AreEqual(new Vector4(1, -3, .7f, 4), cue.Sphere);
            Assert.AreEqual(.75f, cue.Tint.w);
            Assert.AreEqual(1, cue.Tint.z, 1e-6f);
            var weights = new Vector3(.2126f, .7152f, .0722f);
            for (int i = 0; i < 125; ++i)
            {
                var rgb = new Vector3(i % 5, i / 5 % 5, i / 25) * .25f;
                Vector3 axis = QuestSplatColor.Global(rgb, 1).Tint;
                Assert.AreEqual(0, Vector3.Dot(weights, axis), .000002f);
                Assert.That(Mathf.Max(Mathf.Abs(axis.x), Mathf.Max(Mathf.Abs(axis.y), Mathf.Abs(axis.z))),
                    Is.LessThanOrEqualTo(1.000001f));
            }
        }

        [Test]
        public void PulseEnvelopeContainsDisplacedCentersAndCovarianceUnderShear()
        {
            var motion = new QuestSplatRenderer.Motion(QuestSplatRenderer.Effect.LocalPulse);
            var shear = Matrix4x4.TRS(new Vector3(1, -3, 5), Quaternion.Euler(13, 30, 60), new Vector3(-3, .7f, .5f))
                * Matrix4x4.Rotate(Quaternion.Euler(50, -20, 33));
            float padding = motion.PulsePadding(shear);
            Assert.IsFalse(default(QuestLocalPulse).Armed);
            Assert.IsTrue(new QuestLocalPulse(Vector3.zero, .5f, 0).Armed);
            Assert.IsFalse(new QuestLocalPulse(Vector3.zero, -.1f, 1).Armed);
            Assert.IsFalse(new QuestLocalPulse(Vector3.zero, .1f, float.NaN).Armed);
            Assert.IsFalse(new QuestLocalPulse(Vector3.positiveInfinity, .1f, 1).Armed);
            Assert.IsFalse(new QuestLocalPulse(Vector3.zero, float.PositiveInfinity, 1).Armed);
            foreach (float radius in new[] { .01f, .1f, .5f, 1f, 5f, 100f })
            foreach (float level in new[] { -3f, -.3f, 0, .4f, 3f })
            {
                var pulse = new QuestLocalPulse(Vector3.zero, radius, level);
                Assert.IsTrue(pulse.Armed);
                for (int i = 0; i <= 1024; ++i)
                {
                    float d = radius * i / 1024f;
                    float q = d * d * pulse.Sphere.w;
                    float t = Mathf.Clamp01(1 - q);
                    float radial = 1 + pulse.Gain * t * (1 - 5 * q);
                    float tangent = 1 + pulse.Gain * t * t;
                    if (Mathf.Min(radial, tangent) < .79999f || Mathf.Max(radial, tangent) > motion.RadiusScale)
                        Assert.Fail("Pulse folded or exceeded support");
                    var offset = new Vector3(Mathf.Sin(i), Mathf.Cos(i), 1).normalized * (pulse.Gain * t * t * d);
                    if (offset.magnitude > motion.PulsePadding(Matrix4x4.identity) ||
                        shear.MultiplyVector(offset).magnitude > padding)
                        Assert.Fail("Center escaped frustum padding");
                }
            }
        }

        [Test]
        public void PulseSupportRequiresTheWholeSphereInOneEye()
        {
            var planes = new Plane[6];
            var clip = Matrix4x4.Ortho(-1, 1, -1, 1, .1f, 4) *
                Matrix4x4.Scale(new Vector3(1, 1, -1));
            bool Fits(Vector3 center, float radius, bool keep = false) =>
                new QuestLocalPulse(center, radius, 1).Inside(clip, Matrix4x4.identity, 1, keep, planes);
            Assert.IsTrue(Fits(new Vector3(0, 0, 2), .9f));
            foreach (var axis in new[] { Vector3.left, Vector3.right, Vector3.up, Vector3.down })
            {
                var point = 2 * Vector3.forward + .8f * axis;
                Assert.IsFalse(Fits(point, .2f), "Reject a tangent sphere at entry");
                Assert.IsTrue(Fits(point, .2f, true));
                Assert.IsFalse(Fits(point, .31f, true));
            }
            Assert.IsFalse(Fits(new Vector3(0, 0, .28f), .19f, true));
            Assert.IsFalse(Fits(new Vector3(0, 0, 3.8f), .21f, true));
            Assert.IsFalse(default(QuestLocalPulse).Inside(clip, Matrix4x4.identity, 1, true, planes));
        }

        [Test]
        public void PulseSupportUsesCurrentScaleAgainstTheActualPublishedTransform()
        {
            var planes = new Plane[6];
            var clip = Matrix4x4.Ortho(-1, 1, -1, 1, .1f, 4) *
                Matrix4x4.Scale(new Vector3(1, 1, -1));
            var pulse = new QuestLocalPulse(new Vector3(.5f, 0, 2), .28f, 1);
            foreach (float factor in new[] { -.5f, .5f, -2f, 2f })
            {
                Matrix4x4 published = Matrix4x4.Scale(Vector3.one * factor);
                Assert.IsTrue(pulse.Inside(clip, published, factor, false, planes));
                Assert.IsFalse(pulse.Inside(clip, published, factor * .25f, false, planes));
                Assert.IsFalse(pulse.Inside(clip, published, -factor, false, planes));
            }
            foreach (float bad in new[] { float.NaN, float.PositiveInfinity, 0f, .0000001f })
                Assert.IsFalse(pulse.Inside(clip, Matrix4x4.identity, bad, false, planes));
            var shear = Matrix4x4.identity;
            shear.m01 = 2;
            Assert.IsFalse(pulse.Inside(clip, shear, 1, false, planes));
            shear.m03 = -.5f;
            Assert.IsTrue(pulse.Inside(clip, shear, 1, false, planes));
        }

        [Test]
        public void PulseSupportForPerspectiveViewsContainsEverySampledPoint()
        {
            var random = new System.Random(943);
            float F(float a, float b) => Mathf.Lerp(a, b, (float)random.NextDouble());
            var planes = new Plane[6];
            Matrix4x4 frame = Matrix4x4.Perspective(77, 1.2f, .1f, 10);
            frame.m02 = -.12f;
            var clip = frame * Matrix4x4.Scale(new Vector3(1, 1, -1));
            int accepted = 0;
            for (int i = 0; i < 384; ++i)
            {
                var model = Matrix4x4.TRS(new Vector3(F(-3, 3), F(-2, 2), F(-1, 9)),
                    Quaternion.Euler(F(-50, 50), F(-80, 80), F(-45, 45)),
                    new Vector3(F(-2, 2), F(.1f, 1), F(.5f, 1.5f)));
                model.m01 += F(-1, 1);
                var center = new Vector3(F(-1, 1), F(-1, 1), F(-1, 1));
                var radius = F(.01f, 1.5f);
                var scale = F(.25f, 1.5f);
                var pulse = new QuestLocalPulse(center, radius, -1);
                bool keep = (i & 1) != 0;
                if (!pulse.Inside(clip, model, scale, keep, planes)) continue;
                ++accepted;
                // Validate directly in homogeneous clip space without using
                // the test's plane normals or their lengths.
                for (int k = 0; k < 64; ++k)
                {
                    Vector3 unit = new Vector3(F(-1, 1), F(-1, 1), F(-1, 1)).normalized;
                    Vector3 record = (center + unit * radius) / scale;
                    Vector4 point = clip * (model * new Vector4(record.x, record.y, record.z, 1));
                    float side = point.w * (keep ? 1.1f : 1f);
                    Assert.Less(Mathf.Abs(point.x), side);
                    Assert.Less(Mathf.Abs(point.y), side);
                    Assert.Less(Mathf.Abs(point.z), point.w);
                }
            }
            Assert.Greater(accepted, 50);
            Assert.Less(accepted, 350);
        }

        [TestCase(72)]
        [TestCase(90)]
        [TestCase(120)]
        public void DelayedSpectraMatchAClockedSequenceAfterSkippedUpdates(int hz)
        {
            const float halfLife = .07f;
            const int count = 128;
            float Value(int i) => (1 + (i * 61) % 100) / 100f;
            var timed = default(SplatAudioResponse.Envelope);
            var fresh = default(SplatAudioResponse.Envelope);
            int next = 0;
            float maximumError = 0, maximumFreshError = 0;
            for (int frame = 0; frame <= 2 * hz; ++frame)
            {
                if (frame % 11 >= 2 && frame % 11 <= 4) continue;
                double now = (double)frame / hz;
                timed.Step(now, halfLife, .085f);
                fresh.Step(now, halfLife, .085f);
                while (next < count && next * hz <= frame * 100)
                {
                    Vector3 levels = Vector3.right * Value(next);
                    timed.Step(now, halfLife, .085f, levels, bandAge: now - next / 100.0);
                    fresh.Step(now, halfLife, .085f, levels);
                    ++next;
                }
                // Independent direct reference, no envelope carried between frames.
                double target = 0;
                for (int i = 0; i < next; ++i)
                    target = System.Math.Max(target, Value(i) * System.Math.Pow(.5, (now - i / 100.0) / halfLife));
                float expected = target < .001 ? 0f : (float)target;
                maximumError = Mathf.Max(maximumError, Mathf.Abs(timed.Bands.x - expected));
                maximumFreshError = Mathf.Max(maximumFreshError, Mathf.Abs(fresh.Bands.x - expected));
            }
            Assert.AreEqual(count, next);
            Assert.Greater(maximumFreshError, .1f, "Fixture must include stale peaks");
            TestContext.WriteLine($"hz={hz} delayed={maximumError:G9} asFresh={maximumFreshError:G9}");
            Assert.Less(maximumError, .00001f);
        }

        [Test]
        public void AudioSignalsRespectGameClockAndNeverDependOnDisplayRate()
        {
            foreach (int hz in new[] { 72, 90, 120 })
            {
                var state = default(SplatAudioResponse.Envelope);
                state.Step(10, .25f, .5f, new Vector3(.5f, 1, .2f), 1f, .5);
                Assert.AreEqual(.5f, state.Beat, .00001f);
                for (int i = 1; i <= hz; ++i) state.Step(10 + (double)i / hz, .25f, .5f);
                Assert.AreEqual(.125f, state.Beat, .00001f);
                Assert.AreEqual(.03125f, state.Bands.x, .00001f);
                Assert.AreEqual(.0625f, state.Bands.y, .00001f);
                Assert.AreEqual(.0125f, state.Bands.z, .00001f);
                state.Step(11, .25f, .5f, new Vector3(2f, -1f, float.NaN), 1f, -.1);
                Assert.AreEqual(.125f, state.Beat, .00001f);
                Assert.AreEqual(1, state.Bands.x);
                state.Step(11, .25f, .5f, default, .9f);
                state.Step(11, .25f, .5f, default, .1f);
                Assert.AreEqual(.9f, state.Beat);
                state.Step(12, .25f, .5f, default, float.PositiveInfinity);
                Assert.AreEqual(.225f, state.Beat, .00001f);
                state.Step(4, .25f, .5f);
                Assert.AreEqual(0, state.Beat, "seek clears the old hit");
                Assert.AreEqual(Vector3.zero, state.Bands);
                state.Step(5, .25f, .5f, Vector3.one, 1);
                state.Step(15, .25f, .5f);
                Assert.AreEqual(0, state.Beat);
                Assert.AreEqual(Vector3.zero, state.Bands);
            }
        }
    }
}
