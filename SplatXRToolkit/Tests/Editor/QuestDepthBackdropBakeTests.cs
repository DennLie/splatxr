using System;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SplatXR.Tests
{
    public class QuestDepthBackdropBakeTests
    {
        private string path;
        private static readonly Vector3 Depths = new Vector3(4, 8, 16);

        [SetUp]
        public void SetUp()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null || !SystemInfo.supportsAsyncGPUReadback ||
                QualitySettings.activeColorSpace != ColorSpace.Linear)
                Assert.Ignore("Requires linear color and GPU readback.");
            path = "Assets/DepthTest_" + Guid.NewGuid().ToString("N") + ".asset";
        }

        [TearDown]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(path) && AssetDatabase.LoadMainAssetAtPath(path))
                AssetDatabase.DeleteAsset(path);
        }

        private static QuestSplatData Splat(float x, float y, float z, Vector3 rgb)
        {
            float v = z * z / 2048f;
            return new QuestSplatData(new Vector4(x, y, z, .8f), rgb,
                new Vector4(v, 0, 0, 0), new Vector4(v, 0, v, 0));
        }

        private void Bake(QuestSplatData[] source, Action<string, float> progress = null) =>
            QuestDepthBackdropBaker.Bake(source, path, 2, Depths, 90, 256, .125f, progress);

        private static Color32 Pixel(Texture2DArray texture, int layer, int x, int y)
        {
            var request = AsyncGPUReadback.Request(texture, 0, 0, 256, 0, 256, layer, 1);
            request.WaitForCompletion();
            Assert.IsFalse(request.hasError);
            return request.GetData<Color32>()[256 * y + x];
        }

        [Test]
        public void BakedAssetPreservesEyeOrderYAndInverseDepthAfterReload()
        {
            var source = new[] { Splat(0, 1, 4, Vector3.forward), Splat(-4, -2, 16, Vector3.right),
                Splat(0, 0, 1, Vector3.one), Splat(1.5f, -1.5f, 8, Vector3.up) };
            Bake(source);
            Assert.AreEqual(4, source[0].CenterOpacity.z);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var asset = AssetDatabase.LoadAssetAtPath<QuestDepthBackdropAsset>(path);
            Assert.NotNull(asset);
            Assert.AreEqual(4, asset.SourceCount);
            Assert.AreEqual(3, asset.FarCount);
            Assert.AreEqual(4, AssetDatabase.LoadAllAssetsAtPath(path).Length);
            Assert.AreEqual(2, asset.Material.GetFloat("_DepthScale"));
            Assert.False(asset.Material.IsKeywordEnabled("SPLATXR_DETAIL_VIEW"));
            var layers = (Texture2DArray)asset.Material.GetTexture("_Layers");
            var depth = (Texture2DArray)asset.Material.GetTexture("_InverseZ");
            Assert.AreEqual(6, layers.depth);
            Assert.AreEqual(2, depth.depth);
            Assert.AreEqual(FilterMode.Point, depth.filterMode);
            Assert.AreEqual(TextureWrapMode.Clamp, layers.wrapMode);
            var blue = Pixel(layers, 4, 130, 160);
            var otherEye = Pixel(layers, 5, 130, 160);
            Assert.Greater(blue.b, 200, $"Near color {blue}, right eye {otherEye}");
            Assert.That(blue.a, Is.InRange(175, 215));
            Assert.Greater(blue.a, otherEye.a + 80);
            Assert.Greater(Pixel(layers, 5, 126, 160).b, 200);
            Assert.Greater(Pixel(layers, 2, 153, 104).g, 200);
            Assert.Greater(Pixel(layers, 0, 96, 112).r, 200);
            Assert.That(Pixel(depth, 0, 130, 160).b, Is.EqualTo(128).Within(1));
            Assert.That(Pixel(depth, 0, 153, 104).g, Is.EqualTo(64).Within(1));
            Assert.That(Pixel(depth, 0, 96, 112).r, Is.EqualTo(32).Within(1));
            Assert.AreEqual(new Color32(0, 0, 0, 255), Pixel(depth, 0, 128, 128));
            Assert.Throws<IOException>(() => Bake(source));
            Assert.AreEqual(asset, AssetDatabase.LoadMainAssetAtPath(path));
        }

        [Test]
        public void DualViewPreservesBothEyePairsAndExcludesTheEffectBoxAfterReimport()
        {
            // Focal lengths in UV units are .5 and 1, so inner offsets double.
            var source = new[] { Splat(0, 1, 4, Vector3.forward), Splat(-4, -2, 16, Vector3.right),
                Splat(0, 0, 1, Vector3.one), Splat(1.5f, -1.5f, 8, Vector3.up),
                Splat(-1.25f, .75f, 4, Vector3.one) };
            var box = new Bounds(new Vector3(-1.25f, .75f, 4), Vector3.one);
            float previous = -1;
            QuestDepthBackdropBaker.Bake(source, path, 2, Depths, 90, 256, .125f, (_, progress) =>
            {
                Assert.That(progress, Is.InRange(previous, 1f));
                previous = progress;
            }, box, 53.130102f, new string('a', 64), new string('b', 64));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var asset = AssetDatabase.LoadAssetAtPath<QuestDepthBackdropAsset>(path);
            Assert.AreEqual(4, AssetDatabase.LoadAllAssetsAtPath(path).Length);
            Assert.AreEqual(5, asset.SourceCount);
            Assert.AreEqual(3, asset.FarCount);
            Assert.AreEqual(90f, asset.VerticalFov);
            Assert.AreEqual(new string('a', 64), asset.NearContentId);
            Assert.AreEqual(new string('b', 64), asset.EffectContentId);
            var mat = asset.Material;
            Assert.True(mat.IsKeywordEnabled("SPLATXR_DETAIL_VIEW"));
            Assert.Less((mat.GetVector("_Focal") - new Vector4(.5f, .5f, 0, 0)).magnitude, .00001f);
            Assert.Less((mat.GetVector("_DetailProjection") - new Vector4(1, 1, 2, 0)).magnitude, .00001f);
            var layers = (Texture2DArray)mat.GetTexture("_Layers");
            var depth = (Texture2DArray)mat.GetTexture("_InverseZ");
            Assert.AreEqual(12, layers.depth);
            Assert.AreEqual(4, depth.depth);
            Assert.True(layers.isDataSRGB);
            Assert.False(depth.isDataSRGB);
            Assert.AreEqual(FilterMode.Bilinear, layers.filterMode);
            Assert.AreEqual(FilterMode.Point, depth.filterMode);
            for (int field = 0; field < 2; ++field)
            for (int eye = 0; eye < 2; ++eye)
            {
                int k = field + 1, side = eye == 0 ? 1 : -1;
                int layer = 6 * field + eye, code = 2 * field + eye;
                int nearX = 128 + k * 2 * side, nearY = 128 + k * 32;
                int midX = 128 + k * (24 + side), midY = 128 - k * 24;
                int farX = 128 - k * 32 + (eye == 0 ? field : -1), farY = 128 - k * 16;
                Assert.Greater(Pixel(layers, layer, farX, farY).r, 200);
                Assert.Greater(Pixel(layers, layer + 2, midX, midY).g, 200);
                Assert.Greater(Pixel(layers, layer + 4, nearX, nearY).b, 200);
                Assert.Greater(Pixel(layers, layer + 4, nearX, nearY).a,
                    Pixel(layers, layer + 4, 256 - nearX, nearY).a + 80);
                Assert.That(Pixel(depth, code, farX, farY).r, Is.EqualTo(32).Within(1));
                Assert.That(Pixel(depth, code, midX, midY).g, Is.EqualTo(64).Within(1));
                Assert.That(Pixel(depth, code, nearX, nearY).b, Is.EqualTo(128).Within(1));
                int boxX = nearX - k * 40, boxY = 128 + k * 24;
                Assert.AreEqual(0, Pixel(layers, layer + 4, boxX, boxY).a);
                Assert.AreEqual(0, Pixel(depth, code, boxX, boxY).b);
            }
        }

        [Test]
        public void CanceledOrEmptyInnerViewDoesNotPublishOuterView()
        {
            var source = new[] { Splat(0, 0, 4, Vector3.one) };
            Assert.Throws<OperationCanceledException>(() => QuestDepthBackdropBaker.Bake(
                source, path, 2, Depths, 90, 256, .125f, (_, progress) =>
                {
                    if (progress >= .7f && progress < .95f) throw new OperationCanceledException();
                }, detailFov: 50));
            Assert.False(File.Exists(path));
            Assert.False(File.Exists(path + ".meta"));
            var ex = Assert.Throws<InvalidDataException>(() => QuestDepthBackdropBaker.Bake(
                new[] { Splat(3.2f, 0, 4, Vector3.one) }, path, 2, Depths, 90, 256, .125f, null, detailFov: 50));
            StringAssert.Contains("inner", ex.Message);
            Assert.False(File.Exists(path));
            Assert.False(File.Exists(path + ".meta"));
        }

        [Test]
        public void ReservedSplatsLeaveNoStaticColorOrDepthInEitherEye()
        {
            var source = new[] { Splat(0, 1, 4, Vector3.forward), Splat(-4, -2, 16, Vector3.right),
                Splat(0, 0, 1, Vector3.one), Splat(1.5f, -1.5f, 8, Vector3.up) };
            var box = new Bounds(new Vector3(0, 1, 4), Vector3.one);
            var (near, effect) = QuestDepthBackdropWindow.SplitLive(source, 2, box);
            QuestDepthBackdropBaker.Bake(source, path, 2, Depths, 90, 256, .125f, null, box);
            var asset = AssetDatabase.LoadAssetAtPath<QuestDepthBackdropAsset>(path);
            Assert.AreEqual(source.Length, asset.FarCount + near.Length + effect.Length);
            CollectionAssert.AreEqual(new[] { source[0] }, effect);
            var layers = (Texture2DArray)asset.Material.GetTexture("_Layers");
            var depth = (Texture2DArray)asset.Material.GetTexture("_InverseZ");
            for (int eye = 0; eye < 2; eye++)
            {
                int x = eye == 0 ? 130 : 126;
                Assert.AreEqual(0, Pixel(layers, 4 + eye, x, 160).a);
                Assert.AreEqual(0, Pixel(depth, eye, x, 160).b);
            }
            Assert.Greater(Pixel(layers, 2, 153, 104).g, 200);
            Assert.Greater(Pixel(layers, 0, 96, 112).r, 200);
        }

        [Test]
        public void CancellationAndEmptyViewDoNotPublishAsset()
        {
            var source = new[] { Splat(0, 0, 4, Vector3.one) };
            Assert.Throws<OperationCanceledException>(() => Bake(source, (_, p) =>
            {
                if (p > .9f) throw new OperationCanceledException();
            }));
            Assert.False(File.Exists(path));
            Assert.Throws<InvalidDataException>(() => Bake(new[] { Splat(0, 0, 1, Vector3.one) }));
            Assert.Throws<InvalidDataException>(() => Bake(new[] { Splat(60, 0, 4, Vector3.one) }));
            Assert.False(File.Exists(path));
        }
    }
}
