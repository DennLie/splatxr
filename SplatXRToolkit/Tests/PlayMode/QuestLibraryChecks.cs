using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace SplatXR.Tests
{
#if UNITY_EDITOR
    // Match a game feeding the default-order renderer from an earlier Update.
    [DefaultExecutionOrder(-500)]
    internal sealed class FlightLoadRequester : MonoBehaviour
    {
        public QuestSceneLibrary Pending;
        public int Accepted = -1;

        private void Update()
        {
            if (!Pending) return;
            if (Pending.RequestFieldWarmup()) Accepted = Time.frameCount;
            Pending = null;
        }
    }
#endif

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

        private string AddViews(string package, string source, bool two = false, bool turn = false, float degrees = 6f)
        {
            QuestScenePackage data;
            using (var stream = File.OpenRead(Path.Combine(library.FolderPath, source)))
                data = QuestScenePackage.Read(stream);
            string path = Path.ChangeExtension(Path.Combine(library.FolderPath, package), ".sxrv");
            using var dest = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            created.Add(path);
            // Original 0 is stored in the second spatial slot. The live
            // selection at a limit of 1 resolves the pair to a proxy.
            var fixedView = new QuestDetailView(Vector3.zero, Quaternion.identity, 85, 129, 129,
                .064f, .01f, 1300, .11f, degrees, 1000, data.OriginalCount, new[] { 1 });
            var items = two ? new[] { fixedView, new QuestDetailView(turn ? Vector3.zero : .2f * Vector3.right,
                turn ? Quaternion.Euler(0, 6, 0) : Quaternion.identity, 85, 129, 129, .064f, .01f, 1300, .11f, degrees, 2000,
                data.OriginalCount, new[] { 0 }) } : new[] { fixedView };
            new QuestDetailViews(data.ContentId, data.OriginalCount, items).Write(dest);
            return path;
        }

        private void EnableViews(bool use = true)
        {
            library.usePreparedDetailViews = use;
            renderer.questSplatBudget = 1;
            renderer.questTrimEdges = renderer.questPreciseRoomSort = renderer.questDenseProxies = true;
            library.initialFile = red;
            scene.SetActive(true);
        }

        private QuestSplatRenderer RendererWithLevels(int n, int high, int low, bool pack = false)
        {
            var point = new QuestSplatData(new Vector3(0, 0, 2), Vector3.right, 1f,
                new Vector3(.01f, 0, 0), new Vector3(.01f, 0, .01f));
            var points = new QuestSplatData[n];
            var ids = new int[n];
            var proxies = new QuestSplatData[QuestScenePackage.RecordCount(n) - n];
            for (int i = 0; i < n; ++i) { points[i] = point; ids[i] = i; }
            for (int i = 0; i < proxies.Length; ++i) proxies[i] = point;
            var tree = new QuestLodTree(ids, new[] { new QuestLodCell(0, n, 0) }, proxies);
            using var bytes = new MemoryStream();
            QuestScenePackage.Write(bytes, points, tree, new[] { 1f, 1f, 1f });
            bytes.Position = 0;
            var data = QuestScenePackage.Read(bytes);
            QuestDetailView Level(int size, QuestDetailView parent = null)
            {
                var slots = new int[size];
                System.Array.Copy(ids, slots, size);
                return new QuestDetailView(Vector3.zero, Quaternion.identity, 85, 129, 129, .064f, .01f,
                    1500, .12f, 5, size * 100, n, slots, parent);
            }
            var root = Level(high);
            var detail = new QuestDetailViews(data.ContentId, n, new[] { root, Level(low, pack ? root : null) });
            if (pack)
            {
                using var levels = new MemoryStream();
                detail.Write(levels);
                levels.Position = 0;
                detail = QuestDetailViews.Read(levels, data.ContentId, n);
                Assert.IsNotNull(detail.Items[1].Parent);
            }
            return new QuestSplatRenderer(material, n, true, null, prepared: data, detailViews: detail)
                { AllowDetailViews = true };
        }

        [UnityTest]
        public IEnumerator PackedLevelsCanSwitchInBothDirectionsWithMotion()
        {
            using var gpu = RendererWithLevels(129, 83, 37, true);
            Assert.IsTrue(gpu.PreparePackage(1000));
            foreach (int limit in new[] { 83, 37, 83, 37 })
            {
                camera.transform.position = limit == 37 ? .06f * Vector3.right : Vector3.zero;
                yield return WaitFor(() =>
                {
                    gpu.Render(camera, material, scene.transform, 0, 0, false,
                        default, default, default, limit, 0, trimEdges: true, denseProxies: true,
                        preciseDistance: true);
                    return gpu.UsingDetailView && gpu.SubmittedCount == limit;
                });
                Assert.AreEqual(limit * 100, gpu.EstimatedPixels);
            }
        }

        [UnityTest]
        public IEnumerator MovingBackBeforePublicationDoesNotDiscardTheVisibleView()
        {
            AddViews(red, red, true);
            EnableViews();
            yield return WaitFor(() => library.UsingPreparedDetailView);
            var active = library.Current;
            void Move(float x)
            {
                camera.transform.position = x * Vector3.right;
                active.Render(camera, material, scene.transform, 0, 0, false,
                    default, default, default, 1, 0, trimEdges: true, denseProxies: true,
                    preciseDistance: true, submit: false);
            }
            Move(.105f);
            FinishSelection(active);
            Move(.08f);
            Assert.IsTrue(active.UsingDetailView);
            Assert.AreEqual(1000f, active.EstimatedPixels);
        }

        [UnityTest]
        public IEnumerator SoftLimitBelowCoarsestLevelStillHasTemporaryCoverage()
        {
            // ceil(129 / 64) = 3. The application allows 3, feedback requests 2.
            using var gpu = RendererWithLevels(129, 3, 2);
            Assert.IsTrue(gpu.PreparePackage(1000));
            void Frame(QuestDisplayTiming timing = default) =>
                gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default,
                    3, 0, trimEdges: true, denseProxies: true, preciseDistance: true, timing: timing);
            yield return WaitFor(() =>
            {
                Frame();
                return gpu.UsingDetailView && gpu.SubmittedCount == 3;
            });
            yield return WaitFor(() =>
            {
                Frame(new QuestDisplayTiming(gpu.BudgetScale == 1f ? 1f / 72 : .011f, 72));
                return gpu.UsingDetailView && gpu.SubmittedCount == 2;
            });
            Assert.AreEqual(2, gpu.AppliedSplatBudget);
            camera.transform.position = .4f * Vector3.right;
            Frame(new QuestDisplayTiming(.011f, 72));
            Assert.IsTrue(gpu.TemporaryCoverage);
            Assert.AreEqual(3, gpu.SubmittedCount);
            Assert.IsFalse(gpu.UsingDetailView);
            void Limited() => gpu.Render(camera, material, scene.transform, 0, 0, false,
                default, default, default, 2, 0, trimEdges: true, denseProxies: true,
                preciseDistance: true, submit: false);

            // Move beyond the in-flight job's .5 m reuse radius. At the same
            // pose a fast worker could already publish a *live* order with
            // the same target (2), which permits a complete coarsest cell.
            camera.transform.position = -.4f * Vector3.right;
            Limited();
            Assert.IsFalse(gpu.TemporaryCoverage);
            Assert.AreEqual(0, gpu.SubmittedCount, "an explicit limit must still cap the fallback");

            // Check the distinct live-order policy after the worker finishes.
            yield return WaitFor(() =>
            {
                Limited();
                return gpu.HasOrder;
            });
            Assert.IsFalse(gpu.TemporaryCoverage);
            Assert.IsFalse(gpu.UsingDetailView);
            Assert.AreEqual(2, gpu.AppliedSplatBudget);
            Assert.IsTrue(gpu.OverBudget);
            Assert.AreEqual(3, gpu.SubmittedCount);
            Assert.AreEqual(3, gpu.ProxyCount);
        }

        [UnityTest]
        public IEnumerator IdlePulseUsesPreparedLevelsAgain() =>
            IdleEffect("SplatXR/SplatEffectPulse");

        [UnityTest]
        public IEnumerator PausedDisintegrationWithTimeStaysLiveUntilReset() =>
            IdleEffect("SplatXR/SplatEffectDisintegrate");

        [UnityTest]
        public IEnumerator IdleRainUsesPreparedLevelsAgain() =>
            IdleEffect("SplatXR/SplatEffectDigitalRain");

        [UnityTest]
        public IEnumerator IdleGrowthUsesPreparedLevelsAgain() =>
            IdleEffect("SplatXR/SplatEffectGrow");

        [UnityTest]
        public IEnumerator IdleRevealUsesPreparedLevelsAgain() =>
            IdleEffect("SplatXR/SplatEffectRadialReveal");

        private IEnumerator IdleEffect(string name)
        {
            using var gpu = RendererWithLevels(129, 83, 37, true);
            Assert.IsTrue(gpu.PreparePackage(1000));
            int cap = 37;
            void Draw() => gpu.Render(camera, material, scene.transform, 0, 0, false,
                default, default, default, cap, 0, trimEdges: true, denseProxies: true,
                preciseDistance: true);
            bool Prepared()
            {
                Draw();
                return gpu.UsingDetailView && gpu.SubmittedCount == cap;
            }
            bool Live()
            {
                Draw();
                if (gpu.UsingDetailView || gpu.TemporaryCoverage || gpu.SubmittedCount == 0) return false;
                Assert.LessOrEqual(gpu.SubmittedCount, cap);
                return true;
            }
            yield return WaitFor(Prepared);
            var shader = Shader.Find(name);
            Assert.IsTrue(QuestSplatRenderer.SupportsShader(shader));
            material.shader = shader;
            gpu.SplatShader = shader;
            material.SetFloat("_EffectActive", 0);
            material.SetFloat("_EffectTime", 0);
            Draw();
            Assert.IsTrue(gpu.UsingDetailView, "an idle effect should keep the selected IDs");
            Assert.AreEqual(37, gpu.SubmittedCount);
            cap = 83;
            yield return WaitFor(Prepared);

            material.SetFloat("_EffectActive", 1f);
            material.SetFloat("_EffectTime", .25f);
            yield return WaitFor(Live);
            Assert.AreEqual(1f, material.GetFloat("_EffectActive"));
            Assert.AreEqual(.25f, material.GetFloat("_EffectTime"));
            material.SetFloat("_EffectActive", 0f);
            if (name == "SplatXR/SplatEffectDisintegrate")
            {
                for (int i = 0; i < 4; ++i)
                {
                    Assert.IsTrue(Live(), "the paused positions are still displaced");
                    yield return null;
                }
                material.SetFloat("_EffectTime", 0);
            }
            cap = 37;
            yield return WaitFor(Prepared);
            Assert.AreEqual(3700, gpu.EstimatedPixels);
            Assert.AreEqual(0f, material.GetFloat("_EffectActive"));
            if (name != "SplatXR/SplatEffectDisintegrate")
                Assert.AreEqual(.25f, material.GetFloat("_EffectTime"));
        }

        [UnityTest]
        public IEnumerator LibraryPreparedOrderWithAnIdleEffectAtCreation()
        {
            material.shader = Shader.Find("SplatXR/SplatEffectPulse");
            material.SetFloat("_EffectActive", 0f);
            material.SetFloat("_EffectTime", .75f);
            using var gpu = RendererWithLevels(129, 83, 37, true);
            Assert.IsTrue(gpu.PreparePackage(1000));
            bool Draw()
            {
                gpu.Render(camera, material, scene.transform, 0, 0, false,
                    default, default, default, 37, 0, trimEdges: true, denseProxies: true,
                    preciseDistance: true);
                return gpu.UsingDetailView;
            }
            for (int i = 0; i < 240 && !Draw(); ++i) yield return null;
            Assert.IsTrue(gpu.UsingDetailView);
            Assert.AreEqual(37, gpu.SubmittedCount);
            material.SetFloat("_Transparency", .5f);
            Assert.IsFalse(Draw());
            material.SetFloat("_Transparency", 1);
            yield return WaitFor(Draw);
        }

        [UnityTest]
        public IEnumerator ActivePulseKeepsCoverageAtDetailExit() =>
            EffectKeepsCoverage("SplatXR/SplatEffectPulse");

        [UnityTest]
        public IEnumerator ActiveDisintegrationKeepsCoverageAtDetailExit() =>
            EffectKeepsCoverage("SplatXR/SplatEffectDisintegrate");

        private IEnumerator EffectKeepsCoverage(string shaderName)
        {
            AddViews(red, red);
            EnableViews();
            yield return WaitFor(() => library.UsingPreparedDetailView);
            var active = library.Current;
            material.shader = Shader.Find(shaderName);
            Assert.IsTrue(QuestSplatRenderer.SupportsShader(material.shader));
            active.SplatShader = material.shader;
            material.SetFloat("_EffectActive", 1f);
            material.SetFloat("_EffectTime", .25f);
            void UpdateOrder() => active.Render(camera, material, scene.transform, 0, 0, false,
                default, default, default, 1, 0, trimEdges: true, denseProxies: true,
                preciseDistance: true);
            UpdateOrder();
            Assert.IsFalse(active.UsingDetailView);
            Assert.IsTrue(active.TemporaryCoverage);
            Assert.AreEqual(1, active.SubmittedCount, "missing coverage on effect start");
            Material CurrentMaterial() => (Material)typeof(QuestSplatRenderer).GetField("material",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(active);
            var copy = CurrentMaterial();
            Assert.Zero(copy.GetFloat("_EffectActive"));
            Assert.AreEqual(1f, material.GetFloat("_EffectActive"));
            FinishSelection(active);
            UpdateOrder();
            Assert.IsFalse(active.TemporaryCoverage);
            Assert.Greater(active.SubmittedCount, 0);
            Assert.AreEqual(1f, material.GetFloat("_EffectActive"));
            Assert.AreEqual(.25f, material.GetFloat("_EffectTime"));
            // The first draw can still be waiting for this camera. Its
            // temporary coverage must not acquire the resumed effect.
            var resumed = CurrentMaterial();
            Assert.AreNotSame(copy, resumed);
            Assert.Zero(copy.GetFloat("_EffectActive"));
            Assert.Zero(copy.GetFloat("_EffectTime"));
            Assert.AreEqual(1f, resumed.GetFloat("_EffectActive"));
            Assert.AreEqual(.25f, resumed.GetFloat("_EffectTime"));
        }

        private static void NoDetailSort(QuestSplatRenderer active, int budget)
        {
            var field = typeof(QuestSplatRenderer).GetField("pending",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNull(field.GetValue(active), "no order work for unchanged sort keys");
            Assert.AreEqual(budget, active.AppliedSplatBudget);
            Assert.IsTrue(active.UsingDetailView);
            Assert.LessOrEqual(active.SubmittedCount, budget);
        }

        [UnityTest]
        public IEnumerator SpareCapacityChangesKeepTheSamePreparedOrder()
        {
            using var gpu = RendererWithLevels(32, 12, 8);
            Assert.IsTrue(gpu.PreparePackage(1000));
            void Frame(int cap) =>
                gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default,
                    cap, 0, trimEdges: true, denseProxies: true, preciseDistance: true);
            yield return WaitFor(() =>
            {
                Frame(16);
                return gpu.UsingDetailView && gpu.SubmittedCount == 12;
            });
            var field = typeof(QuestSplatRenderer).GetField("front",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            object buffer = field.GetValue(gpu);
            for (int cap = 12; cap <= 16; ++cap)
            {
                yield return null;
                Frame(cap);
                NoDetailSort(gpu, cap);
                Assert.AreEqual(12, gpu.SubmittedCount);
                Assert.AreEqual(buffer, field.GetValue(gpu), "order buffer was replaced");
            }
            Frame(11);
            Assert.LessOrEqual(gpu.SubmittedCount, 11);
            yield return WaitFor(() =>
            {
                Frame(11);
                return gpu.UsingDetailView && gpu.SubmittedCount == 8;
            });
            Frame(8);
            NoDetailSort(gpu, 8);
            Frame(12);
            yield return WaitFor(() =>
            {
                Frame(12);
                return gpu.UsingDetailView && gpu.SubmittedCount == 12;
            });
        }

        [UnityTest]
        public IEnumerator MovingAndChangingCapPublishesOneOrderAtTheCurrentLimit()
        {
            using var gpu = RendererWithLevels(32, 12, 8);
            Assert.IsTrue(gpu.PreparePackage(1000));
            void Frame(int cap) =>
                gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default,
                    cap, 0, trimEdges: true, denseProxies: true, preciseDistance: true);
            yield return WaitFor(() =>
            {
                Frame(16);
                return gpu.UsingDetailView;
            });
            camera.transform.position = .02f * Vector3.right;
            Frame(16);
            FinishSelection(gpu);
            Frame(13);
            NoDetailSort(gpu, 13);
            Assert.AreEqual(12, gpu.SubmittedCount);
            camera.transform.position = .04f * Vector3.right;
            Frame(14);
            FinishSelection(gpu);
            Frame(8);
            Assert.LessOrEqual(gpu.SubmittedCount, 8, "hard cap during movement");
        }

        [UnityTest]
        public IEnumerator AdaptiveHeadroomDoesNotRestartAnIdenticalSort()
        {
            using var gpu = RendererWithLevels(32, 12, 8);
            Assert.IsTrue(gpu.PreparePackage(1000));
            void Frame(QuestDisplayTiming timing = default) =>
                gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default,
                    20, 0, trimEdges: true, denseProxies: true, preciseDistance: true, timing: timing);
            yield return WaitFor(() =>
            {
                Frame();
                return gpu.UsingDetailView && gpu.SubmittedCount == 12;
            });
            for (int i = 0; i < 8 && gpu.BudgetScale == 1f; ++i)
            {
                yield return null;
                Frame(new QuestDisplayTiming(1f / 72, 72));
            }
            Assert.Less(gpu.BudgetScale, 1f);
            Assert.AreEqual(12, gpu.SubmittedCount);
            NoDetailSort(gpu, Mathf.RoundToInt(gpu.BudgetScale * 20));
            yield return null;
            Frame();
            NoDetailSort(gpu, 20);
        }

        [UnityTest]
        public IEnumerator AdaptiveReductionKeepsTheLastValidListUntilItsSiblingIsReady()
        {
            using var gpu = RendererWithLevels(16, 12, 8);
            Assert.IsTrue(gpu.PreparePackage(1000));
            void Frame(int cap, QuestDisplayTiming feedback = default) =>
                gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default,
                    cap, 0, trimEdges: true, denseProxies: true, preciseDistance: true, timing: feedback);
            yield return WaitFor(() =>
            {
                Frame(12);
                return gpu.UsingDetailView && gpu.SubmittedCount == 12;
            });
            for (int i = 0; i < 8 && gpu.BudgetScale == 1f; ++i)
            {
                yield return null;
                Frame(12, new QuestDisplayTiming(1f / 72, 72));
                Assert.IsTrue(gpu.UsingDetailView, "a lower prepared level fits the soft cap");
                Assert.IsFalse(gpu.TemporaryCoverage);
                Assert.IsTrue(gpu.SubmittedCount == 12 || gpu.SubmittedCount == 8);
            }
            Assert.Less(gpu.BudgetScale, 1);
            yield return WaitFor(() =>
            {
                Frame(12, new QuestDisplayTiming(.011f, 72));
                Assert.IsTrue(gpu.UsingDetailView);
                return gpu.SubmittedCount == 8;
            });
            Assert.Less(gpu.AppliedSplatBudget, 12);
            yield return WaitFor(() =>
            {
                Frame(12);
                Assert.IsTrue(gpu.UsingDetailView);
                return gpu.SubmittedCount == 12;
            });
            Frame(8);
            Assert.LessOrEqual(gpu.SubmittedCount, 8, "explicit application cap is hard");
            yield return WaitFor(() =>
            {
                Frame(8);
                return gpu.UsingDetailView && gpu.SubmittedCount == 8;
            });
            Frame(12);
            FinishSelection(gpu);
            Frame(8);
            Assert.IsTrue(gpu.UsingDetailView, "a rejected upgrade must not clear the displayed level");
            Assert.AreEqual(8, gpu.SubmittedCount);
            camera.transform.position = .25f * Vector3.right;
            Frame(8);
            Assert.IsFalse(gpu.UsingDetailView);
        }

        [UnityTest]
        public IEnumerator PreloadKeepsFirstDrawLiveAndAllowsTogglingWithoutReload()
        {
            AddViews(red, red);
            Assert.IsFalse(library.preloadDetailViews);
            library.preloadDetailViews = true;
            bool firstWasLive = false;
            library.sceneChanged.AddListener(file =>
            {
                firstWasLive = file == red && !library.UsingPreparedDetailView &&
                    !library.UsingTemporaryCoverage && library.Current.ProxyCount == 1;
            });
            EnableViews(use: false);
            yield return WaitFor(() => library.CurrentFile == red);
            Assert.IsTrue(firstWasLive);
            Assert.AreEqual(1, library.PreparedDetailViewCount);
            Assert.IsNull(library.DetailViewWarning);
            var active = library.Current;
            yield return null;
            Assert.IsFalse(library.UsingPreparedDetailView);
            Assert.AreEqual(1, active.ProxyCount);

            library.usePreparedDetailViews = true;
            yield return WaitFor(() => library.UsingPreparedDetailView);
            Assert.AreEqual(0, active.ProxyCount);
            library.usePreparedDetailViews = false;
            yield return WaitFor(() => !library.UsingPreparedDetailView && active.ProxyCount == 1);
            Assert.AreSame(active, library.Current);
            CollectionAssert.AreEqual(new[] { red }, changes);

            // With both settings off a fresh load ignores the companion again.
            library.preloadDetailViews = false;
            library.LoadScene(red);
            yield return WaitFor(() => changes.Count == 2);
            Assert.AreEqual(0, library.PreparedDetailViewCount);
            Assert.IsFalse(library.UsingPreparedDetailView);
        }

        [UnityTest]
        public IEnumerator PreparedSelectionReturnsToLiveLodForMotionCapsAndCropping()
        {
            AddViews(red, red);
            EnableViews();
            yield return WaitFor(() => library.CurrentFile == red && library.UsingPreparedDetailView);
            Assert.AreEqual(1, library.PreparedDetailViewCount);
            Assert.IsNull(library.DetailViewWarning);
            Assert.IsTrue(renderer.QuestUsesPreparedDetail);
            Assert.AreEqual(1000f, renderer.QuestEstimatedPixels);
            Assert.AreEqual(0, library.Current.ProxyCount);
            yield return null;
            Assert.Greater(Sample().r, .85f);
            camera.transform.position = new Vector3(.2f, 0, 0);
            yield return WaitFor(() => !library.UsingPreparedDetailView);
            Assert.AreEqual(1, library.Current.ProxyCount);
            Assert.IsFalse(renderer.QuestUsesPreparedDetail);
            camera.transform.position = Vector3.zero;
            yield return WaitFor(() => library.UsingPreparedDetailView);
            renderer.questPixelBudget = .2f;
            yield return WaitFor(() => !library.UsingPreparedDetailView);
            renderer.questPixelBudget = 0;
            yield return WaitFor(() => library.UsingPreparedDetailView);
            renderer.SetCroppingEnabled(true);
            yield return WaitFor(() => !library.UsingPreparedDetailView);
            renderer.SetCroppingEnabled(false);
            yield return WaitFor(() => library.UsingPreparedDetailView);
            renderer.questSplatBudget = 0;
            yield return WaitFor(() => !library.UsingPreparedDetailView && !library.UsingTemporaryCoverage &&
                library.Current.AppliedSplatBudget == 0);
            Assert.AreEqual(0, library.Current.ProxyCount);
            Assert.AreEqual(2, library.Current.SubmittedCount);
        }

        [UnityTest]
        public IEnumerator AlternatingViewsCanLoadAndRestoreAFullLiveOrder()
        {
            AddViews(red, red, true);
            EnableViews();
            for (int i = 0; i < 90 && library.CurrentFile == null; ++i)
            {
                camera.transform.position = i % 2 == 0 ? Vector3.zero : .2f * Vector3.right;
                yield return null;
            }
            Assert.AreEqual(red, library.CurrentFile);
            Assert.AreEqual(2, library.PreparedDetailViewCount);
            camera.transform.position = Vector3.zero;
            yield return WaitFor(() => library.UsingPreparedDetailView);
            var active = library.Current;
            void UpdateOrder(int budget) => active.Render(camera, material, scene.transform, 0, 0, false,
                default, default, default, budget, 0, trimEdges: true, denseProxies: true,
                preciseDistance: true, submit: false);
            camera.transform.position = .2f * Vector3.right;
            UpdateOrder(1);
            Assert.IsFalse(library.UsingPreparedDetailView, "stale detail after leaving its envelope");
            Assert.AreEqual(1, active.ProxyCount, "the live order should cover this step without a blank frame");
            for (int i = 0; i < 12; ++i)
            {
                camera.transform.position = i % 2 == 0 ? Vector3.zero : .2f * Vector3.right;
                UpdateOrder(1);
                Assert.AreEqual(1, active.SubmittedCount);
                yield return null;
            }
            camera.transform.position = .2f * Vector3.right;
            yield return WaitFor(() => library.UsingPreparedDetailView);
            camera.transform.position = 10f * Vector3.right;
            UpdateOrder(1);
            Assert.IsFalse(library.UsingPreparedDetailView);
            Assert.AreEqual(1, active.SubmittedCount);
            Assert.AreEqual(1, active.ProxyCount);
            Assert.IsTrue(active.TemporaryCoverage);
            Assert.IsTrue(renderer.QuestUsesTemporaryCoverage);
            Assert.AreEqual(0, renderer.QuestEstimatedPixels);
            camera.transform.position = Vector3.zero;
            yield return WaitFor(() => library.UsingPreparedDetailView);
            Assert.IsFalse(renderer.QuestUsesTemporaryCoverage);
        }

        // Finish the tiny worker without letting the library consume its
        // result yet. The next Render call supplies a different pose.
        private static void FinishSelection(QuestSplatRenderer active)
        {
            var field = typeof(QuestSplatRenderer).GetField("pending",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var job = (System.Threading.Tasks.Task)field.GetValue(active);
            Assert.IsNotNull(job);
            Assert.IsTrue(job.Wait(5000), "worker timeout");
        }

        [UnityTest]
        public IEnumerator LiveJobAtDistantPositionCannotEraseCoverageOnReturn()
        {
            AddViews(red, red);
            EnableViews();
            yield return WaitFor(() => library.UsingPreparedDetailView);
            var active = library.Current;
            void Move(float x, bool crop = false)
            {
                camera.transform.position = x * Vector3.right;
                active.Render(camera, material, scene.transform, .033f, 0, crop,
                    Vector3.one * 10, Vector3.one * 11, default, 1, 0, trimEdges: true,
                    denseProxies: true, preciseDistance: true, submit: false);
            }
            Move(10f);
            Assert.IsTrue(active.TemporaryCoverage);
            FinishSelection(active);
            Move(0);
            Assert.IsTrue(active.TemporaryCoverage, "a stale empty result replaced coverage");
            Assert.AreEqual(1, active.SubmittedCount);
            FinishSelection(active);
            Move(0);
            Assert.AreEqual(1, active.SubmittedCount);
            Assert.IsFalse(active.TemporaryCoverage);
            yield return WaitFor(() => library.UsingPreparedDetailView);
            // A new crop must not expose the pending, uncropped live order.
            Move(.32f);
            FinishSelection(active);
            Move(0, true);
            Assert.AreEqual(0, active.SubmittedCount);
            FinishSelection(active);
            Move(0, true);
            Assert.IsTrue(active.HasOrder, "a valid empty selection must still be published");
            Assert.AreEqual(0, active.SubmittedCount);
        }

        [UnityTest]
        public IEnumerator FinishedTurnCanReplaceAnExpiredPreparedView() => FinishCrossing(true);

        [UnityTest]
        public IEnumerator FinishedStepCanReplaceAnExpiredPreparedView() => FinishCrossing(false);

        [UnityTest]
        public IEnumerator NearbyOrderTracksTotalMovementAndExpiresEvenAfterStopping()
        {
            AddViews(red, red, true, true, 5f);
            Assert.IsFalse(library.reuseNearbyDetailOrder);
            library.reuseNearbyDetailOrder = true;
            library.preSortDetailTransitions = true;
            EnableViews();
            yield return WaitFor(() => library.UsingPreparedDetailView);
            var active = library.Current;
            Assert.IsTrue(active.ReuseNearbyDetailOrder);
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic;
            var pending = typeof(QuestSplatRenderer).GetField("pending", flags);
            var started = typeof(QuestSplatRenderer).GetField("startedAt", flags);
            void Move(float x, float yaw = 0)
            {
                camera.transform.SetPositionAndRotation(x * Vector3.right, Quaternion.Euler(0, yaw, 0));
                active.Render(camera, material, scene.transform, 0, 0, false,
                    default, default, default, 1, 0, trimEdges: true, denseProxies: true,
                    preciseDistance: true, submit: false);
            }
            Move(0);
            Assert.IsNull(pending.GetValue(active));
            started.SetValue(active, Time.realtimeSinceStartupAsDouble);
            Move(.003f);
            Move(.006f);
            Assert.IsNull(pending.GetValue(active), "tiny shifts started a sort");
            Move(.009f);
            FinishSelection(active);
            Move(.009f);
            Assert.IsNull(pending.GetValue(active));

            // Subthreshold movement followed by a stop must still settle.
            started.SetValue(active, Time.realtimeSinceStartupAsDouble - .05);
            Move(.01f);
            FinishSelection(active);
            Move(.01f);
            Assert.IsNull(pending.GetValue(active));
            started.SetValue(active, Time.realtimeSinceStartupAsDouble);
            Move(.011f, 6);
            FinishSelection(active);
            Move(.011f, 6);
            Assert.AreEqual(2000f, active.EstimatedPixels, "must switch lists on a turn");

            active.ReuseNearbyDetailOrder = false;
            Move(.0111f, 6);
            FinishSelection(active);
        }

        [UnityTest]
        public IEnumerator FastTurnCanUsePresortedDetailBeforeTheWorkerFinishes()
        {
            AddViews(red, red, true, true, 5f);
            library.preSortDetailTransitions = true;
            EnableViews();
            yield return WaitFor(() => library.UsingPreparedDetailView);
            var active = library.Current;
            void Move(float angle, float x = 0, bool crop = false)
            {
                camera.transform.SetPositionAndRotation(x * Vector3.right, Quaternion.Euler(0, angle, 0));
                active.Render(camera, material, scene.transform, 0, 0, crop,
                    default, default, default, 1, 0, trimEdges: true, denseProxies: true,
                    preciseDistance: true, submit: false);
            }
            Move(6, .01f);
            Assert.IsTrue(active.UsingDetailView, "unexpected fallback on a fast turn");
            Assert.AreEqual(2000f, active.EstimatedPixels);
            Assert.AreEqual(1, active.SubmittedCount);
            Assert.AreEqual(0, active.ProxyCount);
            Assert.IsFalse(active.TemporaryCoverage);
            FinishSelection(active);
            Move(6, .01f);
            Assert.AreEqual(2000f, active.EstimatedPixels);
            Move(0);
            Assert.AreEqual(1000f, active.EstimatedPixels);
            FinishSelection(active);
            // Returning to the other capture also overtakes the pending order.
            Move(6);
            Assert.IsTrue(active.UsingDetailView);
            Assert.AreEqual(2000f, active.EstimatedPixels);
            Move(0, 0, true);
            Assert.IsFalse(active.UsingDetailView, "crop must not use a cached order");
        }

        [UnityTest]
        public IEnumerator FastTurnUsesTheCapturedEyeForPresortedMusic()
        {
            AddViews(red, red, true, true, 5f);
            library.preSortDetailTransitions = true;
            EnableViews();
            yield return WaitFor(() => library.UsingPreparedDetailView);
            var active = library.Current;
            var field = QuestSplatField.Sample(QuestFieldPattern.Crystal, Vector3.forward * 2,
                1.36, new Vector3(.9f, .8f, .7f), .95f);
            var block = (MaterialPropertyBlock)typeof(QuestSplatRenderer).GetField("properties",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(active);
            void Submit(float x, float yaw, float pixels, float expectedShift)
            {
                camera.transform.SetPositionAndRotation(x * Vector3.right, Quaternion.Euler(0, yaw, 0));
                active.Render(camera, material, scene.transform, 0, 0, false,
                    default, default, default, 1, 0, trimEdges: true, denseProxies: true,
                    preciseDistance: true, gameColor: default(QuestSplatColor).WithField(field));
                Assert.IsTrue(active.UsingDetailView);
                Assert.AreEqual(pixels, active.EstimatedPixels);
                Assert.AreEqual(QuestFieldPattern.Crystal, active.LastSubmission.GameField);
                Vector4 shift = block.GetVector("_SplatFieldShift");
                Assert.AreEqual(x, block.GetVector("_SplatFieldEye").x, 1e-6f);
                Assert.AreEqual(expectedShift, shift.x, 1e-6f);
                Assert.AreEqual(expectedShift * expectedShift, shift.w, 1e-6f);
            }
            Submit(.02f, 6, 2000, .02f);
            FinishSelection(active);
            Submit(.02f, 6, 2000, 0f);
            Submit(-.02f, 0, 1000, -.02f);
            FinishSelection(active);
            Submit(-.02f, 0, 1000, 0f);
        }

        [UnityTest]
        public IEnumerator PresortedTurnDoesNotBridgeLargeTranslations()
        {
            AddViews(red, red, true, true, 5f);
            library.preSortDetailTransitions = true;
            EnableViews();
            yield return WaitFor(() => library.UsingPreparedDetailView);
            camera.transform.SetPositionAndRotation(.08f * Vector3.right, Quaternion.Euler(0, 6, 0));
            var active = library.Current;
            active.Render(camera, material, scene.transform, 0, 0, false,
                default, default, default, 1, 0, trimEdges: true, denseProxies: true,
                preciseDistance: true, submit: false);
            Assert.IsFalse(active.UsingDetailView);
            Assert.Greater(active.SubmittedCount, 0);
        }

        private IEnumerator FinishCrossing(bool turn)
        {
            AddViews(red, red, true, turn);
            EnableViews();
            yield return WaitFor(() => library.UsingPreparedDetailView);
            var active = library.Current;
            void Move(float angle, float shift)
            {
                camera.transform.SetPositionAndRotation(turn ? Vector3.zero : shift * Vector3.right,
                    turn ? Quaternion.Euler(0, angle, 0) : Quaternion.identity);
                active.Render(camera, material, scene.transform, 0, 0, false,
                    default, default, default, 1, 0, trimEdges: true, denseProxies: true,
                    preciseDistance: true, submit: false);
            }
            // In the overlap, the second list wins while the first is still valid.
            Move(3.6f, .105f);
            Assert.AreEqual(1000f, active.EstimatedPixels);
            FinishSelection(active);
            // At the next poll only the completed successor still fits. Do not
            // insert a temporary proxy or an unrelated live order for one frame.
            Move(6.7f, .13f);
            Assert.IsTrue(active.UsingDetailView, "completed successor was discarded on exit");
            Assert.IsFalse(active.TemporaryCoverage);
            Assert.AreEqual(2000f, active.EstimatedPixels);
            Assert.AreEqual(1, active.SubmittedCount);
            Assert.AreEqual(0, active.ProxyCount);
            // Leaving both lists must still drop prepared detail immediately.
            Move(20f, .42f);
            Assert.IsFalse(active.UsingDetailView);
            Assert.Greater(active.SubmittedCount, 0);
        }

        [UnityTest]
        public IEnumerator TurnStartsTheNextOrderWhileThePreviousViewStillFits()
        {
            AddViews(red, red, true, true);
            EnableViews();
            yield return WaitFor(() => library.UsingPreparedDetailView);
            var active = library.Current;
            void Turn(float angle, float expected)
            {
                camera.transform.rotation = Quaternion.Euler(0, angle, 0);
                active.Render(camera, material, scene.transform, 0, 0, false,
                    default, default, default, 1, 0, trimEdges: true, denseProxies: true,
                    preciseDistance: true, submit: false);
                Assert.IsTrue(active.UsingDetailView);
                Assert.IsFalse(active.TemporaryCoverage);
                Assert.AreEqual(expected, active.EstimatedPixels);
            }
            Turn(3.4f, 1000f);
            FinishSelection(active);
            Turn(3.1f, 2000f);
            Turn(2.9f, 2000f);
            Turn(6.7f, 2000f);
            Turn(2.5f, 2000f);
            FinishSelection(active);
            Turn(2.9f, 1000f);
            Turn(-.7f, 1000f);
        }

        [UnityTest]
        public IEnumerator OverlappingViewsCanPublishDespiteSmallPoseFluctuations()
        {
            AddViews(red, red, true);
            EnableViews();
            yield return WaitFor(() => library.UsingPreparedDetailView);
            var active = library.Current;
            void Move(float x)
            {
                camera.transform.position = x * Vector3.right;
                active.Render(camera, material, scene.transform, 0, 0, false,
                    default, default, default, 1, 0, trimEdges: true, denseProxies: true,
                    preciseDistance: true, submit: false);
            }
            Assert.AreEqual(1000f, active.EstimatedPixels);
            // At radius 0.11 the preference bonus shifts the crossing
            // from 0.1 to 0.10242. Both positions fit both views.
            Move(.105f);
            FinishSelection(active);
            Move(.101f);
            Assert.AreEqual(2000f, active.EstimatedPixels, "valid completed view was discarded");
            var field = typeof(QuestSplatRenderer).GetField("pending",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            for (int i = 0; i < 4; ++i)
            {
                if (field.GetValue(active) != null) FinishSelection(active);
                Move(.101f);
                Assert.AreEqual(2000f, active.EstimatedPixels, "a stationary head must not alternate poses");
            }
            Assert.IsNull(field.GetValue(active), "no more sorting at rest");
            Assert.AreEqual(1, active.SubmittedCount);
            Assert.IsTrue(active.UsingDetailView);
        }

        [UnityTest]
        public IEnumerator RefreshBeforeLeavingTheLastPreparedAngle() =>
            ApproachTurnLimit(false);

        [UnityTest]
        public IEnumerator OldLiveOrderSurvivesAnEarlyRefreshInFlight() =>
            ApproachTurnLimit(true);

        private IEnumerator ApproachTurnLimit(bool interrupt)
        {
            AddViews(red, red, degrees: 5);
            EnableViews();
            yield return WaitFor(() => library.UsingPreparedDetailView);
            var active = library.Current;
            void Turn(float angle)
            {
                camera.transform.rotation = Quaternion.Euler(0, angle, 0);
                active.Render(camera, material, scene.transform, 0, 0, false,
                    default, default, default, 1, 0, trimEdges: true, denseProxies: true,
                    preciseDistance: true, submit: false);
            }
            const System.Reflection.BindingFlags flags =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var field = typeof(QuestSplatRenderer).GetField("reserve", flags);
            var worker = (QuestSplatSelection)typeof(QuestSplatRenderer).GetField("selection", flags).GetValue(active);
            var previous = worker.Order;
            int id = previous[0];
            float pixels = worker.EstimatedPixels;
            Turn(2.75f);
            Assert.IsNull(field.GetValue(active), "keep the old reserve away from the limit");
            Turn(3);
            Assert.IsTrue(active.UsingDetailView);
            var job = (System.Threading.Tasks.Task<int>)field.GetValue(active);
            Assert.IsNotNull(job, "refresh while the last live order still covers the turn");
            Assert.IsTrue(job.Wait(5000));
            Assert.AreNotSame(previous, worker.Order);
            Assert.AreEqual(id, previous[0]);

            if (interrupt)
            {
                // Hold publication, then opt out while the old live order still fits.
                var waiting = new System.Threading.Tasks.TaskCompletionSource<int>();
                field.SetValue(active, waiting.Task);
                try
                {
                    active.AllowDetailViews = false;
                    Turn(3);
                    Assert.IsFalse(active.UsingDetailView);
                    Assert.IsFalse(active.TemporaryCoverage);
                    Assert.AreEqual(1, active.SubmittedCount);
                    Assert.AreEqual(1, active.ProxyCount);
                    Assert.AreEqual(pixels, active.EstimatedPixels);
                    Turn(14);
                    Assert.IsTrue(active.TemporaryCoverage, "a held order must still pass the original checks");
                }
                finally
                {
                    waiting.SetResult(job.Result);
                    field.SetValue(active, job);
                }
            }
            else
            {
                Turn(6);
                Assert.IsFalse(active.UsingDetailView);
                Assert.IsFalse(active.TemporaryCoverage, "the newer order covers the last three degrees");
                Assert.AreEqual(1, active.SubmittedCount);
                Assert.AreEqual(1, active.ProxyCount);
            }
        }

        [UnityTest]
        public IEnumerator AnotherPreparedAngleAvoidsEarlyReserveWork()
        {
            AddViews(red, red, true, true, 5);
            EnableViews();
            yield return WaitFor(() => library.UsingPreparedDetailView);
            var active = library.Current;
            camera.transform.rotation = Quaternion.Euler(0, 3, 0);
            active.Render(camera, material, scene.transform, 0, 0, false,
                default, default, default, 1, 0, trimEdges: true, denseProxies: true,
                preciseDistance: true, submit: false);
            var field = typeof(QuestSplatRenderer).GetField("reserve",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNull(field.GetValue(active), "the overlapping views are both three degrees away");
        }

        [UnityTest]
        public IEnumerator LiveReserveRefreshesBeforeCrossingAPreparedViewBoundary()
        {
            AddViews(red, red);
            EnableViews();
            yield return WaitFor(() => library.UsingPreparedDetailView);
            var active = library.Current;
            void Turn(float angle)
            {
                camera.transform.rotation = Quaternion.Euler(0, angle, 0);
                active.Render(camera, material, scene.transform, 0, 0, false,
                    default, default, default, 1, 0, trimEdges: true, denseProxies: true,
                    preciseDistance: true, submit: false);
            }
            var field = typeof(QuestSplatRenderer).GetField("reserve",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            System.Threading.Tasks.Task Reserve() => (System.Threading.Tasks.Task)field.GetValue(active);
            Turn(1);
            Assert.IsNull(Reserve(), "a small turn should keep the existing reserve");
            Turn(5);
            Assert.IsTrue(active.UsingDetailView);
            Assert.IsNotNull(Reserve(), "turning away from the last live pose must refresh the fallback");
            Assert.IsTrue(Reserve().Wait(5000));
            Turn(6.5f);
            Assert.IsNull(Reserve());
            Assert.IsFalse(active.UsingDetailView);
            Assert.IsFalse(active.TemporaryCoverage, "a nearby live order was available");
            Assert.AreEqual(1, active.SubmittedCount);
            Assert.AreEqual(1, active.ProxyCount);
            FinishSelection(active);
            Turn(6.5f);
            Assert.IsTrue(active.HasOrder);
            Assert.IsNull(Reserve());
        }

        // Only fixture files written locally by the test. Shipping apps
        // supply these IDs from the build, never from the file being opened.
        private static string FixtureId(string path)
        {
            var bytes = File.ReadAllBytes(path);
            return System.BitConverter.ToString(bytes, bytes.Length - 32).Replace("-", "").ToLowerInvariant();
        }

        private string SceneId(string name) => FixtureId(Path.Combine(library.FolderPath, name));

        [UnityTest]
        public IEnumerator VerifiedLoadRejectsAnIntactSubstituteWithoutReplacingTheVisibleScene()
        {
            scene.SetActive(true);
            string id = SceneId(red);
            library.LoadVerifiedScene(red, id);
            yield return WaitFor(() => !library.IsLoading);
            Assert.AreEqual(red, library.CurrentFile);
            Assert.AreEqual(id, library.CurrentContentId);
            string path = Path.Combine(library.FolderPath, red);
            string other = Path.Combine(library.FolderPath, green);
            Assert.AreEqual(new FileInfo(path).Length, new FileInfo(other).Length);
            File.Copy(other, path, true);
            library.LoadVerifiedScene(red, id);
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNotEmpty(library.LastError);
            Assert.AreEqual(id, library.CurrentContentId);
            CollectionAssert.AreEqual(new[] { red }, changes);
            yield return null;
            Assert.Greater(Sample().r, .9f);
            library.LoadScene(red);
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNull(library.LastError);
            Assert.AreEqual(SceneId(green), library.CurrentContentId);
        }

        [UnityTest]
        public IEnumerator VerifiedLoadRequiresNamedViewsEvenWhenLiveAndKeepsColorsOptional()
        {
            var views = AddViews(red, red);
            var colors = AddHarmonics(red, red);
            string id = SceneId(red), viewId = FixtureId(views), colorId = FixtureId(colors);
            library.preloadDirectionalColors = true;
            library.preloadDetailViews = true;
            scene.SetActive(true);
            library.LoadVerifiedScene(red, id, viewId, colorId);
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNull(library.LastError);
            Assert.IsTrue(library.HasDirectionalColors);
            Assert.AreEqual(1, library.PreparedDetailViewCount);
            File.Delete(colors);
            AddHarmonics(red, red, reflect: true);
            library.LoadVerifiedScene(red, id, viewId, colorId);
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNull(library.LastError);
            Assert.IsNotEmpty(library.DirectionalColorWarning);
            Assert.IsFalse(library.HasDirectionalColors);
            Assert.AreEqual(1, library.PreparedDetailViewCount);
            library.preloadDetailViews = false;
            File.Delete(views);
            AddViews(red, red, degrees: 8f);
            library.LoadVerifiedScene(red, id, viewId);
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNotEmpty(library.LastError);
            File.Delete(views);
            library.LoadVerifiedScene(red, id, viewId);
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNotEmpty(library.LastError);
            Assert.AreEqual(red, library.CurrentFile);
            Assert.AreEqual(2, changes.Count);
        }

        [UnityTest]
        public IEnumerator VerifiedLoadRestoresCurrentIdsAcrossAnInterruptedSwitch()
        {
            string id = SceneId(red), next = SceneId(green);
            scene.SetActive(true);
            library.LoadVerifiedScene(red, id);
            yield return WaitFor(() => library.CurrentFile == red);
            library.LoadVerifiedScene(green, next);
            scene.SetActive(false);
            File.Copy(Path.Combine(library.FolderPath, green), Path.Combine(library.FolderPath, red), true);
            scene.SetActive(true);
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNotEmpty(library.LastError);
            Assert.IsNull(library.CurrentFile);
            CollectionAssert.AreEqual(new[] { red }, changes);
            library.LoadVerifiedScene(green, next);
            library.CancelLoad();
            library.LoadScene(red);
            yield return WaitFor(() => !library.IsLoading);
            Assert.AreEqual(next, library.CurrentContentId);
            Assert.AreEqual(red, library.CurrentFile);
        }

        [UnityTest]
        public IEnumerator VerifiedLoadResumesTheFirstPendingRequestWithoutAddingUnlistedCompanions()
        {
            AddViews(red, red);
            AddHarmonics(red, red);
            scene.SetActive(true);
            library.LoadVerifiedScene(red, SceneId(green));
            scene.SetActive(false);
            scene.SetActive(true);
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNotEmpty(library.LastError);
            Assert.IsNull(library.CurrentFile);
            library.LoadVerifiedScene(red, SceneId(red));
            yield return WaitFor(() => library.CurrentFile == red);
            scene.SetActive(false);
            library.preloadDetailViews = library.preloadDirectionalColors = true;
            scene.SetActive(true);
            yield return WaitFor(() => !library.IsLoading);
            Assert.AreEqual(red, library.CurrentFile);
            Assert.AreEqual(0, library.PreparedDetailViewCount);
            Assert.IsFalse(library.HasDirectionalColors);
            Assert.AreEqual(2, changes.Count);
        }

        [UnityTest]
        public IEnumerator VerifiedLoadCancelledDuringSuspensionDoesNotRestartFromTheInitialFile()
        {
            scene.SetActive(true);
            library.initialFile = red;
            library.loadFirstOnEnable = true;
            library.LoadVerifiedScene(green, SceneId(green));
            scene.SetActive(false);
            library.CancelLoad();
            scene.SetActive(true);
            yield return null;
            Assert.IsFalse(library.IsLoading);
            Assert.IsNull(library.CurrentFile);
            Assert.AreEqual(0, changes.Count);
            library.LoadVerifiedScene(red, SceneId(red));
            yield return WaitFor(() => library.CurrentFile == red);
            library.LoadVerifiedScene(green, SceneId(green));
            scene.SetActive(false);
            library.CancelLoad();
            scene.SetActive(true);
            yield return WaitFor(() => !library.IsLoading);
            Assert.AreEqual(red, library.CurrentFile);
            Assert.AreEqual(SceneId(red), library.CurrentContentId);
        }

        [Test]
        public void VerifiedLoadRejectsMissingOrMalformedBuildIdsBeforeStartingAReader()
        {
            scene.SetActive(true);
            string id = SceneId(red);
            foreach (string bad in new[] { null, "", id.Substring(1), new string('x', 64) })
            {
                library.LoadVerifiedScene(red, bad);
                Assert.IsFalse(library.IsLoading);
                Assert.IsNotEmpty(library.LastError);
            }
            library.LoadVerifiedScene(red, id, "");
            Assert.IsFalse(library.IsLoading);
            Assert.IsNotEmpty(library.LastError);
            library.LoadVerifiedScene(red, id, null, new string('x', 64));
            Assert.IsFalse(library.IsLoading);
            Assert.IsNotEmpty(library.LastError);
        }

        [UnityTest]
        public IEnumerator CompanionLoadIsOptInAndDamagedOrUnrelatedFilesUseRegularViews()
        {
            var path = AddViews(red, red);
            AddViews(green, red);
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.CurrentFile == red);
            Assert.AreEqual(0, library.PreparedDetailViewCount);
            Assert.IsFalse(library.UsingPreparedDetailView);
            library.usePreparedDetailViews = true;
            library.LoadScene(green);
            yield return WaitFor(() => library.CurrentFile == green);
            Assert.AreEqual(0, library.PreparedDetailViewCount);
            Assert.IsNotEmpty(library.DetailViewWarning);
            Assert.IsNull(library.LastError);
            yield return null;
            Assert.Greater(Sample().g, .9f);
            File.WriteAllBytes(path, new byte[8]);
            library.LoadScene(red);
            yield return WaitFor(() => library.CurrentFile == red);
            Assert.IsNotEmpty(library.DetailViewWarning);
            Assert.IsNull(library.LastError);
            Assert.IsFalse(library.UsingPreparedDetailView);
            File.Delete(path);
            library.LoadScene(red);
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNull(library.DetailViewWarning);
            Assert.AreEqual(0, library.PreparedDetailViewCount);
            Assert.IsNull(library.LastError);
        }

        [UnityTest]
        public IEnumerator DisableAndSwitchCannotReapplyAnOldDetailSelection()
        {
            AddViews(red, red);
            EnableViews();
            yield return WaitFor(() => library.UsingPreparedDetailView);
            camera.transform.position = new Vector3(.05f, 0, 0);
            yield return null;
            library.usePreparedDetailViews = false;
            yield return WaitFor(() => !library.UsingPreparedDetailView);
            library.usePreparedDetailViews = true;
            yield return WaitFor(() => library.UsingPreparedDetailView);
            library.LoadScene(green);
            yield return WaitFor(() => library.CurrentFile == green);
            Assert.IsFalse(library.UsingPreparedDetailView);
            Assert.AreEqual(0, library.PreparedDetailViewCount);
            Assert.IsNull(library.DetailViewWarning);
            library.LoadScene(red);
            yield return WaitFor(() => library.CurrentFile == red && library.UsingPreparedDetailView);
            Assert.IsTrue(library.UsingPreparedDetailView);
            camera.fieldOfView = 110;
            yield return WaitFor(() => !library.UsingPreparedDetailView);
            camera.fieldOfView = 65;
            yield return WaitFor(() => library.UsingPreparedDetailView);
            library.ClearScene();
            Assert.AreEqual(0, library.PreparedDetailViewCount);
            Assert.IsFalse(library.UsingPreparedDetailView);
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

        // The center of the test scene is the second packed record. The first
        // record has zero base RGB so using source indices would fail this check.
        private string AddHarmonics(string sceneName, string parent, bool reflect = false, bool stereo = false)
        {
            string path = Path.ChangeExtension(Path.Combine(library.FolderPath, sceneName), ".sxrh");
            using var input = File.OpenRead(Path.Combine(library.FolderPath, parent));
            var source = QuestScenePackage.Read(input);
            var data = new QuestSplatHarmonics.Block[4];
            data[0].Z = 0x38003800;
            for (int i = 1; i < 4; ++i)
            {
                data[i].X = data[i].Y = data[i].Z = 0x80808080;
                data[i].W = 0x7b808080;
            }
            // +/-1 in the first-order Z coefficient, with a 1/16 step.
            // The stereo probe instead varies with X at one fixed world point.
            data[1].X = stereo ? 0x80108080u : 0x80807080u;
            data[2].X = stereo ? 0x80F08080u : 0x80809080u;
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            created.Add(path);
            QuestSplatHarmonics.Write(output, source.ContentId, 2, 1,
                new float[] { 1, 0, 0, 0, 1, 0, 0, 0, reflect ? -1 : 1 }, data);
            return path;
        }

        [UnityTest]
        public IEnumerator HarmonicsCanToggleWithoutReloadingOrMutatingSourceMaterial()
        {
            AddHarmonics(red, red);
            library.initialFile = red;
            library.preloadDirectionalColors = true;
            scene.SetActive(true);
            yield return WaitFor(() => library.CurrentFile == red && Sample().r > .9f);
            var first = library.Current;
            Assert.IsTrue(library.HasDirectionalColors);
            Assert.IsFalse(library.UsingDirectionalColors);
            library.useDirectionalColors = true;
            yield return null;
            yield return WaitFor(() => library.UsingDirectionalColors && Sample().g > .9f);
            Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_DIRECTIONAL"));
            library.useDirectionalColors = false;
            yield return null;
            yield return WaitFor(() => !library.UsingDirectionalColors && Sample().r > .9f);
            Assert.AreSame(first, library.Current);
            Assert.AreEqual(1, changes.Count);
        }

        [UnityTest]
        public IEnumerator HarmonicsUseTheSceneFrameAndFollowActorRotation()
        {
            AddHarmonics(red, red);
            library.initialFile = red;
            library.useDirectionalColors = true;
            scene.SetActive(true);
            yield return WaitFor(() => library.UsingDirectionalColors && Sample().g > .9f);
            scene.transform.rotation = camera.transform.rotation = Quaternion.Euler(0, 90, 0);
            yield return null;
            yield return WaitFor(() => library.UsingDirectionalColors && Sample().g > .9f);
            Assert.IsNull(library.DirectionalColorWarning);
        }

        [UnityTest]
        public IEnumerator HarmonicsAcceptAReflectedBasisAndRejectWrongParent()
        {
            AddHarmonics(green, green, true);
            AddHarmonics(red, green);
            library.initialFile = green;
            library.useDirectionalColors = true;
            scene.SetActive(true);
            yield return WaitFor(() => library.UsingDirectionalColors && Sample().r > .9f);
            library.LoadScene(red);
            yield return WaitFor(() => library.CurrentFile == red && Sample().r > .9f);
            Assert.IsFalse(library.HasDirectionalColors);
            Assert.IsFalse(library.UsingDirectionalColors);
            Assert.IsNotEmpty(library.DirectionalColorWarning);
            Assert.IsNull(library.LastError);
            Assert.IsNull(library.DetailViewWarning);
        }

        [UnityTest]
        public IEnumerator HarmonicsSkipUnreadDataAndKeepStaticScansUsable()
        {
            string path = AddHarmonics(red, red);
            using (var damaged = File.OpenWrite(path)) damaged.SetLength(128);
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.CurrentFile == red && Sample().r > .9f);
            Assert.IsNull(library.DirectionalColorWarning);
            library.useDirectionalColors = true;
            library.LoadScene(red);
            yield return WaitFor(() => !library.IsLoading && changes.Count == 2 && Sample().r > .9f);
            Assert.IsNotEmpty(library.DirectionalColorWarning);
            Assert.IsFalse(library.HasDirectionalColors);
            library.LoadScene(green);
            yield return WaitFor(() => library.CurrentFile == green && Sample().g > .9f);
            Assert.IsNull(library.DirectionalColorWarning);
            Assert.IsFalse(library.HasDirectionalColors);
            Assert.IsNull(library.LastError);
        }

        private QuestSplatRenderer ThreePulseCells(out Vector3[] centers, float nearZ = .27f)
        {
            centers = new[] { Vector3.forward * 2f, new Vector3(.55f, 0, 1.85f), Vector3.forward * nearZ };
            var cells = new QuestLodCell[3];
            var ids = new int[768];
            var positions = new Vector3[768];
            var colors = new Vector3[768];
            var alpha = new float[768];
            var a = new Vector3[768];
            var b = new Vector3[768];
            var proxies = new QuestSplatData[252];
            for (int c = 0; c < centers.Length; ++c)
            {
                cells[c] = new QuestLodCell(c * 256, 256, c * 84);
                float variance = c == 2 ? .000001f : .0025f;
                for (int i = c * 256; i < (c + 1) * 256; ++i)
                {
                    ids[i] = i;
                    positions[i] = centers[c] + (i % 2 == 0 ? .05f : -.05f) * Vector3.right;
                    colors[i] = Vector3.right;
                    alpha[i] = 1;
                    a[i] = new Vector3(variance, 0, 0);
                    b[i] = new Vector3(variance, 0, variance);
                }
                for (int j = 0; j < 84; ++j)
                    proxies[c * 84 + j] = new QuestSplatData(centers[c], j < 80 ? Vector3.right : Vector3.up,
                        1f, a[c * 256], b[c * 256]);
            }
            var tree = new QuestLodTree(ids, cells, proxies);
            var gpu = new QuestSplatRenderer(material, ids.Length, true, tree);
            Assert.IsTrue(gpu.Prepare(default, positions, colors, alpha, a, b, 0));
            return gpu;
        }

        [Test]
        public void AudioPulseCancelledExpansionCannotChangeTheNextViewsDetailHistory()
        {
            camera.fieldOfView = 85;
            camera.nearClipPlane = .3f;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            using var interrupted = ThreePulseCells(out var centers, .28f);
            using var control = ThreePulseCells(out _, .28f);
            var interior = new QuestLocalPulse(centers[0], .2f, 0f);
            var edge = new QuestLocalPulse(centers[2], .2f, 0f);
            void Submit(QuestSplatRenderer gpu, bool isolate, QuestLocalPulse p = default) =>
                gpu.Render(camera, material, scene.transform, 0, 0, isolate,
                    centers[0] - Vector3.one * .05f, centers[0] + Vector3.one * .05f, default,
                    20, 0, stabilizeLod: true, skipPixelEstimate: true, gamePulse: p);
            foreach (var gpu in new[] { control, interrupted })
            {
                Submit(gpu, true);
                FinishSelection(gpu);
                Submit(gpu, true);
                Submit(gpu, false);
                FinishSelection(gpu);
                Submit(gpu, false);
                Assert.AreEqual(20, gpu.LastSubmission.Splats);
            }
            Assert.Greater(Sample().r, .8f);
            Submit(interrupted, false, edge);
            FinishSelection(interrupted);
            Sample();
            camera.transform.position = Vector3.right * .001f;
            Submit(control, false, interior);
            Submit(interrupted, false, interior);
            FinishSelection(control);
            FinishSelection(interrupted);
            Sample();
            // The first cell is red if it retains its level, green if the
            // unused expansion has reset the previous choice for the planner.
            Submit(control, false, interior);
            var expected = Sample();
            Assert.Greater(expected.r, .8f);
            Assert.Less(expected.g, .1f);
            Submit(interrupted, false, interior);
            Assert.AreEqual(control.LastSubmission.Splats, interrupted.LastSubmission.Splats);
            Assert.AreEqual(expected, Sample());
        }

        [UnityTest]
        public IEnumerator PulseAtRestRestoresTheStableChoiceButMotionReplans()
        {
            // The first cell is slightly farther away at the origin. Show it
            // alone first to keep it fine via hysteresis. The third cell
            // enters the near plane guard during Pulse, forcing all three coarse.
            material.shader = Shader.Find("SplatXR/SplatEffectPulse");
            material.SetFloat("_EffectActive", 0);
            material.SetFloat("_EffectTime", .25f);
            material.SetFloat("_InflationIntensity", .5f);
            camera.fieldOfView = 85;
            camera.nearClipPlane = .3f;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            using var gpu = ThreePulseCells(out var centers);

            IEnumerator Order(float x, bool pulse, int count, int channel = -1, int limit = 20, bool isolate = false)
            {
                int version = gpu.LastSubmission.Order;
                camera.transform.position = x * Vector3.right;
                material.SetFloat("_EffectActive", pulse ? 1f : 0f);
                yield return WaitFor(() =>
                {
                    gpu.Render(camera, material, scene.transform, 0, 0, isolate,
                        centers[0] - Vector3.one * .05f, centers[0] + Vector3.one * .05f, default,
                        limit, 0, stabilizeLod: true, skipPixelEstimate: true);
                    return gpu.LastSubmission.Order != version;
                });
                Assert.AreEqual(limit, gpu.LastSubmission.Budget);
                Assert.AreEqual(count, gpu.LastSubmission.Splats);
                Assert.AreEqual(count, gpu.ProxyCount);
                if (channel >= 0)
                {
                    Color c = Sample();
                    Assert.Greater(c[channel], .8f, $"order={gpu.LastSubmission.Order}, x={x}, pulse={pulse}, color={c}");
                    Assert.Less(c[1 - channel], .1f);
                }
                yield return null;
            }

            yield return Order(0, false, 16, 0, isolate: true);
            yield return Order(0, false, 20, 0);
            for (int i = 0; i < 3; ++i)
            {
                yield return Order(0, true, 12);
                yield return Order(0, false, 20, 0);
            }
            // Queue the restore once, then start a second pulse before the
            // renderer gets to publish the static result. No timing assumption.
            yield return Order(0, true, 12);
            int pulse = gpu.LastSubmission.Order;
            material.SetFloat("_EffectActive", 0);
            gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default,
                20, 0, stabilizeLod: true, skipPixelEstimate: true);
            Assert.AreEqual(pulse, gpu.LastSubmission.Order);
            yield return Order(0, true, 12);
            yield return Order(0, false, 20, 0);

            yield return Order(0, true, 12);
            yield return Order(.001f, false, 20, 1);
            yield return Order(-.45f, true, 8, limit: 8);
            yield return Order(0, false, 8, 1, 8);
        }

        [UnityTest]
        public IEnumerator GameColorFollowsWorldPointsWithoutChangingOrderOrOpacity()
        {
            library.initialFile = red;
            renderer.questSplatBudget = 2;
            camera.backgroundColor = Color.clear;
            camera.fieldOfView = 60.7716f;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2 && Sample().r > .9f);
            var first = library.Current;
            int order = first.LastSubmission.Order;
            yield return null;
            yield return null;
            var baseline = Sample();
            var origin = new Vector3(0, 0, 2);
            float Luma(Color p) => .2126f * p.r + .7152f * p.g + .0722f * p.b;
            IEnumerator Probe(QuestSplatColor cue, float expected)
            {
                renderer.QuestColor = cue;
                yield return null;
                yield return null;
                var frame = Sample();
                Assert.AreEqual(baseline.a, frame.a, .0005f, "passthrough alpha");
                Assert.AreEqual(Luma(baseline), Luma(frame), .0015f, "linear luminance");
                Assert.AreEqual(.4252f * baseline.r * expected, frame.b, .002f, "blue over red");
                if (expected == 0) Assert.AreEqual(baseline, frame);
                Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_GAME_COLOR"));
                Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_GAME_PULSE"));
                Assert.AreSame(first, library.Current);
                Assert.AreEqual(order, first.LastSubmission.Order);
            }
            yield return Probe(QuestSplatColor.Global(Vector3.forward, 1), 1);
            yield return Probe(QuestSplatColor.Spot(origin, .5f, Vector3.forward, .5f), .5f);
            yield return Probe(QuestSplatColor.Spot(origin + Vector3.up * .25f, .5f, Vector3.forward, 1), .5625f);
            yield return Probe(QuestSplatColor.Spot(origin + Vector3.up * .5f, .5f, Vector3.forward, 1), 0);
            yield return Probe(QuestSplatColor.Spot(origin + Vector3.back, .25f, Vector3.forward, 1), 0);
            yield return Probe(QuestSplatColor.Global(Vector3.forward, float.NaN), 0);
            yield return Probe(default, 0);
            renderer.questSplatBudget = 1;
            renderer.QuestColor = QuestSplatColor.Spot(origin, .5f, Vector3.forward, 1);
            yield return WaitFor(() => first.LastSubmission.Budget == 1 && first.ProxyCount == 1);
            var proxy = Sample();
            Assert.Greater(proxy.b, .4f);
            renderer.QuestColor = default;
            yield return null;
            yield return null;
            var restored = Sample();
            Assert.AreEqual(restored.a, proxy.a, .001f);
            Assert.AreEqual(Luma(restored), Luma(proxy), .0015f);
            Assert.Greater(restored.r, .9f);
            Assert.AreEqual(0, restored.b);
            Assert.AreEqual(1, changes.Count);
        }

        [UnityTest]
        public IEnumerator GameColorGradesDirectionalEffectsAndPreservesShadow()
        {
            AddHarmonics(red, red);
            library.initialFile = red;
            library.useDirectionalColors = true;
            library.useDirectionalColorsInEffectsAndPortals = true;
            scene.SetActive(true);
            yield return WaitFor(() => library.UsingDirectionalColors && Sample().g > .9f);
            var first = library.Current;
            var caster = new GameObject("Color occluder");
            try
            {
                caster.transform.position = Vector3.forward * 1.5f;
                library.shadowCaster = caster.AddComponent<SphereCollider>();
                library.shadowCaster.radius = .1f;
                library.shadowDirection = Vector3.forward;
                library.shadowStrength = .5f;
                library.shadowDistance = 1f;
                renderer.QuestColor = QuestSplatColor.Global(Vector3.one, 1);
                yield return null;
                yield return null;
                var shaded = Sample();
                Assert.IsTrue(library.UsingDirectionalColors && library.UsingSphereShadow);
                Assert.AreEqual(.7152f * .5f, shaded.g, .02f);
                Assert.AreEqual(shaded.g, shaded.b, .001f);
                foreach (string effect in new[] { "Pulse", "RadialReveal", "Disintegrate", "DigitalRain", "Grow" })
                {
                    material.shader = Shader.Find("SplatXR/SplatEffect" + effect);
                    material.SetFloat("_EffectActive", 0);
                    material.SetFloat("_EffectTime", 0);
                    yield return null;
                    yield return null;
                    var gray = Sample();
                    Assert.AreEqual(.7152f, gray.r, .02f, effect);
                    Assert.AreEqual(gray.r, gray.g, .001f, effect);
                    Assert.AreEqual(gray.r, gray.b, .001f, effect);
                    Assert.IsTrue(library.UsingDirectionalColors, effect);
                    Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_GAME_COLOR"));
                    Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_GAME_PULSE"));
                }
                material.shader = Shader.Find("SplatXR/SplatEffectPulse");
                material.SetFloat("_EffectActive", 1f);
                material.SetFloat("_EffectTime", .25f);
                material.SetFloat("_InflationIntensity", .1f);
                yield return null;
                yield return null;
                var pulse = Sample();
                Assert.AreEqual(pulse.r, pulse.g, .001f);
                Assert.Greater(pulse.g, .5f);
                renderer.QuestColor = default;
                yield return null;
                yield return null;
                Assert.Greater(Sample().g, .7f);
                Assert.AreSame(first, library.Current);
            }
            finally { Object.Destroy(caster); }
        }

        private float PulseCentroid(Texture2D line, out Color center, Camera eye = null)
        {
            if (!eye) eye = camera;
            eye.Render();
            var old = RenderTexture.active;
            try
            {
                RenderTexture.active = eye.targetTexture;
                line.ReadPixels(new Rect(49, 64, 31, 1), 0, 0);
                center = line.GetPixel(15, 0);
                float mass = 0, moment = 0;
                for (int i = 0; i < 31; ++i)
                {
                    float alpha = line.GetPixel(i, 0).a;
                    mass += alpha;
                    moment += alpha * (i - 15);
                }
                Assert.Greater(mass, 1f);
                return moment / mass;
            }
            finally { RenderTexture.active = old; }
        }

        [UnityTest]
        public IEnumerator GamePulsePairKeepsTheArmedRegionUntilTheFocusMovesInside()
        {
            library.initialFile = red;
            renderer.questSplatBudget = 2;
            renderer.questFrustumPadding = 0;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            camera.orthographic = true;
            camera.orthographicSize = 1;
            camera.aspect = 1;
            var audio = scene.AddComponent<SplatAudioResponse>();
            var anchor = new GameObject("Pulse region");
            anchor.transform.SetParent(scene.transform, false);
            anchor.transform.localPosition = new Vector3(.4f, 0, 2);
            audio.focus = anchor.transform;
            audio.pulseRadius = .84f;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestPulseReady && renderer.QuestSubmittedCount == 2);
            yield return null;
            var gpu = library.Current;
            var pending = typeof(QuestSplatRenderer).GetField("pending",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var first = new QuestLocalPulse(new Vector3(.20f, 0, 2), .21f, .4f);
            var second = new QuestLocalPulse(new Vector3(.50f, 0, 2), .17f, -.4f);
            void Submit() => renderer.DrawQuest(gpu, camera, material, null, null);
            Submit();
            if (pending.GetValue(gpu) != null) FinishSelection(gpu);
            Submit();
            int expanded = gpu.LastSubmission.Order;
            for (int i = 0; i < 3; ++i)
            {
                Assert.IsTrue(audio.SetPulseFrame(first, i == 1 ? default : second));
                Submit();
                Assert.IsTrue(renderer.QuestPulseReady);
                Assert.AreEqual(first.Gain, gpu.LastSubmission.GameMotionGain);
                Assert.AreEqual(i == 1 ? 0f : second.Gain, gpu.LastSubmission.GameMotionGain2);
                Assert.IsNull(pending.GetValue(gpu), "A nested hit should not rebuild the stationary order");
                audio.ResetSignals();
                Submit();
                Assert.AreEqual(expanded, gpu.LastSubmission.Order);
                Assert.IsNull(pending.GetValue(gpu));
            }
            // A relocated, fully covered focus can release the expanded order.
            anchor.transform.localPosition = new Vector3(0, 0, 2);
            Assert.IsTrue(audio.SetPulseFrame(first, second));
            Submit();
            FinishSelection(gpu);
            Submit();
            Assert.AreNotEqual(expanded, gpu.LastSubmission.Order);
            Assert.IsTrue(renderer.QuestPulseReady);
            Assert.AreEqual(second.Gain, gpu.LastSubmission.GameMotionGain2);
        }

        [Test]
        public void GamePulsePairRegionRequiresBothCompleteRadialSupports()
        {
            var region = new QuestLocalPulse(Vector3.left, 1, 0);
            Assert.IsTrue(region.Contains(region));
            Assert.IsTrue(region.Contains(new QuestLocalPulse(Vector3.left * .5f, .5f, -.4f)));
            Assert.IsFalse(region.Contains(new QuestLocalPulse(Vector3.left * .499f, .5f, .4f)));
            Assert.IsFalse(region.Contains(new QuestLocalPulse(Vector3.left, 1.01f, .2f)));
            Assert.IsFalse(region.Contains(QuestLocalPulse.Twist(Vector3.left, .2f, .5f)));
            Assert.IsFalse(region.Contains(default));
            Assert.IsFalse(default(QuestLocalPulse).Contains(region));
        }

        [UnityTest]
        public IEnumerator GamePulsePairUsesOnlyTheKnownLiveGuardDuringALateralStep()
        {
            library.initialFile = red;
            renderer.questSplatBudget = 2;
            renderer.questFrustumPadding = 0;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            camera.orthographic = true;
            camera.orthographicSize = 1;
            camera.aspect = 1;
            var audio = scene.AddComponent<SplatAudioResponse>();
            var anchor = new GameObject("Pulse region");
            anchor.transform.SetParent(scene.transform, false);
            anchor.transform.localPosition = new Vector3(.4f, 0, 2);
            audio.focus = anchor.transform;
            audio.pulseRadius = .84f;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestPulseReady && renderer.QuestSubmittedCount == 2);
            yield return null;
            var gpu = library.Current;
            var pending = typeof(QuestSplatRenderer).GetField("pending",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            void Submit() => renderer.DrawQuest(gpu, camera, material, null, null);
            Submit();
            if (pending.GetValue(gpu) != null) FinishSelection(gpu);
            Submit();
            int order = gpu.LastSubmission.Order;
            // Keep the focus crossing the right edge. These hits fit the new
            // view, but only the first fits inside the published 15% guard.
            camera.transform.position += Vector3.right * .2f;
            var near = new QuestLocalPulse(new Vector3(.98f, 0, 2), .16f, .4f);
            var far = new QuestLocalPulse(new Vector3(1.03f, 0, 2), .16f, -.4f);
            renderer.questSortInterval = 10f;
            Assert.IsTrue(audio.SetPulseFrame(near));
            Submit();
            Assert.AreEqual(order, gpu.LastSubmission.Order);
            Assert.AreEqual(near.Gain, gpu.LastSubmission.GameMotionGain);
            Assert.IsTrue(renderer.QuestPulseReady);
            Assert.IsTrue(audio.SetPulseFrame(far));
            Submit();
            Assert.AreEqual(order, gpu.LastSubmission.Order);
            Assert.AreEqual(0, gpu.LastSubmission.GameMotionGain);
            Assert.IsFalse(renderer.QuestPulseReady);
            Assert.IsTrue(audio.SetPulseFrame(far, near));
            Submit();
            Assert.AreEqual(near.Gain, gpu.LastSubmission.GameMotionGain);
            Assert.AreEqual(0, gpu.LastSubmission.GameMotionGain2);
            Assert.IsFalse(renderer.QuestPulseReady);
            renderer.questSortInterval = 0f;
            Submit();
            FinishSelection(gpu);
            Submit();
            Assert.AreNotEqual(order, gpu.LastSubmission.Order);
            Assert.IsTrue(renderer.QuestPulseReady);
            Assert.AreEqual(far.Gain, gpu.LastSubmission.GameMotionGain);
            Assert.AreEqual(near.Gain, gpu.LastSubmission.GameMotionGain2);
        }

        [Test]
        public void GamePulsePairChecksStretchAndTravelWithoutClippingTheFirstHit()
        {
            var a = new QuestLocalPulse(Vector3.left, .01f, .9f);
            var b = new QuestLocalPulse(Vector3.right, 100f, -.9f);
            var original = a;
            Assert.IsTrue(QuestLocalPulse.TryPair(ref a, ref b));
            Assert.AreEqual(original, a);
            var tiny = new QuestLocalPulse(Vector3.right, .01f, -.9f);
            Assert.IsFalse(QuestLocalPulse.TryPair(ref a, ref tiny), "too much deformation");
            Assert.AreEqual(original, a);
            var large = new QuestLocalPulse(Vector3.left, 100f, .9f);
            Assert.IsFalse(QuestLocalPulse.TryPair(ref large, ref b), "too much displacement");
            var single = new QuestLocalPulse(Vector3.up, .6f, -1f);
            var idle = new QuestLocalPulse(Vector3.down, .1f, 0);
            original = single;
            Assert.IsTrue(QuestLocalPulse.TryPair(ref idle, ref single));
            Assert.AreEqual(original, idle);
            Assert.IsFalse(single.Armed);
            var fade = new QuestLocalPulse(Vector3.up, .6f, 1f);
            Assert.IsTrue(QuestLocalPulse.TryPair(ref idle, ref fade));
            Assert.IsFalse(idle.Armed || fade.Armed);
        }

        [UnityTest]
        public IEnumerator GamePulsePairOnlyOverridesOneFrameAndNeverChangesMusic()
        {
            var response = scene.AddComponent<SplatAudioResponse>();
            var a = new QuestLocalPulse(Vector3.left, .5f, .4f);
            var b = new QuestLocalPulse(Vector3.right, .5f, -.4f);
            response.motion = 0;
            Assert.IsFalse(response.SetPulseFrame(a, b));
            scene.SetActive(true);
            response.SetFrame(.25f, .5f, 1f, .7f);
            var tint = renderer.QuestColor;
            Assert.IsTrue(tint.Active);
            Assert.IsTrue(response.SetPulseFrame(a, b));
            Assert.AreEqual(a, renderer.QuestPulse);
            Assert.AreEqual(b, response.CurrentSecondPulse);
            Assert.IsFalse(response.SetPulseFrame(a, QuestLocalPulse.Twist(Vector3.zero, .5f, .2f)));
            Assert.IsFalse(response.SetPulseFrame(a, new QuestLocalPulse(Vector3.right, .5f, -1f)));
            response.BindToPose();
            Assert.AreEqual(a, response.CurrentPulse);
            Assert.AreEqual(b, response.CurrentSecondPulse);
            Assert.AreEqual(tint, renderer.QuestColor);
            Assert.AreEqual(.7f, response.Beat);
            Assert.IsTrue(response.SetPulseFrame(default, b));
            Assert.AreEqual(b, response.CurrentPulse);
            Assert.IsFalse(response.CurrentSecondPulse.Armed);
            Assert.IsTrue(response.SetPulseFrame(a, b));
            yield return null;
            Assert.IsFalse(response.CurrentPulse.Armed || response.CurrentSecondPulse.Armed);
            Assert.IsFalse(renderer.QuestPulse.Armed);
            response.motion = .4f;
            Assert.IsTrue(response.SetFrame(.2f, .4f, .6f, 1f));
            var normal = response.CurrentPulse;
            Assert.Greater(normal.Gain, 0);
            Assert.IsTrue(response.SetPulseFrame(default));
            Assert.IsFalse(response.CurrentPulse.Armed || response.CurrentSecondPulse.Armed);
            Assert.AreEqual(1f, response.Beat);
            Assert.AreEqual(new Vector3(.2f, .4f, .6f), response.Bands);
            yield return null;
            Assert.IsTrue(response.CurrentPulse.Armed);
            Assert.IsFalse(response.CurrentSecondPulse.Armed);
        }

        [Test]
        public void GamePulsePairCannotSurvivePauseDisableResetOrLostFocus()
        {
            var response = scene.AddComponent<SplatAudioResponse>();
            response.motion = 0;
            scene.SetActive(true);
            var a = new QuestLocalPulse(Vector3.left, .3f, .5f);
            var b = new QuestLocalPulse(Vector3.right, .3f, .5f);
            void Empty()
            {
                response.BindToPose();
                Assert.IsFalse(renderer.QuestPulse.Armed || response.CurrentSecondPulse.Armed);
            }
            Assert.IsTrue(response.SetPulseFrame(a, b));
            response.ResetSignals();
            Empty();
            Assert.IsTrue(response.SetPulseFrame(a, b));
            response.enabled = false;
            Assert.IsFalse(response.SetPulseFrame(a, b));
            response.enabled = true;
            Empty();
            Assert.IsTrue(response.SetPulseFrame(a, b));
            response.SendMessage("OnApplicationPause", true);
            Assert.IsFalse(response.SetPulseFrame(a, b));
            response.SendMessage("OnApplicationPause", false);
            Empty();
            response.focus = new GameObject("old focus").transform;
            response.focus.SetParent(scene.transform);
            Assert.IsTrue(response.SetPulseFrame(a, b));
            Assert.IsTrue(response.SetBandFrame(1, .5f, .25f));
            Object.DestroyImmediate(response.focus.gameObject);
            Assert.IsFalse(response.SetPulseFrame(a, b));
            response.focus = null;
            Empty();
            Assert.AreEqual(Vector3.zero, response.Bands);
        }

        private static readonly string[] FieldCases = { "rain", "dust", "dustFine", "vortex", "visibility", "target", "idle", "heart", "hands" };

        [UnityTest]
        public IEnumerator FieldKeepsGeometryAndCompositeInSync([ValueSource(nameof(FieldCases))] string check)
        {
            if (QualitySettings.activeColorSpace != ColorSpace.Linear)
                Assert.Ignore("The display-space composite requires a linear project.");
            camera.enabled = false;
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            var center = new Vector3(0, 0, 4);
            var positions = new[] { center };
            using var gpu = new QuestSplatRenderer(material, 1, true, null);
            Assert.IsTrue(gpu.Prepare(default, positions, new[] { Vector3.one * .5f }, new[] { 1f },
                new[] { new Vector3(.0576f, 0, 0) }, new[] { new Vector3(.000625f, 0, .000625f) }, 0));
            var pass = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            var tex = new Texture2D(129, 129, TextureFormat.RGBA32, false, true);
            RenderTexture other = null;
            var prior = RenderTexture.active;
            void Submit(QuestFieldPattern mode, double time, QuestLocalPulse hit = default,
                QuestLocalPulse second = default, float originX = 0f)
            {
                var field = QuestSplatField.Sample(mode, center + originX * Vector3.right, time, Vector3.one, 1f);
                gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default, 0, 0,
                    scanComposite: pass, gameColor: default(QuestSplatColor).WithField(field), gamePulse: hit,
                    secondPulse: second);
            }
            Color32[] Capture()
            {
                camera.Render();
                RenderTexture.active = camera.targetTexture;
                tex.ReadPixels(new Rect(0, 0, 129, 129), 0, 0, false);
                RenderTexture.active = prior;
                return tex.GetPixels32();
            }
            try
            {
                Submit(QuestFieldPattern.Off, 0);
                FinishSelection(gpu);
                Submit(QuestFieldPattern.Off, 0);
                Assert.IsTrue(gpu.LastSubmission.ScanPass);
                var rest = Capture();
                int mid = 64 * 129 + 64;
                Assert.Greater(rest[mid].a, 128);
                if (check == "vortex")
                {
                    Submit(QuestFieldPattern.Vortex, 1);
                    var moved = Capture();
                    // At the origin a 1 mm x step maps to roughly (.78, 1.32) mm.
                    // The long axis of the Gaussian should follow those two points.
                    double xx = 0, yy = 0, xy = 0;
                    for (int i = 0; i < moved.Length; ++i)
                    {
                        int x = i % 129 - 64, y = i / 129 - 64;
                        xx += x * x * moved[i].a;
                        yy += y * y * moved[i].a;
                        xy += x * y * moved[i].a;
                    }
                    Assert.That(yy / xx, Is.InRange(2.2, 3.3));
                    Assert.That(System.Math.Abs(xy / xx), Is.InRange(1.40, 1.90));
                }
                else if (check == "rain" || check == "dust" || check == "dustFine")
                {
                    var mode = check == "rain" ? QuestFieldPattern.Rain : QuestFieldPattern.PixelDust;
                    // In cell (0,0,0), seed.x = 284/1024, seed.y < .5.
                    double wrap = (1 - 284 / 1024.0) * 4;
                    double delta = check == "dustFine" ? .00001 : .002;
                    Submit(mode, wrap - delta);
                    var a = Capture()[mid];
                    Submit(mode, wrap + delta);
                    var b = Capture()[mid];
                    Assert.AreEqual(mode, gpu.LastSubmission.GameField);
                    Assert.Greater(a.a, 230, "before wrap");
                    Assert.Greater(b.a, 230, "after wrap");
                    Assert.LessOrEqual(System.Math.Abs(a.r - b.r) + System.Math.Abs(a.g - b.g) +
                        System.Math.Abs(a.b - b.b), 3, "visible color step at the cell's wrap");
                }
                else if (check == "heart")
                {
                    // Equal radii contract together. Their colors should travel
                    // across the room instead of brightening in perfect unison.
                    Vector3 Pigment(Color32[] view)
                    {
                        Vector3 sum = default;
                        float alpha = 0;
                        foreach (var p in view)
                        {
                            alpha += p.a;
                            sum += new Vector3(p.r, p.g, p.b);
                        }
                        Assert.Greater(alpha, 2000);
                        return sum / alpha;
                    }
                    Submit(QuestFieldPattern.Heartbeat, .33, originX: -1);
                    Vector3 left = Pigment(Capture());
                    Submit(QuestFieldPattern.Heartbeat, .33, originX: 1);
                    Vector3 right = Pigment(Capture());
                    Assert.Greater((left - right).magnitude, .15f, "a crest and a trough at equal radii");
                }
                else if (check == "hands")
                {
                    // Geometric gains cancel for the same support, but both
                    // color accents must survive while a field remains active.
                    var a = new QuestLocalPulse(center, .34f, .4f, Vector3.right, 1);
                    var b = new QuestLocalPulse(center, .34f, -.4f, Vector3.up, 1);
                    Assert.IsTrue(QuestLocalPulse.TryPair(ref a, ref b));
                    Assert.AreNotEqual(0, b.Gain);
                    Submit(QuestFieldPattern.Heartbeat, .12);
                    var solo = Capture();
                    Submit(QuestFieldPattern.Heartbeat, .12, a, b);
                    // The single test splat has no LoD tree. A radial contact
                    // needs a padded selection even at the center of the image.
                    if (!gpu.SubmittedPulse(a, b))
                    {
                        FinishSelection(gpu);
                        Submit(QuestFieldPattern.Heartbeat, .12, a, b);
                    }
                    Assert.IsTrue(gpu.SubmittedPulse(a, b));
                    var pair = Capture();
                    Assert.AreEqual(QuestFieldPattern.Heartbeat, gpu.LastSubmission.GameField);
                    Assert.Greater(System.Math.Abs(pair[mid].g - solo[mid].g) +
                        System.Math.Abs(pair[mid].b - solo[mid].b), 5, "both hands must reach the field");
                    Submit(QuestFieldPattern.Heartbeat, .12, b, a);
                    CollectionAssert.AreEqual(pair, Capture(), "a pair is independent of hand order");
                    Submit(QuestFieldPattern.Heartbeat, .12);
                    CollectionAssert.AreEqual(solo, Capture(), "contacts cannot leak into the field alone");
                }
                else if (check == "idle")
                {
                    Submit(QuestFieldPattern.Tide, 1, QuestLocalPulse.Twist(center, .5f, 0));
                    Assert.AreEqual(QuestFieldPattern.Tide, gpu.LastSubmission.GameField);
                }
                else
                {
                    gpu.Fragments = new QuestFieldFragments(Shader.Find(QuestFieldFragments.Name), positions, 1, Vector3.zero);
                    Submit(QuestFieldPattern.VoxelWave, .75);
                    Assert.AreEqual(1, gpu.LastSubmission.FragmentCount);
                    Assert.IsTrue(gpu.LastSubmission.ScanPass);
                    if (check == "target")
                    {
                        other = new RenderTexture(target.descriptor);
                        other.Create();
                        camera.targetTexture = other;
                    }
                    else
                    {
                        material.SetFloat("_Transparency", 0);
                        Submit(QuestFieldPattern.VoxelWave, .75);
                        Assert.Zero(gpu.LastSubmission.FragmentCount);
                    }
                    Assert.IsFalse(System.Array.Exists(Capture(), p => p.a != 0), "stray pieces without scan");
                }
            }
            finally
            {
                RenderTexture.active = prior;
                camera.targetTexture = target;
                if (other) Object.Destroy(other);
                Object.Destroy(tex);
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator MusicAimReportsTheSourceIdAndExpiresWithThePreparedScan()
        {
            library.initialFile = red;
            scene.SetActive(true);
            // QuestSplatData reflects X at import. Aim in the renderer local coordinate system.
            var ray = new Ray(Vector3.zero, new Vector3(-.6f, 0, 2));
            bool Aim(out Vector3 point, out int id) => library.TryFindFieldAnchor(ray, .9f, 8, 3, out point, out id);
            Assert.IsFalse(Aim(out _, out _));
            yield return WaitFor(() => library.Current != null);
            Assert.IsFalse(Aim(out _, out _));
            var shader = Shader.Find("SplatXR/QuestFieldFragments");
            Assert.AreEqual(2, library.PrepareFieldFragments(shader, Vector3.zero));
            Assert.IsTrue(Aim(out var hit, out int source));
            Assert.AreEqual(1, source, "the package reverses the slot order");
            Assert.AreEqual(new Vector3(-.6f, 0, 2), hit);
            Assert.IsTrue(library.TryFindFieldAnchor(new Ray(Vector3.zero, Vector3.forward),
                .8f, 8, 3, out hit, out source));
            Assert.AreEqual(0, source);
            Assert.AreEqual(new Vector3(0, 0, 2), hit);
            Assert.IsFalse(library.TryFindFieldAnchor(new Ray(Vector3.zero, Vector3.up),
                .8f, 8, 3, out hit, out source));
            Assert.AreEqual(Vector3.zero, hit);
            Assert.AreEqual(-1, source);
            var straight = new Ray(Vector3.zero, Vector3.forward);
            Assert.IsTrue(library.TryFindFieldAnchor(straight, .8f, 8, 20, p => p.x < -.5f,
                out hit, out source));
            Assert.AreEqual(1, source);
            Assert.AreEqual(new Vector3(-.6f, 0, 2), hit);
            Assert.IsFalse(library.TryFindFieldAnchor(straight, .8f, 8, 20, p => p.z > 3,
                out hit, out source));
            Assert.AreEqual(Vector3.zero, hit);
            Assert.AreEqual(-1, source);
            Assert.IsFalse(library.TryFindFieldAnchor(straight, .8f, 8, 20, p =>
            {
                library.ClearFieldFragments();
                return true;
            }, out hit, out source), "retired fragments cannot publish a result");
            Assert.AreEqual(Vector3.zero, hit);
            Assert.AreEqual(-1, source);
            Assert.IsFalse(Aim(out _, out _));
            Assert.AreEqual(2, library.PrepareFieldFragments(shader, Vector3.zero));
            library.LoadScene(green);
            Assert.IsTrue(library.IsLoading);
            Assert.IsFalse(Aim(out _, out _), "never issue a new anchor from a retiring scan");
            yield return WaitFor(() => library.CurrentFile == green);
            Assert.IsFalse(Aim(out _, out _));
        }

        private static MaterialPropertyBlock LaunchBlock(QuestFieldFragments parts,
            QuestFieldPattern mode, double beat, float opacity, bool emitter)
        {
            var field = QuestSplatField.Sample(mode, new Vector3(.3f, .1f, 4), beat, Vector3.one, 1);
            return LaunchBlock(parts, field.WithEmitter(emitter), opacity);
        }

        private static MaterialPropertyBlock LaunchBlock(QuestFieldFragments parts,
            QuestSplatField field, float opacity = 1f)
        {
            var block = new MaterialPropertyBlock();
            block.SetVector("_SplatFieldOrigin", field.Origin);
            block.SetVector("_SplatFieldSignal", field.Signal);
            block.SetVector("_SplatFieldClock", field.Clock);
            block.SetVector("_SplatFieldCool", field.Cool);
            block.SetVector("_SplatFieldMid", field.Mid);
            block.SetVector("_SplatFieldWarm", field.Warm);
            block.SetVector("_SplatFieldEye", new Vector4(0, 0, 0, 1));
            block.SetMatrix("_SplatLocalToWorld", Matrix4x4.identity);
            parts.Bind(block, 1, field.Pattern, opacity, field.HasEmitter);
            return block;
        }

        private static Vector3[] LaunchGrid()
        {
            var points = new Vector3[17 * 13];
            for (int i = 0; i < points.Length; ++i)
                points[i] = new Vector3((i % 17 - 8) * .23f, (i / 17 - 6) * .25f, 3.8f);
            return points;
        }

        private Color[] LaunchImage(CommandBuffer commands, Texture2D image)
        {
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            camera.backgroundColor = Color.clear;
            camera.cullingMask = 0;
            camera.fieldOfView = 60;
            var old = RenderTexture.active;
            const CameraEvent stage = CameraEvent.AfterForwardOpaque;
            camera.AddCommandBuffer(stage, commands);
            try
            {
                camera.Render();
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0, false);
                return image.GetPixels();
            }
            finally
            {
                RenderTexture.active = old;
                camera.RemoveCommandBuffer(stage, commands);
            }
        }

        [TestCase(QuestFieldPattern.VoxelWave, false)]
        [TestCase(QuestFieldPattern.Fireworks, true)]
        public void SubByteFragmentsDoNotBleedIntoTransparentPixels(QuestFieldPattern mode, bool emitter)
        {
            var points = LaunchGrid();
            using var parts = new QuestFieldFragments(Shader.Find(QuestFieldFragments.Name),
                points, points.Length, Vector3.zero);
            using var commands = new CommandBuffer();
            var image = new Texture2D(target.width, target.height, TextureFormat.RGBAFloat, false, true);
            try
            {
                float Peak(float opacity)
                {
                    commands.Clear();
                    parts.Queue(commands, LaunchBlock(parts, mode, 1.36, opacity, emitter));
                    float peak = 0;
                    foreach (var c in LaunchImage(commands, image))
                        peak = Mathf.Max(peak, Mathf.Max(c.a, Mathf.Max(c.r, Mathf.Max(c.g, c.b))));
                    return peak;
                }
                // Read back float output before quantization can hide a tiny
                // source. In an sRGB 8-bit layer RGB can survive zero alpha.
                Assert.Greater(Peak(1), .1f);
                Assert.Greater(Peak(1.0f / 255), .5f / 255);
                Assert.Zero(Peak(.49f / 255));
            }
            finally { Object.Destroy(image); }
        }

#if UNITY_EDITOR
        private static bool ProjectionBackend => SystemInfo.supportsComputeShaders &&
            (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Vulkan ||
             SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11);

        private static ComputeShader LoadProjectionShader()
        {
            string path = UnityEditor.AssetDatabase.GUIDToAssetPath("df7104a321fe4977b634b76f242af262");
            Assert.IsNotEmpty(path, "Missing the optional SplatXR projection compute asset.");
            var compute = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
            Assert.IsNotNull(compute);
            return compute;
        }

        [Test]
        public void ProjectionKernelsAndLateCameraColumnsPreserveSignedValues()
        {
            if (!ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            var compute = LoadProjectionShader();
            foreach (var group in new[] {
                "Base", "Flow", "Cells", "Orbit", "Burst",
                "Mechanics", "Nature", "Optics", "Stage", "Sculpture",
                "Resonance", "Studio", "Canvas", "Kinetic", "Earth",
                "Space", "Swarm", "Band", "Illusion", "City",
                "Physics" })
            foreach (var layout in new[] { "", "Paged" })
            {
                string name = "SplatXRProjectV3" + group + layout;
                Assert.IsTrue(compute.HasKernel(name), name);
                int kernel = compute.FindKernel(name);
                Assert.IsTrue(compute.IsSupported(kernel), name);
                compute.GetKernelThreadGroupSizes(kernel, out uint x, out uint y, out uint z);
                Assert.AreEqual(64, x);
                Assert.AreEqual(1, y);
                Assert.AreEqual(1, z);
            }
            var eyeShader = Shader.Find("Hidden/SplatXR/QuestScanEyes");
            var outputShader = Shader.Find("Hidden/SplatXR/QuestScanPrepared");
            Assert.IsTrue(eyeShader && eyeShader.isSupported);
            Assert.IsTrue(outputShader && outputShader.isSupported);
            var draw = new Material(outputShader);
            try { Assert.AreEqual("3", draw.GetTag("SplatXRProjectionLayout", false)); }
            finally { Object.Destroy(draw); }
            var capture = new Material(eyeShader);
            var eyes = new RenderTexture(9, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear)
            {
                dimension = TextureDimension.Tex2DArray, volumeDepth = 2,
                filterMode = FilterMode.Point, useMipMap = false, autoGenerateMips = false
            };
            var read = new Texture2D(9, 1, TextureFormat.RGBAFloat, false, true);
            using var commands = new CommandBuffer();
            var prior = RenderTexture.active;
            const CameraEvent stage = CameraEvent.BeforeForwardAlpha;
            camera.enabled = false;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            try
            {
                Assert.IsTrue(eyes.Create());
                commands.SetRenderTarget(new RenderTargetIdentifier(eyes, 0, CubemapFace.Unknown, 0));
                commands.ClearRenderTarget(false, true, Color.magenta);
                commands.DrawProcedural(Matrix4x4.identity, capture, 0, MeshTopology.Triangles, 54, 1);
                commands.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                camera.AddCommandBuffer(stage, commands);
                // The same recording must read the pose at draw time, after it was queued.
                for (int i = 0; i < 2; i++)
                {
                    camera.transform.SetPositionAndRotation(new Vector3(3.5f - 7 * i, -1.6f, .8f),
                        Quaternion.Euler(13, 27 - 54 * i, -18));
                    var projection = Matrix4x4.Perspective(63 + 11 * i, 1.21f, .09f, 85);
                    projection.m02 = .13f * (1 - 2 * i);
                    projection.m12 = -.07f;
                    camera.projectionMatrix = projection;
                    camera.Render();
                    var device = GL.GetGPUProjectionMatrix(projection, true);
                    Graphics.SetRenderTarget(eyes, 0, CubemapFace.Unknown, 0);
                    read.ReadPixels(new Rect(0, 0, 9, 1), 0, 0, false);
                    RenderTexture.active = prior;
                    for (int column = 0; column < 9; column++)
                    {
                        Vector4 expected = column < 4 ? device.GetColumn(column) :
                            column < 8 ? camera.worldToCameraMatrix.GetColumn(column - 4) :
                            projection.GetColumn(1);
                        Vector4 observed = read.GetPixel(column, 0);
                        Assert.Less((observed - expected).magnitude, 1e-4f,
                            $"Pose {i} column {column}, expected {expected:F5}, got {observed:F5}");
                    }
                }
            }
            finally
            {
                camera.RemoveCommandBuffer(stage, commands);
                RenderTexture.active = prior;
                eyes.Release();
                Object.Destroy(eyes);
                Object.Destroy(read);
                Object.Destroy(capture);
            }
        }

        [UnityTest]
        public IEnumerator MixedHandsAndLightCannotBypassAnUnavailableSafetyField()
        {
            library.initialFile = red;
            var response = scene.AddComponent<SplatAudioResponse>();
            response.motion = 0f;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2);
            var preset = QuestEffectMix.Create();
            preset.Lighting = QuestMixLight.Shell;
            Assert.IsTrue(preset.TrySample(Vector3.forward, 2, Vector3.one, 1, out var mix));
            var hit = new QuestLocalPulse(Vector3.forward * 2f, .17f, .3f, Vector3.one, 1f);
            Assert.IsTrue(response.SetMixFrame(mix, hit, hit));
            Assert.IsTrue(response.CurrentPulse.Armed && response.CurrentSecondPulse.Armed);
            var color = renderer.QuestColor;
            Assert.AreEqual(2f, color.Field.QuietRadius);
            Assert.AreEqual(QuestFieldPattern.Off, color.Field.Pattern);
            Assert.IsTrue(color.Wave.Active && color.Field.Active);
            camera.orthographic = true;
            camera.orthographicSize = 1;
            var gpu = library.Current;
            renderer.DrawQuest(gpu, camera, material, null, null);
            var draw = gpu.LastSubmission;
            Assert.AreEqual(Time.frameCount, draw.Frame);
            Assert.IsFalse(draw.GameWave || draw.GameColor);
            Assert.AreEqual(0, draw.GameMotionGain);
            Assert.AreEqual(0, draw.GameMotionGain2);
            yield return null;
            response.BindToPose();
            Assert.IsFalse(renderer.QuestColor.Active || response.CurrentPulse.Armed || response.CurrentSecondPulse.Armed);
        }

        [Test]
        public void MixedWriterUsesThePublishedOrderAndRejectsOversize()
        {
            if (!ProjectionBackend) Assert.Ignore("No compute backend for mixed paint.");
            var compute = LoadProjectionShader();
            var origin = new Vector3(.5f, .2f, 4f);
            var field = QuestSplatField.Sample(QuestFieldPattern.VoxelWave, origin, 3.25, Vector3.one, .8f)
                .WithPainting(QuestFieldPattern.Oil, Vector3.one, 1f)
                .WithInfluence(origin, .5f).WithQuietZone();
            var properties = new MaterialPropertyBlock();
            properties.SetVector("_SplatFieldOrigin", field.Origin);
            properties.SetVector("_SplatFieldEye", new Vector4(0, 0, 0, 1));
            properties.SetVector("_SplatQuietZone", new Vector4(0, 1, 0, 2));
            properties.SetInteger("_SplatOrderCount", 3);
            properties.SetInteger("_SplatPageSize", 1);
            var records = new QuestPackedSplatData[3];
            for (int i = 0; i < records.Length; ++i)
            {
                records[i] = new QuestPackedSplatData(new QuestSplatData(
                    new Vector4(origin.x + i, origin.y, origin.z, .8f),
                    new Vector3(.13f, .84f, .39f), new Vector3(.001f, 0, 0), new Vector3(.002f, 0, .003f)));
            }
            var keys = new[] { 2, 0, 1 };
            using var order = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, 4);
            order.SetData(keys);
            uint[] previous = null;
            foreach (int pageCount in new[] { 1, 3 })
            {
                var pages = new GraphicsBuffer[pageCount];
                try
                {
                    for (int i = 0; i < pageCount; ++i)
                    {
                        pages[i] = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                            3 / pageCount, QuestPackedSplatData.Stride);
                        pages[i].SetData(records, i, 0, 3 / pageCount);
                    }
                    using var small = QuestPaintLayer.Create(compute, pages, 2);
                    Assert.IsNotNull(small);
                    Assert.IsNull(small.Prepare(field, properties, 1f, order));
                    using var writer = QuestPaintLayer.Create(compute, pages, 3);
                    Assert.IsNotNull(writer);
                    var output = writer.Prepare(field, properties, 1f, order);
                    Assert.IsNotNull(output);
                    var words = new uint[9];
                    output.GetData(words);
                    for (int i = 0; i < 3; ++i)
                    {
                        Assert.AreEqual(keys[i], words[i]);
                        Assert.AreEqual(i == 1 ? 255 : 0, words[i + 3] >> 24);
                        if (i != 1) Assert.AreEqual(0, words[i + 6] >> 16);
                    }
                    if (previous != null) CollectionAssert.AreEqual(previous, words);
                    previous = words;
                    var canvas = field.WithPainting(QuestFieldPattern.Fauve, Vector3.one, .1f, .5f);
                    var other = new uint[9];
                    writer.Prepare(canvas, properties, 1f, order).GetData(other);
                    Assert.AreEqual(128, other[4] >> 24);
                    Assert.AreNotEqual(words[4] & 0xFFFFFFu, other[4] & 0xFFFFFFu);
                    properties.SetVector("_SplatQuietZone", new Vector4(0, 1, 0, 6));
                    writer.Prepare(canvas, properties, 1f, order).GetData(other);
                    Assert.AreEqual(0, other[7] >> 16);
                    properties.SetVector("_SplatQuietZone", new Vector4(0, 1, 0, 2));
                }
                finally
                {
                    foreach (var page in pages) page?.Dispose();
                }
            }
        }

        [UnityTest]
        public IEnumerator OilKeepsBlackSurfacesDarkOnBothRenderPaths()
        {
            if (!ProjectionBackend || QualitySettings.activeColorSpace != ColorSpace.Linear)
                Assert.Ignore("A linear project with a projection backend is required.");
            var compute = LoadProjectionShader();
            var pass = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            library.initialFile = Create(red + "-black.sxrq", Vector3.zero);
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2);
            var gpu = library.Current;
            camera.enabled = false;
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            Assert.IsTrue(library.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"),
                compute, Shader.Find("Hidden/SplatXR/QuestScanPrepared"), 2));
            Assert.IsTrue(library.PreparePaintLayer(compute, 2));
            const int w = 488;
            var wide = new RenderTexture(w, w, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var image = new Texture2D(w, w, TextureFormat.RGBA32, false, true);
            var prior = RenderTexture.active;
            try
            {
                camera.targetTexture = wide;
                Assert.IsTrue(wide.Create());
                var oil = QuestSplatField.Sample(QuestFieldPattern.Oil, Vector3.forward * 2f,
                    1.36, Vector3.one, 1f);
                int peak = 0;
                foreach (var shared in new[] { false, true })
                {
                    library.UseScanProjection = shared;
                    gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default, 0, 0,
                        trimEdges: true, denseProxies: true, scanComposite: pass, isolatedScanSide: 400,
                        gameColor: default(QuestSplatColor).WithField(oil));
                    Assert.AreEqual(shared, gpu.LastSubmission.PreparedProjection);
                    Assert.AreEqual(QuestFieldPattern.Oil, gpu.LastSubmission.GamePainting);
                    camera.Render();
                    RenderTexture.active = wide;
                    image.ReadPixels(new Rect(0, 0, image.width, image.height), 0, 0, false);
                    RenderTexture.active = prior;
                    var pixels = image.GetPixels32();
                    Assert.IsTrue(System.Array.Exists(pixels, p => p.a > 32), "missing surface");
                    foreach (var p in pixels)
                        peak = Mathf.Max(peak, Mathf.Max(p.r, Mathf.Max(p.g, p.b)));
                }
                Assert.LessOrEqual(peak, 1, "oil added light to black geometry");
            }
            finally
            {
                RenderTexture.active = prior;
                camera.targetTexture = target;
                wide.Release();
                Object.Destroy(wide);
                Object.Destroy(image);
            }
        }

        [UnityTest]
        public IEnumerator MixedPaintMatchesBothRenderPathsAndClearsWithoutAnOrderChange()
        {
            if (!ProjectionBackend || QualitySettings.activeColorSpace != ColorSpace.Linear)
                Assert.Ignore("A linear project with a projection backend is required.");
            var compute = LoadProjectionShader();
            var pass = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            Assert.IsFalse(library.PreparePaintLayer(compute, 2));
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2);
            var gpu = library.Current;
            camera.enabled = false;
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            Assert.IsTrue(library.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"),
                compute, Shader.Find("Hidden/SplatXR/QuestScanPrepared"), 2));
            Assert.IsFalse(library.PreparePaintLayer(null, 2));
            Assert.IsFalse(library.PreparePaintLayer(LoadFlightShader(), 2));
            Assert.IsFalse(library.PreparePaintLayer(compute, 0));
            Assert.IsFalse(library.PreparePaintLayer(compute, int.MaxValue));
            const int w = 488;
            var wide = new RenderTexture(w, w, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var checker = new Texture2D(w, w, TextureFormat.RGBA32, false, true);
            var prior = RenderTexture.active;
            Color32[] Draw(QuestSplatField field, bool shared, QuestFieldPattern wantPaint)
            {
                library.UseScanProjection = shared;
                gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default, 0, 0,
                    trimEdges: true, denseProxies: true, scanComposite: pass, isolatedScanSide: 400,
                    gameColor: default(QuestSplatColor).WithField(field));
                var draw = gpu.LastSubmission;
                Assert.AreEqual(shared, draw.PreparedProjection);
                Assert.AreEqual(field.Pattern, draw.GameField);
                Assert.AreEqual(wantPaint, draw.GamePainting);
                camera.Render();
                RenderTexture.active = wide;
                checker.ReadPixels(new Rect(0, 0, w, w), 0, 0, false);
                RenderTexture.active = prior;
                return checker.GetPixels32();
            }
            try
            {
                camera.targetTexture = wide;
                Assert.IsTrue(wide.Create());
                var motion = QuestSplatField.Sample(QuestFieldPattern.VoxelWave, Vector3.forward * 2,
                    1.36, new Vector3(.9f, .8f, .7f), .95f).WithQuietZone(.1f);
                var oil = motion.WithPainting(QuestFieldPattern.Oil, Vector3.one, .5f);
                var baseline = Draw(motion, true, QuestFieldPattern.Off);
                Assert.IsTrue(System.Array.Exists(baseline, p => p.a > 32));
                Assert.IsTrue(System.Linq.Enumerable.SequenceEqual(baseline, Draw(oil, true, QuestFieldPattern.Off)));
                Assert.IsTrue(library.PreparePaintLayer(compute, 2));
                Assert.IsFalse(library.PreparePaintLayer(compute, 2));
                int order = gpu.LastSubmission.Order;
                for (int id = 61; id <= 80; ++id)
                {
                    var style = (QuestFieldPattern)id;
                    var both = motion.WithPainting(style, Vector3.one, .5f);
                    var direct = Draw(both, false, style);
                    var shared = Draw(both, true, style);
                    long delta = 0, change = 0;
                    for (int i = 0; i < shared.Length; ++i)
                    {
                        Color32 a = direct[i], b = shared[i], c = baseline[i];
                        delta += Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) +
                            Mathf.Abs(a.b - b.b) + Mathf.Abs(a.a - b.a);
                        change += Mathf.Abs(b.r - c.r) + Mathf.Abs(b.g - c.g) + Mathf.Abs(b.b - c.b);
                    }
                    Assert.Greater(change, 1000, "missing pigment " + id);
                    Assert.Less(delta / (4.0 * shared.Length), .05, "direct versus shared " + id);
                }
                Assert.IsTrue(System.Linq.Enumerable.SequenceEqual(baseline, Draw(motion, true, QuestFieldPattern.Off)));
                Assert.AreEqual(order, gpu.LastSubmission.Order);
                Draw(QuestSplatField.Sample(QuestFieldPattern.Oil, Vector3.forward * 2, 2, default, 0),
                    true, QuestFieldPattern.Oil);
            }
            finally
            {
                camera.targetTexture = target;
                RenderTexture.active = prior;
                wide.Release();
                Object.Destroy(wide);
                Object.Destroy(checker);
            }
            camera.enabled = true;
            library.LoadScene(green);
            yield return WaitFor(() => !library.IsLoading && library.Current != null && library.Current != gpu);
            Assert.IsTrue(library.PreparePaintLayer(compute, 2));
        }

        [UnityTest]
        public IEnumerator PassagePreservesBothPathsAndCanBridgeAnEmptyScan()
        {
            if (!ProjectionBackend || QualitySettings.activeColorSpace != ColorSpace.Linear)
                Assert.Ignore("A linear project with a projection backend is required.");
            var compute = LoadProjectionShader();
            var pass = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            camera.transform.position = Vector3.back * 2f;
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2);
            var gpu = library.Current;
            camera.enabled = false;
            Assert.IsTrue(library.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"),
                compute, Shader.Find("Hidden/SplatXR/QuestScanPrepared"), 2));
            const int w = 488;
            var wide = new RenderTexture(w, w, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var checker = new Texture2D(w, w, TextureFormat.RGBA32, false, true);
            var prior = RenderTexture.active;
            Vector3 eye = camera.transform.position;
            Color32[] Capture()
            {
                camera.Render();
                RenderTexture.active = wide;
                checker.ReadPixels(new Rect(0, 0, w, w), 0, 0, false);
                RenderTexture.active = prior;
                return checker.GetPixels32();
            }
            Color32[] Draw(float phase, bool shared, bool inject = false)
            {
                library.UseScanProjection = shared;
                var field = phase < 0 ? default : QuestSplatField.Passage(eye, 63.98, phase, .9f, .8f);
                var color = inject ? QuestSplatColor.Global(Vector3.up, 1f) : default;
                var pulse = inject ? new QuestLocalPulse(Vector3.forward * 2f, .5f, .6f) : default;
                gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default, 0, 0,
                    trimEdges: true, denseProxies: true, scanComposite: pass, isolatedScanSide: 400,
                    gameColor: color.WithField(field), gamePulse: pulse);
                var draw = gpu.LastSubmission;
                Assert.IsTrue(draw.ScanPass);
                Assert.AreEqual(shared, draw.PreparedProjection);
                Assert.AreEqual(phase >= 0, draw.Passage);
                Assert.AreEqual(Mathf.Max(phase, 0f), draw.PassagePhase);
                Assert.AreEqual(field.Pattern, draw.GameField);
                Assert.AreEqual(QuestFieldPattern.Off, draw.GamePainting);
                Assert.AreEqual(0, draw.FragmentCount);
                Assert.AreEqual(0, draw.GameMotionGain);
                Assert.IsFalse(draw.GameWave || draw.GameTwist || gpu.UsingLocalPulse);
                return Capture();
            }
            long Difference(Color32[] a, Color32[] b)
            {
                long diff = 0;
                for (int i = 0; i < a.Length; ++i)
                    diff += Mathf.Abs(a[i].r - b[i].r) + Mathf.Abs(a[i].g - b[i].g) +
                        Mathf.Abs(a[i].b - b[i].b) + Mathf.Abs(a[i].a - b[i].a);
                return diff;
            }
            try
            {
                camera.targetTexture = wide;
                Assert.IsTrue(wide.Create());
                var normal = Draw(-1f, false);
                Assert.IsTrue(System.Array.Exists(normal, p => p.a > 32));
                foreach (bool prepared in new[] { false, true })
                {
                    var before = Draw(-1f, prepared);
                    Assert.AreEqual(0, Difference(before, Draw(0f, prepared, true)), "intact");
                    var half = Draw(.52f, prepared);
                    Assert.Greater(Difference(before, half), 1000, "transition");
                    Assert.IsTrue(System.Array.Exists(half, p => p.a > 16));
                    Assert.AreEqual(0, Difference(half, Draw(.52f, prepared, true)), "stale pulse or tint");
                    var hidden = Draw(1f, prepared);
                    Assert.IsFalse(System.Array.Exists(hidden, p => p.a > 0 || p.r > 0 || p.g > 0 || p.b > 0));
                    Assert.AreEqual(0, Difference(before, Draw(-1f, prepared)), "restore");
                }
                Assert.Less(Difference(Draw(.52f, false), Draw(.52f, true)) / (4.0 * w * w), .05);
                Draw(1f, true);
                var clock = new PassageClock();
                Assert.IsTrue(clock.Begin(60));
                using var ribbon = new PassageRibbon(Shader.Find("Hidden/SplatXR/PassageRibbon"));
                Assert.IsFalse(ribbon.Draw(camera, eye, eye, clock.Frame));
                for (int i = 1; i <= 192; ++i)
                    Assert.IsTrue(clock.Advance(60 + i / 48.0, .9f, .8f));
                Assert.AreEqual(PassageStage.Covered, clock.Stage);
                Assert.IsTrue(ribbon.Draw(camera, eye, eye, clock.Frame));
                var glow = Capture();
                Assert.IsTrue(System.Array.Exists(glow, p => p.g > 16 && p.b > 16), "missing bridge");
            }
            finally
            {
                camera.targetTexture = target;
                RenderTexture.active = prior;
                wide.Release();
                Object.Destroy(wide);
                Object.Destroy(checker);
            }
        }

        [UnityTest]
        public IEnumerator PreparedScanMatchesAllFieldsAndReturnsToVertexDrawing()
        {
            if (QualitySettings.activeColorSpace != ColorSpace.Linear)
                Assert.Ignore("The display-space composite requires a linear project.");
            var compute = LoadProjectionShader();
            var eyes = Shader.Find("Hidden/SplatXR/QuestScanEyes");
            var output = Shader.Find("Hidden/SplatXR/QuestScanPrepared");
            var pass = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            Assert.IsFalse(library.PrepareScanProjection(eyes, compute, output, 2));
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2);
            camera.enabled = false;
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            var gpu = library.Current;
            Assert.IsFalse(library.UseScanProjection);
            if (!ProjectionBackend)
            {
                Assert.IsFalse(library.PrepareScanProjection(eyes, compute, output, 2));
                yield break;
            }
            Assert.IsFalse(library.PrepareScanProjection(output, compute, eyes, 2));
            Assert.IsFalse(library.PrepareScanProjection(eyes, LoadFlightShader(), output, 2));
            Assert.IsFalse(library.PrepareScanProjection(eyes, compute, output, 0));
            Assert.IsFalse(library.PrepareScanProjection(eyes, compute, output, int.MaxValue));
            Assert.IsTrue(library.PrepareScanProjection(eyes, compute, output, 2));
            Assert.IsTrue(library.UseScanProjection);
            Assert.IsFalse(library.PrepareScanProjection(eyes, compute, output, 1));
            const int w = 601, h = 572;
            var wide = new RenderTexture(w, h, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var checker = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
            var prior = RenderTexture.active;
            void Submit(int pattern, bool wantPairs, int side = 482, bool trim = true, bool dense = true,
                bool filterThin = false, bool correct = false, float backdrop = 0f)
            {
                var field = pattern == 0 ? default : QuestSplatField.Sample((QuestFieldPattern)pattern,
                    Vector3.forward * 2, 1.36, new Vector3(.9f, .8f, .7f), .95f);
                gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default, 0, 0,
                    trimEdges: trim, denseProxies: dense, scanComposite: pass, isolatedScanSide: side,
                    filterThinSplats: filterThin, correctSplatShape: correct, backdropStart: backdrop,
                    gameColor: default(QuestSplatColor).WithField(field));
                var draw = gpu.LastSubmission;
                Assert.AreEqual(wantPairs, draw.PreparedProjection, "pattern " + pattern);
                Assert.AreEqual((QuestFieldPattern)pattern, draw.GameField);
                if (wantPairs)
                {
                    Assert.IsTrue(draw.ScanPass);
                    Assert.AreEqual(new Vector2Int(481, 482), gpu.FocusedScanSize);
                    Assert.AreEqual(2, draw.Splats);
                }
            }
            Color32[] Capture()
            {
                camera.Render();
                RenderTexture.active = wide;
                checker.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                RenderTexture.active = prior;
                return checker.GetPixels32();
            }
            try
            {
                camera.targetTexture = wide;
                Assert.IsTrue(wide.Create());
                for (int pattern = 0; pattern <= 160; pattern++)
                {
                    camera.transform.SetPositionAndRotation(new Vector3(.012f * (pattern % 3), 0, -.05f),
                        Quaternion.Euler(1.7f, -4.5f * (pattern % 2), 1.1f));
                    // A worker can publish an order with a new sort eye between
                    // draws. Compare the same record IDs and field reference pose.
                    library.UseScanProjection = false;
                    Submit(pattern, false);
                    int order = gpu.LastSubmission.Order;
                    Color32[] direct = Capture();
                    library.UseScanProjection = true;
                    Submit(pattern, true);
                    if (order != gpu.LastSubmission.Order)
                    {
                        order = gpu.LastSubmission.Order;
                        library.UseScanProjection = false;
                        Submit(pattern, false);
                        Assert.AreEqual(order, gpu.LastSubmission.Order);
                        direct = Capture();
                        library.UseScanProjection = true;
                        Submit(pattern, true);
                    }
                    Assert.AreEqual(order, gpu.LastSubmission.Order);
                    Color32[] prepared = Capture();
                    long error = 0;
                    int visible = 0, severe = 0;
                    for (int i = 0; i < direct.Length; i++)
                    {
                        Color32 a = direct[i], b = prepared[i];
                        if (a.a > 32 || b.a > 32) ++visible;
                        int e = Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) +
                            Mathf.Abs(a.b - b.b) + Mathf.Abs(a.a - b.a);
                        error += e;
                        if (e >= 16) ++severe;
                    }
                    Assert.Greater(visible, 500, "Empty reference " + pattern);
                    Assert.Less(error / (4.0 * direct.Length), .03, "RGBA " + pattern);
                    Assert.Less(severe, 60, "Edges " + pattern);
                }
                Submit(7, false, side: 0);
                Submit(7, false, trim: false);
                Submit(7, false, dense: false);
                Submit(7, false, filterThin: true);
                Submit(7, false, correct: true);
                var normalLens = camera.projectionMatrix;
                var custom = normalLens;
                custom.m02 = .03f;
                custom.m12 = -.02f;
                camera.projectionMatrix = custom;
                Submit(7, true);
                // A portal can replace the lens after the renderer has queued.
                // The scan must stay visible and use the exact vertex path.
                var queued = (QuestScanPass)typeof(QuestSplatRenderer).GetField("scanPass",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(gpu);
                camera.projectionMatrix = camera.CalculateObliqueMatrix(new Vector4(.3f, .4f, -1, -1.6f));
                Assert.IsTrue(queued.PreparedProjection);
                Color32[] late = Capture();
                Assert.IsFalse(queued.PreparedProjection);
                Assert.IsTrue(System.Array.Exists(late, p => p.a > 32));
                Submit(7, false);
                Color32[] immediate = Capture();
                Assert.IsTrue(System.Linq.Enumerable.SequenceEqual(late, immediate));
                custom.m31 = .01f;
                camera.projectionMatrix = custom;
                Submit(7, false);
                camera.projectionMatrix = normalLens;
                Submit(7, false, backdrop: 20f);
                Submit(7, true);
                // Disabling is a request for the next submission. It cannot
                // release buffers still used by a recorded draw.
                library.UseScanProjection = false;
                Assert.IsTrue(System.Array.Exists(Capture(), p => p.a > 100));
                Submit(7, false);
                library.UseScanProjection = true;
                Submit(7, true);
                camera.targetTexture = target;
                camera.Render();
                Assert.AreEqual(0, camera.GetCommandBuffers(CameraEvent.BeforeForwardAlpha).Length);
                Assert.AreEqual(Vector2Int.zero, gpu.FocusedScanSize);
            }
            finally
            {
                camera.targetTexture = target;
                RenderTexture.active = prior;
                wide.Release();
                Object.Destroy(wide);
                Object.Destroy(checker);
            }
            Assert.IsTrue(library.UseScanProjection);
            camera.enabled = true;
            library.LoadScene(green);
            yield return WaitFor(() => !library.IsLoading && library.Current != null && library.Current != gpu);
            Assert.IsFalse(library.UseScanProjection);
            Assert.IsFalse(renderer.QuestLastSubmission.PreparedProjection);
        }

        // Synthetic stereo columns let the editor inspect both slices even without a headset.
        private sealed class StereoProjectionProbe : System.IDisposable
        {
            internal const int Width = 1042, Height = 1092;
            internal readonly ComputeShader Project = Object.Instantiate(LoadProjectionShader());
            private readonly Texture2DArray columns = new Texture2DArray(9, 1, 2, TextureFormat.RGBAFloat, false, true);
            private readonly GraphicsBuffer data, order;
            private readonly ComputeBuffer buffer;
            private readonly int kernel;

            internal StereoProjectionProbe(string name, params float[] alpha) : this(name, 0f, 1.5f, alpha) { }

            internal StereoProjectionProbe(string name, float spacing, float depth, float[] alpha, bool paired = false)
            {
                if (paired) Assert.AreEqual(1, alpha.Length);
                kernel = Project.FindKernel(name);
                var records = new QuestPackedSplatData[alpha.Length];
                var keys = new int[alpha.Length];
                for (int i = 0; i < alpha.Length; i++)
                {
                    keys[i] = i;
                    float x = spacing * (i - .5f * (alpha.Length - 1));
                    records[i] = new QuestPackedSplatData(new QuestSplatData(new Vector4(x, 0, depth, alpha[i]),
                        new Vector3(.25f, .5f, .125f), new Vector3(.0025f, 0, 0), new Vector3(.0025f, 0, .0025f)));
                }
                data = new GraphicsBuffer(GraphicsBuffer.Target.Structured, alpha.Length, QuestPackedSplatData.Stride);
                order = new GraphicsBuffer(GraphicsBuffer.Target.Structured, alpha.Length, 4);
                buffer = new ComputeBuffer(4 * alpha.Length + (paired ? 1 : 0), 16, ComputeBufferType.Structured);
                if (paired) buffer.SetData(new Vector4[1], 0, 4, 1);
                data.SetData(records);
                order.SetData(keys);
                Project.SetBuffer(kernel, "_SplatData", data);
                Project.SetBuffer(kernel, "_SplatOrder", order);
                Project.SetBuffer(kernel, "_SplatProjected", buffer);
                // No inherited paint, surface or contact. For the one-record
                // pair, target word 16 lives beyond the four output rows.
                Project.SetInt("_SplatTargetStart", paired ? 16 : 0);
                Project.SetVector("_SplatManualSpot", Vector4.zero);
                Project.SetInt("_SplatPaintOffset", 0);
                Project.SetVector("_SplatWingRoot", Vector4.zero);
                Project.SetFloat("_SplatWingUsePalette", 0);
                Project.SetInt("_SplatOrderCount", alpha.Length);
                Project.SetInt("_SplatOriginalCount", 0);
                Project.SetInt("_SplatProjectionEyes", 2);
                Project.SetMatrix("_SplatLocalToWorld", Matrix4x4.identity);
                Project.SetFloat("_SplatFilterReferenceHeight", 0);
                Project.SetFloat("_ScaleFactor", 1);
                Project.SetFloat("_Transparency", 1);
                Project.SetVector("_SplatScanRaster", new Vector4(Width, Height, 704, 704));
                for (int i = 0; i < 5; i++) Project.SetVector("_SplatProxyFade" + i, Vector4.zero);
            }

            // 0 is clipped, 1 is inside the full-resolution region,
            // 3 straddles the change in sampling rate and needs a per-vertex fit.
            internal Vector4[] Render(int left = 1, int right = 1)
            {
                for (int eye = 0; eye < 2; eye++)
                {
                    int state = eye == 0 ? left : right;
                    var position = new Vector3(eye == 0 ? -.032f : .032f, 0, state == 0 ? 4 : 0);
                    var view = Matrix4x4.Scale(new Vector3(1, 1, -1)) * Matrix4x4.Translate(-position);
                    var lens = Matrix4x4.Perspective(90, (float)Width / Height, .09f, 33);
                    if (state == 3) lens.m02 = -320f / Width;
                    var projection = GL.GetGPUProjectionMatrix(lens, true);
                    var row = new Color[9];
                    for (int j = 0; j < 4; j++)
                    {
                        row[j] = projection.GetColumn(j);
                        row[j+4] = view.GetColumn(j);
                    }
                    row[8] = lens.GetColumn(1);
                    columns.SetPixels(row, eye);
                }
                columns.Apply(false, false);
                Project.SetTexture(kernel, "_SplatEyeColumns", columns);
                Project.Dispatch(kernel, (buffer.count / 4 + 63) / 64, 1, 1);
                var result = new Vector4[buffer.count];
                buffer.GetData(result);
                return result;
            }

            public void Dispose()
            {
                buffer.Dispose();
                order.Dispose();
                data.Dispose();
                Object.Destroy(columns);
                Object.Destroy(Project);
            }
        }

        [Test]
        public void ProjectedMusicKeepsTheSharedRayAndTheActualStereoDepth()
        {
            if (!ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            using var probe = new StereoProjectionProbe("SplatXRProjectV3Flow", 1f);
            var shader = probe.Project;
            shader.SetVector("_SplatFieldOrigin", new Vector4(0, 0, 1.5f, 1));
            shader.SetVector("_SplatFieldEye", new Vector4(0, 0, 0, 1));
            shader.SetVector("_SplatFieldClock", new Vector4(1.5536656f, 0, 1, 0));
            shader.SetVector("_SplatFieldSignal", Vector4.one);
            shader.SetMatrix("_SplatFieldClip", Matrix4x4.identity);
            // At the selected crest the shock hits its 9 percent displacement cap.
            var rest = new Vector3(0, 0, 1.5f);
            var direction = (rest + new Vector3(.15f, 1, .10f).normalized * .135f).normalized;
            Vector4 Centers(Vector3 shift)
            {
                shader.SetVector("_SplatFieldShift", new Vector4(shift.x, shift.y, shift.z, shift.sqrMagnitude));
                Vector4 xy = probe.Render()[0];
                // Solve the sphere intersection from its perpendicular distance.
                float radius = (rest + shift).magnitude;
                float across = Vector3.Cross(direction, shift).magnitude;
                var point = direction * (Mathf.Sqrt((radius - across) * (radius + across)) -
                    Vector3.Dot(direction, shift));
                const float focal = StereoProjectionProbe.Height * .5f;
                Assert.AreEqual(focal * (point.x + .032f) / point.z, xy.x, .002f);
                Assert.AreEqual(focal * (point.x - .032f) / point.z, xy.z, .002f);
                Assert.AreEqual(focal * point.y / point.z, Mathf.Abs(xy.y), .002f);
                Assert.AreEqual(xy.y, xy.w, .002f);
                return xy;
            }
            var held = Centers(Vector3.up * .27f);
            var fresh = Centers(Vector3.zero);
            Assert.AreEqual(held.x + held.z, fresh.x + fresh.z, .002f);
            Assert.Greater(held.x - fresh.x, .15f);
            Assert.Less(held.z - fresh.z, -.15f);
        }

        [Test]
        public void QuietDefaultsRetainBothEyeCentersAcrossKernels()
        {
            if (!ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            using var plain = new StereoProjectionProbe("SplatXRProjectV3Base", 1f);
            var baseline = plain.Render();
            var misses = new System.Collections.Generic.List<string>();
            for (int p = QuestSplatField.Families.Length - 1; p >= 0; --p)
            {
                string family = QuestSplatField.Families[p];
                using var probe = new StereoProjectionProbe("SplatXRProjectV3" + family, 1f);
                var shader = probe.Project;
                shader.SetVector("_SplatFieldEye", new Vector4(0, 0, 0, 1));
                shader.SetMatrix("_SplatFieldClip", Matrix4x4.identity);
                shader.SetVector("_SplatFieldShift", Vector4.zero);
                shader.SetVector("_SplatFieldOrigin", new Vector4(.375f, .125f, 1.25f, 1));
                shader.SetVector("_SplatFieldClock", new Vector4(15.375f, 0, 1, 0));
                shader.SetVector("_SplatFieldSignal", Vector4.one);
                shader.SetVector("_SplatQuietZone", new Vector4(0, 1, 0, 2));
                var high = probe.Render();
                if ((baseline[0] - high[0]).magnitude >= .00005f)
                    misses.Add(family + ": " + high[0] + " color " + RecordColor(high[3]));
            }
            Assert.IsEmpty(misses, string.Join(", ", misses));
        }

        // Adjacent distances across a row, four metres away and outside the quiet
        // area. A uniform pan, a pulse in size or a colour change cannot pass.
        [TestCase(QuestFieldPattern.Bubbles, "Nature")]
        [TestCase(QuestFieldPattern.SolarFlare, "Space")]
        [TestCase(QuestFieldPattern.Eclipse, "Space")]
        public void AudioFieldDeformsThePatchInBothEyes(QuestFieldPattern mode, string family)
        {
            if (!ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            const int gaps = 8, count = 16;
            var alpha = new float[gaps + 1];
            for (int i = 0; i <= gaps; ++i) alpha[i] = 1f;
            using var probe = new StereoProjectionProbe("SplatXRProjectV3" + family, .4f, 4f, alpha);
            var shader = probe.Project;
            shader.SetVector("_SplatFieldEye", new Vector4(0, 0, 0, 1));
            shader.SetMatrix("_SplatFieldClip", Matrix4x4.identity);
            shader.SetVector("_SplatFieldShift", Vector4.zero);
            shader.SetVector("_SplatMotionGrid", Vector4.zero);
            shader.SetVector("_SplatQuietZone", new Vector4(0, 1, 0, 2));
            shader.SetVector("_SplatFieldCool", Vector4.zero);
            shader.SetVector("_SplatFieldMid", Vector4.zero);
            shader.SetVector("_SplatFieldWarm", Vector4.zero);
            var samples = new Vector4[count, gaps];
            var mean = new Vector4[gaps];
            for (int i = 0; i <= count; ++i)
            {
                float beat = i == count ? 64f : .25f * i;
                var field = QuestSplatField.Sample(mode, new Vector3(0, 0, 4),
                    beat, new Vector3(.7f, .45f, .82f), .34f);
                Assert.IsTrue(field.Active);
                shader.SetVector("_SplatFieldOrigin", field.Origin);
                shader.SetVector("_SplatFieldClock", field.Clock);
                shader.SetVector("_SplatFieldSignal", field.Signal);
                Vector4[] pair = probe.Render();
                for (int j = 0; j < gaps; ++j)
                {
                    Vector4 delta = pair[4 * (j + 1)] - pair[4 * j];
                    Assert.AreEqual(delta.y, delta.w, .002f, "Vertical disparity");
                    if (i == count)
                    {
                        Assert.Less((delta - samples[0, j]).magnitude, .002f, "Beat wrap");
                        continue;
                    }
                    samples[i, j] = delta;
                    mean[j] += delta / count;
                }
            }
            float left = 0f, right = 0f;
            for (int i = 0; i < count; ++i)
            for (int j = 0; j < gaps; ++j)
            {
                Vector4 d = samples[i, j] - mean[j];
                left += d.x * d.x + d.y * d.y;
                right += d.z * d.z + d.w * d.w;
            }
            left = Mathf.Sqrt(left / (count * gaps));
            right = Mathf.Sqrt(right / (count * gaps));
            TestContext.WriteLine($"Stereo distance variation in pixels {left:F3} {right:F3}");
            Assert.Greater(left, 3f, "Left eye");
            Assert.Greater(right, 3f, "Right eye");
        }

        // Sample an active patch in each field. Ignore the pigment and the size of the
        // projected ellipse so a palette change or a pulsing footprint cannot pass as travel.
        [TestCase(QuestFieldPattern.Zipper, "Mechanics", 3.625f, 6f)]
        [TestCase(QuestFieldPattern.Fern, "Nature", 5.125f, 6f)]
        [TestCase(QuestFieldPattern.Veins, "Nature", 5.125f, 3f)]
        [TestCase(QuestFieldPattern.Embers, "Stage", 5.125f, 4f)]
        [TestCase(QuestFieldPattern.Spotlight, "Stage", 5.125f, 1.5f)]
        [TestCase(QuestFieldPattern.WaveTrain, "Sculpture", 5.125f, 15f)]
        [TestCase(QuestFieldPattern.Vinyl, "Band", 5.125f, 6f)]
        public void AudioMotionMovesBothCentersWithoutColor(QuestFieldPattern mode, string family,
            float firstBeat, float minimumPixels)
        {
            if (!ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            using var probe = new StereoProjectionProbe("SplatXRProjectV3" + family, 1f);
            var shader = probe.Project;
            shader.SetVector("_SplatFieldEye", new Vector4(0, 0, 0, 1));
            shader.SetMatrix("_SplatFieldClip", Matrix4x4.identity);
            shader.SetVector("_SplatFieldShift", Vector4.zero);
            shader.SetVector("_SplatMotionGrid", Vector4.zero);
            shader.SetVector("_SplatQuietZone", Vector4.zero);
            Vector4 Centers(float beat)
            {
                var field = QuestSplatField.Sample(mode, new Vector3(-.125f, .125f, 1.25f),
                    beat, new Vector3(.7f, .45f, .82f), .34f);
                Assert.IsTrue(field.Active);
                shader.SetVector("_SplatFieldOrigin", field.Origin);
                shader.SetVector("_SplatFieldClock", field.Clock);
                shader.SetVector("_SplatFieldSignal", field.Signal);
                shader.SetVector("_SplatFieldCool", Vector4.zero);
                shader.SetVector("_SplatFieldMid", Vector4.zero);
                shader.SetVector("_SplatFieldWarm", Vector4.zero);
                return probe.Render()[0];
            }
            const int count = 8;
            var samples = new Vector4[count];
            var mean = Vector4.zero;
            for (int i = 0; i < count; ++i)
            {
                Vector4 xy = Centers(firstBeat + .125f * i);
                Assert.AreEqual(xy.y, xy.w, .002f);
                Assert.Greater(xy.x, xy.z);
                samples[i] = xy;
                mean += xy / count;
            }
            float left = 0f, right = 0f;
            foreach (var xy in samples)
            {
                Vector4 d = xy - mean;
                left += d.x * d.x + d.y * d.y;
                right += d.z * d.z + d.w * d.w;
            }
            Assert.Greater(Mathf.Sqrt(left / count), minimumPixels, "Left eye");
            Assert.Greater(Mathf.Sqrt(right / count), minimumPixels, "Right eye");
            Assert.Less((Centers(firstBeat + 64f) - samples[0]).magnitude, .002f, "Beat wrap");
        }

        [Test]
        public void AllFamiliesRespectTheQuietCylinderAndPaintSurvivesSilence()
        {
            if (!ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            using var plain = new StereoProjectionProbe("SplatXRProjectV3Base", 1f);
            var baseline = plain.Render();
            int first = 1, total = 0, paintings = 0;
            float peak = 0f;
            foreach (string family in QuestSplatField.Families)
            {
                using var probe = new StereoProjectionProbe("SplatXRProjectV3" + family, 1f);
                var shader = probe.Project;
                shader.SetVector("_SplatFieldEye", new Vector4(0, 0, 0, 1));
                shader.SetMatrix("_SplatFieldClip", Matrix4x4.identity);
                shader.SetVector("_SplatFieldShift", Vector4.zero);
                Vector4[] Render(QuestFieldPattern mode, float quiet, float envelope, float phase)
                {
                    var anchor = new Vector3(.375f, .125f, 1.25f);
                    var f = QuestSplatField.Sample(mode, anchor, phase,
                        Vector3.one * envelope, envelope);
                    Assert.IsTrue(f.Active);
                    shader.SetVector("_SplatFieldOrigin", f.Origin);
                    shader.SetVector("_SplatFieldClock", f.Clock);
                    shader.SetVector("_SplatFieldSignal", f.Signal);
                    shader.SetVector("_SplatFieldCool", f.Cool);
                    shader.SetVector("_SplatFieldMid", f.Mid);
                    shader.SetVector("_SplatFieldWarm", f.Warm);
                    shader.SetVector("_SplatQuietZone", new Vector4(0, 1, 0, quiet));
                    return probe.Render();
                }
                int count = first <= 60 ? 6 : 10;
                for (int i = first; i < first + count; ++i)
                {
                    var mode = (QuestFieldPattern)i;
                    bool paint = QuestSplatField.IsPainting(mode);
                    var high = Render(mode, 2, 1, 15.375f);
                    var low = Render(mode, 2, paint ? 0 : .01f, 15.375f);
                    var next = Render(mode, 2, .44f, 60.625f);
                    for (int j = 0; j < 3; j++)
                    {
                        Assert.AreEqual(low[j], high[j], "Geometry on attack " + mode);
                        Assert.AreEqual(low[j], next[j], "Geometry with a new phase " + mode);
                        // Different kernels may fuse projection arithmetic differently.
                        float delta = (baseline[j] - high[j]).magnitude;
                        peak = Mathf.Max(peak, delta);
                        Assert.Less(delta, .00005f, $"Projected pixel difference {mode} row {j} " +
                            $"{baseline[j]} vs {high[j]} ({high[1]}, {high[2]})");
                    }
                    Assert.AreEqual(RecordColor(low[3]), RecordColor(high[3]), "Attack reached the viewer " + mode);
                    ++total;
                    if (!paint) continue;
                    ++paintings;
                    var idle = Render(mode, 0, 0, 0);
                    var later = Render(mode, 0, 0, 49.25f);
                    for (int j = 0; j < 3; ++j)
                        Assert.AreEqual(idle[j], later[j], "Moving brush in silence " + mode);
                    var pigment = RecordColor(idle[3]);
                    Assert.AreEqual(pigment, RecordColor(later[3]), "Color cycling in silence " + mode);
                    Assert.AreEqual(pigment.w, RecordColor(baseline[3]).w);
                    Assert.Greater((pigment - RecordColor(baseline[3])).sqrMagnitude, 1e-6f, mode.ToString());
                    var live = Render(mode, 0, 1, 0);
                    bool changes = (RecordColor(live[3]) - pigment).sqrMagnitude > 1e-8f ||
                        live[1] != idle[1] || live[2] != idle[2];
                    Assert.IsTrue(changes, "No audio modulation " + mode);
                }
                first += count;
            }
            TestContext.WriteLine("Largest cross-kernel pixel difference " + peak);
            Assert.AreEqual(160, total);
            Assert.AreEqual(20, paintings);
        }

        [Test]
        public void QuietZoneLocksBothProjectedEyesOnEitherSideAndAboveTheViewer()
        {
            if (!ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            using var probe = new StereoProjectionProbe("SplatXRProjectV3Cells", 1f);
            var shader = probe.Project;
            var anchor = new Vector3(.375f, .125f, 1.25f);
            Vector4[] Render(Vector3 eye, float radius, double beat, Vector3 music)
            {
                var f = QuestSplatField.Sample(QuestFieldPattern.VoxelWave, anchor, beat, music, 1);
                shader.SetVector("_SplatFieldOrigin", f.Origin);
                shader.SetVector("_SplatFieldClock", f.Clock);
                shader.SetVector("_SplatFieldSignal", f.Signal);
                shader.SetVector("_SplatFieldCool", f.Cool);
                shader.SetVector("_SplatFieldMid", f.Mid);
                shader.SetVector("_SplatFieldWarm", f.Warm);
                shader.SetVector("_SplatFieldEye", new Vector4(eye.x, eye.y, eye.z, 1));
                shader.SetVector("_SplatQuietZone", new Vector4(0, 1, 0, radius));
                shader.SetMatrix("_SplatFieldClip", Matrix4x4.identity);
                shader.SetVector("_SplatFieldShift", Vector4.zero);
                return probe.Render();
            }
            var idle = Render(Vector3.zero, 2, 0, Vector3.zero);
            Assert.AreNotEqual(idle[0], Render(Vector3.zero, 0, 1.36, Vector3.one)[0]);
            var p = 1.5f * Vector3.forward;
            foreach (var direction in new[] { Vector3.right, Vector3.left, Vector3.forward,
                Vector3.back, Vector3.up, Vector3.down, Vector3.zero })
            {
                var eye = p + direction * 2 + Vector3.up * 3;
                var strong = Render(eye, 2, 1.36, Vector3.one);
                var quiet = Render(eye, 2, 1.36, Vector3.zero);
                for (int i = 0; i < 3; ++i)
                {
                    Assert.AreEqual(idle[i], strong[i], "The protected center and ellipse must be fixed");
                    Assert.AreEqual(idle[i], quiet[i]);
                }
                Assert.AreEqual(RecordColor(quiet[3]), RecordColor(strong[3]), "No attack in the inner zone");
                Assert.Less((RecordColor(quiet[3]) - RecordColor(idle[3])).magnitude, .025f);
            }
            Assert.AreNotEqual(idle[0], Render(p - Vector3.forward * 4, 2, 1.36, Vector3.one)[0]);
        }

        [Test]
        public void StereoInfluenceWeightsBothEyesAtTheSameRestPoint()
        {
            if (!ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            using var probe = new StereoProjectionProbe("SplatXRProjectV3Cells", 1f);
            var shader = probe.Project;
            var point = 1.5f * Vector3.forward;
            var anchor = new Vector3(.375f, .125f, 1.25f);
            const QuestFieldPattern mode = QuestFieldPattern.VoxelWave;
            QuestSplatField Full(float mix) => QuestSplatField.Sample(mode, anchor, 1.36, Vector3.one, 1, mix);
            Vector4[] Render(QuestSplatField f)
            {
                shader.SetVector("_SplatFieldOrigin", f.Origin);
                shader.SetVector("_SplatFieldClock", f.Clock);
                shader.SetVector("_SplatFieldSignal", f.Signal);
                shader.SetVector("_SplatFieldCool", f.Cool);
                shader.SetVector("_SplatFieldMid", f.Mid);
                shader.SetVector("_SplatFieldWarm", f.Warm);
                shader.SetVector("_SplatFieldEye", new Vector4(0, 0, 0, 1));
                shader.SetMatrix("_SplatFieldClip", Matrix4x4.identity);
                shader.SetVector("_SplatFieldShift", Vector4.zero);
                return probe.Render();
            }
            var expected = Render(Full(.5625f));
            var centers = expected[0];
            Assert.AreNotEqual(centers.x, centers.z);
            Assert.AreNotEqual(centers, Render(Full(1))[0], "Motion should respond to the mask");
            foreach (var unit in new[] { Vector3.right, Vector3.left, Vector3.up, Vector3.back })
            {
                var actual = Render(Full(1).WithInfluence(point + unit, 2));
                // Metadata is packed as words. Compare the bits including
                // values which happen to encode a floating-point NaN.
                for (int row = 0; row < 4; ++row)
                    for (int c = 0; c < 4; ++c)
                        Assert.AreEqual(RecordBits(expected[row][c]), RecordBits(actual[row][c]));
            }
        }

        // Read a projected record independently of the display shader. Unlike
        // colors, the stored trim and proxy code must round-trip exactly.
        private static uint RecordBits(float x) => unchecked((uint)System.BitConverter.SingleToInt32Bits(x));
        private static float RecordValue(uint x) => System.BitConverter.Int32BitsToSingle(unchecked((int)x));
        private static float RecordTrim(Vector4 m) => RecordValue(0x3e800001u + (RecordBits(m.z) & 0x00ffffffu));
        private static int RecordDensity(Vector4 m) => (int)((RecordBits(m.w) >> 16) & 1023);
        private static Vector4 RecordColor(Vector4 m)
        {
            uint x = RecordBits(m.x), y = RecordBits(m.y), z = RecordBits(m.z), w = RecordBits(m.w);
            return new Vector4(RecordValue(((x & 65535) * 256 + (z >> 24)) << 8),
                RecordValue(((x >> 16) * 256 + (w & 255)) << 8),
                RecordValue(((y & 65535) * 256 + ((w >> 8) & 255)) << 8),
                Mathf.HalfToFloat((ushort)(y >> 16)));
        }

        [TestCase("Base")]
        [TestCase("Flow")]
        [TestCase("Resonance")]
        [TestCase("Studio")]
        [TestCase("Physics")]
        public void ManualSpotOnlyAttenuatesFinalRgbOnStillDuoRecords(string family)
        {
            if (!ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            using var probe = new StereoProjectionProbe("SplatXRProjectV3" + family, 0f, 1.5f, new[] { .78125f }, paired: true);
            var shader = probe.Project;
            Assert.IsTrue(shader.HasKernel("SplatXRManualSpotV1"));
            Vector3 shift = new Vector3(.125f, -.0625f, 0);
            shader.SetMatrix("_SplatLocalToWorld", Matrix4x4.Translate(shift));
            shader.SetVector("_SplatFieldOrigin", new Vector4(.375f, .125f, 1.25f, 1));
            shader.SetVector("_SplatFieldEye", new Vector4(-shift.x, -shift.y, 0, 1));
            shader.SetVector("_SplatFieldShift", Vector4.zero);
            shader.SetVector("_SplatFieldClock", new Vector4(15.375f, 0, 1, 0));
            shader.SetVector("_SplatFieldSignal", Vector4.one);
            shader.SetVector("_SplatQuietZone", new Vector4(0, 1, 0, 2));
            shader.SetMatrix("_SplatFieldClip", Matrix4x4.identity);
            shader.SetFloat("_SplatEncodedScan", 1f);
            Vector4[] Render(float x, float y, float amount)
            {
                shader.SetVector("_SplatManualSpot", new Vector4(shift.x + x, shift.y + y, 1.5f, amount));
                return probe.Render(1, 3);
            }
            void Same(Vector4[] reference, Vector4[] result)
            {
                for (int row = 0; row < 4; ++row)
                    for (int c = 0; c < 4; ++c)
                        Assert.AreEqual(RecordBits(reference[row][c]), RecordBits(result[row][c]));
            }
            float Linear(float code) => code < .04045f ? code / 12.92f :
                Mathf.Pow((code + .055f) / 1.055f, 2.4f);
            var before = Render(0, 0, 0);
            var rgb = RecordColor(before[3]);
            Assert.AreEqual(.78125f, rgb.w);
            Assert.AreNotEqual(0u, (RecordBits(before[3].w) >> 26) & 3u);
            Assert.AreNotEqual(0u, (RecordBits(before[3].w) >> 28) & 3u);
            void Attenuated(float x, float y, float ratio)
            {
                var rows = Render(x, y, .28f);
                for (int row = 0; row < 3; ++row)
                    for (int c = 0; c < 4; ++c)
                        Assert.AreEqual(RecordBits(before[row][c]), RecordBits(rows[row][c]));
                Assert.AreEqual(RecordBits(before[3].w) & 0xffff0000u, RecordBits(rows[3].w) & 0xffff0000u);
                Assert.AreEqual(RecordTrim(before[3]), RecordTrim(rows[3]));
                var color = RecordColor(rows[3]);
                Assert.AreEqual(rgb.w, color.w);
                for (int c = 0; c < 3; ++c)
                    Assert.AreEqual(Linear(rgb[c]) * ratio, Linear(color[c]), .00003f);
            }
            Attenuated(0, 0, .72f);
            Attenuated(.060f, 0, .74272375f);
            Attenuated(0, -.008f, .86f);
            Same(before, Render(.106f, 0, .28f));
            Same(before, Render(0, .013f, .28f));
            Same(before, Render(0, 0, 0));
            shader.SetInt("_SplatTargetStart", 0);
            Same(before, Render(0, 0, .28f));
            if (family == "Base") return;
            shader.SetInt("_SplatTargetStart", 16);
            shader.SetVector("_SplatQuietZone", new Vector4(0, 1, 0, 1.99f));
            Same(Render(0, 0, 0), Render(0, 0, .28f));
            shader.SetVector("_SplatQuietZone", Vector4.zero);
            Same(Render(0, 0, 0), Render(0, 0, .28f));
        }

        [Test]
        public void ProjectedInkRetainsSubHalfStepsWithoutChangingAlpha()
        {
            if (!ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            using var probe = new StereoProjectionProbe("SplatXRProjectV3Flow", .78125f);
            var shader = probe.Project;
            shader.SetVector("_SplatFieldOrigin", new Vector4(0, 0, 1.5f, 1));
            shader.SetVector("_SplatFieldEye", new Vector4(0, 0, 0, 1));
            shader.SetVector("_SplatFieldShift", Vector4.zero);
            shader.SetVector("_SplatFieldClock", new Vector4(1.5536656f, 0, 1, 0));
            shader.SetVector("_SplatFieldSignal", Vector4.one);
            shader.SetMatrix("_SplatFieldClip", Matrix4x4.identity);
            shader.SetFloat("_SplatEncodedScan", 0);
            shader.SetFloat("_Transparency", .5f);
            // At the wave crest, pigment and luminance are the only surface
            // inputs. A constant ramp removes dependence on the hue angle.
            Vector4 Ink(Vector3 dye)
            {
                foreach (string stop in new[] { "Cool", "Mid", "Warm" })
                    shader.SetVector("_SplatField" + stop, dye);
                return RecordColor(probe.Render()[3]);
            }
            var rgb = new Vector3(.25f, .5f, .125f);
            float light = .78f + 1.09f * Vector3.Dot(rgb, new Vector3(.2126f, .7152f, .0722f));
            var dye = new Vector3(.0321567f, .3732156f, .772721f);
            var expected = rgb * .045f + light * dye;
            var first = Ink(dye);
            var second = Ink(dye + new Vector3(.000006f, .00003f, .00004f));
            for (int i = 0; i < 3; i++)
            {
                Assert.AreEqual(expected[i], first[i], .000009f);
                Assert.Greater(second[i], first[i]);
            }
            // The second blue value rounds up at the last stored bit.
            // Dropping one more bit or truncating gives 0x3f764200 instead.
            Assert.AreEqual(0x3f764300u, RecordBits(second.z));
            Assert.AreEqual(.390625f, first.w);
            Assert.AreEqual(first.w, second.w);
        }

        [Test]
        public void PreparedDisplayReadsFullDensityAndOnlyTheVisibleEye()
        {
            if (!ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            using var buffer = new ComputeBuffer(4, 16, ComputeBufferType.Structured);
            using var commands = new CommandBuffer();
            var mesh = new Mesh();
            var draw = new Material(Shader.Find("Hidden/SplatXR/QuestScanPrepared"));
            var old = RenderTexture.active;
            // Keep the low mantissa byte out of the half-float camera target.
            var bufferImage = new RenderTexture(129, 129, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            try
            {
                mesh.vertices = new[] { new Vector3(-1, -1), new Vector3(-1, 1),
                    new Vector3(1, 1), new Vector3(1, -1) };
                mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                draw.SetBuffer("_SplatProjected", buffer);
                draw.SetInteger("_SplatOrderCount", 1);
                draw.SetInteger("_SplatBatchSize", 1);
                draw.SetVector("_SplatScanRaster", new Vector4(129, 129, 129, 129));
                Assert.IsTrue(bufferImage.Create());
                commands.SetRenderTarget(bufferImage);
                commands.ClearRenderTarget(false, true, Color.clear);
                commands.DrawMesh(mesh, Matrix4x4.identity, draw, 0, 0);
                // Supply the four rows directly so an encoder bug cannot
                // cancel out a decoder bug. Only eye zero uses the 8 px axes.
                var rows = new[] { Vector4.zero, new Vector4(8, 0, 0, 8),
                    new Vector4(4, 0, 0, 4), Vector4.zero };
                Color Sample(int code, uint eyes, int x)
                {
                    uint w = 0x7f25u | ((uint)code << 16) | (eyes << 26);
                    rows[3] = new Vector4(RecordValue(0x3f003e84u), RecordValue(0x3c003f43u),
                        RecordValue(0xa1ffffffu), RecordValue(w));
                    buffer.SetData(rows);
                    Graphics.ExecuteCommandBuffer(commands);
                    RenderTexture.active = bufferImage;
                    pixel.ReadPixels(new Rect(64 + x, 64, 1, 1), 0, 0, false);
                    return pixel.GetPixel(0, 0);
                }
                Assert.Zero(Sample(513, 4, 0).a, "Only the right eye sees this record");
                var center = Sample(0, 1, 0);
                Assert.AreEqual(1f, center.a, .001f);
                Assert.AreEqual(RecordValue(0x3e84a100u), center.r, .00035f);
                Assert.AreEqual(RecordValue(0x3f002500u), center.g, .00035f);
                Assert.AreEqual(RecordValue(0x3f437f00u), center.b, .00035f);
                // At half radius, exp(-4 * .5^2) = 1/e. The three
                // coverages are 1, just above 2, and 3 (clamped output).
                Assert.AreEqual(Mathf.Exp(-1), Sample(0, 1, 4).a, .001f);
                Assert.AreEqual(2.0015626f * Mathf.Exp(-1), Sample(257, 1, 4).a, .001f);
                Assert.AreEqual(1f, Sample(513, 1, 4).a, .001f);
            }
            finally
            {
                RenderTexture.active = old;
                bufferImage.Release();
                Object.Destroy(bufferImage);
                Object.Destroy(draw);
                Object.Destroy(mesh);
            }
        }

        [Test]
        public void ProjectedDensityCoversEveryCodeBeforeAlphaFade()
        {
            if (!ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            var opacity = new float[514];
            for (int i = 0; i < opacity.Length; i++)
                opacity[i] = Mathf.HalfToFloat((ushort)(0x3999 + i));
            using var probe = new StereoProjectionProbe("SplatXRProjectV3Base", opacity);
            const float transparency = .0390625f;
            probe.Project.SetFloat("_Transparency", transparency);
            var rows = probe.Render();
            for (int i = 0; i < opacity.Length; i++)
            {
                Vector4 meta = rows[4*i+3];
                float coverage = 1 + 2 * Mathf.Clamp01((opacity[i] - .70f) * 4);
                float trimmed = Mathf.Sqrt(Mathf.Clamp01(.25f * Mathf.Log(510 * (opacity[i] * transparency * coverage)) + 1e-5f));
                Assert.AreEqual(i, RecordDensity(meta));
                Assert.AreEqual(coverage, Mathf.Clamp(RecordValue(0x3f7f6668u) + RecordDensity(meta) / 256f, 1, 3));
                Assert.AreEqual(trimmed, RecordTrim(meta), .000001f);
                Assert.AreEqual(0u, RecordBits(meta.w) >> 30);
            }
            // The identical opacity on an original must leave density disabled.
            probe.Project.SetInt("_SplatOriginalCount", opacity.Length);
            var original = probe.Render();
            for (int i = 0; i < opacity.Length; i++)
            {
                Assert.Zero(RecordDensity(original[4*i + 3]));
                Assert.AreEqual(.25f, RecordColor(original[4*i + 3]).x);
            }
        }

        [Test]
        public void CommonTrimPreservesBothEyeStatesAndFullProxyCoverage()
        {
            if (!ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            float[] alpha = { 1f / 512, .0625f, .78125f, 1 };
            using var probe = new StereoProjectionProbe("SplatXRProjectV3Base", alpha);
            int[] states = { 0, 1, 3 };
            foreach (int left in states)
            foreach (int right in states)
            {
                var rows = probe.Render(left, right);
                for (int i = 0; i < alpha.Length; i++)
                {
                    var meta = rows[4*i + 3];
                    int packed = System.BitConverter.SingleToInt32Bits(meta.w);
                    if (i == 0 || (left == 0 && right == 0))
                    {
                        Assert.AreEqual(0, packed);
                        Assert.Zero(meta.z);
                        continue;
                    }
                    float coverage = 1 + 2 * Mathf.Clamp01((alpha[i] - .70f) * 4);
                    float trim = Mathf.Sqrt(Mathf.Clamp01(.25f * Mathf.Log(510 * alpha[i] * coverage) + 1e-5f));
                    Assert.AreEqual(left, (packed >> 26) & 3);
                    Assert.AreEqual(right, (packed >> 28) & 3);
                    Assert.AreEqual(coverage, Mathf.Clamp(RecordValue(0x3f7f6668u) + RecordDensity(meta) / 256f, 1, 3));
                    Assert.AreEqual(trim, RecordTrim(meta), .000001f);
                    Assert.AreEqual(new Vector4(.25f, .5f, .125f, alpha[i]), RecordColor(meta));
                }
            }
        }

        [Test]
        public void PagedProjectionUsesBothCantedPosesAndHonorsThePartialWorkgroup()
        {
            // Validate the compute stage independently of the eye capture.
            // Separate view rotations, lens offsets and focal lengths prevent a
            // mono or parallel-axis shortcut from passing the stereo check.
            if (!ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            var compute = Object.Instantiate(LoadProjectionShader());
            var columns = new Texture2DArray(9, 1, 2, TextureFormat.RGBAFloat, false, true);
            const int width = 1042, height = 1092;
            var sigma = new Vector3(1f / 16, 1f / 32, 1f / 64);
            var positions = new[] { new Vector3(0, 0, 2f), new Vector3(.08f, .12f, 3f),
                new Vector3(-.15f, .06f, 2.4f) };
            var ids = new[] { 2, 0, 1 };
            var model = Matrix4x4.TRS(new Vector3(.03f, .04f, .02f), Quaternion.Euler(1, 2, -8), Vector3.one);
            var view = new Matrix4x4[2];
            var device = new Matrix4x4[2];
            var lens = new Matrix4x4[2];
            var pages = new GraphicsBuffer[3];
            using var order = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, 4);
            using var buffer = new ComputeBuffer(16, 16, ComputeBufferType.Structured);
            var result = new Vector4[16];
            var canary = new Vector4(23, 36, -4, 17);
            try
            {
                int kernel = compute.FindKernel("SplatXRProjectV3BasePaged");
                for (int eye = 0; eye < 2; eye++)
                {
                    float sign = eye == 0 ? -1 : 1;
                    view[eye] = Matrix4x4.Scale(new Vector3(1, 1, -1)) *
                        Matrix4x4.TRS(new Vector3(.033f * sign, .003f * sign, .002f * sign),
                            Quaternion.Euler(-2 * sign, 4 * sign, sign), Vector3.one).inverse;
                    lens[eye] = Matrix4x4.Perspective(82 + 6 * eye, (float)width / height, .09f, 33);
                    lens[eye].m02 = sign * .04f;
                    lens[eye].m12 = sign * .02f;
                    device[eye] = GL.GetGPUProjectionMatrix(lens[eye], true);
                    var row = new Color[9];
                    for (int j = 0; j < 4; ++j)
                    {
                        row[j] = device[eye].GetColumn(j);
                        row[j+4] = view[eye].GetColumn(j);
                    }
                    row[8] = lens[eye].GetColumn(1);
                    columns.SetPixels(row, eye);
                }
                columns.Apply(false, false);
                for (int k = 0; k < pages.Length; ++k)
                {
                    // Positions here are already in the renderer's coordinates.
                    // The Vector3 import overload would reflect X a second time.
                    Vector3 p = positions[k];
                    var item = new QuestSplatData(new Vector4(p.x, p.y, p.z, 1f),
                        new Vector3(.25f * (k + 1), .5f, .125f),
                        new Vector3(sigma.x * sigma.x, 0, 0), new Vector3(sigma.y * sigma.y, 0, sigma.z * sigma.z));
                    pages[k] = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, QuestPackedSplatData.Stride);
                    pages[k].SetData(new[] { new QuestPackedSplatData(item) });
                    compute.SetBuffer(kernel, k == 0 ? "_SplatData" : "_SplatPage" + k, pages[k]);
                }
                order.SetData(ids);
                for (int i = 0; i < result.Length; ++i) result[i] = canary;
                buffer.SetData(result);
                compute.SetBuffer(kernel, "_SplatOrder", order);
                compute.SetBuffer(kernel, "_SplatProjected", buffer);
                compute.SetTexture(kernel, "_SplatEyeColumns", columns);
                compute.SetInt("_SplatOrderCount", 3);
                compute.SetInt("_SplatOriginalCount", 2);
                compute.SetInt("_SplatPageSize", 1);
                compute.SetInt("_SplatProjectionEyes", 2);
                compute.SetMatrix("_SplatLocalToWorld", model);
                compute.SetFloat("_SplatFilterReferenceHeight", 1704);
                compute.SetFloat("_ScaleFactor", 1);
                compute.SetFloat("_Transparency", 1);
                compute.SetVector("_SplatScanRaster", new Vector4(width, height, 704, 704));
                for (int g = 0; g < 5; g++)
                    compute.SetVector("_SplatProxyFade" + g, g == 0 ? new Vector4(4, 2, 4, 2) : Vector4.zero);
                compute.Dispatch(kernel, 1, 1, 1);
                buffer.GetData(result);
                for (int j = 12; j < 16; ++j) Assert.AreEqual(canary, result[j]);
                for (int i = 0; i < ids.Length; i++)
                {
                    int id = ids[i];
                    var flags = result[4 * i + 3];
                    Vector4 color = RecordColor(flags);
                    Assert.AreEqual(.25f * (id + 1), color.x);
                    Assert.AreEqual(id == 2 ? .5f : 1f, color.w);
                    int packed = System.BitConverter.SingleToInt32Bits(flags.w);
                    Assert.AreEqual(id == 2 ? 513 : 0, RecordDensity(flags));
                    Assert.AreEqual(1f, RecordTrim(flags));
                    for (int eye = 0; eye < 2; ++eye)
                    {
                        Assert.AreNotEqual(0, (packed >> (26 + 2 * eye)) & 1);
                        var mv = view[eye] * model;
                        Vector3 point = mv.MultiplyPoint3x4(positions[id]);
                        Vector4 clip = device[eye] * new Vector4(point.x, point.y, point.z, 1);
                        Vector2 expected = new Vector2(width * clip.x, height * clip.y) / (2 * clip.w);
                        Assert.Less(Mathf.Max(Mathf.Abs(expected.x), Mathf.Abs(expected.y)), 160);
                        Assert.AreEqual(expected.x, result[i*4][eye*2], .001f);
                        Assert.AreEqual(expected.y, result[i*4][eye*2+1], .001f);
                        // Recover covariance from the two stored axes. Compare
                        // it to J C J^T including the full model-view rotation.
                        float f = 852 * lens[eye].m11;
                        Vector3 Row(int j) => Vector3.Scale(sigma,
                            ((Vector3)mv.GetRow(j) - (Vector3)mv.GetRow(2) * (point[j] / point.z)) * (f / point.z));
                        var x = Row(0);
                        var y = Row(1);
                        float sx = device[eye].m00 * width * point.z / (2 * f * clip.w);
                        float sy = device[eye].m11 * height * point.z / (2 * f * clip.w);
                        Vector4 a = result[4*i + 1 + eye];
                        Assert.AreEqual((x.sqrMagnitude + .3f) * sx * sx, (a.x*a.x + a.z*a.z) / 8, .01f);
                        Assert.AreEqual((y.sqrMagnitude + .3f) * sy * sy, (a.y*a.y + a.w*a.w) / 8, .01f);
                        Assert.AreEqual(Vector3.Dot(x, y) * sx * sy, (a.x*a.y + a.z*a.w) / 8, .01f);
                    }
                }
            }
            finally
            {
                foreach (var page in pages) page?.Dispose();
                Object.Destroy(columns);
                Object.Destroy(compute);
            }
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void PackedAxisStaysHorizontalAcrossExactSizesAndTheVarianceFloor(bool project, bool subpixel)
        {
            if (QualitySettings.activeColorSpace != ColorSpace.Linear)
                Assert.Ignore("The display-space composite requires a linear project.");
            if (project && !ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            using var gpu = new QuestSplatRenderer(material, 1, true, null);
            Assert.IsTrue(gpu.Prepare(default, new[] { Vector3.forward * 2 }, new[] { Vector3.right },
                new[] { 1f }, new[] { new Vector3(1f / 256, 0, 0) },
                new[] { new Vector3(1f / 1048576, 0, 1f / 4096) }, 0));
            if (project)
                Assert.IsTrue(gpu.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"),
                    LoadProjectionShader(), Shader.Find("Hidden/SplatXR/QuestScanPrepared"), 1));
            var pass = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            var image = new RenderTexture(1024, 1024, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var checker = new Texture2D(80, 80, TextureFormat.RGBA32, false, true);
            var prior = RenderTexture.active;
            void Submit() => gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default,
                0, 0, trimEdges: true, denseProxies: true, scanComposite: pass, isolatedScanSide: 704);
            camera.enabled = false;
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            try
            {
                camera.targetTexture = image;
                Assert.IsTrue(image.Create());
                var lens = Matrix4x4.Perspective(90, 1, .1f, 20);
                lens.m00 = lens.m11 = 1;
                camera.projectionMatrix = lens;
                Vector3 Scale(float x) => subpixel ? new Vector3(.05f * x, .4f * x, 1)
                    : new Vector3(x / 16, .5f, 1);
                // Below a pixel, vary the scale across the minimum breadth.
                // At exactly 28 px, cancellation in lambdaMax - a can turn a perfectly
                // horizontal eigenvector vertical. Check actual support on both axes.
                float[] sizes = subpixel ? new[] { 1f, 1.0039f, .9995f }
                    : new[] { 27.999f, 28f, 28.001f, 27.25f, 29.5f, 31.5f, 32f };
                scene.transform.localScale = Scale(sizes[0]);
                Submit();
                FinishSelection(gpu);
                int priorAlpha = -1;
                foreach (float x in sizes)
                {
                    scene.transform.localScale = Scale(x);
                    Submit();
                    Assert.AreEqual(project, gpu.LastSubmission.PreparedProjection);
                    Assert.IsTrue(gpu.LastSubmission.ScanPass);
                    camera.Render();
                    RenderTexture.active = image;
                    checker.ReadPixels(new Rect(472, 472, 80, 80), 0, 0, false);
                    RenderTexture.active = prior;
                    var data = checker.GetPixels32();
                    if (subpixel)
                    {
                        int along = data[40 * 80 + 41].a;
                        int across = data[41 * 80 + 40].a;
                        Assert.Greater(along, across + 25, $"Scale {x}, alpha {along}/{across}");
                        if (priorAlpha >= 0) Assert.Less(Mathf.Abs(priorAlpha - along), 4);
                        priorAlpha = along;
                        continue;
                    }
                    int horizontal = 0, vertical = 0;
                    for (int i = 0; i < data.Length; ++i)
                    {
                        if (Mathf.Abs(i % 80 - 39.5f) > 16) horizontal += data[i].a;
                        if (Mathf.Abs(i / 80 - 39.5f) > 16) vertical += data[i].a;
                    }
                    Assert.Greater(horizontal, 1000, "Horizontal support at sigma " + x);
                    Assert.Zero(vertical, "Vertical support at sigma " + x);
                }
            }
            finally
            {
                camera.targetTexture = target;
                RenderTexture.active = prior;
                image.Release();
                Object.Destroy(image);
                Object.Destroy(checker);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PublishingAnOrderAfterYawKeepsEdgeMotionContinuous(bool project)
        {
            CheckOrderContinuity(project, new Vector3(1.03217f, 0, 2), new Vector3(0, 0, -.05f),
                new[] { new Vector3(0, -2.5f, 0), new Vector3(0, -1, 0), Vector3.zero }, turn: true);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PublishingAnOrderAfterWalkingKeepsTheSameMusicRay(bool project)
        {
            CheckOrderContinuity(project, Vector3.forward * 2, new Vector3(0, 0, -.05f),
                new[] { new Vector3(.024f, 0, 0), new Vector3(.024f, 0, .04f),
                    new Vector3(.01f, .036f, .052f), Vector3.zero });
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PublishingAnOrderAfterASideStepKeepsNearbyMusicContinuous(bool project)
        {
            CheckOrderContinuity(project, Vector3.forward * 1.15f, new Vector3(0, 0, -.05f),
                new[] { Vector3.right * .26f, Vector3.zero, Vector3.left * .30f, Vector3.zero });
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PublishingAnOrderAfterScalingKeepsMusicContinuous(bool project)
        {
            material.SetFloat("_ScaleFactor", 2f);
            CheckOrderContinuity(project, new Vector3(0, .75f, 1.5f), Vector3.up * .75f, new[] { Vector3.zero });
        }

        [TestCase(false)]
        [TestCase(true)]
        public void OldMusicOrderSuppressesGeometryAcrossATeleport(bool project)
        {
            CheckOrderContinuity(project, Vector3.forward * 1.15f, new Vector3(0, 0, -.05f),
                new[] { Vector3.right * .55f }, teleport: true);
        }

        [Test]
        public void PublishingAnOrderKeepsTheRimOfAMovingShadowContinuous()
        {
            CheckOrderContinuity(false, Vector3.forward * 2, new Vector3(0, 0, -.05f),
                new[] { new Vector3(.024f, 0, 0) }, shadow: true);
        }

        private void CheckOrderContinuity(bool project, Vector3 position, Vector3 start, Vector3[] steps,
            bool turn = false, bool shadow = false, bool teleport = false)
        {
            if (QualitySettings.activeColorSpace != ColorSpace.Linear)
                Assert.Ignore("The display-space composite requires a linear project.");
            if (project && !ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            using var gpu = new QuestSplatRenderer(material, 1, true, null);
            var source = new Vector3(-position.x, position.y, position.z);
            Assert.IsTrue(gpu.Prepare(default, new[] { source }, new[] { Vector3.right },
                new[] { 1f }, new[] { new Vector3(.000225f, 0, 0) },
                new[] { new Vector3(.000225f, 0, .000225f) }, 0));
            if (project)
                Assert.IsTrue(gpu.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"),
                    LoadProjectionShader(), Shader.Find("Hidden/SplatXR/QuestScanPrepared"), 1));
            const int w = 601, h = 572;
            var pass = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            var image = new RenderTexture(w, h, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var checker = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
            var prior = RenderTexture.active;
            var field = QuestSplatField.Sample(QuestFieldPattern.Crystal, position,
                1.36, new Vector3(.9f, .8f, .7f), .95f);
            void Submit() => gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default,
                0, 0, trimEdges: true, denseProxies: true, scanComposite: pass, isolatedScanSide: 482,
                gameColor: default(QuestSplatColor).WithField(field));
            var caster = shadow ? camera.gameObject.AddComponent<SphereCollider>() : null;
            (Vector2 center, float intensity) Measure()
            {
                Assert.AreEqual(project, gpu.LastSubmission.PreparedProjection);
                Assert.AreEqual(QuestFieldPattern.Crystal, gpu.LastSubmission.GameField);
                Assert.AreEqual(1, gpu.LastSubmission.Splats);
                camera.Render();
                RenderTexture.active = image;
                checker.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                RenderTexture.active = prior;
                var data = checker.GetPixels32();
                int alpha = 0, light = 0;
                long x = 0, y = 0;
                for (int i = 0; i < data.Length; ++i)
                {
                    alpha += data[i].a;
                    light += data[i].r + data[i].g + data[i].b;
                    x += data[i].a * (i % w);
                    y += data[i].a * (i / w);
                }
                Assert.Greater(alpha, 200);
                return (new Vector2((float)x / alpha, (float)y / alpha), (float)light / alpha);
            }
            camera.enabled = false;
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            try
            {
                camera.targetTexture = image;
                Assert.IsTrue(image.Create());
                camera.fieldOfView = 60;
                camera.transform.position = start;
                Submit();
                FinishSelection(gpu);
                Submit();
                int order = gpu.LastSubmission.Order;
                // Both draws have the same head pose, one ID and a frozen beat.
                // Only the asynchronous visibility result changes between them.
                material.SetFloat("_ScaleFactor", 1f);
                foreach (Vector3 step in steps)
                {
                    if (turn) camera.transform.rotation = Quaternion.Euler(step);
                    else camera.transform.position = start + step;
                    if (shadow)
                    {
                        // Graze the thin penumbra of a 5 cm sphere on the foot of the crystal.
                        caster.radius = .05f;
                        caster.center = new Vector3(-.1129603f, .1173904f, 1.9505905f) - camera.transform.position;
                        gpu.SetSphereShadow(caster, Vector3.down, 1f, .8f);
                    }
                    Submit();
                    Assert.AreEqual(order, gpu.LastSubmission.Order);
                    var held = Measure();
                    Assert.AreEqual(shadow, gpu.UsingSphereShadow);
                    FinishSelection(gpu);
                    Submit();
                    Assert.AreNotEqual(order, gpu.LastSubmission.Order);
                    order = gpu.LastSubmission.Order;
                    var fresh = Measure();
                    if (teleport)
                    {
                        // When the order is too old for a safe ray intersection, the
                        // field still colors the surface, and motion waits for a new key.
                        var rest = (Vector2)camera.WorldToScreenPoint(position) - Vector2.one * .5f;
                        Assert.Less(Vector2.Distance(held.center, rest), .15f, "Stale geometry at a teleport");
                        Assert.Greater(Vector2.Distance(fresh.center, rest), 5f, "Missing motion at the new pose");
                    }
                    else
                        Assert.Less(Vector2.Distance(held.center, fresh.center), .15f, $"Pose {step}, {held} -> {fresh}");
                    if (shadow)
                    {
                        Assert.AreEqual(held.intensity, fresh.intensity, .02f, "Changing the order moved the shadow");
                        gpu.SetSphereShadow(null, Vector3.down, 1f, .8f);
                        Submit();
                        Assert.Greater(Measure().intensity, fresh.intensity * 1.1f, "Expected visible shading");
                    }
                }
            }
            finally
            {
                camera.targetTexture = target;
                RenderTexture.active = prior;
                image.Release();
                Object.Destroy(image);
                Object.Destroy(checker);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MovingTheInfluenceChangesTheGainWithoutMovingThePattern(bool project)
        {
            if (QualitySettings.activeColorSpace != ColorSpace.Linear)
                Assert.Ignore("The display-space composite requires a linear project.");
            if (project && !ProjectionBackend) Assert.Ignore("No prepared projection for this backend.");
            using var gpu = new QuestSplatRenderer(material, 1, true, null);
            // Exact binary offsets make the mask at half radius equal to a
            // global mix of (1 - 1/4)^2 on the same point.
            var p = new Vector3(.125f, -.125f, 4);
            var anchor = new Vector3(-.25f, .25f, 3.625f);
            Assert.IsTrue(gpu.Prepare(default, new[] { new Vector3(-p.x, p.y, p.z) }, new[] { Vector3.right },
                new[] { 1f }, new[] { new Vector3(.0009f, 0, 0) },
                new[] { new Vector3(.0009f, 0, .0009f) }, 0));
            if (project)
                Assert.IsTrue(gpu.PrepareScanProjection(Shader.Find("Hidden/SplatXR/QuestScanEyes"),
                    LoadProjectionShader(), Shader.Find("Hidden/SplatXR/QuestScanPrepared"), 1));
            const int size = 512;
            var pass = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            var image = new RenderTexture(size, size, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var checker = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
            var prior = RenderTexture.active;
            void Submit(QuestSplatField field) =>
                gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default,
                    0, 0, trimEdges: true, denseProxies: true, scanComposite: pass, isolatedScanSide: 480,
                    gameColor: default(QuestSplatColor).WithField(field));
            Color32[] Draw(QuestSplatField field)
            {
                Submit(field);
                Assert.AreEqual(project, gpu.LastSubmission.PreparedProjection);
                Assert.AreEqual(field.Pattern, gpu.LastSubmission.GameField);
                Assert.AreEqual(1, gpu.LastSubmission.Splats);
                camera.Render();
                RenderTexture.active = image;
                checker.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
                RenderTexture.active = prior;
                return checker.GetPixels32();
            }
            camera.enabled = false;
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            try
            {
                camera.targetTexture = image;
                Assert.IsTrue(image.Create());
                camera.fieldOfView = 60;
                Submit(default);
                FinishSelection(gpu);
                foreach (var mode in new[] { QuestFieldPattern.Shockwave, QuestFieldPattern.VoxelWave,
                                             QuestFieldPattern.Helix, QuestFieldPattern.Crystal })
                {
                    QuestSplatField Sample(float gain, float radius = 0) =>
                        QuestSplatField.Sample(mode, anchor, 1.36, Vector3.one, 1, gain, 1, radius);
                    var field = Sample(1);
                    var full = Draw(field);
                    var half = Draw(Sample(.5625f));
                    var hidden = Draw(Sample(1, .125f));
                    Assert.IsTrue(System.Array.Exists(half, c => c.a > 4));
                    Assert.IsFalse(System.Linq.Enumerable.SequenceEqual(full, half), "Gain had no effect for " + mode);
                    Assert.IsFalse(System.Linq.Enumerable.SequenceEqual(hidden, half), "No field for " + mode);
                    void Same(Color32[] reference, QuestSplatField f, string name) =>
                        Assert.IsTrue(System.Linq.Enumerable.SequenceEqual(reference, Draw(f)), mode + " " + name);
                    Same(full, field.WithInfluence(p, 2), "center");
                    Same(half, field.WithInfluence(p - Vector3.right, 2), "left");
                    Same(half, field.WithInfluence(p + Vector3.right, 2), "right");
                    Same(half, field.WithInfluence(p + Vector3.up, 2), "above");
                    Same(half, field.WithInfluence(p - Vector3.forward, 2), "front");
                    Same(hidden, field.WithInfluence(p + 2 * Vector3.up, 2), "edge");
                    Same(full, field.WithQuietZone(), "far field");
                    var near = Draw(field.WithQuietZone(5));
                    for (int k = 0; k < near.Length; ++k)
                        if (hidden[k].a != near[k].a)
                            Assert.Fail("Motion changed a protected pixel " + k + " for " + mode);
                    Assert.IsFalse(System.Linq.Enumerable.SequenceEqual(full, near));
                    Same(full, field, "following unmasked frame");
                }
            }
            finally
            {
                camera.targetTexture = target;
                RenderTexture.active = prior;
                image.Release();
                Object.Destroy(image);
                Object.Destroy(checker);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PublishingAnOrderAfterWalkingKeepsFreeFlightsContinuous(bool shared)
        {
            if (QualitySettings.activeColorSpace != ColorSpace.Linear)
                Assert.Ignore("The display-space composite requires a linear project.");
            using var gpu = new QuestSplatRenderer(material, 1, true, null);
            // Put the sorted splat far to the left. Only the free-flight mesh can
            // contribute to the right half, regardless of the previous sort eye.
            Assert.IsTrue(gpu.Prepare(default, new[] { new Vector3(.86f, 0, 2) }, new[] { Vector3.right },
                new[] { 1f }, new[] { new Vector3(.000225f, 0, 0) },
                new[] { new Vector3(.000225f, 0, .000225f) }, 0));
            var grid = LaunchGrid();
            gpu.Fragments = new QuestFieldFragments(Shader.Find(QuestFieldFragments.Name), grid,
                grid.Length, Vector3.zero, shared ? LoadFlightShader() : null);
            var pass = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            var image = new RenderTexture(512, 512, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var checker = new Texture2D(256, 512, TextureFormat.RGBA32, false, true);
            var prior = RenderTexture.active;
            void Submit(QuestFieldPattern mode)
            {
                var field = QuestSplatField.Sample(mode, new Vector3(.3f, .1f, 4), 1.36, Vector3.one, 1);
                if (mode == QuestFieldPattern.Fireworks) field = field.WithEmitter();
                gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default, 0, 0,
                    scanComposite: pass, gameColor: default(QuestSplatColor).WithField(field));
            }
            Color32[] Capture()
            {
                Assert.AreEqual(shared, gpu.LastSubmission.PreparedFlight);
                Assert.Greater(gpu.LastSubmission.FragmentCount, 64);
                Assert.AreEqual(1, gpu.LastSubmission.Splats);
                camera.Render();
                RenderTexture.active = image;
                checker.ReadPixels(new Rect(256, 0, 256, 512), 0, 0, false);
                RenderTexture.active = prior;
                return checker.GetPixels32();
            }
            camera.enabled = false;
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            try
            {
                camera.targetTexture = image;
                Assert.IsTrue(image.Create());
                camera.fieldOfView = 60;
                Submit(QuestFieldPattern.Fireworks);
                FinishSelection(gpu);
                Submit(QuestFieldPattern.Fireworks);
                int order = gpu.LastSubmission.Order;
                int count = 0;
                foreach (QuestFieldPattern mode in System.Enum.GetValues(typeof(QuestFieldPattern)))
                {
                    if (!QuestFieldFragments.Supports(mode)) continue;
                    camera.transform.position = (++count % 2 == 0) ? Vector3.zero : new Vector3(.024f, 0, .04f);
                    Submit(mode);
                    Assert.AreEqual(order, gpu.LastSubmission.Order);
                    Color32[] held = Capture();
                    FinishSelection(gpu);
                    Submit(mode);
                    Assert.AreNotEqual(order, gpu.LastSubmission.Order);
                    order = gpu.LastSubmission.Order;
                    Color32[] current = Capture();
                    Assert.IsTrue(System.Array.Exists(held, p => p.a > 4), "No flight for " + mode);
                    Assert.IsTrue(System.Linq.Enumerable.SequenceEqual(held, current), "Flight moved for " + mode);
                }
                Assert.AreEqual(13, count);
            }
            finally
            {
                camera.targetTexture = target;
                RenderTexture.active = prior;
                image.Release();
                Object.Destroy(image);
                Object.Destroy(checker);
            }
        }

        private static ComputeShader LoadFlightShader()
        {
            string path = UnityEditor.AssetDatabase.GUIDToAssetPath("8cb729ad838e423dbfb42002c85e8f72");
            var shader = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
            Assert.IsNotNull(shader, "The optional SplatXR flight shader must be present in the toolkit.");
            return shader;
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FlightInfluenceFollowsTheActualLaunchPoint(bool shared)
        {
            var grid = LaunchGrid();
            using var parts = new QuestFieldFragments(Shader.Find(QuestFieldFragments.Name), grid,
                grid.Length, Vector3.zero, shared ? LoadFlightShader() : null);
            using var commands = new CommandBuffer();
            var image = new Texture2D(target.width, target.height, TextureFormat.RGBAFloat, false, true);
            var point = new Vector3(.3f, .1f, 4);
            Color[] Capture(bool emitter, Vector3 center, float radius, float quiet = 0)
            {
                const QuestFieldPattern mode = QuestFieldPattern.Fireworks;
                var field = QuestSplatField.Sample(mode, point, 1.36, Vector3.one, 1)
                    .WithInfluence(center, radius).WithEmitter(emitter);
                var block = LaunchBlock(parts, field);
                block.SetVector("_SplatQuietZone", new Vector4(0, 1, 0, quiet));
                commands.Clear();
                if (shared) Assert.IsTrue(parts.PrepareFlight(commands, block));
                parts.Queue(commands, block, shared);
                block.Clear();
                return LaunchImage(commands, image);
            }
            try
            {
                // All mesh anchors have z=3.8. Only the redirected accent can
                // start inside the 5 cm sphere around the program origin.
                Assert.IsFalse(System.Array.Exists(Capture(true, point, .05f, 5), c => c.a > 0));
                Assert.IsFalse(System.Array.Exists(Capture(false, point, 0, 5), c => c.a > 0));
                var accent = Capture(true, point, .05f);
                Assert.IsTrue(System.Array.Exists(accent, c => c.a > .01f));
                Assert.IsFalse(System.Array.Exists(Capture(false, point, .05f), c => c.a > 0));
                var elsewhere = point + 4f * Vector3.up;
                Assert.IsFalse(System.Array.Exists(Capture(true, elsewhere, .05f), c => c.a > 0));
                var original = Capture(false, point, 0);
                Assert.IsTrue(System.Array.Exists(original, c => c.a > .01f));
                // The two spheres have identical weights on the planar grid.
                // Neither the grid nor the flight phase may follow the mask.
                var plane = new Vector3(0, 0, grid[0].z);
                var near = Capture(false, plane - .125f * Vector3.forward, 2);
                var far = Capture(false, plane + .125f * Vector3.forward, 2);
                Assert.IsTrue(System.Array.Exists(near, c => c.a > .01f));
                Assert.IsFalse(System.Linq.Enumerable.SequenceEqual(original, near));
                Assert.IsTrue(System.Linq.Enumerable.SequenceEqual(near, far));
                Assert.IsFalse(System.Array.Exists(Capture(false, elsewhere, 1), c => c.a > 0));
                Assert.IsTrue(System.Linq.Enumerable.SequenceEqual(original, Capture(false, point, 0)));
                Assert.IsTrue(System.Linq.Enumerable.SequenceEqual(accent, Capture(true, point, .05f)));
            }
            finally { Object.Destroy(image); }
        }

        [Test]
        public void SharedFlightKeepsBothVariantsAndEachQueuedBeat()
        {
            var motion = LoadFlightShader();
            var shader = Shader.Find(QuestFieldFragments.Name);
            var points = LaunchGrid();
            using var parts = new QuestFieldFragments(shader, points, points.Length, Vector3.zero, motion);
            using var direct = new CommandBuffer();
            using var current = new CommandBuffer();
            using var held = new CommandBuffer();
            var image = new Texture2D(target.width, target.height, TextureFormat.RGBAFloat, false, true);
            int checkedModes = 0;
            void Schedule(CommandBuffer queue, MaterialPropertyBlock block)
            {
                queue.Clear();
                Assert.IsTrue(parts.PrepareFlight(queue, block));
                parts.Queue(queue, block, true);
            }
            try
            {
                Assert.Greater(parts.Count, 64);
                Assert.AreNotEqual(0, parts.Count % 64, "exercise the partial final group");
                var first = LaunchBlock(parts, QuestFieldPattern.Fireworks, 1.36, 1, true);
                Schedule(held, first);
                var fire = LaunchImage(held, image);
                Assert.IsTrue(System.Array.Exists(fire, c => c.a > .1f));
                first.Clear();
                foreach (QuestFieldPattern mode in System.Enum.GetValues(typeof(QuestFieldPattern)))
                {
                    if (!QuestFieldFragments.Supports(mode)) continue;
                    ++checkedModes;
                    foreach (bool emitter in new[] { false, true })
                    {
                        int marks = 0;
                        foreach (double time in new[] { .27, 1.36, 3.71 })
                        {
                            var block = LaunchBlock(parts, mode, time, .77f, emitter);
                            direct.Clear();
                            parts.Queue(direct, block);
                            Schedule(current, block);
                            block.Clear();
                            var expected = LaunchImage(direct, image);
                            var result = LaunchImage(current, image);
                            int edges = 0;
                            float coverage = 0, error = 0;
                            for (int i = 0; i < result.Length; ++i)
                            {
                                if (expected[i].a > .01f) ++marks;
                                Vector4 delta = result[i] - expected[i];
                                error += delta.sqrMagnitude;
                                if (delta.sqrMagnitude > .01f) ++edges;
                                coverage += Mathf.Abs(delta.w);
                            }
                            Assert.IsTrue(float.IsFinite(error));
                            Assert.LessOrEqual(edges, 8, mode + " changed visible pieces");
                            Assert.Less(coverage, 3f, mode + " changed alpha");
                        }
                        Assert.Positive(marks, mode + " should paint the grid");
                    }
                }
                Assert.AreEqual(13, checkedModes);
                CollectionAssert.AreEqual(fire, LaunchImage(held, image), "replay must restore its own flight data");
                using var legacy = new QuestFieldFragments(shader, points, points.Length, Vector3.zero);
                Assert.IsFalse(legacy.PrepareFlight(current, LaunchBlock(legacy, QuestFieldPattern.Crystal, 1, 1, false)));
            }
            finally { Object.Destroy(image); }
        }

        [UnityTest]
        public IEnumerator LoadingFlightRunsOnceBeforeTheFirstBeat()
        {
            if (QualitySettings.activeColorSpace != ColorSpace.Linear)
                Assert.Ignore("The display-space composite requires a linear project.");
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            renderer.questScanComposite = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2 &&
                renderer.QuestLastSubmission.ScanPass);
            var shader = Shader.Find(QuestFieldFragments.Name);
            Assert.AreEqual(2, library.PrepareSharedFieldFragments(shader, Vector3.zero, LoadFlightShader()));

            var sender = scene.AddComponent<FlightLoadRequester>();
            var driver = camera.gameObject.AddComponent<PortalCaptureDriver>();
            var seen = new List<QuestSubmission>();
            void Observe(Camera view)
            {
                if (view != camera) return;
                var draw = renderer.QuestLastSubmission;
                if (draw.InFrame(Time.frameCount) && (seen.Count == 0 || seen[seen.Count - 1].Frame != draw.Frame))
                    seen.Add(draw);
            }
            Camera.onPostRender += Observe;
            driver.Capture = camera.Render;
            try
            {
                // A coroutine can resume after the normal renderer Update.
                // A late request cannot patch an existing submission or leak
                // into a later frame.
                double deadline = Time.realtimeSinceStartupAsDouble + 5;
                yield return new WaitUntil(() => renderer.QuestLastSubmission.InFrame(Time.frameCount) ||
                    Time.realtimeSinceStartupAsDouble > deadline);
                Assert.IsTrue(renderer.QuestLastSubmission.InFrame(Time.frameCount));
                Assert.IsTrue(library.RequestFieldWarmup());
                int late = Time.frameCount;
                yield return WaitFor(() => seen.Exists(x => x.Frame > late));
                Assert.IsFalse(seen.Exists(x => x.FlightWarmup));
                sender.Pending = library;
                yield return WaitFor(() => sender.Accepted >= 0 && seen.Exists(x => x.Frame > sender.Accepted));
                var draws = seen.FindAll(x => x.FlightWarmup);
                Assert.AreEqual(1, draws.Count);
                Assert.AreEqual(sender.Accepted, draws[0].Frame);
                Assert.IsTrue(draws[0].ScanPass);
                Assert.AreEqual(QuestFieldPattern.Off, draws[0].GameField);
                Assert.IsFalse(draws[0].PreparedFlight);
                Assert.Zero(draws[0].FragmentCount);
            }
            finally
            {
                Camera.onPostRender -= Observe;
                driver.Capture = null;
            }
        }

        [UnityTest]
        public IEnumerator LoadingFlightWarmupIsInvisibleAndExpires()
        {
            if (QualitySettings.activeColorSpace != ColorSpace.Linear)
                Assert.Ignore("The display-space composite requires a linear project.");
            Assert.IsFalse(library.RequestFieldWarmup());
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2);
            var shader = Shader.Find(QuestFieldFragments.Name);
            var pass = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            camera.enabled = false;
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            var gpu = library.Current;
            var tex = new Texture2D(129, 129, TextureFormat.RGBA32, false, true);
            var prior = RenderTexture.active;
            void Submit(bool warming, bool music = false)
            {
                var field = music ? QuestSplatField.Sample(QuestFieldPattern.Fireworks,
                    Vector3.forward * 2, 1.36, Vector3.one, 1).WithEmitter() : default;
                gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default, 0, 0,
                    scanComposite: pass, gameColor: default(QuestSplatColor).WithField(field));
                var draw = gpu.LastSubmission;
                Assert.IsTrue(draw.ScanPass);
                Assert.AreEqual(warming, draw.FlightWarmup);
                Assert.AreEqual(music, draw.PreparedFlight);
                Assert.AreEqual(music ? 2 : 0, draw.FragmentCount);
                Assert.AreEqual(music ? QuestFieldPattern.Fireworks : QuestFieldPattern.Off, draw.GameField);
            }
            Color32[] Capture()
            {
                camera.Render();
                RenderTexture.active = target;
                tex.ReadPixels(new Rect(0, 0, 129, 129), 0, 0, false);
                RenderTexture.active = prior;
                return tex.GetPixels32();
            }
            try
            {
                Assert.IsFalse(library.RequestFieldWarmup());
                Assert.AreEqual(2, library.PrepareFieldFragments(shader, Vector3.zero));
                Assert.IsFalse(library.RequestFieldWarmup(), "The vertex fallback must not receive an idle draw.");
                Submit(false);
                var idle = Capture();
                Assert.IsTrue(System.Array.Exists(idle, p => p.a > 0));
                var flight = LoadFlightShader();
                Assert.AreEqual(2, library.PrepareSharedFieldFragments(shader, Vector3.zero, flight));
                Submit(false);
                CollectionAssert.AreEqual(idle, Capture(), "Preparing the mesh is opt-in and silent.");
                Assert.IsTrue(library.RequestFieldWarmup());
                Submit(true);
                CollectionAssert.AreEqual(idle, Capture(), "No hidden piece can leave a color or alpha trace.");
                Submit(false);
                CollectionAssert.AreEqual(idle, Capture(), "Only one submission consumes the request.");
                Assert.IsTrue(library.RequestFieldWarmup());
                gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default, 0, 0);
                Assert.IsFalse(gpu.LastSubmission.ScanPass);
                Assert.IsFalse(gpu.LastSubmission.FlightWarmup);
                Assert.Zero(gpu.LastSubmission.FragmentCount);
                // A direct draw may still be queued for this camera. Finish it
                // before comparing pixels of the next standalone scan.
                Capture();
                Submit(false);
                Submit(false, true);
                var fireworks = Capture();
                CollectionAssert.AreNotEqual(idle, fireworks);
                Assert.IsTrue(library.RequestFieldWarmup());
                Submit(false, true);
                CollectionAssert.AreEqual(fireworks, Capture(), "A live beat always wins.");
                Submit(false);
                CollectionAssert.AreEqual(idle, Capture(), "An actual flight also consumes the request.");
                Assert.IsTrue(library.RequestFieldWarmup());
                Submit(true);
                CollectionAssert.AreEqual(idle, Capture(), "No motion from the previous emitter can survive.");
                Assert.IsTrue(library.RequestFieldWarmup());
                yield return null;
                Submit(false);
                CollectionAssert.AreEqual(idle, Capture(), "A missed loading frame must not warm up later.");
                Assert.IsTrue(library.RequestFieldWarmup());
                Assert.AreEqual(2, library.PrepareSharedFieldFragments(shader, Vector3.zero, flight));
                Submit(false);
                Assert.IsTrue(library.RequestFieldWarmup());
                Submit(true);
                library.ClearFieldFragments();
                Assert.IsFalse(library.RequestFieldWarmup());
                CollectionAssert.AreEqual(idle, Capture(), "Retain queued buffers until the final scan is drawn.");
                Submit(false);
                CollectionAssert.AreEqual(idle, Capture());
            }
            finally
            {
                RenderTexture.active = prior;
                Object.Destroy(tex);
            }
        }

        [UnityTest]
        public IEnumerator ScanPassSharesFlightOnlyUntilItsMeshIsCleared()
        {
            if (QualitySettings.activeColorSpace != ColorSpace.Linear)
                Assert.Ignore("The display-space composite requires a linear project.");
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2);
            var shader = Shader.Find(QuestFieldFragments.Name);
            Assert.AreEqual(2, library.PrepareSharedFieldFragments(shader, Vector3.zero, LoadFlightShader()));
            var pass = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            camera.enabled = false;
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            var gpu = library.Current;
            void Submit(QuestFieldPattern mode)
            {
                var field = QuestSplatField.Sample(mode, Vector3.forward * 2, 1.36, Vector3.one, 1).WithEmitter();
                gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default, 0, 0,
                    scanComposite: pass, gameColor: default(QuestSplatColor).WithField(field));
                Assert.IsTrue(gpu.LastSubmission.ScanPass);
            }
            Submit(QuestFieldPattern.Fireworks);
            Assert.AreEqual(2, gpu.LastSubmission.FragmentCount);
            Assert.IsTrue(gpu.LastSubmission.PreparedFlight);
            Assert.Greater(Sample().a, 0);
            Submit(QuestFieldPattern.Heartbeat);
            Assert.IsFalse(gpu.LastSubmission.PreparedFlight);
            Assert.Zero(gpu.LastSubmission.FragmentCount);
            Submit(QuestFieldPattern.VoxelWave);
            Assert.IsTrue(gpu.LastSubmission.PreparedFlight);
            library.ClearFieldFragments();
            Assert.IsNotEmpty(camera.GetCommandBuffers(CameraEvent.BeforeForwardAlpha));
            Assert.Greater(Sample().a, 0, "clearing pieces cannot cancel a queued scan");
            Submit(QuestFieldPattern.VoxelWave);
            Assert.IsFalse(gpu.LastSubmission.PreparedFlight);
            Assert.Zero(gpu.LastSubmission.FragmentCount);
            Assert.Greater(Sample().a, 0, "the next draw contains just the scan");
            camera.RemoveAllCommandBuffers();
            Assert.AreEqual(2, library.PrepareFieldFragments(shader, Vector3.zero));
            Submit(QuestFieldPattern.Fireworks);
            Assert.AreEqual(2, gpu.LastSubmission.FragmentCount);
            Assert.IsFalse(gpu.LastSubmission.PreparedFlight);
            Assert.Greater(Sample().a, 0, "restore a cleared camera");
            using var other = new CommandBuffer { name = "Unrelated game effect" };
            camera.AddCommandBuffer(CameraEvent.AfterEverything, other);
            try
            {
                Submit(QuestFieldPattern.VoxelWave);
                const CameraEvent stage = CameraEvent.BeforeForwardAlpha;
                Assert.AreEqual(1, camera.GetCommandBuffers(stage).Length);
                camera.RemoveCommandBuffers(stage);
                Assert.AreEqual(1, camera.commandBufferCount);
                Submit(QuestFieldPattern.VoxelWave);
                Assert.AreEqual(1, camera.GetCommandBuffers(stage).Length, "Recover only the missing scan");
                Assert.Greater(Sample().a, 0);
                Assert.AreEqual(1, camera.GetCommandBuffers(CameraEvent.AfterEverything).Length);
            }
            finally { camera.RemoveCommandBuffer(CameraEvent.AfterEverything, other); }
        }
#endif

        [UnityTest]
        public IEnumerator MusicFieldMovesRealGeometryInBothEyesAndReleasesWithoutAnOrderChange()
        {
            library.initialFile = red;
            renderer.questSplatBudget = 2;
            renderer.questFrustumPadding = 0;
            renderer.questPortalCommands = true;
            var input = scene.AddComponent<SplatAudioResponse>();
            input.motion = 0;
            input.colorMix = 0;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2 && Sample().r > .9f);
            yield return null;
            var gpu = library.Current;
            var eyes = new Camera[2];
            var tex = new Texture2D(129, 129, TextureFormat.RGBA32, false, true);
            var pending = typeof(QuestSplatRenderer).GetField("pending",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            void Draw() => renderer.DrawQuest(gpu, camera, material, eyes[0], eyes[1]);
            Color32[] Capture(int eye)
            {
                var old = RenderTexture.active;
                try
                {
                    eyes[eye].Render();
                    RenderTexture.active = eyes[eye].targetTexture;
                    tex.ReadPixels(new Rect(0, 0, 129, 129), 0, 0, false);
                    return tex.GetPixels32();
                }
                finally { RenderTexture.active = old; }
            }
            try
            {
                for (int i = 0; i < eyes.Length; ++i)
                {
                    var eye = eyes[i] = new GameObject("Field eye").AddComponent<Camera>();
                    eye.transform.SetParent(camera.transform, false);
                    eye.transform.localPosition = (i == 0 ? Vector3.left : Vector3.right) * .032f;
                    eye.stereoTargetEye = StereoTargetEyeMask.None;
                    eye.cullingMask = 1 << scene.layer;
                    eye.clearFlags = CameraClearFlags.SolidColor;
                    eye.backgroundColor = Color.clear;
                    eye.fieldOfView = 60;
                    eye.targetTexture = new RenderTexture(target.descriptor);
                    Assert.IsTrue(eye.targetTexture.Create());
                }
                Draw();
                if (pending.GetValue(gpu) != null) FinishSelection(gpu);
                Draw();
                int order = gpu.LastSubmission.Order;
                var rest = new[] { Capture(0), Capture(1) };
                Vector3 center = new Vector3(.11f, -.26f, 1.65f);
                var failures = new List<string>();
                foreach (QuestFieldPattern mode in System.Enum.GetValues(typeof(QuestFieldPattern)))
                {
                    if (mode == QuestFieldPattern.Off) continue;
                    var changed = new int[2];
                    var colored = new int[2];
                    for (int sample = 0; sample < 8; ++sample)
                    {
                        // Local masks and moving seams can miss a two-splat fixture.
                        // Probe several rest coordinates as well as several phases.
                        Vector3 point = (int)mode <= 24 || sample < 4 ? center :
                            new Vector3(.92f * Mathf.Cos(sample * 3.17f), .69f * Mathf.Sin(sample * 1.49f), 1.2f + .27f * (sample - 4));
                        var field = QuestSplatField.Sample(mode, point, .13 + sample * .543, Vector3.one, .92f);
                        Assert.IsTrue(input.SetFieldFrame(field));
                        Draw();
                        Assert.AreEqual(mode, gpu.LastSubmission.GameField);
                        Assert.AreEqual(2, gpu.LastSubmission.Passes);
                        Assert.AreEqual(2, gpu.LastSubmission.Splats);
                        Assert.AreEqual(order, gpu.LastSubmission.Order);
                        for (int eye = 0; eye < 2; ++eye)
                        {
                            var image = Capture(eye);
                            for (int i = 0; i < image.Length; ++i)
                            {
                                if (System.Math.Abs(image[i].a - rest[eye][i].a) > 16) changed[eye]++;
                                // A red brush on the red fixture can change value without
                                // adding green or blue. Compare premultiplied red to alpha.
                                if (image[i].g + image[i].b > 16 ||
                                    ((int)mode > 24 && System.Math.Abs(image[i].r - image[i].a) > 16)) colored[eye]++;
                            }
                        }
                    }
                    for (int eye = 0; eye < 2; ++eye)
                    {
                        if (changed[eye] <= 20 || colored[eye] <= 20)
                            failures.Add($"{mode} eye {eye}: silhouette {changed[eye]}, color {colored[eye]}");
                    }
                }
                Assert.IsEmpty(failures, string.Join("\n", failures));
                var fire = QuestSplatField.Sample(QuestFieldPattern.Fireworks, center, 1, Vector3.one, 1);
                Assert.IsTrue(input.SetFieldFrame(fire));
                Draw();
                var alone = new[] { Capture(0), Capture(1) };
                Assert.AreEqual(0, gpu.LastSubmission.FragmentCount);
                var fragments = Shader.Find("SplatXR/QuestFieldFragments");
                Assert.AreEqual(0, library.PrepareFieldFragments(null, Vector3.zero));
                Assert.AreEqual(2, library.PrepareFieldFragments(fragments, Vector3.zero));
                foreach (var mode in new[] { QuestFieldPattern.VoxelWave, QuestFieldPattern.Fountain,
                    QuestFieldPattern.Supernova, QuestFieldPattern.Fireworks })
                {
                    var changedPieces = new bool[2];
                    for (int step = 0; step < 18; ++step)
                    {
                        Assert.IsTrue(input.SetFieldFrame(QuestSplatField.Sample(mode,
                            center, .167 * step, Vector3.one, 1)));
                        Draw();
                        Assert.AreEqual(2, gpu.LastSubmission.FragmentCount);
                        Assert.AreEqual(2, gpu.LastSubmission.Splats);
                        Assert.AreEqual(order, gpu.LastSubmission.Order);
                        var with = new[] { Capture(0), Capture(1) };
                        var saved = gpu.Fragments;
                        gpu.Fragments = null;
                        Draw();
                        Assert.AreEqual(0, gpu.LastSubmission.FragmentCount);
                        for (int eye = 0; eye < 2; ++eye)
                        {
                            Color32[] image = Capture(eye);
                            for (int i = 0; i < image.Length; ++i)
                                if (System.Math.Abs(with[eye][i].g - image[i].g) > 12 ||
                                    System.Math.Abs(with[eye][i].b - image[i].b) > 12 ||
                                    System.Math.Abs(with[eye][i].r - image[i].r) > 12) changedPieces[eye] = true;
                        }
                        gpu.Fragments = saved;
                    }
                    Assert.IsTrue(changedPieces[0] && changedPieces[1], mode.ToString());
                }
                // Put the accent away from the original launch points. It must
                // move the additional geometry and leave the visible order intact.
                var accent = QuestSplatField.Sample(QuestFieldPattern.Fireworks,
                    new Vector3(.38f, .22f, 2.4f), .73, Vector3.one, 1, radius: .05f);
                Assert.IsTrue(input.SetFieldFrame(accent));
                Draw();
                var off = new[] { Capture(0), Capture(1) };
                Assert.IsTrue(input.SetFieldFrame(accent.WithEmitter()));
                Draw();
                Assert.AreEqual(2, gpu.LastSubmission.FragmentCount);
                Assert.AreEqual(2, gpu.LastSubmission.Splats);
                Assert.AreEqual(order, gpu.LastSubmission.Order);
                for (int eye = 0; eye < 2; ++eye)
                    CollectionAssert.AreNotEqual(off[eye], Capture(eye), "expected a local burst");
                Assert.IsTrue(input.SetFieldFrame(accent));
                Draw();
                for (int eye = 0; eye < 2; ++eye)
                    CollectionAssert.AreEqual(off[eye], Capture(eye), "stale local burst");
                // A fixed original chooses a known seed. A small mask keeps
                // the test card still while the selected piece changes model.
                void CheckTrail(QuestFieldPattern mode, Vector3 source, double t)
                {
                    var normal = gpu.Fragments;
                    using var single = new QuestFieldFragments(fragments, new[] { source }, 1, Vector3.zero);
                    try
                    {
                        gpu.Fragments = single;
                        Color32[][] At(double beat)
                        {
                            var field = QuestSplatField.Sample(mode, Vector3.forward * 4,
                                beat, Vector3.one, 1, radius: .05f).WithEmitter();
                            Assert.IsTrue(input.SetFieldFrame(field));
                            Draw();
                            Assert.AreEqual(1, gpu.LastSubmission.FragmentCount);
                            return new[] { Capture(0), Capture(1) };
                        }
                        var prev = At(t - .0001);
                        var after = At(t + .0001);
                        var middle = At(t);
                        int painted = 0, jumps = 0;
                        for (int eye = 0; eye < 2; ++eye)
                            for (int i = 0; i < middle[eye].Length; ++i)
                            {
                                int delta = middle[eye][i].a - rest[eye][i].a;
                                if (delta > 12) ++painted;
                                if (System.Math.Abs(prev[eye][i].a - middle[eye][i].a) > 48 ||
                                    System.Math.Abs(after[eye][i].a - middle[eye][i].a) > 48) ++jumps;
                            }
                        Assert.Positive(painted, mode + " must still be visible");
                        Assert.LessOrEqual(jumps, 1, mode + " changed shape at high opacity");
                    }
                    finally { gpu.Fragments = normal; }
                }
                CheckTrail(QuestFieldPattern.Supernova, Vector3.forward * 4, .91279);
                CheckTrail(QuestFieldPattern.Comets, new Vector3(-.4f, -.7f, 4), 1.4215234375);
                input.ResetSignals();
                Draw();
                Assert.AreEqual(0, gpu.LastSubmission.FragmentCount);
                for (int eye = 0; eye < 2; ++eye)
                    CollectionAssert.AreEqual(rest[eye], Capture(eye), "no stale mesh");
                Assert.IsTrue(input.SetFieldFrame(accent.WithEmitter()));
                Draw();
                Assert.IsTrue(gpu.PortalQueued(eyes[0], eyes[1]));
                Assert.IsFalse(gpu.LastSubmission.PreparedFlight, "a portal must use the direct vertex path");
                var queued = new[] { Capture(0), Capture(1) };
                library.ClearFieldFragments();
                Assert.IsNull(gpu.Fragments);
                Assert.IsTrue(gpu.PortalQueued(eyes[0], eyes[1]), "keep both submitted portal images");
                for (int eye = 0; eye < 2; ++eye) CollectionAssert.AreEqual(queued[eye], Capture(eye));
                Assert.IsTrue(input.SetFieldFrame(fire));
                Assert.IsTrue(input.SetPulseFrame(
                    new QuestLocalPulse(new Vector3(0, 0, 2), .34f, .4f, Vector3.up, 2),
                    new QuestLocalPulse(new Vector3(-.6f, 0, 2), .34f, -.4f, Vector3.forward, 2)));
                Assert.IsTrue(input.SetWaveFrame(QuestLightWave.Shell(center, .4f, .3f, Vector3.one, .8f)));
                Draw();
                Assert.IsTrue(gpu.LastSubmission.GameWave);
                Assert.AreEqual(fire.Pattern, gpu.LastSubmission.GameField);
                Assert.Less(gpu.LastSubmission.GameMotionGain2, 0);
                Assert.Greater(gpu.LastSubmission.GameMotionGain, 0);
                for (int eye = 0; eye < 2; ++eye)
                    CollectionAssert.AreNotEqual(alone[eye], Capture(eye));
                Assert.IsTrue(input.SetPulseFrame(default));
                Assert.IsTrue(input.SetWaveFrame(default));
                Draw();
                for (int eye = 0; eye < 2; ++eye)
                    CollectionAssert.AreEqual(alone[eye], Capture(eye), "no stale contact");
                input.ResetSignals();
                Draw();
                Assert.AreEqual(QuestFieldPattern.Off, gpu.LastSubmission.GameField);
                for (int eye = 0; eye < 2; ++eye)
                    CollectionAssert.AreEqual(rest[eye], Capture(eye));
                Assert.IsTrue(input.SetFieldFrame(fire));
                yield return null;
                input.BindToPose();
                Assert.IsFalse(renderer.QuestColor.Field.Active);
                Assert.IsTrue(input.SetFieldFrame(fire));
                input.enabled = false;
                Assert.IsFalse(renderer.QuestColor.Field.Active);
                Assert.IsFalse(input.SetFieldFrame(fire));
            }
            finally
            {
                Object.Destroy(tex);
                foreach (var eye in eyes)
                {
                    if (!eye) continue;
                    var image = eye.targetTexture;
                    eye.targetTexture = null;
                    Object.Destroy(eye.gameObject);
                    if (image) Object.Destroy(image);
                }
            }
        }

        [UnityTest]
        public IEnumerator GamePulsePairKeepsEachAccentWithItsOwnHand()
        {
            library.initialFile = red;
            renderer.questSplatBudget = 2;
            renderer.questFrustumPadding = 0;
            renderer.questPortalCommands = true;
            var input = scene.AddComponent<SplatAudioResponse>();
            input.motion = 0;
            input.colorRadius = 0;
            input.colorFrom = SplatAudioResponse.ColorSignals.High;
            input.highColor = Color.blue;
            input.colorMix = .75f;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2 && Sample().r > .9f);
            yield return null;
            var gpu = library.Current;
            var eyes = new Camera[2];
            var line = new Texture2D(129, 1, TextureFormat.RGBAFloat, false, true);
            var field = typeof(QuestSplatRenderer).GetField("pending",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            void Draw() => renderer.DrawQuest(gpu, camera, material, eyes[0], eyes[1]);
            Color[] Capture(int eye)
            {
                var old = RenderTexture.active;
                try
                {
                    eyes[eye].Render();
                    RenderTexture.active = eyes[eye].targetTexture;
                    line.ReadPixels(new Rect(0, 64, 129, 1), 0, 0);
                    return line.GetPixels();
                }
                finally { RenderTexture.active = old; }
            }
            try
            {
                for (int i = 0; i < eyes.Length; ++i)
                {
                    var eye = eyes[i] = new GameObject("Paired hit eye").AddComponent<Camera>();
                    eye.transform.SetParent(camera.transform, false);
                    eye.transform.localPosition = (i == 0 ? Vector3.left : Vector3.right) * .03f;
                    eye.stereoTargetEye = StereoTargetEyeMask.None;
                    eye.cullingMask = 1 << scene.layer;
                    eye.clearFlags = CameraClearFlags.SolidColor;
                    eye.backgroundColor = Color.clear;
                    eye.fieldOfView = 60;
                    eye.targetTexture = new RenderTexture(target.descriptor);
                    Assert.IsTrue(eye.targetTexture.Create());
                }
                Draw();
                if (field.GetValue(gpu) != null) FinishSelection(gpu);
                Draw();
                int order = gpu.LastSubmission.Order;
                var left = new Vector3(0, 0, 2);
                var right = new Vector3(-.6f, 0, 2);
                var basicA = new QuestLocalPulse(left, .34f, .4f);
                var basicB = new QuestLocalPulse(right, .34f, -.4f);
                var a = new QuestLocalPulse(left, .34f, .4f, Vector3.up, 1f);
                var b = new QuestLocalPulse(right, .34f, -.4f, Vector3.forward, 1f);
                Color[][] Show(QuestLocalPulse first, QuestLocalPulse second, bool color)
                {
                    Assert.IsTrue(input.SetPulseFrame(first, second));
                    Draw();
                    Assert.AreEqual(order, gpu.LastSubmission.Order);
                    Assert.AreEqual(2, gpu.LastSubmission.Passes);
                    Assert.AreEqual(color, gpu.LastSubmission.GameColor);
                    return new[] { Capture(0), Capture(1) };
                }
                var plain = Show(basicA, basicB, false);
                var pair = Show(a, b, true);
                var reversed = Show(b, a, true);
                var onlyB = Show(default, b, true);
                var shifted = Show(b, default, true);
                var silent = Show(basicA, basicB, false);
                for (int eye = 0; eye < 2; ++eye)
                {
                    CollectionAssert.AreEqual(plain[eye], silent[eye], "clear both colors");
                    CollectionAssert.AreEqual(pair[eye], reversed[eye], "independent of hand order");
                    CollectionAssert.AreEqual(onlyB[eye], shifted[eye], "second hand moved to first slot");
                    Assert.Greater(pair[eye][64].g, plain[eye][64].g + .04f);
                    Assert.Greater(pair[eye][31].b, plain[eye][31].b + .04f);
                    Assert.Greater(pair[eye][64].g, pair[eye][64].b);
                    Assert.Greater(pair[eye][31].b, pair[eye][31].g);
                    Assert.AreEqual(plain[eye][64].g, onlyB[eye][64].g);
                    Assert.AreEqual(pair[eye][31], onlyB[eye][31]);
                    for (int i = 0; i < 129; ++i)
                        Assert.AreEqual(plain[eye][i].a, pair[eye][i].a, "alpha " + i);
                }

                // At the exact crossing, equal opposite motion cancels. Its
                // two colors must not disappear for just that one frame.
                QuestLocalPulse Counter(float strength) =>
                    new QuestLocalPulse(left, .34f, strength, Vector3.forward, 1f);
                var before = Show(a, Counter(-.399f), true);
                var equal = Show(a, Counter(-.4f), true);
                var after = Show(a, Counter(-.401f), true);
                var swapped = Show(Counter(-.4f), a, true);
                var sameHue = Show(a, new QuestLocalPulse(left, .34f, -.4f, Vector3.up, 1f), true);
                var atRest = Show(default, default, false);
                Assert.IsTrue(input.SetBandFrame(0, 0, 1));
                var music = Show(default, default, true);
                var layered = Show(a, b, true);
                Assert.IsTrue(input.SetBandFrame(0, 0, 0));
                var clean = Show(default, default, false);
                for (int eye = 0; eye < 2; ++eye)
                {
                    var c = equal[eye][64];
                    Assert.Greater(c.g, .03f);
                    Assert.Greater(c.b, .03f);
                    Assert.AreEqual(c.r, before[eye][64].r, .005f);
                    Assert.AreEqual(c.b, after[eye][64].b, .005f);
                    Assert.AreEqual(c.a, atRest[eye][64].a, .001f);
                    CollectionAssert.AreEqual(equal[eye], swapped[eye]);
                    // Identical accents have the same maximum mix as one hit,
                    // regardless of the changed coverage of a moving center.
                    Color both = sameHue[eye][64], single = pair[eye][64];
                    Assert.AreEqual(single.g / single.a, both.g / both.a, .003f);
                    Assert.Greater(layered[eye][64].g, music[eye][64].g + .01f);
                    Assert.Greater(layered[eye][64].b, pair[eye][64].b + .01f);
                    CollectionAssert.AreEqual(atRest[eye], clean[eye]);
                }

                // With a legacy shader a colored counter-hit must not
                // revive only the first motion, whichever hand comes first.
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var dualSupport = typeof(QuestSplatRenderer).GetField("hasDualKeyword", flags);
                var colorSupport = typeof(QuestSplatRenderer).GetField("supportsHitColor", flags);
                Assert.IsTrue((bool)dualSupport.GetValue(gpu));
                Assert.IsTrue((bool)colorSupport.GetValue(gpu));
                Assert.IsTrue(input.SetBandFrame(0, 0, 1));
                try
                {
                    colorSupport.SetValue(gpu, false);
                    foreach (bool dual in new[] { false, true })
                    {
                        dualSupport.SetValue(gpu, dual);
                        var inverse = new QuestLocalPulse(left, .34f, -.4f);
                        var forward = Show(a, inverse, true);
                        Assert.AreEqual(0, gpu.LastSubmission.GameMotionGain, "counter-hit on legacy shader");
                        var backward = Show(inverse, a, true);
                        Assert.AreEqual(0, gpu.LastSubmission.GameMotionGain);
                        for (int eye = 0; eye < 2; ++eye)
                        {
                            CollectionAssert.AreEqual(music[eye], forward[eye]);
                            CollectionAssert.AreEqual(music[eye], backward[eye]);
                        }
                    }
                }
                finally
                {
                    dualSupport.SetValue(gpu, true);
                    colorSupport.SetValue(gpu, true);
                }
            }
            finally
            {
                Object.Destroy(line);
                foreach (var eye in eyes)
                {
                    if (!eye) continue;
                    eye.enabled = false;
                    var texture = eye.targetTexture;
                    eye.targetTexture = null;
                    Object.Destroy(eye.gameObject);
                    if (texture) Object.Destroy(texture);
                }
            }
        }

        [UnityTest]
        public IEnumerator GamePulsePairMovesBothTargetsInBothEyesWithOneOrder()
        {
            library.initialFile = red;
            renderer.questSplatBudget = 2;
            renderer.questFrustumPadding = 0;
            renderer.questPortalCommands = true;
            var input = scene.AddComponent<SplatAudioResponse>();
            input.motion = 0;
            input.colorRadius = 0;
            input.colorFrom = SplatAudioResponse.ColorSignals.High;
            input.highColor = Color.blue;
            input.colorMix = .75f;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2 && Sample().r > .9f);
            yield return null;
            var gpu = library.Current;
            var eyes = new Camera[2];
            var line = new Texture2D(129, 1, TextureFormat.RGBAFloat, false, true);
            // The input conversion mirrors X. The two rendered records
            // are at x = 0 and -.6, in scan-local coordinates.
            var pointA = new Vector3(.2f, 0, 2);
            var pointB = new Vector3(-.46f, 0, 2);
            var a = new QuestLocalPulse(pointA, .5f, -.4f);
            var b = new QuestLocalPulse(pointB, .35f, .4f);
            var column = new Texture2D(1, 49, TextureFormat.RGBAFloat, false, true);
            var field = typeof(QuestSplatRenderer).GetField("pending",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            void Draw() => renderer.DrawQuest(gpu, camera, material, eyes[0], eyes[1]);
            Color[] Capture(int eye)
            {
                var old = RenderTexture.active;
                try
                {
                    eyes[eye].Render();
                    RenderTexture.active = eyes[eye].targetTexture;
                    line.ReadPixels(new Rect(0, 64, 129, 1), 0, 0);
                    return line.GetPixels();
                }
                finally { RenderTexture.active = old; }
            }
            float Width(int eye)
            {
                var old = RenderTexture.active;
                try
                {
                    eyes[eye].Render();
                    RenderTexture.active = eyes[eye].targetTexture;
                    column.ReadPixels(new Rect(64, 40, 1, 49), 0, 0);
                    float sum = 0, mass = 0;
                    for (int j = -24; j <= 24; j++)
                    {
                        float alpha = column.GetPixel(0, j + 24).a;
                        mass += alpha;
                        sum += alpha * j * j;
                    }
                    Assert.Greater(mass, 1f);
                    return Mathf.Sqrt(sum / mass);
                }
                finally { RenderTexture.active = old; }
            }
            float Center(Color[] row, int start)
            {
                float mass = 0, sum = 0;
                for (int i = start; i < start + 24; ++i)
                {
                    mass += row[i].a;
                    sum += row[i].a * i;
                }
                Assert.Greater(mass, 1f);
                return sum / mass;
            }
            try
            {
                for (int i = 0; i < eyes.Length; ++i)
                {
                    var eye = eyes[i] = new GameObject("Paired hit eye").AddComponent<Camera>();
                    eye.transform.SetParent(camera.transform, false);
                    eye.transform.localPosition = (i == 0 ? Vector3.left : Vector3.right) * .03f;
                    eye.stereoTargetEye = StereoTargetEyeMask.None;
                    eye.cullingMask = 1 << scene.layer;
                    eye.clearFlags = CameraClearFlags.SolidColor;
                    eye.backgroundColor = Color.clear;
                    eye.fieldOfView = 60;
                    eye.targetTexture = new RenderTexture(target.descriptor);
                    Assert.IsTrue(eye.targetTexture.Create());
                }
                Draw();
                if (field.GetValue(gpu) != null) FinishSelection(gpu);
                Draw();
                int order = gpu.LastSubmission.Order;
                var rest = new[] { Capture(0), Capture(1) };
                var initialWidth = new[] { Width(0), Width(1) };
                void Check(float first, float second)
                {
                    Assert.AreEqual(2, gpu.LastSubmission.Passes);
                    Assert.AreEqual(order, gpu.LastSubmission.Order);
                    Assert.AreEqual(2, gpu.LastSubmission.Splats);
                    Assert.AreEqual(first, gpu.LastSubmission.GameMotionGain);
                    Assert.AreEqual(second, gpu.LastSubmission.GameMotionGain2);
                    Assert.IsFalse(gpu.LastSubmission.GameTwist);
                    Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_GAME_DUAL_PULSE"));
                }
                Assert.IsTrue(input.SetPulseFrame(a));
                Draw();
                Check(a.Gain, 0f);
                var onlyA = new[] { Capture(0), Capture(1) };
                Assert.IsTrue(input.SetPulseFrame(default, b));
                Draw();
                Check(b.Gain, 0f);
                var onlyB = new[] { Capture(0), Capture(1) };
                Assert.IsTrue(input.SetPulseFrame(a, b));
                Assert.IsFalse(renderer.QuestPulseReady);
                Draw();
                Check(a.Gain, b.Gain);
                Assert.IsTrue(renderer.QuestPulseReady);
                var both = new[] { Capture(0), Capture(1) };
                input.SetBandFrame(0, 0, 1);
                Draw();
                Check(a.Gain, b.Gain);
                Assert.IsTrue(gpu.LastSubmission.GameColor);
                for (int i = 0; i < eyes.Length; i++)
                {
                    var colored = Capture(i);
                    Assert.Greater(Center(both[i], 52) - Center(rest[i], 52), .27f);
                    Assert.Less(Center(both[i], 19) - Center(rest[i], 19), -.15f);
                    float blue = 0;
                    for (int x = 0; x < colored.Length; ++x)
                    {
                        Assert.AreEqual(both[i][x].a, colored[x].a, "alpha " + x);
                        blue += colored[x].b;
                        // Their 3D supports are disjoint but projected tails can touch.
                        if (x >= 19 && x < 43 || x >= 52 && x < 76)
                        {
                            var expected = (x < 43 ? onlyB : onlyA)[i][x];
                            Assert.AreEqual(expected.a, both[i][x].a, .002f, "disjoint " + x);
                        }
                    }
                    Assert.Greater(blue, .5f);
                }
                // A renderer paired with an older base shader can still
                // submit the first hit and the common music color.
                var capability = typeof(QuestSplatRenderer).GetField("hasDualKeyword",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert.IsTrue((bool)capability.GetValue(gpu));
                capability.SetValue(gpu, false);
                try
                {
                    Draw();
                    Check(a.Gain, 0f);
                    Assert.IsTrue(gpu.LastSubmission.GameColor);
                    Assert.IsFalse(renderer.QuestPulseReady);
                }
                finally { capability.SetValue(gpu, true); }
                input.SetBandFrame(0, 0, 0);
                // Opposite centers and equal gains leave the center fixed.
                // The two displacement derivatives still broaden the splat.
                var l = new QuestLocalPulse(new Vector3(-.2f, 0, 2), .5f, .4f);
                var r = new QuestLocalPulse(pointA, .5f, .4f);
                Assert.IsTrue(input.SetPulseFrame(l, r));
                Draw();
                Check(l.Gain, r.Gain);
                var widened = new[] { Capture(0), Capture(1) };
                for (int i = 0; i < eyes.Length; ++i)
                {
                    Assert.AreEqual(Center(rest[i], 52), Center(widened[i], 52), .06f);
                    Assert.AreEqual(1.112896f, Width(i) / initialWidth[i], .02f);
                }
                Assert.IsTrue(input.SetPulseFrame(r, l));
                Draw();
                for (int i = 0; i < eyes.Length; ++i)
                    CollectionAssert.AreEqual(widened[i], Capture(i));
                Assert.IsTrue(input.SetPulseFrame(l, a));
                Draw();
                Check(l.Gain, a.Gain);
                for (int i = 0; i < eyes.Length; ++i)
                    Assert.Greater(Center(Capture(i), 52) - Center(rest[i], 52), .85f);
                Assert.IsTrue(input.SetPulseFrame(default, b));
                Assert.IsFalse(renderer.QuestPulseReady);
                Draw();
                Check(b.Gain, 0f);
                for (int i = 0; i < eyes.Length; i++)
                    CollectionAssert.AreEqual(onlyB[i], Capture(i));
                Assert.IsTrue(input.SetPulseFrame(default));
                Draw();
                Check(0f, 0f);
                for (int i = 0; i < eyes.Length; i++)
                    CollectionAssert.AreEqual(rest[i], Capture(i));
            }
            finally
            {
                Object.Destroy(column);
                Object.Destroy(line);
                foreach (var eye in eyes)
                {
                    if (!eye) continue;
                    eye.enabled = false;
                    var texture = eye.targetTexture;
                    eye.targetTexture = null;
                    Object.Destroy(eye.gameObject);
                    if (texture) Object.Destroy(texture);
                }
            }
        }

        [UnityTest]
        public IEnumerator GamePulsePairPreservesTheCoveredHitWhileTheOtherWaits()
        {
            library.initialFile = red;
            renderer.questSplatBudget = 2;
            renderer.questFrustumPadding = 0;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            camera.orthographic = true;
            camera.orthographicSize = 1;
            camera.aspect = 1;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2);
            yield return null;
            var gpu = library.Current;
            var field = typeof(QuestSplatRenderer).GetField("pending",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var held = new QuestLocalPulse(new Vector3(-.53f, 0, 2), .52f, .4f, Vector3.up, 1f);
            var edge = new QuestLocalPulse(new Vector3(1.13f, 0, 2), .2f, -.4f);
            int original = gpu.LastSubmission.Order;
            void Submit(QuestLocalPulse a, QuestLocalPulse b = default) =>
                gpu.Render(camera, material, scene.transform, 0, 0, false,
                    default, default, default, 2, 0, gamePulse: a, secondPulse: b);
            void CheckHeld()
            {
                Assert.AreEqual(original, gpu.LastSubmission.Order);
                Assert.AreEqual(held.Gain, gpu.LastSubmission.GameMotionGain);
                Assert.IsTrue(gpu.LastSubmission.GameColor, "the covered hit keeps its accent in either slot");
                Assert.AreEqual(0, gpu.LastSubmission.GameMotionGain2);
                Assert.IsTrue(gpu.SubmittedPulse(held));
                Assert.IsFalse(gpu.SubmittedPulse(held, edge));
            }
            Submit(new QuestLocalPulse(new Vector3(-.37f, 0, 2), .52f, .4f));
            Submit(held, new QuestLocalPulse(new Vector3(1.13f, 0, 2), .2f, 0));
            CheckHeld();
            Assert.IsNull(field.GetValue(gpu));
            Submit(held, edge);
            CheckHeld();
            FinishSelection(gpu);
            var pending = (System.Threading.Tasks.Task<int>)field.GetValue(gpu);
            var wait = new System.Threading.Tasks.TaskCompletionSource<int>();
            field.SetValue(gpu, wait.Task);
            try
            {
                Submit(held, edge);
                CheckHeld();
                Submit(edge, held);
                CheckHeld();
            }
            finally
            {
                wait.SetResult(pending.Result);
                field.SetValue(gpu, pending);
            }
            Submit(edge, held);
            Assert.AreNotEqual(original, gpu.LastSubmission.Order);
            Assert.AreEqual(edge.Gain, gpu.LastSubmission.GameMotionGain);
            Assert.AreEqual(held.Gain, gpu.LastSubmission.GameMotionGain2);
            Assert.IsTrue(gpu.SubmittedPulse(edge, held));
        }

        [UnityTest]
        public IEnumerator LocalPulseMovesTheScanInBothDirectionsAndReusesOneOrderAtSilence()
        {
            library.initialFile = red;
            renderer.questSplatBudget = 2;
            renderer.questFrustumPadding = 0;
            camera.backgroundColor = Color.clear;
            // Exercise the full expansion path. The support sphere
            // straddles the far clipping plane even though the centers fit.
            camera.farClipPlane = 2.25f;
            camera.fieldOfView = 60.7716f;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2 && Sample().r > .9f);
            var first = library.Current;
            var line = new Texture2D(31, 1, TextureFormat.RGBAFloat, false, true);
            try
            {
                yield return null;
                yield return null;
                float x0 = PulseCentroid(line, out var rest);
                int initial = first.LastSubmission.Order;
                var point = scene.transform.InverseTransformPoint(new Vector3(0, 0, 2));
                var center = point - Vector3.right * (.5f / Mathf.Sqrt(5f));
                renderer.QuestPulse = new QuestLocalPulse(center, .5f, 0);
                yield return null;
                yield return null;
                for (int i = 0; i < 90 && !renderer.QuestPulseReady; ++i) yield return null;
                Assert.IsTrue(renderer.QuestPulseReady, "Envelope must be armed before the beat");
                int order = first.LastSubmission.Order;
                Assert.AreNotEqual(initial, order);
                float forward = 0;
                foreach (float strength in new[] { 0f, 1f, 0f, -1f, .5f, 0f })
                {
                    renderer.QuestPulse = new QuestLocalPulse(center, .5f, strength);
                    renderer.QuestColor = QuestSplatColor.Global(Vector3.forward, Mathf.Abs(strength));
                    yield return null;
                    yield return null;
                    float x = PulseCentroid(line, out var sample) - x0;
                    if (strength == 0) Assert.AreEqual(rest, sample, "no alpha dip or tint at silence");
                    if (strength == 1) forward = x;
                    Assert.AreEqual(1.50f * Mathf.Abs(strength), Mathf.Abs(x), .17f);
                    if (strength < 0) Assert.Less(forward * x, 0);
                    if (strength != 0) Assert.Greater(sample.b, .15f);
                    Assert.IsTrue(renderer.QuestPulseReady);
                    Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_GAME_COLOR"));
                    Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_GAME_PULSE"));
                    Assert.AreEqual(order, first.LastSubmission.Order);
                }
                renderer.QuestPulse = new QuestLocalPulse(point + Vector3.right * 2f, .5f, 1);
                yield return null;
                yield return null;
                Assert.AreEqual(rest, Sample(), "outside the pulse");
                renderer.QuestPulse = default;
                yield return null;
                yield return WaitFor(() => !renderer.QuestPulseReady && first.LastSubmission.Order != order);
                Assert.AreEqual(rest, Sample());
                Assert.AreSame(first, library.Current);
                Assert.AreEqual(1, changes.Count);
            }
            finally { Object.Destroy(line); }
        }

        [UnityTest]
        public IEnumerator AudioPulseInteriorReusesTheVisibleOrderAcrossSignChangesAndExit()
        {
            library.initialFile = red;
            renderer.questSplatBudget = 2;
            renderer.questFrustumPadding = 0;
            camera.backgroundColor = Color.clear;
            camera.fieldOfView = 60f;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2 && Sample().r > .9f);
            yield return null;
            var gpu = library.Current;
            var center = new Vector3(-.2f, 0, 2);
            var line = new Texture2D(31, 1, TextureFormat.RGBAFloat, false, true);
            int original = gpu.LastSubmission.Order;
            Color rest;
            try
            {
                float x0 = PulseCentroid(line, out rest);
                // Compare displacement in pixels, independent of how wide the
                // projected ellipse is at the center sample.
                float dx = .2f * .2f * Mathf.Pow(1f - .2f * .2f / (.5f * .5f), 2f);
                float expected = dx * camera.projectionMatrix.m00 * target.width / (2 * 2f);
                Assert.Greater(expected, 1f);
                foreach (float strength in new[] { 0f, .4f, 1f, 0f, -1f, .01f, 0f })
                {
                    renderer.QuestPulse = new QuestLocalPulse(center, .5f, strength);
                    yield return null;
                    Assert.IsTrue(renderer.QuestPulseReady, "A contained pulse must be ready on the first draw");
                    Assert.AreEqual(original, gpu.LastSubmission.Order);
                    Assert.AreEqual(2, renderer.QuestSubmittedCount);
                    float offset = PulseCentroid(line, out var actual) - x0;
                    Assert.AreEqual(expected * strength, offset, .17f);
                    if (strength == 0) Assert.AreEqual(rest, actual);
                }
            }
            finally { Object.Destroy(line); }
            renderer.QuestPulse = new QuestLocalPulse(center + Vector3.right * 5, 1f, 1);
            Assert.IsFalse(renderer.QuestPulseReady, "Another sphere cannot inherit this grant");
            renderer.QuestPulse = default;
            yield return null;
            yield return null;
            Assert.IsFalse(renderer.QuestPulseReady);
            Assert.AreEqual(rest, Sample());
            Assert.AreEqual(original, gpu.LastSubmission.Order, "No worker on arm, hit or release");
        }

        [UnityTest]
        public IEnumerator AudioPulseKeepsOneStereoOrderWhenOnlyOneEyeContainsItsSupport()
        {
            library.initialFile = red;
            renderer.questSplatBudget = 2;
            renderer.questFrustumPadding = 0;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2 && Sample().r > .9f);
            yield return null;
            var gpu = library.Current;
            var eyes = new Camera[2];
            var line = new Texture2D(31, 1, TextureFormat.RGBAFloat, false, true);
            var pulse = new QuestLocalPulse(new Vector3(-.2f, 0, 2), .5f, 1f);
            void Submit(QuestLocalPulse p) => gpu.Render(camera, material, scene.transform, 0, 0, false,
                default, default, default, 2, 0, trimEdges: true,
                portalLeft: eyes[0], portalRight: eyes[1], queuePortal: true, gamePulse: p);
            try
            {
                for (int i = 0; i < eyes.Length; ++i)
                {
                    var eye = eyes[i] = new GameObject("Portal pulse eye").AddComponent<Camera>();
                    eye.transform.SetParent(camera.transform, false);
                    eye.transform.localPosition = (i == 0 ? Vector3.left : Vector3.right) * .03f;
                    eye.stereoTargetEye = StereoTargetEyeMask.None;
                    eye.cullingMask = 1 << scene.layer;
                    eye.clearFlags = CameraClearFlags.SolidColor;
                    eye.backgroundColor = Color.clear;
                    eye.fieldOfView = 60;
                    eye.targetTexture = new RenderTexture(target.descriptor);
                    Assert.IsTrue(eye.targetTexture.Create());
                }
                var baseline = new float[2];
                // At a far plane of 2.2 the test splat is visible, but
                // the affected volume reaches 2.5 in both projections.
                foreach (int covering in new[] { 1, 0, -1 })
                {
                    for (int i = 0; i < eyes.Length; ++i)
                        eyes[i].farClipPlane = covering == i ? 9f : 2.2f;
                    Submit(default);
                    FinishSelection(gpu);
                    Submit(default);
                    int order = gpu.LastSubmission.Order;
                    Assert.AreEqual(2, gpu.LastSubmission.Passes);
                    for (int i = 0; i < eyes.Length; ++i)
                        baseline[i] = PulseCentroid(line, out _, eyes[i]);
                    Submit(pulse);
                    if (covering == -1)
                    {
                        Assert.IsFalse(gpu.UsingLocalPulse);
                        FinishSelection(gpu);
                        Submit(pulse);
                        Assert.AreNotEqual(order, gpu.LastSubmission.Order);
                    }
                    else Assert.AreEqual(order, gpu.LastSubmission.Order);
                    Assert.IsTrue(gpu.UsingLocalPulse);
                    Assert.AreEqual(2, gpu.LastSubmission.Passes);
                    for (int i = 0; i < eyes.Length; ++i)
                    {
                        float offset = PulseCentroid(line, out _, eyes[i]) - baseline[i];
                        Assert.AreEqual(1.58f, offset, .20f, $"Eye {i}, covering {covering}");
                    }
                }
            }
            finally
            {
                Object.Destroy(line);
                foreach (var eye in eyes)
                {
                    if (!eye) continue;
                    eye.enabled = false;
                    var texture = eye.targetTexture;
                    eye.targetTexture = null;
                    Object.Destroy(eye.gameObject);
                    if (texture) Object.Destroy(texture);
                }
            }
        }

        [UnityTest]
        public IEnumerator AudioPulseChecksThePublishedLiveFrustumBeforeDrawing()
        {
            library.initialFile = red;
            renderer.questSplatBudget = 2;
            renderer.questFrustumPadding = 0;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            camera.farClipPlane = 2.2f;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2 && Sample().r > .9f);
            yield return null;
            var gpu = library.Current;
            var spot = new QuestLocalPulse(new Vector3(0, 0, 2), .5f, 1f);
            void Submit(QuestLocalPulse pulse) => gpu.Render(camera, material, scene.transform, 0, 0, false,
                default, default, default, 2, 0, gamePulse: pulse);
            int before = gpu.LastSubmission.Order;
            camera.farClipPlane = 9f;
            Submit(spot);
            Assert.AreEqual(before, gpu.LastSubmission.Order);
            Assert.IsFalse(gpu.UsingLocalPulse, "Only the new view contains the support sphere");
            FinishSelection(gpu);
            Submit(spot);
            Assert.IsTrue(gpu.UsingLocalPulse);
            int after = gpu.LastSubmission.Order;
            Assert.AreNotEqual(before, after);
            Submit(default);
            Assert.IsFalse(gpu.UsingLocalPulse);
            Assert.AreEqual(after, gpu.LastSubmission.Order, "The current list also works at rest");
            Submit(spot);
            Assert.IsTrue(gpu.UsingLocalPulse, "No late static or pulse replan");
            Assert.AreEqual(after, gpu.LastSubmission.Order);
        }

        [UnityTest]
        public IEnumerator AudioPulseEscalatesAtTheEdgeAndAvoidsRepeatedSwitches()
        {
            library.initialFile = red;
            renderer.questSplatBudget = 2;
            renderer.questFrustumPadding = 0;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            camera.orthographic = true;
            camera.orthographicSize = 1;
            camera.aspect = 1;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2);
            yield return null;
            var gpu = library.Current;
            int order = gpu.LastSubmission.Order;
            void Submit(float x) => gpu.Render(camera, material, scene.transform, 0, 0, false,
                default, default, default, 2, 0,
                gamePulse: new QuestLocalPulse(new Vector3(x, 0, 2), .2f, 1f));
            Submit(.67f);
            Assert.IsTrue(gpu.UsingLocalPulse);
            Assert.AreEqual(order, gpu.LastSubmission.Order);
            // The input jitters around the visible right edge. The current
            // live view has a 15% guard. Keep a narrower band for reuse.
            foreach (float x in new[] { .79f, .81f, .79f, .85f, .76f })
            {
                Submit(x);
                Assert.IsTrue(gpu.UsingLocalPulse);
                Assert.AreEqual(order, gpu.LastSubmission.Order);
            }
            Submit(1f);
            Assert.IsFalse(gpu.UsingLocalPulse);
            FinishSelection(gpu);
            Submit(1f);
            Assert.IsTrue(gpu.UsingLocalPulse);
            int expanded = gpu.LastSubmission.Order;
            Assert.AreNotEqual(order, expanded);
            foreach (float x in new[] { .83f, .86f, .9f, .93f })
            {
                Submit(x);
                Assert.IsTrue(gpu.UsingLocalPulse);
                Assert.AreEqual(expanded, gpu.LastSubmission.Order);
            }
            Submit(0f);
            FinishSelection(gpu);
            Submit(0f);
            Assert.AreNotEqual(expanded, gpu.LastSubmission.Order);
            Assert.IsTrue(gpu.UsingLocalPulse);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AudioPulseRechecksExpandedOrderAfterTeleport(bool interior)
        {
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            camera.fieldOfView = 60;
            // Packed records reflect source X. The green point appears at +3.
            var positions = new[] { Vector3.forward * 2f, new Vector3(-3, 0, 2) };
            var colors = new[] { Vector3.right, Vector3.up };
            var a = new Vector3(.001f, 0, 0);
            var b = new Vector3(.001f, 0, .001f);
            var proxy = new QuestSplatData(positions[0], colors[0], 1f, a, b);
            var tree = new QuestLodTree(new[] { 0, 1 }, new[] { new QuestLodCell(0, 2, 0) },
                new[] { proxy, proxy, proxy });
            using var gpu = new QuestSplatRenderer(material, 2, true, tree);
            Assert.IsTrue(gpu.Prepare(default, positions, colors, new[] { 1f, 1f },
                new[] { a, a }, new[] { b, b }, 0));
            void Submit(QuestLocalPulse p) => gpu.Render(camera, material, scene.transform, 0, 0, false,
                default, default, default, 2, 0, gamePulse: p);
            var edge = new QuestLocalPulse(new Vector3(1.13f, 0, 2), .2f, 1f);
            var next = new QuestLocalPulse(new Vector3(interior ? 3f : 4.13f, 0, 2), .2f, 1f);
            Submit(edge);
            FinishSelection(gpu);
            Submit(edge);
            Assert.IsTrue(gpu.UsingLocalPulse);
            Assert.AreEqual(1, gpu.LastSubmission.Splats);
            Assert.Greater(Sample().r, .85f);
            int before = gpu.LastSubmission.Order;
            Assert.IsFalse(gpu.SubmittedPulse(next), "A new target has not been submitted yet");
            camera.transform.position = Vector3.right * 3;
            Submit(next);
            Assert.AreEqual(before, gpu.LastSubmission.Order);
            Assert.IsFalse(gpu.UsingLocalPulse, "Expanded order belongs to a different viewpoint");
            FinishSelection(gpu);
            Submit(next);
            Assert.AreNotEqual(before, gpu.LastSubmission.Order);
            Assert.IsTrue(gpu.SubmittedPulse(next));
            Assert.AreEqual(1, gpu.LastSubmission.Splats);
            Assert.Greater(Sample().g, .85f);
        }

        [UnityTest]
        public IEnumerator AudioPulseSkipsObsoleteExpansionEvenAfterASmallHeadMovement()
        {
            library.initialFile = red;
            renderer.questSplatBudget = 2;
            renderer.questFrustumPadding = 0;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            camera.fieldOfView = 60;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2 && Sample().r > .9f);
            yield return null;
            var gpu = library.Current;
            void Submit(float x) => gpu.Render(camera, material, scene.transform, 0, 0, false,
                default, default, default, 2, 0,
                gamePulse: new QuestLocalPulse(new Vector3(x, 0, 2), .2f, 1f));
            int order = gpu.LastSubmission.Order;
            Submit(1.13f);
            Assert.IsFalse(gpu.UsingLocalPulse);
            FinishSelection(gpu);
            camera.transform.position += Vector3.right * .001f;
            Submit(.67f);
            Assert.IsTrue(gpu.UsingLocalPulse);
            Assert.AreEqual(order, gpu.LastSubmission.Order,
                "The old expansion would displace live detail for a single frame");
            FinishSelection(gpu);
            Submit(.67f);
            Assert.IsTrue(gpu.UsingLocalPulse);
            Assert.AreNotEqual(order, gpu.LastSubmission.Order, "Publish the ordinary adjustment to the view");
        }

        [Test]
        public void AudioPulseCancelledBeforePublicationKeepsStaticDraw()
        {
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            camera.farClipPlane = 2;
            var positions = new[] { Vector3.forward, new Vector3(0, 0, 2.015f) };
            var colors = new[] { Vector3.right, Vector3.up };
            var alpha = new[] { 1f, 1f };
            var first = new Vector3(1e-6f, 0, 0);
            var second = new Vector3(1e-6f, 0, 1e-6f);
            using var gpu = new QuestSplatRenderer(material, 2, true, null);
            Assert.IsTrue(gpu.Prepare(default, positions, colors, alpha,
                new[] { first, first }, new[] { second, second }, 0));
            void Submit(bool arm)
            {
                var pulse = arm ? new QuestLocalPulse(Vector3.forward * 2, .65f, 0) : default;
                gpu.Render(camera, material, scene.transform, 0, 0, false, default, default, default,
                    0, 0, gamePulse: pulse);
            }
            Submit(false);
            FinishSelection(gpu);
            Submit(false);
            Assert.AreEqual(1, gpu.LastSubmission.Splats, "One center lies just beyond the frustum");
            int order = gpu.LastSubmission.Order;
            Submit(true);
            Assert.IsFalse(gpu.UsingLocalPulse);
            FinishSelection(gpu);
            Submit(false);
            Assert.AreEqual(1, gpu.LastSubmission.Splats, "A cancelled envelope must never replace the static order");
            Assert.AreEqual(order, gpu.LastSubmission.Order);
            Assert.IsFalse(gpu.UsingLocalPulse);
            FinishSelection(gpu);
            Submit(false);
            Assert.AreEqual(1, gpu.LastSubmission.Splats);
            Submit(true);
            FinishSelection(gpu);
            Submit(true);
            Assert.IsTrue(gpu.UsingLocalPulse);
            Assert.AreEqual(2, gpu.LastSubmission.Splats, "Arming expands the conservative frustum");
        }


        [UnityTest]
        public IEnumerator AudioResponseTakesAnExactBandFrameWithoutOverwritingHits()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && Sample().r > .9f);
            var input = scene.AddComponent<SplatAudioResponse>();
            input.pulseRadius = .5f;
            input.motion = .5f;
            input.beatHalfLife = 1f;
            input.SetBands(1, .9f, .8f);
            input.Hit(.75f);
            uint initial = input.ResetVersion;
            Assert.IsTrue(input.SetBandFrame(.25f, .1f, 0));
            Assert.AreEqual(new Vector3(.25f, .1f, 0), input.Bands);
            Assert.AreEqual(.75f, input.Beat);
            Assert.AreEqual(.075f, renderer.QuestPulse.Gain, .00001f);
            Assert.IsTrue(input.SetBandFrame(float.NaN, 2, .0001f));
            Assert.AreEqual(new Vector3(0, 1, .0001f), input.Bands);
            Assert.AreEqual(.75f, input.Beat);
            Assert.AreEqual(initial, input.ResetVersion);
            double previous = Time.unscaledTimeAsDouble;
            yield return null;
            float expected = .75f * Mathf.Pow(.5f, (float)(Time.unscaledTimeAsDouble - previous));
            Assert.IsTrue(input.SetBandFrame(0, 0, 0));
            Assert.AreEqual(Vector3.zero, input.Bands);
            Assert.AreEqual(expected, input.Beat, .00001f);
            input.Hit(.875f);
            Assert.IsTrue(input.SetBandFrame(.125f, 0, 0));
            Assert.AreEqual(.875f, input.Beat);
            input.ResetSignals();
            Assert.AreNotEqual(initial, input.ResetVersion);
            Assert.AreEqual(0, input.Beat);
            Assert.AreEqual(Vector3.zero, input.Bands);
        }

        [UnityTest]
        public IEnumerator AudioResponseIdentifiesPacketsFromAnAbandonedSession()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && Sample().r > .9f);
            var input = scene.AddComponent<SplatAudioResponse>();
            uint prior = input.ResetVersion;
            input.enabled = false;
            Assert.IsFalse(input.SetBandFrame(.75f, 0, 0));
            input.enabled = true;
            Assert.AreNotEqual(prior, input.ResetVersion);
            prior = input.ResetVersion;
            input.SendMessage("OnApplicationPause", true);
            Assert.AreNotEqual(prior, input.ResetVersion);
            Assert.IsFalse(input.SetBandFrame(.75f, 0, 0));
            prior = input.ResetVersion;
            input.SendMessage("OnApplicationPause", false);
            Assert.AreNotEqual(prior, input.ResetVersion);
            Assert.AreEqual(Vector3.zero, input.Bands);
            var hit = new GameObject("old hit");
            input.focus = hit.transform;
            Object.Destroy(hit);
            yield return null;
            Assert.IsFalse(input.SetBandFrame(.75f, 0, 0));
            Assert.AreEqual(Vector3.zero, input.Bands);
        }

        [UnityTest]
        public IEnumerator AudioResponseAgesDelayedBandsBeforeMergingPeaks()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && Sample().r > .9f);
            var input = scene.AddComponent<SplatAudioResponse>();
            input.bandHalfLife = .07f;
            input.beatHalfLife = .1f;
            input.motion = .5f;
            input.pulseRadius = .5f;
            Assert.IsFalse(input.SetBandsAt(0, 1, 0, -.01));
            Assert.IsFalse(input.SetBandsAt(0, 1, 0, double.NaN));
            Assert.IsFalse(input.SetBandsAt(0, 1, 0, double.PositiveInfinity));
            Assert.AreEqual(Vector3.zero, input.Bands);
            float low = Mathf.Pow(.5f, .1f / .07f);
            // After a stall an old low and a fresh high arrive on one frame.
            // Delivery order must not affect the pose, palette or strength.
            Vector4 tint = default;
            for (int i = 0; i < 2; ++i)
            {
                input.ResetSignals();
                Assert.IsTrue(input.HitAt(1, .2));
                if (i == 0) input.SetBands(0, 0, 1);
                Assert.IsTrue(input.SetBandsAt(1, 0, 0, .1));
                if (i == 1) input.SetBands(0, 0, 1);
                Assert.AreEqual(low, input.Bands.x, .00001f);
                Assert.AreEqual(0, input.Bands.y);
                Assert.AreEqual(1, input.Bands.z);
                Assert.AreEqual(.25f, input.Beat, .00001f);
                Assert.AreEqual(.1f * low, renderer.QuestPulse.Gain, .00001f);
                if (i == 0) tint = renderer.QuestColor.Tint;
                else Assert.AreEqual(tint, renderer.QuestColor.Tint);
            }
            Assert.IsTrue(input.SetBandsAt(float.NaN, 2f, -1, .07));
            Assert.AreEqual(.5f, input.Bands.y, .00001f, "Clamp the source before ageing");
            Assert.IsTrue(input.SetBandsAt(1, 1, 1, double.MaxValue));
            Assert.AreEqual(low, input.Bands.x, .00001f);
            Assert.AreEqual(.5f, input.Bands.y, .00001f);
            Assert.AreEqual(1, input.Bands.z);
        }

        [UnityTest]
        public IEnumerator AudioResponseRoutesBeatIndependentlyFromSustainedBass()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && Sample().r > .9f);
            var input = scene.AddComponent<SplatAudioResponse>();
            Assert.AreEqual(SplatAudioResponse.MotionSignal.BassOrBeat, input.motionFrom);
            Assert.AreEqual(SplatAudioResponse.ColorSignals.All, input.colorFrom);
            input.motion = 1f;
            input.pulseRadius = .5f;
            input.colorMix = .8f;
            Assert.IsTrue(input.SetFrame(1, .2f, .5f, .25f));
            Assert.AreEqual(.2f, renderer.QuestPulse.Gain, 1e-6f);
            input.motionFrom = SplatAudioResponse.MotionSignal.Beat;
            input.colorFrom = SplatAudioResponse.ColorSignals.Mid | SplatAudioResponse.ColorSignals.High;
            Assert.IsTrue(input.SetFrame(1, .2f, .5f, 0));
            Assert.AreEqual(0, renderer.QuestPulse.Gain, "Sustained bass must not swallow a hit");
            Assert.IsTrue(renderer.QuestPulse.Armed);
            var quiet = renderer.QuestColor.Tint;
            Assert.AreEqual(.4f, quiet.w, 1e-6f);
            input.Hit(.75f);
            Assert.AreEqual(.15f, renderer.QuestPulse.Gain, 1e-6f);
            Assert.AreEqual(quiet, renderer.QuestColor.Tint, "A motion-only hit must not change the palette");
            Assert.AreEqual(new Vector3(1, .2f, .5f), input.Bands);
            Assert.IsTrue(input.SetBandFrame(1, 0, 0));
            Assert.IsFalse(renderer.QuestColor.Active, "Excluded inputs must not keep the tint active");
            Assert.AreEqual(.15f, renderer.QuestPulse.Gain, 1e-6f);
            Assert.AreEqual(.75f, input.Beat);
            input.ResetSignals();
            Assert.IsFalse(renderer.QuestColor.Active);
            Assert.AreEqual(0, renderer.QuestPulse.Gain);
        }

        [UnityTest]
        public IEnumerator AudioResponseCanUseEveryBandForMotionAndColor()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && Sample().r > .9f);
            var input = scene.AddComponent<SplatAudioResponse>();
            input.pulseRadius = .5f;
            input.motion = -1;
            input.colorMix = 1;
            var signals = new[] { SplatAudioResponse.MotionSignal.Bass, SplatAudioResponse.MotionSignal.Mid,
                SplatAudioResponse.MotionSignal.High, SplatAudioResponse.MotionSignal.Beat };
            var palette = new[] { input.bassColor, input.midColor, input.highColor, input.beatColor };
            var levels = new Vector4(.25f, .375f, .625f, .875f);
            for (int i = 0; i < signals.Length; i++)
            {
                input.motionFrom = signals[i];
                input.colorFrom = (SplatAudioResponse.ColorSignals)(1 << i);
                Assert.IsTrue(input.SetFrame(levels.x, levels.y, levels.z, levels.w));
                Assert.AreEqual(-.2f * levels[i], renderer.QuestPulse.Gain, 1e-6f);
                Assert.AreEqual(renderer.QuestPulse.Gain, input.CurrentPulse.Gain);
                Color c = palette[i].linear;
                Vector4 expected = QuestSplatColor.Global(new Vector3(c.r, c.g, c.b), levels[i]).Tint;
                Assert.Less((expected - renderer.QuestColor.Tint).sqrMagnitude, 1e-9f);
            }
            input.motionFrom = (SplatAudioResponse.MotionSignal)99;
            input.colorFrom = SplatAudioResponse.ColorSignals.None;
            input.BindToPose();
            Assert.IsFalse(renderer.QuestColor.Active);
            Assert.AreEqual(0, renderer.QuestPulse.Gain);
            Assert.AreEqual(.875f, input.Beat);
            Assert.AreEqual(.25f, input.Bands.x);
            input.colorFrom = SplatAudioResponse.ColorSignals.Beat;
            input.motionFrom = SplatAudioResponse.MotionSignal.Bass;
            input.BindToPose();
            Assert.AreEqual(.875f, renderer.QuestColor.Tint.w, 1e-6f);
            Assert.AreEqual(-.05f, renderer.QuestPulse.Gain, 1e-6f);
            input.enabled = false;
            Assert.IsFalse(renderer.QuestColor.Active);
            Assert.IsFalse(renderer.QuestPulse.Armed);
        }

        [UnityTest]
        public IEnumerator AudioResponseRebindsOnlySelectedColorsAfterPaletteChanges()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && Sample().r > .9f);
            var input = scene.AddComponent<SplatAudioResponse>();
            input.colorMix = .75f;
            input.colorFrom = SplatAudioResponse.ColorSignals.Mid;
            input.bassColor = new Color(float.NaN, 0, 0);
            input.midColor = new Color(.5f, .5f, .5f);
            Assert.IsTrue(input.SetFrame(1, .5f, 0, 1));
            Vector4 neutral = renderer.QuestColor.Tint;
            Assert.AreEqual(new Vector4(0, 0, 0, .375f), neutral);
            input.midColor = new Color(.500005f, .5f, .5f);
            input.BindToPose();
            Vector4 changed = renderer.QuestColor.Tint;
            Assert.Greater(changed.x, .0001f, "Do not use the approximate color operator");
            Assert.AreEqual(neutral.w, changed.w);
            input.BindToPose();
            Assert.AreEqual(changed, renderer.QuestColor.Tint);
            input.midColor = Color.clear;
            input.BindToPose();
            Assert.AreEqual(neutral, renderer.QuestColor.Tint);
            input.colorFrom = SplatAudioResponse.ColorSignals.None;
            input.Hit(1);
            Assert.IsFalse(renderer.QuestColor.Active);
            Assert.Greater(renderer.QuestPulse.Gain, 0);
        }

        [UnityTest]
        public IEnumerator GameTwistUsesTheSelectedBeatAndResetsBetweenTargets()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && Sample().r > .9f);
            var input = scene.AddComponent<SplatAudioResponse>();
            var point = new GameObject("Moving hit target");
            try
            {
                Assert.IsFalse(input.twist);
                input.motionFrom = SplatAudioResponse.MotionSignal.Beat;
                input.colorFrom = SplatAudioResponse.ColorSignals.High;
                input.focus = point.transform;
                point.transform.position = new Vector3(0, -.2f, 2);
                input.pulseRadius = .5f;
                input.motion = -.75f;
                input.twist = true;
                Assert.IsTrue(input.SetFrame(1, 0, .6f, .8f));
                var hit = input.CurrentPulse;
                Assert.IsTrue(hit.IsTwist);
                Assert.AreEqual(-.12f, hit.Gain, 1e-6f);
                Assert.IsTrue(renderer.QuestColor.Active);
                Assert.IsTrue(input.SetFrame(1, 0, .6f, 0));
                Assert.IsTrue(input.CurrentPulse.IsTwist && input.CurrentPulse.Armed);
                Assert.AreEqual(0, input.CurrentPulse.Gain);
                input.twist = false;
                Assert.IsFalse(input.CurrentPulse.IsTwist);
                input.twist = true;
                Object.DestroyImmediate(point);
                Assert.IsFalse(input.CurrentPulse.Armed);
                Assert.IsFalse(renderer.QuestPulseReady);
                input.enabled = false;
                Assert.IsFalse(renderer.QuestPulse.Armed);
                Assert.IsFalse(renderer.QuestColor.Active);
            }
            finally { if (point) Object.Destroy(point); }
        }

        [Test]
        public void GameTwistAxisUsesTheOrderingEyeAndUniformScanSpace()
        {
            var hit = new Vector3(.28f,-.2f,1.3f);
            var pulse = QuestLocalPulse.Twist(hit,.5f,1);
            var model = Matrix4x4.TRS(new Vector3(-2,.5f,1), Quaternion.Euler(12,75,-3), new Vector3(2,-2,2));
            foreach (float scale in new[] { -.5f, .1f, 1f, 2f })
            {
                var order = model * Matrix4x4.Scale(Vector3.one*scale);
                var eye = new Vector3(.3f,1.5f,-3);
                Assert.IsTrue(pulse.TryTwistAxis(order,eye,scale,out var axis));
                var expected = (model.inverse.MultiplyPoint3x4(eye)-hit).normalized;
                Assert.Less((expected-axis).sqrMagnitude,1e-10f);
                Assert.AreEqual(1f,axis.magnitude,2e-6f);
                // Rotating around this line preserves the distance used to sort.
                var point = hit + new Vector3(.01f,.22f,-.09f);
                var moved = hit + Quaternion.AngleAxis(10,axis)*(point-hit);
                Assert.AreEqual(Vector3.Distance(eye,order.MultiplyPoint3x4(point/scale)),
                    Vector3.Distance(eye,order.MultiplyPoint3x4(moved/scale)),5e-6f);
            }
            // The currently drawn material can have a different scale
            // from the scale captured in the last published record order.
            var old = model * Matrix4x4.Scale(Vector3.one * .75f);
            var previousEye = new Vector3(3, -1, 4);
            Assert.IsTrue(pulse.TryTwistAxis(old, previousEye, -1.5f, out var active));
            var expectedAxis = (-1.5f * old.inverse.MultiplyPoint3x4(previousEye) - hit).normalized;
            Assert.Less((active - expectedAxis).sqrMagnitude, 1e-10f);
            Assert.IsFalse(pulse.TryTwistAxis(Matrix4x4.identity,hit,1,out _));
            Assert.IsFalse(pulse.TryTwistAxis(Matrix4x4.identity,Vector3.zero,0,out _));
            Assert.IsFalse(pulse.TryTwistAxis(Matrix4x4.Scale(new Vector3(1,1,1.4f)),Vector3.zero,1,out _));
            var shear=Matrix4x4.identity;
            shear.m01=.02f;
            Assert.IsFalse(pulse.TryTwistAxis(shear,Vector3.zero,1,out _));
            Assert.IsFalse(QuestLocalPulse.Twist(hit,.005f,1).Armed);
            Assert.IsFalse(QuestLocalPulse.Twist(hit,1,float.NaN).Armed);
        }

        [Test]
        public void GameTwistFadesAtTheEdgeOfGuaranteedCoverage()
        {
            var planes=new Plane[6];
            float Weight(float x) => QuestLocalPulse.Twist(new Vector3(x,0,0),.5f,1)
                .Coverage(Matrix4x4.identity,Matrix4x4.identity,1,false,planes);
            Assert.AreEqual(0,Weight(.51f));
            Assert.AreEqual(.5f,Weight(.4375f),.02f);
            Assert.AreEqual(1,Weight(.35f));
            Assert.AreEqual(0,Weight(float.NaN));
            float Guard(float x) => QuestLocalPulse.Twist(new Vector3(x, 0, 0), .5f, 1)
                .Coverage(Matrix4x4.identity, Matrix4x4.identity, 1, true, planes);
            Assert.AreEqual(1f, Guard(.4375f));
            Assert.AreEqual(.5f, Guard(.5375f), .02f);
            Assert.AreEqual(0f, Guard(.61f));
            float previous=1;
            for(int i=0;i<80;i++)
            {
                float next=Weight(.34f+.0025f*i);
                Assert.LessOrEqual(next,previous);
                Assert.Less(previous-next,.04f);
                previous=next;
            }
        }

        [UnityTest]
        public IEnumerator GameTwistMovesAcrossTheRadiusWithoutReorderingOrLeavingATint()
        {
            library.initialFile = red;
            renderer.questSplatBudget = 2;
            renderer.questFrustumPadding = 0;
            camera.backgroundColor = Color.clear;
            camera.fieldOfView = 60f;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2 && Sample().r > .9f);
            yield return null;
            var gpu = library.Current;
            var center = new Vector3(0,-.2f,2);
            var line = new Texture2D(31,1,TextureFormat.RGBAFloat,false,true);
            int original = gpu.LastSubmission.Order;
            try
            {
                float x0 = PulseCentroid(line,out var rest);
                foreach(float strength in new[]{ 0f,1f,-1f,.4f,0f })
                {
                    renderer.QuestPulse=QuestLocalPulse.Twist(center,.5f,strength);
                    yield return null;
                    Assert.IsTrue(renderer.QuestPulseReady);
                    Assert.AreEqual(original,gpu.LastSubmission.Order);
                    float dx=PulseCentroid(line,out var current)-x0;
                    var axis=-center.normalized;
                    var radius=Vector3.up*.2f;
                    float angle=2f*Mathf.Atan(.1f*strength*Mathf.Pow(1f-.16f,2));
                    var point=center+Quaternion.AngleAxis(angle*Mathf.Rad2Deg,axis)*radius;
                    float expected=point.x*camera.projectionMatrix.m00*target.width/(2f*point.z);
                    Assert.AreEqual(expected,dx,.19f);
                    if (strength==0) Assert.AreEqual(rest,current);
                }
                renderer.QuestPulse=new QuestLocalPulse(center,.5f,1);
                Assert.IsFalse(renderer.QuestPulseReady,"A different deformation needs a new draw");
                yield return null;
                Assert.IsTrue(renderer.QuestPulseReady);
                Assert.AreEqual(x0,PulseCentroid(line,out _),.15f);
                renderer.QuestColor=QuestSplatColor.Global(Vector3.up,.6f);
                renderer.QuestPulse=QuestLocalPulse.Twist(center,.5f,1);
                yield return null;
                Assert.Greater(PulseCentroid(line,out var tinted)-x0,1f);
                Assert.AreNotEqual(rest,tinted);
                renderer.QuestPulse=QuestLocalPulse.Twist(new Vector3(0,0,.1f),.5f,1);
                yield return null;
                Assert.IsFalse(renderer.QuestPulseReady,"Sphere straddles the eye");
                Assert.AreEqual(x0,PulseCentroid(line,out var colorOnly),.07f);
                Assert.AreNotEqual(rest.g,colorOnly.g);
                renderer.QuestPulse=default;
                renderer.QuestColor=default;
                yield return null;
                Assert.AreEqual(rest,Sample());
                Assert.AreEqual(original,gpu.LastSubmission.Order);
            }
            finally { Object.Destroy(line); }
        }

        [UnityTest]
        public IEnumerator GameTwistKeepsOneLiveSelectionAcrossSilentBeatsAndReturnsToPrepared()
        {
            AddViews(red, red);
            EnableViews();
            yield return WaitFor(() => library.UsingPreparedDetailView);
            var gpu = library.Current;
            Assert.AreEqual(0, gpu.ProxyCount);
            // Prime the live list once before the song. A neutral armed pulse
            // and an entirely disarmed renderer are different states.
            var hit = new Vector3(0, -.2f, 2);
            renderer.QuestPulse = QuestLocalPulse.Twist(hit, .5f, 0);
            // A valid reserve can serve the first armed frame while the exact
            // live sort is still pending. Start measuring once it is published.
            const System.Reflection.BindingFlags flags =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var pending = typeof(QuestSplatRenderer).GetField("pending", flags);
            var reserve = typeof(QuestSplatRenderer).GetField("reserve", flags);
            yield return WaitFor(() => !library.UsingPreparedDetailView && renderer.QuestPulseReady &&
                                       !library.UsingTemporaryCoverage && gpu.ProxyCount == 1 &&
                                       pending.GetValue(gpu) == null && reserve.GetValue(gpu) == null);
            int order = gpu.LastSubmission.Order;
            foreach (float strength in new[] { 1f, 0f, -.7f, 0f, 1f })
            {
                renderer.QuestPulse = QuestLocalPulse.Twist(hit, .5f, strength);
                for (int frame = 0; frame < 2; ++frame)
                {
                    yield return null;
                    Assert.IsTrue(renderer.QuestPulseReady);
                    Assert.IsFalse(library.UsingPreparedDetailView);
                    Assert.IsFalse(library.UsingTemporaryCoverage);
                    Assert.AreEqual(1, gpu.ProxyCount);
                    Assert.AreEqual(order, gpu.LastSubmission.Order);
                    Assert.IsNull(pending.GetValue(gpu), "Strength scheduled a new selection");
                    Assert.IsNull(reserve.GetValue(gpu), "Strength scheduled a new reserve");
                }
            }
            renderer.QuestPulse = default;
            yield return WaitFor(() => library.UsingPreparedDetailView);
            Assert.AreEqual(0, gpu.ProxyCount);
            Assert.IsFalse(renderer.QuestPulseReady);
        }

        [UnityTest]
        public IEnumerator GameTwistRetainsColorInBothPortalEyesThroughEffectAndCoverageChanges()
        {
            library.initialFile = red;
            renderer.questSplatBudget = 2;
            renderer.questFrustumPadding = 0;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2 && Sample().r > .9f);
            yield return null;
            var gpu = library.Current;
            var eyes = new Camera[2];
            var line = new Texture2D(31, 1, TextureFormat.RGBAFloat, false, true);
            var hit = new Vector3(0, -.2f, 2);
            var pulse = QuestLocalPulse.Twist(hit, .5f, 1f);
            var tint = QuestSplatColor.Global(Vector3.one, 1);
            var plain = material.shader;
            var scale = scene.transform.localScale;
            void Submit(QuestLocalPulse p, bool crop) => gpu.Render(camera, material, scene.transform, 0, 0, crop,
                Vector3.one * -5, Vector3.one * 5, default, 2, 0, trimEdges: true,
                portalLeft: eyes[0], portalRight: eyes[1], queuePortal: true, gamePulse: p, gameColor: tint);
            try
            {
                for (int i = 0; i < 2; ++i)
                {
                    var eye = eyes[i] = new GameObject("Portal twist eye").AddComponent<Camera>();
                    eye.transform.SetParent(camera.transform, false);
                    eye.transform.localPosition = (i == 0 ? Vector3.left : Vector3.right) * .03f;
                    eye.stereoTargetEye = StereoTargetEyeMask.None;
                    eye.cullingMask = 1 << scene.layer;
                    eye.clearFlags = CameraClearFlags.SolidColor;
                    eye.backgroundColor = Color.clear;
                    eye.fieldOfView = 60;
                    eye.targetTexture = new RenderTexture(target.descriptor);
                    Assert.IsTrue(eye.targetTexture.Create());
                }
                foreach (string state in new[] { "left", "right", "absent", "crop", "stretch", "reveal", "restored" })
                {
                    bool crop = state == "crop";
                    bool expected = state == "left" || state == "right" || state == "restored";
                    scene.transform.localScale = state == "stretch" ? new Vector3(1.2f, 1, 1) : scale;
                    eyes[0].farClipPlane = state == "right" || state == "absent" ? 2.2f : 9f;
                    eyes[1].farClipPlane = state == "left" || state == "absent" ? 2.2f : 9f;
                    material.shader = state == "reveal" ? Shader.Find("SplatXR/SplatEffectRadialReveal") : plain;
                    gpu.SplatShader = material.shader;
                    if (state == "reveal")
                    {
                        material.SetFloat("_EffectActive", 1f);
                        material.SetFloat("_EffectTime", 1f);
                    }
                    Submit(default, crop);
                    // Shader-only changes can reuse the previous list.
                    var field = typeof(QuestSplatRenderer).GetField("pending",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    if (field.GetValue(gpu) != null) FinishSelection(gpu);
                    Submit(default, crop);
                    if (state == "left")
                    {
                        using var other = new CommandBuffer { name = "Other portal work" };
                        eyes[0].AddCommandBuffer(CameraEvent.AfterEverything, other);
                        try
                        {
                            Submit(default, crop);
                            Assert.IsTrue(gpu.PortalQueued(eyes[0], eyes[1]));
                            const CameraEvent stage = CameraEvent.BeforeForwardAlpha;
                            eyes[0].RemoveCommandBuffers(stage);
                            Assert.IsFalse(gpu.PortalQueued(eyes[0], eyes[1]), "One portal eye was removed");
                            Submit(default, crop);
                            Assert.IsTrue(gpu.PortalQueued(eyes[0], eyes[1]));
                            foreach (var eye in eyes) Assert.AreEqual(1, eye.GetCommandBuffers(stage).Length);
                            Assert.AreEqual(1, eyes[0].GetCommandBuffers(CameraEvent.AfterEverything).Length);
                        }
                        finally { eyes[0].RemoveCommandBuffer(CameraEvent.AfterEverything, other); }
                    }
                    var x0 = PulseCentroid(line, out _, eyes[0]);
                    var x1 = PulseCentroid(line, out _, eyes[1]);
                    Submit(pulse, crop);
                    Assert.AreEqual(2, gpu.LastSubmission.Passes, state);
                    Assert.AreEqual(expected, gpu.SubmittedPulse(pulse), state);
                    Assert.IsFalse(gpu.SubmittedPulse(new QuestLocalPulse(hit, .5f, 1f)), state);
                    for (int i = 0; i < eyes.Length; ++i)
                    {
                        float dx = PulseCentroid(line, out var c, eyes[i]) - (i == 0 ? x0 : x1);
                        Assert.AreEqual(expected ? 1.56f : 0f, dx, .22f, state + " eye " + i);
                        Assert.Greater(c.g, .09f, state);
                        Assert.AreEqual(c.r, c.g, .002f, state);
                        Assert.AreEqual(c.r, c.b, .002f, state);
                    }
                    Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_GAME_TWIST"));
                    Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_GAME_PULSE"));
                }
            }
            finally
            {
                scene.transform.localScale = scale;
                gpu.SplatShader = material.shader = plain;
                Object.Destroy(line);
                foreach (var eye in eyes)
                {
                    if (!eye) continue;
                    eye.enabled = false;
                    var texture = eye.targetTexture;
                    eye.targetTexture = null;
                    Object.Destroy(eye.gameObject);
                    if (texture) Object.Destroy(texture);
                }
            }
        }

        [UnityTest]
        public IEnumerator AudioResponseAcceptsACompleteGameFrameWithoutOlderPeaks()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && Sample().r > .9f);
            var input = scene.AddComponent<SplatAudioResponse>();
            input.motion = .5f;
            input.pulseRadius = .5f;
            input.bandHalfLife = input.beatHalfLife = .25f;
            input.SetBands(1, 1, 1);
            input.Hit(1);
            Assert.IsTrue(input.SetFrame(.25f, 0, .125f, .5f));
            Assert.AreEqual(new Vector3(.25f, 0, .125f), input.Bands);
            Assert.AreEqual(.5f, input.Beat);
            Assert.AreEqual(.05f, renderer.QuestPulse.Gain, .00001f);
            Assert.AreEqual(.5f * input.colorMix, renderer.QuestColor.Tint.w, .00001f);
            yield return null;
            Assert.GreaterOrEqual(input.Beat, 0);
            Assert.Less(input.Beat, .5f, "Unscaled release resumes when the game skips an update");
            Assert.IsTrue(input.SetFrame(0, 0, 0, 0));
            Assert.IsFalse(renderer.QuestColor.Active);
            Assert.IsTrue(renderer.QuestPulse.Armed);
            Assert.AreEqual(0f, renderer.QuestPulse.Gain);
            Assert.IsTrue(input.SetFrame(-2, float.NaN, 2, float.PositiveInfinity));
            Assert.AreEqual(Vector3.forward, input.Bands);
            Assert.AreEqual(0f, input.Beat);
            Assert.Less(renderer.QuestPulse.Gain, .00001f, "High band alone leaves geometry at rest");
            Assert.IsTrue(input.SetFrame(.0006f, 0, 0, .0009f));
            input.SendMessage("Update"); // The component may run after the game's callback.
            Assert.AreEqual(.0009f, input.Beat, "Preserve an explicit quiet frame");
            Assert.AreEqual(.0006f, input.Bands.x);
            input.enabled = false;
            Assert.IsFalse(input.SetFrame(1, 1, 1, 1));
            Assert.IsFalse(input.SetBandsAt(1, 1, 1, 0));
            Assert.IsFalse(renderer.QuestPulse.Armed);
        }

        [UnityTest]
        public IEnumerator AudioResponseMergesQuietBandsIndependentlyOfArrivalOrder()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && Sample().r > .9f);
            var input = scene.AddComponent<SplatAudioResponse>();
            for (int i = 0; i != 3; ++i)
            {
                input.ResetSignals();
                if (i == 0) Assert.IsTrue(input.SetBandsAt(0, 0, 1, 0));
                Assert.IsTrue(input.SetBandsAt(.0009f, .001f, i == 2 ? 1f : 0f, 0));
                if (i == 1) Assert.IsTrue(input.SetBandsAt(0, 0, 1, 0));
                Assert.AreEqual(new Vector3(0, .001f, 1f), input.Bands);
                Assert.AreEqual(0, renderer.QuestPulse.Gain, "A quiet bass tail must not wake geometry");
            }
        }

        [UnityTest]
        public IEnumerator AudioResponseRejectsAStaleTargetBeforeFirstBinding()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && Sample().r > .9f);
            var input = scene.AddComponent<SplatAudioResponse>();
            var anchor = new GameObject("Expired hit").transform;
            Object.Destroy(anchor.gameObject);
            yield return null;
            input.focus = anchor;
            Assert.IsFalse(input.SetFrame(0, 0, 0, 1));
            Assert.IsFalse(input.SetBandsAt(1, 1, 1, 0));
            Assert.IsFalse(renderer.QuestColor.Active);
            Assert.IsFalse(renderer.QuestPulse.Armed);
            input.focus = null;
            Assert.IsTrue(input.SetFrame(0, 0, 0, .5f), "Explicit origin is still valid");
            Assert.IsTrue(renderer.QuestColor.Active);
        }

        [UnityTest]
        public IEnumerator AudioResponseChecksFocusChangesBeforeTheNextUpdate()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && Sample().r > .9f);
            var input = scene.AddComponent<SplatAudioResponse>();
            yield return WaitFor(() => renderer.QuestPulseReady);
            var next = new GameObject("Next hit");
            try
            {
                next.transform.position = new Vector3(.3f, 0, 2);
                input.focus = next.transform;
                Assert.IsFalse(renderer.QuestPulseReady, "Still describes the previous hit");
                yield return WaitFor(() => renderer.QuestPulseReady);
                var previous = next.transform.position;
                next.transform.position += Vector3.right;
                Assert.IsFalse(renderer.QuestPulseReady, "The same hit object can move");
                next.transform.position = previous;
                input.pulseRadius *= 2;
                Assert.IsFalse(renderer.QuestPulseReady, "Radius changed before the input callback");
                input.motion = 0;
                Assert.IsFalse(renderer.QuestPulseReady);
            }
            finally { Object.Destroy(next); }
        }

        [UnityTest]
        public IEnumerator AudioResponseIgnoresInputDuringPauseAndStartsFresh()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && Sample().r > .9f);
            var input = scene.AddComponent<SplatAudioResponse>();
            input.Hit(1);
            Assert.AreEqual(1, input.Beat);
            input.SendMessage("OnApplicationPause", true);
            input.enabled = false;
            input.enabled = true;
            Assert.AreEqual(0, input.Beat);
            Assert.IsFalse(input.HitAt(1, 0), "Paused marker must not be consumed");
            Assert.IsFalse(input.SetBandsAt(1, 1, 1, .1));
            Assert.IsFalse(input.SetFrame(1, 1, 1, 1));
            input.Hit(1);
            input.SetBands(1, 1, 1);
            yield return null;
            Assert.AreEqual(0, input.Beat);
            Assert.AreEqual(Vector3.zero, input.Bands);
            Assert.IsFalse(renderer.QuestColor.Active);
            Assert.AreEqual(0, renderer.QuestPulse.Gain);
            input.SendMessage("OnApplicationPause", false);
            Assert.AreEqual(0, input.Beat);
            Assert.IsTrue(input.HitAt(.6f, 0));
            Assert.AreEqual(.6f, input.Beat);
        }

        [UnityTest]
        public IEnumerator AudioResponseFollowsTheFinalTargetAndRendererPoseAtSubmission()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && Sample().r > .9f);
            var anchor = new GameObject("Late movement");
            try
            {
                var input = scene.AddComponent<SplatAudioResponse>();
                input.focus = anchor.transform;
                anchor.transform.position = new Vector3(.2f, 0, 2);
                input.colorRadius = .5f;
                input.Hit(1);
                // Simulate a separate grab script running after the signal
                // source, still before the renderer submits this frame.
                scene.transform.position = new Vector3(.2f, 0, 0);
                renderer.DrawQuest(library.Current, camera, material, null, null);
                Assert.AreEqual(0, renderer.QuestPulse.Sphere.x, 1e-5f, "Local focus lagged behind scan");
                Assert.AreEqual(.2f, renderer.QuestColor.Sphere.x, 1e-5f);
                anchor.transform.SetParent(scene.transform, true);
                scene.transform.position = new Vector3(.35f, 0, 0);
                renderer.DrawQuest(library.Current, camera, material, null, null);
                Assert.AreEqual(0, renderer.QuestPulse.Sphere.x, 1e-5f);
                Assert.AreEqual(.35f, renderer.QuestColor.Sphere.x, 1e-5f, "World focus lagged behind scan");
                Assert.AreEqual(1, input.Beat, "Refreshing a transform must not advance musical time");
            }
            finally { Object.Destroy(anchor); }
        }

        [UnityTest]
        public IEnumerator AudioResponseDoesNotMoveAHitToTheOriginAfterTargetDestruction()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && Sample().r > .9f);
            var input = scene.AddComponent<SplatAudioResponse>();
            var anchor = new GameObject("Transient target");
            input.focus = anchor.transform;
            input.colorRadius = .5f;
            input.beatHalfLife = 1;
            input.Hit(1);
            Object.Destroy(anchor);
            yield return null;
            yield return null;
            Assert.IsFalse(renderer.QuestColor.Active, "Destroyed target must not fall through to the scan origin");
            Assert.IsFalse(renderer.QuestPulse.Armed);
            Assert.IsFalse(input.HitAt(1, 0));
            Assert.IsFalse(input.SetBandsAt(1, 1, 1, .1));
            Assert.IsFalse(input.SetFrame(1, 1, 1, 1));
            input.focus = scene.transform;
            Assert.IsTrue(input.HitAt(.5f, 0));
            Assert.AreEqual(.5f, input.Beat);
            Assert.IsTrue(renderer.QuestPulse.Armed);
        }

        [UnityTest]
        public IEnumerator AudioResponseNeverReportsAnOldHiddenOrderAsReady()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && Sample().r > .9f);
            var input = scene.AddComponent<SplatAudioResponse>();
            yield return WaitFor(() => renderer.QuestPulseReady);
            var visual = scene.GetComponent<MeshRenderer>();
            visual.forceRenderingOff = true;
            yield return null;
            yield return null;
            Assert.IsFalse(renderer.QuestPulseReady);
            Assert.IsFalse(renderer.QuestLastSubmission.InFrame(Time.frameCount));
            visual.forceRenderingOff = false;
            yield return WaitFor(() => renderer.QuestPulseReady);
            input.enabled = false;
            Assert.IsFalse(renderer.QuestPulseReady);
        }

        [UnityTest]
        public IEnumerator AudioResponseTakesGameEventsAndClearsOnDisable()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && Sample().r > .9f);
            var active = library.Current;
            var anchor = new GameObject("Local beat");
            try
            {
                var input = scene.AddComponent<SplatAudioResponse>();
                input.focus = anchor.transform;
                anchor.transform.position = new Vector3(.22f, 0, 2);
                input.highColor = Color.blue;
                input.colorMix = .8f;
                input.colorRadius = .75f;
                input.beatHalfLife = input.bandHalfLife = .8f;
                input.ResetSignals();
                Assert.IsTrue(renderer.QuestPulse.Armed);
                Assert.IsFalse(renderer.QuestColor.Active);
                Assert.IsFalse(input.HitAt(1, -.02));
                Assert.IsFalse(input.HitAt(1, double.NaN));
                Assert.IsFalse(input.HitAt(float.PositiveInfinity, 0));
                Assert.AreEqual(0, input.Beat);
                yield return WaitFor(() => renderer.QuestPulseReady);
                int order = active.LastSubmission.Order;
                input.SetBands(0, 0, 1);
                Assert.AreEqual(.8f, renderer.QuestColor.Tint.w, .001f);
                Assert.AreEqual(0, renderer.QuestPulse.Gain, "highs only change color");
                yield return null;
                yield return null;
                Assert.Greater(Sample().b, .1f);
                input.ResetSignals();
                Assert.IsTrue(input.HitAt(1, .8));
                Assert.AreEqual(.5f, input.Beat, .00001f);
                Assert.Greater(renderer.QuestPulse.Gain, 0);
                input.SetBands(1, 0, 0);
                Assert.AreEqual(.4f * .1f / .6f, renderer.QuestPulse.Gain, .00001f);
                input.Hit(1);
                input.Hit(.1f);
                Assert.AreEqual(1, input.Beat);
                anchor.transform.position = new Vector3(0, .1f, 2);
                yield return null;
                yield return null;
                Assert.AreEqual(.1f, renderer.QuestColor.Sphere.y, .0001f);
                Assert.AreEqual(order, active.LastSubmission.Order);
                input.ResetSignals();
                Assert.IsFalse(renderer.QuestColor.Active);
                Assert.IsTrue(renderer.QuestPulse.Armed);
                Assert.AreEqual(0, renderer.QuestPulse.Gain);
                input.Hit(1f);
                input.enabled = false;
                Assert.IsFalse(renderer.QuestPulse.Armed);
                Assert.IsFalse(renderer.QuestColor.Active);
                Assert.AreEqual(0, input.Beat);
                input.SetBands(1, 1, 1);
                Assert.IsFalse(input.HitAt(1, 0));
                Assert.IsFalse(renderer.QuestColor.Active);
                yield return null;
                yield return null;
                Assert.Greater(Sample().r, .9f);
                Assert.AreSame(active, library.Current);
                Assert.AreEqual(1, changes.Count);
            }
            finally { Object.Destroy(anchor); }
        }

        [UnityTest]
        public IEnumerator SphereTransmissionFollowsFinalColorOnLinearAndScanTargets()
        {
            if (QualitySettings.activeColorSpace != ColorSpace.Linear)
                Assert.Ignore("The display-space composite requires a linear project.");
            var composite = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            Assert.IsNotNull(composite);
            camera.backgroundColor = Color.clear;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            camera.fieldOfView = 60.7716f;
            renderer.questSplatBudget = 2;
            renderer.questIsolatedScanSide = 0;
            library.initialFile = Create("shadow-" + System.Guid.NewGuid().ToString("N") + ".sxrq",
                new Vector3(.5f, .75f, .25f));
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2);
            var caster = new GameObject("Transmission probe");
            try
            {
                caster.transform.position = Vector3.forward * 1.5f;
                var collider = caster.AddComponent<SphereCollider>();
                collider.radius = .1f;
                library.shadowDirection = Vector3.forward;
                library.shadowDistance = 1.5f;
                library.shadowStrength = .7f;
                var tint = QuestSplatColor.Global(Vector3.forward, .35f);
                var wave = QuestLightWave.Shell(Vector3.forward * 2f, 0f, .5f, Vector3.up, .6f);
                foreach (var color in new[] { default(QuestSplatColor), tint, tint.WithWave(wave) })
                foreach (bool scan in new[] { false, true })
                {
                    renderer.QuestColor = color;
                    renderer.questScanComposite = scan ? composite : null;
                    library.shadowCaster = null;
                    yield return null;
                    yield return null;
                    var lit = Sample();
                    Assert.AreEqual(scan, renderer.QuestLastSubmission.ScanPass);
                    Assert.AreEqual(color.Active, renderer.QuestLastSubmission.GameColor);
                    Assert.AreEqual(color.Wave.Active, renderer.QuestLastSubmission.GameWave);
                    Assert.Greater(lit.a, .9f);
                    Assert.Greater(lit.g, .1f);
                    library.shadowCaster = collider;
                    yield return null;
                    yield return null;
                    var shaded = Sample();
                    Assert.IsTrue(library.UsingSphereShadow);
                    Assert.AreEqual(scan, renderer.QuestLastSubmission.ScanPass);
                    Assert.IsFalse(renderer.QuestLastSubmission.PreparedProjection);
                    Assert.AreEqual(lit.a, shaded.a, .001f);
                    // The scan target quantizes the two samples independently to UNorm8.
                    for (int c = 0; c < 3; ++c)
                        Assert.AreEqual(lit[c] * .3f, shaded[c], scan ? .008f : .002f,
                            $"channel {c}, scan {scan}, wave {color.Wave.Active}, lit {lit}, shaded {shaded}");
                }
            }
            finally { Object.Destroy(caster); }
        }

        [UnityTest]
        public IEnumerator MovingSphereShadesScanWithoutRedrawingTheOrder()
        {
            library.initialFile = red;
            camera.backgroundColor = Color.clear;
            camera.fieldOfView = 60.7716f;
            renderer.questSplatBudget = 2;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && renderer.QuestSubmittedCount == 2 && Sample().r > .9f);
            var first = library.Current;
            var caster = new GameObject("Test occluder");
            try
            {
                var collider = caster.AddComponent<SphereCollider>();
                collider.radius = .1f;
                collider.center = Vector3.left * .2f;
                caster.transform.position = new Vector3(.2f, 0, 1.5f);
                Color Read(int x)
                {
                    var earlier = RenderTexture.active;
                    try
                    {
                        RenderTexture.active = target;
                        pixel.ReadPixels(new Rect(x, 64, 1, 1), 0, 0);
                        return pixel.GetPixel(0, 0);
                    }
                    finally { RenderTexture.active = earlier; }
                }
                // Wait for a new submission after the readiness readback.
                yield return null;
                yield return null;
                var front = Sample();
                var side = Read(31);
                Assert.Greater(front.a, .9f, $"center={front}, side={side}");
                Assert.Greater(side.r, .9f, $"left={side}, right={Read(97)}");
                Assert.IsFalse(library.UsingSphereShadow);
                int initial = first.LastSubmission.Order;
                library.shadowDirection = Vector3.forward;
                library.shadowDistance = 1.5f;
                library.shadowStrength = .65f;
                library.shadowCaster = collider;
                IEnumerator Check(bool active, float factor, float sideFactor = 1f)
                {
                    yield return null;
                    yield return null;
                    var changed = Sample();
                    var control = Read(31);
                    Assert.AreEqual(active, library.UsingSphereShadow);
                    Assert.AreEqual(front.r * factor, changed.r, .005f);
                    Assert.AreEqual(side.r * sideFactor, control.r, .005f);
                    Assert.AreEqual(front.a, changed.a, .001f);
                    Assert.AreEqual(side.a, control.a, .001f);
                    Assert.AreSame(first, library.Current);
                    Assert.AreEqual(initial, first.LastSubmission.Order);
                    Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_SPHERE_SHADOW"));
                }
                yield return Check(true, .35f);
                caster.transform.position = new Vector3(-.4f, 0, 1.5f);
                yield return Check(true, 1f, .35f);
                caster.transform.position = new Vector3(.2f, 0, 2.5f);
                yield return Check(true, 1f);
                library.shadowDirection = Vector3.back * 3f;
                yield return Check(true, .35f);
                library.shadowDistance = .3f;
                yield return Check(true, 1f);
                library.shadowDistance = 1.5f;
                collider.enabled = false;
                yield return Check(false, 1f);
                collider.enabled = true;
                library.shadowDirection = Vector3.zero;
                yield return Check(false, 1f);
                library.shadowDirection = Vector3.back;
                library.shadowStrength = float.NaN;
                yield return Check(false, 1f);
                library.shadowStrength = .65f;
                yield return Check(true, .35f);
                renderer.questSplatBudget = 1;
                yield return WaitFor(() => first.LastSubmission.Budget == 1 && first.ProxyCount == 1);
                var shadedProxy = Sample();
                Assert.IsTrue(library.UsingSphereShadow);
                library.shadowCaster = null;
                yield return null;
                yield return null;
                var proxy = Sample();
                Assert.Greater(proxy.r, .8f);
                Assert.AreEqual(proxy.r * .35f, shadedProxy.r, .005f);
                Assert.AreEqual(proxy.a, shadedProxy.a, .001f);
                Assert.IsFalse(library.UsingSphereShadow);
            }
            finally { Object.Destroy(caster); }
        }

        [UnityTest]
        public IEnumerator SphereShadowCombinesWithDirectionalColorAndClearsOnUnsupportedEffects()
        {
            AddHarmonics(red, red);
            library.initialFile = red;
            library.useDirectionalColors = true;
            library.useDirectionalColorsInEffectsAndPortals = true;
            scene.SetActive(true);
            yield return WaitFor(() => library.UsingDirectionalColors && Sample().g > .9f);
            var caster = new GameObject("Harmonic occluder");
            try
            {
                caster.transform.position = Vector3.forward * 1.5f;
                var collider = caster.AddComponent<SphereCollider>();
                collider.radius = .1f;
                library.shadowCaster = collider;
                library.shadowDirection = Vector3.forward;
                library.shadowStrength = .5f;
                library.shadowDistance = 1f;
                yield return null;
                yield return null;
                Assert.IsTrue(library.UsingDirectionalColors && library.UsingSphereShadow);
                Assert.AreEqual(.5f, Sample().g, .02f);
                material.shader = Shader.Find("SplatXR/SplatEffectPulse");
                material.SetFloat("_EffectActive", 0);
                yield return null;
                yield return null;
                Assert.IsFalse(library.UsingSphereShadow);
                Assert.IsTrue(library.UsingDirectionalColors);
                Assert.Greater(Sample().g, .9f);
                material.shader = Shader.Find("SplatXR/SplatShader");
                yield return null;
                yield return null;
                Assert.IsTrue(library.UsingSphereShadow);
                Assert.AreEqual(.5f, Sample().g, .02f);
                caster.SetActive(false);
                yield return null;
                yield return null;
                Assert.IsFalse(library.UsingSphereShadow);
                Assert.Greater(Sample().g, .9f);
            }
            finally { Object.Destroy(caster); }
        }

        [UnityTest]
        public IEnumerator HarmonicsCanFollowPackedEffectMaterials()
        {
            AddHarmonics(red, red);
            library.initialFile = red;
            library.useDirectionalColors = true;
            library.useDirectionalColorsInEffectsAndPortals = true;
            scene.SetActive(true);
            yield return WaitFor(() => library.UsingDirectionalColors && Sample().g > .9f);
            var first = library.Current;
            foreach (string effect in new[] { "Pulse", "RadialReveal", "Disintegrate", "DigitalRain", "Grow" })
            {
                material.shader = Shader.Find("SplatXR/SplatEffect" + effect);
                material.SetFloat("_EffectActive", 0);
                material.SetFloat("_EffectTime", 0);
                yield return null;
                yield return null;
                Assert.IsTrue(library.UsingDirectionalColors, effect);
                Assert.Greater(Sample().g, .9f, effect);
                Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_DIRECTIONAL"));
                library.useDirectionalColors = false;
                yield return null;
                yield return null;
                Assert.IsFalse(library.UsingDirectionalColors);
                Assert.Greater(Sample().r, .9f, effect);
                library.useDirectionalColors = true;
                library.useDirectionalColorsInEffectsAndPortals = false;
                yield return null;
                yield return null;
                Assert.IsFalse(library.UsingDirectionalColors);
                Assert.Greater(Sample().r, .9f, effect);
                library.useDirectionalColorsInEffectsAndPortals = true;
            }
            material.shader = Shader.Find("SplatXR/SplatEffectPulse");
            material.SetFloat("_EffectActive", 1f);
            material.SetFloat("_EffectTime", .25f);
            material.SetFloat("_InflationIntensity", .1f);
            yield return WaitFor(() => library.UsingDirectionalColors && Sample().g > .7f);
            Assert.AreSame(first, library.Current);
            Assert.AreEqual(1, changes.Count);
        }

        [UnityTest]
        public IEnumerator HarmonicsCanFollowBothPortalCameras()
        {
            AddHarmonics(red, red, stereo: true);
            library.initialFile = red;
            library.useDirectionalColors = true;
            scene.SetActive(true);
            yield return WaitFor(() => library.UsingDirectionalColors && Sample().g > .15f);
            var first = library.Current;
            var old = RenderTexture.active;
            var eyes = new Camera[2];
            try
            {
                for (int i = 0; i < 2; ++i)
                {
                    var eye = eyes[i] = new GameObject("Portal eye").AddComponent<Camera>();
                    eye.transform.SetParent(camera.transform, false);
                    eye.transform.localPosition = (i == 0 ? Vector3.left : Vector3.right) * .03f;
                    eye.stereoTargetEye = StereoTargetEyeMask.None;
                    eye.cullingMask = 1 << scene.layer;
                    eye.clearFlags = CameraClearFlags.SolidColor;
                    eye.backgroundColor = Color.black;
                    eye.targetTexture = new RenderTexture(target.descriptor);
                    Assert.IsTrue(eye.targetTexture.Create());
                }
                foreach (bool extended in new[] { false, true, false })
                {
                    library.useDirectionalColorsInEffectsAndPortals = extended;
                    yield return null;
                    yield return null;
                    foreach (string mode in new[] { "SplatShader", "SplatEffectRadialReveal" })
                    {
                        material.shader = Shader.Find("SplatXR/" + mode);
                        first.SplatShader = material.shader;
                        if (mode != "SplatShader")
                        {
                            material.SetFloat("_EffectActive", 1f);
                            material.SetFloat("_EffectTime", 1f);
                        }
                        first.Render(camera, material, scene.transform, 0, 0, false,
                            default, default, default, 0, 0, trimEdges: true,
                            portalLeft: eyes[0], portalRight: eyes[1], queuePortal: true);
                        Assert.AreEqual(extended, first.UsingDirectionalColors, mode);
                        Assert.AreEqual(2, first.LastSubmission.Passes);
                        foreach (var eye in eyes)
                        {
                            eye.Render();
                            RenderTexture.active = eye.targetTexture;
                            pixel.ReadPixels(new Rect(64, 64, 1, 1), 0, 0);
                            var c = pixel.GetPixel(0, 0);
                            if (extended)
                            {
                                Assert.Greater(c.r, .10f, mode);
                                Assert.Greater(c.g, .10f, mode);
                                Assert.Greater(eye == eyes[0] ? c.r - c.g : c.g - c.r, .04f, mode);
                            }
                            else
                            {
                                Assert.Greater(c.r, .8f, mode);
                                Assert.Less(c.g, .1f, mode);
                            }
                        }
                        Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_DIRECTIONAL"));
                        // Both mono draws share this game frame but retain
                        // their own view-dependent colors and world positions.
                        first.Render(camera, material, scene.transform, 0, 0, false,
                            default, default, default, 0, 0, trimEdges: true,
                            portalLeft: eyes[0], portalRight: eyes[1], queuePortal: true,
                            gameColor: QuestSplatColor.Spot(Vector3.forward * 2f, .5f, Vector3.one, 1));
                        Assert.AreEqual(2, first.LastSubmission.Passes);
                        float leftGray = 0;
                        foreach (var eye in eyes)
                        {
                            eye.Render();
                            RenderTexture.active = eye.targetTexture;
                            pixel.ReadPixels(new Rect(64, 64, 1, 1), 0, 0);
                            var gray = pixel.GetPixel(0, 0);
                            Assert.Greater(gray.r, .09f);
                            Assert.AreEqual(gray.r, gray.g, .001f);
                            Assert.AreEqual(gray.r, gray.b, .001f);
                            if (eye == eyes[0]) leftGray = gray.r;
                            else if (extended) Assert.Greater(gray.r, leftGray + .015f);
                            else Assert.AreEqual(leftGray, gray.r, .001f);
                        }
                        Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_GAME_COLOR"));
                        Assert.IsFalse(material.IsKeywordEnabled("SPLATXR_GAME_PULSE"));
                        // The portal commands refuse a camera which also sees
                        // other layers. An attempted draw must not report SH.
                        eyes[0].cullingMask = ~0;
                        first.Render(camera, material, scene.transform, 0, 0, false,
                            default, default, default, 0, 0, trimEdges: true,
                            portalLeft: eyes[0], portalRight: eyes[1], queuePortal: true);
                        Assert.IsFalse(first.UsingDirectionalColors, mode + " rejected");
                        eyes[0].cullingMask = 1 << scene.layer;
                    }
                }
            }
            finally
            {
                RenderTexture.active = old;
                foreach (var eye in eyes)
                {
                    if (!eye) continue;
                    eye.enabled = false;
                    var texture = eye.targetTexture;
                    eye.targetTexture = null;
                    Object.Destroy(eye.gameObject);
                    if (texture) Object.Destroy(texture);
                }
            }
        }

        [UnityTest]
        public IEnumerator HarmonicsDoNotChangeAnEffectShaderOrSurviveClear()
        {
            AddHarmonics(red, red);
            library.initialFile = red;
            library.useDirectionalColors = true;
            scene.SetActive(true);
            yield return WaitFor(() => library.UsingDirectionalColors && Sample().g > .9f);
            material.shader = Shader.Find("SplatXR/SplatEffectPulse");
            material.SetFloat("_EffectActive", 0);
            material.SetFloat("_EffectTime", 0);
            yield return null;
            yield return WaitFor(() => !library.UsingDirectionalColors && Sample().r > .9f);
            material.shader = Shader.Find("SplatXR/SplatShader");
            yield return null;
            yield return WaitFor(() => library.UsingDirectionalColors && Sample().g > .9f);
            library.ClearScene();
            Assert.IsFalse(library.HasDirectionalColors);
            Assert.IsFalse(library.UsingDirectionalColors);
            Assert.IsNull(library.DirectionalColorWarning);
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
            Assert.AreEqual(1, renderer.QuestLastSubmission.Passes);
            Assert.AreEqual(2, renderer.QuestLastSubmission.Splats);
            Assert.IsTrue(renderer.QuestLastSubmission.InFrame(Time.frameCount));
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
                Assert.IsTrue(renderer.QuestLastSubmission.InFrame(Time.frameCount));
                Assert.AreEqual(1, renderer.QuestLastSubmission.Passes);
                Assert.AreEqual(2, renderer.QuestLastSubmission.Splats);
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
            Assert.IsFalse(renderer.QuestLastSubmission.InFrame(Time.frameCount));
            mesh.forceRenderingOff = false;
            yield return WaitFor(() => renderer.QuestSubmittedCount == 2 && Sample().g > .9f);
            Assert.IsTrue(renderer.QuestLastSubmission.InFrame(Time.frameCount));
            Assert.AreEqual(1, renderer.QuestLastSubmission.Passes);
            renderer.enabled = false;
            Assert.IsNull(library.CurrentFile);
            Assert.AreEqual(0, renderer.LoadedSplatCount);
            Assert.IsFalse(renderer.QuestLastSubmission.InFrame(Time.frameCount));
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
        public IEnumerator StreamedPackageHonorsPageEdgesAndCannotBeRebound()
        {
            using var bytes = new MemoryStream();
            Write(bytes, Vector3.right);
            bytes.Position = 0;
            const int pageBytes = 2 * QuestPackedSplatData.Stride;
            using var stage = new QuestSplatRenderer.PackedStage(pageBytes);
            using var unrelated = new QuestSplatRenderer.PackedStage(pageBytes);
            Assert.IsFalse(stage.Advance(0));
            var package = QuestScenePackage.Read(bytes, feed: stage.Feed);
            Assert.IsNull(package.Records);
            bytes.Position = 0;
            var other = QuestScenePackage.Read(bytes, feed: unrelated.Feed);
            Assert.AreEqual(package.ContentId, other.ContentId);
            Assert.Throws<System.InvalidOperationException>(() => stage.Take(package, 2));
            Assert.IsFalse(stage.Advance(0));
            Assert.IsFalse(stage.Advance(0));
            Assert.IsTrue(stage.Advance(0));
            Assert.Throws<System.InvalidOperationException>(() => stage.Take(other, 2));
            Assert.Throws<System.InvalidOperationException>(() => stage.Take(package, 3));
            Assert.Throws<System.ArgumentException>(() =>
                new QuestSplatRenderer(material, 2, true, null, pageBytes, package));
            using var gpu = new QuestSplatRenderer(material, 2, true, null, pageBytes, package, staged: stage);
            Assert.Throws<System.InvalidOperationException>(() => stage.Take(package, 2));
            stage.Dispose();
            Assert.IsFalse(gpu.Ready);
            Assert.IsFalse(gpu.HasOrder);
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

        [UnityTest]
        public IEnumerator StreamedVerifiedReplacementKeepsTheLastGoodScene()
        {
            library.streamPackedData = true;
            yield return VerifiedLoadRejectsAnIntactSubstituteWithoutReplacingTheVisibleScene();
        }

        [UnityTest]
        public IEnumerator StreamedArchiveWithSidecarsCanResume()
        {
            library.streamPackedData = true;
            yield return VerifiedArchiveReadsMixedCompanionsWithoutCopiesAndSurvivesResume();
        }

        [UnityTest]
        public IEnumerator StreamedCancellationRestoresLatestRequest()
        {
            library.streamPackedData = true;
            yield return LatestRequestWinsAcrossCancellationHidingAndReactivation();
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

        private string PackedArchive(string name, bool duplicate = false)
        {
            string path = Path.Combine(library.FolderPath, name + (duplicate ? ".duplicate.zip" : ".zip"));
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            created.Add(path);
            using var zip = new System.IO.Compression.ZipArchive(output, System.IO.Compression.ZipArchiveMode.Create);
            void Put(string source, string destination, bool compress)
            {
                using var file = File.OpenRead(Path.Combine(library.FolderPath, source));
                using var entry = zip.CreateEntry("assets/" + destination,
                    System.IO.Compression.CompressionLevel.NoCompression).Open();
                if (compress) QuestSceneCompression.Write(file, entry);
                else file.CopyTo(entry);
            }
            Put(red, name, true);
            if (duplicate) Put(green, name, false);
            Put(Path.ChangeExtension(red, ".sxrv"), Path.ChangeExtension(name, ".sxrv"), true);
            Put(Path.ChangeExtension(red, ".sxrh"), Path.ChangeExtension(name, ".sxrh"), false);
            return path;
        }

        [UnityTest]
        public IEnumerator VerifiedArchiveReadsMixedCompanionsWithoutCopiesAndSurvivesResume()
        {
            var name = red + ".inside.sxrq";
            var views = FixtureId(AddViews(red, red));
            var colors = FixtureId(AddHarmonics(red, red));
            var id = SceneId(red);
            var zip = PackedArchive(name);
            scene.SetActive(true);
            library.preloadDirectionalColors = true;
            library.LoadVerifiedArchive(zip, name, id, views, colors);
            yield return WaitFor(() => !library.IsLoading);
            Assert.AreEqual(name, library.CurrentFile, library.LastError);
            Assert.AreEqual(1, library.PreparedDetailViewCount);
            Assert.IsTrue(library.HasDirectionalColors, library.DirectionalColorWarning);
            Assert.AreEqual(id, library.CurrentContentId);
            Assert.Greater(Sample().r, .85f);
            scene.SetActive(false);
            scene.SetActive(true);
            yield return WaitFor(() => library.CurrentFile == name);
            Assert.AreEqual(id, library.CurrentContentId);
            foreach (var ext in new[] { ".sxrq", ".sxrv", ".sxrh" })
                Assert.IsFalse(File.Exists(Path.Combine(library.FolderPath, Path.ChangeExtension(name, ext))));
            // A damaged or ambiguous update must not replace the running scene.
            library.LoadVerifiedArchive(zip, name, id, SceneId(green), colors);
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNotEmpty(library.LastError);
            Assert.AreEqual(id, library.CurrentContentId);
            library.LoadVerifiedArchive(PackedArchive(name, true), name, id, views, colors);
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNotEmpty(library.LastError);
            Assert.AreEqual(id, library.CurrentContentId);
            library.LoadScene(green);
            yield return WaitFor(() => library.CurrentFile == green);
            Assert.Greater(Sample().g, .85f);
        }

        [UnityTest]
        public IEnumerator VerifiedArchiveNeverFallsThroughToSameNameInTheSceneFolder()
        {
            scene.SetActive(true);
            var views = FixtureId(AddViews(red, red));
            var colors = FixtureId(AddHarmonics(red, red));
            string zip = PackedArchive(red);
            foreach (var wrong in new[] { null, "", "relative.zip", zip + ".missing" })
            {
                library.LoadVerifiedArchive(wrong, red, SceneId(red), views, colors);
                yield return WaitFor(() => !library.IsLoading);
                Assert.IsNotEmpty(library.LastError);
                Assert.IsNull(library.CurrentFile);
            }
            library.LoadVerifiedArchive(zip, "../" + red, SceneId(red), views, colors);
            Assert.IsFalse(library.IsLoading);
            Assert.IsNotEmpty(library.LastError);
            library.LoadVerifiedArchive(zip, red, SceneId(red), views, colors);
            library.CancelLoad();
            Assert.IsFalse(library.IsLoading);
            Assert.IsNull(library.CurrentFile);
            library.LoadVerifiedArchive(zip, red, SceneId(green), views, colors);
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNull(library.CurrentFile);
            Assert.IsNotEmpty(library.LastError);
        }

        [UnityTest]
        public IEnumerator CompressedSceneFolderSupportsOptionalAndVerifiedCompanions()
        {
            string id = SceneId(red);
            string view = AddViews(red, red);
            string color = AddHarmonics(red, red);
            var views = FixtureId(view);
            var colors = FixtureId(color);
            foreach (string path in new[] { Path.Combine(library.FolderPath, red), view, color })
            {
                using var source = new MemoryStream(File.ReadAllBytes(path));
                using var target = File.Create(path);
                QuestSceneCompression.Write(source, target);
            }
            scene.SetActive(true);
            library.preloadDirectionalColors = library.preloadDetailViews = true;
            library.LoadVerifiedScene(red, id, views, colors);
            yield return WaitFor(() => !library.IsLoading);
            Assert.AreEqual(id, library.CurrentContentId, library.LastError);
            Assert.IsTrue(library.HasDirectionalColors);
            Assert.AreEqual(1, library.PreparedDetailViewCount);
            library.ClearScene();
            library.LoadScene(red);
            yield return WaitFor(() => !library.IsLoading);
            Assert.AreEqual(id, library.CurrentContentId, library.LastError);
            Assert.IsTrue(library.HasDirectionalColors);
            Assert.AreEqual(1, library.PreparedDetailViewCount);
        }

        [UnityTest]
        public IEnumerator CatalogSwitchBindsEachCompanionAndPreservesCurrentOnMismatch()
        {
            string views = AddViews(red, red);
            string colors = AddHarmonics(red, red);
            var catalog = ScriptableObject.CreateInstance<QuestSceneCatalog>();
            try
            {
                catalog.entries = new[] {
                    new QuestSceneCatalog.Entry(green, 2, SceneId(green), null, null),
                    new QuestSceneCatalog.Entry(red, 2, SceneId(red), FixtureId(views), FixtureId(colors))
                };
                library.preloadDirectionalColors = true;
                library.preloadDetailViews = false;
                scene.SetActive(true);
                catalog.LoadScene(library, 0);
                yield return WaitFor(() => !library.IsLoading);
                Assert.AreEqual(green, library.CurrentFile);
                catalog.LoadScene(library, 1);
                yield return WaitFor(() => !library.IsLoading);
                Assert.AreEqual(red, library.CurrentFile);
                Assert.IsTrue(library.HasDirectionalColors);
                Assert.AreEqual(1, library.PreparedDetailViewCount);
                catalog.LoadScene(library, 0);
                yield return WaitFor(() => !library.IsLoading);
                Assert.AreEqual(green, library.CurrentFile);
                File.Delete(views);
                AddViews(red, red, degrees: 8f);
                catalog.LoadScene(library, 1);
                yield return WaitFor(() => !library.IsLoading);
                Assert.IsNotEmpty(library.LastError);
                Assert.AreEqual(green, library.CurrentFile);
                Assert.AreEqual(SceneId(green), library.CurrentContentId);
            }
            finally { Object.DestroyImmediate(catalog); }
        }

        [Test]
        public void CatalogBoundsAndMissingLibraryDoNotStartARequest()
        {
            var catalog = ScriptableObject.CreateInstance<QuestSceneCatalog>();
            try
            {
                scene.SetActive(true);
                Assert.Throws<System.ArgumentOutOfRangeException>(() => catalog.LoadScene(library, 0));
                catalog.entries = new[] { new QuestSceneCatalog.Entry(red, 2, SceneId(red), null, null) };
                Assert.Throws<System.ArgumentOutOfRangeException>(() => catalog.LoadScene(library, -1));
                Assert.Throws<System.ArgumentOutOfRangeException>(() => catalog.LoadScene(library, 1));
                Assert.Throws<System.ArgumentNullException>(() => catalog.LoadScene(null, 0));
                Assert.IsFalse(library.IsLoading);
            }
            finally { Object.DestroyImmediate(catalog); }
        }

        [UnityTest]
        public IEnumerator VerifiedCancellationBeforeSuspensionNeverFallsThroughToAnUncheckedFile()
        {
            scene.SetActive(true);
            library.initialFile = red;
            library.loadFirstOnEnable = true;
            library.LoadVerifiedScene(green, SceneId(green));
            library.CancelLoad();
            for (int i = 0; i < 2; ++i)
            {
                scene.SetActive(false);
                scene.SetActive(true);
                yield return null;
                Assert.IsFalse(library.IsLoading);
                Assert.IsNull(library.CurrentFile);
                Assert.AreEqual(0, changes.Count);
            }
            library.LoadScene(red);
            yield return WaitFor(() => library.CurrentFile == red);
            Assert.AreEqual(SceneId(red), library.CurrentContentId);
        }

        [UnityTest]
        public IEnumerator FailedFirstVerifiedLoadCannotTurnIntoUnverifiedStartupAfterSuspend()
        {
            scene.SetActive(true);
            library.loadFirstOnEnable = true;
            library.initialFile = green;
            library.LoadVerifiedScene(green, SceneId(red));
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNotEmpty(library.LastError);
            scene.SetActive(false);
            scene.SetActive(true);
            yield return null;
            Assert.IsFalse(library.IsLoading);
            Assert.IsNull(library.CurrentFile);
            Assert.AreEqual(0, changes.Count);
            library.LoadVerifiedScene(red, SceneId(red));
            yield return WaitFor(() => library.CurrentFile == red);
            Assert.AreEqual(SceneId(red), library.CurrentContentId);
        }

        private string StartFile(float x, float opacity = 1f, float? tail = null, float? proxy = null)
        {
            string name = System.Guid.NewGuid().ToString("N") + ".sxrq";
            string path = Path.Combine(library.FolderPath, name);
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            created.Add(path);
            QuestSplatData Point(float offset, float? alpha = null) => new QuestSplatData(new Vector3(x + offset, 0, 2),
                Vector3.up, alpha ?? opacity, new Vector3(.01f, 0, 0), new Vector3(.01f, 0, .01f));
            var center = Point(0);
            var coarse = Point(0, proxy);
            var tree = new QuestLodTree(new[] { 1, 0 }, new[] { new QuestLodCell(0, 2, 0) },
                new[] { coarse, coarse, coarse });
            QuestScenePackage.Write(stream, new[] { center, Point(.6f, tail) }, tree, new[] { 1f, 1f, 1f });
            return name;
        }

        private IEnumerator LoadAtStart(string name, bool accepted, bool requireRed = true)
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.CurrentFile == red && Sample().r > .9f);
            yield return null;
            var old = library.Current;
            var origin = scene.transform.localToWorldMatrix;
            int order = -1;
            library.sceneChanged.AddListener(file =>
            {
                if (file == name) order = renderer.QuestSubmittedCount;
            });
            library.LoadFramedScene(name, SceneId(name));
            double end = Time.realtimeSinceStartupAsDouble + 5;
            while (library.IsLoading)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, end);
                Assert.AreEqual(origin, scene.transform.localToWorldMatrix);
                Assert.AreSame(old, library.Current);
                if (requireRed) Assert.Greater(Sample().r, .9f);
                yield return null;
            }
            if (accepted)
            {
                Assert.AreEqual(name, library.CurrentFile, library.LastError);
                Assert.Greater(order, 0, "A loaded file with an empty order is not a visible replacement.");
                Assert.Greater(Sample().g, .9f);
                Assert.AreEqual(2, changes.Count);
                Assert.IsTrue(string.IsNullOrEmpty(library.LastError));
            }
            else
            {
                Assert.AreSame(old, library.Current, "The previous renderer must survive a failed start.");
                Assert.AreEqual(red, library.CurrentFile);
                Assert.AreEqual(-1, order);
                Assert.AreEqual(1, changes.Count);
                Assert.IsNotEmpty(library.LastError);
                Assert.AreEqual(origin, scene.transform.localToWorldMatrix);
                if (requireRed) Assert.Greater(Sample().r, .9f);
            }
        }

        private void AssertNoFramedAnchor()
        {
            Assert.IsFalse(library.TryGetFramedAnchor(out var point, out int slot, out int source));
            Assert.AreEqual(Vector3.zero, point);
            Assert.AreEqual(-1, slot);
            Assert.AreEqual(-1, source);
        }

        private Vector3 AssertFramedAnchor(int expectedSlot, int expectedSource)
        {
            Assert.IsTrue(library.TryGetFramedAnchor(out var point, out int slot, out int source),
                "A framed scan must expose an original in its first order.");
            Assert.AreEqual(expectedSlot, slot);
            Assert.AreEqual(expectedSource, source);
            Assert.IsTrue(library.TryGetSourceIndex(slot, out int direct));
            Assert.AreEqual(source, direct);
            Assert.AreEqual(library.Centers[slot], point);
            return point;
        }

        [UnityTest]
        public IEnumerator FramedAnchorKeepsPackedSlotAndSourceIdDistinct()
        {
            AssertNoFramedAnchor();
            library.streamPackedData = true;
            var subject = StartFile(50, tail: 0);
            int eventSlot = -1;
            library.sceneChanged.AddListener(file =>
            {
                if (file == subject && library.TryGetFramedAnchor(out _, out int slot, out _))
                    eventSlot = slot;
            });
            yield return LoadAtStart(subject, true);
            var point = AssertFramedAnchor(1, 0);
            Assert.AreEqual(1, eventSlot);
            // QuestSplatData reflects the input X coordinate at packing time.
            Assert.AreEqual(new Vector3(-50, 0, 2), point);
            var view = camera.WorldToViewportPoint(scene.transform.TransformPoint(point));
            Assert.That(view.x, Is.InRange(.02f, .98f));
            Assert.That(view.y, Is.InRange(.02f, .98f));
            Assert.Greater(view.z, camera.nearClipPlane);
            Assert.Less(view.z, camera.farClipPlane);
        }

        [UnityTest]
        public IEnumerator FramedAnchorSelectsTheTailWhenTheFirstSourceIsTransparent()
        {
            var subject = StartFile(0, 0, tail: 1);
            scene.SetActive(true);
            library.LoadFramedScene(subject, SceneId(subject));
            yield return WaitFor(() => library.CurrentFile == subject);
            Assert.AreEqual(new Vector3(-.6f, 0, 2), AssertFramedAnchor(0, 1));
        }

        [UnityTest]
        public IEnumerator FramedAnchorNeverUsesAnOpaqueProxyAsAnOriginal()
        {
            renderer.questSplatBudget = 1;
            library.streamPackedData = true;
            yield return LoadAtStart(StartFile(0), true);
            Assert.AreEqual(1, renderer.QuestSubmittedCount);
            AssertNoFramedAnchor();
        }

        [UnityTest]
        public IEnumerator FramedAnchorIsUnscaledAndRespectsChangesToTheCrop()
        {
            material.SetFloat("_ScaleFactor", .5f);
            yield return LoadAtStart(StartFile(0, tail: 0), true);
            Assert.AreEqual(new Vector3(0, 0, 2), AssertFramedAnchor(1, 0));
            renderer.SetCropBounds(new Vector3(-1, -2, 2.2f), new Vector3(1, 2, 3));
            renderer.SetCroppingEnabled(true);
            AssertNoFramedAnchor();
            renderer.SetCroppingEnabled(false);
            AssertFramedAnchor(1, 0);
            material.SetFloat("_Transparency", 0);
            AssertNoFramedAnchor();
            material.SetFloat("_Transparency", 1);
            AssertFramedAnchor(1, 0);
        }

        [UnityTest]
        public IEnumerator FramedAnchorBelongsOnlyToTheVerifiedPublication()
        {
            var subject = StartFile(0, tail: 0);
            yield return LoadAtStart(subject, true);
            AssertFramedAnchor(1, 0);
            library.LoadFramedScene(green, SceneId(red));
            Assert.IsTrue(library.IsLoading);
            AssertNoFramedAnchor();
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNotEmpty(library.LastError);
            AssertFramedAnchor(1, 0);
            scene.transform.position = Vector3.right * 2;
            renderer.enabled = false;
            AssertNoFramedAnchor();
            renderer.enabled = true;
            yield return WaitFor(() => library.CurrentFile == subject);
            Assert.AreEqual(Vector3.right * 2, scene.transform.position);
            AssertFramedAnchor(1, 0);
            library.LoadVerifiedScene(subject, SceneId(subject));
            yield return WaitFor(() => !library.IsLoading);
            Assert.AreEqual(subject, library.CurrentFile, library.LastError);
            AssertNoFramedAnchor();
            library.ClearScene();
            AssertNoFramedAnchor();
        }

        [UnityTest]
        public IEnumerator FramedSceneDistantSubjectSwapsOnlyWithADraw()
        {
            library.streamPackedData = true;
            yield return LoadAtStart(StartFile(50), true);
            Assert.AreEqual(Vector3.zero, camera.transform.position);
            Assert.AreEqual(Quaternion.identity, camera.transform.rotation);
            Assert.AreEqual(Vector3.one, scene.transform.localScale);
            Assert.Greater(Mathf.Abs(scene.transform.position.x), 49f);
            Assert.Greater(Vector3.Dot(scene.transform.up, Vector3.up), .99999f);
        }

        [UnityTest]
        public IEnumerator FramedSceneKeepsAnAlreadyGoodStart()
        {
            yield return LoadAtStart(green, true);
            Assert.AreEqual(Matrix4x4.identity, scene.transform.localToWorldMatrix);
        }

        [UnityTest]
        public IEnumerator FramedSceneDoesNotReplaceWithTransparentData()
        {
            library.streamPackedData = true;
            yield return LoadAtStart(StartFile(0, 0), false);
        }

        [UnityTest]
        public IEnumerator FramedSceneRejectsAnEmptySelectionWithTheOldRoomIntact()
        {
            // This local crop includes both old centres and excludes the new ones.
            renderer.SetCropBounds(new Vector3(-2, -2, 0), new Vector3(2, 2, 4));
            renderer.SetCroppingEnabled(true);
            yield return LoadAtStart(StartFile(50), false);
        }

        [UnityTest]
        public IEnumerator FramedSceneRecenterKeepsThePlayersPoseAndDoesNotRunOnResume()
        {
            yield return LoadAtStart(StartFile(14), true);
            var position = new Vector3(3, 1, -2);
            var rotation = Quaternion.Euler(0, 85, 0);
            camera.transform.SetPositionAndRotation(position, rotation);
            Assert.IsTrue(library.TryFrameCurrent(camera));
            Assert.AreEqual(position, camera.transform.position);
            Assert.Less(Quaternion.Angle(rotation, camera.transform.rotation), .01f);
            Assert.AreEqual(Vector3.one, scene.transform.localScale);
            Assert.Greater(Vector3.Dot(scene.transform.forward, camera.transform.forward), .999f);
            var placement = scene.transform.localToWorldMatrix;
            yield return null;
            yield return WaitFor(() => renderer.QuestSubmittedCount > 0 && Sample().g > .9f);
            scene.SetActive(false);
            camera.transform.position += camera.transform.right * .05f;
            scene.SetActive(true);
            yield return WaitFor(() => library.Current != null && !library.IsLoading);
            Assert.AreEqual(placement, scene.transform.localToWorldMatrix);
            Assert.IsTrue(library.TryFrameCurrent(camera));
            Assert.AreNotEqual(placement, scene.transform.localToWorldMatrix);
            yield return null;
            yield return WaitFor(() => renderer.QuestSubmittedCount > 0 && Sample().g > .9f);
        }

        [UnityTest]
        public IEnumerator FramedSceneFailureDoesNotMoveTheOldModelOrClaimItsStartView()
        {
            scene.transform.position = camera.transform.position = new Vector3(10, -3, 5);
            scene.transform.rotation = camera.transform.rotation = Quaternion.Euler(0, -55, 0);
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.CurrentFile == red && Sample().r > .9f);
            var before = scene.transform.localToWorldMatrix;
            var targetName = StartFile(30);
            library.LoadFramedScene(targetName, SceneId(green));
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNotEmpty(library.LastError);
            Assert.IsFalse(library.TryFrameCurrent(camera));
            Assert.AreEqual(before, scene.transform.localToWorldMatrix);
            Assert.AreEqual(red, library.CurrentFile);
            yield return null;
            Assert.Greater(Sample().r, .9f);
            library.LoadFramedScene(targetName, SceneId(targetName));
            library.CancelLoad();
            Assert.IsFalse(library.TryFrameCurrent(camera));
            Assert.AreEqual(before, scene.transform.localToWorldMatrix);
            yield return null;
            Assert.Greater(Sample().r, .9f);
            library.LoadVerifiedScene(green, SceneId(green));
            yield return WaitFor(() => library.CurrentFile == green && Sample().g > .9f);
            Assert.AreEqual(before, scene.transform.localToWorldMatrix);
            Assert.IsFalse(library.TryFrameCurrent(camera));
        }

        [UnityTest]
        public IEnumerator FramedSceneRejectsTheOwnerOfTheCamera()
        {
            camera.transform.SetParent(scene.transform, true);
            try
            {
                yield return LoadAtStart(StartFile(18), false);
                Assert.IsFalse(library.TryFrameCurrent(camera));
            }
            finally
            {
                if (camera) camera.transform.SetParent(null, true);
            }
        }

        [UnityTest]
        public IEnumerator FramedSceneRejectsAnUnreachableFarPlane()
        {
            // The old room lies at two metres. The new origin would be
            // rejected if the candidate is not inside the same camera range.
            camera.farClipPlane = 2.2f;
            string name = System.Guid.NewGuid().ToString("N") + ".sxrq";
            string path = Path.Combine(library.FolderPath, name);
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                created.Add(path);
                QuestSplatData Point(float z) => new QuestSplatData(new Vector3(0, 0, z), Vector3.up,
                    1f, new Vector3(.01f, 0, 0), new Vector3(.01f, 0, .01f));
                var center = Point(20);
                var tree = new QuestLodTree(new[] { 1, 0 }, new[] { new QuestLodCell(0, 2, 0) },
                    new[] { center, center, center });
                QuestScenePackage.Write(stream, new[] { center, Point(20.1f) }, tree, new[] { 1f, 1f, 1f });
            }
            yield return LoadAtStart(name, false);
        }

        [UnityTest]
        public IEnumerator FramedSceneArchiveFailureDoesNotReleaseTheLocalScan()
        {
            var name = red + ".inside.sxrq";
            var views = FixtureId(AddViews(red, red));
            var colors = FixtureId(AddHarmonics(red, red));
            var id = SceneId(red);
            var zip = PackedArchive(name);
            scene.SetActive(true);
            library.streamPackedData = library.preloadDirectionalColors = true;
            var subject = StartFile(72);
            library.LoadFramedScene(subject, SceneId(subject));
            yield return WaitFor(() => library.CurrentFile == subject && Sample().g > .9f);
            var previousRoom = library.Current;
            var previousPose = scene.transform.localToWorldMatrix;
            library.LoadFramedArchive(zip, name, id, SceneId(green), colors);
            yield return WaitFor(() => !library.IsLoading);
            Assert.AreSame(previousRoom, library.Current);
            Assert.AreEqual(previousPose, scene.transform.localToWorldMatrix);
            Assert.IsNotEmpty(library.LastError);
            yield return null;
            Assert.Greater(Sample().g, .9f);
            library.LoadFramedArchive(zip, name, id, views, colors);
            yield return WaitFor(() => !library.IsLoading);
            Assert.AreEqual(name, library.CurrentFile, library.LastError);
            Assert.AreEqual(id, library.CurrentContentId);
            Assert.AreEqual(1, library.PreparedDetailViewCount);
            Assert.IsTrue(library.HasDirectionalColors);
            Assert.AreEqual(Matrix4x4.identity, scene.transform.localToWorldMatrix);
            Assert.Greater(Sample().r, .9f);
            Assert.IsTrue(library.TryFrameCurrent(camera));
            CollectionAssert.AreEqual(new[] { subject, name }, changes);
        }

        [UnityTest]
        public IEnumerator FramedSceneRejectsCroppedPositiveSampleWithTransparentOrder()
        {
            renderer.SetCropBounds(new Vector3(-.1f, -2, 0), new Vector3(.1f, 2, 4));
            renderer.SetCroppingEnabled(true);
            yield return LoadAtStart(StartFile(0, 0, tail: 1), false);
        }

        [UnityTest]
        public IEnumerator FramedSceneAcceptsRotatedCropContainingTheSample()
        {
            renderer.SetCropBounds(new Vector3(-.1f, -2, 0), new Vector3(.1f, 2, 4),
                new Vector3(0, 30, 0));
            renderer.SetCroppingEnabled(true);
            yield return LoadAtStart(green, true);
            Assert.IsTrue(library.TryFrameCurrent(camera));
        }

        [UnityTest]
        public IEnumerator FramedSceneRejectsAZeroAlphaProxyEvenWithAGoodOriginal()
        {
            renderer.questSplatBudget = 1;
            library.streamPackedData = true;
            yield return LoadAtStart(StartFile(0, proxy: 0), false);
        }

        [UnityTest]
        public IEnumerator FramedSceneRejectsAStartBelowMaterialOpacityCutoff()
        {
            material.SetFloat("_Transparency", .95f);
            yield return LoadAtStart(StartFile(0, .004f), false);
        }

        [UnityTest]
        public IEnumerator FramedSceneRecenterWillNotTargetAHiddenOrCroppedSample()
        {
            yield return LoadAtStart(green, true);
            var prior = scene.transform.localToWorldMatrix;
            camera.transform.position = new Vector3(1, 0, 2);
            material.SetFloat("_Transparency", 0);
            Assert.IsFalse(library.TryFrameCurrent(camera));
            material.SetFloat("_Transparency", 1);
            renderer.SetCropBounds(new Vector3(-1, -2, 2.2f), new Vector3(1, 2, 3));
            renderer.SetCroppingEnabled(true);
            Assert.IsFalse(library.TryFrameCurrent(camera));
            Assert.AreEqual(prior, scene.transform.localToWorldMatrix);
        }

        [UnityTest]
        public IEnumerator FramedSceneCannotTakeAnInspectorFallbackAwayFromItsPose()
        {
            fallback = new TextAsset("x,y,z,opacity,r,g,b,xx,xy,xz,yy,yz,zz\n0,0,2,1,0,0,1,.01,0,0,.01,0,.01\n");
            renderer.splatFilePath = fallback;
            renderer.useQuestRenderer = true;
            scene.SetActive(true);
            yield return WaitFor(() => renderer.QuestSubmittedCount == 1 && Sample().b > .9f);
            var original = scene.transform.localToWorldMatrix;
            var targetName = StartFile(50);
            library.LoadFramedScene(targetName, SceneId(targetName));
            yield return WaitFor(() => !library.IsLoading);
            Assert.IsNull(library.Current);
            Assert.IsNotEmpty(library.LastError);
            Assert.AreEqual(original, scene.transform.localToWorldMatrix);
            library.enabled = false;
            yield return WaitFor(() => renderer.QuestSubmittedCount == 1 && Sample().b > .9f);
        }

        [UnityTest]
        public IEnumerator FramedSceneClearedWhileSuspendedDoesNotComeBack()
        {
            yield return LoadAtStart(green, true);
            renderer.enabled = false;
            library.ClearScene();
            renderer.enabled = true;
            yield return null;
            yield return null;
            Assert.IsFalse(library.IsLoading);
            Assert.IsNull(library.Current);
            Assert.IsNull(library.CurrentFile);
            CollectionAssert.AreEqual(new[] { red, green }, changes);
        }

        [UnityTest]
        public IEnumerator FramedSceneCancelWhileSuspendedRetainsThePreviousHome()
        {
            yield return LoadAtStart(green, true);
            var subject = StartFile(35);
            library.LoadFramedScene(subject, SceneId(subject));
            renderer.enabled = false;
            library.CancelLoad();
            renderer.enabled = true;
            yield return WaitFor(() => library.CurrentFile == green && Sample().g > .9f);
            Assert.IsTrue(library.TryFrameCurrent(camera));
            CollectionAssert.AreEqual(new[] { red, green, green }, changes);
        }

        [UnityTest]
        public IEnumerator FramedSceneCannotWaitForeverForAnExcludedLayer()
        {
            library.initialFile = red;
            scene.SetActive(true);
            yield return WaitFor(() => library.CurrentFile == red && Sample().r > .9f);
            camera.cullingMask &= ~(1 << scene.layer);
            library.LoadFramedScene(green, SceneId(green));
            for (int i = 0; i < 80 && library.IsLoading; ++i) yield return null;
            Assert.IsFalse(library.IsLoading);
            Assert.AreEqual(red, library.CurrentFile);
            Assert.IsNotEmpty(library.LastError);
            camera.cullingMask |= 1 << scene.layer;
            yield return null;
            yield return WaitFor(() => Sample().r > .9f);
        }
    }
}
