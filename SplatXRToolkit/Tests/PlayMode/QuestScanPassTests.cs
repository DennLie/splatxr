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
        public IEnumerator LightWaveRespectsDepthAndClearsAfterTheFrame() =>
            Exercise(true, true, false, false, Check.Wave);

        [UnityTest]
        public IEnumerator LightWaveReachesEveryPackedEffectAfterMaterialChanges() =>
            Exercise(true, false, false, false, Check.WaveMaterials);

        [UnityTest]
        public IEnumerator LightWaveLeavesUnpackedRenderersUnchanged() =>
            Exercise(false, false, false, false, Check.Wave);

        [UnityTest]
        public IEnumerator AudioResponseTakesOneWaveFrameAlongsideBandsBeatAndHands()
        {
            var obj = new GameObject("Wave input test");
            var scan = obj.AddComponent<BaseRendererSplatXR>();
            scan.enabled = false;
            var input = obj.AddComponent<SplatAudioResponse>();
            var wave = QuestLightWave.Ring(Vector3.zero, .5f, .15f, .4f, Vector3.up, .8f);
            var hand = new QuestLocalPulse(Vector3.right, .5f, .4f);
            try
            {
                Assert.IsTrue(input.SetWaveFrame(wave));
                Assert.IsTrue(input.SetFrame(.8f, .5f, .25f, .6f));
                Assert.IsTrue(input.SetPulseFrame(hand));
                Assert.AreEqual(wave, scan.QuestColor.Wave);
                Assert.IsTrue(scan.QuestColor.Tint.w > 0);
                Assert.AreEqual(hand, scan.QuestPulse);
                input.BindToPose();
                Assert.AreEqual(wave, scan.QuestColor.Wave);
                yield return null;
                input.BindToPose();
                Assert.IsFalse(scan.QuestColor.Wave.Active);
                Assert.IsTrue(input.SetBandFrame(0, .5f, 0));
                Assert.IsTrue(input.SetWaveFrame(wave));
                Assert.IsTrue(input.SetWaveFrame(default));
                Assert.IsFalse(scan.QuestColor.Wave.Active);
                Assert.IsTrue(input.SetWaveFrame(wave));
                input.ResetSignals();
                Assert.IsFalse(scan.QuestColor.Active);
                Assert.IsTrue(input.SetWaveFrame(wave));
                input.SendMessage("OnApplicationPause", true);
                Assert.IsFalse(scan.QuestColor.Active);
                Assert.IsFalse(input.SetWaveFrame(wave));
                input.SendMessage("OnApplicationPause", false);
                Assert.IsFalse(scan.QuestColor.Active);
                Assert.IsTrue(input.SetWaveFrame(wave));
                input.enabled = false;
                Assert.IsFalse(input.SetWaveFrame(wave));
                input.enabled = true;
                Assert.IsFalse(scan.QuestColor.Active);
                Assert.IsTrue(input.SetWaveFrame(wave));
                var target = new GameObject("Lost focus");
                input.focus = target.transform;
                Object.DestroyImmediate(target);
                Assert.IsFalse(input.SetWaveFrame(wave));
                input.focus = null;
                input.BindToPose();
                Assert.IsFalse(scan.QuestColor.Active);
            }
            finally { Object.Destroy(obj); }
        }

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


        [Test]
        public void FocusScanMatchesPixelCentersAndDeclinesAnInvalidSize()
        {
            Assert.AreEqual(new Vector4(1042, 1092, 592, 592),
                QuestScanPass.FocusRaster(1042, 1092, 592));
            // The common optical center must align with an exact texel on
            // both axes. Discard one border pixel for unlike parities.
            Assert.AreEqual(new Vector4(1041, 1092, 591, 592),
                QuestScanPass.FocusRaster(1041, 1092, 592));
            Assert.AreEqual(new Vector4(1681, 1704, 591, 592),
                QuestScanPass.FocusRaster(1681, 1704, 592));
            Assert.AreEqual(Vector4.zero, QuestScanPass.FocusRaster(1042, 592, 592));
            Assert.AreEqual(Vector4.zero, QuestScanPass.FocusRaster(385, 386, 384));
            Assert.AreEqual(Vector4.zero, QuestScanPass.FocusRaster(1042, 1092, 0));
            Assert.AreEqual(Vector4.zero, QuestScanPass.FocusRaster(1042, 1092, 320));
            Assert.AreEqual(Vector4.zero, QuestScanPass.FocusRaster(1042, 1092, 1042));
            Assert.AreEqual(Vector4.zero, QuestScanPass.FocusRaster(1042, 1092, int.MaxValue));
            Assert.AreEqual(Vector4.zero, QuestScanPass.FocusRaster(1042, 1092, -1));
        }

        [UnityTest]
        public IEnumerator FocusScanReconstructsTheCentralScanAndReturnsToCameraDepth() =>
            ExerciseIsolatedScan(false);

        [UnityTest]
        public IEnumerator FocusScanReleasesTheLayerForGradesEffectsAndStereoPortals() =>
            ExerciseIsolatedScan(true);

        static IEnumerator ExerciseIsolatedScan(bool switchViews)
        {
            if (!QuestSplatRenderer.IsSupported || GraphicsSettings.currentRenderPipeline ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null ||
                QualitySettings.activeColorSpace != ColorSpace.Linear ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) ||
                !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
                Assert.Ignore("Requires a linear forward target and readback.");
            const int w = 1042, h = 1092;
            var camera = new GameObject("Isolated scan check").AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.blue;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            camera.fieldOfView = 70;
            camera.aspect = w / (float)h;
            var target = new RenderTexture(w, h, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            camera.targetTexture = target;
            var read = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true);
            var scan = new GameObject("Scan");
            var shader = Shader.Find("SplatXR/SplatShader");
            var source = new Material(shader);
            var composite = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            var renderer = new QuestSplatRenderer(source, 4, true, null, long.MaxValue);
            GameObject block = null;
            Material ink = null;
            try
            {
                const float z = 2f;
                Vector3 Point(float x, float y) => new Vector3(
                    (x + .5f) * z * 2f / (camera.projectionMatrix.m00 * w),
                    (y + .5f) * z * 2f / (camera.projectionMatrix.m11 * h), z);
                // The raw input constructor reflects X. Game targets below
                // already use the displayed local coordinate system.
                Vector3 Raw(float x, float y) => Vector3.Scale(Point(x, y), new Vector3(-1, 1, 1));
                var a = new Vector3(.0005f, 0, 0);
                var b = new Vector3(.0005f, 0, .0005f);
                Assert.IsTrue(renderer.Prepare(default,
                    new[] { Raw(0, 0), Raw(120, -91), Raw(376, 216), Raw(-244, -410) },
                    new[] { Vector3.right, Vector3.up, Vector3.right, Vector3.up },
                    new[] { .5f, 1f, 1f, 1f }, new[] { a, a, a, a }, new[] { b, b, b, b }, 0));
                void Submit(int side, QuestSplatColor tint = default, QuestLocalPulse hit = default)
                {
                    renderer.Render(camera, source, scan.transform, 0, 0, false, default, default, default, 0, 0,
                        trimEdges: true, scanComposite: composite, gameColor: tint, gamePulse: hit,
                        isolatedScanSide: side);
                }
                void Capture(Camera view = null)
                {
                    if (!view) view = camera;
                    view.Render();
                    var old = RenderTexture.active;
                    try
                    {
                        RenderTexture.active = view.targetTexture;
                        read.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                    }
                    finally { RenderTexture.active = old; }
                }
                Color Pixel(int x, int y) => read.GetPixel(w / 2 + x, h / 2 + y);
                for (int wait = 0; wait < 90; ++wait)
                {
                    Submit(0);
                    if (renderer.SubmittedCount == 4) break;
                    yield return null;
                }
                Assert.AreEqual(4, renderer.SubmittedCount);
                Assert.IsTrue(renderer.LastSubmission.ScanPass);
                Capture();
                var center = Pixel(0, 0);
                Assert.AreEqual(.5f, center.r, .01f);
                Assert.AreEqual(.5f, center.b, .01f);
                var flank = Pixel(128, -91);
                Assert.That(flank.g, Is.InRange(.35f, .85f));
                Assert.Greater(Pixel(376, 216).r, .96f);
                Assert.Greater(Pixel(-244, -410).g, .96f);

                if (switchViews)
                {
                    int Attached(Camera eye) => eye.GetCommandBuffers(CameraEvent.BeforeForwardAlpha).Length;
                    void RequireIsolated()
                    {
                        Submit(592);
                        Assert.AreEqual(1, Attached(camera));
                        Assert.AreEqual(new Vector2Int(592, 592), renderer.FocusedScanSize);
                        Capture();
                        Assert.AreEqual(center, Pixel(0, 0));
                        Assert.Greater(Pixel(376, 216).r, .94f);
                    }
                    void RequireDirect()
                    {
                        Submit(592);
                        Assert.IsTrue(renderer.LastSubmission.InFrame(Time.frameCount));
                        Assert.IsFalse(renderer.LastSubmission.ScanPass);
                        Assert.AreEqual(Vector2Int.zero, renderer.FocusedScanSize);
                        Assert.AreEqual(0, Attached(camera));
                        Capture();
                    }

                    RequireIsolated();
                    yield return null;
                    source.SetFloat("_Brightness", .5f);
                    RequireDirect();
                    Assert.AreEqual(.25f, Pixel(0, 0).r, .01f);
                    yield return null;
                    source.SetFloat("_Brightness", 1f);
                    RequireIsolated();
                    yield return null;
                    source.shader = renderer.SplatShader = Shader.Find("SplatXR/SplatEffectRadialReveal");
                    source.SetFloat("_EffectActive", 1);
                    source.SetFloat("_EffectTime", 0);
                    RequireDirect();
                    Assert.Less(Pixel(0, 0).r, .01f);
                    yield return null;
                    source.SetFloat("_EffectTime", 1);
                    RequireDirect();
                    Assert.AreEqual(.5f, Pixel(0, 0).r, .01f);
                    yield return null;
                    source.shader = renderer.SplatShader = shader;
                    RequireIsolated();

                    var rig = new GameObject("Portal pair");
                    var surfaces = new[] { new RenderTexture(target.descriptor), new RenderTexture(target.descriptor) };
                    try
                    {
                        Camera Eye(int id)
                        {
                            var eye = new GameObject("Portal " + id).AddComponent<Camera>();
                            eye.CopyFrom(camera);
                            eye.transform.SetParent(rig.transform, false);
                            eye.transform.localPosition = (id == 0 ? -.004f : .004f) * Vector3.right;
                            eye.targetTexture = surfaces[id];
                            Assert.IsTrue(surfaces[id].Create());
                            eye.stereoTargetEye = StereoTargetEyeMask.None;
                            eye.cullingMask = 1 << scan.layer;
                            eye.enabled = true;
                            return eye;
                        }
                        var left = Eye(0);
                        var right = Eye(1);
                        renderer.Render(camera, source, scan.transform, 0, 0, false, default, default, default,
                            0, 0, trimEdges: true, portalLeft: left, portalRight: right, scanComposite: composite,
                            queuePortal: true, isolatedScanSide: 592);
                        Assert.IsTrue(renderer.LastSubmission.InFrame(Time.frameCount));
                        Assert.IsFalse(renderer.LastSubmission.ScanPass);
                        Assert.AreEqual(2, renderer.LastSubmission.Passes);
                        Assert.AreEqual(0f, renderer.LastSubmission.GameMotionGain);
                        Assert.IsFalse(renderer.LastSubmission.GameColor);
                        Assert.AreEqual(Vector2Int.zero, renderer.FocusedScanSize);
                        Assert.AreEqual(0, Attached(camera));
                        foreach (var eye in new[] { left, right })
                        {
                            Assert.AreEqual(1, Attached(eye));
                            Capture(eye);
                            Assert.Greater(Pixel(376, 216).r, .90f);
                        }
                        // Both portal cameras take the same wave from the packed scan.
                        var ring = QuestLightWave.Ring(Point(376, 216), 0, .2f, .2f, Vector3.up, 1);
                        renderer.Render(camera, source, scan.transform, 0, 0, false, default, default, default,
                            0, 0, trimEdges: true, portalLeft: left, portalRight: right, queuePortal: true,
                            gameColor: default(QuestSplatColor).WithWave(ring));
                        Assert.IsTrue(renderer.LastSubmission.GameWave);
                        Assert.AreEqual(2, renderer.LastSubmission.Passes);
                        foreach (var eye in new[] { left, right })
                        {
                            Capture(eye);
                            Assert.Greater(Pixel(376, 216).g, .3f);
                            Assert.Less(Pixel(376, 216).r, .65f);
                        }
                        RequireIsolated();
                        Assert.IsFalse(renderer.LastSubmission.GameWave);
                        Assert.AreEqual(0, Attached(left));
                        Assert.AreEqual(0, Attached(right));
                    }
                    finally
                    {
                        rig.SetActive(false);
                        Object.Destroy(rig);
                        foreach (var surface in surfaces) Object.Destroy(surface);
                    }
                    yield break;
                }

                foreach (int side in new[] { 592, 704, 592 })
                {
                    Submit(side);
                    Assert.IsTrue(renderer.LastSubmission.ScanPass);
                    Assert.AreEqual(new Vector2Int(side, side), renderer.FocusedScanSize);
                    Capture();
                    Assert.AreEqual(center, Pixel(0, 0));
                    Assert.AreEqual(flank.g, Pixel(128, -91).g, .005f);
                    Assert.Greater(Pixel(376, 216).r, .94f);
                    Assert.Greater(Pixel(-244, -410).g, .94f);
                    Assert.Greater(Pixel(-376, 216).b, .99f);
                    Assert.IsFalse(source.IsKeywordEnabled("SPLATXR_SCAN_FOCUS"));
                }

                // Both local reaction shapes share the warped raster. Always
                // compare at the same strength against the full-sized layer.
                foreach (bool twist in new[] { false, true })
                {
                    Vector3 hit = Point(0, -70);
                    var pulse = twist ? QuestLocalPulse.Twist(hit, .4f, .8f) : new QuestLocalPulse(hit, .4f, .8f);
                    var tint = QuestSplatColor.Global(Vector3.one, 1);
                    for (int i = 0; i < 50; i++)
                    {
                        Submit(0, tint, pulse);
                        if (renderer.SubmittedPulse(pulse)) break;
                        yield return null;
                    }
                    Assert.IsTrue(renderer.SubmittedPulse(pulse));
                    Assert.IsTrue(renderer.LastSubmission.GameColor);
                    Assert.AreEqual(twist, renderer.LastSubmission.GameTwist);
                    Assert.Greater(renderer.LastSubmission.GameMotionGain, 0f);
                    Capture();
                    var sample = Pixel(4, 4);
                    Assert.Greater(sample.g, .004f);
                    Submit(592, tint, pulse);
                    Assert.AreEqual(new Vector2Int(592, 592), renderer.FocusedScanSize);
                    Capture();
                    Assert.AreEqual(sample.r, Pixel(4, 4).r, .005f);
                    Assert.AreEqual(sample.b, Pixel(4, 4).b, .005f);
                    Assert.IsTrue(renderer.LastSubmission.GameColor);
                    Assert.AreEqual(twist, renderer.LastSubmission.GameTwist);
                    Assert.Greater(renderer.LastSubmission.GameMotionGain, 0f);

                    // Even under motion a narrow wave follows the undeformed scan.
                    var wave = QuestLightWave.Shell(Point(0, 0), 0, .003f, Vector3.up, 1);
                    var lit = tint.WithWave(wave);
                    Submit(704, lit, pulse);
                    Assert.IsTrue(renderer.LastSubmission.GameWave);
                    Assert.AreEqual(twist, renderer.LastSubmission.GameTwist);
                    Assert.AreEqual(new Vector2Int(704, 704), renderer.FocusedScanSize);
                    Capture();
                    var peak = Pixel(4, 4);
                    Assert.Greater(peak.g, sample.g + .003f);
                    Assert.AreEqual(peak.b, sample.b, .12f);
                    Submit(0, lit, pulse);
                    Capture();
                    Assert.AreEqual(peak.g, Pixel(4, 4).g, .005f);

                    var armed = twist ? QuestLocalPulse.Twist(hit, .4f, 0f) : new QuestLocalPulse(hit, .4f, 0f);
                    Submit(592, tint, armed);
                    Assert.IsTrue(renderer.SubmittedPulse(armed));
                    Assert.AreEqual(0f, renderer.LastSubmission.GameMotionGain);
                    Assert.IsFalse(renderer.LastSubmission.GameTwist);
                    Assert.IsTrue(renderer.LastSubmission.GameColor);
                    Submit(592);
                    Assert.IsFalse(renderer.LastSubmission.GameColor);
                    Assert.AreEqual(0f, renderer.LastSubmission.GameMotionGain);
                    Assert.IsFalse(renderer.LastSubmission.GameTwist);
                }

                // End the isolated mode before the first opaque object.
                block = GameObject.CreatePrimitive(PrimitiveType.Cube);
                block.transform.position = Vector3.forward;
                block.transform.localScale = Vector3.one * .25f;
                ink = new Material(Shader.Find("Unlit/Color")) { color = Color.green };
                block.GetComponent<MeshRenderer>().sharedMaterial = ink;
                foreach (int side in new[] { 0, -1, 128, 4096 })
                {
                    Submit(side);
                    Assert.AreEqual(Vector2Int.zero, renderer.FocusedScanSize);
                    Assert.IsTrue(renderer.LastSubmission.ScanPass);
                    Capture();
                    Assert.Greater(Pixel(0, 0).g, .98f);
                }
                block.SetActive(false);
                Submit(592);
                Assert.AreEqual(new Vector2Int(592, 592), renderer.FocusedScanSize);
                yield return null;
                Assert.AreEqual(Vector2Int.zero, renderer.FocusedScanSize, "No draw this frame");
                Submit(592);
                Assert.AreEqual(new Vector2Int(592, 592), renderer.FocusedScanSize);
                Submit(0);
                Capture();
                Assert.AreEqual(Vector2Int.zero, renderer.FocusedScanSize);
                Assert.AreEqual(center, Pixel(0, 0));
                yield return null;
                Capture();
                Assert.AreEqual(0, camera.GetCommandBuffers(CameraEvent.BeforeForwardAlpha).Length);
                Assert.Greater(Pixel(0, 0).b, .99f);
            }
            finally
            {
                renderer.Dispose();
                if (block) Object.Destroy(block);
                if (ink) Object.Destroy(ink);
                camera.targetTexture = null;
                Object.Destroy(camera.gameObject);
                Object.Destroy(scan);
                Object.Destroy(target);
                Object.Destroy(read);
                Object.Destroy(source);
            }
        }

        [UnityTest]
        public IEnumerator FocusScanKeepsLargeCrossingEllipsesInTheCentralRegion() => CheckCrossing(false);

        [UnityTest]
        public IEnumerator FocusScanKeepsMediumCrossingEllipsesInTheCentralRegion() => CheckCrossing(true);

        static IEnumerator CheckCrossing(bool medium)
        {
            if (!QuestSplatRenderer.IsSupported || GraphicsSettings.currentRenderPipeline ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null ||
                QualitySettings.activeColorSpace != ColorSpace.Linear ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) ||
                !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
                Assert.Ignore("Requires a linear forward target and readback.");
            const int w = 1042, h = 1092;
            var camera = new GameObject("Isolated scan check").AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.blue;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = camera.allowHDR = false;
            camera.fieldOfView = 70;
            camera.aspect = w / (float)h;
            var target = new RenderTexture(w, h, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            camera.targetTexture = target;
            var read = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true);
            var scan = new GameObject("Scan");
            var shader = Shader.Find("SplatXR/SplatShader");
            var source = new Material(shader);
            var composite = Shader.Find("Hidden/SplatXR/QuestScanComposite");
            var renderer = new QuestSplatRenderer(source, 4, true, null, long.MaxValue);
            try
            {
                const float z = 2f;
                Vector3 Point(float x, float y) => new Vector3(
                    (x + .5f) * z * 2f / (camera.projectionMatrix.m00 * w),
                    (y + .5f) * z * 2f / (camera.projectionMatrix.m11 * h), z);
                // The raw input constructor reflects X. Game targets below
                // already use the displayed local coordinate system.
                Vector3 Raw(float x, float y) => Vector3.Scale(Point(x, y), new Vector3(-1, 1, 1));
                // Large tilted splats on either side of the change in density.
                // Their centers are outside the central area but their footprints
                // cover many pixels inside it. Check both axes and both signs.
                var wide = medium ? new Vector3(.00336f, 0, 0) : new Vector3(.016f, .003f, 0);
                var thin = medium ? new Vector3(.0005f, 0, .000001f) : new Vector3(.002f, 0, .0001f);
                var tall = new Vector3(thin.x, -wide.y, 0);
                var shortAxis = new Vector3(wide.x, 0, thin.z);
                var points = medium
                    ? new[] { Raw(192, 0), Raw(-192, 0), Raw(0, 192), Raw(0, -192) }
                    : new[] { Raw(194, 45), Raw(-194, -45), Raw(-45, 196), Raw(45, -196) };
                Assert.IsTrue(renderer.Prepare(default,
                    points,
                    new[] { Vector3.right, Vector3.up, Vector3.right, Vector3.up },
                    new[] { 1f, 1f, 1f, 1f }, new[] { wide, wide, tall, tall },
                    new[] { thin, thin, shortAxis, shortAxis }, 0));
                void Submit(int side)
                {
                    renderer.Render(camera, source, scan.transform, 0, 0, false, default, default, default, 0, 0,
                        trimEdges: true, correctSplatShape: true, scanComposite: composite,
                        isolatedScanSide: side);
                }
                void Capture()
                {
                    camera.Render();
                    var old = RenderTexture.active;
                    try
                    {
                        RenderTexture.active = target;
                        read.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                    }
                    finally { RenderTexture.active = old; }
                }
                for (int wait = 0; wait < 90; ++wait)
                {
                    Submit(0);
                    if (renderer.SubmittedCount == 4) break;
                    yield return null;
                }
                Assert.AreEqual(4, renderer.SubmittedCount);
                Assert.IsTrue(renderer.LastSubmission.ScanPass);
                Capture();
                var expected = read.GetPixels(w / 2 - 160, h / 2 - 160, 320, 320);
                foreach (int side in new[] { 592, 704 })
                {
                    Submit(side);
                    Assert.AreEqual(new Vector2Int(side, side), renderer.FocusedScanSize);
                    Capture();
                    var actual = read.GetPixels(w / 2 - 160, h / 2 - 160, 320, 320);
                    float peak = 0;
                    int covered = 0;
                    for (int i = 0; i < expected.Length; ++i)
                    {
                        if (expected[i].b < .9f) ++covered;
                        peak = Mathf.Max(peak, Mathf.Abs(actual[i].b - expected[i].b));
                    }
                    Assert.Greater(covered, medium ? 500 : 3000);
                    if (medium)
                        Assert.That(expected[160 * 320 + 318].b, Is.InRange(.63f, .72f));
                    Assert.Less(peak, .015f, "Central transmission, side " + side);
                }
            }
            finally
            {
                renderer.Dispose();
                camera.targetTexture = null;
                Object.Destroy(camera.gameObject);
                Object.Destroy(scan);
                Object.Destroy(target);
                Object.Destroy(read);
                Object.Destroy(source);
            }
        }

        [UnityTest]
        public IEnumerator FocusScanDecodesTheColorOfAFractionalCoverageSample()
        {
            if (!QuestSplatRenderer.IsSupported || GraphicsSettings.currentRenderPipeline ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null ||
                QualitySettings.activeColorSpace != ColorSpace.Linear ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) ||
                !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAHalf) ||
                !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
                Assert.Ignore("Requires linear half-float filtering and readback.");
            const int w = 1042, h = 1092, side = 592;
            var target = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var layer = new Texture2D(side, side, TextureFormat.RGBAHalf, false, true);
            var read = new Texture2D(3, 1, TextureFormat.RGBAFloat, false, true);
            var composite = new Material(Shader.Find("Hidden/SplatXR/QuestScanComposite"));
            var cb = new CommandBuffer();
            var old = RenderTexture.active;
            try
            {
                // A vertical, fully red line on transparent black. The sampled
                // offset 210.5 lands halfway between texels 483 and 484.
                var pixels = new Color[side * side];
                for (int y = 0; y < side; ++y)
                    pixels[y * side + 483] = new Color(1f / 255, 0, 0, 1f / 255);
                layer.SetPixels(pixels);
                layer.Apply(false);
                layer.filterMode = FilterMode.Bilinear;
                composite.EnableKeyword("SPLATXR_SCAN_FOCUS");
                var block = new MaterialPropertyBlock();
                block.SetTexture("_SplatXRScanLayer", layer);
                block.SetVector("_SplatScanRaster", new Vector4(w, h, side, side));
                target.Create();
                cb.SetRenderTarget(target);
                cb.ClearRenderTarget(false, true, Color.clear);
                cb.DrawProcedural(Matrix4x4.identity, composite, 0, MeshTopology.Triangles, 3, 1, block);
                Graphics.ExecuteCommandBuffer(cb);
                RenderTexture.active = target;
                read.ReadPixels(new Rect(w / 2 + 210, h / 2, 3, 1), 0, 0);
                Color sample = read.GetPixel(0, 0);
                Assert.That(sample.a * 255f, Is.InRange(.47f, .53f));
                Assert.AreEqual(sample.a, sample.r, .00002f);
                Assert.AreEqual(Color.clear, read.GetPixel(2, 0));
            }
            finally
            {
                RenderTexture.active = old;
                cb.Release();
                Object.Destroy(composite);
                Object.Destroy(target);
                Object.Destroy(layer);
                Object.Destroy(read);
            }
            yield return null;
        }

        enum Check { Blend, Mask, Target, Authoring, Portals, Fallback, Color, Wave, WaveMaterials }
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

                    if (check == Check.Wave || check == Check.WaveMaterials)
                    {
                        Vector3 p = Vector3.zero;
                        var shell = QuestLightWave.Shell(p, 2, .125f, Vector3.up, 1);
                        var wave = default(QuestSplatColor).WithWave(shell);
                        int order = renderer.LastSubmission.Order;
                        if (check == Check.WaveMaterials)
                        {
                            foreach (string name in new[] { "SplatEffectPulse", "SplatEffectGrow", "SplatEffectDisintegrate",
                                "SplatEffectDigitalRain", "SplatEffectRadialReveal", "SplatShader" })
                            {
                                yield return null;
                                source.shader = renderer.SplatShader = Shader.Find("SplatXR/" + name);
                                Submit(null, wave);
                                var green = Pixel();
                                Assert.IsTrue(renderer.LastSubmission.GameWave, name);
                                Assert.Greater(green.g, .12f, name);
                                Assert.AreEqual(baseline.a, green.a, .001f, name);
                                yield return null;
                                Submit(null);
                                Assert.IsFalse(renderer.LastSubmission.GameWave);
                                Assert.Less(Pixel().g, .005f, name);
                            }
                            yield break;
                        }
                        yield return null;
                        Submit(composite, wave);
                        var front = Pixel();
                        Assert.AreEqual(packed, renderer.LastSubmission.GameColor);
                        Assert.AreEqual(packed, renderer.LastSubmission.GameWave);
                        Assert.AreEqual(packed, renderer.LastSubmission.ScanPass);
                        Assert.AreEqual(result.a, front.a, .001f);
                        if (!packed)
                        {
                            Assert.AreEqual(result, front);
                            yield break;
                        }
                        // The front red splat lights up. The back blue one must stay intact.
                        Assert.Greater(front.g, .06f);
                        Assert.Less(front.r, result.r - .02f);
                        Assert.AreEqual(result.b, front.b, .001f);
                        yield return null;
                        Submit(composite, wave.WithWave(QuestLightWave.Ring(p, 2, .125f, .3f, Vector3.up, 1)));
                        Assert.AreEqual(front, Pixel());
                        yield return null;
                        Submit(composite, wave.WithWave(QuestLightWave.Ring(Vector3.up, 2, .125f, .3f, Vector3.up, 1)));
                        Assert.AreEqual(result, Pixel(), "vertical limit");
                        yield return null;
                        Submit(composite, wave.WithWave(QuestLightWave.Band(Vector3.forward * 3, Vector3.back, .25f, Vector3.up, 1)));
                        var back = Pixel();
                        Assert.Greater(back.g, .05f);
                        Assert.Less(back.b, result.b - .02f);
                        Assert.AreEqual(result.r, back.r, .001f);
                        yield return null;
                        var tint = QuestSplatColor.Global(Vector3.one, .75f);
                        Submit(composite, tint.WithWave(shell));
                        var combined = Pixel();
                        yield return null;
                        Submit(composite, tint);
                        Assert.IsFalse(renderer.LastSubmission.GameWave);
                        Assert.IsTrue(renderer.LastSubmission.GameColor);
                        Assert.Greater(combined.g, Pixel().g + .025f);
                        yield return null;
                        Submit(composite);
                        Assert.AreEqual(result, Pixel());
                        Assert.AreEqual(order, renderer.LastSubmission.Order);
                        Assert.IsFalse(renderer.LastSubmission.GameColor);
                        yield break;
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
