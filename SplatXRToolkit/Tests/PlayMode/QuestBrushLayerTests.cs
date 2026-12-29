using System.Collections;
using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace SplatXR.Tests
{
    public sealed class QuestBrushLayerTests
    {
        [Test]
        public void PurePaintRemainsStableWhileMotionIsSilent()
        {
            var preset = QuestEffectMix.Create(QuestFieldPattern.Plasma, QuestFieldPattern.Oil);
            Assert.IsTrue(preset.TrySample(default, 0, default, 0, out var silent));
            Assert.AreEqual(QuestFieldPattern.Oil, silent.Field.Pattern);
            Assert.IsFalse(QuestBrushLayer.Allows(preset));
            preset.Muted = QuestMixMute.Motion;
            Assert.IsTrue(QuestBrushLayer.Allows(preset));
            preset.Muted = QuestMixMute.Paint;
            Assert.IsFalse(QuestBrushLayer.Allows(preset));
            preset = QuestEffectMix.Create(QuestFieldPattern.Oil);
            Assert.IsTrue(QuestBrushLayer.Allows(preset));
            preset.Master = 0f;
            Assert.IsFalse(QuestBrushLayer.Allows(preset));
        }

#if UNITY_EDITOR
        private static QuestBrushSet Sample()
        {
            var rows = new QuestBrushAnchor[5];
            var bits = MemoryMarshal.Cast<QuestBrushAnchor, int>(rows);
            for (int i = 0; i < rows.Length; ++i)
            {
                bits[i * 8] = System.BitConverter.SingleToInt32Bits((i - 2) * .1f);
                bits[i * 8 + 2] = System.BitConverter.SingleToInt32Bits(1.6f);
                bits[i * 8 + 3] = System.BitConverter.SingleToInt32Bits(.11f);
                bits[i * 8 + 4] = unchecked((int)0xfa2e3af5);
                bits[i * 8 + 5] = 0x00483abd;
                bits[i * 8 + 6] = 0x7f7f7fff;
                bits[i * 8 + 7] = 0x194eb17a + i;
            }
            return QuestBrushSet.Select("test", rows, 5, QuestBrushLevels.All, default);
        }

        [UnityTest]
        public IEnumerator IsolatedScanRendersEveryFamilyAndRestoresBase()
        {
            if (!QuestSplatRenderer.IsSupported || GraphicsSettings.currentRenderPipeline ||
                QualitySettings.activeColorSpace != ColorSpace.Linear ||
                SystemInfo.maxComputeBufferInputsVertex < 2 ||
                (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Vulkan &&
                 SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11))
                Assert.Ignore("Needs the linear Built-in scan path.");

            const int size = 512;
            var camera = new GameObject("Marks test").AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            camera.cullingMask = 1 << 29;
            var go = new GameObject("Marks source") { layer = 29 };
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
            QuestSplatField Paint(int id, bool hit = false) => QuestSplatField.Sample(
                (QuestFieldPattern)id, default, hit ? 41.7 : 0, hit ? Vector3.one : default,
                hit ? 1f : 0f).WithQuietZone(2f);
            try
            {
                Assert.IsTrue(rt.Create());
                camera.targetTexture = rt;
                var p = new Vector3(0, 0, 1.6f);
                var a = new Vector3(.003f, 0, 0);
                var b = new Vector3(.003f, 0, .003f);
                Assert.IsTrue(gpu.Prepare(default, new[] { p, p + .2f * Vector3.right, p + .2f * Vector3.up },
                    new[] { Vector3.right, Vector3.up, Vector3.forward }, new[] { .75f, .8f, .65f },
                    new[] { a, a, a }, new[] { b, b, b }, 0));
                var data = Sample();
                Assert.IsFalse(gpu.PrepareBrushLayer(composite, data));
                Assert.IsTrue(gpu.PrepareBrushLayer(shader, data));
                Assert.IsFalse(gpu.PrepareBrushLayer(shader, data));
                var layer = gpu.BrushLayer;
                Assert.IsFalse(layer.Enabled);
                for (int i = 0; i < 100; ++i)
                {
                    Submit(Paint(61));
                    if (gpu.SubmittedCount == 3) break;
                    yield return null;
                }
                Assert.AreEqual(3, gpu.SubmittedCount);
                Assert.Zero(gpu.SubmittedBrushCount);
                string path = UnityEditor.AssetDatabase.GUIDToAssetPath("df7104a321fe4977b634b76f242af262");
                var project = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
                Assert.IsTrue(gpu.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"), project,
                    Shader.Find("Hidden/SplatXR/QuestScanPrepared"), 3));
                foreach (int id in new[] { 61, 62, 66, 71, 76, 80 })
                {
                    yield return null;
                    gpu.Projection.Enabled = (id & 1) != 0;
                    layer.Enabled = false;
                    Submit(Paint(id));
                    var baseline = Capture();
                    Assert.Zero(gpu.SubmittedBrushCount);
                    layer.Enabled = true;
                    Submit(Paint(id));
                    var marks = Capture();
                    Assert.AreEqual(5, gpu.SubmittedBrushCount);
                    Assert.AreEqual(gpu.Projection.Enabled, gpu.LastSubmission.PreparedProjection);
                    Assert.Greater(Differences(baseline, marks), 24, "Style " + id);
                    Submit(Paint(id, true));
                    Assert.Zero(Differences(marks, Capture()), "Quiet cylinder " + id);
                    layer.Limit = 0;
                    Submit(Paint(id));
                    Assert.Zero(gpu.SubmittedBrushCount);
                    Assert.Zero(Differences(baseline, Capture()));
                    layer.Limit = 5;
                }
                layer.Limit = 1;
                Submit(Paint(61));
                Assert.AreEqual(1, gpu.SubmittedBrushCount);
                var lens = camera.projectionMatrix;
                lens.m20 = .01f;
                camera.projectionMatrix = lens;
                Capture();
                Assert.Zero(gpu.SubmittedBrushCount);
                camera.ResetProjectionMatrix();
                Submit(Paint(61), 0);
                Assert.Zero(gpu.SubmittedBrushCount);
                Submit(Paint(61).WithQuietZone(1f));
                Assert.Zero(gpu.SubmittedBrushCount);
                Submit(Paint(1, true).WithPainting(QuestFieldPattern.Oil, Vector3.one, 1));
                Assert.Zero(gpu.SubmittedBrushCount);
                Submit(Paint(61));
                Assert.AreEqual(1, gpu.SubmittedBrushCount);
                yield return null;
                Assert.Zero(gpu.SubmittedBrushCount);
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
