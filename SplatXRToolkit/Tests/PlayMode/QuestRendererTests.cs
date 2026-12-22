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
        public IEnumerator DrawsSelectedIdAndRestoresMeshAfterSwitch()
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
            var input = new TextAsset(Header + Outside + Red);
            var replacement = new TextAsset(Header + Red + Red);
            try
            {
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
                yield return null;
                if (GraphicsSettings.currentRenderPipeline == null) camera.Render();
                Assert.Less(ReadCenter(target, pixel).r, 0.1f);

                renderer.SetCroppingEnabled(false);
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
                Object.Destroy(input);
                Object.Destroy(replacement);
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
