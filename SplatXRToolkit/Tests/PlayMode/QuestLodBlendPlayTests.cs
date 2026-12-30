using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace SplatXR.Tests
{
    public sealed class QuestLodBlendPlayTests
    {
        // One intact cell, with one colored sample per level. This exercises
        // real package I/O, the asynchronous selector and the Unity draw.
        private sealed class LiveScan : System.IDisposable
        {
            internal readonly Camera Eye;
            internal readonly Material Source;
            internal readonly QuestSplatRenderer Renderer;
            private readonly RenderTexture target;
            private readonly Texture2D pixel;
            private readonly GameObject model;

            internal LiveScan(bool withDetail = false, bool originals = false, bool paged = false)
                : this(withDetail, originals, paged, false) { }

            internal LiveScan(bool withDetail, bool originals, bool paged, bool clippedCell)
            {
                Eye = new GameObject("Live LoD camera").AddComponent<Camera>();
                Eye.enabled = false;
                Eye.allowHDR = false;
                Eye.allowMSAA = false;
                Eye.cullingMask = 1 << 29;
                Eye.clearFlags = CameraClearFlags.SolidColor;
                Eye.backgroundColor = Color.clear;
                int side = originals ? 513 : 129;
                target = new RenderTexture(side, side, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                Eye.targetTexture = target;
                pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
                model = new GameObject("Live LoD mesh") { layer = 29 };
                Source = new Material(Shader.Find("SplatXR/SplatShader"));

                QuestSplatData Point(Vector3 color, float opacity) =>
                    new QuestSplatData(new Vector3(0, 0, 2), color, opacity, new Vector3(.01f, 0, 0),
                        new Vector3(.01f, 0, .01f));
                var objects = new QuestSplatData[256];
                var proxies = new QuestSplatData[84];
                var ids = new int[256];
                for (int i = 0; i < 256; ++i)
                {
                    objects[i] = Point(Vector3.one, .1f);
                    ids[i] = i;
                }
                for (int i = 0; i < proxies.Length; ++i) proxies[i] = Point(Vector3.zero, 0);
                proxies[0] = Point(Vector3.forward, .9f);
                proxies[64] = Point(Vector3.up, .9f);
                proxies[80] = Point(Vector3.right, .9f);
                var cells = new[] { new QuestLodCell(0, 256, 0) };
                var detail = new[] { 1f, 1f, 1f };
                if (originals)
                {
                    // A second, fully culled cell leaves space below the
                    // original count for all 64 outgoing proxies.
                    var outside = new QuestSplatData(new Vector3(50, 0, 2), Vector3.zero, .1f,
                        new Vector3(.01f, 0, 0), new Vector3(.01f, 0, .01f));
                    System.Array.Resize(ref objects, 512);
                    System.Array.Resize(ref proxies, 168);
                    System.Array.Resize(ref ids, 512);
                    objects[0] = Point(Vector3.right, .9f);
                    for (int i = 1; i < 256; ++i) objects[i] = Point(Vector3.zero, 0);
                    for (int i = 256; i < 512; ++i) { objects[i] = outside; ids[i] = i; }
                    for (int i = 84; i < proxies.Length; ++i) proxies[i] = outside;
                    cells = new[] { cells[0], new QuestLodCell(256, 256, 84) };
                    detail = new[] { 1f, 1f, 1f, 1f, 1f, 1f };
                    Refine = Originals = true;
                    Eye.renderingPath = RenderingPath.Forward;
                }
                if (clippedCell)
                {
                    Assert.IsTrue(originals);
                    QuestSplatData Inner(int i) => new QuestSplatData(
                        new Vector3((i & 1) == 0 ? -.04f : .04f, 0, i == 1 ? 2.00000024f : 2f),
                        Vector3.one, .75f, new Vector3(.01f, 0, 0), new Vector3(.01f, 0, .01f));
                    for (int i = 0; i < 256; ++i) objects[i] = Inner(i);
                    for (int i = 0; i < 84; ++i) proxies[i] = Inner(i);
                    objects[256] = new QuestSplatData(new Vector3(.2f, 0, 2), Vector3.one, .75f,
                        new Vector3(.01f, 0, 0), new Vector3(.01f, 0, .01f));
                }
                var tree = new QuestLodTree(ids, cells, proxies);
                using var bytes = new System.IO.MemoryStream();
                QuestScenePackage.Write(bytes, objects, tree, detail);
                bytes.Position = 0;
                var data = QuestScenePackage.Read(bytes);
                QuestDetailViews views = null;
                if (withDetail)
                {
                    var slots = new int[24];
                    System.Array.Copy(ids, slots, slots.Length);
                    var level = new QuestDetailView(Vector3.zero, Quaternion.identity, 85, 129, 129, .064f, .01f,
                        1500, .12f, 5, 2400f, 256, slots);
                    views = new QuestDetailViews(data.ContentId, 256, new[] {level});
                }
                Renderer = new QuestSplatRenderer(Source, ids.Length, true, null,
                    paged ? 256 * QuestPackedSplatData.Stride : long.MaxValue, prepared: data, detailViews: views)
                    { AllowDetailViews = false };
                Assert.IsTrue(Renderer.PreparePackage(1000));
            }

            internal bool Refine, Originals;
            internal Shader Composite;

            internal T Member<T>(string name) => (T)typeof(QuestSplatRenderer).GetField(name,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(Renderer);
            internal GraphicsBuffer CurrentOrder => Member<GraphicsBuffer[]>("orders")[Member<int>("front")];

            internal void Tick(int limit, bool draw = true, bool mix = true, bool dense = true,
                QuestLocalPulse first = default, QuestLocalPulse second = default, QuestSplatColor color = default,
                Camera[] portals = null, bool fallback = false, Camera alternate = null)
            {
                Renderer.Render(alternate ? alternate : Eye, Source, model.transform, 0, 0, false, default, default, default, limit,
                    0, trimEdges: true, denseProxies: dense, preciseDistance: true, submit: draw,
                    skipPixelEstimate: true, stabilizeLod: true, gamePulse: first, secondPulse: second,
                    gameColor: color, blendLod: mix, portalLeft: portals?[0], portalRight: portals?[1],
                    queuePortal: portals != null, blendLodFallback: fallback, refineDistance: Refine,
                    blendOriginals: Originals, scanComposite: Composite, isolatedScanSide: Composite ? 401 : 0);
            }

            internal void Join()
            {
                var job = (System.Threading.Tasks.Task<int>)typeof(QuestSplatRenderer).GetField("pending",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(Renderer);
                Assert.IsNotNull(job, "Expected a new live selection");
                Assert.IsTrue(job.Wait(5000), "Selection timed out");
            }

            internal void JoinIfPending(string name = "pending")
            {
                var job = (System.Threading.Tasks.Task<int>)typeof(QuestSplatRenderer).GetField(name,
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(Renderer);
                if (job != null) Assert.IsTrue(job.Wait(5000));
            }

            internal float Centroid()
            {
                Eye.Render();
                var previous = RenderTexture.active;
                var strip = new Texture2D(129, 1, TextureFormat.RGBA32, false, true);
                try
                {
                    RenderTexture.active = target;
                    strip.ReadPixels(new Rect(0, 64, 129, 1), 0, 0);
                    var samples = strip.GetPixels32();
                    float moment = 0, sum = 0;
                    for (int i = 0; i < samples.Length; ++i)
                    {
                        moment += samples[i].a * (i - 64);
                        sum += samples[i].a;
                    }
                    Assert.Greater(sum, 100f);
                    return moment / sum;
                }
                finally
                {
                    RenderTexture.active = previous;
                    Object.Destroy(strip);
                }
            }

            internal Color32 Read(Camera camera = null)
            {
                if (!camera) camera = Eye;
                camera.Render();
                var previous = RenderTexture.active;
                try
                {
                    RenderTexture.active = camera.targetTexture;
                    pixel.ReadPixels(new Rect(camera.targetTexture.width / 2, camera.targetTexture.height / 2, 1, 1), 0, 0);
                    return pixel.GetPixels32()[0];
                }
                finally { RenderTexture.active = previous; }
            }

            public void Dispose()
            {
                Eye.targetTexture = null;
                Renderer.Dispose();
                target.Release();
                Object.Destroy(target);
                Object.Destroy(pixel);
                Object.Destroy(Eye.gameObject);
                Object.Destroy(model);
                Object.Destroy(Source);
            }
        }

        [UnityTest]
        public IEnumerator LiveQualitySwitchesReselectASteadyPoseAndReportThePublishedIds()
        {
            using var scan = new LiveScan(false, true, false, true);
            var active = scan.Renderer;
            foreach (int mask in new[] { 0, 1, 3, 2, 0 })
            {
                bool fill = (mask & 1) != 0, exact = (mask & 2) != 0;
                active.ConfigureLiveQuality(fill, exact);
                scan.Tick(320, draw: false, mix: false);
                scan.Join();
                yield return null;
                scan.Tick(320, draw: false, mix: false);
                int n = fill ? 257 : 65;
                Assert.AreEqual(n, active.SubmittedCount);
                Assert.AreEqual(fill ? 192 : 0, active.FilledVisibleCount);
                Assert.AreEqual(exact, active.UsingExactDistance);
                Assert.AreEqual(exact ? 36864 + 512 * 16 : 0, active.ExactScratchBytes);
                int[] ids = new int[n];
                scan.CurrentOrder.GetData(ids, 0, 0, n);
                Assert.AreEqual(256, ids[0]);
                Assert.AreEqual((fill ? 0 : 512) + (exact ? 1 : 0), ids[1]);
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator CompletedExactJobCannotPublishAfterAnOptOut()
        {
            using var scan = new LiveScan(false, true, true, true);
            var active = scan.Renderer;
            active.ConfigureLiveQuality(true, true);
            scan.Tick(320, draw: false, mix: false);
            scan.Join();
            // The thread has returned, but the result has not been consumed.
            active.ConfigureLiveQuality(false, false);
            scan.Tick(320, draw: false, mix: false);
            Assert.IsFalse(active.HasOrder);
            Assert.IsFalse(active.UsingExactDistance);
            Assert.Zero(active.FilledVisibleCount);
            Assert.Zero(active.ExactScratchBytes);
            scan.Join();
            yield return null;
            scan.Tick(320, draw: false, mix: false);
            Assert.AreEqual(65, active.SubmittedCount);
            Assert.IsFalse(active.UsingExactDistance);
            Assert.Zero(active.FilledVisibleCount);
        }

        [UnityTest]
        public IEnumerator DisablingQualityRetiresBothTaggedAndPlainBlendParents()
        {
            foreach (bool originals in new[] { false, true })
            {
                using var scan = new LiveScan(originals: originals);
                scan.Refine = true;
                var active = scan.Renderer;
                active.ConfigureLiveQuality(true, true);
                int target = originals ? 320 : 20;
                if (originals) yield return StartOriginalUpgrade(scan);
                else
                {
                    scan.Tick(4);
                    scan.Join();
                    yield return null;
                    scan.Tick(4);
                    yield return null;
                    scan.Tick(20);
                    scan.Join();
                    yield return null;
                    scan.Tick(20);
                }
                Assert.IsTrue(active.UsingExactDistance);
                Assert.AreEqual(originals ? 64 : 4, active.AdditionalProxies);
                Assert.LessOrEqual(active.SubmittedCount, target);
                yield return null;
                active.ConfigureLiveQuality(false, false);
                scan.Tick(target, draw: false, mix: false);
                Assert.Zero(active.AdditionalProxies);
                // The old clean GPU list can still cover this pose until
                // replacement. Its reported mode must describe that list.
                Assert.AreEqual(originals ? 256 : 16, active.SubmittedCount);
                Assert.IsTrue(active.UsingExactDistance);
                scan.Join();
                yield return null;
                scan.Tick(target, draw: false, mix: false);
                Assert.IsFalse(active.UsingExactDistance);
                Assert.Zero(active.ExactScratchBytes);
                if (originals) CleanOriginals(scan);
                else Assert.AreEqual(16, active.SubmittedCount);
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator ProtectedViewsCannotReuseAnExactLiveOrder()
        {
            using var scan = new LiveScan(true);
            scan.Refine = true;
            var active = scan.Renderer;
            active.ConfigureLiveQuality(true, true);
            scan.Tick(24, draw: false, mix: false);
            scan.Join();
            yield return null;
            scan.Tick(24, draw: false, mix: false);
            Assert.IsTrue(active.UsingExactDistance);
            active.AllowDetailViews = true;
            scan.Tick(24, draw: false, mix: false);
            Assert.IsFalse(active.UsingExactDistance);
            scan.Join();
            for (int i = 0; i < 4 && !active.UsingDetailView; ++i)
            {
                yield return null;
                scan.Tick(24, draw: false, mix: false);
                scan.JoinIfPending();
                scan.JoinIfPending("reserve");
            }
            Assert.IsTrue(active.UsingDetailView);
            Assert.IsFalse(active.UsingExactDistance);
            Assert.Zero(active.ExactScratchBytes);
            Assert.Zero(active.FilledVisibleCount);
        }

        [UnityTest]
        public IEnumerator PortalPairDropsThePreviousQualityAndUsesTheOrdinaryOrder()
        {
            using var scan = new LiveScan(originals: true);
            var active = scan.Renderer;
            active.ConfigureLiveQuality(true, true);
            yield return StartOriginalUpgrade(scan);
            Assert.IsTrue(active.UsingExactDistance);
            var eyes = new Camera[2];
            try
            {
                for (int i = 0; i < 2; ++i)
                {
                    var eye = eyes[i] = new GameObject("Live quality portal").AddComponent<Camera>();
                    eye.CopyFrom(scan.Eye);
                    eye.enabled = false;
                    eye.stereoTargetEye = StereoTargetEyeMask.None;
                    eye.targetTexture = new RenderTexture(scan.Eye.targetTexture.descriptor);
                    Assert.IsTrue(eye.targetTexture.Create());
                }
                scan.Tick(320, draw: false, portals: eyes);
                Assert.IsFalse(active.UsingExactDistance);
                Assert.Zero(active.AdditionalProxies);
                scan.Join();
                yield return null;
                scan.Tick(320, draw: false, portals: eyes);
                Assert.Zero(active.ExactScratchBytes);
                Assert.Zero(active.FilledVisibleCount);
                CleanOriginals(scan);
            }
            finally
            {
                foreach (var eye in eyes)
                {
                    if (!eye) continue;
                    var copy = eye.targetTexture;
                    eye.targetTexture = null;
                    if (copy && copy != scan.Eye.targetTexture) { copy.Release(); Object.Destroy(copy); }
                    Object.Destroy(eye.gameObject);
                }
            }
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator JoiningAScanGroupRetiresAnExactSoloOrderAndItsScratch()
        {
            using var first = new LiveScan(originals: true);
            using var second = new LiveScan(originals: true, paged: true);
            var active = first.Renderer;
            first.Composite = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            Assert.IsTrue(active.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"),
                LoadWriter(), Shader.Find("Hidden/SplatXR/QuestScanPrepared"), QuestScanGroup.RequiredEntries(640)));
            active.Projection.Enabled = true;
            active.ConfigureLiveQuality(true, true);
            yield return StartOriginalUpgrade(first);
            Assert.IsTrue(active.UsingExactDistance);
            Assert.IsTrue(QuestScanGroup.TryBind(new[] { active, second.Renderer }, 640, out var group));
            using (group)
            {
                Assert.IsFalse(active.UsingExactDistance);
                Assert.Zero(active.AdditionalProxies);
                for (int n = 0; n < 8; ++n)
                {
                    second.Tick(320, alternate: first.Eye);
                    first.Tick(320);
                    if (group.QueuedInFrame(Time.frameCount)) break;
                    first.JoinIfPending();
                    second.JoinIfPending();
                    yield return null;
                }
                Assert.IsTrue(group.QueuedInFrame(Time.frameCount), group.Status.ToString());
                Assert.AreEqual(512, group.Count);
                Assert.Zero(active.FilledVisibleCount);
                Assert.IsFalse(active.UsingExactDistance);
                Assert.Zero(active.ExactScratchBytes);
            }
            yield return null;
            first.Tick(320, draw: false, mix: false);
            first.Join();
            yield return null;
            first.Tick(320, draw: false, mix: false);
            Assert.IsTrue(active.UsingExactDistance);
        }
#endif

        [UnityTest]
        public IEnumerator DisposalRetiresAnUnpublishedExactWorker()
        {
            using var scan = new LiveScan(originals: true);
            var active = scan.Renderer;
            var selection = scan.Member<QuestSplatSelection>("selection");
            active.ConfigureLiveQuality(true, true);
            scan.Tick(64, draw: false);
            active.Dispose();
            scan.JoinIfPending();
            for (int i = 0; i < 8 && selection.ExactScratchBytes != 0; ++i) yield return null;
            Assert.IsFalse(active.Ready);
            Assert.IsFalse(active.UsingExactDistance);
            Assert.Zero(active.ExactScratchBytes);
            Assert.Zero(selection.ExactScratchBytes);
        }

        [UnityTest]
        public IEnumerator DisposingAfterADirectDrawHoldsDataForThatCameraOnly()
        {
            using var scan = new LiveScan(originals: true);
            var active = scan.Renderer;
            scan.Tick(64);
            scan.Join();
            yield return null;
            scan.Tick(64);
            yield return null;
            scan.Tick(320);
            scan.Join();
            yield return null;
            scan.Tick(320);
            Assert.AreEqual(64, active.AdditionalProxies);
            var order = scan.CurrentOrder;
            var page = scan.Member<GraphicsBuffer[]>("pages")[0];
            active.Dispose();
            active.Dispose();
            Assert.IsTrue(order.IsValid(), "The submitted order must outlive the camera");
            Assert.IsTrue(page.IsValid(), "The submitted scan data must outlive the camera");
            Assert.IsFalse(active.Ready);
            var pixel = scan.Read();
            Assert.Greater(pixel.b, pixel.r);
            Assert.Greater(pixel.r, 2);
            yield return null;
            yield return null;
            Assert.IsFalse(order.IsValid());
            Assert.IsFalse(page.IsValid());
        }

        [UnityTest]
        public IEnumerator DisposingAHiddenSelectionReleasesImmediately()
        {
            using var scan = new LiveScan(originals: true);
            scan.Tick(64, draw: false);
            scan.Join();
            yield return null;
            scan.Tick(64, draw: false);
            var order = scan.CurrentOrder;
            var page = scan.Member<GraphicsBuffer[]>("pages")[0];
            Assert.IsTrue(order.IsValid() && page.IsValid());
            scan.Renderer.Dispose();
            Assert.IsFalse(order.IsValid() || page.IsValid());
            Assert.IsFalse(scan.Renderer.Ready);
        }

        private static IEnumerator StartOriginalUpgrade(LiveScan scan)
        {
            scan.Tick(64);
            scan.Join();
            yield return null;
            scan.Tick(64);
            yield return null;
            scan.Tick(320);
            scan.Join();
            yield return null;
            scan.Tick(320);
            Assert.AreEqual(64, scan.Renderer.AdditionalProxies);
            Assert.AreEqual(320, scan.Renderer.SubmittedCount);
        }

        private static void CleanOriginals(LiveScan scan)
        {
            Assert.Zero(scan.Renderer.AdditionalProxies);
            Assert.Zero(scan.Renderer.BlendingGroups);
            Assert.AreEqual(256, scan.Renderer.SubmittedCount);
            var ids = new int[256];
            scan.CurrentOrder.GetData(ids, 0, 0, ids.Length);
            for (int i = 0; i < ids.Length; ++i) Assert.AreEqual(i, ids[i]);
        }

        [UnityTest]
        public IEnumerator PortalsOnlyReceiveCleanOriginalIds()
        {
            using var scan = new LiveScan(originals: true);
            yield return StartOriginalUpgrade(scan);
            var eyes = new Camera[2];
            try
            {
                for (int i = 0; i < eyes.Length; ++i)
                {
                    var eye = eyes[i] = new GameObject("Portal camera").AddComponent<Camera>();
                    eye.CopyFrom(scan.Eye);
                    eye.transform.SetParent(scan.Eye.transform, false);
                    eye.enabled = true;
                    eye.stereoTargetEye = StereoTargetEyeMask.None;
                    eye.transform.position = (i == 0 ? Vector3.left : Vector3.right) * .01f;
                    eye.targetTexture = new RenderTexture(scan.Eye.targetTexture.descriptor);
                    Assert.IsTrue(eye.targetTexture.Create());
                }
                scan.Tick(320, portals: eyes);
                CleanOriginals(scan);
                Assert.IsTrue(scan.Renderer.PortalQueued(eyes[0], eyes[1]));
                foreach (var eye in eyes)
                {
                    var p = scan.Read(eye);
                    Assert.Greater(p.r, 170);
                    Assert.Zero(p.b);
                }
            }
            finally
            {
                foreach (var eye in eyes)
                {
                    if (!eye) continue;
                    var texture = eye.targetTexture;
                    eye.enabled = false;
                    eye.targetTexture = null;
                    if (texture && texture != scan.Eye.targetTexture)
                    {
                        texture.Release();
                        Object.Destroy(texture);
                    }
                    Object.Destroy(eye.gameObject);
                }
            }
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator JoiningASecondScanRetiresTheSignedSoloOrder()
        {
            using var first = new LiveScan(originals: true);
            using var second = new LiveScan(originals: true, paged: true);
            var active = first.Renderer;
            first.Composite = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            Assert.IsTrue(active.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"),
                LoadWriter(), Shader.Find("Hidden/SplatXR/QuestScanPrepared"), QuestScanGroup.RequiredEntries(640)));
            active.Projection.Enabled = true;
            yield return StartOriginalUpgrade(first);
            Assert.IsTrue(active.LastSubmission.PreparedProjection);
            Assert.IsTrue(QuestScanGroup.TryBind(new[] { active, second.Renderer }, 640, out var group));
            using (group)
            {
                CleanOriginals(first);
                Assert.Zero(first.Eye.GetCommandBuffers(CameraEvent.BeforeForwardAlpha).Length);
                for (int n = 0; n < 8; ++n)
                {
                    second.Tick(320, alternate: first.Eye);
                    first.Tick(320);
                    if (group.QueuedInFrame(Time.frameCount)) break;
                    first.JoinIfPending();
                    second.JoinIfPending();
                    yield return null;
                }
                Assert.IsTrue(group.QueuedInFrame(Time.frameCount), group.Status.ToString());
                Assert.AreEqual(512, group.Count);
                CleanOriginals(first);
                CleanOriginals(second);
                var p = first.Read();
                Assert.Greater(p.r, 170);
                Assert.Zero(p.b);
            }
            yield return null;
            first.Tick(320);
            CleanOriginals(first);
            Assert.Greater(first.Read().r, 170);
        }

        [UnityTest]
        public IEnumerator LateLensChangeKeepsOriginalWeightsOnTheVertexFallback()
        {
            using var scan = new LiveScan(originals: true);
            var active = scan.Renderer;
            scan.Composite = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            Assert.IsTrue(active.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"),
                LoadWriter(), Shader.Find("Hidden/SplatXR/QuestScanPrepared"), 320));
            active.Projection.Enabled = true;
            yield return StartOriginalUpgrade(scan);
            var pass = scan.Member<QuestScanPass>("scanPass");
            Assert.IsTrue(pass.PreparedProjection);
            var prior = scan.Eye.projectionMatrix;
            var skew = prior;
            skew.m20 = .01f;
            scan.Eye.projectionMatrix = skew;
            var p = scan.Read();
            Assert.IsFalse(pass.PreparedProjection);
            Assert.Greater(p.b, p.r);
            Assert.Greater(p.r, 2);
            scan.Eye.projectionMatrix = prior;
            yield return null;
            scan.Tick(320);
            Assert.IsTrue(pass.PreparedProjection);
            var second = scan.Read();
            Assert.Greater(second.r, p.r);
            Assert.Less(second.b, p.b);
        }

        [UnityTest]
        public IEnumerator MissingTagSupportWithdrawsTheQueuedPass()
        {
            using var scan = new LiveScan(originals: true);
            var active = scan.Renderer;
            scan.Composite = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            Assert.IsTrue(active.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"),
                LoadWriter(), Shader.Find("Hidden/SplatXR/QuestScanPrepared"), 320));
            active.Projection.Enabled = true;
            yield return StartOriginalUpgrade(scan);
            var pass = scan.Member<QuestScanPass>("scanPass");
            Assert.IsTrue(pass.PreparedProjection);
            var material = scan.Member<Material>("material");
            material.DisableKeyword("SPLATXR_TRIM");
            Assert.Zero(scan.Read().a);
            Assert.Zero(scan.Eye.GetCommandBuffers(CameraEvent.BeforeForwardAlpha).Length);
            Assert.IsFalse(pass.PreparedProjection);
            yield return null;
            scan.Source.shader = Shader.Find("SplatXR/SplatEffectPulse");
            Assert.IsFalse(QuestScanProjection.HasTaggedLayout(scan.Source.shader));
            active.SplatShader = scan.Source.shader;
            scan.Tick(320);
            CleanOriginals(scan);
            Assert.Greater(scan.Read().r, 170);
        }
#endif

        [UnityTest]
        public IEnumerator SmallerLiveCapRejectsCompletedLargerListWithoutParents()
        {
            using var scan = new LiveScan(originals: true);
            scan.Tick(64);
            scan.Join();
            yield return null;
            scan.Tick(64);
            Assert.AreEqual(64, scan.Renderer.SubmittedCount);
            int version = scan.Renderer.LastSubmission.Order;
            yield return null;
            scan.Tick(256);
            scan.Join();
            yield return null;
            // All 256 originals would fit the old request exactly. It has no
            // outgoing IDs, so a check on the parent count alone misses this.
            scan.Tick(64);
            Assert.AreEqual(64, scan.Renderer.SubmittedCount);
            Assert.AreEqual(version, scan.Renderer.LastSubmission.Order);
            Assert.Greater(scan.Read().b, 170);
            scan.JoinIfPending();
            yield return null;
            scan.Tick(64);
            Assert.AreEqual(64, scan.Renderer.SubmittedCount);
            scan.Tick(1);
            scan.Join();
            yield return null;
            scan.Tick(1);
            // A fresh job at the minimum level must still cover the cell.
            Assert.AreEqual(4, scan.Renderer.SubmittedCount);
            Assert.IsTrue(scan.Renderer.OverBudget);
        }

        [UnityTest]
        public IEnumerator HiddenUpgradeCannotReuseAnEarlierDirectBuffer()
        {
            using var scan = new LiveScan(originals: true);
            scan.Tick(64);
            scan.Join();
            yield return null;
            scan.Tick(64);
            yield return null;
            scan.Tick(320);
            scan.Join();
            var first = scan.CurrentOrder;
            var expected = new int[64];
            first.GetData(expected, 0, 0, expected.Length);
            scan.Tick(320, draw: false);
            Assert.AreEqual(64, scan.Renderer.AdditionalProxies);
            scan.Tick(256, draw: false, mix: false);
            Assert.AreEqual(256, scan.Renderer.SubmittedCount);
            Assert.IsTrue(first.IsValid());
            var retained = new int[64];
            first.GetData(retained, 0, 0, retained.Length);
            CollectionAssert.AreEqual(expected, retained);
            Assert.AreNotSame(first, scan.CurrentOrder);
            Assert.Greater(scan.Read().b, 170);
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator MixedPaintKeepsTheFirstCameraUntilEndOfFrame()
        {
            using var scan = new LiveScan(originals: true);
            var active = scan.Renderer;
            Assert.IsTrue(active.PreparePaintLayer(LoadWriter(), 320));
            var layer = scan.Member<QuestPaintLayer>("paintLayer");
            GraphicsBuffer Paint() => (GraphicsBuffer)typeof(QuestPaintLayer).GetField("output",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(layer);
            var motion = QuestSplatField.Sample(QuestFieldPattern.VoxelWave, Vector3.forward * 2f,
                1.36, new Vector3(.9f, .8f, .7f), .95f).WithQuietZone(.1f);
            var oil = default(QuestSplatColor).WithField(motion.WithPainting(QuestFieldPattern.Oil, Vector3.one, .75f));
            var glass = default(QuestSplatColor).WithField(motion.WithPainting(QuestFieldPattern.LeadGlass, Vector3.one, 1));
            scan.Tick(64);
            scan.Join();
            yield return null;
            scan.Tick(64);
            yield return null;
            scan.Tick(256, color: oil);
            scan.Join();
            Assert.AreEqual(QuestFieldPattern.Oil, active.LastSubmission.GamePainting);
            var original = Paint();
            var first = scan.Member<Material>("material");
            var expected = new int[192];
            original.GetData(expected, 0, 0, expected.Length);
            var camera = new GameObject("Second pigment camera").AddComponent<Camera>();
            camera.enabled = false;
            try
            {
                camera.CopyFrom(scan.Eye);
                camera.enabled = false;
                camera.targetTexture = scan.Eye.targetTexture;
                scan.Tick(256, color: glass, alternate: camera);
                Assert.AreEqual(256, active.SubmittedCount);
                Assert.Zero(active.AdditionalProxies);
                Assert.AreEqual(QuestFieldPattern.LeadGlass, active.LastSubmission.GamePainting);
                Assert.AreNotSame(original, Paint());
                Assert.AreNotSame(first, scan.Member<Material>("material"));
                var retained = new int[192];
                original.GetData(retained, 0, 0, retained.Length);
                CollectionAssert.AreEqual(expected, retained);
                scan.Read();
                scan.Read(camera);
                yield return null;
                scan.Tick(256);
                Assert.IsFalse(original.IsValid());
            }
            finally
            {
                camera.targetTexture = null;
                Object.Destroy(camera.gameObject);
            }
        }

        [UnityTest]
        public IEnumerator MixedPaintRetainsTaggedIdsOnBothProjectionPaths()
        {
            using var scan = new LiveScan(originals: true, paged: true);
            var active = scan.Renderer;
            var writer = LoadWriter();
            Assert.IsTrue(active.PreparePaintLayer(writer, 320));
            Assert.IsTrue(active.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"),
                writer, Shader.Find("Hidden/SplatXR/QuestScanPrepared"), 320));
            var motion = QuestSplatField.Sample(QuestFieldPattern.VoxelWave, Vector3.forward * 2f,
                .4, new Vector3(.2f, .1f, .3f), .1f).WithQuietZone(.1f);
            var style = default(QuestSplatColor).WithField(motion.WithPainting(QuestFieldPattern.Oil, Vector3.one, .8f));
            scan.Composite = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            active.Projection.Enabled = true;
            scan.Tick(64);
            scan.Join();
            yield return null;
            scan.Tick(64);
            yield return null;
            scan.Tick(320);
            scan.Join();
            yield return null;
            scan.Tick(320, color: style);
            Assert.AreEqual(64, active.AdditionalProxies);
            Assert.IsTrue(active.LastSubmission.PreparedProjection);
            Assert.AreEqual(QuestFieldPattern.Oil, active.LastSubmission.GamePainting);
            var a = scan.Read();
            var layer = scan.Member<QuestPaintLayer>("paintLayer");
            var output = (GraphicsBuffer)typeof(QuestPaintLayer).GetField("output",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(layer);
            var ids = new int[320];
            var painted = new int[320];
            scan.CurrentOrder.GetData(ids, 0, 0, ids.Length);
            output.GetData(painted, 0, 0, painted.Length);
            Assert.Less(ids[0], 0);
            CollectionAssert.AreEqual(ids, painted);
            active.Projection.Enabled = false;
            scan.Tick(320, color: style);
            Assert.IsFalse(active.LastSubmission.PreparedProjection);
            Assert.AreEqual(QuestFieldPattern.Oil, active.LastSubmission.GamePainting);
            var b = scan.Read();
            Assert.Greater(a.a, 25);
            Assert.That((int)b.a, Is.EqualTo((int)a.a).Within(4));
            Assert.That((int)b.r, Is.EqualTo((int)a.r).Within(4));
            Assert.That((int)b.b, Is.EqualTo((int)a.b).Within(4));
        }
#endif

        [UnityTest]
        public IEnumerator LiveOriginalUpgradeAdvancesOnSubmissions() => OriginalUpgrade(false, false);

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator ProjectedOriginalUpgradeHasTheSameEndpoints() => OriginalUpgrade(true, false);

        [UnityTest]
        public IEnumerator PagedOriginalUpgradeHasTheSameEndpoints() => OriginalUpgrade(true, true);

        private static ComputeShader LoadWriter()
        {
            string asset = UnityEditor.AssetDatabase.GUIDToAssetPath("df7104a321fe4977b634b76f242af262");
            return UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(asset);
        }
#endif

        private static IEnumerator OriginalUpgrade(bool compute, bool paged)
        {
            using var scan = new LiveScan(originals: true, paged: paged);
            var active = scan.Renderer;
#if UNITY_EDITOR
            if (compute)
            {
                scan.Composite = Shader.Find("Hidden/SplatXR/QuestScanComposite");
                Assert.IsTrue(active.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"),
                    LoadWriter(), Shader.Find("Hidden/SplatXR/QuestScanPrepared"), 320));
                active.Projection.Enabled = true;
            }
#endif
            scan.Tick(64);
            scan.Join();
            yield return null;
            scan.Tick(64);
            Assert.AreEqual(64, active.SubmittedCount);
            Assert.Greater(scan.Read().b, 170);
            yield return null;
            scan.Tick(320);
            scan.Join();
            yield return null;
            scan.Tick(320);
            Assert.AreEqual(320, active.SubmittedCount);
            Assert.AreEqual(64, active.ProxyCount);
            Assert.AreEqual(64, active.AdditionalProxies);
            Assert.AreEqual(1, active.BlendingGroups);
            Assert.AreEqual(compute, active.LastSubmission.PreparedProjection);
            int version = active.LastSubmission.Order;
            var a = scan.Read();
            Assert.Greater(a.b, a.r);
            Assert.Greater(a.r, 2);
            yield return null;
            scan.Tick(320, false);
            yield return null;
            scan.Tick(320);
            var b = scan.Read();
            Assert.Less(b.b, a.b);
            Assert.Greater(b.r, a.r);
            scan.Tick(320);
            yield return null;
            scan.Tick(320);
            var c = scan.Read();
            Assert.Less(c.b, b.b);
            Assert.Greater(c.r, b.r);
            Assert.Greater(c.b, 0);
            yield return null;
            scan.Tick(320);
            var end = scan.Read();
            Assert.AreEqual(0, end.b);
            Assert.Greater(end.r, c.r);
            Assert.Zero(active.BlendingGroups);
            Assert.AreEqual(version, active.LastSubmission.Order);
            Assert.AreEqual(64, active.AdditionalProxies);
            yield return null;
            scan.Originals = false;
            scan.Tick(320);
            Assert.AreEqual(256, active.SubmittedCount);
            Assert.Zero(active.ProxyCount);
            Assert.Zero(active.AdditionalProxies);
            Assert.AreEqual(end, scan.Read());
            var ids = new int[256];
            scan.CurrentOrder.GetData(ids, 0, 0, ids.Length);
            for (int i = 0; i < ids.Length; ++i) Assert.AreEqual(i, ids[i]);
        }

        [UnityTest]
        public IEnumerator PendingOriginalUpgradeCannotReachAnIneligibleDraw()
        {
            using var scan = new LiveScan(originals: true);
            scan.Tick(64);
            scan.Join();
            yield return null;
            scan.Tick(64);
            yield return null;
            scan.Tick(320);
            scan.Join();
            yield return null;
            scan.Tick(320, dense: false);
            Assert.Zero(scan.Renderer.AdditionalProxies);
            Assert.Zero(scan.Renderer.BlendingGroups);
            scan.JoinIfPending();
            yield return null;
            scan.Tick(320, dense: false);
            Assert.AreEqual(256, scan.Renderer.SubmittedCount);
            Assert.Greater(scan.Read().r, 210);
            var ids = new int[256];
            scan.CurrentOrder.GetData(ids, 0, 0, ids.Length);
            for (int i = 0; i < ids.Length; ++i) Assert.AreEqual(i, ids[i]);
        }

        [UnityTest]
        public IEnumerator RepeatedLiveUploadKeepsTheSubmittedOrderAndShaderAlive()
        {
            using var scan = new LiveScan(originals: true);
            var renderer = scan.Renderer;
            scan.Tick(64);
            scan.Join();
            yield return null;
            scan.Tick(64);
            yield return null;
            scan.Tick(320);
            scan.Join();
            yield return null;
            scan.Tick(320);
            Assert.AreEqual(64, renderer.AdditionalProxies);
            var first = scan.CurrentOrder;
            var original = scan.Member<Material>("material");
            var baseline = new int[320];
            first.GetData(baseline, 0, 0, baseline.Length);
            Assert.Less(baseline[0], 0);
            scan.Tick(256, mix: false, dense: false);
            Assert.AreEqual(256, renderer.SubmittedCount);
            scan.Join();
            scan.Tick(256, mix: false, dense: false);
            Assert.AreNotSame(original, scan.Member<Material>("material"));
            Assert.IsTrue(original.IsKeywordEnabled("SPLATXR_DENSE_PROXIES"));
            Assert.IsTrue(original.IsKeywordEnabled("SPLATXR_TRIM"));
            Assert.IsTrue(first.IsValid());
            var retained = new int[320];
            first.GetData(retained, 0, 0, retained.Length);
            CollectionAssert.AreEqual(baseline, retained);
            Assert.AreNotSame(first, scan.CurrentOrder);
            yield return null;
            scan.Tick(256, mix: false, dense: false);
            Assert.Zero(renderer.AdditionalProxies);
            var clean = scan.Read();
            Assert.Greater(clean.r, 210);
            Assert.Zero(clean.b);
        }

        [UnityTest]
        public IEnumerator LivePlainJobOvertakenByFirstPreparedRequestProvidesFallback()
        {
            using var scan = new LiveScan(true);
            var active = scan.Renderer;
            scan.Tick(24);
            scan.Join();
            yield return null;
            scan.Tick(24);
            Assert.AreEqual(16, active.SubmittedCount);
            Assert.Zero(active.AdditionalProxies);
            yield return null;
            scan.Eye.transform.position = Vector3.left * .01f;
            scan.Tick(24);
            scan.Join();
            // The new selection has finished but has never been published.
            // Start the prepared view before consuming this live result.
            yield return null;
            active.AllowDetailViews = true;
            scan.Tick(24);
            Assert.IsFalse(active.UsingDetailView);
            Assert.Zero(active.AdditionalProxies);
            scan.Join();
            yield return null;
            scan.Source.SetFloat("_Transparency", .9f);
            scan.Tick(24);
            Assert.IsFalse(active.UsingDetailView);
            Assert.IsFalse(active.TemporaryCoverage);
            Assert.AreEqual(16, active.SubmittedCount);
            Assert.AreEqual(16, active.ProxyCount);
            Assert.Zero(active.AdditionalProxies);
            Color32 fallback = scan.Read();
            Assert.Zero(fallback.r);
            Assert.Greater(fallback.g, 185);
        }

        [UnityTest]
        public IEnumerator LiveMixedJobOvertakenByFirstPreparedRequestProvidesFallback()
        {
            using var scan = new LiveScan(true);
            var active = scan.Renderer;
            scan.Tick(8);
            scan.Join();
            yield return null;
            scan.Tick(8);
            Assert.AreEqual(4, active.SubmittedCount);
            Assert.Zero(active.AdditionalProxies);
            yield return null;
            scan.Tick(24);
            scan.Join();
            // The new selection has finished but has never been published.
            // Start the prepared view before consuming this live result.
            yield return null;
            active.AllowDetailViews = true;
            scan.Tick(24);
            Assert.IsFalse(active.UsingDetailView);
            Assert.Zero(active.AdditionalProxies);
            scan.Join();
            yield return null;
            scan.Source.SetFloat("_Transparency", .9f);
            scan.Tick(24);
            Assert.IsFalse(active.UsingDetailView);
            Assert.IsFalse(active.TemporaryCoverage);
            Assert.AreEqual(16, active.SubmittedCount);
            Assert.AreEqual(16, active.ProxyCount);
            Assert.Zero(active.AdditionalProxies);
            Color32 fallback = scan.Read();
            Assert.Zero(fallback.r);
            Assert.Greater(fallback.g, 185);
        }

        [UnityTest]
        public IEnumerator LosingEligibilityWhileTheFirstPreparedOrderIsPendingKeepsTheScan()
        {
            using var scan = new LiveScan(true);
            var active = scan.Renderer;
            scan.Tick(8);
            scan.Join();
            yield return null;
            scan.Tick(8);
            yield return null;
            scan.Tick(24);
            scan.Join();
            yield return null;
            scan.Tick(24);
            Assert.AreEqual(4, active.AdditionalProxies);
            yield return null;
            active.AllowDetailViews = true;
            scan.Tick(24);
            Assert.AreEqual(16, active.SubmittedCount);
            scan.Join();
            yield return null;
            scan.Source.SetFloat("_Transparency", .9f);
            scan.Tick(24);
            Assert.IsFalse(active.UsingDetailView);
            Assert.IsFalse(active.TemporaryCoverage);
            Assert.AreEqual(16, active.SubmittedCount);
            Assert.AreEqual(16, active.ProxyCount);
            Assert.Zero(active.AdditionalProxies);
            var fallback = scan.Read();
            Assert.Zero(fallback.r);
            Assert.Greater(fallback.g, 185);
        }

        [UnityTest]
        public IEnumerator CompactedSelectionRemainsUsableBeforeAReplacementReserveFinishes()
        {
            foreach (bool lateWorker in new[] { false, true })
            {
                using var scan = new LiveScan(true);
                var active = scan.Renderer;
                scan.Tick(8);
                scan.Join();
                yield return null;
                scan.Tick(8);
                yield return null;
                scan.Tick(24);
                scan.Join();
                yield return null;
                if (lateWorker) scan.Eye.transform.position = Vector3.left * .01f;
                scan.Tick(24);
                Assert.AreEqual(4, active.AdditionalProxies);
                if (lateWorker) scan.Join();
                yield return null;
                active.AllowDetailViews = true;
                scan.Tick(24);
                scan.Join();
                yield return null;
                scan.Tick(24);
                Assert.IsTrue(active.UsingDetailView);
                Assert.AreEqual(24, active.SubmittedCount);
                var field = typeof(QuestSplatRenderer).GetField("reserve",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var actual = (System.Threading.Tasks.Task<int>)field.GetValue(active);
                var waiting = new System.Threading.Tasks.TaskCompletionSource<int>();
                // A compacted list at the same pose can avoid the reserve
                // altogether. Otherwise hold its publication for one frame.
                if (actual != null)
                {
                    Assert.IsTrue(actual.Wait(5000));
                    field.SetValue(active, waiting.Task);
                }
                try
                {
                    yield return null;
                    scan.Source.SetFloat("_Transparency", .9f);
                    scan.Tick(24);
                    Assert.IsFalse(active.UsingDetailView);
                    Assert.IsFalse(active.TemporaryCoverage);
                    Assert.AreEqual(16, active.SubmittedCount);
                    Assert.AreEqual(16, active.ProxyCount);
                    Assert.IsTrue(active.PixelEstimateSkipped);
                    Assert.Zero(active.AdditionalProxies);
                    Color32 fallback = scan.Read();
                    Assert.Zero(fallback.r);
                    Assert.Greater(fallback.g, 185);
                }
                finally
                {
                    if (actual != null)
                    {
                        waiting.SetResult(actual.Result);
                        field.SetValue(active, actual);
                    }
                }
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator LiveReserveIsRebuiltWhenSwitchingFromAnUpgradeToPreparedViews()
        {
            using var scan = new LiveScan(true);
            var active = scan.Renderer;
            scan.Tick(8);
            scan.Join();
            yield return null;
            scan.Tick(8);
            yield return null;
            scan.Tick(24);
            scan.Join();
            yield return null;
            scan.Tick(24);
            Assert.AreEqual(4, active.AdditionalProxies);
            yield return null;
            active.AllowDetailViews = true;
            for (int i = 0; i < 4; ++i)
            {
                scan.Tick(24);
                scan.JoinIfPending();
                scan.JoinIfPending("reserve");
                yield return null;
            }
            Assert.IsTrue(active.UsingDetailView);
            Assert.AreEqual(24, active.SubmittedCount);
            scan.Source.SetFloat("_Transparency", .9f);
            scan.Tick(24);
            Assert.IsFalse(active.UsingDetailView);
            Assert.IsFalse(active.TemporaryCoverage);
            Assert.AreEqual(16, active.SubmittedCount);
            Assert.AreEqual(0, active.AdditionalProxies);
            Color32 fallback = scan.Read();
            Assert.AreEqual(0, fallback.r);
            Assert.Greater(fallback.g, 185);
        }

        [UnityTest]
        public IEnumerator QueuedPortalPairUsesCleanTargetAndLiveMusicColorDuringUpgrade()
        {
            using var scan = new LiveScan();
            var active = scan.Renderer;
            scan.Tick(8);
            scan.Join();
            yield return null;
            scan.Tick(8);
            yield return null;
            scan.Tick(24);
            scan.Join();
            yield return null;
            // Publish one mix and request another one before changing modes.
            scan.Tick(25);
            Assert.AreEqual(4, active.AdditionalProxies);
            scan.Join();
            yield return null;
            var eyes = new Camera[2];
            try
            {
                for (int i = 0; i < 2; ++i)
                {
                    var eye = eyes[i] = new GameObject("Portal pair").AddComponent<Camera>();
                    eye.CopyFrom(scan.Eye);
                    eye.transform.SetParent(scan.Eye.transform, false);
                    eye.enabled = true;
                    eye.stereoTargetEye = StereoTargetEyeMask.None;
                    eye.transform.position = (i == 0 ? Vector3.left : Vector3.right) * .03f;
                    eye.targetTexture = new RenderTexture(scan.Eye.targetTexture.descriptor);
                    Assert.IsTrue(eye.targetTexture.Create());
                }
                var blue = QuestSplatColor.Global(Vector3.forward, .8f);
                var alpha = new byte[2];
                for (int frame = 0; frame < 2; ++frame)
                {
                    scan.Tick(25, color: frame == 0 ? blue : default, portals: eyes);
                    Assert.IsTrue(active.PortalQueued(eyes[0], eyes[1]));
                    Assert.AreEqual(2, active.LastSubmission.Passes);
                    Assert.AreEqual(frame == 0, active.LastSubmission.GameColor);
                    Assert.Zero(active.BlendingGroups);
                    Assert.Zero(active.AdditionalProxies);
                    Assert.AreEqual(16, active.SubmittedCount);
                    for (int i = 0; i < eyes.Length; ++i)
                    {
                        Color32 result = scan.Read(eyes[i]);
                        Assert.Greater(result.a, 170);
                        if (frame == 0)
                        {
                            alpha[i] = result.a;
                            // The music transform preserves luminance. A blue
                            // accent on the bright green child also adds red.
                            Assert.Greater(result.b, 100);
                            Assert.Greater(result.g, 120);
                        }
                        else
                        {
                            Assert.AreEqual(alpha[i], result.a);
                            Assert.Greater(result.g, 170);
                            Assert.Zero(result.r);
                            Assert.Zero(result.b);
                        }
                    }
                    scan.JoinIfPending();
                    yield return null;
                }
            }
            finally
            {
                foreach (var eye in eyes)
                {
                    if (!eye) continue;
                    var texture = eye.targetTexture;
                    eye.enabled = false;
                    eye.targetTexture = null;
                    if (texture && texture != scan.Eye.targetTexture)
                    {
                        texture.Release();
                        Object.Destroy(texture);
                    }
                    Object.Destroy(eye.gameObject);
                }
            }
        }

        [UnityTest]
        public IEnumerator HiddenCleanSelectionMustNotReplaceTheLastDrawnBaseline()
        {
            using var scan = new LiveScan();
            scan.Tick(8);
            scan.Join();
            yield return null;
            scan.Tick(8);
            yield return null;
            scan.Tick(9, false);
            scan.Join();
            yield return null;
            scan.Tick(24, false);
            scan.Join();
            yield return null;
            scan.Tick(24);
            Assert.AreEqual(1, scan.Renderer.BlendingGroups);
            Assert.Greater(scan.Read().r, 95);
        }

        [UnityTest]
        public IEnumerator ASecondSubmissionInTheSameFrameCannotRetireQuarterThree()
        {
            using var scan = new LiveScan();
            scan.Tick(8);
            scan.Join();
            yield return null;
            scan.Tick(8);
            yield return null;
            scan.Tick(24);
            scan.Join();
            yield return null;
            scan.Tick(24);
            yield return null;
            scan.Tick(24);
            yield return null;
            scan.Tick(25);
            Assert.AreEqual(20, scan.Renderer.SubmittedCount);
            int order = scan.Renderer.LastSubmission.Order;
            scan.Join();
            scan.Tick(25);
            Assert.AreEqual(20, scan.Renderer.SubmittedCount);
            Assert.AreEqual(order, scan.Renderer.LastSubmission.Order);
            Assert.AreEqual(1, scan.Renderer.BlendingGroups);
            yield return null;
            scan.JoinIfPending();
            scan.Tick(25);
            Assert.AreEqual(0, scan.Renderer.BlendingGroups);
            Assert.AreEqual(0, scan.Read().r);
        }

        [UnityTest]
        public IEnumerator LiveTransitionUsesMaterialScaleAtBothEyeCenters()
        {
            foreach (bool outside in new[] {true, false})
            {
                using var scan = new LiveScan();
                scan.Eye.transform.position = Vector3.left * (outside ? .4f : .75f);
                scan.Source.SetFloat("_ScaleFactor", outside ? .5f : 2f);
                scan.Tick(8);
                scan.Join();
                yield return null;
                scan.Tick(8);
                yield return null;
                scan.Tick(24);
                scan.Join();
                yield return null;
                scan.Tick(24);
                Assert.AreEqual(outside ? 0 : 4, scan.Renderer.AdditionalProxies);
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator TighteningTheBudgetRemovesOldEntriesBeforeTheNextPublication()
        {
            using var scan = new LiveScan();
            scan.Tick(8);
            scan.Join();
            yield return null;
            scan.Tick(8);
            yield return null;
            scan.Tick(24);
            scan.Join();
            yield return null;
            scan.Tick(24);
            Assert.AreEqual(20, scan.Renderer.SubmittedCount);
            yield return null;
            scan.Tick(16, first: new QuestLocalPulse(new Vector3(.2f, 0, 2), .5f, .4f));
            Assert.AreEqual(16, scan.Renderer.SubmittedCount);
            Assert.AreEqual(0, scan.Renderer.AdditionalProxies);
            Assert.AreEqual(0, scan.Read().r);
        }

        [UnityTest]
        public IEnumerator HiddenPublicationCannotSkipAnUnsubmittedQuarter()
        {
            using var scan = new LiveScan();
            scan.Tick(8);
            scan.Join();
            yield return null;
            scan.Tick(8);
            yield return null;
            scan.Tick(24);
            scan.Join();
            yield return null;
            scan.Tick(25, false);
            scan.Join();
            yield return null;
            scan.Tick(26, false);
            scan.Join();
            yield return null;
            scan.Tick(26);
            Assert.AreEqual(1, scan.Renderer.BlendingGroups);
            var first = scan.Read();
            Assert.Greater(first.r, first.g);
            scan.JoinIfPending();
            yield return null;
            scan.Tick(27, false);
            scan.Join();
            yield return null;
            scan.Tick(28, false);
            scan.Join();
            yield return null;
            scan.Tick(28);
            var second = scan.Read();
            Assert.Greater(second.g, first.g);
            Assert.Greater(second.r, 6);
        }

        [UnityTest]
        public IEnumerator ActivationWhileThePriorSelectionIsPendingSeedsTheFirstUpgrade()
        {
            using var scan = new LiveScan();
            scan.Tick(8, mix: false);
            scan.Join();
            yield return null;
            scan.Tick(8);
            scan.JoinIfPending();
            yield return null;
            scan.Tick(8);
            yield return null;
            scan.Tick(24);
            scan.Join();
            yield return null;
            scan.Tick(24);
            Assert.AreEqual(20, scan.Renderer.SubmittedCount);
            Assert.AreEqual(4, scan.Renderer.AdditionalProxies);
        }

        [UnityTest]
        public IEnumerator DisabledBlendDoesNotInheritSerializedProxyWeights()
        {
            using var scan = new LiveScan();
            var hidden = new Vector4(336, 320, 16, 4);
            scan.Source.SetVector("_SplatProxyFade0", new Vector4(320, 256, 64, 3));
            scan.Source.SetVector("_SplatProxyFade4", hidden);
            scan.Tick(8, mix: false);
            scan.Join();
            yield return null;
            scan.Tick(8, mix: false);
            Assert.Greater(scan.Read().r, 210);
            Assert.AreEqual(hidden, scan.Source.GetVector("_SplatProxyFade4"));
        }

        [UnityTest]
        public IEnumerator RetainedUpgradeAcceptsColorTwoHitsTwistAndSilence()
        {
            using var scan = new LiveScan();
            var active = scan.Renderer;
            scan.Tick(8);
            scan.Join();
            yield return null;
            scan.Tick(8);
            yield return null;
            scan.Tick(24);
            scan.Join();
            yield return null;
            var color = QuestSplatColor.Global(Vector3.forward, .8f);
            scan.Tick(24, color: color);
            int version = active.LastSubmission.Order;
            Assert.IsTrue(active.LastSubmission.GameColor);
            Assert.AreEqual(1, active.BlendingGroups);
            Assert.Greater(scan.Read().b, 5);
            yield return null;
            var right = new QuestLocalPulse(new Vector3(.2f, 0, 2), .5f, .4f);
            var left = new QuestLocalPulse(new Vector3(-.2f, 0, 2), .5f, -.4f);
            scan.Tick(24, first: right, second: left, color: color);
            Assert.AreEqual(version, active.LastSubmission.Order);
            Assert.IsTrue(active.LastSubmission.GameColor);
            Assert.AreEqual(right.Gain, active.LastSubmission.GameMotionGain);
            Assert.AreEqual(left.Gain, active.LastSubmission.GameMotionGain2);
            float duo = scan.Centroid();
            Assert.Less(duo, -.65f);
            yield return null;
            var twist = QuestLocalPulse.Twist(new Vector3(0, -.2f, 2), .5f, 1);
            scan.Tick(24, first: twist, color: color);
            Assert.AreEqual(version, active.LastSubmission.Order);
            Assert.IsTrue(active.LastSubmission.GameTwist);
            Assert.Zero(active.LastSubmission.GameMotionGain2);
            float spun = scan.Centroid();
            Assert.Greater(spun, .65f);
            yield return null;
            scan.Tick(24);
            Assert.AreEqual(version, active.LastSubmission.Order);
            Assert.IsFalse(active.LastSubmission.GameColor);
            Assert.IsFalse(active.LastSubmission.GameTwist);
            Assert.Zero(active.LastSubmission.GameMotionGain);
            Assert.Zero(active.LastSubmission.GameMotionGain2);
            Assert.AreEqual(0, active.BlendingGroups);
            Assert.That(scan.Centroid(), Is.EqualTo(0f).Within(.15f));
        }

        [UnityTest]
        public IEnumerator IdleFallbackBlendsOffCenterOnlyWhenRequested()
        {
            // At 60 degrees the coarse group's bounds touch the frustum
            // and cannot seed a transition. At 85 degrees the same group
            // fits entirely, with its center still 21.8 degrees off axis.
            foreach (float fov in new[] { 60f, 85f })
            foreach (bool fallback in new[] { false, true })
            {
                using var scan = new LiveScan();
                scan.Eye.fieldOfView = fov;
                scan.Eye.transform.position = Vector3.left * .8f;
                scan.Tick(8, fallback: fallback);
                scan.Join();
                yield return null;
                scan.Tick(8, fallback: fallback);
                Assert.AreEqual(4, scan.Renderer.SubmittedCount);
                yield return null;
                scan.Tick(24, fallback: fallback);
                scan.Join();
                yield return null;
                scan.Tick(24, fallback: fallback);
                bool eligible = fallback && fov == 85f;
                Assert.AreEqual(eligible ? 20 : 16, scan.Renderer.SubmittedCount, $"fov={fov} fallback={fallback}");
                Assert.AreEqual(eligible ? 1 : 0, scan.Renderer.BlendingGroups);
                Assert.Greater(scan.Centroid(), 25f);
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator LiveUpgradeContinuesOnHeldOrderAndSkipsWarmup() => HeldUpgrade(false);

        [UnityTest]
        public IEnumerator RefinedOrderPreservesLiveUpgradeAndCompaction() => HeldUpgrade(true);

        private static IEnumerator HeldUpgrade(bool refine)
        {
            using var scan = new LiveScan() { Refine = refine };
            var active = scan.Renderer;
            scan.Tick(8);
            scan.Join();
            yield return null;
            scan.Tick(8);
            Assert.AreEqual(4, active.SubmittedCount);
            Assert.Greater(scan.Read().r, 210);
            yield return null;
            scan.Tick(24);
            scan.Join();
            yield return null;
            scan.Tick(24);
            Assert.AreEqual(20, active.SubmittedCount);
            Assert.AreEqual(20, active.ProxyCount);
            Assert.AreEqual(4, active.AdditionalProxies);
            Assert.AreEqual(1, active.BlendingGroups);
            int version = active.LastSubmission.Order;
            var a = scan.Read();
            Assert.Greater(a.r, a.g);
            Assert.Greater(a.g, 20);
            yield return null;
            scan.Tick(24, false);
            yield return null;
            scan.Tick(24);
            var b = scan.Read();
            // The lone pair replaces 90% coverage. Naive half weighting
            // leaves only 70% at the center against a transparent backdrop.
            Assert.That((int)b.a, Is.InRange(188, 196), "background leak at half weight");
            Assert.Less(b.r, a.r);
            Assert.Greater(b.g, a.g);
            scan.Tick(24); // same frame must not advance twice
            yield return null;
            scan.Tick(24);
            var c = scan.Read();
            Assert.Greater(c.r, 6);
            Assert.Less(c.r, b.r);
            Assert.Greater(c.g, b.g);
            yield return null;
            scan.Tick(24);
            var d = scan.Read();
            Assert.AreEqual(0, d.r);
            Assert.Greater(d.g, c.g);
            Assert.AreEqual(0, active.BlendingGroups);
            Assert.AreEqual(version, active.LastSubmission.Order);
            yield return null;
            scan.Tick(24, mix: false);
            Assert.AreEqual(16, active.SubmittedCount);
            Assert.AreEqual(16, active.ProxyCount);
            Assert.AreEqual(0, active.AdditionalProxies);
            Assert.AreEqual(d, scan.Read());
        }

        [UnityTest]
        public IEnumerator DisableWhileSelectionPendingNeverPublishesAnUnmaskedUnion()
        {
            using var scan = new LiveScan();
            var active = scan.Renderer;
            scan.Tick(8);
            scan.Join();
            yield return null;
            scan.Tick(8);
            yield return null;
            scan.Tick(24);
            scan.Join();
            yield return null;
            scan.Tick(24, dense: false);
            Assert.AreEqual(0, active.AdditionalProxies);
            Assert.AreEqual(4, active.SubmittedCount);
            Assert.Greater(scan.Read().r, 210);
            scan.Join();
            yield return null;
            scan.Tick(24, dense: false);
            Assert.AreEqual(16, active.SubmittedCount);
            Assert.AreEqual(0, active.BlendingGroups);
            Assert.AreEqual(0, scan.Read().r);
        }

        [UnityTest]
        public IEnumerator NoHeadroomKeepsTheCleanTargetAndLargerUpgradeRespectsLimit()
        {
            using var scan = new LiveScan();
            var active = scan.Renderer;
            scan.Tick(8);
            scan.Join();
            yield return null;
            scan.Tick(8);
            yield return null;
            scan.Tick(16);
            scan.Join();
            yield return null;
            scan.Tick(16);
            Assert.AreEqual(16, active.SubmittedCount);
            Assert.AreEqual(0, active.AdditionalProxies);
            Assert.Greater(scan.Read().g, 210);
            yield return null;
            scan.Tick(80);
            scan.Join();
            yield return null;
            scan.Tick(80);
            Assert.AreEqual(80, active.SubmittedCount);
            Assert.AreEqual(16, active.AdditionalProxies);
            Assert.AreEqual(1, active.BlendingGroups);
            var preview = scan.Read();
            Assert.Greater(preview.g, preview.b);
            Assert.Greater(preview.b, 20);
            yield return null;
            scan.Tick(80, mix: false);
            Assert.AreEqual(64, active.SubmittedCount);
            Assert.AreEqual(0, active.AdditionalProxies);
            Assert.AreEqual(0, active.BlendingGroups);
            var clean = scan.Read();
            Assert.AreEqual(0, clean.g);
            Assert.Greater(clean.b, 210);
        }

        [UnityTest]
        public IEnumerator HeldProxyOrderWeightsAlphaAfterTrimAndPreservesGameUniforms()
        {
            var shader = Shader.Find("SplatXR/SplatShader");
            Assert.IsNotNull(shader);
            Assert.IsTrue(shader.FindPropertyIndex("_SplatProxyFade4") >= 0, "Proxy range binding missing");
            var root = new GameObject("LoD blend probe");
            var target = new RenderTexture(65, 65, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
            var mesh = new Mesh();
            var material = new Material(shader);
            var camera = root.AddComponent<Camera>();
            camera.enabled = false;
            camera.cullingMask = 0;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.clear;
            camera.allowHDR = false;
            camera.allowMSAA = false;
            camera.targetTexture = target;
            using var commands = new CommandBuffer();
            using var first = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, QuestPackedSplatData.Stride);
            using var second = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, QuestPackedSplatData.Stride);
            using var order = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
            var props = new MaterialPropertyBlock();
            var previous = RenderTexture.active;
            try
            {
                mesh.vertices = new[] { new Vector3(-1,-1), new Vector3(1,-1), new Vector3(-1,1), new Vector3(1,1) };
                mesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
                foreach (string key in new[] { "BUFFERED", "PACKED", "PAGED", "DENSE_PROXIES", "TRIM" })
                    material.EnableKeyword("SPLATXR_" + key);
                first.SetData(new QuestPackedSplatData[1]);
                var data = new QuestSplatData(new Vector3(0, 0, 2), new Vector3(.3f, .55f, .1f), .9375f,
                    new Vector3(.01f, 0, 0), new Vector3(.01f, 0, .01f));
                second.SetData(new[] { new QuestPackedSplatData(data) });
                props.SetBuffer("_SplatData", first);
                props.SetBuffer("_SplatPage1", second);
                props.SetBuffer("_SplatPage2", first);
                props.SetBuffer("_SplatOrder", order);
                props.SetInteger("_SplatPageSize", 1);
                props.SetInteger("_SplatOrderCount", 1);
                props.SetInteger("_SplatOriginalCount", 1);
                props.SetInteger("_SplatBatchSize", 1);
                props.SetMatrix("_SplatLocalToWorld", Matrix4x4.identity);
                camera.AddCommandBuffer(CameraEvent.AfterEverything, commands);

                Color32 Sample(uint code, int age, bool compensate = false)
                {
                    order.SetData(new[] { 1u });
                    bool incoming = code >= 8u;
                    float quarter = Mathf.Min(4f, (incoming ? 12f - code : code) + age);
                    var group = code == 0 ? Vector4.zero :
                        new Vector4(incoming ? 17 : 1, incoming ? 1 : 5, compensate ? -16 : 16, quarter);
                    // Exercise the last slot with unrelated preceding ranges.
                    var unused = code == 0 ? Vector4.zero : new Vector4(37, 21, 16, 2);
                    props.SetVector("_SplatProxyFade0", unused);
                    for (int i = 1; i < 4; ++i)
                    {
                        var unrelated = unused;
                        if (code != 0) { unrelated.x += i * 20; unrelated.y += i * 20; }
                        props.SetVector("_SplatProxyFade" + i, unrelated);
                    }
                    props.SetVector("_SplatProxyFade4", group);
                    commands.Clear();
                    commands.DrawMesh(mesh, Matrix4x4.identity, material, 0, 0, props);
                    camera.Render();
                    RenderTexture.active = target;
                    pixel.ReadPixels(new Rect(32, 32, 1, 1), 0, 0);
                    RenderTexture.active = previous;
                    return pixel.GetPixels32()[0];
                }

                Color32 full = Sample(0, 0);
                Assert.That(full.a, Is.InRange(235, 242));
                Assert.AreEqual(full, Sample(0, 3), "unrelated IDs must stay bright");
                for (int age = 0; age <= 3; ++age)
                {
                    Color32 parent = Sample(1, age), child = Sample(11, age);
                    Assert.That(parent.a, Is.EqualTo(full.a * (3 - age) / 4f).Within(1.1));
                    Assert.That(child.a, Is.EqualTo(full.a * (1 + age) / 4f).Within(1.1));
                    float w = (3 - age) * .25f;
                    float expected = full.a * w * (1f + .5f * .9375f * (1f - w));
                    Assert.That(Sample(1, age, true).a, Is.EqualTo(expected).Within(1.2));
                    Assert.AreEqual(child, Sample(11, age, true), "retain exact incoming opacity");
                    Assert.AreEqual(parent, Sample((uint)(age + 1), 0));
                    Assert.AreEqual(child, Sample((uint)(11 - age), 0));
                }

                material.EnableKeyword("SPLATXR_GAME_DUAL_PULSE");
                props.SetVector("_SplatLocalPulse", new Vector4(.1f, 0, 2, 1));
                props.SetVector("_SplatSecondPulse", new Vector4(-.1f, 0, 2, 1));
                props.SetFloat("_SplatLocalGain", .1f);
                props.SetFloat("_SplatSecondGain", .1f);
                Color32 untinted = Sample(11, 1);
                props.SetVector("_SplatGameTint", new Vector4(1, -.29f, 0, .75f));
                Color32 tinted = Sample(11, 1);
                Assert.That(tinted.a, Is.EqualTo(full.a * .5f).Within(1.1));
                Assert.AreEqual(untinted.a, tinted.a);
                Assert.Greater(tinted.r, untinted.r + 2, "age must not overwrite live game values");
                Assert.AreEqual(Sample(0, 0), Sample(11, 3));
                Assert.Zero(Sample(1, 3).a);
                yield return null;
            }
            finally
            {
                camera.RemoveCommandBuffer(CameraEvent.AfterEverything, commands);
                camera.targetTexture = null;
                RenderTexture.active = previous;
                Object.Destroy(root);
                Object.Destroy(material);
                Object.Destroy(mesh);
                Object.Destroy(pixel);
                target.Release();
                Object.Destroy(target);
            }
        }
    }
}
