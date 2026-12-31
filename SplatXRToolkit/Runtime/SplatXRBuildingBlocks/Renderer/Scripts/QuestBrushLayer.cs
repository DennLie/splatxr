using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SplatXR
{
    /// <summary>
    /// Optional anchored marks for a single focused, packed scan. The renderer
    /// owns all resources. Enable on the main thread before the next submission.
    /// </summary>
    public sealed class QuestBrushLayer
    {
        private const string ShaderName = "Hidden/SplatXR/QuestBrushMarks";
        private static readonly string[] Families =
            { null, "SXR_BRUSH_PRINT", "SXR_BRUSH_MATERIAL", "SXR_BRUSH_MODERN" };
        // Same tips as the PC's non-sky marks, including oil and style 75 overrides.
        private static readonly Vector3[] Tips =
        {
            new Vector3(2.52f,3.04f,.37f), new Vector3(1.68f,1.96f,.60f),
            new Vector3(1.44f,1.92f,.52f), new Vector3(1.04f,1.15f,.85f),
            new Vector3(3.30f,2.90f,.51f), new Vector3(3.20f,3.20f,.18f),
            new Vector3(2.25f,2.70f,.61f), new Vector3(3.80f,4.50f,.20f),
            new Vector3(1.48f,1.90f,.40f), new Vector3(3.20f,3.90f,.12f),
            new Vector3(1.32f,1.65f,.23f), new Vector3(2.08f,2.30f,.46f),
            new Vector3(1.13f,1.16f,.22f), new Vector3(1.65f,1.94f,.37f),
            new Vector3(3.50f,3.70f,.05f), new Vector3(1.65f,2.35f,.20f),
            new Vector3(1.55f,2.10f,.37f), new Vector3(1.75f,2.60f,.18f),
            new Vector3(2.55f,3.35f,.53f), new Vector3(1.80f,2.85f,.25f)
        };
        private static readonly int BatchId = Shader.PropertyToID("_SplatBatchSize");
        private static readonly int ModelId = Shader.PropertyToID("_SplatLocalToWorld");
        private static readonly int ScaleId = Shader.PropertyToID("_ScaleFactor");
        private static readonly int AlphaId = Shader.PropertyToID("_Transparency");
        private static readonly int Anchors = Shader.PropertyToID("_SxrBrushAnchors");
        private static readonly int Indices = Shader.PropertyToID("_SxrBrushIndices");
        private static readonly int Count = Shader.PropertyToID("_SxrBrushCount");
        private static readonly int Style = Shader.PropertyToID("_SxrBrushStyle");
        private static readonly int World = Shader.PropertyToID("_SxrBrushWorld");
        private static readonly int Tip = Shader.PropertyToID("_SxrBrushTip");
        private static readonly int Raster = Shader.PropertyToID("_SxrBrushRaster");
        private static readonly int Knobs = Shader.PropertyToID("_SxrBrushKnobs");
        private static readonly int Signal = Shader.PropertyToID("_SxrBrushSignal");
        private static readonly int Origin = Shader.PropertyToID("_SxrBrushOrigin");
        private static readonly int Influence = Shader.PropertyToID("_SxrBrushInfluence");
        private static readonly int Phase = Shader.PropertyToID("_SxrBrushPhase");

        private readonly Material[] materials = new Material[4];
        private readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
        private GraphicsBuffer anchors, indices;
        private QuestBrushOrder order;
        private QuestBrushSet source;
        private bool failed;


        /// <summary>
        /// Attach a surface frame to this scan, once, before the next submission.
        /// Pivot and span are in the same reflected, unscaled coordinates as the
        /// verified anchors. A room uses a depth-dependent span at each point.
        /// </summary>
        public bool PrepareWings(Shader shader, bool solo, Vector3 pivot, float span)
        {
            if (!Available || Wings != null || source == null) return false;
            Wings = QuestWingLayer.Create(shader, source, anchors, solo, pivot, span);
            if (Wings != null) source = null;
            return Wings != null;
        }
        public QuestWingLayer Wings { get; private set; }

        public int Capacity { get; }
        /// <summary>Zero suppresses the extra draw. Larger values are capped at Capacity.</summary>
        public int Limit { get; set; }
        /// <summary>Initially off. Use Follow for presets or enable explicitly for pure paint fields.</summary>
        public bool Enabled { get; set; }
        /// <summary>PC at 100% uses .94 for a location, .63 for an isolated subject.</summary>
        public float Width { get; set; } = .94f;
        /// <summary>Additional per-mark opacity. The field amount and material alpha also apply.</summary>
        public float Opacity { get; set; } = 1f;
        /// <summary>Cap on both projected half axes in native pixels before perspective and focus.</summary>
        public float MaxHalfWidth { get; set; } = 40f;
        /// <summary>Optional PC pigment sweep, independent of the scan lighting. Zero disables it.</summary>
        public float Light { get; set; }
        public bool Available => anchors != null && !failed;

        /// <summary>
        /// Gate a mixed preset by its active controls, including silent frames on which
        /// TrySample would otherwise emit only the stationary painting. Returns Enabled.
        /// </summary>
        public bool Follow(in QuestEffectMix preset)
        {
            Enabled = Available && Allows(preset);
            return Enabled;
        }

        internal static bool Allows(in QuestEffectMix preset) =>
            preset.Valid && preset.Master > 0f && preset.Paint > 0f &&
            QuestSplatField.IsPainting(preset.PaintPattern) && (preset.Muted & QuestMixMute.Paint) == 0 &&
            (preset.MotionPattern == QuestFieldPattern.Off || preset.Motion == 0f ||
                (preset.Muted & QuestMixMute.Motion) != 0);

        private QuestBrushLayer(int count) { Capacity = Limit = count; }

        internal static QuestBrushLayer Create(Shader shader, QuestBrushSet data, bool stageWings = false)
        {
            var backend = SystemInfo.graphicsDeviceType;
            if (data == null || data.Count < 1 || data.Count > QuestBrushArchive.MaxAnchors ||
                !shader || shader.name != ShaderName || !shader.isSupported ||
                (backend != GraphicsDeviceType.Vulkan && backend != GraphicsDeviceType.Direct3D11) ||
                !SystemInfo.supportsInstancing || SystemInfo.graphicsShaderLevel < 45 ||
                SystemInfo.maxComputeBufferInputsVertex < 2 ||
                SystemInfo.maxGraphicsBufferSize < (long)data.Count * QuestBrushAnchor.Stride) return null;
            for (int i = 1; i < Families.Length; ++i)
                if (!shader.keywordSpace.FindKeyword(Families[i]).isValid) return null;

            var layer = new QuestBrushLayer(data.Count);
            bool success = false;
            try
            {
                for (int i = 0; i < Families.Length; ++i)
                {
                    var mat = layer.materials[i] = new Material(shader)
                        { hideFlags = HideFlags.HideAndDontSave, enableInstancing = true };
                    if (mat.GetTag("SplatXRBrushLayout", false) != "1") return null;
                    if (i != 0) mat.EnableKeyword(Families[i]);
                }
                layer.order = new QuestBrushOrder(data);
                layer.source = stageWings ? data : null;
                layer.anchors = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                    data.Count, QuestBrushAnchor.Stride);
                layer.indices = new GraphicsBuffer(GraphicsBuffer.Target.Structured, data.Count, sizeof(int));
                if (!layer.anchors.IsValid() || !layer.indices.IsValid()) return null;
                layer.anchors.SetData(data.Anchors);
                layer.block.SetBuffer(Anchors, layer.anchors);
                layer.block.SetBuffer(Indices, layer.indices);
                success = true;
                return layer;
            }
            catch (Exception e) when (e is UnityException || e is NotSupportedException ||
                e is ArgumentException || e is InvalidOperationException || e is OutOfMemoryException)
            {
                Debug.LogWarning("SplatXR keeping scan paint without anchor marks. " + e.Message);
                return null;
            }
            finally
            {
                if (!success) layer.Release();
            }
        }

        internal int Record(CommandBuffer commands, Camera camera, Mesh mesh, Material material,
            MaterialPropertyBlock scan, Vector4 raster, in QuestSplatField field, GraphicsBuffer probeIndex = null)
        {
            // A probe draws exactly one existing anchor. Never replace the live sort.
            bool probe = probeIndex != null;
            int n = probe ? 1 : Math.Min(Limit, Capacity);
            if ((!probe && !Enabled) || !Available || n < 1 || !QuestSplatField.IsPainting(field.Pattern) ||
                field.Painting != QuestFieldPattern.Off || field.QuietRadius < 2f ||
                !(Width > 0f && Width <= 2f) || (!probe && !(Opacity > 0f && Opacity <= 1f)) ||
                !(Light >= 0f && Light <= 1f) || !(MaxHalfWidth >= 1f && MaxHalfWidth <= 4096f) ||
                !QuestScanProjection.Compatible(camera)) return 0;
            int style = (int)field.Pattern;
            var draw = materials[(style - 61) / 5];
            if (!draw || !draw.shader || !draw.shader.isSupported ||
                !anchors.IsValid() || !indices.IsValid()) return 0;

            try
            {
                int batch = scan.GetInteger(BatchId);
                float scale = material.GetFloat(ScaleId);
                float amount = (probe ? 1f : Opacity) * field.Clock.z * Mathf.Clamp01(material.GetFloat(AlphaId));
                if (batch < 1 || !(amount > 0f) || !float.IsFinite(scale) || Mathf.Abs(scale) < 1e-6f)
                    return 0;
                var world = scan.GetMatrix(ModelId) * Matrix4x4.Scale(Vector3.one * scale);
                float metres = ((Vector3)world.GetColumn(0)).magnitude;
                Vector3 forward = -camera.worldToCameraMatrix.GetRow(2);
                // Pull back a world-space depth plane. The uniform scale was checked
                // together with the live eye when the renderer bound this field.
                Vector3 local = world.transpose.MultiplyVector(forward) / metres;
                if (!(metres > 0f) || !float.IsFinite(local.sqrMagnitude) ||
                    !float.IsFinite(metres) || local.sqrMagnitude < 1e-8f) return 0;
                if (!probe && order.Update(n, local.x, local.y, local.z))
                    indices.SetData(order.Sorted, 0, 0, n);
                var tip = Tips[style - 61];
                block.SetInteger(Count, n);
                block.SetInteger(BatchId, batch);
                block.SetInteger(Style, style);
                block.SetMatrix(World, world);
                block.SetVector(Raster, raster);
                block.SetVector(Tip, new Vector4(Width, tip.x, tip.y, tip.z));
                block.SetVector(Knobs, new Vector4(metres, field.QuietRadius, amount, MaxHalfWidth));
                block.SetVector(Signal, field.Signal);
                block.SetVector(Origin, field.Origin);
                block.SetVector(Influence, field.Influence);
                float sweep = Mathf.Sin((field.Clock.x % 8f) * (.25f * Mathf.PI));
                block.SetVector(Phase, new Vector4(scale, Light, 3f * sweep, field.Clock.z));
                if (probe) block.SetBuffer(Indices, probeIndex);
                try { commands.DrawMeshInstancedProcedural(mesh, 0, draw, 0, 1 + (n - 1) / batch, block); }
                finally { if (probe) block.SetBuffer(Indices, indices); }
                return n;
            }
            catch (Exception e) when (e is UnityException || e is ArgumentException ||
                e is InvalidOperationException || e is NotSupportedException)
            {
                if (probe) return 0;
                // A failed SetData must never leave the old GPU order marked current.
                // Keep all resources until the owning queue has been detached.
                failed = true;
                Debug.LogWarning("SplatXR disabled brush marks for this scene. " + e.Message);
                return 0;
            }
        }

        internal void Release()
        {
            Enabled = false;
            Wings?.Release(); Wings = null;
            source = null;
            indices?.Dispose(); indices = null;
            anchors?.Dispose(); anchors = null;
            order = null;
            for (int i = 0; i < materials.Length; ++i)
            {
                if (!materials[i]) continue;
                if (Application.isPlaying) Object.Destroy(materials[i]);
                else Object.DestroyImmediate(materials[i]);
                materials[i] = null;
            }
        }
    }

    internal sealed partial class QuestSplatRenderer
    {
        internal QuestBrushLayer BrushLayer { get; private set; }
        internal int SubmittedBrushCount => scanPass?.SubmittedBrushCount ?? 0;
        internal int SubmittedWingCount => scanPass?.SubmittedWingCount ?? 0;

        internal bool PrepareBrushLayer(Shader shader, QuestBrushSet data, bool stageWings = false)
        {
            if (!Ready || !Packed || !baseShader || !supportsField || BrushLayer != null) return false;
            BrushLayer = QuestBrushLayer.Create(shader, data, stageWings);
            return BrushLayer != null;
        }
    }
}
