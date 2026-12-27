using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace SplatXR.Tests
{
    public class QuestScanPassTests
    {
        [UnityTest]
        public IEnumerator ScanPassBlendsOnlyInsideTheScanAndReverts() => Exercise(true, false, false, false);

        [UnityTest]
        public IEnumerator ScanPassRetainsUnassociatedRedAcrossCoverage() => Exercise(true, false, true, false);

        [UnityTest]
        public IEnumerator ScanPassReadsOpaqueDepthAndExpires() => Exercise(true, false, false, true);

        [UnityTest]
        public IEnumerator ScanPassWorksWithPagedRecords() => Exercise(true, true, false, false);

        [UnityTest]
        public IEnumerator ScanPassLeavesUnpackedDrawsAlone() => Exercise(false, false, false, false);

        [UnityTest]
        public IEnumerator ScanPassChecksMaskAgainAtRenderTime() => Exercise(true, false, false, false, Check.Mask);

        [UnityTest]
        public IEnumerator ScanPassDropsCommandsWhenTargetChanges() => Exercise(true, false, false, false, Check.Target);

        [UnityTest]
        public IEnumerator ScanPassPreservesGradingAndEffects() => Exercise(true, false, false, false, Check.Authoring);

        [UnityTest]
        public IEnumerator ScanPassRespectsPortalPairAndCameraChanges() => Exercise(true, false, false, false, Check.Portals);

        [UnityTest]
        public IEnumerator ScanPassRejectsIncompatibleDraws() => Exercise(true, false, false, false, Check.Fallback);

        [UnityTest]
        public IEnumerator GameColorDoesNotToggleThePagedScanPass() => Exercise(true, true, false, false, Check.Color);

        enum Check { Blend, Mask, Target, Authoring, Portals, Fallback, Color }
        static IEnumerator Exercise(bool packed, bool paged, bool clear, bool opaque, Check check = Check.Blend)
        {
            if (!QuestSplatRenderer.IsSupported || GraphicsSettings.currentRenderPipeline ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null ||
                QualitySettings.activeColorSpace != ColorSpace.Linear ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) ||
                !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat) ||
                (paged && SystemInfo.maxComputeBufferInputsVertex < 4))
                Assert.Ignore("Requires the linear built-in renderer with floating point readback.");

            const int size = 129;
            var camera = new GameObject("Scan pass camera").AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = false;
            camera.allowHDR = false;
            camera.fieldOfView = 60;
            camera.aspect = 1;
            var frame = new RenderTexture(size, size, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            camera.targetTexture = frame;
            var read = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            var scan = new GameObject("Test splats");
            var shader = Shader.Find("SplatXR/SplatShader");
            var source = new Material(shader);
            var composite = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            GameObject block = null;
            Material ink = null;
            try
            {
                if (opaque)
                {
                    block = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    block.transform.position = Vector3.forward;
                    block.transform.localScale = Vector3.one * .25f;
                    ink = new Material(Shader.Find("Unlit/Color")) { color = Color.green };
                    block.GetComponent<MeshRenderer>().sharedMaterial = ink;
                }
                Color Pixel(Camera view = null)
                {
                    if (!view) view = camera;
                    view.Render();
                    var old = RenderTexture.active;
                    try
                    {
                        RenderTexture.active = view.targetTexture;
                        read.ReadPixels(new Rect(64, 64, 1, 1), 0, 0);
                        return read.GetPixel(0, 0);
                    }
                    finally { RenderTexture.active = old; }
                }

                var renderer = new QuestSplatRenderer(source, 2, packed, null, paged ? 32 : long.MaxValue);
                var a = new Vector3(.01f, 0, 0);
                var b = new Vector3(.01f, 0, .01f);
                void Submit(Shader pass, QuestSplatColor gameColor = default)
                {
                    renderer.Render(camera, source, scan.transform, 0, 0, false, default, default, default, 0, 0,
                        trimEdges: true, scanComposite: pass, gameColor: gameColor);
                }

                void Commands(int n)
                {
                    Assert.AreEqual(n, camera.GetCommandBuffers(CameraEvent.BeforeForwardAlpha).Length, "Camera attachment");
                }

                try
                {
                    Assert.IsTrue(renderer.Prepare(default, new[] { Vector3.forward * 2, Vector3.forward * 3 },
                        new[] { Vector3.right, Vector3.forward }, new[] { .5f, clear ? .01f : 1f },
                        new[] { a, a }, new[] { b, b }, 0));
                    for (int wait = 0; wait < 90; ++wait)
                    {
                        Submit(null);
                        if (renderer.SubmittedCount == 2) break;
                        yield return null;
                    }
                    Assert.AreEqual(2, renderer.SubmittedCount);
                    Assert.IsTrue(renderer.LastSubmission.InFrame(Time.frameCount));
                    Assert.AreEqual(1, renderer.LastSubmission.Passes);
                    Assert.AreEqual(2, renderer.LastSubmission.Splats);
                    Assert.AreEqual(renderer.AppliedSplatBudget, renderer.LastSubmission.Budget);
                    Assert.IsFalse(renderer.LastSubmission.ScanPass);
                    Commands(0);
                    var baseline = Pixel();
                    if (opaque) Assert.Greater(baseline.g, .98f);
                    else
                    {
                        Assert.AreEqual(.5f, baseline.r, .01f);
                        Assert.AreEqual(clear ? .005f : .5f, baseline.b, .01f);
                    }
                    yield return null;
                    Assert.IsNotNull(composite);
                    Assert.IsTrue(composite.isSupported);
                    Submit(composite);
                    Commands(packed ? 1 : 0);
                    Assert.AreEqual(packed, renderer.LastSubmission.ScanPass);
                    Assert.AreEqual(1, renderer.LastSubmission.Passes);
                    Assert.IsTrue(renderer.LastSubmission.InFrame(Time.frameCount));
                    if (check == Check.Mask)
                    {
                        camera.cullingMask = 0;
                        Assert.Less(Pixel().maxColorComponent, .001f);
                        Commands(0);
                        yield break;
                    }
                    if (check == Check.Target)
                    {
                        var other = new RenderTexture(frame.descriptor);
                        try
                        {
                            camera.targetTexture = other;
                            Assert.Less(Pixel().maxColorComponent, .001f);
                            Commands(0);
                        }
                        finally
                        {
                            camera.targetTexture = frame;
                            Object.Destroy(other);
                        }
                        yield break;
                    }
                    var result = Pixel();
                    if (opaque)
                    {
                        Assert.AreEqual(1f, result.g, .005f);
                        Assert.Less(result.r + result.b, .01f);
                        block.SetActive(false);
                        yield return null;
                        Submit(composite);
                        result = Pixel();
                    }
                    if (!packed) Assert.AreEqual(baseline, result);
                    else if (clear)
                    {
                        Assert.AreEqual(.505f, result.a, .009f);
                        Assert.AreEqual(.494f, result.r, .012f);
                        Assert.Less(result.b, .002f);
                    }
                    else
                    {
                        Assert.AreEqual(Mathf.GammaToLinearSpace(.5f), result.r, .007f);
                        Assert.AreEqual(Mathf.GammaToLinearSpace(.5f), result.b, .007f);
                        Assert.AreEqual(1f, result.a, .005f);
                    }

                    if (check == Check.Color)
                    {
                        int order = renderer.LastSubmission.Order;
                        yield return null;
                        Submit(composite, QuestSplatColor.Global(Vector3.one, 1));
                        Commands(1);
                        Assert.IsTrue(renderer.LastSubmission.ScanPass);
                        var gray = Pixel();
                        Assert.AreEqual(result.a, gray.a, .001f);
                        Assert.AreEqual(gray.g, gray.r, .002f);
                        Assert.AreEqual(gray.g, gray.b, .002f);
                        float mix = .5f * (Mathf.LinearToGammaSpace(.2126f) + Mathf.LinearToGammaSpace(.0722f));
                        Assert.AreEqual(Mathf.GammaToLinearSpace(mix), gray.g, .01f);
                        yield return null;
                        Submit(composite, QuestSplatColor.Spot(Vector3.zero, .5f, Vector3.up, .9f));
                        Commands(1);
                        Assert.AreEqual(result, Pixel());
                        yield return null;
                        Submit(composite);
                        Commands(1);
                        Assert.AreEqual(result, Pixel());
                        Assert.AreEqual(order, renderer.LastSubmission.Order);
                        yield break;
                    }

                    if (check == Check.Authoring)
                    {
                        yield return null;
                        source.SetFloat("_Brightness", .5f);
                        Submit(composite);
                        Commands(0);
                        Assert.AreEqual(.25f, Pixel().r, .01f);
                        yield return null;
                        source.SetFloat("_Brightness", 1f);
                        source.SetColor("_ColorTint", Color.cyan);
                        Submit(composite);
                        Commands(0);
                        Assert.Less(Pixel().r, .001f);
                        yield return null;
                        source.SetColor("_ColorTint", Color.white);
                        source.SetFloat("_ASC_CDL_Enable", 1);
                        Submit(composite);
                        Commands(0);
                        yield return null;
                        source.SetFloat("_ASC_CDL_Enable", 0);
                        source.shader = renderer.SplatShader = Shader.Find("SplatXR/SplatEffectRadialReveal");
                        source.SetFloat("_EffectActive", 1);
                        source.SetFloat("_EffectTime", 0);
                        Submit(composite);
                        Commands(0);
                        Assert.Less(Pixel().maxColorComponent, .01f);
                        yield return null;
                        source.SetFloat("_EffectTime", 1);
                        Submit(composite);
                        Commands(0);
                        Assert.AreEqual(.5f, Pixel().r, .01f);
                        yield break;
                    }

                    if (check == Check.Portals)
                    {
                        var right = new GameObject("Other camera").AddComponent<Camera>();
                        right.CopyFrom(camera);
                        right.enabled = false;
                        var other = new RenderTexture(frame.descriptor);
                        right.targetTexture = other;
                        try
                        {
                            yield return null;
                            renderer.Render(right, source, scan.transform, 0, 0, false, default, default, default,
                                0, 0, trimEdges: true, scanComposite: composite);
                            Commands(0);
                            Assert.Less(Pixel().maxColorComponent, .001f);
                            Assert.AreEqual(Mathf.GammaToLinearSpace(.5f), Pixel(right).r, .007f);
                            yield return null;
                            renderer.Render(camera, source, scan.transform, 0, 0, false, default, default, default,
                                0, 0, trimEdges: true, portalLeft: camera, portalRight: right, scanComposite: composite);
                            Commands(0);
                            Assert.IsEmpty(right.GetCommandBuffers(CameraEvent.BeforeForwardAlpha));
                            Assert.AreEqual(.5f, Pixel().r, .01f);
                            Assert.AreEqual(.5f, Pixel(right).r, .01f);
                            Assert.IsTrue(renderer.LastSubmission.InFrame(Time.frameCount));
                            Assert.AreEqual(2, renderer.LastSubmission.Passes);
                            Assert.AreEqual(renderer.SubmittedCount, renderer.LastSubmission.Splats);
                            Assert.IsFalse(renderer.LastSubmission.ScanPass);
                            int last = renderer.LastSubmission.Order;
                            yield return null;
                            Assert.IsFalse(renderer.LastSubmission.InFrame(Time.frameCount));
                            Assert.AreEqual(last, renderer.LastSubmission.Order);
                        }
                        finally
                        {
                            right.targetTexture = null;
                            Object.Destroy(right.gameObject);
                            Object.Destroy(other);
                        }
                        yield break;
                    }

                    if (check == Check.Fallback)
                    {
                        yield return null;
                        Submit(shader);
                        Commands(0);
                        Assert.AreEqual(.5f, Pixel().r, .01f);
                        yield return null;
                        renderer.Render(camera, source, scan.transform, 0, 0, false, default, default, default,
                            0, 0, trimEdges: true, backdropStart: 10, scanComposite: composite);
                        Commands(0);
                        yield return null;
                        camera.allowDynamicResolution = true;
                        Submit(composite);
                        // Some backends keep the flag false on unsupported devices.
                        Commands(camera.allowDynamicResolution ? 0 : 1);
                        camera.allowDynamicResolution = false;
                        yield return null;
                        camera.rect = new Rect(0, 0, .5f, 1);
                        Submit(composite);
                        Commands(0);
                        camera.rect = new Rect(0, 0, 1, 1);
                        yield return null;
                        var multisample = new RenderTexture(frame.descriptor) { antiAliasing = 4 };
                        try
                        {
                            camera.targetTexture = multisample;
                            Submit(composite);
                            Commands(0);
                        }
                        finally
                        {
                            camera.targetTexture = frame;
                            Object.Destroy(multisample);
                        }
                        yield return null;
                        Submit(composite);
                        Commands(1);
                        yield return null;
                        renderer.Render(camera, source, scan.transform, 0, 0, false, default, default, default,
                            0, 0, trimEdges: true, submit: false, scanComposite: composite);
                        Commands(0);
                        Assert.Less(Pixel().maxColorComponent, .001f);
                        yield break;
                    }

                    // A frame with no submission must not replay old buffers.
                    yield return null;
                    Assert.Less(Pixel().maxColorComponent, .001f);
                    Commands(0);
                    yield return null;
                    Submit(composite);
                    Commands(packed ? 1 : 0);
                    yield return null;
                    Submit(null);
                    Commands(0);
                    var restored = Pixel();
                    Assert.AreEqual(.5f, restored.r, .01f);
                    Assert.AreSame(shader, source.shader);
                    Assert.IsFalse(source.IsKeywordEnabled("SPLATXR_BUFFERED"));
                    yield return null;
                    camera.cullingMask = 0;
                    Submit(composite);
                    Assert.Less(Pixel().maxColorComponent, .001f);
                    yield return null;
                    camera.cullingMask = -1;
                    Submit(composite);
                    Commands(packed ? 1 : 0);
                }
                finally { renderer.Dispose(); }
                Commands(0);
            }
            finally
            {
                if (block) Object.Destroy(block);
                if (ink) Object.Destroy(ink);
                camera.targetTexture = null;
                Object.Destroy(camera.gameObject);
                Object.Destroy(scan);
                Object.Destroy(frame);
                Object.Destroy(read);
                Object.Destroy(source);
            }
        }
    }
}
