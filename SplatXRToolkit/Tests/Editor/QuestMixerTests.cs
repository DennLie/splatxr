using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public sealed class QuestMixerTests
    {
        [Test]
        public void LegacyJsonKeepsAllSurfacesAndNewMixCarriesEachLevel()
        {
            const string old = "{\"Version\":1,\"MotionPattern\":121,\"Master\":1,\"Motion\":1,\"Size\":1.2}";
            Assert.IsTrue(QuestEffectMix.TryLoad(old, out var mix));
            Assert.AreEqual(1f, mix.CellOpacity);
            Assert.AreEqual(1f, mix.SparkOpacity);
            Assert.AreEqual(1f, mix.FanOpacity);
            string start = old.Substring(0, old.Length - 1);
            Assert.IsTrue(QuestEffectMix.TryLoad(start +
                ",\"CellFade\":0.31,\"SparkFade\":0.74,\"FanFade\":0.57}", out mix));
            Assert.AreEqual(.69f, mix.CellOpacity, 1e-6f);
            Assert.AreEqual(.26f, mix.SparkOpacity, 1e-6f);
            Assert.AreEqual(.43f, mix.FanOpacity, 1e-6f);
            mix.CellOpacity = .5f;
            mix.SparkOpacity = .75f;
            mix.FanOpacity = 0f;
            Assert.IsTrue(QuestEffectMix.TryLoad(mix.Save(), out var copy));
            Assert.AreEqual(mix, copy);
            foreach (var name in new[] { "CellFade", "SparkFade", "FanFade" })
            foreach (var bad in new[] { "-0.01", "1.01" })
                Assert.IsFalse(QuestEffectMix.TryLoad(start + ",\"" + name + "\":" + bad + "}", out _));
            copy.CellOpacity = float.NaN;
            Assert.IsFalse(copy.Valid);
            mix.FanOpacity = float.PositiveInfinity;
            Assert.IsFalse(mix.Valid);
        }

        [TestCase(7, .69f)]
        [TestCase(22, .26f)]
        [TestCase(121, 0f)]
        [TestCase(15, 1f)]
        public void FadingASurfaceKeepsItsScanItsPaintAndItsProtection(int id, float alpha)
        {
            var preset = QuestEffectMix.Create((QuestFieldPattern)id, QuestFieldPattern.Oil);
            preset.CellOpacity = .69f;
            preset.SparkOpacity = .26f;
            preset.FanOpacity = 0;
            Assert.IsTrue(preset.TrySample(Vector3.forward, 3.5, Vector3.one, .75f, out var sample));
            var field = sample.Field;
            Assert.AreEqual(alpha, field.SurfaceOpacity, 1e-6f);
            Assert.AreEqual((QuestFieldPattern)id, field.Pattern);
            Assert.AreEqual(1f, field.Clock.z);
            Assert.AreEqual(2f, field.QuietRadius);
            var custom = field.WithPalette(Vector3.up, Vector3.down).WithEmitter()
                .WithInfluence(Vector3.right, 10f).WithQuietZone(2.5f)
                .WithPainting(QuestFieldPattern.Impression, Vector3.one, .5f);
            Assert.AreEqual(alpha, custom.SurfaceOpacity, 1e-6f);
            Assert.AreEqual(2.5f, custom.QuietRadius);
            Assert.AreEqual(QuestFieldPattern.Impression, custom.Painting);
            var dim = custom.WithSurfaceOpacity(.25f);
            Assert.AreEqual(.25f, dim.SurfaceOpacity);
            Assert.AreEqual(custom.Clock, dim.Clock);
            Assert.AreEqual(custom.PaintSignal, dim.PaintSignal);
            Assert.AreEqual(custom.Influence, dim.Influence);
            Assert.AreEqual(custom.QuietRadius, dim.QuietRadius);
            Assert.AreEqual(0f, dim.WithSurfaceOpacity(float.NaN).SurfaceOpacity);
            Assert.AreEqual(0f, dim.WithSurfaceOpacity(2f).SurfaceOpacity);
        }

        [Test]
        public void AGameCanSaveTheSameMixItUsesForRendering()
        {
            var mix = typeof(QuestSplatField).Assembly.GetType("SplatXR.QuestEffectMix");
            Assert.IsNotNull(mix, "Expected a reusable preset in the runtime assembly");
            Assert.IsTrue(mix.IsValueType);
            Assert.IsNotNull(mix.GetMethod("TrySample"));
            Assert.IsNotNull(mix.GetMethod("TryLoad"));
        }

        [Test]
        public void AScanCanPrepareAndReportASecondPainting()
        {
            Assert.IsNotNull(typeof(QuestSceneLibrary).GetMethod("PreparePaintLayer"));
            Assert.IsNotNull(typeof(QuestSplatField).GetMethod("WithPainting"));
            Assert.IsNotNull(typeof(QuestSubmission).GetField("GamePainting"));
        }

        [Test]
        public void EveryMotionCanCarryEachPigmentAndItsOwnEnvelope()
        {
            int combinations = 0;
            for (int id = 1; id <= 160; ++id)
            {
                var motion = (QuestFieldPattern)id;
                if (QuestSplatField.IsPainting(motion)) continue;
                for (int paint = 61; paint <= 80; ++paint)
                {
                    var mix = QuestEffectMix.Create(motion, (QuestFieldPattern)paint);
                    mix.MotionFrom = QuestMixInput.Mid;
                    mix.PaintFrom = QuestMixInput.High;
                    mix.Motion = .4f;
                    mix.Paint = .9f;
                    mix.Master = .5f;
                    Assert.IsTrue(mix.TrySample(Vector3.forward, 2.25, new Vector3(.3f, .5f, .8f), 1f,
                        out var frame));
                    Assert.AreEqual(motion, frame.Field.Pattern);
                    Assert.AreEqual((QuestFieldPattern)paint, frame.Field.Painting);
                    Assert.AreEqual(Vector4.one * .5f, frame.Field.Signal);
                    Assert.AreEqual(Vector4.one * .8f, frame.Field.PaintSignal);
                    Assert.AreEqual(.2f, frame.Field.Clock.z);
                    Assert.AreEqual(.45f, frame.Field.PaintClock.z);
                    Assert.AreEqual((paint - 61) % 10, frame.Field.PaintClock.y);
                    Assert.AreEqual(2f, frame.Field.QuietRadius);
                    ++combinations;
                }
            }
            Assert.AreEqual(2800, combinations);
        }

        [Test]
        public void SilenceLeavesAStillPaintingAndMuteDoesNotChangeThePreset()
        {
            var mix = QuestEffectMix.Create(QuestFieldPattern.Fireworks, QuestFieldPattern.Impression);
            mix.MotionFrom = QuestMixInput.Bass;
            mix.LightFrom = QuestMixInput.Beat;
            mix.HandsFrom = QuestMixInput.High;
            mix.Lighting = QuestMixLight.Ring;
            mix.Master = .5f;
            mix.Hands = .25f;
            Assert.IsTrue(mix.TrySample(default, 0, default, 0f, out var silent));
            Assert.AreEqual(QuestFieldPattern.Impression, silent.Field.Pattern);
            Assert.AreEqual(QuestFieldPattern.Off, silent.Field.Painting);
            Assert.IsFalse(silent.Wave.Active);
            Assert.AreEqual(.125f * .35f, silent.HandGain);
            Assert.IsTrue(mix.TrySample(default, 1, Vector3.forward, 1f, out var solo));
            Assert.AreEqual(QuestFieldPattern.Impression, solo.Field.Pattern);
            Assert.IsTrue(solo.Wave.Active);
            Assert.AreEqual(.125f, solo.HandGain);
            mix.Muted = QuestMixMute.Paint | QuestMixMute.Hands;
            Assert.IsTrue(mix.TrySample(default, 2, Vector3.one, 1f, out var frame));
            Assert.AreEqual(QuestFieldPattern.Fireworks, frame.Field.Pattern);
            Assert.AreEqual(QuestFieldPattern.Off, frame.Field.Painting);
            Assert.IsTrue(frame.Wave.Active);
            Assert.AreEqual(0, frame.HandGain);
            mix.Master = 0;
            Assert.IsTrue(mix.TrySample(default, 2, Vector3.one, 1f, out frame));
            Assert.IsFalse(frame.Field.Active || frame.Wave.Active);
            Assert.AreEqual(0, frame.HandGain);
            Assert.AreEqual(QuestFieldPattern.Impression, mix.PaintPattern);
            Assert.AreEqual(1f, mix.Paint);
        }

        [Test]
        public void PresetValidationRejectsUnknownInputsAndInvalidFrames()
        {
            var good = QuestEffectMix.Create(QuestFieldPattern.Oil);
            Assert.AreEqual(QuestFieldPattern.Off, good.MotionPattern);
            Assert.AreEqual(QuestFieldPattern.Oil, good.PaintPattern);
            good.Muted = QuestMixMute.Light | QuestMixMute.Hands;
            good.PaintFrom = QuestMixInput.Beat;
            good.Lighting = QuestMixLight.Sweep;
            good.Paint = .63f;
            string json = good.Save();
            Assert.IsTrue(QuestEffectMix.TryLoad(json, out var restored));
            Assert.AreEqual(good, restored);
            foreach (var bad in new[] { null, "", "{}","[", new string('x', 2049), json.Replace("\"Version\":1", "\"Version\":2") })
            {
                Assert.IsFalse(QuestEffectMix.TryLoad(bad, out var absent));
                Assert.IsFalse(absent.Valid);
            }
            restored.Hands = float.NaN;
            Assert.Throws<System.InvalidOperationException>(() => restored.Save());
            restored = good;
            restored.PaintFrom = (QuestMixInput)12;
            Assert.IsFalse(restored.Valid);
            restored = good;
            restored.Muted = (QuestMixMute)32;
            Assert.IsFalse(restored.Valid);
            Assert.IsFalse(QuestEffectMix.Create(QuestFieldPattern.Oil, QuestFieldPattern.Cubist).Valid);
            Assert.IsFalse(QuestEffectMix.Create(QuestFieldPattern.Honeycomb, QuestFieldPattern.Shockwave).Valid);
            Assert.IsFalse(good.TrySample(default, -1, default, 0f, out _));
            Assert.IsFalse(good.TrySample(default, double.NaN, default, 0f, out _));
            Assert.IsFalse(good.TrySample(Vector3.positiveInfinity, 1, default, 0f, out _));
            Assert.IsFalse(good.TrySample(default, 1, default, float.NaN, out _));
            Assert.IsFalse(good.TrySample(default, 1, default, 1f, out _, 11));
        }

        [Test]
        public void PairRetainsRelativeStrengthAndTheGuardCannotMoveGeometryByItself()
        {
            var a = new QuestLocalPulse(Vector3.one, .75f, 1, Vector3.one, .8f);
            var b = new QuestLocalPulse(Vector3.forward, .5f, -.3f, Vector3.one, .7f);
            // The input pulse already accounts for radius. Preserve the ratio
            // of the constructed gains and apply the same attenuation to tint.
            float ratio = b.Gain / a.Gain;
            float relativeTint = a.Tint.w / a.Gain;
            Assert.IsTrue(QuestLocalPulse.MixPair(ref a, ref b, .9f));
            Assert.AreEqual(ratio, b.Gain / a.Gain, 1e-5f);
            Assert.AreEqual(relativeTint * a.Gain, a.Tint.w, 1e-5f);
            Assert.LessOrEqual(.75f * a.Gain - .5f * b.Gain, .100001f);
            Assert.IsTrue(QuestLocalPulse.MixPair(ref a, ref b, 0f));
            Assert.IsFalse(a.Armed || b.Armed);
            a = QuestLocalPulse.Twist(default, .7f, .6f);
            Assert.IsFalse(QuestLocalPulse.MixPair(ref a, ref b, 1));
            var guard = QuestSplatField.Guard(2);
            Assert.IsTrue(guard.Active);
            Assert.AreEqual(QuestFieldPattern.Off, guard.Pattern);
            Assert.AreEqual(Vector4.zero, guard.Clock);
            Assert.AreEqual(2f, guard.QuietRadius);
            Assert.IsFalse(QuestSplatField.Guard(0f).Active);
        }
    }
}
