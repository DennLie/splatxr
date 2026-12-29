using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace SplatXR
{
    /// <summary>
    /// An extra draw into the consumed scan layer. Check InFrame from the camera's
    /// post-render callback. Queueing alone does not prove execution or presentation.
    /// </summary>
    public readonly struct QuestScanWarmup
    {
        public readonly int Frame;
        public readonly QuestFieldPattern Pattern, Painting;
        public readonly bool SharedProjection, Focused, Paged;
        private readonly bool queued;

        internal QuestScanWarmup(int frame, QuestFieldPattern pattern, bool shared, bool focused, bool paged,
            QuestFieldPattern painting)
        {
            Frame = frame;
            Pattern = pattern;
            Painting = painting;
            SharedProjection = shared;
            Focused = focused;
            Paged = paged;
            queued = true;
        }

        public bool InFrame(int frame) => queued && Frame == frame;
    }

    // Only the loading path creates this object. One private, opaque Gaussian
    // stays in front of the camera even when every visible scene ID is clipped.
    // The sample touches the last populated page using the live page layout.
    internal sealed class QuestScanProbe : IDisposable
    {
        private const int StampSide = 4;
        private readonly int pageCount;
        private readonly string[] keywords;
        private int frame;
        private bool requested, pending, shared;
        private QuestFieldPattern pattern, painting;
        private QuestPaintLayer paintSource, paint;
        private Material material;
        private MaterialPropertyBlock block;
        private GraphicsBuffer sample, order;
        private QuestScanProjection projection;
        internal RenderTexture Stamp { get; private set; }

        internal QuestScanProbe(int pageCount, string[] keywords)
        {
            this.pageCount = pageCount;
            this.keywords = keywords;
        }

        internal bool Request(int now, QuestFieldPattern mode, bool useProjection,
            QuestFieldPattern style = QuestFieldPattern.Off, QuestPaintLayer paintLayer = null)
        {
            if ((requested && now == frame) || mode < QuestFieldPattern.Off ||
                mode > QuestFieldPattern.Sailboat) return false;
            if (style != QuestFieldPattern.Off && (paintLayer == null || !QuestSplatField.IsPainting(style) ||
                mode == QuestFieldPattern.Off || QuestSplatField.IsPainting(mode))) return false;
            paintSource = paintLayer;
            painting = style;
            requested = pending = true;
            frame = now;
            pattern = mode;
            shared = useProjection;
            return true;
        }

        // Even a direct draw or an incompatible view consumes the request.
        internal QuestScanProbe Take(int now)
        {
            bool due = pending && now == frame;
            pending = false;
            return due ? this : null;
        }

        private bool Prepare(Material source, QuestScanProjection live, RenderTextureDescriptor desc)
        {
            if (sample == null)
            {
                var point = new QuestSplatData(new Vector4(0, 0, 4, 1),
                    new Vector4(.21f, .76f, .54f, 0), new Vector4(.16f, 0, 0, 0),
                    new Vector4(.16f, 0, .04f, 0));
                sample = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, QuestPackedSplatData.Stride);
                sample.SetData(new[] { new QuestPackedSplatData(point) });
                order = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
                order.SetData(new[] { pageCount - 1 });
                block = new MaterialPropertyBlock();
            }
            if (!sample.IsValid() || order == null || !order.IsValid()) return false;
            if (shared && projection == null)
            {
                var pages = new GraphicsBuffer[pageCount];
                Array.Fill(pages, sample);
                projection = live.CreateProbe(pages);
                if (projection == null) return false;
            }
            if (painting != QuestFieldPattern.Off && paint == null)
            {
                var pages = new GraphicsBuffer[pageCount];
                Array.Fill(pages, sample);
                paint = paintSource.CreateProbe(pages);
                if (paint == null) return false;
            }
            if (!material)
                material = new Material(source) { hideFlags = HideFlags.HideAndDontSave };
            else material.CopyPropertiesFromMaterial(source);
            material.enableInstancing = true;
            material.SetFloat("_ScaleFactor", 1f);
            material.SetFloat("_Transparency", 1f);

            // A real copy makes both XR writes observable, without allocating
            // another scan layer or synchronously reading anything on the CPU.
            if (Stamp && (Stamp.dimension != desc.dimension || Stamp.volumeDepth != desc.volumeDepth))
            {
                QuestSplatRenderer.DestroyOwned(Stamp);
                Stamp = null;
            }
            if (!Stamp)
            {
                desc.width = desc.height = StampSide;
                desc.vrUsage = VRTextureUsage.None;
                Stamp = new RenderTexture(desc) { hideFlags = HideFlags.HideAndDontSave };
            }
            return Stamp.IsCreated() || Stamp.Create();
        }

        internal QuestScanWarmup Record(CommandBuffer commands, Camera camera, RenderTextureDescriptor desc,
            int layer, RenderTargetIdentifier scan, RenderTargetIdentifier target, Mesh mesh, Material source,
            Vector4 raster, bool isolated, QuestScanProjection live)
        {
            try
            {
                if (desc.width < StampSide || desc.height < StampSide ||
                    (SystemInfo.copyTextureSupport & CopyTextureSupport.Basic) == 0 ||
                    (shared && (!isolated || live == null || !QuestScanProjection.Compatible(camera)))) return default;
                if (!Prepare(source, live, desc)) return default;
                var field = QuestSplatField.Sample(pattern, new Vector3(.3f, .2f, 3.6f), 1.36,
                    new Vector3(.9f, .7f, .8f), .85f, .35f);
                int family = field.Active ? field.Family : -1;
                if (family >= 0) material.EnableKeyword(keywords[family]);
                var model = Matrix4x4.TRS(camera.transform.position, camera.transform.rotation, Vector3.one);
                block.Clear();
                block.SetBuffer("_SplatData", sample);
                if (pageCount > 1)
                {
                    block.SetBuffer("_SplatPage1", sample);
                    block.SetBuffer("_SplatPage2", sample);
                    block.SetInteger("_SplatPageSize", 1);
                }
                block.SetBuffer("_SplatOrder", order);
                block.SetInteger("_SplatOrderCount", 1);
                block.SetInteger("_SplatBatchSize", mesh.vertexCount / 4);
                block.SetInteger("_SplatOriginalCount", pageCount);
                block.SetInteger("_SplatPaintOffset", 0);
                block.SetMatrix("_SplatLocalToWorld", model);
                block.SetVector("_SplatScanRaster", raster);
                block.SetFloat("_SplatEncodedScan", 1f);
                if (field.Active)
                {
                    QuestSplatRenderer.SetFieldFrame(block, field, new Vector4(0, 0, 0, 1), model);
                    block.SetMatrix("_SplatFieldClip", camera.projectionMatrix * camera.worldToCameraMatrix * model);
                }

                var paintOrder = order;
                if (painting != QuestFieldPattern.Off)
                {
                    field = field.WithPainting(painting, Vector3.one, .75f);
                    paintOrder = paint.Prepare(field, block, 1f, order);
                    if (paintOrder == null) return default;
                    block.SetBuffer("_SplatOrder", paintOrder);
                    block.SetInteger(QuestPaintLayer.OffsetId, 1);
                }

                // The live composite and its optional flight have already read
                // all their inputs. Reuse only the discarded color attachment.
                try
                {
                    if (shared && !projection.Record(commands, camera, desc, material, block, paintOrder, family))
                        return default;
                    if (isolated) commands.SetRenderTarget(scan);
                    else commands.SetRenderTarget(scan, target);
                    commands.ClearRenderTarget(false, true, Color.clear);
                    commands.DrawMeshInstancedProcedural(mesh, 0, shared ? projection.Draw : material, 0, 1, block);
                }
                finally { commands.SetRenderTarget(target); }
                for (int eye = 0; eye < desc.volumeDepth; ++eye)
                    commands.CopyTexture(new RenderTargetIdentifier(layer), eye, 0,
                        (desc.width - StampSide) / 2, (desc.height - StampSide) / 2, StampSide, StampSide,
                        Stamp, eye, 0, 0, 0);
                return new QuestScanWarmup(frame, pattern, shared, isolated, pageCount > 1, painting);
            }
            catch (Exception e)
            {
                // A failed optional allocation must not unload the active scan.
                Debug.LogWarning("SplatXR skipped scan warmup. " + e.Message);
                return default;
            }
        }

        public void Dispose()
        {
            pending = false;
            projection?.Dispose();
            paint?.Dispose();
            paint = paintSource = null;
            order?.Dispose();
            sample?.Dispose();
            QuestSplatRenderer.DestroyOwned(Stamp);
            QuestSplatRenderer.DestroyOwned(material);
            projection = null;
            order = sample = null;
            Stamp = null;
            material = null;
        }
    }
}
