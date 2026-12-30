using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace SplatXR
{
    // One writer per scan. Keep the existing sort indices as the first plane
    // so the draw needs no additional read-only buffer slot on mobile.
    internal sealed class QuestPaintLayer : IDisposable
    {
        private const int Threads = 64;
        private static readonly int OrderId = Shader.PropertyToID("_SplatOrder");
        private static readonly int CountId = Shader.PropertyToID("_SplatOrderCount");
        private static readonly int OutputId = Shader.PropertyToID("_SplatPaintOrder");
        internal static readonly int OffsetId = Shader.PropertyToID("_SplatPaintOffset");
        private static readonly int PageSizeId = Shader.PropertyToID("_SplatPageSize");
        private static readonly int[] PageIds =
        {
            Shader.PropertyToID("_SplatData"), Shader.PropertyToID("_SplatPage1"), Shader.PropertyToID("_SplatPage2")
        };
        private static readonly int ScaleId = Shader.PropertyToID("_ScaleFactor");
        private static readonly int ClockId = Shader.PropertyToID("_SplatFieldClock");
        private static readonly int SignalId = Shader.PropertyToID("_SplatFieldSignal");
        private static readonly int[] FrameIds =
        {
            Shader.PropertyToID("_SplatFieldOrigin"), Shader.PropertyToID("_SplatFieldEye"),
            Shader.PropertyToID("_SplatQuietZone"), Shader.PropertyToID("_SplatFieldCool"),
            Shader.PropertyToID("_SplatFieldMid"), Shader.PropertyToID("_SplatFieldWarm")
        };

        private readonly ComputeShader shader;
        private readonly GraphicsBuffer[] pages;
        private readonly int studio, canvas;
        private GraphicsBuffer output;
        private CommandBuffer commands;

        private static int Kernel(ComputeShader shader, string name)
        {
            if (!shader.HasKernel(name)) return -1;
            int k = shader.FindKernel(name);
            if (k < 0 || !shader.IsSupported(k)) return -1;
            shader.GetKernelThreadGroupSizes(k, out uint x, out uint y, out uint z);
            return x == Threads && y == 1 && z == 1 ? k : -1;
        }

        internal static QuestPaintLayer Create(ComputeShader shader, GraphicsBuffer[] pages, int capacity)
        {
            var backend = SystemInfo.graphicsDeviceType;
            if (!shader || pages == null || pages.Length < 1 || pages.Length > 3 ||
                (backend != GraphicsDeviceType.Vulkan && backend != GraphicsDeviceType.Direct3D11) ||
                capacity < 1 || capacity > Threads * 65535 || !SystemInfo.supportsComputeShaders ||
                SystemInfo.graphicsShaderLevel < 45 || SystemInfo.maxGraphicsBufferSize < capacity * 12L ||
                SystemInfo.maxComputeBufferInputsCompute < (pages.Length == 1 ? 3 : 5)) return null;
            string suffix = pages.Length == 1 ? "" : "Paged";
            int studio = Kernel(shader, "SplatXRPaintV1Studio" + suffix);
            int canvas = Kernel(shader, "SplatXRPaintV1Canvas" + suffix);
            if (studio < 0 || canvas < 0) return null;
            var layer = new QuestPaintLayer(shader, pages, studio, canvas);
            try
            {
                layer.output = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity * 3, sizeof(uint));
                if (!layer.output.IsValid()) { layer.Dispose(); return null; }
                layer.commands = new CommandBuffer { name = "SplatXR paint" };
                return layer;
            }
            catch (Exception e) when (e is UnityException || e is NotSupportedException || e is OutOfMemoryException)
            {
                layer.Dispose();
                Debug.LogWarning("SplatXR using motion alone. " + e.Message);
                return null;
            }
        }

        private QuestPaintLayer(ComputeShader shader, GraphicsBuffer[] pages, int studio, int canvas)
        {
            this.shader = shader;
            this.pages = pages;
            this.studio = studio;
            this.canvas = canvas;
        }

        // A hidden probe may never overwrite the live writer's index plane.
        internal QuestPaintLayer CreateProbe(GraphicsBuffer[] samples) =>
            samples.Length == pages.Length ? Create(shader, samples, 1) : null;

        internal bool TaggedOrderReady => QuestScanProjection.HasTaggedLayout(shader);

        internal GraphicsBuffer Prepare(in QuestSplatField field, MaterialPropertyBlock properties,
            float scale, GraphicsBuffer order, QuestSplatRenderer owner = null, bool tagged = false)
        {
            int count = properties.GetInteger(CountId);
            if ((tagged && !TaggedOrderReady) || !shader || commands == null || output == null || !output.IsValid() ||
                order == null || !order.IsValid() || count < 1 || count > order.count ||
                count > output.count / 3 || !QuestSplatField.IsPainting(field.Painting)) return null;
            for (int i = 0; i < pages.Length; ++i)
                if (pages[i] == null || !pages[i].IsValid()) return null;

            int kernel = field.Painting < QuestFieldPattern.LeadGlass ? studio : canvas;
            try
            {
                if (owner != null && !owner.ProtectPaint(ref output)) return null;
                commands.SetComputeBufferParam(shader, kernel, OutputId, output);
                commands.SetComputeBufferParam(shader, kernel, OrderId, order);
                commands.SetComputeIntParam(shader, CountId, count);
                commands.SetComputeBufferParam(shader, kernel, PageIds[0], pages[0]);
                if (pages.Length > 1)
                {
                    commands.SetComputeIntParam(shader, PageSizeId, properties.GetInteger(PageSizeId));
                    commands.SetComputeBufferParam(shader, kernel, PageIds[1], pages[1]);
                    commands.SetComputeBufferParam(shader, kernel, PageIds[2], pages.Length == 3 ? pages[2] : pages[0]);
                }
                commands.SetComputeFloatParam(shader, ScaleId, scale);
                commands.SetComputeVectorParam(shader, ClockId, field.PaintClock);
                commands.SetComputeVectorParam(shader, SignalId, field.PaintSignal);
                foreach (int id in FrameIds) commands.SetComputeVectorParam(shader, id, properties.GetVector(id));
                commands.DispatchCompute(shader, kernel, (count + Threads - 1) / Threads, 1, 1);
                Graphics.ExecuteCommandBuffer(commands);
                return output;
            }
            catch (Exception e) when (e is UnityException || e is ArgumentException || e is InvalidOperationException ||
                                       e is OutOfMemoryException)
            {
                // A failed writer must not expose stale colors or indices from the previous order.
                commands.Release();
                commands = null;
                Debug.LogWarning("SplatXR disabled mixed painting. " + e.Message);
                return null;
            }
            finally { commands?.Clear(); }
        }

        public void Dispose()
        {
            commands?.Release();
            commands = null;
            output?.Dispose();
            output = null;
        }
    }
}
