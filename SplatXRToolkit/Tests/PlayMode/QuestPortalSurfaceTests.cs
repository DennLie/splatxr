using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SplatXR.Tests
{
    // Exercise the final portal surface. The two intermediate camera textures
    // alone cannot catch applying coverage twice during the last blend.
    public sealed class QuestPortalSurfaceTests
    {
        [TestCase(0f, false, false)]
        [TestCase(.25f, false, false)]
        [TestCase(.25f, true, false)]
        [TestCase(.25f, true, true)]
        [TestCase(.25f, false, true)]
        public void PortalSurfaceCompositesCoverageOnce(float softness, bool premultiplied, bool opaque)
        {
            if (GraphicsSettings.currentRenderPipeline != null)
                Assert.Ignore("Requires the Built-in Render Pipeline.");
            const int size = 64;
            const int mask = 1 << 29;
            var shader = Shader.Find("SplatXR/BlendingPortalShaderVignette");
            Assert.IsNotNull(shader);
            Assert.IsTrue(shader.isSupported);
            var card = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var root = new GameObject("Portal test", typeof(Camera));
            var camera = root.GetComponent<Camera>();
            var mat = new Material(shader);
            var source = new Texture2D(1, 1, TextureFormat.RGBAHalf, false, true);
            var pixels = new Texture2D(size, size, TextureFormat.RGBAHalf, false, true);
            var target = new RenderTexture(size, size, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var prior = RenderTexture.active;
            try
            {
                card.layer = 29;
                card.GetComponent<MeshRenderer>().sharedMaterial = mat;
                card.transform.position = Vector3.forward;
                source.SetPixel(0, 0, premultiplied ? new Color(.5f, .125f, 0, .5f) :
                    new Color(1f, .25f, 0, .5f));
                source.Apply();
                mat.SetTexture("_LeftEyeTex", source);
                mat.SetTexture("_RightEyeTex", Texture2D.blackTexture);
                mat.SetFloat("_EdgeSoftness", softness);
                if (premultiplied) mat.SetFloat("_PortalPremultiplied", 1f);
                camera.enabled = false;
                camera.orthographic = true;
                camera.orthographicSize = .5f;
                camera.aspect = 1;
                camera.allowMSAA = false;
                camera.allowHDR = false;
                camera.nearClipPlane = .1f;
                camera.farClipPlane = 5;
                camera.cullingMask = mask;
                camera.stereoTargetEye = StereoTargetEyeMask.None;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = opaque ? Color.blue : Color.clear;
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                pixels.Apply();
                Verify(32, 32);
                Verify(7, 32);
                Verify(7, 7);
                Verify(56, 32);
                Verify(0, 63);

                void Verify(int x, int y)
                {
                    float Mask(int p) => softness == 0 ? 1 :
                        Mathf.SmoothStep(0f, 1f, (Mathf.Min(p, size - 1 - p) + .5f) / (size * softness));
                    float alpha = .5f * Mask(x) * Mask(y);
                    var c = pixels.GetPixel(x, y);
                    string at = $"at ({x},{y}) in {c}";
                    Assert.AreEqual(alpha, c.r, .0025f, at);
                    Assert.AreEqual(.25f * alpha, c.g, .0025f, at);
                    Assert.AreEqual(opaque ? 1f - alpha : 0f, c.b, .0025f, at);
                    Assert.AreEqual(opaque ? 1f : alpha, c.a, .0025f, at);
                }
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = prior;
                Object.DestroyImmediate(card);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(pixels);
                Object.DestroyImmediate(mat);
            }
        }
    }
}
