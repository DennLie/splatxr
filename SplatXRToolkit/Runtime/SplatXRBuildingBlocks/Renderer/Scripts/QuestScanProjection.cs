using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.XR;
#if !UNITY_6000_0_OR_NEWER
using GraphicsFormatUsage = UnityEngine.Experimental.Rendering.FormatUsage;
#endif

namespace SplatXR
{
    // One scratch buffer for a single scene's isolated scan. The recording
    // captures every parameter, including the input order, before the next
    // frame can replace it. The renderer clears the queue before disposal.
    internal sealed class QuestScanProjection : IDisposable
    {
        private const int Threads = 64;
        private const int RecordBytes = 64;
        private readonly bool supportsPaint, supportsManualSpot;
        private static readonly int ManualSpotId = Shader.PropertyToID("_SplatManualSpot");
        private const GraphicsFormat EyeFormat = GraphicsFormat.R32G32B32A32_SFloat;
        private const string EyeShader = "Hidden/SplatXR/QuestScanEyes";
        private const string PairShader = "Hidden/SplatXR/QuestScanPrepared";
        private static readonly int TargetId = Shader.PropertyToID("_SplatTargetStart");
        private static readonly int EyeId = Shader.PropertyToID("_SplatEyeColumns");
        private static readonly int EyeCountId = Shader.PropertyToID("_SplatProjectionEyes");
        private static readonly int BufferId = Shader.PropertyToID("_SplatProjected");
        private static readonly int OrderId = Shader.PropertyToID("_SplatOrder");
        private static readonly int OrderCountId = Shader.PropertyToID("_SplatOrderCount");
        private static readonly int PageSizeId = Shader.PropertyToID("_SplatPageSize");
        private static readonly int OriginalCountId = Shader.PropertyToID("_SplatOriginalCount");
        private static readonly int RasterId = Shader.PropertyToID("_SplatScanRaster");
        private static readonly int MatrixId = Shader.PropertyToID("_SplatLocalToWorld");
        private static readonly int FilterId = Shader.PropertyToID("_SplatFilterReferenceHeight");
        private static readonly int ScaleId = Shader.PropertyToID("_ScaleFactor");
        private static readonly int TransparencyId = Shader.PropertyToID("_Transparency");
        private static readonly int FieldClipId = Shader.PropertyToID("_SplatFieldClip");
        private static readonly int EncodedId = Shader.PropertyToID("_SplatEncodedScan");
        private static readonly int[] PageIds =
        {
            Shader.PropertyToID("_SplatData"), Shader.PropertyToID("_SplatPage1"), Shader.PropertyToID("_SplatPage2")
        };
        private static readonly int[] Fades =
        {
            Shader.PropertyToID("_SplatProxyFade0"), Shader.PropertyToID("_SplatProxyFade1"),
            Shader.PropertyToID("_SplatProxyFade2"), Shader.PropertyToID("_SplatProxyFade3"),
            Shader.PropertyToID("_SplatProxyFade4")
        };
        private static readonly int[] Field =
        {
            Shader.PropertyToID("_SplatFieldOrigin"), Shader.PropertyToID("_SplatFieldEye"),
            Shader.PropertyToID("_SplatFieldClock"), Shader.PropertyToID("_SplatFieldSignal"),
            Shader.PropertyToID("_SplatFieldCool"), Shader.PropertyToID("_SplatFieldMid"),
            Shader.PropertyToID("_SplatFieldWarm"), Shader.PropertyToID("_SplatFieldShift"),
            Shader.PropertyToID("_SplatQuietZone"), Shader.PropertyToID("_SplatWingRoot"),
            Shader.PropertyToID("_SplatMotionGrid")
        };

        private readonly GraphicsBuffer[] pages;
        private readonly ComputeShader project;
        private readonly int[] kernels;
        private readonly int capacity;
        private Material capture;
        private ComputeBuffer buffer;
        internal Material Draw { get; private set; }
        internal bool Enabled { get; set; }

        internal static QuestScanProjection Create(Shader eyes, ComputeShader projection, Shader projected,
            GraphicsBuffer[] pages, int maxEntries)
        {
            var backend = SystemInfo.graphicsDeviceType;
            if (maxEntries <= 0 || maxEntries > Threads * 65535 ||
                (backend != GraphicsDeviceType.Vulkan && backend != GraphicsDeviceType.Direct3D11) ||
                !eyes || !projected || !projection || eyes.name != EyeShader || projected.name != PairShader ||
                !eyes.isSupported || !projected.isSupported || !SystemInfo.supportsComputeShaders ||
                SystemInfo.graphicsShaderLevel < 45 || !SystemInfo.supports2DArrayTextures ||
                SystemInfo.maxGraphicsBufferSize < (long)maxEntries * RecordBytes ||
                SystemInfo.maxComputeBufferInputsVertex < 1 ||
                SystemInfo.maxComputeBufferInputsCompute < (pages.Length == 1 ? 3 : 5) ||
                !SystemInfo.IsFormatSupported(EyeFormat, GraphicsFormatUsage.Render) ||
                !SystemInfo.IsFormatSupported(EyeFormat, GraphicsFormatUsage.Sample)) return null;

            int[] kernels = FindKernels(projection, pages);
            if (kernels == null) return null;
            var result = new QuestScanProjection(projection, kernels, pages, maxEntries);
            try
            {
                result.capture = new Material(eyes) { hideFlags = HideFlags.HideAndDontSave };
                result.Draw = new Material(projected) { hideFlags = HideFlags.HideAndDontSave, enableInstancing = true };
                // Old assets have the same stride but a different interpretation of
                // the last two words. Require a matching writer and reader.
                if (result.Draw.GetTag("SplatXRProjectionLayout", false) != "3") return null;
                result.buffer = new ComputeBuffer(maxEntries * 4, 16, ComputeBufferType.Structured);
                if (!result.buffer.IsValid()) return null;
                result.Draw.SetBuffer(BufferId, result.buffer);
                result.Enabled = true;
                return result;
            }
            catch (Exception e) when (e is UnityException || e is NotSupportedException || e is OutOfMemoryException)
            {
                Debug.LogWarning("SplatXR using vertex projection. " + e.Message);
                return null;
            }
            finally
            {
                if (!result.Enabled) result.Dispose();
            }
        }

        private QuestScanProjection(ComputeShader project, int[] kernels, GraphicsBuffer[] pages, int capacity)
        {
            this.project = project;
            supportsPaint = project.HasKernel("SplatXRPaintV1Studio");
            supportsManualSpot = project.HasKernel("SplatXRManualSpotV1");
            this.kernels = kernels;
            this.pages = pages;
            this.capacity = capacity;
        }

        // Reuse the same shader assets and page layout, never the live
        // projection buffer, materials or user selection. One 64-byte record.
        internal QuestScanProjection CreateProbe(GraphicsBuffer[] samples) =>
            capture && Draw && project && samples.Length == pages.Length
                ? Create(capture.shader, project, Draw.shader, samples, 1) : null;

        // The shared scan clips one center and then emits the same z/w for the
        // four corners. This is equivalent only if horizontal and vertical
        // offsets cannot change either depth or w. Eye rotations and asymmetric
        // lens offsets (m02, m12) remain independent.
        private static bool FixedDepth(Matrix4x4 projection) =>
            projection.m20 == 0f && projection.m21 == 0f &&
            projection.m30 == 0f && projection.m31 == 0f &&
            projection.m11 > 0f && projection.m32 < 0f && projection.m33 == 0f;

        internal static bool Compatible(Camera camera) => camera.stereoEnabled
            ? (XRSettings.stereoRenderingMode == XRSettings.StereoRenderingMode.SinglePassInstanced ||
               XRSettings.stereoRenderingMode == XRSettings.StereoRenderingMode.SinglePassMultiview) &&
                FixedDepth(camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left)) &&
                FixedDepth(camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Right))
            : FixedDepth(camera.projectionMatrix);

        private static int[] FindKernels(ComputeShader projection, GraphicsBuffer[] pages)
        {
            var families = QuestSplatField.Families;
            int[] kernels = new int[1 + families.Length];
            for (int i = 0; i < kernels.Length; ++i)
            {
                string group = i == 0 ? "Base" : families[i - 1];
                string name = "SplatXRProjectV3" + group + (pages.Length == 1 ? "" : "Paged");
                if (!projection.HasKernel(name)) return null;
                int kernel = projection.FindKernel(name);
                if (kernel < 0 || !projection.IsSupported(kernel)) return null;
                projection.GetKernelThreadGroupSizes(kernel, out uint x, out uint y, out uint z);
                if (x != Threads || y != 1 || z != 1) return null;
                kernels[i] = kernel;
            }
            return kernels;
        }

        // Only participating readers of the signed order format opt in.
        // Old compute assets still support the ordinary unsigned index path.
        internal static bool HasTaggedLayout(Shader shader) =>
            shader && shader.isSupported && shader.FindPropertyIndex("_SplatTaggedOrderV1") >= 0;

        internal static bool HasTaggedLayout(ComputeShader shader) =>
            shader && shader.HasKernel("SplatXRTaggedOrderV1") && shader.HasKernel("SplatXRGroupLayoutV1");

        internal static bool CanReadTags(Material draw) =>
            draw && HasTaggedLayout(draw.shader) && draw.IsKeywordEnabled("SPLATXR_BUFFERED") &&
            draw.IsKeywordEnabled("SPLATXR_PACKED") && draw.IsKeywordEnabled("SPLATXR_DENSE_PROXIES") &&
            draw.IsKeywordEnabled("SPLATXR_TRIM");

        internal bool TaggedOrderReady => capture && Draw && HasTaggedLayout(capture.shader) &&
            HasTaggedLayout(Draw.shader) && HasTaggedLayout(project);

        internal bool CanGroup(int entries) => Enabled && capacity >= entries && project && capture && Draw &&
            buffer != null && buffer.IsValid() && project.HasKernel("SplatXRGroupLayoutV1");

        internal int[] GroupKernels(GraphicsBuffer[] source)
        {
            if (source.Length == pages.Length) return kernels;
            if (SystemInfo.maxComputeBufferInputsCompute < (source.Length == 1 ? 3 : 5)) return null;
            return FindKernels(project, source);
        }

        internal bool UploadTargets(QuestScanOrder.Four[] rows, int count, int maxTotal)
        {
            int n = (count + 3) / 4;
            if (count < 1 || count > maxTotal || rows.Length < n || buffer == null ||
                !buffer.IsValid() || 4 * maxTotal + n > buffer.count) return false;
            buffer.SetData(rows, 0, 4 * maxTotal, n);
            return true;
        }

        internal bool Record(CommandBuffer commands, Camera camera, RenderTextureDescriptor desc, Material material,
            MaterialPropertyBlock properties, GraphicsBuffer order, int fieldFamily, bool tagged = false)
        {
            if (tagged && (!TaggedOrderReady || !CanReadTags(material))) return false;
            return Dispatch(commands, camera, material, properties, order, fieldFamily, pages, kernels, 0, desc);
        }

        internal void BeginEyes(CommandBuffer commands, Camera camera, RenderTextureDescriptor desc)
        {
            bool stereo = camera.stereoEnabled;
            // Capture the active matrices in the same camera command stream.
            // A thumbnail/test view writes slice zero of the same array layout.
            desc.width = 9;
            desc.height = 1;
            desc.dimension = TextureDimension.Tex2DArray;
            desc.volumeDepth = 2;
            desc.graphicsFormat = EyeFormat;
            commands.GetTemporaryRT(EyeId, desc, FilterMode.Point);
            commands.SetRenderTarget(new RenderTargetIdentifier(EyeId, 0, CubemapFace.Unknown,
                stereo ? RenderTargetIdentifier.AllDepthSlices : 0));
            commands.DrawProcedural(Matrix4x4.identity, capture, 0, MeshTopology.Triangles, 54, 1);
            commands.SetRenderTarget(new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget, 0,
                CubemapFace.Unknown, stereo ? RenderTargetIdentifier.AllDepthSlices : 0));
        }

        internal void EndEyes(CommandBuffer commands) => commands.ReleaseTemporaryRT(EyeId);

        internal bool Dispatch(CommandBuffer commands, Camera camera, Material material,
            MaterialPropertyBlock properties, GraphicsBuffer order, int fieldFamily,
            GraphicsBuffer[] pages, int[] kernels, int targetStart, RenderTextureDescriptor desc = default,
            Vector4 manualSpot = default)
        {
            if (!Enabled || !capture || !Draw || !project || buffer == null || !buffer.IsValid() ||
                order == null || !order.IsValid() || fieldFamily < -1 || fieldFamily >= kernels.Length - 1) return false;
            int count = properties.GetInteger(OrderCountId);
            if (count < 1 || count > capacity || count > order.count) return false;
            int paintOffset = properties.GetInteger(QuestPaintLayer.OffsetId);
            if (paintOffset != 0 && (!supportsPaint || paintOffset != count || count > order.count / 3)) return false;
            bool stereo = camera.stereoEnabled;
            for (int i = 0; i < pages.Length; ++i)
                if (pages[i] == null || !pages[i].IsValid()) return false;
            int kernel = kernels[fieldFamily + 1];

            if (targetStart != 0) commands.SetComputeIntParam(project, TargetId, targetStart);
            else
            {
                if (!Compatible(camera)) return false;
                BeginEyes(commands, camera, desc);
            }
            commands.SetComputeTextureParam(project, kernel, EyeId, new RenderTargetIdentifier(EyeId));
            commands.SetComputeIntParam(project, EyeCountId, stereo ? 2 : 1);
            commands.SetComputeBufferParam(project, kernel, BufferId, buffer);
            commands.SetComputeBufferParam(project, kernel, OrderId, order);
            commands.SetComputeIntParam(project, OrderCountId, count);
            if (supportsPaint) commands.SetComputeIntParam(project, QuestPaintLayer.OffsetId, paintOffset);
            commands.SetComputeIntParam(project, OriginalCountId, properties.GetInteger(OriginalCountId));
            commands.SetComputeBufferParam(project, kernel, PageIds[0], pages[0]);
            if (pages.Length > 1)
            {
                commands.SetComputeIntParam(project, PageSizeId, properties.GetInteger(PageSizeId));
                commands.SetComputeBufferParam(project, kernel, PageIds[1], pages[1]);
                commands.SetComputeBufferParam(project, kernel, PageIds[2], pages.Length == 3 ? pages[2] : pages[0]);
            }
            commands.SetComputeVectorParam(project, RasterId, properties.GetVector(RasterId));
            commands.SetComputeMatrixParam(project, MatrixId, properties.GetMatrix(MatrixId));
            commands.SetComputeFloatParam(project, FilterId, properties.GetFloat(FilterId));
            commands.SetComputeFloatParam(project, ScaleId, material.GetFloat(ScaleId));
            commands.SetComputeFloatParam(project, TransparencyId, material.GetFloat(TransparencyId));
            foreach (int id in Fades)
                commands.SetComputeVectorParam(project, id, properties.GetVector(id));
            if (fieldFamily >= 0)
            {
                commands.SetComputeFloatParam(project, EncodedId, 1f);
                commands.SetComputeMatrixParam(project, FieldClipId, properties.GetMatrix(FieldClipId));
                int palette = QuestSplatRenderer.WingPaletteId;
                commands.SetComputeFloatParam(project, palette, properties.GetFloat(palette));
                foreach (int id in Field)
                    commands.SetComputeVectorParam(project, id, properties.GetVector(id));
            }
            // Shared compute state. The prop, probes, solo and waiting room must
            // never inherit the background contact from an earlier dispatch.
            if (supportsManualSpot)
                commands.SetComputeVectorParam(project, ManualSpotId, targetStart != 0 ? manualSpot : default);
            commands.DispatchCompute(project, kernel, 1 + (count - 1) / Threads, 1, 1);
            if (targetStart != 0) commands.SetComputeIntParam(project, TargetId, 0);
            else EndEyes(commands);
            return true;
        }

        public void Dispose()
        {
            Enabled = false;
            buffer?.Dispose();
            buffer = null;
            QuestSplatRenderer.DestroyOwned(capture);
            QuestSplatRenderer.DestroyOwned(Draw);
            capture = Draw = null;
        }
    }
}
