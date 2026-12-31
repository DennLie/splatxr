using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace SplatXR.Tests
{
    public sealed class QuestScanGroupTests
    {
        [Test]
        public void ProjectedRecordReserveCoversPartialRowsWithoutWrapping()
        {
            Assert.AreEqual(2, QuestScanGroup.RequiredEntries(1));
            Assert.AreEqual(17, QuestScanGroup.RequiredEntries(16));
            Assert.AreEqual(19, QuestScanGroup.RequiredEntries(17));
            Assert.AreEqual(425000, QuestScanGroup.RequiredEntries(400000));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => QuestScanGroup.RequiredEntries(0));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => QuestScanGroup.RequiredEntries(int.MaxValue));
            Assert.IsFalse(QuestScanGroup.TryCreate(null, 10, out var group));
            Assert.IsNull(group);
        }

        [Test]
        public void AJoinedScatterCanMoveWithoutReadingWorkerArraysAgain()
        {
            var points = new Vector3[QuestScenePackage.RecordCount(3)];
            points[0].z = 1; points[1].z = 3; points[2].z = 2;
            var order = new QuestScanOrder(6);
            var anchor = new QuestAnchorOrder(3);
            anchor.SetSource(new[] { 0, 1, 2 }, points, 3);
            var source = new QuestScanOrder.Source(points, 3, 3, true);
            var model = Matrix4x4.identity;
            Assert.AreEqual(3, anchor.Sort(model, default));
            Assert.AreEqual(QuestScanOrder.Result.Ok,
                anchor.CaptureGroup(order, source, anchor.Order, 17, model, default));
            var original = new[] { new QuestScanOrder.Member(0, source, model) };
            Assert.AreEqual(QuestScanOrder.Result.Ok, order.Build(original, default, 3));
            CollectionAssert.AreEqual(new uint[] { 1, 2, 0 }, new System.ArraySegment<uint>(order.Packed, 0, 3));
            anchor.Order[1] = -1;
            Assert.AreEqual(QuestScanOrder.Result.InvalidSelection,
                anchor.CaptureGroup(order, source, anchor.Order, 18, model, default));
            Assert.IsTrue(source.Matches(17, default));
            Assert.AreEqual(QuestScanOrder.Result.Ok, order.PrepareMotion(source));
            Assert.AreEqual(QuestScanOrder.Result.Stale, order.Build(original, default, 3));
            model.m23 = -4;
            Assert.AreEqual(QuestScanOrder.Result.Ok, order.Build(
                new[] { new QuestScanOrder.Member(1, source, model) }, default, 3));
            CollectionAssert.AreEqual(new uint[] { 0x1000000, 0x1000002, 0x1000001 },
                new System.ArraySegment<uint>(order.Packed, 0, 3));
            CollectionAssert.AreEqual(new[] { 2, 1, 0 }, order.Targets.Slice(0, 3).ToArray());
        }

        [Test]
        public void RankedRoomWinsEqualDepthAcrossTwoPropsAndSurvivesMotion()
        {
            var order = new QuestScanOrder(7);
            var matrix = Matrix4x4.identity;
            QuestScanOrder.Source Source(params float[] z)
            {
                var centers = new Vector3[QuestScenePackage.RecordCount(z.Length)];
                for (int i = 0; i < z.Length; ++i) centers[i].z = z[i];
                return new QuestScanOrder.Source(centers, z.Length, z.Length, true);
            }
            var room = Source(2, 1, 2);
            var first = Source(3, 2);
            var second = Source(1, 3);
            ushort near = QuestSplatSelection.PreciseDistanceKey(1);
            ushort far = QuestSplatSelection.PreciseDistanceKey(4);
            var ends = new int[65536];
            for (int i = 0; i <= far; ++i) ends[i] = i <= near ? 3 : 2;
            Assert.AreEqual(QuestScanOrder.Result.Ok, order.CaptureScatter(room,
                new[] { 0, 2, 1 }, new[] { 0, 1, 2 }, new[] { far, near, far }, ends, 1, matrix, default));
            Assert.AreEqual(QuestScanOrder.Result.Ok, order.Capture(first, new[] { 0, 1 }, 1));
            Assert.AreEqual(QuestScanOrder.Result.Ok, order.Capture(second, new[] { 1, 0 }, 1));
            var members = new[] { new QuestScanOrder.Member(2, second, matrix),
                new QuestScanOrder.Member(0, room, matrix), new QuestScanOrder.Member(1, first, matrix) };
            Assert.AreEqual(QuestScanOrder.Result.Ok, order.Build(members, default, 7, QuestScanOrder.Mode.Duo));
            Assert.AreEqual(2, order.Rows.Length);
            CollectionAssert.AreEqual(new[] { 2, 3, 5, 0, 4, 1, 6 }, order.Targets.ToArray());
            Assert.AreEqual(QuestScanOrder.Result.Ok, order.Build(members, default, 7));
            CollectionAssert.AreEqual(new uint[] { 0x1000000, 0x2000001, 0, 2, 0x1000001, 1, 0x2000000 },
                order.Packed);
            Assert.AreEqual(QuestScanOrder.Result.Ok, order.PrepareMotion(room));
            matrix.m23 = 2;
            members[1] = new QuestScanOrder.Member(0, room, matrix);
            Assert.AreEqual(QuestScanOrder.Result.Ok, order.Build(members, default, 7, QuestScanOrder.Mode.Duo));
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 5, 4, 6 }, order.Targets.ToArray());
        }

#if UNITY_EDITOR
        private static QuestScenePackage Scene(float firstZ, Vector3 rgb)
        {
            QuestSplatData At(float depth) => new QuestSplatData(new Vector3(0, 0, depth), rgb, .85f,
                new Vector3(.003f, 0, 0), new Vector3(.003f, 0, .003f));
            var layers = new[] { At(firstZ), At(firstZ + 2f), At(firstZ + 4f) };
            var tree = new QuestLodTree(new[] { 0, 1, 2 }, new[] { new QuestLodCell(0, 3, 0) },
                new[] { layers[1], layers[1], layers[1] });
            using var stream = new MemoryStream();
            string id = QuestScenePackage.Write(stream, layers, tree, new[] { 1f, 1f, 1f });
            stream.Position = 0;
            return QuestScenePackage.Read(stream, expectedId: id);
        }

        [UnityTest]
        public IEnumerator MovingPagedScanCrossesTheRoomAndRejectsPartialFrames() => LivePair(false);

        [UnityTest]
        public IEnumerator ManualSpotExpiresAndCannotReachThePagedPropOrAnEmptyPair() => LivePair(true);

        private static IEnumerator LivePair(bool contact)
        {
            if (!QuestSplatRenderer.IsSupported || GraphicsSettings.currentRenderPipeline ||
                !SystemInfo.supportsComputeShaders || SystemInfo.maxComputeBufferInputsVertex < 4 ||
                SystemInfo.maxComputeBufferInputsCompute < 5 || QualitySettings.activeColorSpace != ColorSpace.Linear ||
                (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Vulkan &&
                 SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11))
                Assert.Ignore("Requires a linear Built-in view and packed Duo compute.");
            const int size = 512;
            var camera = new GameObject("Group test").AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            camera.nearClipPlane = .05f;
            if (contact)
            {
                camera.transform.position = Vector3.up * .03125f;
                camera.transform.LookAt(Vector3.forward);
            }
            camera.cullingMask = (1 << 29) | (1 << 28);
            var room = new GameObject("Red room") { layer = 29 };
            var item = new GameObject("Blue prop") { layer = 28 };
            var material = new Material(Shader.Find("SplatXR/SplatShader"));
            var composite = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            string path = UnityEditor.AssetDatabase.GUIDToAssetPath("df7104a321fe4977b634b76f242af262");
            var project = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
            var rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
            using var a = new QuestSplatRenderer(material, 3, true, null, prepared: Scene(1, Vector3.right));
            using var b = new QuestSplatRenderer(material, 3, true, null, 2L * QuestPackedSplatData.Stride,
                Scene(2, Vector3.forward));
            QuestScanGroup group = null;
            int Attached() => camera.GetCommandBuffers(CameraEvent.BeforeForwardAlpha).Length;
            Color Capture()
            {
                camera.Render();
                var previous = RenderTexture.active;
                try
                {
                    RenderTexture.active = rt;
                    pixel.ReadPixels(new Rect(size / 2, size / 2, 1, 1), 0, 0, false);
                    return pixel.GetPixel(0, 0);
                }
                finally { RenderTexture.active = previous; }
            }
            void Draw(QuestSplatRenderer target, GameObject go, QuestSplatColor color = default)
            {
                target.Render(camera, material, go.transform, 0, 0, false, default, default, default, 3, 0,
                    trimEdges: true, denseProxies: true, preciseDistance: true, skipPixelEstimate: true,
                    scanComposite: target == a ? composite : null, isolatedScanSide: target == a ? 400 : 0,
                    gameColor: color);
            }
            try
            {
                Assert.IsTrue(rt.Create());
                camera.targetTexture = rt;
                Assert.IsTrue(a.PreparePackage(5000));
                Assert.IsTrue(b.PreparePackage(5000));
                Assert.IsTrue(a.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"), project,
                    Shader.Find("Hidden/SplatXR/QuestScanPrepared"), QuestScanGroup.RequiredEntries(6)));
                Assert.IsTrue(a.PreparePaintLayer(project, 3));
                Assert.IsFalse(QuestScanGroup.TryBind(new[] { a, a }, 6, out _));
                Assert.IsFalse(QuestScanGroup.TryBind(new[] { a, b }, 7, out _));
                Assert.IsTrue(QuestScanGroup.TryBind(new[] { a, b }, 6, out group));
                Assert.IsFalse(QuestScanGroup.TryBind(new[] { a, b }, 6, out _));
                for (int wait = 0; wait < 120; ++wait)
                {
                    Draw(b, item); Draw(a, room);
                    if (group.QueuedInFrame(Time.frameCount)) break;
                    yield return null;
                }
                Assert.AreEqual(QuestScanGroupStatus.Queued, group.Status);
                Assert.AreEqual(6, group.Count);
                Assert.AreEqual(1, Attached());
                Assert.IsTrue(a.LastSubmission.PreparedProjection && b.LastSubmission.PreparedProjection);
                CollectionAssert.AreEqual(new[] { 1, 3, 5, 0, 2, 4 }, group.Order.Targets.ToArray());
                if (contact)
                {
                    var foot = new Vector4(0, 0, 1, .28f);
                    var clear = Capture();
                    Assert.Greater(clear.r, .5f);
                    Color Pair(QuestSplatColor color = default)
                    {
                        Draw(a, room, color);
                        Draw(b, item);
                        Assert.IsTrue(group.QueuedInFrame(Time.frameCount));
                        Assert.AreEqual(1, Attached());
                        return Capture();
                    }
                    void CheckContact(Color bright, Color dim)
                    {
                        Assert.Less(dim.r, bright.r - .05f);
                        Assert.AreEqual(bright.a, dim.a);
                    }
                    yield return null;
                    group.SetManualSpot(foot);
                    var dimmed = Pair();
                    CheckContact(clear, dimmed);
                    Assert.AreEqual(clear.b, dimmed.b);
                    yield return null;
                    Assert.AreEqual(clear, Pair(), "A missed refresh must disable contact.");
                    yield return null;
                    group.SetManualSpot(foot);
                    group.SetManualSpot(default);
                    Assert.AreEqual(clear, Pair(), "Cancellation before submission wins.");
                    yield return null;
                    group.SetManualSpot(foot);
                    group.SetManualSpot(new Vector4(0, 0, 1, .29f));
                    Assert.AreEqual(clear, Pair(), "Invalid attenuation cannot preserve a previous request.");
                    yield return null;
                    var motion = QuestSplatField.Sample(QuestFieldPattern.Plasma, new Vector3(0, 0, 2),
                        1.3, Vector3.one, .8f, .4f);
                    var live = default(QuestSplatColor).WithField(motion);
                    var unprotected = Pair(live);
                    yield return null;
                    group.SetManualSpot(foot);
                    Assert.AreEqual(unprotected, Pair(live));
                    yield return null;
                    var calm = default(QuestSplatColor).WithField(motion.WithQuietZone(2f));
                    var protectedRoom = Pair(calm);
                    yield return null;
                    group.SetManualSpot(foot);
                    CheckContact(protectedRoom, Pair(calm));
                    yield return null;
                    item.transform.position = Vector3.back;
                    var inFront = Pair();
                    Assert.Greater(inFront.b, .5f);
                    yield return null;
                    group.SetManualSpot(foot);
                    var overlay = Pair();
                    Assert.AreEqual(inFront.b, overlay.b, "Coincident paged prop must never inherit contact.");
                    Assert.AreEqual(inFront.a, overlay.a);
                    yield return null;
                    item.transform.position = Vector3.right * 30f;
                    Color alone = default;
                    for (int wait = 0; wait < 90; ++wait)
                    {
                        group.SetManualSpot(foot);
                        Draw(a, room); Draw(b, item);
                        if (group.Count == 3 && group.QueuedInFrame(Time.frameCount))
                        {
                            alone = Capture();
                            break;
                        }
                        yield return null;
                    }
                    Assert.AreEqual(3, group.Count);
                    Assert.IsTrue(group.QueuedInFrame(Time.frameCount));
                    Assert.Greater(alone.r, .85f);
                    group.Dispose();
                    group.SetManualSpot(foot);
                    yield return null;
                    Draw(a, room);
                    Assert.IsTrue(a.LastSubmission.PreparedProjection);
                    Assert.AreEqual(alone, Capture(), "An empty peer and a subsequent solo projection must match.");
                    yield break;
                }
                // Hiding the second scan before PreCull must withdraw the
                // entire group, including the leader's recorded commands.
                b.Render(camera, material, item.transform, 0, 0, false, default, default, default, 3, 0,
                    trimEdges: true, denseProxies: true, preciseDistance: true, skipPixelEstimate: true, submit: false);
                Assert.AreEqual(QuestScanGroupStatus.Waiting, group.Status);
                Assert.Zero(Attached());
                Draw(b, item); Draw(a, room);
                Assert.IsTrue(group.QueuedInFrame(Time.frameCount));
                Assert.AreEqual(1, Attached());
                var red = Capture();
                Assert.Greater(red.r, red.b + .2f);
                yield return null;
                item.transform.position = Vector3.back * 1.4f;
                Draw(a, room); Draw(b, item);
                var blue = Capture();
                Assert.Greater(blue.b, blue.r + .2f);
                Assert.AreEqual(1, Attached());
                yield return null;
                group.Limit = 5;
                Draw(b, item); Draw(a, room);
                Assert.AreEqual(QuestScanGroupStatus.Capacity, group.Status);
                Assert.IsFalse(a.LastSubmission.InFrame(Time.frameCount));
                Assert.IsFalse(b.LastSubmission.InFrame(Time.frameCount));
                Assert.Zero(Attached());
                Assert.Less(Capture().a, .01f);
                yield return null;
                group.Limit = 6;
                item.transform.position = Vector3.back;
                Draw(b, item); Draw(a, room);
                var equal = Capture();
                Assert.Greater(equal.b, equal.r + .2f);
                yield return null;
                Draw(a, room); Draw(b, item);
                Assert.AreEqual(equal, Capture());
                yield return null;
                var field = QuestSplatField.Sample(QuestFieldPattern.Plasma, new Vector3(0, 0, 2),
                    1.3, Vector3.one, .8f, .4f).WithPainting(QuestFieldPattern.Oil, Vector3.one, .7f);
                Draw(a, room, default(QuestSplatColor).WithField(field)); Draw(b, item);
                Assert.AreEqual(QuestFieldPattern.Oil, a.LastSubmission.GamePainting);
                Assert.AreEqual(QuestFieldPattern.Off, b.LastSubmission.GameField);
                Assert.Greater(Capture().a, .1f);
                yield return null;
                Draw(a, room, default(QuestSplatColor).WithField(
                    QuestSplatField.Passage(new Vector3(0, 0, 1), .2, .5f, .7f, .6f))); Draw(b, item);
                Assert.IsTrue(a.LastSubmission.Passage);
                Assert.IsFalse(b.LastSubmission.Passage);
                Assert.Greater(Capture().a, .1f);
                yield return null;
                Draw(b, item); Draw(a, room);
                camera.cullingMask = 1 << 29;
                Assert.Less(Capture().a, .01f);
                Assert.Zero(Attached());
                yield return null;
                camera.cullingMask |= 1 << 28;
                Draw(a, room); Draw(b, item);
                Assert.AreEqual(1, Attached());
                var skew = camera.projectionMatrix;
                skew.m20 = .1f;
                camera.projectionMatrix = skew;
                Assert.Less(Capture().a, .01f);
                Assert.Zero(Attached(), "A late incompatible lens must never replay the room alone.");
                camera.ResetProjectionMatrix();
                yield return null;
                item.transform.position = Vector3.right * 30f;
                for (int wait = 0; wait < 90; ++wait)
                {
                    Draw(a, room); Draw(b, item);
                    if (group.Count == 3 && group.QueuedInFrame(Time.frameCount)) break;
                    yield return null;
                }
                Assert.AreEqual(3, group.Count);
                Assert.Greater(Capture().r, .5f);
                group.Dispose();
                Assert.Zero(Attached());
                Assert.AreEqual(QuestScanGroupStatus.Disposed, group.Status);
                yield return null;
                Draw(a, room);
                Assert.IsTrue(a.LastSubmission.PreparedProjection);
                Assert.Greater(Capture().r, .5f, "Solo projection must never see the grouped tail.");
            }
            finally
            {
                group?.Dispose();
                camera.targetTexture = null;
                Object.Destroy(rt); Object.Destroy(pixel); Object.Destroy(material);
                Object.Destroy(item); Object.Destroy(room); Object.Destroy(camera.gameObject);
            }
        }
#endif
    }
}
