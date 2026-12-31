#if UNITY_EDITOR
using System.Collections;
using System.IO;
using System.IO.Compression;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using CompressionLevel = System.IO.Compression.CompressionLevel;

namespace SplatXR.Tests
{

    // The host changes membership before the participating renderers update.
    [DefaultExecutionOrder(-900)]
    internal sealed class ScanRemoveInput : MonoBehaviour
    {
        internal System.Action Next;
        internal System.Exception Failure;
        private void Update()
        {
            var step = Next;
            Next = null;
            if (step == null) return;
            try { step(); } catch (System.Exception e) { Failure = e; }
        }
    }

    public sealed class QuestScanWaitingRoomTests
    {
        private static string WriteScene(ZipArchive zip, string name, float z, Vector3 rgb)
        {
            QuestSplatData At(float depth) => new QuestSplatData(new Vector3(0, 0, depth), rgb, .85f,
                new Vector3(.003f, 0, 0), new Vector3(.003f, 0, .003f));
            var points = new[] { At(z), At(z + 2f), At(z + 4f) };
            var tree = new QuestLodTree(new[] { 0, 1, 2 }, new[] { new QuestLodCell(0, 3, 0) },
                new[] { points[1], points[1], points[1] });
            using var payload = new MemoryStream();
            string id = QuestScenePackage.Write(payload, points, tree, new[] { 1f, 1f, 1f });
            using var stream = zip.CreateEntry("assets/" + name, CompressionLevel.NoCompression).Open();
            payload.WriteTo(stream);
            return id;
        }

        [UnityTest]
        public IEnumerator OnlyTwoCompatibleOffersMayQueueTheWaitingRoomOnce() => Run(false);

        [UnityTest]
        public IEnumerator MovingEitherPropKeepsTheWholeGroupInOrderAndTheWaitingRoomExclusive() => Run(true);

        [UnityTest]
        public IEnumerator RemoveMiddleRetainsTheLastPropsOrderImmediately() => Run(true, 1);

        [UnityTest]
        public IEnumerator RemoveLastRetainsTheFirstPropsOrderImmediately() => Run(true, 2);

        [UnityTest]
        public IEnumerator InsertFirstPreservesLastAndUsesPreloadedSelection() => Run(true, insert: 1);

        [UnityTest]
        public IEnumerator AppendPreservesFirstAndUsesPreloadedSelection() => Run(true, insert: 2);

        [UnityTest]
        public IEnumerator UnpreparedInsertionLeavesTheOriginalPairIntact() => Run(true, insert: -1);

        private static IEnumerator Run(bool multiple, int remove = 0, int insert = 0)
        {
            if (!QuestSplatRenderer.IsSupported || GraphicsSettings.currentRenderPipeline ||
                !SystemInfo.supportsComputeShaders || SystemInfo.maxComputeBufferInputsCompute < 3 ||
                QualitySettings.activeColorSpace != ColorSpace.Linear || UnityEngine.XR.XRSettings.enabled ||
                (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Vulkan &&
                 SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11))
                Assert.Ignore("Requires linear Built-in PlayMode with a non-XR Duo compute view.");
            yield return null;
            const int size = 512;
            int mask = (1 << 29) | (1 << 28) | (multiple ? 1 << 27 : 0);
            int total = multiple ? 9 : 6;
            string archive = Path.Combine(Application.temporaryCachePath,
                "sxr-wait-" + System.Guid.NewGuid().ToString("N") + ".zip");
            string path = UnityEditor.AssetDatabase.GUIDToAssetPath("df7104a321fe4977b634b76f242af262");
            var project = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
            var material = new Material(Shader.Find("SplatXR/SplatShader"));
            var composite = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            var rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
            var previous = Camera.main;
            var root = new GameObject("Waiting pair");
            var view = root.AddComponent<Camera>();
            QuestScanGroup group = null;
            QuestSceneLibrary Prepare(string file, string id, int layer)
            {
                var go = new GameObject(file) { layer = layer };
                go.SetActive(false);
                go.transform.SetParent(root.transform, false);
                var mesh = go.AddComponent<MeshRenderer>();
                mesh.sharedMaterial = material;
                mesh.enabled = false;
                var model = go.AddComponent<BaseRendererSplatXR>();
                model.useQuestRenderer = model.questRequireBuffered = model.questPacked = true;
                model.questTrimEdges = model.questPreciseRoomSort = model.questDenseProxies = true;
                model.questSkipPixelEstimate = true;
                model.questSplatBudget = 3;
                // Keep the hidden first order stable. Attach invalidates hasView
                // and schedules a fresh worker on the next renderer Update.
                model.questSortInterval = 60f;
                if (layer == 29)
                {
                    model.questScanComposite = composite;
                    model.questIsolatedScanSide = 400;
                }
                var library = go.AddComponent<QuestSceneLibrary>();
                library.loadFirstOnEnable = false;
                if (insert > 0 && layer == 29 - insert) library.GroupJoinBudget = 3;
                go.SetActive(true);
                library.LoadVerifiedArchive(archive, file, id);
                return library;
            }
            int Attached() => view.GetCommandBuffers(CameraEvent.BeforeForwardAlpha).Length;
            Color Capture()
            {
                view.Render();
                var old = RenderTexture.active;
                try
                {
                    RenderTexture.active = rt;
                    pixel.ReadPixels(new Rect(size / 2, size / 2, 1, 1), 0, 0, false);
                    return pixel.GetPixel(0, 0);
                }
                finally { RenderTexture.active = old; }
            }
            try
            {
                if (previous) previous.enabled = false;
                view.tag = "MainCamera";
                view.clearFlags = CameraClearFlags.SolidColor;
                view.backgroundColor = Color.clear;
                view.renderingPath = RenderingPath.Forward;
                view.allowMSAA = view.allowHDR = false;
                view.nearClipPlane = .05f;
                view.transform.position = Vector3.up * .015625f;
                view.transform.LookAt(Vector3.forward * 2f);
                view.cullingMask = mask;
                Assert.IsTrue(rt.Create());
                view.targetTexture = rt;
                Assert.AreEqual(view, Camera.main);
                string redId, blueId, greenId = null;
                using (var output = new FileStream(archive, FileMode.CreateNew, FileAccess.Write))
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
                {
                    redId = WriteScene(zip, "room.sxrq", 2f, Vector3.right);
                    blueId = WriteScene(zip, "prop.sxrq", 1f, Vector3.forward);
                    if (multiple) greenId = WriteScene(zip, "second.sxrq", .5f, Vector3.up);
                }
                var room = Prepare("room.sxrq", redId, 29);
                var prop = Prepare("prop.sxrq", blueId, 28);
                var other = multiple ? Prepare("second.sxrq", greenId, 27) : null;
                var props = multiple ? new[] { prop, other } : new[] { prop };
                var a = room.GetComponent<BaseRendererSplatXR>();
                var b = prop.GetComponent<BaseRendererSplatXR>();
                bool WaitingRoom() => multiple ? group.TryQueueWaitingRoomForGroup(view, room, props) :
                    group.TryQueueWaitingRoom(view, room, prop);
                for (int i = 0; i < 300 && (room.IsLoading || prop.IsLoading || (other && other.IsLoading)); ++i) yield return null;
                Assert.AreEqual(redId, room.CurrentContentId, room.LastError);
                Assert.AreEqual(blueId, prop.CurrentContentId, prop.LastError);
                Assert.IsTrue(room.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"), project,
                    Shader.Find("Hidden/SplatXR/QuestScanPrepared"), QuestScanGroup.RequiredEntries(total)));
                room.GetComponent<MeshRenderer>().enabled = true;
                Assert.IsTrue(QuestScanGroup.SupportsPair(view, room, prop));
                Assert.IsTrue(QuestScanGroup.SupportsGroup(view, room, props));
                Assert.IsFalse(QuestScanGroup.SupportsGroup(view, room, null));
                Assert.IsFalse(QuestScanGroup.SupportsGroup(view, room, new QuestSceneLibrary[0]));
                Assert.IsFalse(QuestScanGroup.SupportsGroup(view, room, new QuestSceneLibrary[256]));
                Assert.IsFalse(QuestScanGroup.SupportsGroup(view, room, new[] { prop, null }));
                Assert.IsFalse(QuestScanGroup.SupportsGroup(view, room, new[] { prop, prop }));
                Assert.IsFalse(QuestScanGroup.SupportsGroup(view, room, new[] { prop, room }));
                if (multiple)
                {
                    Assert.AreEqual(greenId, other.CurrentContentId, other.LastError);
                    view.cullingMask &= ~(1 << 27);
                    Assert.IsFalse(QuestScanGroup.SupportsGroup(view, room, props));
                    view.cullingMask = mask;
                }
                if (insert != 0)
                {
                    int position = System.Math.Abs(insert) - 1;
                    var joined = props[position];
                    var prior = props[1 - position];
                    Assert.IsTrue(QuestScanGroup.TryCreate(room, total, out group, prior));
                    prior.GetComponent<MeshRenderer>().enabled = true;
                    for (int i = 0; i < 120; ++i)
                    {
                        yield return null;
                        if (group.QueuedInFrame(Time.frameCount)) break;
                    }
                    Assert.IsTrue(group.QueuedInFrame(Time.frameCount));
                    Assert.AreEqual(6, group.Count);
                    var currentOrder = group.Order;
                    var input = root.AddComponent<ScanRemoveInput>();
                    Assert.IsFalse(group.TryInsert(view, room, joined, position));
                    int changed = -1;
                    input.Next = () =>
                    {
                        Assert.IsFalse(group.TryInsert(view, room, null, position));
                        Assert.IsFalse(group.TryInsert(view, room, room, position));
                        Assert.IsFalse(group.TryInsert(view, room, prior, position));
                        Assert.IsFalse(group.TryInsert(view, room, joined, -1));
                        Assert.IsFalse(group.TryInsert(view, room, joined, 2));
                        group.Limit = 8;
                        Assert.IsFalse(group.TryInsert(view, room, joined, position));
                        group.Limit = total;
                        Assert.AreEqual(6, group.Count);
                        Assert.AreSame(currentOrder, group.Order);
                        var mesh = joined.GetComponent<MeshRenderer>();
                        Assert.IsFalse(mesh.enabled);
                        mesh.enabled = true;
                        Assert.IsFalse(group.TryInsert(view, room, joined, position));
                        mesh.enabled = false;
                        bool added = group.TryInsert(view, room, joined, position);
                        Assert.AreEqual(insert > 0, added);
                        if (added)
                        {
                            Assert.Zero(Attached());
                            Assert.Zero(group.Count);
                            mesh.enabled = true;
                        }
                        changed = Time.frameCount;
                    };
                    yield return null;
                    Assert.IsNull(input.Failure, input.Failure?.ToString());
                    Assert.AreEqual(Time.frameCount, changed);
                    Assert.IsTrue(group.QueuedInFrame(changed), group.Status.ToString());
                    Assert.AreEqual(insert > 0 ? 9 : 6, group.Count);
                    Assert.AreSame(currentOrder, group.Order);
                    Assert.AreEqual(1, Attached());
                    Assert.AreEqual(insert > 0, joined.GetComponent<BaseRendererSplatXR>().QuestLastSubmission.InFrame(changed));
                    var image = Capture();
                    Assert.Greater(image.g, image.b + .2f);
                    Assert.Greater(image.g, image.r + .2f);
                    other.transform.localPosition = Vector3.forward * 3f;
                    yield return null;
                    Assert.IsTrue(group.QueuedInFrame(Time.frameCount));
                    var moved = Capture();
                    Assert.Greater(insert > 0 ? moved.b : moved.r, moved.g + .2f);
                    Assert.Greater(insert > 0 ? moved.b : moved.r, (insert > 0 ? moved.r : moved.b) + .2f);
                    yield break;
                }
                Assert.IsTrue(QuestScanGroup.TryCreate(room, total, out group, props));
                if (multiple) other.GetComponent<MeshRenderer>().enabled = true;
                prop.GetComponent<MeshRenderer>().enabled = true;
                Assert.IsFalse(WaitingRoom(), "No offers yet.");
                yield return null;
                Assert.AreEqual(Time.frameCount, group.Frame);
                Assert.AreEqual(QuestScanGroupStatus.Waiting, group.Status);
                Assert.Zero(Attached(), "Binding must not opt in to drawing the background alone.");
                Assert.IsFalse(a.QuestLastSubmission.InFrame(Time.frameCount));
                Assert.IsFalse(b.QuestLastSubmission.InFrame(Time.frameCount));
                Assert.IsFalse(group.TryQueueWaitingRoomForGroup(view, room, null));
                Assert.IsFalse(group.TryQueueWaitingRoomForGroup(view, room, new[] { room }));
                if (multiple)
                {
                    Assert.IsFalse(group.TryQueueWaitingRoom(view, room, prop));
                    Assert.IsFalse(group.TryQueueWaitingRoomForGroup(view, room, new[] { prop }));
                    Assert.IsFalse(group.TryQueueWaitingRoomForGroup(view, room, new[] { other, prop }));
                    Assert.IsFalse(group.TryQueueWaitingRoomForGroup(view, room, new[] { prop, prop }));
                    Assert.IsFalse(group.TryQueueWaitingRoomForGroup(view, room, new[] { prop, null }));
                    view.cullingMask &= ~(1 << 27);
                    Assert.IsFalse(WaitingRoom());
                    view.cullingMask = mask;
                    other.transform.localPosition = Vector3.forward;
                    Assert.IsFalse(WaitingRoom(), "A stale offer from the last member is unsafe.");
                    other.transform.localPosition = Vector3.zero;
                }
                view.cullingMask = 1 << 29;
                Assert.IsFalse(WaitingRoom(), "A hidden prop invalidates the pair.");
                view.cullingMask = mask;
                a.questUsePortalPair = true;
                Assert.IsFalse(WaitingRoom(), "A portal owns the view.");
                a.questUsePortalPair = false;
                material.SetFloat("_Brightness", .5f);
                Assert.IsFalse(WaitingRoom(), "Changed source material.");
                material.SetFloat("_Brightness", 1f);
                var skew = view.projectionMatrix;
                skew.m20 = .1f;
                view.projectionMatrix = skew;
                Assert.IsFalse(WaitingRoom(), "Oblique lens.");
                view.ResetProjectionMatrix();
                group.Limit = total - 1;
                Assert.IsFalse(WaitingRoom(), "The complete candidate must fit.");
                group.Limit = total;
                Assert.Zero(Attached());
                group.SetManualSpot(new Vector4(0, 0, 2, .28f));
                Assert.IsTrue(WaitingRoom());
                Assert.IsFalse(WaitingRoom(), "Never duplicate a submission.");
                Assert.AreEqual(QuestScanGroupStatus.Waiting, group.Status);
                Assert.Zero(group.Count);
                Assert.AreEqual(1, Attached());
                Assert.IsTrue(a.QuestLastSubmission.InFrame(Time.frameCount));
                Assert.IsTrue(a.QuestLastSubmission.PreparedProjection);
                Assert.AreEqual(3, a.QuestLastSubmission.Splats);
                Assert.IsFalse(b.QuestLastSubmission.InFrame(Time.frameCount));
                var onlyRoom = Capture();
                Assert.Greater(onlyRoom.r, onlyRoom.b + .2f);
                Assert.Greater(onlyRoom.r, .85f, "A waiting room has no visible prop to ground.");
                view.projectionMatrix = skew;
                Assert.Less(Capture().a, .01f);
                Assert.Zero(Attached(), "PreCull must not retry on the unapproved vertex path.");
                view.ResetProjectionMatrix();
                for (int i = 0; i < 120; ++i)
                {
                    yield return null;
                    if (group.QueuedInFrame(Time.frameCount)) break;
                    Assert.IsTrue(WaitingRoom(), group.Status.ToString());
                }
                Assert.IsTrue(group.QueuedInFrame(Time.frameCount));
                Assert.IsFalse(WaitingRoom());
                Assert.AreEqual(total, group.Count);
                Assert.AreEqual(1, Attached());
                var paired = Capture();
                if (remove != 0)
                {
                    var take = remove == 1 ? prop : other;
                    var keep = remove == 1 ? other : prop;
                    var before = group.Order;
                    var input = root.AddComponent<ScanRemoveInput>();
                    Assert.IsFalse(group.TryRemove(view, room, take), "Cannot change a submitted frame.");
                    Assert.AreEqual(total, group.Count);
                    int changed = -1;
                    input.Next = () =>
                    {
                        Assert.IsFalse(group.TryRemove(null, room, take));
                        Assert.IsFalse(group.TryRemove(view, room, null));
                        Assert.IsFalse(group.TryRemove(view, room, room));
                        Assert.IsFalse(group.TryRemove(view, take, keep));
                        Assert.IsTrue(group.QueuedInFrame(Time.frameCount - 1));
                        Assert.AreEqual(total, group.Count);
                        Assert.IsTrue(group.TryRemove(view, room, take));
                        Assert.AreSame(before, group.Order);
                        Assert.AreEqual(QuestScanGroupStatus.Waiting, group.Status);
                        Assert.Zero(group.Count);
                        Assert.Zero(Attached(), "Discard the previous draw before detaching the prop.");
                        Assert.IsFalse(group.TryRemove(view, room, keep));
                        take.gameObject.SetActive(false);
                        changed = Time.frameCount;
                    };
                    yield return null;
                    Assert.IsNull(input.Failure, input.Failure?.ToString());
                    Assert.AreEqual(Time.frameCount, changed);
                    Assert.IsTrue(group.QueuedInFrame(changed), group.Status.ToString());
                    Assert.AreEqual(6, group.Count);
                    Assert.AreSame(before, group.Order);
                    Assert.AreEqual(1, Attached());
                    Assert.IsTrue(keep.GetComponent<BaseRendererSplatXR>().QuestLastSubmission.InFrame(changed));
                    var retained = Capture();
                    Assert.Greater(remove == 1 ? retained.g : retained.b, retained.r + .2f);
                    Assert.Greater(remove == 1 ? retained.g : retained.b,
                        (remove == 1 ? retained.b : retained.g) + .2f);
                    keep.transform.localPosition = Vector3.forward * 3f;
                    yield return null;
                    Assert.IsTrue(group.QueuedInFrame(Time.frameCount));
                    Assert.AreEqual(6, group.Count);
                    var moved = Capture();
                    Assert.Greater(moved.r, moved.g + .2f);
                    Assert.Greater(moved.r, moved.b + .2f);
                    input.Next = () =>
                    {
                        Assert.IsFalse(group.TryRemove(view, room, keep), "The last pair has to be disposed.");
                        group.Limit = 5;
                    };
                    yield return null;
                    Assert.IsNull(input.Failure, input.Failure?.ToString());
                    Assert.IsFalse(group.QueuedInFrame(Time.frameCount));
                    Assert.AreEqual(QuestScanGroupStatus.Capacity, group.Status);
                    Assert.Zero(Attached());
                    group.Dispose();
                    Assert.IsFalse(group.TryRemove(view, room, keep));
                    yield break;
                }
                if (multiple)
                {
                    Assert.Greater(paired.g, paired.b + .2f);
                    Assert.Greater(paired.g, paired.r + .2f);
                    other.transform.localPosition = Vector3.forward * 3f;
                    yield return null;
                    Assert.IsTrue(group.QueuedInFrame(Time.frameCount));
                    Assert.AreEqual(total, group.Count);
                    var blue = Capture();
                    Assert.Greater(blue.b, blue.g + .2f);
                    Assert.Greater(blue.b, blue.r + .2f);
                    prop.transform.localPosition = Vector3.forward * 2f;
                    yield return null;
                    Assert.IsTrue(group.QueuedInFrame(Time.frameCount));
                    Assert.AreEqual(total, group.Count);
                    var red = Capture();
                    Assert.Greater(red.r, red.g + .2f);
                    Assert.Greater(red.r, red.b + .2f);
                }
                else Assert.Greater(paired.b, paired.r + .2f);
                group.Limit = total - 1;
                yield return null;
                Assert.AreEqual(QuestScanGroupStatus.Capacity, group.Status);
                Assert.IsFalse(WaitingRoom());
                Assert.Zero(Attached());
                Assert.Less(Capture().a, .01f);
            }
            finally
            {
                group?.Dispose();
                root.SetActive(false);
                view.targetTexture = null;
                Object.Destroy(root);
                Object.Destroy(pixel);
                Object.Destroy(rt);
                Object.Destroy(material);
                if (previous) previous.enabled = true;
                if (File.Exists(archive)) File.Delete(archive);
            }
        }
    }
}
#endif
