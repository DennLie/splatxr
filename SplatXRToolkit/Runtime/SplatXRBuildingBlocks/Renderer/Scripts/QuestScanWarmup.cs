using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using UnityEngine.XR;
#if !UNITY_6000_0_OR_NEWER
using GraphicsFormatUsage = UnityEngine.Experimental.Rendering.FormatUsage;
#endif

namespace SplatXR
{
    /// <summary>Optional discarded layer recorded after a loading probe.</summary>
    public enum QuestWarmupLayer { None, Brush, Solid, Soft }

    /// <summary>
    /// An extra draw into the consumed scan layer. Check InFrame from the camera's
    /// post-render callback. Queueing alone does not prove execution or presentation.
    /// </summary>
    public readonly struct QuestScanWarmup
    {
        public readonly int Frame;
        public readonly QuestFieldPattern Pattern, Painting;
        public readonly bool SharedProjection, Focused, Paged;
        public readonly QuestWarmupLayer Layer;
        public readonly bool FullLayer;
        private readonly bool queued;

        internal QuestScanWarmup(int frame, QuestFieldPattern pattern, bool shared, bool focused, bool paged,
            QuestFieldPattern painting, QuestWarmupLayer layer = QuestWarmupLayer.None, bool fullLayer = false)
        {
            Frame = frame;
            Pattern = pattern;
            Painting = painting;
            Layer = layer;
            FullLayer = layer != QuestWarmupLayer.None && fullLayer;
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
        private static readonly int TileId = Shader.PropertyToID("_SxrWarmLayerTile");
        private QuestBrushLayer extra;
        private QuestWingHistory preview;
        private bool fullLayer;
        internal bool HasLayer => extra != null;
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
            QuestFieldPattern style = QuestFieldPattern.Off, QuestPaintLayer paintLayer = null,
            QuestBrushLayer layer = null, bool fullResolution = false)
        {
            if ((requested && now == frame) || mode < QuestFieldPattern.Off ||
                mode > QuestFieldPattern.Sailboat) return false;
            if (style != QuestFieldPattern.Off && (paintLayer == null || !QuestSplatField.IsPainting(style) ||
                mode == QuestFieldPattern.Off || QuestSplatField.IsPainting(mode))) return false;
            if (layer != null)
            {
                if (!layer.Available || style != QuestFieldPattern.Off) return false;
                if (QuestSplatField.IsPainting(mode))
                {
                    if (fullResolution || layer.Capacity < pageCount) return false;
                }
                else if (layer.Wings?.CanProbe(QuestWingLayer.Program(mode), fullResolution) != true) return false;
            }
            extra = layer;
            fullLayer = fullResolution;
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
                    (extra != null && (!isolated || !QuestScanProjection.Compatible(camera))) ||
                    (shared && (!isolated || live == null || !QuestScanProjection.Compatible(camera)))) return default;
                if (!Prepare(source, live, desc)) return default;
                var field = QuestSplatField.Sample(pattern, new Vector3(.3f, .2f, 3.6f), 1.36,
                    new Vector3(.9f, .7f, .8f), .85f, .35f);
                if (extra != null) field = field.WithQuietZone();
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
                var layerKind = extra == null ? QuestWarmupLayer.None :
                    RecordLayer(commands, camera, desc, target, mesh, raster, field);
                return new QuestScanWarmup(frame, pattern, shared, isolated, pageCount > 1, painting,
                    layerKind, fullLayer);
            }
            catch (Exception e)
            {
                // A failed optional allocation must not unload the active scan.
                Debug.LogWarning("SplatXR skipped scan warmup. " + e.Message);
                return default;
            }
        }

        // Runs only after the visible composite and stamp copy. The material, mesh,
        // render format and cover pass match the requested layer. One private tile
        // is sufficient to issue a real draw without touching the camera depth.
        private QuestWarmupLayer RecordLayer(CommandBuffer commands, Camera camera,
            RenderTextureDescriptor desc, RenderTargetIdentifier target, Mesh mesh, Vector4 raster,
            in QuestSplatField field)
        {
            if (extra == null || !extra.Available) return QuestWarmupLayer.None;
            bool brush = QuestSplatField.IsPainting(pattern);
            var wings = extra.Wings;
            int program = QuestWingLayer.Program(pattern);
            bool soft = !brush && wings != null && wings.SoftFor(program) && QuestScanPass.SupportsEnvelope;
            bool depth = !brush && !soft;
            if (!brush)
            {
                if (wings == null || !wings.CanProbe(program, fullLayer) ||
                    (depth && !SystemInfo.IsFormatSupported(GraphicsFormat.D16_UNorm, GraphicsFormatUsage.Render)))
                    return QuestWarmupLayer.None;
                // Keep probe beats, phases and history completely separate from playback.
                preview ??= new QuestWingHistory();
                preview.Reset();
                if (!preview.Push(1.0, field.Signal, field.Clock.x)) return QuestWarmupLayer.None;
            }
            if (fullLayer)
            {
                var display = camera.stereoEnabled ? XRSettings.eyeTextureDesc : camera.targetTexture.descriptor;
                if (!SystemInfo.IsFormatSupported(display.graphicsFormat, GraphicsFormatUsage.Blend))
                    return QuestWarmupLayer.None;
                desc.graphicsFormat = display.graphicsFormat;
                if (soft) desc.depthStencilFormat = display.depthStencilFormat;
                raster.z = raster.x;
                raster.w = raster.y;
            }
            if (depth) desc.depthStencilFormat = GraphicsFormat.D16_UNorm;
            desc.width = desc.height = 16;
            int slice = camera.stereoEnabled ? RenderTargetIdentifier.AllDepthSlices : 0;
            bool mask = false, tile = false;
            try
            {
                if (soft)
                {
                    var env = desc;
                    env.graphicsFormat = GraphicsFormat.R8_UNorm;
                    env.depthStencilFormat = GraphicsFormat.None;
                    env.width = env.height = QuestWingLayer.EnvelopeSide;
                    commands.GetTemporaryRT(QuestScanPass.EnvelopeId, env, FilterMode.Bilinear);
                    mask = true;
                    commands.SetRenderTarget(new RenderTargetIdentifier(QuestScanPass.EnvelopeId,
                        0, CubemapFace.Unknown, slice));
                    commands.ClearRenderTarget(false, true, Color.clear);
                    if (wings.Record(commands, mesh, material, block, raster, field,
                        QuestWingLayer.CoverPass.Envelope, preview) != 1) return QuestWarmupLayer.None;
                }
                commands.GetTemporaryRT(TileId, desc, FilterMode.Point);
                tile = true;
                commands.SetRenderTarget(new RenderTargetIdentifier(TileId, 0, CubemapFace.Unknown, slice));
                commands.ClearRenderTarget(depth, true, Color.clear);
                if (brush)
                {
                    // This private order contains exactly one known ID (pageCount - 1).
                    // Request already checked its range against the brush capacity.
                    return extra.Record(commands, camera, mesh, material, block, raster, field, order) == 1
                        ? QuestWarmupLayer.Brush : QuestWarmupLayer.None;
                }
                var pass = soft ? QuestWingLayer.CoverPass.Translucent : QuestWingLayer.CoverPass.Solid;
                if (wings.Record(commands, mesh, material, block, raster, field, pass, preview) != 1)
                    return QuestWarmupLayer.None;
                return soft ? QuestWarmupLayer.Soft : QuestWarmupLayer.Solid;
            }
            finally
            {
                commands.SetRenderTarget(target);
                if (tile) commands.ReleaseTemporaryRT(TileId);
                if (mask) commands.ReleaseTemporaryRT(QuestScanPass.EnvelopeId);
            }
        }

        public void Dispose()
        {
            pending = false;
            projection?.Dispose();
            paint?.Dispose();
            paint = paintSource = null;
            extra = null;
            preview = null;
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
