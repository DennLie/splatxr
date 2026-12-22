using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace SplatXR.Tests
{
    public class QuestRendererTests
    {
        private const string Header = "x,y,z,opacity,r,g,b,xx,xy,xz,yy,yz,zz\n";
        private const string Red = "0,0,2,1,1,0,0,0.01,0,0,0.01,0,0.01\n";
        private const string Outside = "200,0,2,1,0,1,0,0.01,0,0,0.01,0,0.01\n";

        [UnityTest]
        public IEnumerator DrawsSelectedIdAndRestoresMeshAfterSwitch() => CheckRenderer(false);

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator BinarySupportsCroppingAndLazyMeshFallback() => CheckRenderer(true);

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
            var replacement = new TextAsset(Header + Red + Red);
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
                renderer.splatFilePath = replacement;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 2);
                camera.transform.rotation = Quaternion.Euler(0, 180, 0);
                yield return WaitFor(() => renderer.QuestSubmittedCount == 0);
                camera.transform.rotation = Quaternion.identity;
                yield return WaitFor(() => renderer.QuestSubmittedCount == 2);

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
