using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace SplatXR.Tests
{
    public class QuestLibraryChecks
    {
        private Camera previous, camera;
        private GameObject scene;
        private BaseRendererSplatXR renderer;
        private QuestSceneLibrary library;
        private RenderTexture target;
        private Texture2D pixel;
        private Material material;
        private TextAsset fallback;
        private string red, green, broken, part;
        private readonly List<string> created = new List<string>();
        private readonly List<string> changes = new List<string>();

        private static void Write(Stream stream, Vector3 rgb)
        {
            QuestSplatData Point(float x) => new QuestSplatData(new Vector3(x, 0, 2), rgb, 1f,
                new Vector3(.01f, 0, 0), new Vector3(.01f, 0, .01f));
            var center = Point(0);
            var tree = new QuestLodTree(new[] { 1, 0 }, new[] { new QuestLodCell(0, 2, 0) },
                new[] { center, center, center });
            QuestScenePackage.Write(stream, new[] { center, Point(.6f) }, tree, new[] { 1f, 1f, 1f });
        }

        private string Create(string name, Vector3? rgb)
        {
            string path = Path.Combine(library.FolderPath, name);
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            created.Add(path);
            if (rgb.HasValue) Write(stream, rgb.Value);
            else stream.WriteByte(0);
            return name;
        }

        [SetUp]
        public void SetUp()
        {
            if (!QuestSplatRenderer.IsSupported || GraphicsSettings.currentRenderPipeline != null ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Requires built-in rendering with vertex-stage buffers.");
            changes.Clear();
            created.Clear();
            previous = Camera.main;
            if (previous != null) previous.enabled = false;
            camera = new GameObject("Quest library camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            target = new RenderTexture(129, 129, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            camera.targetTexture = target;
            pixel = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            scene = new GameObject("Quest library");
            scene.SetActive(false);
            material = new Material(Shader.Find("SplatXR/SplatShader"));
            scene.AddComponent<MeshRenderer>().sharedMaterial = material;
            renderer = scene.AddComponent<BaseRendererSplatXR>();
            renderer.questSortInterval = 0;
            library = scene.AddComponent<QuestSceneLibrary>();
            library.loadFirstOnEnable = false;
            library.sceneChanged.AddListener(changes.Add);
            Directory.CreateDirectory(library.FolderPath);
            string prefix = "sxr-" + System.Guid.NewGuid().ToString("N");
            red = Create(prefix + "-1.sxrq", Vector3.right);
            green = Create(prefix + "-2.SXRQ", Vector3.up);
            broken = Create(prefix + "-3.sxrq", null);
            part = Create(prefix + "-4.sxrq.part", null);
        }

        [TearDown]
        public void TearDown()
        {
            if (scene != null)
            {
                scene.SetActive(false);
                Object.Destroy(scene);
            }
            if (camera != null)
            {
                camera.targetTexture = null;
                Object.Destroy(camera.gameObject);
            }
            if (target != null) Object.Destroy(target);
            if (pixel != null) Object.Destroy(pixel);
            if (material != null) Object.Destroy(material);
            if (fallback != null) Object.Destroy(fallback);
            if (previous != null) previous.enabled = true;
            foreach (string path in created) File.Delete(path);
        }

        private Color Sample()
        {
            camera.Render();
            var old = RenderTexture.active;
            try
            {
                RenderTexture.active = target;
                pixel.ReadPixels(new Rect(64, 64, 1, 1), 0, 0);
                return pixel.GetPixel(0, 0);
            }
            finally { RenderTexture.active = old; }
        }

        private IEnumerator WaitFor(System.Func<bool> done)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 5;
            // Calling camera.Render twice in one frame consumes the queued draw.
            while (!done())
            {
                if (Time.realtimeSinceStartupAsDouble >= deadline)
                    Assert.Fail($"Pending {library.PendingFile}, current {library.CurrentFile}, error {library.LastError}");
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator BackdropFollowsVerifiedContentWhenTheSameFilenameIsReused()
        {
            string Id(string path)
            {
                var bytes = File.ReadAllBytes(Path.Combine(library.FolderPath, path));
                using var sha = System.Security.Cryptography.SHA256.Create();
                return System.BitConverter.ToString(sha.ComputeHash(bytes, 0, bytes.Length - 32))
                    .Replace("-", "").ToLowerInvariant();
            }

            var backdrop = scene.AddComponent<QuestDepthBackdrop>();
            var asset = ScriptableObject.CreateInstance<QuestDepthBackdropAsset>();
            try
            {
                var redId = Id(red);
                var greenId = Id(green);
                Assert.AreNotEqual(redId, greenId);
                asset.Initialize(material, 3, 1, 2, 75, 256, redId);
                backdrop.Asset = asset;
                Assert.IsTrue(backdrop.MatchesScene(), "Standalone backdrop");
                backdrop.Library = library;
                Assert.IsFalse(backdrop.MatchesScene());
                backdrop.NearFile = red;
                var ids = new List<string>();
                library.sceneChanged.AddListener(_ => ids.Add(library.CurrentContentId));
                library.initialFile = red;
                scene.SetActive(true);
                Assert.IsNull(library.CurrentContentId);
                Assert.IsFalse(backdrop.MatchesScene());
                yield return WaitFor(() => library.CurrentFile == red);
                Assert.AreEqual(redId, library.CurrentContentId);
                Assert.IsTrue(backdrop.MatchesScene());

                library.LoadScene(green);
                library.CancelLoad();
                library.LoadScene(broken);
                yield return WaitFor(() => !library.IsLoading);
                Assert.IsNotEmpty(library.LastError);
                Assert.IsTrue(backdrop.MatchesScene());
                Assert.AreEqual(redId, library.CurrentContentId);

                File.Copy(Path.Combine(library.FolderPath, green), Path.Combine(library.FolderPath, red), true);
                library.LoadScene(red);
                Assert.IsTrue(backdrop.MatchesScene(), "The displayed package still belongs to this backdrop.");
                yield return WaitFor(() => !library.IsLoading);
                Assert.IsNull(library.LastError);
                Assert.AreEqual(red, library.CurrentFile);
                Assert.AreEqual(greenId, library.CurrentContentId);
                CollectionAssert.AreEqual(new[] { redId, greenId }, ids);
                Assert.IsFalse(backdrop.MatchesScene(), "A reused name cannot pair an unrelated scan.");
                asset.Initialize(material, 3, 1, 2, 75, 256);
                Assert.IsTrue(backdrop.MatchesScene(), "Legacy file-only pairing");
                backdrop.NearFile = green;
                Assert.IsFalse(backdrop.MatchesScene());
                backdrop.NearFile = red;
                library.ClearScene();
                Assert.IsNull(library.CurrentContentId);
                Assert.IsFalse(backdrop.MatchesScene());
            }
            finally
            {
                Object.Destroy(asset);
            }
        }

        [UnityTest]
        public IEnumerator ReplacingAndRejectingPackagesKeepsThePreviousSceneUntilReady()
        {
            library.initialFile = red;
            scene.SetActive(true);
            CollectionAssert.Contains(library.Files, green);
            CollectionAssert.DoesNotContain(library.Files, part);
            yield return WaitFor(() => library.CurrentFile == red && Sample().r > .9f);
            Assert.AreEqual(2, renderer.LoadedSplatCount);
            Assert.AreEqual(2, renderer.QuestSubmittedCount);
            Assert.IsTrue(renderer.QuestLodActive);
            Assert.IsTrue(library.TryGetSourceIndex(0, out int id));
            Assert.AreEqual(1, id);
            Assert.IsFalse(library.TryGetSourceIndex(2, out _));
            foreach (string bad in new[] { null, "", "../" + green, "sub\\" + green, "x:" + green, part })
            {
                library.LoadScene(bad);
                Assert.IsFalse(library.IsLoading);
                Assert.IsNotEmpty(library.LastError);
            }

            library.LoadScene(broken);
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNotEmpty(library.LastError);
            Assert.AreEqual(red, library.CurrentFile);
            Assert.Greater(Sample().r, .9f);

            library.NextScene();
            Assert.AreEqual(green, library.PendingFile);
            double deadline = Time.realtimeSinceStartupAsDouble + 5;
            while (library.IsLoading && Time.realtimeSinceStartupAsDouble < deadline)
            {
                yield return null;
                Color c = Sample();
                Assert.Greater(Mathf.Max(c.r, c.g), .9f, "No blank frame during the handoff.");
                Assert.Less(Mathf.Min(c.r, c.g), .05f, "Only one dataset should draw.");
            }
            Assert.AreEqual(green, library.CurrentFile, library.LastError);
            yield return null;
            Assert.Greater(Sample().g, .9f);
            library.PreviousScene();
            yield return WaitFor(() => library.CurrentFile == red);
            CollectionAssert.AreEqual(new[] { red, green, red }, changes);
            renderer.SetCropBounds(new Vector3(-.8f, -1, 1), new Vector3(-.4f, 1, 3));
            renderer.SetCroppingEnabled(true);
            Assert.AreEqual(1, renderer.GetVisibleSplatCount(), "Apply the X reflection exactly once.");
        }

        [UnityTest]
        public IEnumerator LatestRequestWinsAcrossCancellationHidingAndReactivation()
        {
            scene.SetActive(true);
            var mesh = scene.GetComponent<MeshRenderer>();
            mesh.forceRenderingOff = true;
            library.LoadScene(red);
            yield return null;
            library.CancelLoad();
            Assert.IsFalse(library.IsLoading);
            library.LoadScene(broken);
            library.LoadScene(green);
            yield return WaitFor(() => library.CurrentFile == green);
            Assert.IsNull(library.LastError);
            Assert.AreEqual(0, renderer.QuestSubmittedCount);
            Assert.Less(Sample().maxColorComponent, .01f);
            mesh.forceRenderingOff = false;
            yield return WaitFor(() => renderer.QuestSubmittedCount == 2 && Sample().g > .9f);
            renderer.enabled = false;
            Assert.IsNull(library.CurrentFile);
            Assert.AreEqual(0, renderer.LoadedSplatCount);
            renderer.enabled = true;
            library.LoadScene(red);
            yield return WaitFor(() => library.CurrentFile == red && Sample().r > .9f);
            library.enabled = false;
            Assert.IsFalse(renderer.QuestRendererActive);
            library.enabled = true;
            yield return WaitFor(() => library.CurrentFile == red);
            CollectionAssert.AreEqual(new[] { green, red, red }, changes);
        }

        [UnityTest]
        public IEnumerator DisablingTheLibraryRestoresTheInspectorSource()
        {
            fallback = new TextAsset("x,y,z,opacity,r,g,b,xx,xy,xz,yy,yz,zz\n0,0,2,1,0,0,1,.01,0,0,.01,0,.01\n");
            renderer.splatFilePath = fallback;
            renderer.useQuestRenderer = true;
            scene.SetActive(true);
            yield return WaitFor(() => renderer.QuestSubmittedCount == 1 && Sample().b > .9f);
            library.LoadScene(red);
            yield return WaitFor(() => library.CurrentFile == red && Sample().r > .9f);
            library.enabled = false;
            yield return WaitFor(() => renderer.QuestSubmittedCount == 1 && Sample().b > .9f);
            Assert.AreEqual(1, renderer.LoadedSplatCount);
            Assert.IsFalse(renderer.QuestLodActive);
        }

        [UnityTest]
        public IEnumerator PackageUploadRespectsThreePageBoundariesAndDefersDrawing()
        {
            using var bytes = new MemoryStream();
            Write(bytes, Vector3.right);
            bytes.Position = 0;
            var data = QuestScenePackage.Read(bytes);
            Assert.AreEqual(5, data.Records.Length);
            using var gpu = new QuestSplatRenderer(material, 2, true, null,
                2 * QuestPackedSplatData.Stride, data);
            Assert.IsFalse(gpu.PreparePackage(0));
            Assert.IsFalse(gpu.PreparePackage(0));
            Assert.AreEqual(0, gpu.SubmittedCount);
            Assert.IsTrue(gpu.PreparePackage(0));
            Assert.IsFalse(gpu.HasOrder);
            yield return WaitFor(() =>
            {
                gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default, 0, 0);
                return gpu.HasOrder && Sample().r > .9f;
            });
            Assert.AreEqual(2, gpu.SubmittedCount);
        }
    }
}
