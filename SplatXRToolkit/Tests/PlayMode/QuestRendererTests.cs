using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace SplatXR.Tests
{
    // Exercise the same-frame eye targets in batch-mode tests even without
    // a game view. The runtime portal never does an extra manual camera render.
    [DefaultExecutionOrder(31000)]
    internal sealed class PortalCaptureDriver : MonoBehaviour
    {
        public System.Action Capture;
        private void LateUpdate() => Capture?.Invoke();
    }

    public class QuestRendererTests
    {
        private const string Header = "x,y,z,opacity,r,g,b,xx,xy,xz,yy,yz,zz\n";
        private const string Red = "0,0,2,1,1,0,0,0.01,0,0,0.01,0,0.01\n";
        private const string Outside = "200,0,2,1,0,1,0,0.01,0,0,0.01,0,0.01\n";

        [UnityTest]
        public IEnumerator LocalDetailSwitchUpdatesStationaryViewAndRestoresOriginalChoice() =>
            CheckStationaryChoice(false);

        [UnityTest]
        public IEnumerator StabilitySwitchUpdatesStationaryViewAndRestoresOriginalChoice() =>
            CheckStationaryChoice(true);

        private static IEnumerator CheckStationaryChoice(bool stability)
        {
            if (!QuestSplatRenderer.IsSupported || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null ||
                GraphicsSettings.currentRenderPipeline != null)
                Assert.Ignore("Requires instancing and vertex-stage structured buffers in the built-in pipeline.");

            var camera = new GameObject("Local detail camera").AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            var target = new RenderTexture(129, 129, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            camera.targetTexture = target;
            var pixel = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            var scene = new GameObject("Local detail");
            var source = new Material(Shader.Find("SplatXR/SplatShader"));
            var asset = ScriptableObject.CreateInstance<QuestLodAsset>();
            var input = new TextAsset("Detail test");
            try
            {
                // For the stability toggle, make the red cell larger and place its
                // original centers near the view edge. Both sets of proxies still
                // mark the winning choice at image center. Coarse proxies are clear.
                camera.fieldOfView = 60f;
                camera.aspect = 1f;
                // With a budget of 20 only one cell can switch from 4 to 16 proxies.
                var ids = new int[512];
                var positions = new Vector3[512];
                var colors = new Vector3[512];
                var alpha = new float[512];
                var covA = new Vector3[512];
                var covB = new Vector3[512];
                for (int i = 0; i < ids.Length; ++i)
                {
                    ids[i] = i;
                    float sign = i % 2 == 0 ? -1f : 1f;
                    float x = stability && i < 256 ? 1.84f + sign * .07f : sign * .05f;
                    positions[i] = new Vector3(x, 0, 3);
                    colors[i] = i < 256 ? Vector3.right : Vector3.up;
                    alpha[i] = 1;
                    covA[i] = new Vector3(.01f, 0, 0);
                    covB[i] = new Vector3(.01f, 0, .01f);
                }
                var proxies = new QuestSplatData[168];
                for (int j = 0; j < proxies.Length; ++j)
                    proxies[j] = new QuestSplatData(Vector3.forward * 3, j < 84 ? Vector3.right : Vector3.up,
                        j % 84 < 80 ? 1f : 0f, covA[0], covB[0]);
                var cells = new[] { new QuestLodCell(0, 256, 0), new QuestLodCell(256, 256, 84) };
                asset.Initialize(input, new QuestLodTree(ids, cells, proxies), new[] { 1f, 1f, 1f, 1f, 2f, 3f });

                using var renderer = new QuestSplatRenderer(source, 512, true, asset.Read(input, 512));
                Assert.IsTrue(renderer.Prepare(default, positions, colors, alpha, covA, covB, 0));
                foreach (bool on in new[] { false, true, false })
                {
                    bool matched = false;
                    for (int frame = 0; frame < 60; ++frame)
                    {
                        renderer.Render(camera, source, scene.transform, 0, 0, false, default, default, default,
                            20, 0, prioritizeLocalDetail: !stability && on, stabilizeLod: stability && on);
                        camera.Render();
                        Color c = ReadCenter(target, pixel);
                        matched = on ? c.g > .95f && c.r < .01f : c.r > .95f && c.g < .01f;
                        if (matched) break;
                        yield return null;
                    }
                    Assert.IsTrue(matched, $"Stability test={stability}, option enabled={on}");
                    Assert.AreEqual(20, renderer.SubmittedCount);
                    Assert.AreEqual(20, renderer.ProxyCount);
                    Assert.IsFalse(renderer.OverBudget);
                    yield return null;
                }
            }
            finally
            {
                camera.targetTexture = null;
                Object.Destroy(camera.gameObject);
                Object.Destroy(scene);
                Object.Destroy(target);
                Object.Destroy(pixel);
                Object.Destroy(source);
                Object.Destroy(asset);
                Object.Destroy(input);
            }
        }

        [UnityTest]
        public IEnumerator PackedBatchesPreserveOrderAndPartialTails() => CheckBatches(true);

        [UnityTest]
        public IEnumerator FullBatchesPreserveOrderAndPartialTails() => CheckBatches(false);

        private static IEnumerator CheckBatches(bool packed)
        {
            if (!QuestSplatRenderer.IsSupported || SystemInfo.maxComputeBufferInputsVertex < 4 ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null || GraphicsSettings.currentRenderPipeline != null)
                Assert.Ignore("Requires four vertex buffer inputs and the built-in pipeline.");

            var camera = new GameObject("Batch camera").AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            var target = new RenderTexture(129, 129, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            camera.targetTexture = target;
            var pixel = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            var scene = new GameObject("Batch splats");
            var source = new Material(Shader.Find("SplatXR/SplatShader"));
            try
            {
                const int count = 257;
                var positions = new Vector3[count];
                var colors = new Vector3[count];
                var alpha = new float[count];
                var a = new Vector3[count];
                var b = new Vector3[count];
                for (int i = 0; i < count; ++i)
                {
                    positions[i] = Vector3.forward * (2f + .02f * i);
                    a[i] = new Vector3(.01f, 0, 0);
                    b[i] = new Vector3(.01f, 0, .01f);
                }

                // Five probes in descending order at slots 0, 127, 128, 255 and 256.
                // Page boundaries intentionally differ from the 128-quad mesh boundaries.
                colors[256] = colors[128] = Vector3.up;
                colors[129] = colors[1] = Vector3.forward;
                colors[0] = Vector3.right;
                alpha[256] = alpha[129] = alpha[128] = alpha[1] = alpha[0] = .5f;

                foreach (int capacity in new[] { 97, count })
                {
                    int stride = packed ? QuestPackedSplatData.Stride : 64;
                    using var renderer = new QuestSplatRenderer(source, count, packed, null, capacity * stride);
                    Assert.IsTrue(renderer.Prepare(default, positions, colors, alpha, a, b, 0));

                    IEnumerator CheckCount(int n, float red, float green, float blue)
                    {
                        Color c = default;
                        var min = new Vector3(-1, -1, 1.99f + (count - n) * .02f);
                        for (int f = 0; f < 60; ++f)
                        {
                            renderer.Render(camera, source, scene.transform, 0, 0, true,
                                min, new Vector3(1, 1, 10), default, 0, 0, trimEdges: true);
                            camera.Render();
                            c = ReadCenter(target, pixel);
                            if (renderer.SubmittedCount == n && Mathf.Abs(c.r - red) < .01f &&
                                Mathf.Abs(c.g - green) < .01f && Mathf.Abs(c.b - blue) < .01f) yield break;
                            yield return null;
                        }
                        Assert.Fail($"Unexpected blend at capacity {capacity}, requested {n}, " +
                            $"submitted {renderer.SubmittedCount}, color {c}");
                    }

                    yield return CheckCount(257, .5f, .15625f, .3125f);
                    yield return CheckCount(256, 0, .3125f, .625f);
                    yield return CheckCount(255, 0, .625f, .25f);
                    yield return CheckCount(257, .5f, .15625f, .3125f);
                    yield return null;
                }
            }
            finally
            {
                camera.targetTexture = null;
                Object.Destroy(camera.gameObject);
                Object.Destroy(scene);
                Object.Destroy(target);
                Object.Destroy(pixel);
                Object.Destroy(source);
            }
        }

        [UnityTest]
        public IEnumerator PagedPackedUploadPreservesDepthOrderAndReveal() => CheckPages(true);

        [UnityTest]
        public IEnumerator PagedFullUploadPreservesDepthOrderAndReveal() => CheckPages(false);

        private static IEnumerator CheckPages(bool packed)
        {
            if (!QuestSplatRenderer.IsSupported || SystemInfo.maxComputeBufferInputsVertex < 4 ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null || GraphicsSettings.currentRenderPipeline != null)
                Assert.Ignore("Requires four vertex buffer inputs and the built-in pipeline.");

            var camera = new GameObject("Paged splats camera").AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            var target = new RenderTexture(129, 129, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            camera.targetTexture = target;
            var pixel = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            var scene = new GameObject("Paged splats");
            var shader = Shader.Find("SplatXR/SplatShader");
            var source = new Material(shader);
            try
            {
                // Three overlapping splats at global indices 0, 2, 4. The
                // correct draw order is 2, 4, 0, independent of page size.
                var outside = new Vector3(200, 0, 2);
                var positions = new[] { Vector3.forward * 2, outside, Vector3.forward * 4, outside, Vector3.forward * 3 };
                var colors = new[] { Vector3.right, Vector3.one, Vector3.up, Vector3.one, Vector3.forward };
                var alpha = new[] { .5f, 1, .5f, 1, .5f };
                var a = new Vector3[5];
                var b = new Vector3[5];
                for (int i = 0; i < 5; ++i)
                {
                    a[i] = new Vector3(.01f, 0, 0);
                    b[i] = new Vector3(.01f, 0, .01f);
                }

                foreach (int capacity in new[] { 2, 3, 5 })
                {
                    source.shader = shader;
                    int stride = packed ? QuestPackedSplatData.Stride : 64;
                    using var renderer = new QuestSplatRenderer(source, 5, packed, null, capacity * stride + 1);
                    float budget = capacity == 2 ? .0001f : 0;
                    int steps = 1;
                    while (!renderer.Prepare(default, positions, colors, alpha, a, b, budget))
                    {
                        Assert.IsFalse(renderer.Ready);
                        Assert.AreEqual(0, renderer.SubmittedCount);
                        Assert.Less(++steps, 16);
                        yield return null;
                    }
                    if (budget == 0) Assert.AreEqual(1, steps);
                    Assert.IsTrue(renderer.Ready);

                    IEnumerator CheckColor(bool hidden)
                    {
                        Color c = default;
                        for (int f = 0; f < 60; ++f)
                        {
                            renderer.Render(camera, source, scene.transform, 0, 0, false, default, default, default,
                                0, 0, trimEdges: true);
                            camera.Render();
                            c = ReadCenter(target, pixel);
                            if (renderer.SubmittedCount == 3 && (hidden ? c.maxColorComponent < .01f :
                                Mathf.Abs(c.r - .5f) < .02f && Mathf.Abs(c.g - .125f) < .02f &&
                                Mathf.Abs(c.b - .25f) < .02f)) yield break;
                            yield return null;
                        }
                        Assert.Fail($"Unexpected blend at capacity {capacity}, hidden={hidden}: {c}");
                    }

                    yield return CheckColor(false);
                    source.shader = renderer.SplatShader = Shader.Find("SplatXR/SplatEffectRadialReveal");
                    source.SetFloat("_EffectActive", 1);
                    source.SetFloat("_EffectTime", 0);
                    yield return CheckColor(true);
                    source.SetFloat("_EffectTime", 1);
                    yield return CheckColor(false);
                    Assert.IsFalse(source.IsKeywordEnabled("SPLATXR_PAGED"));
                    yield return null;
                }
            }
            finally
            {
                camera.targetTexture = null;
                Object.Destroy(camera.gameObject);
                Object.Destroy(scene);
                Object.Destroy(target);
                Object.Destroy(pixel);
                Object.Destroy(source);
            }
        }

        [UnityTest]
        public IEnumerator DrawsSelectedIdAndRestoresMeshAfterSwitch() => CheckRenderer(false);

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator BinarySupportsCroppingAndLazyMeshFallback() => CheckRenderer(true);

        [UnityTest]
        public IEnumerator SlicedBinaryUploadCancelsAndRecoversWithoutDrawingPartialData()
        {
            if (!QuestSplatRenderer.IsSupported || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Requires instancing and vertex-stage structured buffers.");

            const int count = 16385;
            string path = $"Assets/SplatXR-{System.Guid.NewGuid():N}.bytes";
            var originalCamera = Camera.main;
            if (originalCamera != null) originalCamera.enabled = false;
            var camera = new GameObject("Sliced preparation camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            var scene = new GameObject("Sliced preparation test");
            var shader = Shader.Find("SplatXR/SplatShader");
            var source = new Material(shader);
            var replacement = new TextAsset(Header + Red + Red);
            var target = new RenderTexture(64, 64, 24);
            camera.targetTexture = target;
            try
            {
                var positions = new Vector3[count];
                var colors = new Vector3[count];
                var opacity = new float[count];
                var a = new Vector3[count];
                var b = new Vector3[count];
                for (int i = 0; i < count; ++i)
                {
                    positions[i] = new Vector3(i == count - 1 ? 0 : 200, 0, 2);
                    colors[i] = Vector3.right;
                    opacity[i] = 1;
                    a[i] = new Vector3(.01f, 0, 0);
                    b[i] = new Vector3(.01f, 0, .01f);
                }
                using (var stream = new System.IO.FileStream(path, System.IO.FileMode.CreateNew))
                    QuestSplatBinary.Write(stream, null, positions, colors, opacity, a, b);
                UnityEditor.AssetDatabase.ImportAsset(path, UnityEditor.ImportAssetOptions.ForceSynchronousImport);
                var input = UnityEditor.AssetDatabase.LoadAssetAtPath<TextAsset>(path);
                Assert.IsNotNull(input);
                scene.AddComponent<MeshRenderer>().sharedMaterial = source;
                var renderer = scene.AddComponent<BaseRendererSplatXR>();
                var filter = scene.GetComponent<MeshFilter>();
                renderer.splatFilePath = input;
                renderer.useQuestRenderer = true;
                renderer.questInitializationBudgetMs = .0001f;
                renderer.questSortInterval = 0;
                void CheckPartial()
                {
                    Assert.IsTrue(renderer.QuestInitializing);
                    Assert.IsFalse(renderer.QuestRendererActive);
                    Assert.IsFalse(renderer.QuestLodActive);
                    Assert.AreEqual(count, renderer.LoadedSplatCount);
                    Assert.AreEqual(0, renderer.QuestSubmittedCount);
                    Assert.AreEqual(0, renderer.QuestProxyCount);
                    Assert.AreEqual(0, filter.sharedMesh.vertexCount);
                }

                yield return WaitFor(() => renderer.QuestInitializing);
                CheckPartial();
                scene.SetActive(false);
                Assert.IsFalse(renderer.QuestInitializing);
                scene.SetActive(true);
                yield return WaitFor(() => renderer.QuestInitializing);
                CheckPartial();

                renderer.questPacked = true;
                yield return null;
                CheckPartial();
                source.shader = Shader.Find("SplatXR/SplatEffectRadialReveal");
                yield return null;
                CheckPartial();
                yield return WaitFor(() => renderer.QuestSubmittedCount == 1);
                Assert.IsFalse(renderer.QuestInitializing);
                Assert.IsTrue(renderer.QuestRendererActive);
                Assert.AreEqual(0, filter.sharedMesh.vertexCount);

                renderer.LoadFromCSV();
                yield return WaitFor(() => renderer.QuestInitializing);
                CheckPartial();
                renderer.splatFilePath = replacement;
                source.shader = shader;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 2);
                Assert.IsFalse(renderer.QuestInitializing);
                Assert.AreEqual(2, renderer.LoadedSplatCount);

                renderer.splatFilePath = input;
                yield return WaitFor(() => renderer.QuestInitializing);
                CheckPartial();
                renderer.questInitializationBudgetMs = 0;
                yield return null;
                Assert.IsTrue(renderer.QuestRendererActive);
                yield return WaitFor(() => renderer.QuestSubmittedCount == 1);

                // Change a previously uploaded record without changing the source size.
                renderer.questInitializationBudgetMs = .0001f;
                renderer.LoadFromCSV();
                yield return WaitFor(() => renderer.QuestInitializing);
                CheckPartial();
                positions[0] = 2 * Vector3.forward;
                using (var stream = new System.IO.FileStream(path, System.IO.FileMode.Truncate))
                    QuestSplatBinary.Write(stream, null, positions, colors, opacity, a, b);
                UnityEditor.AssetDatabase.ImportAsset(path,
                    UnityEditor.ImportAssetOptions.ForceSynchronousImport | UnityEditor.ImportAssetOptions.ForceUpdate);
                renderer.splatFilePath = UnityEditor.AssetDatabase.LoadAssetAtPath<TextAsset>(path);
                yield return WaitFor(() => renderer.QuestSubmittedCount > 0);
                Assert.AreEqual(2, renderer.QuestSubmittedCount);
            }
            finally
            {
                scene.SetActive(false);
                camera.enabled = false;
                camera.targetTexture = null;
                Object.Destroy(scene);
                Object.Destroy(camera.gameObject);
                Object.Destroy(target);
                Object.Destroy(source);
                Object.Destroy(replacement);
                if (originalCamera != null) originalCamera.enabled = true;
                UnityEditor.AssetDatabase.DeleteAsset(path);
            }
        }

        [UnityTest]
        public IEnumerator SlicedLodUsesTheCurrentPoseAndCanBeDisabledDuringBoundsWork()
        {
            if (!QuestSplatRenderer.IsSupported || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Requires instancing and vertex-stage structured buffers.");

            string path = $"Assets/SplatXR-{System.Guid.NewGuid():N}.bytes";
            var originalCamera = Camera.main;
            if (originalCamera != null) originalCamera.enabled = false;
            var camera = new GameObject("Sliced LoD camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.fieldOfView = 90;
            var scene = new GameObject("Sliced LoD test");
            var source = new Material(Shader.Find("SplatXR/SplatShader"));
            var asset = ScriptableObject.CreateInstance<QuestLodAsset>();
            var target = new RenderTexture(64, 64, 24);
            camera.targetTexture = target;
            try
            {
                var input = CreateBinary(path);
                var proxy = new QuestSplatData(Vector3.forward * 2f, Vector3.right, 1f,
                    new Vector3(.01f, 0, 0), new Vector3(.01f, 0, .01f));
                asset.Initialize(input, new QuestLodTree(new[] { 0, 1 },
                    new[] { new QuestLodCell(0, 2, 0) }, new[] { proxy, proxy, proxy }));
                scene.AddComponent<MeshRenderer>().sharedMaterial = source;
                var renderer = scene.AddComponent<BaseRendererSplatXR>();
                renderer.splatFilePath = input;
                renderer.useQuestRenderer = renderer.questRequireBuffered = true;
                renderer.questInitializationBudgetMs = 1000;
                renderer.questLod = asset;
                renderer.questSortInterval = 30;
                yield return WaitFor(() => renderer.QuestInitializing);
                Assert.IsFalse(renderer.QuestRendererActive);
                renderer.enabled = false;
                Assert.IsFalse(renderer.QuestInitializing);
                Assert.AreEqual(0, renderer.QuestSubmittedCount);

                renderer.enabled = true;
                yield return WaitFor(() => renderer.QuestInitializing);
                Assert.AreEqual(0, renderer.QuestSubmittedCount);
                // Both originals are visible in the new pose, only one in the old pose.
                camera.transform.position = 300 * Vector3.back;
                renderer.questInitializationBudgetMs = 0;
                yield return WaitFor(() => renderer.QuestSubmittedCount > 0);
                Assert.AreEqual(2, renderer.QuestSubmittedCount);
                Assert.IsTrue(renderer.QuestLodActive);
                Assert.IsFalse(renderer.QuestInitializing);
            }
            finally
            {
                scene.SetActive(false);
                camera.enabled = false;
                camera.targetTexture = null;
                Object.Destroy(scene);
                Object.Destroy(camera.gameObject);
                Object.Destroy(target);
                Object.Destroy(source);
                Object.Destroy(asset);
                if (originalCamera != null) originalCamera.enabled = true;
                UnityEditor.AssetDatabase.DeleteAsset(path);
            }
        }

        private static TextAsset CreateBinary(string path)
        {
            using (var stream = new System.IO.FileStream(path, System.IO.FileMode.CreateNew))
            using (var writer = new System.IO.BinaryWriter(stream))
            {
                writer.Write(System.Text.Encoding.ASCII.GetBytes("SXRQBIN\0"));
                writer.Write(1);
                writer.Write(2);
                writer.Write(new byte[32]);
                foreach (float value in new float[] {
                    200, 0, 2, 0, 0, 2, // positions
                    0, 1, 0, 1, 0, 0,   // colors
                    1, 1,               // opacity
                    0.01f, 0, 0, 0.01f, 0, 0,
                    0.01f, 0, 0.01f, 0.01f, 0, 0.01f })
                    writer.Write(value);
            }
            UnityEditor.AssetDatabase.ImportAsset(path, UnityEditor.ImportAssetOptions.ForceSynchronousImport);
            return UnityEditor.AssetDatabase.LoadAssetAtPath<TextAsset>(path);
        }
#endif

        private static IEnumerator CheckRenderer(bool binary)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null ||
                !SystemInfo.supportsInstancing || SystemInfo.graphicsShaderLevel < 45 ||
                SystemInfo.maxComputeBufferInputsVertex < 2)
                Assert.Ignore("Requires instancing and vertex-stage structured buffers.");

            var shader = Shader.Find("SplatXR/SplatShader");
            Assert.IsNotNull(shader);
            var source = new Material(shader);
            var originalCamera = Camera.main;
            if (originalCamera != null) originalCamera.enabled = false;
            var camera = new GameObject("Quest test camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            var target = new RenderTexture(128, 128, 24);
            camera.targetTexture = target;
            var pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            var scene = new GameObject("Quest test scene");
            TextAsset input = null;
            string path = $"Assets/SplatXR-{System.Guid.NewGuid():N}.bytes";
            // The slightly farther green splat ties with red in standard mode.
            const string green = "0,0,2.0005,1,0,1,0,0.01,0,0,0.01,0,0.01\n";
            var replacement = new TextAsset(Header + Red + green);
            var tighter = new TextAsset(Header + Red + green.Replace("2.0005", "2.0001"));
            try
            {
#if UNITY_EDITOR
                if (binary) input = CreateBinary(path);
#endif
                if (!binary) input = new TextAsset(Header + Outside + Red);
                Assert.IsNotNull(input);
                scene.AddComponent<MeshRenderer>().sharedMaterial = source;
                var renderer = scene.AddComponent<BaseRendererSplatXR>();
                renderer.splatFilePath = input;
                renderer.useQuestRenderer = true;
                renderer.questSortInterval = 0;
                var filter = scene.GetComponent<MeshFilter>();
                yield return WaitFor(() => renderer.QuestSubmittedCount == 1);
                Assert.IsTrue(renderer.QuestRendererActive);
                Assert.AreEqual(0, filter.sharedMesh.vertexCount);
                Assert.IsFalse(source.IsKeywordEnabled("SPLATXR_BUFFERED"));
                // Allow the editor to compile the active variant and render a full frame.
                for (int i = 0; i < 30; ++i)
                {
                    yield return null;
                    if (GraphicsSettings.currentRenderPipeline == null) camera.Render();
                    if (ReadCenter(target, pixel).r > 0.6f) break;
                }
                Color center = ReadCenter(target, pixel);
                Assert.Greater(center.r, 0.6f, $"Unexpected center pixel {center}");
                Assert.Less(center.g + center.b, 0.1f);

                renderer.questPacked = true;
                yield return null;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 1);
                for (int i = 0; i < 30; ++i)
                {
                    yield return null;
                    if (GraphicsSettings.currentRenderPipeline == null) camera.Render();
                    if (ReadCenter(target, pixel).r > 0.6f) break;
                }
                Color packed = ReadCenter(target, pixel);
                Assert.AreEqual(center.r, packed.r, 0.02f);
                Assert.Less(packed.g + packed.b, 0.1f);
                Assert.IsFalse(source.IsKeywordEnabled("SPLATXR_PACKED"));

                renderer.SetCropBounds(Vector3.zero, Vector3.one);
                renderer.SetCroppingEnabled(true);
                yield return WaitFor(() => renderer.QuestSubmittedCount == 0);
                Assert.AreEqual(0, renderer.GetVisibleSplatCount());
                Assert.AreEqual(2, renderer.LoadedSplatCount);
                yield return null;
                if (GraphicsSettings.currentRenderPipeline == null) camera.Render();
                Assert.Less(ReadCenter(target, pixel).r, 0.1f);

                renderer.SetCroppingEnabled(false);
                if (binary)
                {
                    renderer.useQuestRenderer = false;
                    yield return WaitFor(() => filter.sharedMesh.vertexCount == 8);
                    renderer.useQuestRenderer = true;
                    yield return WaitFor(() => renderer.QuestSubmittedCount == 1);
                    Assert.AreEqual(0, filter.sharedMesh.vertexCount);
                }
#if UNITY_EDITOR
                // An unsupported effect must fall back while selected and recover
                // without a reload or a manual toggle, including on binary assets.
                var originalShader = source.shader;
                var unsupported = Shader.Find("SplatXR/SplatEffectGenie");
                Assert.IsNotNull(unsupported);
                renderer.questRequireBuffered = true;
                LogAssert.Expect(LogType.Warning,
                    "Quest renderer does not support SplatXR/SplatEffectGenie. Mesh fallback disabled.");
                source.shader = unsupported;
                yield return WaitFor(() => !renderer.QuestRendererActive);
                yield return null;
                Assert.AreEqual(0, filter.sharedMesh.vertexCount);
                Assert.AreEqual(2, renderer.LoadedSplatCount);
                source.shader = originalShader;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 1);
                renderer.questRequireBuffered = false;
                // A temporary unsupported shader starts a legacy sort. Switching back on
                // the next Update must not wait for, or upload, a complete fallback mesh.
                renderer.sortingRate = 60f;
                LogAssert.Expect(LogType.Warning,
                    "Quest renderer does not support SplatXR/SplatEffectGenie. Using mesh renderer.");
                source.shader = unsupported;
                yield return null;
                Assert.IsFalse(renderer.QuestRendererActive);
                Assert.AreEqual(0, filter.sharedMesh.vertexCount);
                source.shader = originalShader;
                yield return null;
                Assert.IsTrue(renderer.QuestRendererActive);
                Assert.AreEqual(0, filter.sharedMesh.vertexCount);
                yield return WaitFor(() => renderer.QuestSubmittedCount == 1);

                LogAssert.Expect(LogType.Warning,
                    "Quest renderer does not support SplatXR/SplatEffectGenie. Using mesh renderer.");
                source.shader = unsupported;
                yield return WaitFor(() => filter.sharedMesh.vertexCount == 8);
                Assert.IsFalse(renderer.QuestRendererActive);
                // Hiding the mesh under the strict policy must allow a fresh fallback
                // when the policy changes, even with a very long sort interval.
                renderer.questRequireBuffered = true;
                yield return null;
                Assert.AreEqual(0, filter.sharedMesh.vertexCount);
                renderer.questRequireBuffered = false;
                yield return WaitFor(() => filter.sharedMesh.vertexCount == 8);
                renderer.sortingRate = 1f;
                source.shader = originalShader;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 1);
                Assert.AreEqual(0, filter.sharedMesh.vertexCount);
                Assert.IsTrue(renderer.QuestRendererActive);
#endif

                renderer.splatFilePath = replacement;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 2);
                // Change only the sort policy. At a fixed pose a new list must
                // still be selected, uploaded and drawn, in both directions.
                IEnumerator CheckOverlap(bool nearRed, bool twoPass = false)
                {
                    renderer.questPreciseRoomSort = twoPass || nearRed;
                    renderer.questRefineRoomSort = twoPass && nearRed;
                    for (int i = 0; i < 30; ++i)
                    {
                        yield return null;
                        Assert.AreEqual(2, renderer.QuestSubmittedCount);
                        if (GraphicsSettings.currentRenderPipeline == null) camera.Render();
                        Color sample = ReadCenter(target, pixel);
                        if (nearRed ? sample.r > 0.6f && sample.g < 0.3f :
                            sample.g > 0.6f && sample.r < 0.3f) yield break;
                    }
                    Assert.Fail($"Unexpected overlap for precise sort {nearRed}: {ReadCenter(target, pixel)}");
                }
                Assert.IsFalse(renderer.questPreciseRoomSort);
                Assert.IsFalse(renderer.questRefineRoomSort);
                yield return CheckOverlap(false);
                yield return CheckOverlap(true);
                yield return CheckOverlap(false);
                // Only the two-pass order resolves this closer pair. Keep the
                // camera and the first room switch still while toggling it.
                renderer.splatFilePath = tighter;
                renderer.questPreciseRoomSort = true;
                yield return null;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 2);
                yield return CheckOverlap(false, true);
                yield return CheckOverlap(true, true);
                yield return CheckOverlap(false, true);
                camera.transform.rotation = Quaternion.Euler(0, 180, 0);
                yield return WaitFor(() => renderer.QuestSubmittedCount == 0);
                camera.transform.rotation = Quaternion.identity;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 2);

                Assert.IsFalse(renderer.questRequireBuffered);
                renderer.questRequireBuffered = true;
                camera.cullingMask = 0;
                yield return WaitFor(() => !renderer.QuestRendererActive);
                yield return null;
                Assert.AreEqual(0, filter.sharedMesh.vertexCount);
                Assert.AreEqual(2, renderer.LoadedSplatCount);
                camera.cullingMask = -1;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 2);
                renderer.questRequireBuffered = false;

                // Layer exclusion can occur when another camera owns the splat.
                camera.cullingMask = 0;
                yield return WaitFor(() => filter.sharedMesh.vertexCount == 8);
                Assert.IsFalse(renderer.QuestRendererActive);
                camera.cullingMask = -1;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 2);
                Assert.AreEqual(0, filter.sharedMesh.vertexCount);

                renderer.enabled = false;
                Assert.IsFalse(renderer.QuestRendererActive);
                renderer.useQuestRenderer = false;
                renderer.enabled = true;
                yield return WaitFor(() => filter.sharedMesh.vertexCount == 8);
                Assert.IsFalse(renderer.QuestRendererActive);
            }
            finally
            {
                camera.targetTexture = null;
                if (originalCamera != null) originalCamera.enabled = true;
                Object.Destroy(scene);
                Object.Destroy(camera.gameObject);
                Object.Destroy(target);
                Object.Destroy(pixel);
                Object.Destroy(source);
                if (!binary) Object.Destroy(input);
#if UNITY_EDITOR
                if (binary) UnityEditor.AssetDatabase.DeleteAsset(path);
#endif
                Object.Destroy(replacement);
                Object.Destroy(tighter);
            }
        }

        [UnityTest]
        public IEnumerator RadialRevealKeepsSelectionAndAnimates() => CheckReveal(false);

        [UnityTest]
        public IEnumerator PackedTrimmedRadialRevealKeepsSelectionAndAnimates() => CheckReveal(true);

        private static IEnumerator CheckReveal(bool packed)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null ||
                !SystemInfo.supportsInstancing || SystemInfo.graphicsShaderLevel < 45 ||
                SystemInfo.maxComputeBufferInputsVertex < 2 ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) ||
                !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
                Assert.Ignore("Requires instanced draws and floating point readback.");

            var standard = Shader.Find("SplatXR/SplatShader");
            var radial = Shader.Find("SplatXR/SplatEffectRadialReveal");
            Assert.IsNotNull(standard);
#if !UNITY_EDITOR
            if (radial == null) Assert.Ignore("Include the Radial Reveal shader in the test player.");
#endif
            Assert.IsNotNull(radial);
            var originalCamera = Camera.main;
            if (originalCamera) originalCamera.enabled = false;
            var camera = new GameObject("Reveal camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.backgroundColor = Color.black;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.fieldOfView = 60;
            // Put a pixel exactly at the center, with a second sample four pixels away.
            var target = new RenderTexture(129, 129, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            camera.targetTexture = target;
            var pixels = new Texture2D(11, 1, TextureFormat.RGBAFloat, false, true);
            var scene = new GameObject("Reveal scene");
            var input = new TextAsset(Header + Red);
            var source = new Material(standard);
            try
            {
                scene.transform.position = Vector3.forward;
                source.SetFloat("_ScaleFactor", 2f);
                source.SetFloat("_Transparency", 0.8f);
                var meshRenderer = scene.AddComponent<MeshRenderer>();
                meshRenderer.sharedMaterial = source;
                var renderer = scene.AddComponent<BaseRendererSplatXR>();
                renderer.splatFilePath = input;
                renderer.useQuestRenderer = true;
                renderer.questPacked = packed;
                renderer.questTrimEdges = packed;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 1);

                IEnumerator CheckFrame(float center, float shoulder, float tail = -1f, bool immediate = false)
                {
                    int attempts = immediate && GraphicsSettings.currentRenderPipeline == null ? 1 : 30;
                    for (int i = 0; i < attempts; ++i)
                    {
                        yield return null;
                        // Recreating the renderer would lose the submitted order for at least one frame.
                        Assert.IsTrue(renderer.QuestRendererActive);
                        Assert.AreEqual(1, renderer.QuestSubmittedCount);
                        Assert.AreEqual(0, scene.GetComponent<MeshFilter>().sharedMesh.vertexCount);
                        if (GraphicsSettings.currentRenderPipeline == null) camera.Render();
                        var previous = RenderTexture.active;
                        try
                        {
                            RenderTexture.active = target;
                            pixels.ReadPixels(new Rect(64, 64, 11, 1), 0, 0);
                        }
                        finally { RenderTexture.active = previous; }
                        Color sample = pixels.GetPixel(0, 0);
                        if (Mathf.Abs(sample.r - center) < 0.01f && sample.g + sample.b < 0.01f &&
                            Mathf.Abs(pixels.GetPixel(4, 0).r - shoulder) < 0.015f &&
                            (tail < 0 || Mathf.Abs(pixels.GetPixel(10, 0).r - tail) < 0.006f)) yield break;
                    }
                    Assert.Fail($"Expected red {center} / {shoulder} / {tail}, got " +
                        $"{pixels.GetPixel(0, 0)} / {pixels.GetPixel(4, 0)} / {pixels.GetPixel(10, 0)}");
                }

                // At world Z = 1 + 2 * 2, the projected variance is about 20.3 px².
                // Halfway through the reveal it drops to 6.34 px² (0.55 scale plus blur).
                yield return CheckFrame(0.8f, 0.54f);
                source.shader = radial;
                var effect = scene.AddComponent<SplatEffectsBuildingBlock>();
                effect.effectMaterial = source;
                effect.timeMultiplier = 0;
                effect.StartEffect();
                effect.SetTime(1);
                yield return CheckFrame(0.8f, 0.54f);
                effect.SetTime(0.25f);
                yield return CheckFrame(0, 0, immediate: true);
                effect.SetTime(0.5f);
                yield return CheckFrame(0.4f, 0.113f, immediate: true);
                effect.StopEffect();
                yield return CheckFrame(0.8f, 0.54f, immediate: true);
                // Changing only the crop must affect the outer sample of a dense splat.
                source.SetFloat("_Transparency", 1f);
                yield return CheckFrame(1f, 0.674f, 0.085f);
                renderer.questBackdropStart = 1f;
                yield return CheckFrame(1f, 0.674f, packed ? 0f : 0.085f);
                effect.enabled = false;
                Assert.IsFalse(source.IsKeywordEnabled("SPLATXR_BUFFERED"));
                Assert.IsFalse(source.IsKeywordEnabled("SPLATXR_PACKED"));
                Assert.IsFalse(source.IsKeywordEnabled("SPLATXR_TRIM"));
                source.shader = standard;
                source.SetFloat("_Transparency", 0.5f);
                yield return CheckFrame(0.5f, 0.337f);
            }
            finally
            {
                camera.targetTexture = null;
                if (originalCamera) originalCamera.enabled = true;
                Object.Destroy(scene);
                Object.Destroy(camera.gameObject);
                Object.Destroy(target);
                Object.Destroy(pixels);
                Object.Destroy(source);
                Object.Destroy(input);
            }
        }

        [UnityTest]
        public IEnumerator RainSelectsOffscreenCentersAndRestoresRestPose() => CheckRain(false);

        [UnityTest]
        public IEnumerator PackedRainSelectsOffscreenCentersAndRestoresRestPose() => CheckRain(true);

        private static IEnumerator CheckRain(bool packed)
        {
            if (!QuestSplatRenderer.IsSupported || GraphicsSettings.currentRenderPipeline != null ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) ||
                !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
                Assert.Ignore("Requires instanced draws and floating point readback in the built-in pipeline.");

            var rain = Shader.Find("SplatXR/SplatEffectDigitalRain");
#if !UNITY_EDITOR
            if (rain == null) Assert.Ignore("Include Digital Rain in the test player.");
#endif
            Assert.IsNotNull(rain);
            var main = Camera.main;
            if (main) main.enabled = false;
            var camera = new GameObject("Rain camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.backgroundColor = Color.black;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.fieldOfView = 60;
            var target = new RenderTexture(129, 129, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            camera.targetTexture = target;
            var pixel = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            var scene = new GameObject("Rain scene");
            var input = new TextAsset(Header + Red);
            var source = new Material(rain);
            try
            {
                scene.AddComponent<MeshRenderer>().sharedMaterial = source;
                var renderer = scene.AddComponent<BaseRendererSplatXR>();
                renderer.splatFilePath = input;
                renderer.useQuestRenderer = renderer.questRequireBuffered = true;
                renderer.questPacked = packed;
                renderer.questTrimEdges = true;
                renderer.questSortInterval = renderer.questFrustumPadding = 0f;
                source.SetFloat("_RainStagger", 0);
                source.SetFloat("_FlickerSpeed", 0);
                source.SetColor("_GreenColor", Color.green);
                source.SetVector("_RainDirection", Vector4.zero);
                var effect = scene.AddComponent<SplatEffectsBuildingBlock>();
                effect.effectMaterial = source;
                effect.timeMultiplier = 0;

                IEnumerator CheckPixel(bool green)
                {
                    Color c = default;
                    for (int i = 0; i < 60; ++i)
                    {
                        yield return null;
                        camera.Render();
                        c = ReadCenter(target, pixel);
                        Assert.AreEqual(0, scene.GetComponent<MeshFilter>().sharedMesh.vertexCount);
                        if (renderer.QuestSubmittedCount == 1 && (green
                            ? c.g > .3f && c.r + c.b < .01f
                            : c.r > .95f && c.g + c.b < .01f)) yield break;
                    }
                    Assert.Fail($"Unexpected rain color {c}, expected green={green}");
                }

                yield return CheckPixel(false);
                // The old order still contains a visible splat on the first update.
                // Rain at t=0 must never flash the completed model for one frame.
                effect.SetTime(0f);
                effect.StartEffect();
                yield return null;
                camera.Render();
                Assert.Greater(source.GetFloat("_EffectActive"), .5f);
                Assert.Less(ReadCenter(target, pixel).maxColorComponent, .01f, "Rain start showed the rest pose");
                Assert.AreEqual(0, renderer.QuestSubmittedCount);
                effect.StopEffect();
                yield return CheckPixel(false);
                // At the halfway point the center rises by 2.5 world units.
                // Its rest position is well below the bottom plane of both guards.
                scene.transform.position = new Vector3(0, -2.5f, 0);
                yield return WaitFor(() => renderer.QuestSubmittedCount == 0);
                renderer.questSortInterval = 30;
                effect.SetTime(.35f);
                effect.StartEffect();
                yield return CheckPixel(true);
                effect.SetTime(0f);
                yield return null;
                camera.Render();
                Assert.AreEqual(0, renderer.QuestSubmittedCount);
                Assert.Less(ReadCenter(target, pixel).maxColorComponent, .01f);
                effect.SetTime(.35f);
                yield return CheckPixel(true);
                source.SetVector("_RainDirection", Vector3.left);
                yield return WaitFor(() => renderer.QuestSubmittedCount == 0);
                source.SetFloat("_RainHeight", -5);
                source.SetVector("_RainDirection", Vector3.up);
                yield return CheckPixel(true);
                effect.SetTime(1);
                yield return WaitFor(() => renderer.QuestSubmittedCount == 0);
                effect.SetTime(.35f);
                yield return CheckPixel(true);
                effect.StopEffect();
                yield return WaitFor(() => renderer.QuestSubmittedCount == 0);
                renderer.questSortInterval = 0;
                scene.transform.position = Vector3.zero;
                yield return CheckPixel(false);
                effect.enabled = false;
                source.shader = Shader.Find("SplatXR/SplatShader");
                yield return CheckPixel(false);
                Assert.IsFalse(source.IsKeywordEnabled("SPLATXR_BUFFERED"));
            }
            finally
            {
                camera.targetTexture = null;
                if (main) main.enabled = true;
                Object.Destroy(scene);
                Object.Destroy(camera.gameObject);
                Object.Destroy(target);
                Object.Destroy(pixel);
                Object.Destroy(source);
                Object.Destroy(input);
            }
        }

        [UnityTest]
        public IEnumerator PulseFollowsOriginalPhaseAndFade() => CheckPulse(false);

        [UnityTest]
        public IEnumerator PackedPulseFollowsOriginalPhaseAndFade() => CheckPulse(true);

        private static IEnumerator CheckPulse(bool packed)
        {
            if (!QuestSplatRenderer.IsSupported || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null ||
                GraphicsSettings.currentRenderPipeline != null ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) ||
                !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
                Assert.Ignore("Requires the built-in pipeline and floating point readback.");
            var shader = Shader.Find("SplatXR/SplatEffectPulse");
#if !UNITY_EDITOR
            if (shader == null) Assert.Ignore("Include Pulse in the test player.");
#endif
            Assert.IsTrue(QuestSplatRenderer.SupportsShader(shader));
            var scene = new GameObject("Pulse source");
            var source = new Material(shader);
            var camera = new GameObject("Pulse camera").AddComponent<Camera>();
            camera.enabled = false;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.fieldOfView = 60;
            var target = new RenderTexture(129, 129, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            camera.targetTexture = target;
            var pixels = new Texture2D(7, 1, TextureFormat.RGBAFloat, false, true);
            try
            {
                var effect = scene.AddComponent<SplatEffectsBuildingBlock>();
                effect.effectMaterial = source;
                effect.timeMultiplier = 0;
                source.SetFloat("_ScaleFactor", .5f);
                source.SetFloat("_InflationIntensity", 2f);
                using var renderer = new QuestSplatRenderer(source, 1, packed, null);
                Assert.IsTrue(renderer.Prepare(default, new[] { Vector3.forward * 2f }, new[] { Vector3.right },
                    new[] { 1f }, new[] { new Vector3(.01f, 0, 0) }, new[] { new Vector3(.01f, 0, .01f) }, 0));

                IEnumerator CheckRow(float peak, float wave)
                {
                    float focal = 64.5f / Mathf.Tan(30f * Mathf.Deg2Rad);
                    float sigma = focal * .05f * (1f + .3f * wave) / (1f + .1f * wave);
                    // For a diagonal, isotropic splat the shader adds the .3 floor
                    // and subtracts sqrt(.1) from the horizontal eigenvalue.
                    float variance = sigma * sigma + .3f - Mathf.Sqrt(.1f);
                    float tail = peak * Mathf.Exp(-18f / variance);
                    for (int i = 0; i < 60; ++i)
                    {
                        yield return null;
                        renderer.Render(camera, source, scene.transform, 30f, 0f, false, default, default, default,
                            0, 0f, trimEdges: true);
                        if (renderer.SubmittedCount != 1) continue;
                        camera.Render();
                        var previous = RenderTexture.active;
                        try
                        {
                            RenderTexture.active = target;
                            pixels.ReadPixels(new Rect(64, 64, 7, 1), 0, 0);
                        }
                        finally { RenderTexture.active = previous; }
                        if (Mathf.Abs(pixels.GetPixel(0, 0).r - peak) < .012f &&
                            Mathf.Abs(pixels.GetPixel(6, 0).r - tail) < .015f) yield break;
                    }
                    Assert.Fail($"Pulse expected {peak}/{tail}, got {pixels.GetPixel(0, 0)} / {pixels.GetPixel(6, 0)}");
                }

                effect.SetTime(.25f);
                yield return CheckRow(1f, 0f);
                effect.StartEffect();
                source.SetFloat("_Transparency", .5f);
                yield return CheckRow(.55f, 2f);
                effect.SetTime(.75f);
                yield return CheckRow(.55f, -2f);
                effect.StopEffect();
                yield return CheckRow(.5f, 0f);
                Assert.AreEqual(.75f, effect.EffectTime);
                effect.StartEffect();
                effect.SetTime(1f);
                yield return CheckRow(.45f, 0f);
                source.SetFloat("_InflationIntensity", 0f);
                effect.SetTime(.25f);
                yield return CheckRow(.45f, 0f);
                source.SetFloat("_Transparency", 0f);
                yield return CheckRow(0f, 0f);
                Assert.IsFalse(source.IsKeywordEnabled("SPLATXR_BUFFERED"));
            }
            finally
            {
                camera.targetTexture = null;
                Object.Destroy(scene);
                Object.Destroy(camera.gameObject);
                Object.Destroy(target);
                Object.Destroy(pixels);
                Object.Destroy(source);
            }
        }

        [UnityTest]
        public IEnumerator GrowAndDisintegrateKeepBufferedData() => CheckEffects(false);

        [UnityTest]
        public IEnumerator PackedGrowAndDisintegrateKeepBufferedData() => CheckEffects(true);

        private static IEnumerator CheckEffects(bool packed)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null ||
                !SystemInfo.supportsInstancing || SystemInfo.graphicsShaderLevel < 45 ||
                SystemInfo.maxComputeBufferInputsVertex < 2 ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) ||
                !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
                Assert.Ignore("Requires instanced draws and floating point readback.");

            var grow = Shader.Find("SplatXR/SplatEffectGrow");
            var disintegrate = Shader.Find("SplatXR/SplatEffectDisintegrate");
#if !UNITY_EDITOR
            if (!grow || !disintegrate) Assert.Ignore("Include Grow and Disintegrate in the test player.");
#endif
            Assert.IsNotNull(grow);
            Assert.IsNotNull(disintegrate);
            var originalCamera = Camera.main;
            if (originalCamera) originalCamera.enabled = false;
            var camera = new GameObject("Effect camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.backgroundColor = Color.black;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.fieldOfView = 60;
            var target = new RenderTexture(129, 129, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            camera.targetTexture = target;
            var pixels = new Texture2D(11, 1, TextureFormat.RGBAFloat, false, true);
            var scene = new GameObject("Effect scene");
            var input = new TextAsset(Header + Red);
            var source = new Material(Shader.Find("SplatXR/SplatShader"));
            try
            {
                scene.AddComponent<MeshRenderer>().sharedMaterial = source;
                var renderer = scene.AddComponent<BaseRendererSplatXR>();
                renderer.splatFilePath = input;
                renderer.useQuestRenderer = renderer.questRequireBuffered = true;
                renderer.questPacked = packed;
                renderer.questTrimEdges = true;
                renderer.questSortInterval = renderer.questFrustumPadding = 0f;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 1);

                IEnumerator CheckRow(int x, int y, float red, float green = 0, bool glow = false)
                {
                    for (int i = 0; i < 30; ++i)
                    {
                        yield return null;
                        Assert.IsTrue(renderer.QuestRendererActive);
                        Assert.AreEqual(0, scene.GetComponent<MeshFilter>().sharedMesh.vertexCount);
                        Assert.AreEqual(1, renderer.QuestSubmittedCount);
                        if (GraphicsSettings.currentRenderPipeline == null) camera.Render();
                        var previous = RenderTexture.active;
                        try
                        {
                            RenderTexture.active = target;
                            pixels.ReadPixels(new Rect(x, y, 11, 1), 0, 0);
                        }
                        finally { RenderTexture.active = previous; }
                        Color sample = pixels.GetPixel(0, 0);
                        if (Mathf.Abs(sample.r - red) < 0.02f && Mathf.Abs(sample.g - green) < 0.02f &&
                            sample.b < 0.01f && (!glow || (Mathf.Abs(pixels.GetPixel(8, 0).r - red) < 0.02f &&
                            pixels.GetPixel(10, 0).r < 0.01f))) yield break;
                    }
                    Assert.Fail($"Unexpected effect at ({x}, {y}): {pixels.GetPixel(0, 0)} / " +
                        $"{pixels.GetPixel(8, 0)} / {pixels.GetPixel(10, 0)}");
                }

                yield return CheckRow(64, 64, 1);
                source.shader = grow;
                source.SetFloat("_GlowIntensity", 1f);
                source.SetColor("_GlowColor", Color.green);
                var effect = scene.AddComponent<SplatEffectsBuildingBlock>();
                effect.effectMaterial = source;
                effect.timeMultiplier = 0;
                effect.StartEffect();
                effect.SetTime(0);
                yield return CheckRow(64, 64, 0);
                // At t=.625 the glow adds .356 alpha across a disc of radius 8.82 px.
                // With zero transparency none of these pixels can come from the Gaussian.
                source.SetFloat("_Transparency", 0);
                effect.SetTime(.625f);
                yield return CheckRow(64, 64, .356f, .253f, true);
                source.SetFloat("_GrowHeight", 0);
                yield return CheckRow(64, 64, .356f, .253f, true);
                source.SetFloat("_GrowHeight", 5);
                source.SetFloat("_Transparency", 1);
                effect.SetTime(1);
                yield return CheckRow(64, 64, 1);
                effect.StopEffect();
                effect.SetTime(0);
                source.shader = disintegrate;
                yield return CheckRow(64, 64, 1);

                // Rest center at the world origin (the displacement hash is exactly zero).
                // Rest Y = .331 above the eye. The 1.15x guard reaches .242 plus
                // a .049 radius, so the center is excluded. At t=.5 it moves to
                // (-.10, -.25, -.34) and re-enters at (27,94) with half opacity.
                source.SetFloat("_ScaleFactor", .1f);
                scene.transform.position = new Vector3(0, 0, -.2f);
                camera.transform.position = new Vector3(0, -.331f, -2f);
                camera.fieldOfView = 12;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 0);
                renderer.questSortInterval = 30;
                effect.SetTime(.5f);
                effect.StartEffect();
                yield return WaitFor(() => renderer.QuestSubmittedCount == 1);
                yield return CheckRow(27, 94, .499f);
                effect.StopEffect();
                yield return CheckRow(27, 94, .499f);
                effect.SetLoop(true);
                effect.SetTime(1);
                effect.StartEffect();
                yield return CheckRow(27, 94, 0);
                Assert.AreEqual(0f, effect.EffectTime);
                effect.StopEffect();
                yield return WaitFor(() => renderer.QuestSubmittedCount == 0);
                Assert.IsFalse(source.IsKeywordEnabled("SPLATXR_BUFFERED"));
                Assert.AreEqual(0, scene.GetComponent<MeshFilter>().sharedMesh.vertexCount);
            }
            finally
            {
                camera.targetTexture = null;
                if (originalCamera) originalCamera.enabled = true;
                Object.Destroy(scene);
                Object.Destroy(camera.gameObject);
                Object.Destroy(target);
                Object.Destroy(pixels);
                Object.Destroy(source);
                Object.Destroy(input);
            }
        }

        [UnityTest]
        public IEnumerator DenseProxiesKeepThePeakAndFade() => CheckDenseProxies(false);

        [UnityTest]
        public IEnumerator PackedDenseProxiesKeepThePeakAndFade() => CheckDenseProxies(true);

        private static IEnumerator CheckDenseProxies(bool packed)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null ||
                !SystemInfo.supportsInstancing || SystemInfo.graphicsShaderLevel < 45 ||
                SystemInfo.maxComputeBufferInputsVertex < 2 ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) ||
                !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
                Assert.Ignore("Requires instanced draws and floating point readback.");

            var originalCamera = Camera.main;
            if (originalCamera) originalCamera.enabled = false;
            var camera = new GameObject("Proxy camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.backgroundColor = Color.black;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.fieldOfView = 60;
            var target = new RenderTexture(129, 129, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            camera.targetTexture = target;
            var pixels = new Texture2D(15, 1, TextureFormat.RGBAFloat, false, true);
            var scene = new GameObject("Proxy scene");
            var input = new TextAsset(Header + Red + Red + Red + Red);
            var source = new Material(Shader.Find("SplatXR/SplatShader"));
            var asset = ScriptableObject.CreateInstance<QuestLodAsset>();
            var stale = ScriptableObject.CreateInstance<QuestLodAsset>();
            try
            {
                var proxy = new QuestSplatData(Vector3.forward * 2f, Vector3.right, 1f,
                    new Vector3(0.01f, 0, 0), new Vector3(0.01f, 0, 0.01f));
                asset.Initialize(input, new QuestLodTree(new[] { 0, 1, 2, 3 },
                    new[] { new QuestLodCell(0, 4, 0) }, new[] { proxy, proxy, proxy }));
                scene.AddComponent<MeshRenderer>().sharedMaterial = source;
                var renderer = scene.AddComponent<BaseRendererSplatXR>();
                renderer.splatFilePath = input;
                renderer.useQuestRenderer = true;
                renderer.questPacked = packed;
                renderer.questLod = asset;
                renderer.questSplatBudget = 1;
                renderer.questSortInterval = 0;
                Assert.IsFalse(renderer.questDenseProxies);
                yield return WaitFor(() => renderer.QuestProxyCount == 1);

                IEnumerator Check(float peak, float shoulder, int count = 1, float tail = -1f)
                {
                    for (int i = 0; i < 30; ++i)
                    {
                        yield return null;
                        Assert.AreEqual(count, renderer.QuestSubmittedCount);
                        if (GraphicsSettings.currentRenderPipeline == null) camera.Render();
                        var previous = RenderTexture.active;
                        try
                        {
                            RenderTexture.active = target;
                            pixels.ReadPixels(new Rect(64, 64, 15, 1), 0, 0);
                        }
                        finally { RenderTexture.active = previous; }
                        Color sample = pixels.GetPixel(0, 0);
                        if (Mathf.Abs(sample.r - peak) < 0.01f && sample.g + sample.b < 0.01f &&
                            Mathf.Abs(pixels.GetPixel(6, 0).r - shoulder) < 0.01f &&
                            (tail < 0f || Mathf.Abs(pixels.GetPixel(14, 0).r - tail) < 0.0003f)) yield break;
                    }
                    Assert.Fail($"Unexpected proxy profile at peak {peak}, shoulder {shoulder}.");
                }

                // At a six-pixel offset, one Gaussian contributes about 0.565.
                // Tripling the normalized weight clamps it to one before material fades.
                yield return Check(1f, 0.565f);
                renderer.questDenseProxies = true;
                yield return Check(1f, 1f);
                source.SetFloat("_Transparency", 0.5f);
                yield return Check(0.5f, 0.5f);
                // At alpha 0.02 the uncorrected trim would cut off the sample at +14.
                renderer.questTrimEdges = true;
                source.SetFloat("_Transparency", 0.02f);
                yield return Check(0.02f, 0.02f, tail: 0.00267f);
                source.SetFloat("_Transparency", 0.5f);
                renderer.questDenseProxies = false;
                yield return Check(0.5f, 0.282f);
                renderer.questDenseProxies = true;
                renderer.questSplatBudget = 4;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 4);
                Assert.AreEqual(0, renderer.QuestProxyCount);
                yield return Check(0.9375f, 0.735f, 4);
                Assert.IsFalse(source.IsKeywordEnabled("SPLATXR_DENSE_PROXIES"));

                const string skip = "Quest LoD is stale or incompatible. Rebuild it from this splat asset. Mesh fallback disabled.";
                const string full = "Quest LoD is stale or incompatible. Rebuild it from this splat asset. Using full detail.";
                renderer.questSplatBudget = 1;
                renderer.questRequireBuffered = true;
                renderer.questLod = stale;
                LogAssert.Expect(LogType.Warning, skip);
                yield return null;
                Assert.IsFalse(renderer.QuestRendererActive);
                Assert.AreEqual(0, scene.GetComponent<MeshFilter>().sharedMesh.vertexCount);
                renderer.questLod = asset;
                yield return WaitFor(() => renderer.QuestProxyCount == 1);

                // Recheck the policy even without changing the source or LoD reference.
                renderer.questRequireBuffered = false;
                renderer.questLod = stale;
                LogAssert.Expect(LogType.Warning, full);
                yield return WaitFor(() => renderer.QuestSubmittedCount == 4);
                Assert.IsFalse(renderer.QuestLodActive);
                renderer.questRequireBuffered = true;
                LogAssert.Expect(LogType.Warning, skip);
                yield return null;
                Assert.IsFalse(renderer.QuestRendererActive);
                yield return null;
                Assert.AreEqual(0, scene.GetComponent<MeshFilter>().sharedMesh.vertexCount);
                renderer.questRequireBuffered = false;
                LogAssert.Expect(LogType.Warning, full);
                yield return WaitFor(() => renderer.QuestSubmittedCount == 4);
                renderer.questLod = asset;
                yield return WaitFor(() => renderer.QuestProxyCount == 1);
            }
            finally
            {
                camera.targetTexture = null;
                if (originalCamera) originalCamera.enabled = true;
                Object.Destroy(scene);
                Object.Destroy(camera.gameObject);
                Object.Destroy(target);
                Object.Destroy(pixels);
                Object.Destroy(source);
                Object.Destroy(input);
                Object.Destroy(asset);
                Object.Destroy(stale);
            }
        }

        [UnityTest]
        public IEnumerator PackedThinFilterChangesOnlySmallAxesAndCanBeDisabled() => CheckThinFilter(true);

        [UnityTest]
        public IEnumerator ThinFilterLeavesUnpackedDrawsAlone() => CheckThinFilter(false);

        private static IEnumerator CheckThinFilter(bool packed)
        {
            if (!QuestSplatRenderer.IsSupported || GraphicsSettings.currentRenderPipeline != null ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) ||
                !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
                Assert.Ignore("Requires the buffered renderer with floating point readback.");

            // At z = 2 and a focal length of 64.5 * sqrt(3), the smaller variance
            // of the red splat is 0.3 + 0.00003 * f^2 / 4 - sqrt(0.1) = 0.07738.
            // Sample exactly at its center. The green splat is much wider.
            const int size = 129;
            var input = new TextAsset(Header +
                "0,0,2,1,1,0,0,0.00003,0,0,0.00003,0,0.00003\n" +
                "0.46,0,2,1,0,1,0,0.006,0,0,0.006,0,0.006\n");
            var shader = Shader.Find("SplatXR/SplatShader");
            var material = new Material(shader);
            var prior = Camera.main;
            if (prior) prior.enabled = false;
            var camera = new GameObject("Thin splat camera").AddComponent<Camera>();
            var target = new RenderTexture(size, size, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            camera.tag = "MainCamera";
            camera.targetTexture = target;
            camera.backgroundColor = Color.black;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.fieldOfView = 60f;
            camera.aspect = 1f;
            var pixels = new Texture2D(size, size, TextureFormat.RGBAFloat, false, true);
            var scene = new GameObject("Thin splat scene");
            try
            {
                scene.AddComponent<MeshRenderer>().sharedMaterial = material;
                var renderer = scene.AddComponent<BaseRendererSplatXR>();
                renderer.splatFilePath = input;
                renderer.useQuestRenderer = true;
                renderer.questPacked = packed;
                Assert.IsFalse(renderer.questFilterThinSplats);
                renderer.questTrimEdges = true;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 2);

                Color[] Grab()
                {
                    camera.Render();
                    var old = RenderTexture.active;
                    try
                    {
                        RenderTexture.active = target;
                        pixels.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                        return pixels.GetPixels();
                    }
                    finally { RenderTexture.active = old; }
                }

                const int center = size * 64 + 64;
                yield return null;
                Assert.IsTrue(shader.keywordSpace.FindKeyword("SPLATXR_FILTER_THIN").isValid);
                var before = Grab();
                Assert.Greater(before[center].r, .995f);
                Assert.Greater(before[center - 26].g, .95f);
                renderer.questFilterThinSplats = true;
                yield return null;
                var filtered = Grab();
                Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_FILTER_THIN"));
                if (packed)
                {
                    Assert.AreEqual(.81f, filtered[center].r, .012f, "Thin footprint did not change");
                    for (int i = 0; i < before.Length; ++i)
                        Assert.AreEqual(before[i].g, filtered[i].g, "Wide splat changed");
                }
                else CollectionAssert.AreEqual(before, filtered);
                Assert.AreEqual(2, renderer.QuestSubmittedCount);
                renderer.questFilterThinSplats = false;
                yield return null;
                CollectionAssert.AreEqual(before, Grab());
                Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_BUFFERED"));
                Assert.AreSame(shader, material.shader);

                // With a circular covariance the two axes must have the same variance.
                // Keep the integrated opacity of the former ellipse, whose squared
                // area factor was variance^2 - 0.1. The source material stays untouched.
                Assert.IsFalse(renderer.questCorrectSplatShape);
                renderer.questCorrectSplatShape = true;
                yield return null;
                var round = Grab();
                if (packed)
                {
                    Assert.AreEqual(.5954f, round[center].r, .012f, "Circular footprint peak");
                    Assert.AreEqual(.1672f, round[center + size].r, .012f);
                    foreach (int i in new[] { -size, -1, 1, size })
                        Assert.AreEqual(round[center + size].r, round[center + i].r, .002f);
                    Assert.Greater(round[center - 26].g, .95f);
                    renderer.questFilterThinSplats = true;
                    yield return null;
                    CollectionAssert.AreEqual(round, Grab());
                    renderer.questFilterThinSplats = false;
                }
                else CollectionAssert.AreEqual(before, round);
                Assert.AreEqual(2, renderer.QuestSubmittedCount);
                renderer.questCorrectSplatShape = false;
                yield return null;
                CollectionAssert.AreEqual(before, Grab());

                // A reference three times as tall brings the vertical variance of
                // the red splat from about 0.710 to 0.162 in target pixels.
                // Its center should stay in place, with the same peak opacity.
                Assert.AreEqual(0, renderer.questFilterReferenceHeight);
                renderer.questFilterReferenceHeight = size / 2;
                yield return null;
                CollectionAssert.AreEqual(before, Grab());
                renderer.questFilterReferenceHeight = size * 3;
                yield return null;
                var scaled = Grab();
                if (packed)
                {
                    Assert.AreEqual(.494f, before[center + size].r, .012f);
                    Assert.AreEqual(.046f, scaled[center + size].r, .012f);
                    Assert.AreEqual(scaled[center + size].r, scaled[center - size].r, .002f);
                    Assert.Greater(scaled[center].r, .995f);
                }
                else CollectionAssert.AreEqual(before, scaled);
                Assert.AreEqual(2, renderer.QuestSubmittedCount);
                renderer.questFilterReferenceHeight = 0;
                yield return null;
                CollectionAssert.AreEqual(before, Grab());

                renderer.questFilterThinSplats = true;
                renderer.questCorrectSplatShape = true;
                renderer.questFilterReferenceHeight = size * 3;
                material.shader = Shader.Find("SplatXR/SplatEffectRadialReveal");
                material.SetFloat("_EffectActive", 0);
                yield return WaitFor(() => renderer.QuestSubmittedCount == 2);
                yield return null;
                var effect = Grab();
                Assert.Greater(effect[center].r, .995f);
                renderer.questCorrectSplatShape = false;
                renderer.questFilterThinSplats = false;
                renderer.questFilterReferenceHeight = 0;
                yield return null;
                CollectionAssert.AreEqual(effect, Grab());

                Assert.IsFalse(renderer.questMatchViewFilter);
                renderer.questMatchViewFilter = true;
                renderer.questFilterReferenceHeight = size * 3;
                yield return null;
                var matched = Grab();
                if (packed)
                {
                    Assert.AreEqual(scaled[center + size].r, matched[center + size].r, .012f, "Match radial filter");
                    Assert.Greater(matched[center].r, .995f);
                }
                else CollectionAssert.AreEqual(effect, matched);
                renderer.questMatchViewFilter = false;
                yield return null;
                CollectionAssert.AreEqual(effect, Grab());
            }
            finally
            {
                camera.targetTexture = null;
                if (prior) prior.enabled = true;
                Object.Destroy(scene);
                Object.Destroy(camera.gameObject);
                Object.Destroy(target);
                Object.Destroy(pixels);
                Object.Destroy(material);
                Object.Destroy(input);
            }
        }

        [UnityTest]
        public IEnumerator TrimmingPreservesGaussianProfile() => CheckTrimming(false);

        [UnityTest]
        public IEnumerator TrimmingPreservesPackedGaussianProfile() => CheckTrimming(true);

        [UnityTest]
        public IEnumerator BackdropCropOnlyAffectsDenseShell() => CheckTrimming(false, true);

        [UnityTest]
        public IEnumerator PackedBackdropCropOnlyAffectsDenseShell() => CheckTrimming(true, true);

        private static IEnumerator CheckTrimming(bool packed, bool backdrop = false)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null ||
                !SystemInfo.supportsInstancing || SystemInfo.graphicsShaderLevel < 45 ||
                SystemInfo.maxComputeBufferInputsVertex < 2 ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) ||
                !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
                Assert.Ignore("Requires instanced draws and floating point readback.");

            // Float pixels retain the low-alpha edges that an 8-bit target can hide.
            const int size = 128;
            var target = new RenderTexture(size, size, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var pixels = new Texture2D(size, size, TextureFormat.RGBAFloat, false, true);
            var opacity = backdrop ? "1" : "0.25";
            var input = new TextAsset(Header + $"0,0,2,{opacity},1,0,0,0.0625,0,0,0.0625,0,0.0625\n");
            var source = new Material(Shader.Find("SplatXR/SplatShader"));
            var originalCamera = Camera.main;
            if (originalCamera) originalCamera.enabled = false;
            var camera = new GameObject("Trim test camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.targetTexture = target;
            camera.backgroundColor = Color.black;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.fieldOfView = 60;
            var scene = new GameObject("Trim test scene");
            if (backdrop)
            {
                // A local radius of 2 must still match after a material scale
                // and translation. Both world and camera distances differ.
                source.SetFloat("_ScaleFactor", 2f);
                camera.transform.position = scene.transform.position = Vector3.right * 10f;
            }
            try
            {
                scene.AddComponent<MeshRenderer>().sharedMaterial = source;
                var renderer = scene.AddComponent<BaseRendererSplatXR>();
                renderer.splatFilePath = input;
                renderer.useQuestRenderer = true;
                renderer.questPacked = packed;
                Assert.IsFalse(renderer.questTrimEdges);
                yield return WaitFor(() => renderer.QuestSubmittedCount == 1);

                Color[] sample = null;
                IEnumerator Capture(bool trim, float alpha)
                {
                    renderer.questTrimEdges = trim;
                    source.SetFloat("_Transparency", alpha);
                    if (backdrop) yield return null; // Allow an SRP frame even when center opacity is unchanged.
                    for (int i = 0; i < 30; ++i)
                    {
                        yield return null;
                        if (GraphicsSettings.currentRenderPipeline == null) camera.Render();
                        var old = RenderTexture.active;
                        try
                        {
                            RenderTexture.active = target;
                            pixels.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                        }
                        finally { RenderTexture.active = old; }
                        sample = pixels.GetPixels();
                        float expected = backdrop ? alpha : 0.25f * alpha;
                        if (Mathf.Abs(sample[64 * size + 64].r - expected) < (backdrop ? 0.003f : 0.001f)) yield break;
                    }
                    Assert.Fail("Unexpected center opacity.");
                }

                if (backdrop)
                {
                    Assert.AreEqual(0f, renderer.questBackdropStart);
                    yield return Capture(true, 1f);
                    var full = sample;
                    renderer.questBackdropStart = 2f; // Equal to the splat's asset-space radius.
                    yield return Capture(true, 1f);
                    CollectionAssert.AreEqual(full, sample);
                    renderer.questBackdropStart = 1f;
                    yield return Capture(true, 1f);
                    // The full red Gaussian extends 39 pixels from center. A 60% cap
                    // retains its core but excludes samples 30 pixels off center.
                    int core = 64 * size + 76, tail = 64 * size + 94;
                    Assert.Greater(full[tail].r, 0.05f);
                    Assert.AreEqual(0f, sample[tail].r);
                    Assert.AreEqual(full[core].r, sample[core].r, 0.001f);
                    yield return Capture(false, 1f);
                    CollectionAssert.AreEqual(full, sample);
                    // The cap widens to 80% at alpha 0.94, then disappears below 0.90.
                    yield return Capture(true, 0.94f);
                    Assert.AreEqual(full[tail].r * 0.94f, sample[tail].r, 0.001f);
                    yield return Capture(true, 0.85f);
                    Assert.AreEqual(full[tail].r * 0.85f, sample[tail].r, 0.001f);
                    renderer.questBackdropStart = 0f;
                    yield return Capture(true, 1f);
                    CollectionAssert.AreEqual(full, sample);
                    Assert.AreEqual(1, renderer.QuestSubmittedCount);
                    yield break;
                }

                // Global transparency brings this otherwise opaque-enough splat below the trim threshold.
                yield return Capture(false, 0.0625f);
                var reference = sample;
                yield return Capture(true, 0.0625f);
                int removed = 0;
                float worst = 0, retained = 0;
                for (int i = 0; i < sample.Length; ++i)
                {
                    if (sample[i].r == 0 && reference[i].r > 0)
                    {
                        ++removed;
                        worst = Mathf.Max(worst, reference[i].r);
                    }
                    else retained = Mathf.Max(retained, Mathf.Abs(reference[i].r - sample[i].r));
                }
                Assert.Greater(removed, 0);
                Assert.LessOrEqual(worst, 0.5f / 255f + 0.00001f);
                Assert.Less(retained, 0.00003f);
                Assert.IsFalse(source.IsKeywordEnabled("SPLATXR_TRIM"));
                yield return Capture(false, 0.0625f);
                CollectionAssert.AreEqual(reference, sample);
                yield return Capture(false, 1f);
                reference = sample;
                yield return Capture(true, 1f);
                CollectionAssert.AreEqual(reference, sample);
                Assert.AreEqual(1, renderer.QuestSubmittedCount);
            }
            finally
            {
                camera.targetTexture = null;
                if (originalCamera) originalCamera.enabled = true;
                Object.Destroy(scene);
                Object.Destroy(camera.gameObject);
                Object.Destroy(target);
                Object.Destroy(pixels);
                Object.Destroy(source);
                Object.Destroy(input);
            }
        }

        [UnityTest]
        public IEnumerator PortalPairSelectsBothFrustaAndNeverDrawsIntoAnOverlayCamera() => CheckPortal(false);

        [UnityTest]
        public IEnumerator PackedPortalPairUsesOneLodBudgetForBothEyes() => CheckPortal(true);

        [UnityTest]
        public IEnumerator DedicatedPortalCommandsRenderAutomaticEyesAndExpire() => CheckPortal(true, true);

        private static IEnumerator CheckPortal(bool lod, bool commands = false)
        {
            if (GraphicsSettings.currentRenderPipeline != null || UnityEngine.XR.XRSettings.enabled ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null || !SystemInfo.supportsInstancing ||
                SystemInfo.graphicsShaderLevel < 45 || SystemInfo.maxComputeBufferInputsVertex < 2)
                Assert.Ignore("This test simulates the Built-in portal in a non-XR PlayMode scene.");
            // Let destruction of the previous test fixture complete.
            yield return null;
            if (Object.FindAnyObjectByType<MaterialLibrary>() != null)
                Assert.Ignore("Use an isolated PlayMode scene with no existing material library.");

            var original = Camera.main;
            var root = new GameObject("Portal pair test");
            var portal = new Material(Shader.Find("SplatXR/BlendingPortalShaderVignette"));
            var source = new Material(Shader.Find("SplatXR/SplatShader"));
            var centerTarget = new RenderTexture(128, 128, 24);
            var overlayTarget = new RenderTexture(128, 128, 24);
            var pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            const int layer = 8, mask = 1 << layer;
            // The input's X coordinate is mirrored on import. Make the eyes disjoint.
            const string red = "0.8,0,2,1,1,0,0,0.001,0,0,0.001,0,0.001\n";
            const string green = "-0.8,0,2,1,0,1,0,0.001,0,0,0.001,0,0.001\n";
            var file = new TextAsset(Header + (lod ? red + red + green + green : red + green) + Outside);
            var hierarchy = lod ? ScriptableObject.CreateInstance<QuestLodAsset>() : null;

            Camera MakeCamera(Transform parent, string name, int layers, RenderTexture target = null)
            {
                var camera = new GameObject(name).AddComponent<Camera>();
                camera.transform.SetParent(parent, false);
                camera.stereoTargetEye = StereoTargetEyeMask.None;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.cullingMask = layers;
                camera.targetTexture = target;
                return camera;
            }

            Color Sample(RenderTexture sourceRT, int offset = 0)
            {
                var previous = RenderTexture.active;
                try
                {
                    RenderTexture.active = sourceRT;
                    pixel.ReadPixels(new Rect(sourceRT.width / 2 + offset, sourceRT.height / 2, 1, 1), 0, 0);
                    return pixel.GetPixel(0, 0);
                }
                finally
                {
                    RenderTexture.active = previous;
                }
            }

            try
            {
                if (original != null) original.enabled = false;
                root.AddComponent<MaterialLibrary>().portalMaterial = portal;
                var anchor = MakeCamera(root.transform, "Center", ~mask, centerTarget);
                anchor.tag = "MainCamera";
                anchor.fieldOfView = 8f;
                var lc = MakeCamera(anchor.transform, "Left", mask);
                var rc = MakeCamera(anchor.transform, "Right", commands ? mask : mask | (1 << 9));
                var l = lc.gameObject.AddComponent<BlendingPortalCamera>();
                var r = rc.gameObject.AddComponent<BlendingPortalCamera>();
                l.targetStereoscopicEye = Camera.StereoscopicEye.Left;
                r.targetStereoscopicEye = Camera.StereoscopicEye.Right;
                var overlay = MakeCamera(root.transform, "Overlay", mask, overlayTarget);
                yield return null; // Start assigns each eye's texture, projection and local offset.
                Assert.IsNotNull(lc.targetTexture);
                Assert.IsNotNull(rc.targetTexture);
                Assert.AreNotSame(lc.targetTexture, rc.targetTexture);
                lc.projectionMatrix = Matrix4x4.Frustum(-0.0585f, -0.0185f, -0.02f, 0.02f, 0.1f, 50f);
                rc.projectionMatrix = Matrix4x4.Frustum(0.0185f, 0.0585f, -0.02f, 0.02f, 0.1f, 50f);
                overlay.transform.position = lc.transform.position;
                overlay.projectionMatrix = lc.projectionMatrix;
                Color redEye = Color.clear, greenEye = Color.clear;
                bool sampleEdges = false;
                Color leftEdge = Color.clear, rightEdge = Color.clear;
                lc.depth = -3;
                rc.depth = -2;
                anchor.depth = 0;
                overlay.depth = 1;
                var driver = root.AddComponent<PortalCaptureDriver>();
                Color centerPixel = Color.clear, overlayPixel = Color.clear;
                int capture = -1;
                driver.Capture = () =>
                {
                    lc.Render();
                    rc.Render();
                    anchor.Render();
                    overlay.Render();
                    redEye = Sample(lc.targetTexture);
                    greenEye = Sample(rc.targetTexture);
                    if (sampleEdges)
                    {
                        leftEdge = Sample(lc.targetTexture, 4);
                        rightEdge = Sample(rc.targetTexture, 4);
                    }
                    centerPixel = Sample(centerTarget);
                    overlayPixel = Sample(overlayTarget);
                    capture = Time.frameCount;
                };

                var captureManual = driver.Capture;
                var scene = new GameObject("Portal splats") { layer = layer };
                scene.transform.SetParent(root.transform, false);
                scene.AddComponent<MeshRenderer>().sharedMaterial = source;
                var renderer = scene.AddComponent<BaseRendererSplatXR>();
                renderer.splatFilePath = file;
                renderer.useQuestRenderer = true;
                if (lod)
                {
                    QuestSplatData Proxy(float x, Vector3 rgb) => new QuestSplatData(
                        new Vector3(x, 0, 2), rgb, 1, new Vector3(0.001f, 0, 0), new Vector3(0.001f, 0, 0.001f));
                    var a = Proxy(0.8f, Vector3.right);
                    var b = Proxy(-0.8f, Vector3.up);
                    var c = Proxy(200f, Vector3.up);
                    hierarchy.Initialize(file, new QuestLodTree(new[] { 0, 1, 2, 3, 4 },
                        new[] { new QuestLodCell(0, 2, 0), new QuestLodCell(2, 2, 3), new QuestLodCell(4, 1, 6) },
                        new[] { a, a, a, b, b, b, c, c, c }));
                    renderer.questLod = hierarchy;
                    renderer.questPacked = renderer.questDenseProxies = renderer.questTrimEdges = true;
                    renderer.questSplatBudget = 2;
                }
                renderer.questSortInterval = renderer.questFrustumPadding = 0f;
                renderer.questPortalCommands = commands;
                renderer.questPortalLeft = l;
                renderer.questPortalRight = r;
                renderer.questRequireBuffered = true;
                var filter = scene.GetComponent<MeshFilter>();
                Assert.IsFalse(renderer.questUsePortalPair);
                yield return null;
                yield return null;
                Assert.IsFalse(renderer.QuestRendererActive, "Assigning cameras alone must not opt in.");
                renderer.questRequireBuffered = false;
                if (commands)
                {
                    driver.Capture = null;
                    var previous = RenderTexture.active;
                    try
                    {
                        RenderTexture.active = lc.targetTexture;
                        GL.Clear(true, true, Color.blue);
                        RenderTexture.active = rc.targetTexture;
                        GL.Clear(true, true, Color.blue);
                    }
                    finally { RenderTexture.active = previous; }
                }
                renderer.questUsePortalPair = true;

                yield return WaitFor(() => renderer.QuestSubmittedCount == 2);
                if (commands)
                {
                    // In batch mode a manual Camera.Render can succeed while the automatic
                    // camera misses the frame. Read both normally scheduled eyes first.
                    const CameraEvent stage = CameraEvent.BeforeForwardAlpha;
                    yield return null;
                    yield return null;
                    Assert.IsTrue(renderer.QuestLastSubmission.InFrame(Time.frameCount - 1));
                    Assert.Greater(Sample(lc.targetTexture).r, .6f, "Automatic left eye");
                    Assert.Greater(Sample(rc.targetTexture).g, .6f, "Automatic right eye");
                    Assert.Less(Sample(overlayTarget).maxColorComponent, .01f, "No draw to overlay");
                    Assert.AreEqual(1, lc.GetCommandBuffers(stage).Length);
                    Assert.AreEqual(1, rc.GetCommandBuffers(stage).Length);

                    // A camera may be reset without changing its instance.
                    driver.Capture = () => rc.RemoveAllCommandBuffers();
                    yield return null;
                    yield return null;
                    driver.Capture = null;
                    Assert.Less(Sample(lc.targetTexture).maxColorComponent, .01f, "Both eyes stop together");
                    Assert.Less(Sample(rc.targetTexture).maxColorComponent, .01f);
                    Assert.IsEmpty(lc.GetCommandBuffers(stage));
                    Assert.IsEmpty(rc.GetCommandBuffers(stage));
                    yield return WaitFor(() => Sample(rc.targetTexture).g > .6f);
                    Assert.AreEqual(1, lc.GetCommandBuffers(stage).Length);
                    Assert.AreEqual(1, rc.GetCommandBuffers(stage).Length);

                    rc.targetTexture.Release();
                    yield return null;
                    yield return null;
                    Assert.IsTrue(rc.targetTexture.IsCreated());
                    Assert.Greater(Sample(rc.targetTexture).g, .6f);

                    var rightPosition = rc.transform.localPosition;
                    rc.transform.localPosition = lc.transform.localPosition;
                    yield return null;
                    yield return null;
                    Assert.Less(Sample(lc.targetTexture).maxColorComponent, .01f, "Reject coincident eyes");
                    Assert.Less(Sample(rc.targetTexture).maxColorComponent, .01f);
                    rc.transform.localPosition = rightPosition;
                    yield return WaitFor(() => Sample(rc.targetTexture).g > .6f);

                    // Changing one eye's mask after submission invalidates this pair.
                    driver.Capture = () => { rc.cullingMask |= 1 << 9; };
                    yield return null;
                    yield return null;
                    driver.Capture = null;
                    Assert.Less(Sample(lc.targetTexture).maxColorComponent, .01f);
                    Assert.Less(Sample(rc.targetTexture).maxColorComponent, .01f);
                    Assert.IsEmpty(lc.GetCommandBuffers(stage));
                    Assert.IsEmpty(rc.GetCommandBuffers(stage));
                    rc.cullingMask = mask;
                    yield return WaitFor(() => Sample(lc.targetTexture).r > .6f);

                    scene.GetComponent<MeshRenderer>().enabled = false;
                    yield return null;
                    yield return null;
                    Assert.Less(Sample(lc.targetTexture).maxColorComponent, .01f);
                    Assert.Less(Sample(rc.targetTexture).maxColorComponent, .01f);
                    Assert.IsEmpty(lc.GetCommandBuffers(stage));
                    Assert.IsEmpty(rc.GetCommandBuffers(stage));
                    scene.GetComponent<MeshRenderer>().enabled = true;
                    yield return WaitFor(() => Sample(rc.targetTexture).g > .6f);
                    driver.Capture = captureManual;
                }

                for (int i = 0; i < 30; ++i)
                {
                    yield return null;
                    if (redEye.r > 0.6f && greenEye.g > 0.6f) break;
                }
                Assert.Greater(redEye.r, 0.6f, $"Left {redEye}, right {greenEye}");
                Assert.Less(redEye.g + redEye.b, 0.1f);
                Assert.Greater(greenEye.g, 0.6f);
                Assert.Less(greenEye.r + greenEye.b, 0.1f);
                Assert.Less(overlayPixel.r, 0.1f, "The overlay can see the same layer and left frustum.");
                Assert.Less(centerPixel.r, 0.1f);
                Assert.AreEqual(lod, renderer.QuestLodActive);
                Assert.AreEqual(lod ? 2 : 0, renderer.QuestProxyCount);
                Assert.IsFalse(renderer.QuestOverBudget);
                Assert.AreSame(lc.targetTexture, portal.GetTexture("_LeftEyeTex"));
                Assert.AreSame(rc.targetTexture, portal.GetTexture("_RightEyeTex"));
                Assert.IsTrue(renderer.QuestLastSubmission.InFrame(capture));
                Assert.AreEqual(2, renderer.QuestLastSubmission.Passes);
                Assert.AreEqual(2, renderer.QuestLastSubmission.Splats);
                Assert.AreEqual(lod ? 2 : 0, renderer.QuestLastSubmission.Budget);
                Assert.AreEqual(0, filter.sharedMesh.vertexCount);
                Assert.IsFalse(source.IsKeywordEnabled("SPLATXR_BUFFERED"));

                if (lod)
                {
                    // Broaden the view until the test splats are only a few pixels wide.
                    // A main-camera filter must leave both eyes unchanged until explicitly enabled.
                    sampleEdges = true;
                    var leftProjection = lc.projectionMatrix;
                    var rightProjection = rc.projectionMatrix;
                    lc.projectionMatrix = Matrix4x4.Frustum(-0.2385f, 0.1615f, -0.2f, 0.2f, 0.1f, 50f);
                    rc.projectionMatrix = Matrix4x4.Frustum(-0.1615f, 0.2385f, -0.2f, 0.2f, 0.1f, 50f);
                    yield return null;
                    yield return null;
                    Assert.Greater(redEye.r, .6f);
                    Assert.Greater(greenEye.g, .6f);
                    Assert.That(leftEdge.r, Is.InRange(.01f, .99f));
                    Assert.That(rightEdge.g, Is.InRange(.01f, .99f));
                    Color beforeLeft = leftEdge, beforeRight = rightEdge;
                    renderer.questFilterReferenceHeight = 8192;
                    renderer.questCorrectSplatShape = true;
                    yield return null;
                    yield return null;
                    Assert.AreEqual(beforeLeft, leftEdge);
                    Assert.AreEqual(beforeRight, rightEdge);
                    if (commands)
                    {
                        renderer.questMatchViewFilter = true;
                        yield return null;
                        yield return null;
                        Assert.Less(leftEdge.r, beforeLeft.r, "Match left filter");
                        Assert.Less(rightEdge.g, beforeRight.g, "Match right filter");
                        renderer.questMatchViewFilter = false;
                        yield return null;
                        yield return null;
                        Assert.AreEqual(beforeLeft, leftEdge);
                        Assert.AreEqual(beforeRight, rightEdge);
                    }
                    sampleEdges = false;
                    lc.projectionMatrix = leftProjection;
                    rc.projectionMatrix = rightProjection;
                    yield return null;
                    yield return null;
                }

                // Both portal eyes share the order. The fade must reach both
                // private draws without a fallback on the main or overlay camera.
                var pulse = Shader.Find("SplatXR/SplatEffectPulse");
                if (pulse != null)
                {
                    var normal = source.shader;
                    source.shader = pulse;
                    source.SetFloat("_EffectActive", 1);
                    source.SetFloat("_EffectTime", .25f);
                    source.SetFloat("_InflationIntensity", .5f);
                    source.SetFloat("_Transparency", 0f);
                    yield return WaitFor(() => renderer.QuestSubmittedCount == 2 &&
                        redEye.maxColorComponent < .05f && greenEye.maxColorComponent < .05f);
                    source.SetFloat("_Transparency", 1f);
                    yield return WaitFor(() => redEye.r > .3f && greenEye.g > .3f);
                    Assert.AreEqual(lod ? 2 : 0, renderer.QuestProxyCount);
                    Assert.Less(overlayPixel.maxColorComponent, .1f);
                    Assert.Less(centerPixel.maxColorComponent, .1f);
                    Assert.AreEqual(0, filter.sharedMesh.vertexCount);
                    Assert.IsFalse(source.IsKeywordEnabled("SPLATXR_BUFFERED"));
                    source.shader = normal;
                    yield return WaitFor(() => redEye.r > .6f && greenEye.g > .6f);
                }

                // Both eyes and their shared LoD plan must follow an effect whose rest
                // positions are outside the portal, without affecting the overlay.
                var rain = Shader.Find("SplatXR/SplatEffectDigitalRain");
                if (rain != null)
                {
                    var normal = source.shader;
                    scene.transform.localPosition = Vector3.down * 2.5f;
                    yield return WaitFor(() => renderer.QuestSubmittedCount == 0);
                    source.shader = rain;
                    source.SetFloat("_RainStagger", 0);
                    source.SetFloat("_RainScale", 1f);
                    source.SetFloat("_FlickerSpeed", 0);
                    source.SetColor("_GreenColor", Color.blue);
                    source.SetFloat("_EffectTime", .35f);
                    source.SetFloat("_EffectActive", 1);
                    yield return WaitFor(() => renderer.QuestSubmittedCount == 2 &&
                        redEye.b > .1f && greenEye.b > .1f);
                    Assert.AreEqual(lod ? 2 : 0, renderer.QuestProxyCount);
                    Assert.Less(overlayPixel.maxColorComponent, .1f);
                    Assert.Less(centerPixel.maxColorComponent, .1f);
                    Assert.AreEqual(0, filter.sharedMesh.vertexCount);
                    source.shader = normal;
                    scene.transform.localPosition = Vector3.zero;
                    yield return WaitFor(() => renderer.QuestSubmittedCount == 2 &&
                        redEye.r > .6f && greenEye.g > .6f);
                }

                IEnumerator Hidden()
                {
                    int prior = capture;
                    yield return null;
                    yield return null;
                    Assert.Greater(capture, prior);
                    Assert.IsFalse(renderer.QuestLastSubmission.InFrame(capture));
                    Assert.Less(greenEye.g, 0.1f);
                    Assert.IsFalse(renderer.QuestRendererActive);
                    Assert.AreEqual(0, renderer.QuestSubmittedCount);
                    Assert.AreEqual(0, filter.sharedMesh.vertexCount);
                    Assert.Less(redEye.r, 0.1f);
                    Assert.Less(overlayPixel.r, 0.1f);
                }

                // A failed eye must not display white or stale content on the surface.
                var screen = GameObject.CreatePrimitive(PrimitiveType.Quad);
                screen.transform.SetParent(root.transform, false);
                screen.transform.position = new Vector3(0, 0, 2);
                var mesh = screen.GetComponent<MeshRenderer>();
                mesh.sharedMaterial = portal;
                var gate = screen.AddComponent<QuestPortalSurface>();
                gate.source = renderer;
                Assert.IsTrue(mesh.forceRenderingOff);
                yield return null;
                yield return null;
                Assert.IsFalse(mesh.forceRenderingOff);
                Assert.IsTrue(gate.ReadyInFrame(capture));

                Assert.Greater(centerPixel.r, .6f, "Left eye through the final aperture");
                Assert.Less(centerPixel.g + centerPixel.b, .15f);

                var wave = Shader.Find("SplatXR/SplatEffectRadialReveal");
                Assert.IsNotNull(wave);
                var normalShader = source.shader;
                source.shader = wave;
                source.SetFloat("_EffectActive", 1f);
                source.SetFloat("_EffectTime", .15f);
                yield return WaitFor(() => redEye.r < .3f && greenEye.g < .3f && centerPixel.r < .3f);
                Assert.IsTrue(gate.ReadyInFrame(capture));
                Assert.AreEqual(2, renderer.QuestLastSubmission.Passes);
                source.SetFloat("_EffectTime", 1f);
                yield return WaitFor(() => redEye.r > .6f && greenEye.g > .6f && centerPixel.r > .6f);
                source.shader = normalShader;
                yield return null;
                yield return null;
                Assert.Greater(centerPixel.r, .6f);

                lc.enabled = false;
                yield return null;
                yield return null;
                Assert.IsTrue(mesh.forceRenderingOff);
                Assert.IsFalse(gate.ReadyInFrame(capture));
                Assert.Less(centerPixel.maxColorComponent, .01f, "No stale or white portal");
                Assert.IsFalse(renderer.QuestLastSubmission.InFrame(capture));
                lc.enabled = true;
                yield return WaitFor(() => !mesh.forceRenderingOff);
                Assert.IsTrue(gate.ReadyInFrame(capture));

                Assert.Greater(centerPixel.r, .6f);
                r.enabled = false;
                yield return null;
                yield return null;
                Assert.IsTrue(mesh.forceRenderingOff);
                Assert.IsFalse(gate.ReadyInFrame(capture));
                Assert.Less(centerPixel.maxColorComponent, .01f, "No stale or white portal");
                Assert.IsFalse(renderer.QuestLastSubmission.InFrame(capture));
                r.enabled = true;
                yield return WaitFor(() => !mesh.forceRenderingOff);

                portal.SetTexture("_RightEyeTex", Texture2D.blackTexture);
                r.enabled = false;
                Assert.AreSame(Texture2D.blackTexture, portal.GetTexture("_RightEyeTex"));
                yield return null;
                yield return null;
                Assert.IsTrue(mesh.forceRenderingOff);
                r.enabled = true;
                yield return WaitFor(() => !mesh.forceRenderingOff);
                Assert.AreSame(rc.targetTexture, portal.GetTexture("_RightEyeTex"));
                Assert.Greater(centerPixel.r, .6f);
                screen.SetActive(false);

                lc.depth = anchor.depth;
                yield return Hidden();
                lc.depth = -3;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 2);
                lc.stereoTargetEye = StereoTargetEyeMask.Both;
                yield return Hidden();
                lc.stereoTargetEye = StereoTargetEyeMask.None;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 2);
                rc.cullingMask &= ~mask;
                yield return Hidden();
                rc.cullingMask |= mask;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 2);
                renderer.questPortalRight = l;
                yield return Hidden();
                renderer.questPortalRight = r;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 2);
                anchor.cullingMask |= mask;
                yield return Hidden();
                renderer.questUsePortalPair = false;
                anchor.projectionMatrix = lc.projectionMatrix;
                if (lod) renderer.questSplatBudget = 1;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 1);
                yield return null;
                Assert.Less(redEye.r, 0.1f);
                Assert.Less(overlayPixel.r, 0.1f);
                Assert.IsEmpty(lc.GetCommandBuffers(CameraEvent.BeforeForwardAlpha));
                Assert.IsEmpty(rc.GetCommandBuffers(CameraEvent.BeforeForwardAlpha));
            }
            finally
            {
                if (original != null) original.enabled = true;
                root.SetActive(false);
                Object.Destroy(root);
                Object.Destroy(file);
                if (hierarchy) Object.Destroy(hierarchy);
                Object.Destroy(centerTarget);
                Object.Destroy(overlayTarget);
                Object.Destroy(pixel);
                Object.Destroy(portal);
                Object.Destroy(source);
            }
        }

        private static Color ReadCenter(RenderTexture target, Texture2D pixel)
        {
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = target;
                pixel.ReadPixels(new Rect(64, 64, 1, 1), 0, 0);
                return pixel.GetPixel(0, 0);
            }
            finally { RenderTexture.active = previous; }
        }

        private static IEnumerator WaitFor(System.Func<bool> done)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 5.0;
            while (!done() && Time.realtimeSinceStartupAsDouble < deadline)
                yield return null;
            Assert.IsTrue(done(), "Timed out waiting for the renderer state.");
        }
    }
}
