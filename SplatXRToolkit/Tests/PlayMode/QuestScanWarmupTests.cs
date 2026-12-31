using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace SplatXR.Tests
{
    public sealed class QuestScanWarmupTests
    {
        [Test]
        public void AtMostOneRequestPerFrameEvenAfterConsumption()
        {
            using var probe = new QuestScanProbe(1, System.Array.Empty<string>());
            Assert.IsFalse(default(QuestScanWarmup).InFrame(0));
            Assert.IsFalse(probe.Request(0, (QuestFieldPattern)(-1), false));
            Assert.IsFalse(probe.Request(0, (QuestFieldPattern)161, true));
            Assert.IsTrue(probe.Request(0, QuestFieldPattern.Off, false));
            Assert.IsFalse(probe.Request(0, QuestFieldPattern.Lotus, true));
            Assert.AreSame(probe, probe.Take(0));
            Assert.IsNull(probe.Take(0));
            Assert.IsFalse(probe.Request(0, QuestFieldPattern.Lotus, false));
            Assert.IsTrue(probe.Request(1, QuestFieldPattern.Oil, false));
            Assert.IsNull(probe.Take(2));
            Assert.IsTrue(probe.Request(2, QuestFieldPattern.Sailboat, true));
            Assert.AreSame(probe, probe.Take(2));
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator FullVertexDrawLeavesCameraPixelsUnchanged() => Exercise(false, false, false);

        [UnityTest]
        public IEnumerator VertexProbeWhileLiveDuoRemainsEnabled() => Exercise(true, false, true);

        [UnityTest]
        public IEnumerator DuoProbeWhileLiveDuoRemainsDisabled() => Exercise(false, true, true);

        [UnityTest]
        public IEnumerator PagedDuoProbeUsesTheLastPage() => Exercise(true, true, true);

        private static IEnumerator Exercise(bool paged, bool shared, bool focused)
        {
            if (!QuestSplatRenderer.IsSupported || GraphicsSettings.currentRenderPipeline ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null ||
                QualitySettings.activeColorSpace != ColorSpace.Linear ||
                (SystemInfo.copyTextureSupport & CopyTextureSupport.Basic) == 0 ||
                (paged && SystemInfo.maxComputeBufferInputsVertex < 4))
                Assert.Ignore("Requires the linear buffered scan and texture copies.");
            if (focused && (!SystemInfo.supportsComputeShaders ||
                (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Vulkan &&
                 SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)))
                Assert.Ignore("The prepared projection backend is unavailable.");

            const int size = 512;
            var camera = new GameObject("Warmup camera").AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            camera.cullingMask = 1 << 29;
            var scan = new GameObject("Warmup source") { layer = 29 };
            var source = new Material(Shader.Find("SplatXR/SplatShader"));
            var composite = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            var target = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var pixel = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
            var previous = RenderTexture.active;
            using var gpu = new QuestSplatRenderer(source, 3, true, null,
                paged ? QuestPackedSplatData.Stride : long.MaxValue);
            void Submit(QuestSplatColor color = default, bool eligible = true)
            {
                gpu.Render(camera, source, scan.transform, 0, 0, false, default, default, default, 0, 0,
                    trimEdges: true, denseProxies: true, scanComposite: composite, gameColor: color,
                    isolatedScanSide: focused && eligible ? 400 : 0);
            }
            Color32[] Capture()
            {
                camera.Render();
                RenderTexture.active = target;
                pixel.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
                RenderTexture.active = previous;
                return pixel.GetPixels32();
            }
            void AssertPixels(Color32[] a, Color32[] b, string message = "Unexpected visible change")
            {
                Assert.AreEqual(a.Length, b.Length);
                for (int i = 0; i < a.Length; ++i)
                    if (a[i].r != b[i].r || a[i].g != b[i].g || a[i].b != b[i].b || a[i].a != b[i].a)
                        Assert.Fail(message + " at " + i + " from " + a[i] + " to " + b[i]);
            }
            Color ReadStamp()
            {
                Assert.IsTrue(gpu.WarmupStamp && gpu.WarmupStamp.IsCreated());
                RenderTexture.active = gpu.WarmupStamp;
                pixel.ReadPixels(new Rect(0, 0, 4, 4), 0, 0, false);
                RenderTexture.active = previous;
                return pixel.GetPixel(2, 2);
            }
            try
            {
                camera.targetTexture = target;
                Assert.IsTrue(target.Create());
                Assert.IsFalse(gpu.RequestScanWarmup(QuestFieldPattern.Shockwave, false));
                var p = new Vector3(0, 0, 2);
                var a = new Vector3(.003f, 0, 0);
                var b = new Vector3(.003f, 0, .003f);
                Assert.IsTrue(gpu.Prepare(default, new[] { p, p + .3f * Vector3.right, p + .4f * Vector3.up },
                    new[] { Vector3.right, Vector3.up, Vector3.forward }, new[] { .75f, .8f, .65f },
                    new[] { a, a, a }, new[] { b, b, b }, 0));
                Assert.IsFalse(gpu.RequestScanWarmup(QuestFieldPattern.Plasma, true));
                if (focused)
                {
                    string path = UnityEditor.AssetDatabase.GUIDToAssetPath("df7104a321fe4977b634b76f242af262");
                    var project = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
                    Assert.IsTrue(gpu.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"), project,
                        Shader.Find("Hidden/SplatXR/QuestScanPrepared"), 3));
                    Assert.IsFalse(gpu.RequestScanWarmup(QuestFieldPattern.Plasma, shared, QuestFieldPattern.Oil));
                    Assert.IsTrue(gpu.PreparePaintLayer(project, 3));
                    Assert.IsFalse(gpu.RequestScanWarmup(QuestFieldPattern.Oil, shared, QuestFieldPattern.Fauve));
                    Assert.IsFalse(gpu.RequestScanWarmup(QuestFieldPattern.Off, shared, QuestFieldPattern.Oil));
                    Assert.IsFalse(gpu.RequestScanWarmup(QuestFieldPattern.Plasma, shared, QuestFieldPattern.Plasma));
                    gpu.Projection.Enabled = !shared;
                }
                for (int i = 0; i < 100; ++i)
                {
                    Submit();
                    if (gpu.SubmittedCount == 3) break;
                    yield return null;
                }
                Assert.AreEqual(3, gpu.SubmittedCount);
                var idle = Capture();
                Assert.IsTrue(System.Array.Exists(idle, c => c.a > 32));
                Color plain = default, unpainted = default;
                // Exercise one representative of all twenty families and the base.
                foreach (int id in new[] { 0, 22, 7, 6, 16, 25, 31, 37, 43, 49, 55, 61,
                    71, 81, 91, 101, 111, 121, 131, 141, 151 })
                {
                    var mode = (QuestFieldPattern)id;
                    yield return null;
                    Assert.IsTrue(gpu.RequestScanWarmup(mode, shared));
                    Assert.IsFalse(gpu.RequestScanWarmup(mode, !shared));
                    Submit();
                    var actual = Capture();
                    Assert.IsTrue(gpu.HasAttachedWarmup(camera), mode.ToString());
                    Assert.IsFalse(gpu.HasAttachedWarmup(null));
                    var hidden = gpu.LastScanWarmup;
                    Assert.IsTrue(hidden.InFrame(Time.frameCount), mode.ToString());
                    Assert.AreEqual(mode, hidden.Pattern);
                    Assert.AreEqual(QuestFieldPattern.Off, hidden.Painting);
                    Assert.AreEqual(shared, hidden.SharedProjection);
                    Assert.AreEqual(paged, hidden.Paged);
                    Assert.AreEqual(focused, hidden.Focused);
                    Assert.AreEqual(focused && !shared, gpu.LastSubmission.PreparedProjection);
                    if (focused) Assert.AreEqual(!shared, gpu.Projection.Enabled);
                    Assert.AreEqual(QuestFieldPattern.Off, gpu.LastSubmission.GameField);
                    Assert.Zero(gpu.LastSubmission.FragmentCount);
                    Assert.IsFalse(gpu.LastSubmission.FlightWarmup);
                    AssertPixels(idle, actual, "The probe never reaches camera color.");
                    var stamp = ReadStamp();
                    Assert.Greater(stamp.a, .1f, "The hidden pass must rasterize.");
                    if (mode == QuestFieldPattern.Off) plain = stamp;
                    if (mode == QuestFieldPattern.Plasma) { Assert.AreNotEqual(plain, stamp); unpainted = stamp; }
                    Submit();
                    Assert.IsFalse(gpu.LastScanWarmup.InFrame(Time.frameCount));
                    Assert.IsFalse(gpu.HasAttachedWarmup(camera));
                    AssertPixels(idle, Capture(), "Probe data did not leak into the next draw.");
                }

                if (focused)
                {
                    foreach (var paint in new[] { QuestFieldPattern.Oil, QuestFieldPattern.Fauve })
                    {
                        yield return null;
                        Assert.IsTrue(gpu.RequestScanWarmup(QuestFieldPattern.Plasma, shared, paint));
                        Submit();
                        Assert.AreEqual(paint, gpu.LastScanWarmup.Painting);
                        Assert.AreEqual(QuestFieldPattern.Off, gpu.LastSubmission.GamePainting);
                        AssertPixels(idle, Capture());
                        Color stamp = ReadStamp();
                        Assert.Greater(stamp.a, .1f);
                        Assert.AreNotEqual(unpainted, stamp);
                    }
                }
                yield return null;
                Assert.IsTrue(gpu.RequestScanWarmup(QuestFieldPattern.Lotus, shared));
                yield return null;
                Submit();
                Assert.IsFalse(gpu.LastScanWarmup.InFrame(Time.frameCount), "A skipped frame expires.");
                var field = QuestSplatField.Sample(QuestFieldPattern.Plasma, Vector3.zero, 1.3, Vector3.one, 1);
                var live = default(QuestSplatColor).WithField(field);
                Submit(live);
                var active = Capture();
                Assert.IsTrue(gpu.RequestScanWarmup(QuestFieldPattern.Fireworks, shared));
                Submit(live);
                Assert.IsFalse(gpu.LastScanWarmup.InFrame(Time.frameCount), "A live field wins.");
                AssertPixels(active, Capture());

                if (shared)
                {
                    yield return null;
                    Assert.IsTrue(gpu.RequestScanWarmup(QuestFieldPattern.Lotus, true));
                    Submit(eligible: false);
                    Assert.IsFalse(gpu.LastScanWarmup.InFrame(Time.frameCount));
                    Submit();
                    Assert.IsFalse(gpu.LastScanWarmup.InFrame(Time.frameCount), "No delayed fallback.");
                    yield return null;
                    Assert.IsTrue(gpu.RequestScanWarmup(QuestFieldPattern.Lotus, true));
                    Submit();
                    Assert.IsTrue(gpu.LastScanWarmup.InFrame(Time.frameCount));
                    var lens = camera.projectionMatrix;
                    lens.m31 = .01f;
                    camera.projectionMatrix = lens;
                    Capture();
                    Assert.IsFalse(gpu.LastScanWarmup.InFrame(Time.frameCount), "A late lens cancels Duo.");
                    camera.ResetProjectionMatrix();
                }
                // An unchanged camera buffer count cannot prove the scan still owns its slot.
                const CameraEvent stage = CameraEvent.BeforeForwardAlpha;
                using (var foreign = new CommandBuffer { name = "Unrelated stage owner" })
                {
                    yield return null;
                    Assert.IsTrue(gpu.RequestScanWarmup(QuestFieldPattern.VoxelWave, shared));
                    Submit();
                    Assert.IsTrue(gpu.HasAttachedWarmup(camera));
                    int count = camera.commandBufferCount;
                    var commands = camera.GetCommandBuffers(stage);
                    Assert.AreEqual(1, commands.Length);
                    camera.RemoveCommandBuffer(stage, commands[0]);
                    camera.AddCommandBuffer(stage, foreign);
                    try
                    {
                        Assert.AreEqual(count, camera.commandBufferCount);
                        Capture();
                        Assert.IsTrue(gpu.LastScanWarmup.InFrame(Time.frameCount));
                        Assert.IsFalse(gpu.HasAttachedWarmup(camera), "The recorded probe did not survive.");
                        yield return null;
                        Assert.IsTrue(gpu.RequestScanWarmup(QuestFieldPattern.VoxelWave, shared));
                        Submit();
                        AssertPixels(idle, Capture());
                        Assert.IsTrue(gpu.HasAttachedWarmup(camera), "The next probe repairs the binding.");
                        Assert.AreEqual(count + 1, camera.commandBufferCount);
                    }
                    finally { camera.RemoveCommandBuffer(stage, foreign); }
                }
                yield return null;
                Assert.IsTrue(gpu.RequestScanWarmup(QuestFieldPattern.VoxelWave, shared));
                Submit();
                camera.cullingMask = 0;
                Capture();
                Assert.IsFalse(gpu.LastScanWarmup.InFrame(Time.frameCount));
                Assert.IsFalse(gpu.HasAttachedWarmup(camera));
                Assert.Zero(camera.GetCommandBuffers(CameraEvent.BeforeForwardAlpha).Length);
            }
            finally
            {
                RenderTexture.active = previous;
                camera.targetTexture = null;
                Object.Destroy(target);
                Object.Destroy(pixel);
                Object.Destroy(source);
                Object.Destroy(camera.gameObject);
                Object.Destroy(scan);
            }
        }
#endif
    }
}
