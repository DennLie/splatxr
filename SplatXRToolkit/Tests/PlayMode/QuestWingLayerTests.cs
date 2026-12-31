using System.Collections;
using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace SplatXR.Tests
{
    public sealed class QuestWingLayerTests
    {
        private static QuestBrushSet Sample(float distance, bool foreground = false)
        {
            var rows = new QuestBrushAnchor[120];
            var bits = MemoryMarshal.Cast<QuestBrushAnchor, int>(rows);
            for (int i = 0; i < rows.Length; ++i)
            {
                int group = i / 4;
                float x = ((group % 6) - 2.5f) * .2f + .035f + ((i % 2) - .5f) * .008f;
                float y = ((group / 6) - 1.5f) * .2f + .035f + ((i % 4) / 2 - .5f) * .008f;
                // The normal fixture is a single plane. A few foreground
                // samples in the quiet zone distinguish partial coverage from
                // a binary depth test without emitting a second moving wave.
                bool near = foreground && i % 4 == 0;
                if (near) { x *= .31f; y *= .31f; }
                bits[i * 8] = System.BitConverter.SingleToInt32Bits(x);
                bits[i * 8 + 1] = System.BitConverter.SingleToInt32Bits(y);
                bits[i * 8 + 2] = System.BitConverter.SingleToInt32Bits(near ? 1.18f : distance + .03f);
                bits[i * 8 + 3] = System.BitConverter.SingleToInt32Bits(near ? .006f : .025f);
                bits[i * 8 + 4] = unchecked((int)0xfa2e3af5);
                bits[i * 8 + 5] = 0x00483abd;
                bits[i * 8 + 6] = 0x7f7f7fff;
                bits[i * 8 + 7] = unchecked(0x194eb17a + 1511271 * i);
            }
            return QuestBrushSet.Select("test", rows, rows.Length, QuestBrushLevels.All, default);
        }

        [Test]
        public void SixNodesAndCellsUseRealPointsInRawSpace()
        {
            var data = Sample(4f);
            var nodes = QuestWingNodes.Build(data, true, 0, 0, 4, 1.3f);
            Assert.AreEqual(24, nodes.Length);
            for (int i = 0; i < 6; ++i)
            {
                Assert.AreEqual(4.03f, nodes[4*i+2], .0001f);
                Assert.Greater(nodes[4*i+3], .10f);
                for (int j = 0; j < i; ++j)
                    Assert.IsTrue(nodes[4*i] != nodes[4*j] || nodes[4*i+1] != nodes[4*j+1]);
            }
            var cells = QuestWingBlocks.Build(data, true, 0, 0, 4, 1.3f);
            Assert.AreEqual(30, cells.Length);
            Assert.AreEqual(32, Marshal.SizeOf<QuestWingBlock>());
            Assert.AreEqual(7, QuestWingBlocks.Build(data, true, 0, 0, 4, 1.3f, 7).Length);
            Assert.Zero(QuestWingBlocks.Build(data, true, 0, 0, 4, 1.3f, 0).Length);
            foreach (var b in cells)
            {
                Assert.AreEqual(.1f, b.Size, .00001f);
                Assert.AreEqual(4.03f, b.Z, .00001f);
                Assert.AreEqual(245f / 255, b.R, .00001f);
            }
            Assert.Throws<System.ArgumentOutOfRangeException>(() =>
                QuestWingBlocks.Build(data, false, 0, 0, 4, float.NaN));
            Assert.Throws<System.OperationCanceledException>(() =>
                QuestWingNodes.Build(data, true, 0, 0, 4, 1.3f, cancellation: new System.Threading.CancellationToken(true)));
        }

        [TestCase(7)]
        [TestCase(22)]
        [TestCase(121)]
        public void PaletteDetectsAnAuthoredChangeWithoutEatingTheMask(int id)
        {
            var field = QuestSplatField.Sample((QuestFieldPattern)id, default, 0, Vector3.one, 0)
                .WithQuietZone(2f).WithInfluence(Vector3.right, 10f);
            Assert.IsFalse(field.CustomPalette);
            var custom = field.WithPalette(Vector3.up, Vector3.up);
            Assert.IsTrue(custom.CustomPalette);
            Assert.AreEqual(field.Influence, custom.Influence);
            Assert.IsTrue(custom.WithEmitter().WithQuietZone(3f).CustomPalette);
            Assert.IsFalse(default(QuestSplatField).CustomPalette);
        }

        [Test]
        public void SampledTimeTracksTempoWithoutASeamAt64()
        {
            var h = new QuestWingHistory();
            for (int i = 0; i <= 144; ++i)
            {
                double t = i / 90.0;
                Assert.IsTrue(h.Push(t, new Vector4(.7f, .3f, .08f, .1f), (float)((60.1 + t * 2.5) % 64.0)));
            }
            for (int i = 0; i < 13; ++i)
            {
                Assert.AreEqual(.1 - i * (2.5 / 32), h.Ticks[i].x, .00001);
                Assert.Greater(h.Signals[i].x, .6f);
            }
            Assert.IsFalse(h.Push(1.7, Vector4.one, float.NaN));
            for (int i = 0; i < 13; ++i) Assert.AreEqual(Vector4.zero, h.Signals[i]);
            Assert.IsTrue(h.Push(.2, Vector4.one, 4.1f));
            Assert.IsTrue(h.Push(6, Vector4.zero, 18.3f));
            Assert.AreEqual(18.3f, h.Ticks[12].x);
            Assert.IsTrue(h.Push(6, Vector4.one, 18.5f));
            Assert.AreEqual(18.5f, h.Ticks[0].x);
            Assert.Greater(h.Signals[0].x, .9f);
            Assert.IsTrue(h.Push(6, Vector4.zero, 18.6f));
            Assert.AreEqual(Vector4.zero, h.Signals[0]);
        }

#if UNITY_EDITOR
        [Test]
        public void FoldedCellsUseOneFacePerAxisOnlyWhenSupported()
        {
            var shader = Shader.Find("Hidden/SplatXR/QuestScanWings");
            Assert.IsNotNull(shader);
            if (!shader.isSupported) Assert.Ignore("Needs the scan surface shader.");
            var material = new Material(shader);
            try
            {
                Check(0, null, 24, 6, 0, 5);
                Check(0, material, 12, 3, 6, 10);
                Check(1, material, 26, 12, 0, 12);
                Check(2, material, 65, 48, 0, 12);
                material.SetOverrideTag("SplatXRWingFacePairs", "0");
                Check(0, material, 24, 6, 0, 5);
            }
            finally
            {
                Object.Destroy(material);
            }

            static void Check(int mode, Material shaderMaterial, int vertices, int faces, int minY, int maxY)
            {
                var patch = QuestWingLayer.BuildPatch(mode, shaderMaterial);
                try
                {
                    Assert.AreEqual(vertices * 16, patch.vertexCount);
                    Assert.AreEqual(faces * 6 * 16, patch.GetIndexCount(0));
                    Assert.AreEqual(minY, patch.bounds.min.y, .001f);
                    Assert.AreEqual(maxY, patch.bounds.max.y, .001f);
                }
                finally
                {
                    Object.Destroy(patch);
                }
            }
        }

        [UnityTest]
        public IEnumerator DisplacementAndPatchesRespectTheSameQuietCylinder() =>
            CaptureWings(false);

        [UnityTest]
        public IEnumerator FullResolutionPreservesTheCylinderAndCameraContract() =>
            CaptureWings(true);

        [UnityTest]
        public IEnumerator MovingRoomUsesSoftOcclusionInTheScanLayer() =>
            CaptureWings(false, true);

        [UnityTest]
        public IEnumerator MovingRoomUsesSoftOcclusionAfterFocusResolve() =>
            CaptureWings(true, true);

        [UnityTest]
        public IEnumerator HiddenLayersDoNotTouchTheScanOrTheLiveHistory() =>
            CaptureWings(false, false, true);

        [UnityTest]
        public IEnumerator HiddenRoomLayersCanUseTheEnvelopeAtCameraResolution() =>
            CaptureWings(true, true, true);

        private static IEnumerator CaptureWings(bool fullResolution, bool room = false, bool warming = false)
        {
            if (!QuestSplatRenderer.IsSupported || GraphicsSettings.currentRenderPipeline ||
                QualitySettings.activeColorSpace != ColorSpace.Linear ||
                SystemInfo.maxComputeBufferInputsVertex < 2 ||
                (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Vulkan &&
                 SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11))
                Assert.Ignore("Needs the linear Built-in scan path.");

            const int size = 512;
            var camera = new GameObject("Surface test").AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            camera.cullingMask = 1 << 29;
            var go = new GameObject("Surface source") { layer = 29 };
            var source = new Material(Shader.Find("SplatXR/SplatShader"));
            var composite = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            var shader = Shader.Find("Hidden/SplatXR/QuestBrushMarks");
            var rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var pixel = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
            using var gpu = new QuestSplatRenderer(source, 3, true, null);
            void Submit(QuestSplatField field, int focus = 400) =>
                gpu.Render(camera, source, go.transform, 0, 0, false, default, default, default, 0, 0,
                    trimEdges: true, denseProxies: true, scanComposite: composite,
                    gameColor: default(QuestSplatColor).WithField(field), isolatedScanSide: focus);
            Color32[] Capture()
            {
                camera.Render();
                var old = RenderTexture.active;
                try
                {
                    RenderTexture.active = rt;
                    pixel.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
                    return pixel.GetPixels32();
                }
                finally { RenderTexture.active = old; }
            }
            int Differences(Color32[] a, Color32[] b)
            {
                int n = 0;
                for (int i = 0; i < a.Length; ++i)
                    if (a[i].r != b[i].r || a[i].g != b[i].g || a[i].b != b[i].b || a[i].a != b[i].a) ++n;
                return n;
            }
            const float distance = 4f;
            Vector3 center = new Vector3(0, 0, distance);
            QuestSplatField Motion(int id, double beat, float quiet = 2f) => QuestSplatField.Sample(
                (QuestFieldPattern)id, center, beat, new Vector3(.84f, .56f, .73f), .7f).WithQuietZone(quiet);
            try
            {
                Assert.IsTrue(rt.Create());
                camera.targetTexture = rt;
                var a = new Vector3(.003f, 0, 0);
                var b = new Vector3(.003f, 0, .003f);
                Assert.IsTrue(gpu.Prepare(default, new[] { center, center + .2f * Vector3.right,
                        center + .2f * Vector3.up }, new[] { Vector3.right, Vector3.up, Vector3.forward },
                    new[] { .75f, .8f, .65f }, new[] { a, a, a }, new[] { b, b, b }, 0));
                if (room) Assert.IsTrue(QuestScanPass.SupportsEnvelope, "R8 rendering, blending and sampling");
                var data = Sample(distance, room);
                Assert.IsTrue(gpu.PrepareBrushLayer(shader, data, true));
                var layer = gpu.BrushLayer;
                var tool = Shader.Find("Hidden/SplatXR/QuestScanWings");
                Assert.IsNotNull(tool);
                Assert.IsFalse(layer.PrepareWings(shader, true, center, 1.3f));
                Assert.IsFalse(layer.PrepareWings(tool, false, center, float.NaN));
                Assert.IsTrue(layer.PrepareWings(tool, !room, center, 1.3f));
                Assert.IsFalse(layer.PrepareWings(tool, true, center, 1.3f));
                var wing = layer.Wings;
                Assert.IsFalse(wing.FullResolution);
                wing.FullResolution = fullResolution;
                Assert.AreEqual(fullResolution, wing.WantsFullResolution);
                if (!room) Assert.AreEqual(30, wing.CellCount);
                Assert.IsTrue(wing.SoftOcclusion);
                for (int i = 0; i < 100; ++i)
                {
                    Submit(default);
                    if (gpu.SubmittedCount == 3) break;
                    yield return null;
                }
                Assert.AreEqual(3, gpu.SubmittedCount);
                string path = UnityEditor.AssetDatabase.GUIDToAssetPath("df7104a321fe4977b634b76f242af262");
                var project = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
                Assert.IsTrue(gpu.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"), project,
                    Shader.Find("Hidden/SplatXR/QuestScanPrepared"), 3));
                if (warming)
                {
                    Assert.IsFalse(layer.Enabled);
                    Assert.IsFalse(gpu.RequestLayerWarmup(QuestFieldPattern.Plasma, false, false));
                    Assert.IsFalse(gpu.RequestLayerWarmup(QuestFieldPattern.Oil, false, true));
                    if (room) Assert.Greater(wing.CellCount, 0);
                    Submit(default);
                    var idle = Capture();
                    // A muted host can prepare before it starts playback.
                    layer.Opacity = 0f;
                    wing.Opacity = 0f;
                    Assert.IsTrue(System.Array.Exists(idle, c => c.a > 32));
                    foreach (int id in new[] { 7, 22, 121, 61, 66, 71, 76 })
                    {
                        var mode = (QuestFieldPattern)id;
                        bool brush = id >= 61 && id <= 80;
                        bool full = fullResolution && !brush;
                        var expected = brush ? QuestWarmupLayer.Brush :
                            room && id != 7 ? QuestWarmupLayer.Soft : QuestWarmupLayer.Solid;
                        yield return null;
                        Assert.IsTrue(gpu.RequestLayerWarmup(mode, room, full), mode.ToString());
                        Assert.IsFalse(gpu.RequestScanWarmup(mode, room));
                        Submit(default);
                        Assert.Zero(Differences(idle, Capture()));
                        var warm = gpu.LastScanWarmup;
                        Assert.IsTrue(warm.InFrame(Time.frameCount));
                        Assert.AreEqual(mode, warm.Pattern);
                        Assert.AreEqual(room, warm.SharedProjection);
                        Assert.AreEqual(expected, warm.Layer);
                        Assert.AreEqual(full, warm.FullLayer);
                        Assert.IsTrue(gpu.HasAttachedWarmup(camera));
                        Assert.AreEqual(0, gpu.SubmittedBrushCount);
                        Assert.AreEqual(0, gpu.SubmittedWingCount);
                        Assert.AreEqual(QuestFieldPattern.Off, gpu.LastSubmission.GameField);
                        Assert.IsFalse(layer.Enabled);
                        Assert.IsTrue(layer.Available && wing.Available);
                        Assert.Zero(layer.Opacity);
                        Assert.Zero(wing.Opacity);
                        Assert.IsFalse(wing.Prepared);
                        Assert.AreEqual(Vector4.zero, wing.Filtered);
                        Assert.AreEqual(fullResolution, wing.FullResolution);
                        Submit(default);
                        Assert.IsFalse(gpu.HasAttachedWarmup(camera));
                        Assert.Zero(Differences(idle, Capture()));
                    }
                    yield return null;
                    Assert.IsTrue(gpu.RequestScanWarmup(QuestFieldPattern.Oil, false));
                    Submit(default);
                    Assert.Zero(Differences(idle, Capture()));
                    Assert.AreEqual(QuestWarmupLayer.None, gpu.LastScanWarmup.Layer);
                    layer.Opacity = 1f;
                    wing.Opacity = 1f;
                    yield return null;
                    gpu.Projection.Enabled = false;
                    Assert.IsTrue(gpu.RequestLayerWarmup(QuestFieldPattern.VoxelWave, false, false));
                    Submit(default);
                    Assert.IsTrue(gpu.HasAttachedWarmup(camera));
                    var changed = camera.projectionMatrix;
                    changed.m20 = .01f;
                    camera.projectionMatrix = changed;
                    Capture();
                    Assert.IsFalse(gpu.HasAttachedWarmup(camera), "Discard a stale attachment even on the vertex route.");
                    Assert.AreEqual(3, gpu.SubmittedCount);
                    camera.ResetProjectionMatrix();
                    gpu.Projection.Enabled = true;
                    yield return null;
                    Assert.IsTrue(gpu.RequestLayerWarmup(QuestFieldPattern.Oil, false, false));
                    Submit(default, 0);
                    Assert.IsFalse(gpu.HasAttachedWarmup(camera));
                    Capture();
                    yield return null;
                    Assert.IsTrue(gpu.RequestLayerWarmup(QuestFieldPattern.Oil, false, false));
                    Submit(Motion(22, 6.1));
                    Capture();
                    Assert.IsFalse(gpu.HasAttachedWarmup(camera));
                    Assert.Greater(gpu.SubmittedWingCount, 0);
                    yield return null;
                    layer.Enabled = true;
                    Submit(Motion(61, 6.2));
                    Capture();
                    Assert.Greater(gpu.SubmittedBrushCount, 0);
                    Assert.Zero(gpu.SubmittedWingCount);
                    yield break;
                }
                foreach (int id in room ? new[] { 22, 121 } : new[] { 7, 22, 121 })
                {
                    wing.Enabled = true;
                    wing.Reset();
                    gpu.Projection.Enabled = id != 7;
                    // Inside the protected cylinder no animated geometry, depth edge
                    // or additive fragment may remain, even on a transient.
                    var quiet = Motion(id, 4.12, 6f);
                    wing.Opacity = 0;
                    Submit(quiet);
                    var still = Capture();
                    wing.Opacity = 1;
                    Submit(quiet);
                    Assert.Zero(Differences(still, Capture()), "Quiet " + id);
                    wing.Reset();
                    int maximum = 0, tint = 0, placed = 0, mask = 0, orbit = 0;
                    for (int step = 0; step < 13; ++step)
                    {
                        yield return null;
                        var field = Motion(id, 8.2 + step * .14);
                        wing.Opacity = 0;
                        Submit(field);
                        Assert.Zero(gpu.SubmittedWingCount);
                        var baseImage = Capture();
                        wing.Opacity = 1;
                        Submit(field.WithSurfaceOpacity(0f));
                        Assert.Zero(gpu.SubmittedWingCount);
                        Assert.Zero(Differences(baseImage, Capture()), "Surface off " + id);
                        if (step % 4 == 2)
                        {
                            wing.Opacity = .25f;
                            Submit(field);
                            var dim = Capture();
                            wing.Opacity = .5f;
                            Submit(field.WithSurfaceOpacity(.5f));
                            Assert.AreEqual(id == 7 ? 30 : 120, gpu.SubmittedWingCount);
                            Assert.Zero(Differences(dim, Capture()), "Multiplied opacity " + id);
                            wing.Opacity = 1;
                        }
                        Submit(field);
                        var decorated = Capture();
                        Assert.AreEqual(id == 7 ? 30 : 120, gpu.SubmittedWingCount, "Submit " + id);
                        Assert.Zero(gpu.SubmittedBrushCount);
                        Assert.AreEqual(gpu.Projection.Enabled, gpu.LastSubmission.PreparedProjection);
                        maximum = Mathf.Max(maximum, Differences(baseImage, decorated));
                        Assert.AreEqual(room, wing.WantsSoftOcclusion, "Active scene cover " + id);
                        if (id == 121 && step % 4 == 2)
                        {
                            // Keep source, palette, time, eye and occlusion identical. Only
                            // the six scan landmarks change. They must steer room surfaces
                            // while the same single-subject performance stays pixel exact.
                            var seats = (Vector4[])typeof(QuestWingLayer).GetField("nodes",
                                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                                .GetValue(wing);
                            var saved = (Vector4[])seats.Clone();
                            try
                            {
                                for (int i = 0; i < seats.Length; ++i)
                                    seats[i] += new Vector4(.47f, -.18f, .29f, 0f);
                                Submit(field);
                                int changed = Differences(decorated, Capture());
                                if (room) orbit = Mathf.Max(orbit, changed);
                                else Assert.Zero(changed, "Solo uses its own tangent frame");
                            }
                            finally { saved.CopyTo(seats, 0); }
                            Submit(field);
                            Assert.Zero(Differences(decorated, Capture()), "Restore the same scan landmarks");
                        }
                        if (room)
                        {
                            // Switch both ways on this frame. A stale sampler or a retained
                            // depth attachment would make the restored result differ.
                            wing.SoftOcclusion = false;
                            Submit(field);
                            Assert.IsFalse(wing.WantsSoftOcclusion);
                            mask = Mathf.Max(mask, Differences(decorated, Capture()));
                            wing.SoftOcclusion = true;
                            Submit(field);
                            Assert.Zero(Differences(decorated, Capture()), "Restore " + id);
                        }
                        if (step % 4 == 2)
                        {
                            Submit(field.WithPalette(Vector3.up, Vector3.up));
                            tint = Mathf.Max(tint, Differences(decorated, Capture()));
                            if (QuestFieldFragments.Supports((QuestFieldPattern)id))
                            {
                                Submit(field.WithEmitter());
                                placed = Mathf.Max(placed, Differences(decorated, Capture()));
                            }
                        }
                    }
                    Assert.Greater(maximum, 32, "Visible " + id);
                    if (room && id == 121) Assert.Greater(orbit, 16, "Room fan must follow scan landmarks");
                    if (room) Assert.Greater(mask, 2, "Mask affected output " + id + " of " + maximum);
                    Assert.Greater(tint, 16, "Palette " + id);
                    if (QuestFieldFragments.Supports((QuestFieldPattern)id))
                        Assert.Greater(placed, 1, "Placement " + id);
                    Submit(Motion(id, 9.9), 0);
                    Assert.Zero(gpu.SubmittedWingCount);
                    Submit(Motion(id, 9.9, 1f));
                    Assert.Zero(gpu.SubmittedWingCount);
                    Submit(Motion(id, 9.9));
                    Assert.Greater(gpu.SubmittedWingCount, 0);
                    wing.Enabled = false;
                    Submit(Motion(id, 9.9));
                    Assert.Zero(gpu.SubmittedWingCount);
                }
                wing.Enabled = true;
                Submit(Motion(7, 6.2));
                Assert.AreEqual(room ? wing.CellCount : 30, gpu.SubmittedWingCount);
                Assert.IsFalse(wing.WantsSoftOcclusion, "Folding cells use the solid cover");
                var lens = camera.projectionMatrix;
                lens.m20 = .01f;
                camera.projectionMatrix = lens;
                Capture();
                Assert.Zero(gpu.SubmittedWingCount);
                camera.ResetProjectionMatrix();
                Submit(Motion(8, 6.2));
                Assert.Zero(gpu.SubmittedWingCount);
                yield return null;
                Assert.Zero(gpu.SubmittedWingCount);
                Capture();
                Assert.Zero(camera.GetCommandBuffers(CameraEvent.BeforeForwardAlpha).Length);
            }
            finally
            {
                camera.targetTexture = null;
                Object.Destroy(rt);
                Object.Destroy(pixel);
                Object.Destroy(source);
                Object.Destroy(go);
                Object.Destroy(camera.gameObject);
            }
        }
#endif
    }
}
