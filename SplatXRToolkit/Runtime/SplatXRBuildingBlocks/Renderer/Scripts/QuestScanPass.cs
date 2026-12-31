using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.XR;
using Object = UnityEngine.Object;
#if !UNITY_6000_0_OR_NEWER
using GraphicsFormatUsage = UnityEngine.Experimental.Rendering.FormatUsage;
#endif

namespace SplatXR
{
    // One foreground scan, composed before the camera's transparent objects.
    // The camera keeps its linear scene and its depth buffer. The scan alone
    // uses display-encoded RGB for alpha blending, like the source viewer.
    internal sealed partial class QuestScanPass : IDisposable
    {
        private const CameraEvent Stage = QuestCameraBuffers.Stage;
        private int attachedCount;
        private bool dormantFlight;

        // Only used while loading. An unrelated buffer can replace this one
        // without changing commandBufferCount. Recheck the stage and label.
        internal bool HasAttachedWarmup(Camera view, bool flight)
        {
            if (!view || view != attached || frame != Time.frameCount ||
                (flight ? !dormantFlight : !Warmup.InFrame(frame))) return false;
            attachedCount = 0;
            return QuestCameraBuffers.Contains(view, commands, ref attachedCount);
        }

        private const string CompositeName = "Hidden/SplatXR/QuestScanComposite";
        private static readonly int LayerId = Shader.PropertyToID("_SplatXRScanLayer");
        private static readonly int EncodedId = Shader.PropertyToID("_SplatEncodedScan");
        private static readonly int Tint = Shader.PropertyToID("_ColorTint");
        private static readonly int Brightness = Shader.PropertyToID("_Brightness");
        private static readonly int Contrast = Shader.PropertyToID("_Contrast");
        private static readonly int Saturation = Shader.PropertyToID("_Saturation");
        private static readonly int Temperature = Shader.PropertyToID("_Temperature");
        private static readonly int Cdl = Shader.PropertyToID("_ASC_CDL_Enable");

        private Camera attached;
        private QuestFieldFragments queuedPieces;
        // A portal can replace the lens after Update. Retain the inputs for
        // this frame only, so the vertex fallback can be queued in PreCull.
        private (int layer, Mesh mesh, Material material, MaterialPropertyBlock properties,
            int instances, int side, MaterialPropertyBlock flight, bool warmup) fallback;
        internal bool PreparedFlight { get; private set; }
        internal bool PreparedProjection { get; private set; }
        private static readonly int WingDepthId = Shader.PropertyToID("_SxrWingOwnDepth");
        internal static readonly int EnvelopeId = Shader.PropertyToID("_SxrWingEnvelope");
        internal static bool SupportsEnvelope =>
            SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm, GraphicsFormatUsage.Render) &&
            SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm, GraphicsFormatUsage.Blend) &&
            SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm, GraphicsFormatUsage.Sample) &&
            SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm, GraphicsFormatUsage.Linear);
        private int wingCount;
        internal int SubmittedWingCount => frame == Time.frameCount && attached ? wingCount : 0;
        private int brushCount;
        internal int SubmittedBrushCount => frame == Time.frameCount && attached ? brushCount : 0;
        internal QuestScanWarmup Warmup { get; private set; }
        private CommandBuffer commands;
        private Material composite;
        private Material taggedDraw;
        private QuestScanProjection taggedWriter;
        private int frame;
        private int layerMask;
        private RenderTexture destination;
        private int width, height;

        private const string FocusKeyword = "SPLATXR_SCAN_FOCUS";
        private static readonly int RasterId = Shader.PropertyToID("_SplatScanRaster");
        private MaterialPropertyBlock joinProperties;
        private Vector2Int focusedSize;
        internal Vector2Int FocusedSize => frame == Time.frameCount && attached ? focusedSize : default;

        internal static Vector4 FocusRaster(int width, int height, int requested)
        {
            // Reserve a 320 pixel core and a 32 pixel transition on each
            // side. Matching the parity keeps pixel centers exactly aligned.
            if (requested < 384 || requested >= width || requested >= height) return default;
            int x = requested - ((width ^ requested) & 1);
            int y = requested - ((height ^ requested) & 1);
            if (x < 384 || y < 384) return default;
            return new Vector4(width, height, x, y);
        }

        private static bool Target(Camera camera, out RenderTextureDescriptor desc)
        {
            desc = default;
            if (GraphicsSettings.currentRenderPipeline || QualitySettings.activeColorSpace != ColorSpace.Linear ||
                camera.orthographic || camera.allowDynamicResolution || camera.rect != new Rect(0, 0, 1, 1) ||
                (!camera.stereoEnabled && camera.cameraType != CameraType.Game) ||
                camera.actualRenderingPath != RenderingPath.Forward) return false;

            if (camera.stereoEnabled)
            {
                if (camera.targetTexture || camera.stereoTargetEye != StereoTargetEyeMask.Both ||
                    XRSettings.renderViewportScale != 1f) return false;
                desc = XRSettings.eyeTextureDesc;
                if (desc.dimension != TextureDimension.Tex2DArray || desc.volumeDepth != 2) return false;
            }
            else if (camera.targetTexture)
            {
                desc = camera.targetTexture.descriptor;
                if (desc.dimension != TextureDimension.Tex2D || desc.volumeDepth != 1 ||
                    desc.depthBufferBits == 0) return false;
            }
            else return false;

            if (desc.msaaSamples != 1 || desc.width < 1 || desc.height < 1 ||
                desc.memoryless != RenderTextureMemoryless.None || desc.useDynamicScale) return false;
            desc.depthStencilFormat = GraphicsFormat.None;
            desc.graphicsFormat = GraphicsFormat.R8G8B8A8_UNorm;
            desc.enableRandomWrite = false;
            desc.bindMS = false;
            desc.useMipMap = false;
            desc.autoGenerateMips = false;
            desc.mipCount = 1;
            return true;
        }

        // Keep authored color operations on the original linear path.
        internal static bool Neutral(Material material) =>
            material.GetColor(Tint) == Color.white && material.GetFloat(Brightness) == 1f &&
            material.GetFloat(Contrast) == 1f && material.GetFloat(Saturation) == 1f &&
            material.GetFloat(Temperature) == 0f && material.GetFloat(Cdl) <= .5f;

        public bool Queue(Camera camera, Shader shader, int layer, Mesh mesh, Material material,
            MaterialPropertyBlock properties, int instances, QuestScanProbe probe,
            int isolatedScanSide = 0, QuestFieldFragments pieces = null,
            MaterialPropertyBlock flight = null, bool warmup = false, QuestScanProjection projection = null,
            GraphicsBuffer order = null, int fieldFamily = -1, QuestScanGroup group = null,
            QuestBrushLayer brush = null, QuestSplatField brushField = default, bool tagged = false)
        {
            if (tagged && (group != null || !QuestScanProjection.HasTaggedLayout(shader) ||
                           !QuestScanProjection.CanReadTags(material))) return false;
            if ((camera.cullingMask & (1 << layer)) == 0 || !Neutral(material) ||
                !Target(camera, out var desc)) return false;

            if (!composite || composite.shader != shader)
            {
                if (shader.name != CompositeName || !shader.isSupported ||
                    !SystemInfo.IsFormatSupported(GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormatUsage.Blend) ||
                    !SystemInfo.IsFormatSupported(GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormatUsage.Sample)) return false;
                if (!composite)
                    composite = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                else composite.shader = shader;
            }

            commands ??= QuestCameraBuffers.Create("SplatXR scan colors");
            commands.Clear();
            int slice = camera.stereoEnabled ? RenderTargetIdentifier.AllDepthSlices : 0;
            var target = new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget, 0, CubemapFace.Unknown, slice);
            var scan = new RenderTargetIdentifier(LayerId, 0, CubemapFace.Unknown, slice);
            var raster = FocusRaster(desc.width, desc.height, isolatedScanSide);
            bool isolated = raster.z > 0 &&
                shader.keywordSpace.FindKeyword(FocusKeyword).isValid &&
                material.shader.keywordSpace.FindKeyword(FocusKeyword).isValid &&
                SystemInfo.IsFormatSupported(GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormatUsage.Linear);
            if (group != null && !isolated) return false;
            var wings = isolated && group == null && brush != null ? brush.Wings : null;
            bool ready = wings != null && brushField.SurfaceOpacity > 0f && wings.VisibleLimit > 0 &&
                QuestScanProjection.Compatible(camera) &&
                SystemInfo.IsFormatSupported(GraphicsFormat.D16_UNorm, GraphicsFormatUsage.Render);
            // Use one complete route per frame. Keep the existing isolated
            // route for old materials and callers that did not opt in.
            bool directWings = ready && wings.WantsFullResolution;
            bool surface = ready && !directWings;
            bool soft = ready && wings.WantsSoftOcclusion && SupportsEnvelope;
            bool privateDepth = directWings && !soft;
            bool layerDepth = surface && !soft;
            var layerDesc = desc;
            if (layerDepth) layerDesc.depthStencilFormat = GraphicsFormat.D16_UNorm;
            if (isolated)
            {
                // Only an explicitly isolated scan can forgo camera depth.
                // Keep the destination descriptor intact for Expire().
                layerDesc.width = (int)raster.z;
                layerDesc.height = (int)raster.w;
                material.EnableKeyword(FocusKeyword);
                composite.EnableKeyword(FocusKeyword);
                properties.SetVector(RasterId, raster);
                joinProperties ??= new MaterialPropertyBlock();
                joinProperties.SetVector(RasterId, raster);
            }
            else
            {
                material.DisableKeyword(FocusKeyword);
                composite.DisableKeyword(FocusKeyword);
            }
            // The flight has no dependency on the eye matrices or the scan
            // color target. Finish it once before either eye starts drawing.
            bool prepared = pieces != null && pieces.PrepareFlight(commands, flight);
            // Never route an idle request through the visible vertex fallback.
            if (warmup && !prepared) pieces = null;
            bool projected = isolated && projection != null && (group == null
                ? projection.Record(commands, camera, desc, material, properties, order, fieldFamily, tagged)
                : group.Record(commands, camera, desc, raster));
            if (group != null && !projected)
            {
                commands.Clear();
                return false;
            }
            // Project the same bounded anchors in the coordinate system of
            // the eventual surface. Neither the camera depth nor the RGB scan
            // is used as scratch space. XR keeps a separate slice per eye.
            var wingRaster = directWings
                ? new Vector4(desc.width, desc.height, desc.width, desc.height) : raster;
            var wingPass = soft ? QuestWingLayer.CoverPass.Translucent : QuestWingLayer.CoverPass.Solid;
            if (soft)
            {
                var envelope = desc;
                envelope.width = envelope.height = QuestWingLayer.EnvelopeSide;
                envelope.graphicsFormat = GraphicsFormat.R8_UNorm;
                commands.GetTemporaryRT(EnvelopeId, envelope, FilterMode.Bilinear);
                var mask = new RenderTargetIdentifier(EnvelopeId, 0, CubemapFace.Unknown, slice);
                commands.SetRenderTarget(mask);
                commands.ClearRenderTarget(false, true, Color.clear);
                if (wings.Record(commands, mesh, material, properties, wingRaster, brushField,
                    QuestWingLayer.CoverPass.Envelope) == 0)
                    surface = directWings = false;
            }
            commands.GetTemporaryRT(LayerId, layerDesc, isolated ? FilterMode.Bilinear : FilterMode.Point);
            if (isolated) commands.SetRenderTarget(scan);
            else commands.SetRenderTarget(scan, target);
            commands.ClearRenderTarget(layerDepth, true, Color.clear);
            properties.SetFloat(EncodedId, 1f);
            try
            {
                commands.DrawMeshInstancedProcedural(mesh, 0, projected ? projection.Draw : material,
                    0, instances, properties);
            }
            finally { properties.SetFloat(EncodedId, 0f); }
            int marks = isolated && group == null && brush != null
                ? brush.Record(commands, camera, mesh, material, properties, raster, brushField) : 0;
            int shapes = surface ? wings.Record(commands, mesh, material, properties,
                wingRaster, brushField, wingPass) : 0;
            if (privateDepth)
            {
                // desc already matches the full XR array or mono target, 1x MSAA.
                // Do not use the downsampled layerDesc or the camera depth.
                var depthDesc = desc;
                depthDesc.graphicsFormat = GraphicsFormat.None;
                depthDesc.depthStencilFormat = GraphicsFormat.D16_UNorm;
                commands.GetTemporaryRT(WingDepthId, depthDesc, FilterMode.Point);
                var ownDepth = new RenderTargetIdentifier(WingDepthId, 0, CubemapFace.Unknown, slice);
                commands.SetRenderTarget(target, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store,
                    ownDepth, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.DontCare);
                // Keep Unity's depth clear convention, including reversed Z.
                commands.ClearRenderTarget(true, false, Color.clear);
            }
            else commands.SetRenderTarget(target);
            commands.DrawProcedural(Matrix4x4.identity, composite, 0, MeshTopology.Triangles, 3, 1,
                isolated ? joinProperties : null);
            if (directWings)
                shapes = wings.Record(commands, mesh, material, properties, wingRaster, brushField, wingPass);
            if (privateDepth)
            {
                commands.SetRenderTarget(target);
                commands.ReleaseTemporaryRT(WingDepthId);
            }
            if (soft) commands.ReleaseTemporaryRT(EnvelopeId);
            // A late camera target change must discard both draws.
            pieces?.Queue(commands, flight, prepared);
            var hidden = probe?.Record(commands, camera, layerDesc, LayerId, scan, target, mesh,
                material, raster, isolated, projection) ?? default;
            commands.ReleaseTemporaryRT(LayerId);
            // Repair an equal-count substitution before submitting a loading probe.
            if (warmup || probe != null) attachedCount = 0;
            if (attached != camera || !QuestCameraBuffers.Contains(camera, commands, ref attachedCount))
            {
                Detach();
                camera.AddCommandBuffer(Stage, commands);
                attached = camera;
                attachedCount = camera.commandBufferCount;
                Camera.onPreCull += Expire;
            }
            focusedSize = isolated ? new Vector2Int(layerDesc.width, layerDesc.height) : default;
            QuestFieldFragments.TrackDraw(ref queuedPieces, pieces);
            PreparedFlight = prepared;
            dormantFlight = warmup && prepared;
            PreparedProjection = projected;
            Warmup = hidden;
            wingCount = shapes;
            brushCount = marks;
            fallback = group == null && (projected || hidden.SharedProjection ||
                hidden.Layer != QuestWarmupLayer.None || marks > 0 || shapes > 0) ?
                (layer, mesh, material, properties, instances, isolatedScanSide,
                flight, warmup) : default;
            taggedDraw = tagged ? material : null;
            taggedWriter = tagged && projected ? projection : null;
            frame = Time.frameCount;
            layerMask = group?.LayerMask ?? (1 << layer);
            destination = camera.targetTexture;
            width = desc.width;
            height = desc.height;
            return true;
        }

        // A late camera change can replace the queued compute projection
        // with a vertex draw. Both readers must still accept this order.
        private bool LayoutCurrent() => ReferenceEquals(taggedDraw, null) ||
            (QuestScanProjection.CanReadTags(taggedDraw) && composite &&
             QuestScanProjection.HasTaggedLayout(composite.shader) &&
             (taggedWriter == null || taggedWriter.TaggedOrderReady));

        private void Expire(Camera camera)
        {
            // A command buffer outlives its submission. A camera may be
            // reused by another view between Update and the render callback.
            if (frame != Time.frameCount || !attached ||
                (camera == attached && (!LayoutCurrent() || (camera.cullingMask & layerMask) != layerMask ||
                    !ReferenceEquals(destination, camera.targetTexture) ||
                    !Target(camera, out var desc) || desc.width != width || desc.height != height)))
                Detach();
            else if (camera == attached && (PreparedProjection || Warmup.SharedProjection ||
                Warmup.Layer != QuestWarmupLayer.None || brushCount > 0 || wingCount > 0) &&
                !QuestScanProjection.Compatible(camera))
            {
                var draw = fallback;
                if (!draw.material || !draw.mesh || !composite ||
                    !Queue(camera, composite.shader, draw.layer, draw.mesh, draw.material, draw.properties,
                        draw.instances, null, draw.side, queuedPieces, draw.flight, draw.warmup,
                        tagged: !ReferenceEquals(taggedDraw, null)))
                    Detach();
            }
        }

        public void Detach()
        {
            if (ReferenceEquals(attached, null)) return;
            Camera.onPreCull -= Expire;
            if (attached && QuestCameraBuffers.Contains(attached, commands, ref attachedCount))
                attached.RemoveCommandBuffer(Stage, commands);
            QuestFieldFragments.TrackDraw(ref queuedPieces, null);
            attached = null;
            PreparedFlight = false;
            dormantFlight = false;
            PreparedProjection = false;
            taggedDraw = null;
            taggedWriter = null;
            brushCount = wingCount = 0;
            Warmup = default;
            fallback = default;
            destination = null;
            focusedSize = default;
        }

        public void Dispose()
        {
            Detach();
            commands?.Release();
            commands = null;
            if (!composite) return;
            if (Application.isPlaying) Object.Destroy(composite);
            else Object.DestroyImmediate(composite);
            composite = null;
        }
    }
}
