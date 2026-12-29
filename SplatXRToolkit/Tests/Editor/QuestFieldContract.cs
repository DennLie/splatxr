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
            foreach (string k in new[] {
                "FLOW", "CELLS", "ORBIT", "BURST", "MECHANICS",
                "NATURE", "OPTICS", "STAGE", "SCULPTURE", "RESONANCE",
                "STUDIO", "CANVAS", "KINETIC", "EARTH", "SPACE",
                "SWARM", "BAND", "ILLUSION", "CITY", "PHYSICS" })
                Assert.IsTrue(shader.keywordSpace.FindKeyword("SPLATXR_FIELD_" + k).isValid, k);
        }

        [Test]
        public void OptionalFragmentsArePreparedFromTheLoadedLibraryAndCountedSeparately()
        {
            Assert.IsNotNull(typeof(QuestSceneLibrary).GetMethod("PrepareFieldFragments"));
            Assert.IsNotNull(typeof(QuestSceneLibrary).GetMethod("PrepareSharedFieldFragments",
                new[] { typeof(Shader), typeof(Vector3), typeof(ComputeShader) }));
            Assert.IsNotNull(typeof(QuestSubmission).GetField("PreparedFlight"));
            Assert.IsNotNull(typeof(QuestSceneLibrary).GetMethod("ClearFieldFragments"));
            Assert.IsNotNull(typeof(QuestSubmission).GetField("FragmentCount"));
            Shader shader = Shader.Find("SplatXR/QuestFieldFragments");
            Assert.IsTrue(shader);
            Assert.IsTrue(shader.isSupported);
        }

        [Test]
        public void SubmittedMeshLivesUntilTheLastDrawIsReplaced()
        {
            var parts = new QuestFieldFragments(Shader.Find(QuestFieldFragments.Name),
                new[] { Vector3.forward * 3f }, 1, Vector3.zero);
            QuestFieldFragments scan = null, portal = null;
            var material = parts.MaterialFor(new MaterialPropertyBlock());
            try
            {
                QuestFieldFragments.TrackDraw(ref scan, parts);
                QuestFieldFragments.TrackDraw(ref scan, parts);
                QuestFieldFragments.TrackDraw(ref portal, parts);
                parts.Dispose();
                parts.Dispose();
                Assert.IsTrue(material);
                QuestFieldFragments.TrackDraw(ref scan, null);
                Assert.IsTrue(material, "the submitted portal still uses the mesh");
                QuestFieldFragments.TrackDraw(ref portal, null);
                Assert.IsFalse(material, "release the retired material exactly once");
            }
            finally
            {
                QuestFieldFragments.TrackDraw(ref scan, null);
                QuestFieldFragments.TrackDraw(ref portal, null);
                parts.Dispose();
            }
        }

        [Test]
        public void OnlyContinuousTrailsUseTheTwoEndFaces()
        {
            using var parts = new QuestFieldFragments(Shader.Find(QuestFieldFragments.Name),
                new[] { Vector3.forward * 3f }, 1, Vector3.zero);
            Assert.AreEqual(1, parts.Count);
            var view = new MaterialPropertyBlock();
            var other = new MaterialPropertyBlock();
            parts.Bind(other, 1, QuestFieldPattern.Supernova, 1);
            foreach (QuestFieldPattern mode in System.Enum.GetValues(typeof(QuestFieldPattern)))
            {
                if (!QuestFieldFragments.Supports(mode)) continue;
                parts.Bind(view, 1, mode, 1);
                int id = (int)mode;
                Assert.AreEqual(id == 19 || id == 20 || id == 22 ? 1 : 0,
                    QuestFieldFragments.Submesh(view), mode.ToString());
                Assert.Zero(QuestFieldFragments.Submesh(other), "do not change the other camera's draw");
            }
        }

        [Test]
        public void SurfaceEmitterIsOptionalBoundedAndIndependentOfBothPalettes()
        {
            foreach (QuestFieldPattern mode in System.Enum.GetValues(typeof(QuestFieldPattern)))
            {
                var a = QuestSplatField.Sample(mode, Vector3.up, 2.5, Vector3.one, 1);
                var b = a.WithEmitter();
                Assert.IsFalse(a.HasEmitter);
                Assert.AreEqual(QuestFieldFragments.Supports(mode), b.HasEmitter, mode.ToString());
                Assert.AreEqual(a.Origin, b.Origin);
                Assert.AreEqual(a.Signal, b.Signal);
                Assert.AreEqual(a.Clock, b.Clock);
                Assert.AreEqual(a.Pattern, b.Pattern);
                Assert.AreEqual(b.HasEmitter, b.WithPalette(Vector3.zero, Vector3.right).HasEmitter);
                Assert.AreEqual(b.HasEmitter, b.WithPalette(Vector3.one, Vector3.left, Vector3.up).HasEmitter);
                Assert.IsFalse(b.WithEmitter(false).HasEmitter);
                Assert.IsFalse(QuestSplatField.Sample(mode, Vector3.one, 1, Vector3.zero, 0).WithEmitter().HasEmitter);
            }
            Assert.IsFalse(QuestFieldFragments.FromEmitter(0, 0));
            foreach (int total in new[] { 1, 2, 6, 8, 765, 768, 893, 2162, 4195, QuestFieldFragments.Limit })
            {
                int count = 0;
                for (int i = 0; i < total; ++i)
                    if (QuestFieldFragments.FromEmitter(i, total)) ++count;
                Assert.AreEqual(System.Math.Min(128, (total + 5) / 6), count, total.ToString());
            }
        }

        [Test]
        public void SurfaceEmitterResetsOnTheNextDrawWithoutTouchingOtherViews()
        {
            using var parts = new QuestFieldFragments(Shader.Find(QuestFieldFragments.Name),
                new[] { Vector3.forward * 3f }, 1, Vector3.zero);
            var view = new MaterialPropertyBlock();
            var other = new MaterialPropertyBlock();
            int key = Shader.PropertyToID("_SplatFlight");
            parts.Bind(view, 1, QuestFieldPattern.Fireworks, 1, true);
            parts.Bind(other, 1, QuestFieldPattern.Fireworks, 1);
            Assert.AreEqual(1, view.GetVector(key).w);
            Assert.Zero(other.GetVector(key).w);
            var held = parts.MaterialFor(view);
            var plain = parts.MaterialFor(other);
            Assert.AreNotSame(held, plain);
            Assert.IsTrue(held.IsKeywordEnabled(QuestFieldFragments.EmitterKeyword));
            Assert.IsFalse(plain.IsKeywordEnabled(QuestFieldFragments.EmitterKeyword));
            parts.Bind(view, 1, QuestFieldPattern.Fireworks, 1);
            Assert.Zero(view.GetVector(key).w);
            Assert.AreSame(plain, parts.MaterialFor(view));
            Assert.IsTrue(held.IsKeywordEnabled(QuestFieldFragments.EmitterKeyword));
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
        public void FineAimRetainsTwoSurfacePointsWithoutAddingAnotherCube()
        {
            var points = new[] { Vector3.forward, new Vector3(.052f, 0, 1.02f),
                Vector3.forward * 3, Vector3.up };
            var mesh = QuestFieldFragments.Collect(points, 3, Vector3.zero, out var targets);
            CollectionAssert.AreEqual(new[] { 0 }, System.Array.FindAll(mesh, i => i >= 0));
            CollectionAssert.AreEquivalent(new[] { 0, 1 }, targets);
            Assert.AreEqual(1, QuestFieldFragments.Find(targets, points,
                new Ray(Vector3.zero, points[1]), .8f, 4, .5f));
            Assert.IsEmpty(QuestFieldFragments.Collect(null, 3, Vector3.zero, out targets));
            Assert.IsEmpty(targets);
        }

        [Test]
        public void FieldAimUsesTheRayOriginAndDirectionAndIgnoresNearOrRearPoints()
        {
            var origin = new Vector3(3, -1, 2);
            var positions = new[] { origin + Vector3.back, origin, origin + Vector3.forward * .4f,
                origin + new Vector3(.06f, 0, 1), origin + Vector3.forward * 17,
                origin + new Vector3(.1f, 0, 3), origin + Vector3.forward * 8,
                Vector3.positiveInfinity };
            int[] slots = { -1, 0, 1, 2, 3, 4, 5, 6, 7, 8 };
            var ray = new Ray(origin, Vector3.forward);
            int Pick(float min, float max, float cone) =>
                QuestFieldFragments.Find(slots, positions, ray, min, max, cone);
            Assert.AreEqual(6, Pick(.5f, 20, 7), "closer of two equally well aligned anchors");
            Assert.AreEqual(5, Pick(.5f, 6, 7), "prefer the smaller angle, not the smaller lateral distance");
            Assert.AreEqual(3, Pick(.5f, 2, 4));
            Assert.AreEqual(-1, Pick(.5f, 2, 3));
            Assert.AreEqual(4, Pick(17, 17, 0), "closed interval and exact direction");
            Assert.AreEqual(-1, Pick(0, .1f, 10));
            Assert.AreEqual(-1, Pick(18, 30, 70));
            Assert.AreEqual(0, QuestFieldFragments.Find(slots, positions,
                new Ray(origin, Vector3.back), 1, 1, 1));
        }

        [Test]
        public void IneligibleCandidateCannotHideAValidMusicAnchorBehindIt()
        {
            // The hand is retracted. Both points clear the controller, but the
            // closest point is inside the near fade of the headset.
            var aim = new Ray(new Vector3(.25f, -.2f, .15f), Vector3.forward);
            var positions = new[] { new Vector3(.25f, -.2f, 1.1f), new Vector3(.35f, -.2f, 2.1f) };
            QuestFieldFragments.Collect(positions, 2, Vector3.zero, out var targets);
            CollectionAssert.AreEquivalent(new[] { 0, 1 }, targets);
            Assert.AreEqual(0, QuestFieldFragments.Find(targets, positions, aim, .9f, 18, 7));
            bool Visible(Vector3 p) => p.sqrMagnitude >= 1.25f * 1.25f;
            foreach (var order in new[] { new[] { 0, 1 }, new[] { 1, 0 } })
            {
                Assert.AreEqual(1, QuestFieldFragments.Find(order, positions, aim, .9f, 18, 7, Visible));
                Assert.AreEqual(-1, QuestFieldFragments.Find(order, positions, aim, .9f, 18, 2, Visible));
                Assert.AreEqual(-1, QuestFieldFragments.Find(order, positions, aim, .9f, 18, 7, _ => false));
            }
        }

        [Test]
        public void InvalidFieldAimNeverPublishesAnAnchor()
        {
            var centers = new[] { Vector3.forward };
            var slots = new[] { 0 };
            var ray = new Ray(Vector3.zero, Vector3.forward);
            int Pick(float min, float max, float cone) =>
                QuestFieldFragments.Find(slots, centers, ray, min, max, cone);
            Assert.AreEqual(-1, Pick(-1, 5, 10));
            Assert.AreEqual(-1, Pick(3, 1, 10));
            Assert.AreEqual(-1, Pick(float.NaN, 5, 7));
            Assert.AreEqual(-1, Pick(0, float.PositiveInfinity, 7));
            Assert.AreEqual(-1, Pick(0, 5, -2));
            Assert.AreEqual(-1, Pick(0, 5, 90));
            Assert.AreEqual(-1, Pick(0, 5, float.NaN));
            Assert.AreEqual(-1, QuestFieldFragments.Find(slots, centers, default, 0, 5, 10));
            Assert.AreEqual(-1, QuestFieldFragments.Find(slots, centers,
                new Ray(Vector3.positiveInfinity, Vector3.forward), 0, 5, 10));
            Assert.AreEqual(-1, QuestFieldFragments.Find(null, centers, ray, 0, 5, 10));
            Assert.AreEqual(-1, QuestFieldFragments.Find(slots, null, ray, 0, 5, 10));
        }

        [Test]
        public void MovingTheInfluenceKeepsTheProgramAnchorPaletteAndEmitter()
        {
            var origin = new Vector3(.125f, -1, 4);
            var delta = new Vector3(-.5f, .25f, .75f);
            var center = origin + delta;
            var cool = Vector3.left;
            var mid = Vector3.right;
            var warm = Vector3.up;
            foreach (QuestFieldPattern mode in System.Enum.GetValues(typeof(QuestFieldPattern)))
            {
                var a = QuestSplatField.Sample(mode, origin, 65.125, Vector3.up, .7f, .8f, .25f);
                var b = a.WithInfluence(center, 4);
                if (!a.Active)
                {
                    Assert.AreEqual(default(QuestSplatField), b);
                    continue;
                }
                Assert.AreEqual(a.Pattern, b.Pattern);
                Assert.AreEqual(a.Origin, b.Origin);
                Assert.AreEqual(a.Signal, b.Signal);
                Assert.AreEqual(new Vector4(a.Clock.x, a.Clock.y, a.Clock.z, 1f / 16), b.Clock);
                Assert.AreEqual(new Vector4(delta.x, delta.y, delta.z, b.Clock.w), b.Influence);
                Assert.AreEqual(a.WithPalette(cool, warm).WithEmitter().WithInfluence(center, 4),
                    b.WithEmitter().WithPalette(cool, warm));
                var painted = b.WithPalette(cool, mid, warm).WithEmitter();
                Assert.AreEqual(a.WithEmitter().WithPalette(cool, mid, warm).WithInfluence(center, 4), painted);
                Assert.AreEqual(b.Influence, painted.Influence);
                Assert.AreEqual(new Vector4(0, 0, 0, delta.x), painted.Cool);
                Assert.AreEqual(new Vector4(1, 0, 0, delta.y), painted.Mid);
                Assert.AreEqual(new Vector4(0, 1, 0, delta.z), painted.Warm);
                Assert.AreEqual(a.WithInfluence(-center, 2), b.WithInfluence(-center, 2));
                Assert.AreEqual(a, b.WithInfluence(center, 0));
                Assert.AreEqual(a.WithInfluence(origin, 4),
                    QuestSplatField.Sample(mode, origin, 65.125, Vector3.up, .7f, .8f, .25f, 4));
            }
        }

        [Test]
        public void QuietZoneSurvivesAllFieldEditsAndTracksWorldUp()
        {
            var f = QuestSplatField.Sample(QuestFieldPattern.Fireworks, Vector3.up, 1, Vector3.one, 1);
            Assert.AreEqual(0, f.QuietRadius);
            var quiet = f.WithQuietZone();
            Assert.AreEqual(2, quiet.QuietRadius);
            Assert.AreEqual(f, quiet.WithQuietZone(0));
            Assert.AreEqual(quiet.WithInfluence(Vector3.right, 8).WithPalette(Vector3.up, Vector3.right).WithEmitter(),
                f.WithEmitter().WithPalette(Vector3.up, Vector3.right).WithInfluence(Vector3.right, 8).WithQuietZone());
            Assert.AreEqual(2, quiet.WithInfluence(Vector3.one, 3).WithEmitter()
                .WithPalette(Vector3.one, Vector3.right, Vector3.up).QuietRadius);
            var tilted = Matrix4x4.TRS(new Vector3(3, 5, 6), Quaternion.Euler(90, 45, 37), 3 * Vector3.one);
            var axis = quiet.QuietAxis(tilted);
            Assert.AreEqual(2, axis.w);
            Assert.Less((tilted.MultiplyVector(axis) - 3 * Vector3.up).magnitude, 1e-5f);
            Assert.AreEqual(Vector4.zero, f.QuietAxis(tilted));
            Assert.IsFalse(default(QuestSplatField).WithQuietZone().Active);
            foreach (float invalid in new[] { -1f, 20f, float.PositiveInfinity, float.NaN })
                Assert.IsFalse(quiet.WithQuietZone(invalid).Active);
        }

        [Test]
        public void InvalidInfluenceNeverPromotesATrackedEffectToTheFullScene()
        {
            var f = QuestSplatField.Sample(QuestFieldPattern.Fireworks, Vector3.forward,
                1.5, Vector3.one, 1).WithEmitter();
            foreach (float radius in new[] { -1f, .009f, 10001f, float.NaN, float.PositiveInfinity })
                Assert.AreEqual(default(QuestSplatField), f.WithInfluence(Vector3.zero, radius));
            foreach (float radius in new[] { 0f, .01f, 6f, 10000f })
            {
                Assert.IsTrue(f.WithInfluence(Vector3.up, radius).Active);
                Assert.IsFalse(f.WithInfluence(Vector3.positiveInfinity, radius).Active);
                Assert.IsFalse(f.WithInfluence(Vector3.one * float.NaN, radius).Active);
            }
            var far = QuestSplatField.Sample(QuestFieldPattern.Tide, Vector3.right * 1.1e19f, 0, Vector3.one, 0);
            Assert.IsTrue(far.Active);
            Assert.IsFalse(far.WithInfluence(Vector3.left * 1.1e19f, 2).Active);
        }

        [Test]
        public void AllProgramsAreFiniteBoundedAndDeterministic()
        {
            var point = new Vector3(-2, .5f, 4);
            var variants = System.Enum.GetValues(typeof(QuestFieldPattern));
            Assert.AreEqual(161, variants.Length);
            var visited = new bool[20, 10];
            foreach (QuestFieldPattern pattern in variants)
            {
                if (pattern == QuestFieldPattern.Off) continue;
                var bands = new Vector3(-1, .2f, 4);
                var a = QuestSplatField.Sample(pattern, point, 1.25, bands, 2, 1.2f, 2, .5f);
                Assert.IsTrue(a.Active);
                int raw = (int)pattern;
                Assert.AreEqual(raw <= 60 ? (raw - 1) / 6 : 10 + (raw - 61) / 10, a.Family);
                Assert.AreEqual(raw <= 60 ? (raw - 1) % 6 : (raw - 61) % 10, (int)a.Clock.y);
                Assert.IsFalse(visited[a.Family, (int)a.Clock.y]);
                visited[a.Family, (int)a.Clock.y] = true;
                Assert.AreEqual(pattern, a.Pattern);
                Assert.AreEqual(1.25f, a.Clock.x);
                Assert.AreEqual(1f, a.Clock.z);
                Assert.AreEqual(4f, a.Clock.w);
                Assert.AreEqual(new Vector4(0, .2f, 1, 1), a.Signal);
                Assert.AreEqual(new Vector4(-2, .5f, 4, .5f), a.Origin);
                Assert.AreEqual(a, QuestSplatField.Sample(pattern, point, 6400001.25, bands, 2, 1.2f, 2, .5f));
                // The twenty physical paint styles also work without a song clock.
                Assert.AreEqual(raw >= 61 && raw <= 80,
                    QuestSplatField.Sample(pattern, point, 3, Vector3.zero, 0).Active);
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
            Assert.IsFalse(QuestSplatField.Sample((QuestFieldPattern)161, a, 1, a, 0).Active);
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
        public void MusicRayUsesBothTransformsInTheCurrentScanUnits()
        {
            var field = QuestSplatField.Sample(QuestFieldPattern.VoxelWave, Vector3.up, 3, Vector3.one, .75f);
            var prior = Matrix4x4.TRS(new Vector3(3, -2, 1), Quaternion.Euler(12, -30, 8), new Vector3(-2, 2, 2));
            var now = Matrix4x4.TRS(new Vector3(4, -1, 0), Quaternion.Euler(-8, 24, 42), Vector3.one * .75f);
            var sortedEye = new Vector3(.3f, .8f, -.2f);
            var liveEye = new Vector3(.4f, .55f, -.5f);
            foreach (float oldScale in new[] { -.5f, .5f, 4f })
            foreach (float scale in new[] { .25f, 1f, -2f })
            {
                var oldMatrix = prior * Matrix4x4.Scale(Vector3.one * oldScale);
                var newMatrix = now * Matrix4x4.Scale(Vector3.one * scale);
                Assert.IsTrue(field.TryFrameEyes(newMatrix, liveEye, oldMatrix, sortedEye, scale,
                    out var live, out var shift));
                Assert.AreEqual(.75f, live.w, 1e-5f);
                Assert.AreEqual(((Vector3)shift).sqrMagnitude, shift.w, 1e-5f);
                Assert.Less(Vector3.Distance(now.MultiplyPoint3x4(live), liveEye), 1e-5f);
                var previous = ((Vector3)live - (Vector3)shift) * (oldScale / scale);
                Assert.Less(Vector3.Distance(prior.MultiplyPoint3x4(previous), sortedEye), 2e-5f);
                Assert.IsTrue(field.TryFrameEyes(newMatrix, liveEye, newMatrix, liveEye, scale,
                    out _, out var current));
                Assert.AreEqual(Vector4.zero, current);
            }
            var invalid = Matrix4x4.Scale(new Vector3(1, 2, 1));
            Assert.IsFalse(field.TryFrameEyes(invalid, liveEye, prior, sortedEye, 1, out _, out _));
            Assert.IsFalse(field.TryFrameEyes(now, liveEye, invalid, sortedEye, 1, out _, out _));
            var far = Vector3.right * 1.1e19f;
            Assert.IsFalse(field.TryFrameEyes(Matrix4x4.identity, far, Matrix4x4.identity, -far, 1,
                out _, out var overflow));
            Assert.AreEqual(Vector4.zero, overflow);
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
