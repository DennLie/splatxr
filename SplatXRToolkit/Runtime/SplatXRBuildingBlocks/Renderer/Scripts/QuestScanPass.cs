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
    internal sealed class QuestScanPass : IDisposable
    {
        private const CameraEvent Stage = CameraEvent.BeforeForwardAlpha;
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
        internal bool PreparedFlight { get; private set; }
        private CommandBuffer commands;
        private Material composite;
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
        private static bool Neutral(Material material) =>
            material.GetColor(Tint) == Color.white && material.GetFloat(Brightness) == 1f &&
            material.GetFloat(Contrast) == 1f && material.GetFloat(Saturation) == 1f &&
            material.GetFloat(Temperature) == 0f && material.GetFloat(Cdl) <= .5f;

        public bool Queue(Camera camera, Shader shader, int layer, Mesh mesh, Material material,
            MaterialPropertyBlock properties, int instances, int isolatedScanSide = 0, QuestFieldFragments pieces = null,
            MaterialPropertyBlock warmup = null)
        {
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

            commands ??= new CommandBuffer { name = "SplatXR scan colors" };
            commands.Clear();
            int slice = camera.stereoEnabled ? RenderTargetIdentifier.AllDepthSlices : 0;
            var target = new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget, 0, CubemapFace.Unknown, slice);
            var scan = new RenderTargetIdentifier(LayerId, 0, CubemapFace.Unknown, slice);
            var raster = FocusRaster(desc.width, desc.height, isolatedScanSide);
            bool isolated = raster.z > 0 &&
                shader.keywordSpace.FindKeyword(FocusKeyword).isValid &&
                material.shader.keywordSpace.FindKeyword(FocusKeyword).isValid &&
                SystemInfo.IsFormatSupported(GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormatUsage.Linear);
            var layerDesc = desc;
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
            var flight = warmup ?? properties;
            bool prepared = pieces != null && pieces.PrepareFlight(commands, flight);
            // Never route an idle request through the visible vertex fallback.
            if (warmup != null && !prepared) pieces = null;
            commands.GetTemporaryRT(LayerId, layerDesc, isolated ? FilterMode.Bilinear : FilterMode.Point);
            if (isolated) commands.SetRenderTarget(scan);
            else commands.SetRenderTarget(scan, target);
            commands.ClearRenderTarget(false, true, Color.clear);
            properties.SetFloat(EncodedId, 1f);
            try
            {
                commands.DrawMeshInstancedProcedural(mesh, 0, material, 0, instances, properties);
            }
            finally { properties.SetFloat(EncodedId, 0f); }
            commands.SetRenderTarget(target);
            commands.DrawProcedural(Matrix4x4.identity, composite, 0, MeshTopology.Triangles, 3, 1,
                isolated ? joinProperties : null);
            // A late camera target change must discard both draws.
            pieces?.Queue(commands, flight, prepared);
            commands.ReleaseTemporaryRT(LayerId);
            if (attached != camera || camera.commandBufferCount == 0)
            {
                Detach();
                camera.AddCommandBuffer(Stage, commands);
                attached = camera;
                Camera.onPreCull += Expire;
            }
            focusedSize = isolated ? new Vector2Int(layerDesc.width, layerDesc.height) : default;
            QuestFieldFragments.TrackDraw(ref queuedPieces, pieces);
            PreparedFlight = prepared;
            frame = Time.frameCount;
            layerMask = 1 << layer;
            destination = camera.targetTexture;
            width = desc.width;
            height = desc.height;
            return true;
        }

        private void Expire(Camera camera)
        {
            // A command buffer outlives its submission. A camera may be
            // reused by another view between Update and the render callback.
            if (frame != Time.frameCount || !attached ||
                (camera == attached && ((camera.cullingMask & layerMask) == 0 ||
                    !ReferenceEquals(destination, camera.targetTexture) ||
                    !Target(camera, out var desc) || desc.width != width || desc.height != height)))
                Detach();
        }

        public void Detach()
        {
            if (ReferenceEquals(attached, null)) return;
            Camera.onPreCull -= Expire;
            if (attached && attached.commandBufferCount > 0) attached.RemoveCommandBuffer(Stage, commands);
            QuestFieldFragments.TrackDraw(ref queuedPieces, null);
            attached = null;
            PreparedFlight = false;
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
