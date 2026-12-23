using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace SplatXR.Tests
{
    public sealed class QuestAdaptiveChecks
    {
        [UnityTest]
        public IEnumerator FeedbackChangesStationaryLodAndDisablingRestoresBothLimits() => CheckLimits(false);

        [UnityTest]
        public IEnumerator StationaryEstimateFollowsTheSwitchAndPixelLimit() => CheckLimits(true);

        private static IEnumerator CheckLimits(bool checkEstimate)
        {
            if (!QuestSplatRenderer.IsSupported || GraphicsSettings.currentRenderPipeline != null ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Requires built-in rendering with vertex-stage buffers.");

            var camera = new GameObject("Budget camera").AddComponent<Camera>();
            camera.enabled = false;
            var target = new RenderTexture(129, 129, 24);
            camera.targetTexture = target;
            var scene = new GameObject("Adaptive scene");
            var source = new Material(Shader.Find("SplatXR/SplatShader"));
            try
            {
                const int cap = 512;
                const float pixels = 100000000f;
                var ids = new int[cap];
                var centers = new Vector3[cap];
                var colors = new Vector3[cap];
                var alpha = new float[cap];
                var a = new Vector3[cap];
                var b = new Vector3[cap];
                for (int i = 0; i < cap; ++i)
                {
                    ids[i] = i;
                    centers[i] = new Vector3((i % 16 - 8) * .01f, 0, 3f);
                    colors[i] = Vector3.right;
                    alpha[i] = 1;
                    a[i] = new Vector3(.001f, 0, 0);
                    b[i] = new Vector3(.001f, 0, .001f);
                }
                var cells = new[] { new QuestLodCell(0, 256, 0), new QuestLodCell(256, 256, 84) };
                var proxies = new QuestSplatData[168];
                for (int i = 0; i < proxies.Length; ++i)
                    proxies[i] = new QuestSplatData(Vector3.forward * 3, Vector3.right, 1, a[0], b[0]);
                var tree = new QuestLodTree(ids, cells, proxies);
                using var gpu = new QuestSplatRenderer(source, cap, true, tree);
                Assert.IsTrue(gpu.Prepare(default, centers, colors, alpha, a, b, 0));

                if (checkEstimate)
                {
                    // Toggle without changing pose or splat membership. A positive
                    // pixel limit overrides the switch, including on the first frame.
                    foreach (var step in new[] { (false, 0f), (true, 0f), (false, 0f), (true, pixels), (true, 0f) })
                    {
                        bool skipped = step.Item1 && step.Item2 == 0;
                        for (int i = 0; i < 80; ++i)
                        {
                            gpu.Render(camera, source, scene.transform, 0, 0, false, default, default, default,
                                cap, step.Item2, skipPixelEstimate: step.Item1);
                            camera.Render();
                            if (gpu.SubmittedCount == cap && gpu.PixelEstimateSkipped == skipped &&
                                gpu.AppliedPixelBudget == step.Item2) break;
                            yield return null;
                        }
                        Assert.AreEqual(cap, gpu.SubmittedCount);
                        Assert.AreEqual(step.Item2, gpu.AppliedPixelBudget);
                        Assert.AreEqual(skipped, gpu.PixelEstimateSkipped);
                        if (skipped) Assert.AreEqual(0f, gpu.EstimatedPixels);
                        else Assert.Greater(gpu.EstimatedPixels, 0f);
                        yield return null;
                    }
                    yield break;
                }

                // Real selection, upload and submission. Only timing is synthetic.
                bool sawAll = false;
                for (int i = 0; i < 160; ++i)
                {
                    gpu.Render(camera, source, scene.transform, 0, 0, false, default, default, default,
                        cap, pixels, timing: new QuestDisplayTiming(.025f, 90));
                    camera.Render();
                    if (gpu.SubmittedCount == cap) sawAll = true;
                    if (sawAll) Assert.Greater(gpu.SubmittedCount, 0);
                    if (gpu.AppliedSplatBudget == 128) break;
                    yield return null;
                }
                Assert.IsTrue(sawAll, "First display uses configured limits.");
                Assert.AreEqual(.25f, gpu.BudgetScale);
                Assert.AreEqual(128, gpu.AppliedSplatBudget);
                Assert.AreEqual(128, gpu.SubmittedCount);
                Assert.AreEqual(128, gpu.ProxyCount);
                Assert.AreEqual(25e6f, gpu.AppliedPixelBudget);
                Assert.AreEqual(90f, gpu.RefreshHz);
                Assert.AreEqual(25f, gpu.LastAppGpuMs, 1e-4);
                yield return null;
                for (int i = 0; i < 60; ++i)
                {
                    gpu.Render(camera, source, scene.transform, 0, 0, false, default, default, default, cap, pixels);
                    camera.Render();
                    if (gpu.SubmittedCount == cap) break;
                    yield return null;
                }
                Assert.AreEqual(1f, gpu.BudgetScale);
                Assert.AreEqual(cap, gpu.SubmittedCount);
                Assert.AreEqual(cap, gpu.AppliedSplatBudget);
                Assert.AreEqual(0, gpu.ProxyCount);
                Assert.AreEqual(pixels, gpu.AppliedPixelBudget);
                Assert.AreEqual(0f, gpu.LastAppGpuMs);
            }
            finally
            {
                camera.targetTexture = null;
                Object.Destroy(camera.gameObject);
                Object.Destroy(target);
                Object.Destroy(scene);
                Object.Destroy(source);
            }
        }
    }
}
