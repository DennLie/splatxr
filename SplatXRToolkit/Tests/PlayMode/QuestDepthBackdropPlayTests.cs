using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace SplatXR.Tests
{
    public class QuestDepthBackdropPlayTests
    {
        private const int Layer = 28;
        private const int Size = 32;

        private static Camera View(string name)
        {
            var c = new GameObject(name).AddComponent<Camera>();
            c.cullingMask = 1 << Layer;
            c.fieldOfView = 90f;
            c.clearFlags = CameraClearFlags.SolidColor;
            c.backgroundColor = Color.clear;
            c.targetTexture = new RenderTexture(65, 65, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            return c;
        }

        private static Color Read(Camera c, Texture2D pixel)
        {
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = c.targetTexture;
                pixel.ReadPixels(new Rect(32, 32, 1, 1), 0, 0, false);
                return pixel.GetPixel(0, 0);
            }
            finally { RenderTexture.active = previous; }
        }

        private static void Release(Camera c)
        {
            var rt = c.targetTexture;
            c.targetTexture = null;
            Object.Destroy(rt);
            Object.Destroy(c.gameObject);
        }

        [UnityTest]
        public IEnumerator AppearancePerLayerAndEyeIsLocalToTargetCamera()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null || GraphicsSettings.currentRenderPipeline != null ||
                !SystemInfo.supports2DArrayTextures)
                Assert.Ignore("Requires texture arrays and the built-in pipeline.");
            var material = new Material(Shader.Find("SplatXR/QuestDepthBackdrop")) { enableInstancing = true };
            var layers = new Texture2DArray(Size, Size, 6, TextureFormat.RGBA32, false, true)
                { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var depths = new Texture2DArray(Size, Size, 2, TextureFormat.RGBA32, false, true)
                { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            var asset = ScriptableObject.CreateInstance<QuestDepthBackdropAsset>();
            var target = View("Backdrop view");
            var other = View("Unrelated camera");
            var pixel = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            var go = new GameObject("Depth layers") { layer = Layer };
            var driver = go.AddComponent<PortalCaptureDriver>();
            try
            {
                var values = new Color[Size * Size];
                for (int slice = 0; slice < 6; ++slice)
                {
                    Color c = slice == 0 ? Color.red : slice == 1 ? Color.green :
                        slice == 4 ? new Color(0, 0, .5f, .5f) : Color.clear;
                    for (int i = 0; i < values.Length; ++i) values[i] = c;
                    layers.SetPixels(values, slice);
                }
                layers.Apply(false);
                depths.SetPixels(values, 0);
                depths.SetPixels(values, 1);
                depths.Apply(false);
                material.SetTexture("_Layers", layers);
                material.SetTexture("_InverseZ", depths);
                material.SetVector("_Planes", new Vector4(16, 8, 4, .064f));
                material.SetVector("_Focal", new Vector4(.5f, .5f, 0, 0));
                asset.Initialize(material, 3, 3, 2, 90, Size);
                var backdrop = go.AddComponent<QuestDepthBackdrop>();
                backdrop.TargetCamera = target;
                backdrop.Asset = asset;
                Color sample = Color.clear, overlay = Color.clear;
                driver.Capture = () =>
                {
                    target.Render();
                    other.Render();
                    sample = Read(target, pixel);
                    overlay = Read(other, pixel);
                };
                yield return null;
                yield return null;
                Assert.That(sample.r, Is.EqualTo(.5f).Within(.02f), sample.ToString());
                Assert.That(sample.b, Is.EqualTo(.5f).Within(.02f));
                Assert.That(overlay.maxColorComponent, Is.LessThan(.001f));
                backdrop.LayerIntensity = new Vector3(0, 1, 1);
                backdrop.SetIntensity(.5f);
                backdrop.Tint = new Color(1, 1, 1, .5f);
                yield return null;
                Assert.That(sample.r, Is.EqualTo(.125f).Within(.02f));
                Assert.That(sample.b, Is.LessThan(.005f));
                Assert.That(sample.a, Is.EqualTo(.5f).Within(.02f));
                Assert.AreEqual(Vector4.one, material.GetVector("_BackdropTint"));
                backdrop.MonoEye = 1;
                backdrop.Tint = Color.white;
                backdrop.Intensity = 1;
                yield return null;
                Assert.That(sample.g, Is.EqualTo(1f).Within(.01f));
                Assert.That(sample.r, Is.LessThan(.005f));
                backdrop.NearFile = "unloaded.sxrq";
                yield return null;
                Assert.That(sample.maxColorComponent, Is.LessThan(.005f));
                backdrop.NearFile = null;

                // In the right-eye texture red/green encode UV. A depth code
                // of 0.5 means Z=4. Use a rotated camera translated on all axes.
                for (int i = 0; i < values.Length; ++i)
                    values[i] = new Color((i % Size + .5f) / Size, (i / Size + .5f) / Size, 0, 1);
                layers.SetPixels(values, 1);
                layers.Apply(false);
                for (int i = 0; i < values.Length; ++i) values[i] = new Color(.5f, 0, 0, 1);
                depths.SetPixels(values, 1);
                depths.Apply(false);
                target.transform.position = new Vector3(.532f, .25f, 1);
                target.transform.rotation = Quaternion.LookRotation(new Vector3(.25f, 0, 1));
                yield return null;
                Assert.That(sample.r, Is.EqualTo(.65625f).Within(.008f), sample.ToString());
                Assert.That(sample.g, Is.EqualTo(.53125f).Within(.008f));
                target.transform.rotation = Quaternion.Euler(0, 180f, 0);
                yield return null;
                Assert.That(sample.maxColorComponent, Is.LessThan(.005f));
                target.transform.rotation = Quaternion.identity;
                backdrop.TargetCamera = null;
                yield return null;
                Assert.That(sample.maxColorComponent, Is.LessThan(.005f));
            }
            finally
            {
                driver.Capture = null;
                Object.Destroy(go);
                Object.Destroy(asset);
                Object.Destroy(pixel);
                Object.Destroy(material);
                Object.Destroy(depths);
                Object.Destroy(layers);
                Release(target);
                Release(other);
            }
        }

        [UnityTest]
        public IEnumerator DetailViewUsesTheCorrectEyeAndBlendsOnceAtTheEdge()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null || GraphicsSettings.currentRenderPipeline != null ||
                !SystemInfo.supports2DArrayTextures)
                Assert.Ignore("Requires texture arrays and the built-in pipeline.");
            var material = new Material(Shader.Find("SplatXR/QuestDepthBackdrop")) { enableInstancing = true };
            var layers = new Texture2DArray(Size, Size, 12, TextureFormat.RGBA32, false, true)
                { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var depths = new Texture2DArray(Size, Size, 4, TextureFormat.RGBA32, false, true)
                { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            var asset = ScriptableObject.CreateInstance<QuestDepthBackdropAsset>();
            var target = View("Dual projection");
            var pixel = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            var go = new GameObject("Dual layers") { layer = Layer };
            var driver = go.AddComponent<PortalCaptureDriver>();
            try
            {
                var values = new Color[Size * Size];
                for (int slice = 0; slice < 12; ++slice)
                {
                    Color c = slice == 0 ? Color.red : slice == 1 ? Color.green :
                        slice == 6 ? Color.blue : slice == 7 ? new Color(1, 1, 0, 1) : Color.clear;
                    for (int i = 0; i < values.Length; ++i) values[i] = c * .5f;
                    layers.SetPixels(values, slice);
                }
                layers.Apply(false);
                for (int slice = 0; slice < 4; ++slice) depths.SetPixels(values, slice);
                depths.Apply(false);
                material.SetTexture("_Layers", layers);
                material.SetTexture("_InverseZ", depths);
                material.SetVector("_Planes", new Vector4(16, 8, 4, .064f));
                material.SetVector("_Focal", new Vector4(.5f, .5f, 0, 0));
                material.SetVector("_DetailProjection", new Vector4(1, 1, 2, 0));
                material.EnableKeyword("SPLATXR_DETAIL_VIEW");
                asset.Initialize(material, 3, 3, 2, 90, Size);
                var backdrop = go.AddComponent<QuestDepthBackdrop>();
                backdrop.TargetCamera = target;
                backdrop.Asset = asset;
                Color sample = Color.clear;
                driver.Capture = () =>
                {
                    target.Render();
                    sample = Read(target, pixel);
                };

                // Center rays see the detail slices. At a slope of .46 they
                // blend 50/50 with the wide view while preserving opacity.
                for (int eye = 0; eye < 2; ++eye)
                {
                    backdrop.MonoEye = eye;
                    target.transform.position = Vector3.right * ((eye - .5f) * .064f);
                    Color narrow = eye == 0 ? Color.blue : new Color(1, 1, 0, 1);
                    Color wide = eye == 0 ? Color.red : Color.green;
                    foreach (float slope in new[] { 0f, .46f, .75f, -.75f })
                    {
                        target.transform.rotation = Quaternion.LookRotation(new Vector3(slope, 0, 1));
                        yield return null;
                        yield return null;
                        Color expected = Color.Lerp(narrow, wide, slope == 0 ? 0 : slope == .46f ? .5f : 1f) * .5f;
                        Assert.That(Vector4.Distance(sample, expected), Is.LessThan(.015f),
                            $"Eye {eye} slope {slope} expected {expected}, got {sample}");
                    }
                }

                // Translation alone can take the nearest projection outside
                // the detailed view even when the view direction is straight.
                target.transform.rotation = Quaternion.identity;
                target.transform.position = new Vector3(1.132f, 0, 0);
                yield return null;
                yield return null;
                Assert.Greater(sample.g, .48f);
                Assert.Less(sample.r, .01f);

                // Only the inner right eye has a depth code for Z = 4.
                for (int i = 0; i < values.Length; ++i)
                    values[i] = new Color((i % Size + .5f) / Size, (i / Size + .5f) / Size, 0, 1);
                layers.SetPixels(values, 7);
                layers.Apply(false);
                for (int i = 0; i < values.Length; ++i) values[i] = new Color(.5f, 0, 0, 1);
                depths.SetPixels(values, 3);
                depths.Apply(false);
                target.transform.position = new Vector3(.432f, .2f, 0);
                yield return null;
                yield return null;
                Assert.That(sample.r, Is.EqualTo(.60f).Within(.008f), sample.ToString());
                Assert.That(sample.g, Is.EqualTo(.55f).Within(.008f));
            }
            finally
            {
                driver.Capture = null;
                Object.Destroy(go);
                Object.Destroy(asset);
                Object.Destroy(pixel);
                Object.Destroy(material);
                Object.Destroy(depths);
                Object.Destroy(layers);
                Release(target);
            }
        }
    }
}
