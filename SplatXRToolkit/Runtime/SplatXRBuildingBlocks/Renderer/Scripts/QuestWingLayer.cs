using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SplatXR
{
    /// <summary>
    /// Optional scan-attached leaves, sparks and folding cells. The brush owner releases
    /// these resources when the scene changes. All public controls run on the main thread.
    /// </summary>
    public sealed class QuestWingLayer
    {
        private const int Batch = 16;
        private const string Name = "Hidden/SplatXR/QuestScanWings";
        private static readonly string[] Keywords = { null, "SXR_WING_FIRE", "SXR_WING_SILK" };
        private static readonly int Matrix = Shader.PropertyToID("_SplatLocalToWorld");
        private static readonly int ModelScale = Shader.PropertyToID("_ScaleFactor");
        private static readonly int Transparency = Shader.PropertyToID("_Transparency");
        private static readonly int BatchSize = Shader.PropertyToID("_SplatBatchSize");
        private static readonly int SourceClip = Shader.PropertyToID("_SplatFieldClip");
        private static readonly int Eye = Shader.PropertyToID("_SplatFieldEye");
        private static readonly int Shift = Shader.PropertyToID("_SplatFieldShift");
        private static readonly int Quiet = Shader.PropertyToID("_SplatQuietZone");
        private static readonly int RootId = Shader.PropertyToID("_SplatWingRoot");
        private static readonly int World = Shader.PropertyToID("_SxrWingWorld");
        private static readonly int Clip = Shader.PropertyToID("_SxrWingClip");
        private static readonly int Knobs = Shader.PropertyToID("_SxrWingKnobs");
        private static readonly int Raster = Shader.PropertyToID("_SxrWingRaster");
        private static readonly int Range = Shader.PropertyToID("_SxrWingRange");
        private static readonly int Texel = Shader.PropertyToID("_SxrWingTexel");
        internal const int EnvelopeSide = 88;
        private const int EnvelopeCount = 6144;
        internal enum CoverPass { Solid, Envelope, Translucent }
        private static readonly int Origin = Shader.PropertyToID("_SxrWingOrigin");
        private static readonly int Influence = Shader.PropertyToID("_SxrWingInfluence");
        private static readonly int Samples = Shader.PropertyToID("_SxrWingHistory");
        private static readonly int Phases = Shader.PropertyToID("_SxrWingTicks");
        private static readonly int Tints = Shader.PropertyToID("_SxrWingTints");
        private readonly Vector4[] colors = new Vector4[3];
        private static readonly int Nodes = Shader.PropertyToID("_SxrWingNodes");
        private static readonly int Points = Shader.PropertyToID("_SxrWingAnchors");

        private readonly Material[] materials = new Material[3];
        private readonly Mesh[] shapes = new Mesh[3];
        private readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
        private readonly QuestWingHistory history = new QuestWingHistory();
        private readonly Vector4[] nodes = new Vector4[6];
        private readonly Vector4 pivot;
        private readonly int count;
        private GraphicsBuffer anchors, blocks;
        private bool failed;
        private bool supportsLinear, supportsEnvelope;
        /// <summary>
        /// Let real foreground samples partially obscure room sparks and silk.
        /// Single subjects, folded cells and older shaders retain their depth test.
        /// </summary>
        public bool SoftOcclusion { get; set; } = true;
        internal bool WantsSoftOcclusion => SoftFor(layer) && Prepared;
        internal bool SoftFor(int program) =>
            SoftOcclusion && supportsEnvelope && pivot.w < 0f && program > 0;
        internal bool CanProbe(int program, bool full) => Available && program >= 0 && program < 3 &&
            (!full || supportsLinear) && (program != 0 || CellCount > 0);

        /// <summary>Use camera-resolution attachments with a separate depth target.</summary>
        public bool FullResolution { get; set; }
        internal bool WantsFullResolution => supportsLinear && FullResolution;
        private int layer = -1;
        private int lastFrame = -1;
        private float lastBeat;
        private int preparedFrame = -1;

        /// <summary>Turn off to restore the stock field and fragment mesh.</summary>
        public bool Enabled { get; set; } = true;
        /// <summary>Visible attached cells. Zero suppresses this overlay only.</summary>
        public int CellLimit { get; set; } = 1792;
        /// <summary>Visible ballistic paths per stereo view.</summary>
        public int SparkLimit { get; set; } = 1024;
        /// <summary>Visible curved sheets per stereo view.</summary>
        public int FanLimit { get; set; } = 192;
        /// <summary>Additional alpha on the attachments. The motion mix remains independent.</summary>
        public float Opacity { get; set; } = 1f;
        public int CellCount => blocks?.count ?? 0;
        public bool Available => !failed && anchors != null;
        internal bool Prepared => Available && Enabled && preparedFrame == Time.frameCount && layer >= 0;
        internal Vector4 Root => pivot;
        internal Vector4 Filtered => history.Signals[0];

        private QuestWingLayer(Vector3 center, float span, bool solo, GraphicsBuffer source)
        {
            pivot = new Vector4(center.x, center.y, center.z, solo ? span : -span);
            anchors = source;
            count = source.count;
        }

        internal static QuestWingLayer Create(Shader shader, QuestBrushSet data, GraphicsBuffer source,
            bool solo, Vector3 center, float span)
        {
            if (!shader || shader.name != Name || !shader.isSupported || (shader.passCount != 2 && shader.passCount != 4) ||
                data == null || source == null || !source.IsValid() || source.count != data.Count ||
                !float.IsFinite(center.sqrMagnitude) || !float.IsFinite(span * span) || span < .0001f)
                return null;
            for (int i = 1; i < Keywords.Length; ++i)
                if (!shader.keywordSpace.FindKeyword(Keywords[i]).isValid) return null;
            var instance = new QuestWingLayer(center, span, solo, source);
            bool success = false;
            try
            {
                var cells = QuestWingBlocks.Build(data, solo, center.x, center.y, center.z, span);
                if (cells.Length != 0)
                {
                    instance.blocks = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                        cells.Length, QuestWingBlock.Stride);
                    if (!instance.blocks.IsValid()) return null;
                    instance.blocks.SetData(cells);
                }
                var seats = QuestWingNodes.Build(data, solo, center.x, center.y, center.z, span);
                for (int i = 0; i < instance.nodes.Length; ++i)
                {
                    int j = 4 * i;
                    instance.nodes[i] = new Vector4(seats[j], seats[j + 1], seats[j + 2], seats[j + 3]);
                }
                for (int i = 0; i < Keywords.Length; ++i)
                {
                    var draw = instance.materials[i] = new Material(shader)
                        { hideFlags = HideFlags.HideAndDontSave, enableInstancing = true };
                    if (draw.GetTag("SplatXRWingLayout", false) != "1" ||
                        draw.FindPass("SxrWingCover") != 0 || draw.FindPass("SxrWingSurface") != 1) return null;
                    if (i > 0) draw.EnableKeyword(Keywords[i]);
                    instance.shapes[i] = BuildPatch(i, draw);
                }
                instance.supportsLinear = instance.materials[0].GetTag(
                    "SplatXRWingTarget", false) == "PrivateD16Linear";
                instance.supportsEnvelope = shader.passCount == 4 &&
                    instance.materials[0].FindPass("SxrWingEnvelope") == 2 &&
                    instance.materials[0].FindPass("SxrWingTranslucent") == 3;
                success = true;
                return instance;
            }
            catch (Exception e) when (Recoverable(e))
            {
                Debug.LogWarning("SplatXR could not prepare attached motion. " + e.Message);
                return null;
            }
            finally
            {
                if (!success) instance.Release();
            }
        }

        private static bool Recoverable(Exception e) => e is UnityException || e is ArgumentException ||
            e is InvalidOperationException || e is NotSupportedException || e is OutOfMemoryException;

        // A shared index buffer per shape avoids evaluating six vertices for every quad.
        // On the headset use four strips across a sail, one across a spark, and share
        // all 13 time samples. Older shaders accept six explicit cell faces.
        internal static Mesh BuildPatch(int mode, Material draw = null)
        {
            if (mode < 0 || mode >= 3) throw new ArgumentOutOfRangeException(nameof(mode));
            int width = mode == 2 ? 5 : 2;
            bool paired = mode == 0 && draw && draw.GetTag("SplatXRWingFacePairs", false) == "1";
            int faces = mode == 0 ? (paired ? 3 : 6) : (width - 1) * 12;
            int vertices = mode == 0 ? 4 * faces : width * 13;
            var pos = new Vector3[Batch * vertices];
            var indices = new int[Batch * faces * 6];
            int m = 0;
            for (int i = 0; i < Batch; ++i)
            {
                int start = i * vertices;
                for (int j = 0; j < vertices; ++j)
                    pos[start + j] = mode == 0
                        ? new Vector3(j % 4, paired ? 6 + 2 * (j / 4) : j / 4, i)
                        : new Vector3((j % width) * (2f / (width - 1)) - 1f, j / width, i);
                for (int j = 0; j < faces; ++j)
                {
                    int a = start + (mode == 0 ? 4 * j : j + j / (width - 1));
                    int b = a + width;
                    indices[m++] = a; indices[m++] = b; indices[m++] = a + 1;
                    indices[m++] = a + 1; indices[m++] = b; indices[m++] = b + 1;
                }
            }
            var mesh = new Mesh { name = "SplatXR surface patch", hideFlags = HideFlags.HideAndDontSave };
            try
            {
                mesh.vertices = pos;
                mesh.SetIndices(indices, MeshTopology.Triangles, 0, true);
                mesh.UploadMeshData(true);
                return mesh;
            }
            catch
            {
                Discard(mesh);
                throw;
            }
        }

        /// <summary>Clear the causal envelope and prior motion on seek, pause or a source change.</summary>
        public void Reset()
        {
            history.Reset();
            layer = lastFrame = preparedFrame = -1;
        }

        internal static int Program(QuestFieldPattern pattern) =>
            pattern == QuestFieldPattern.VoxelWave ? 0 : pattern == QuestFieldPattern.Fireworks ? 1 :
            pattern == QuestFieldPattern.Strings ? 2 : -1;

        internal bool Begin(in QuestSplatField field, double seconds)
        {
            int program = Program(field.Pattern);
            preparedFrame = -1;
            if (!Available || !Enabled || !field.Active || program < 0 || field.QuietRadius < 2f)
            {
                if (layer >= 0) Reset();
                return false;
            }
            int frame = Time.frameCount;
            float delta = Mathf.Repeat(field.Clock.x - lastBeat + 32f, 64f) - 32f;
            if (program != layer || frame - lastFrame > 1 || delta < -.001f || delta > 1.2f)
                history.Reset();
            if (!history.Push(seconds, field.Signal, field.Clock.x)) return false;
            lastBeat = field.Clock.x;
            layer = program;
            preparedFrame = lastFrame = frame;
            return true;
        }

        internal int VisibleLimit
        {
            get
            {
                if (!Prepared || !(Opacity > 0f && Opacity <= 1f)) return 0;
                int requested = layer == 0 ? Math.Min(CellCount, CellLimit) :
                    layer == 1 ? Math.Min(count, Math.Min(SparkLimit, 16384)) :
                    Math.Min(count, Math.Min(FanLimit, 4096));
                return Math.Max(0, requested);
            }
        }


        private static Vector4 Encoded(Vector4 color) => new Vector4(
            Mathf.LinearToGammaSpace(color.x), Mathf.LinearToGammaSpace(color.y),
            Mathf.LinearToGammaSpace(color.z), 0);

        internal int Record(CommandBuffer commands, Mesh quads, Material material,
            MaterialPropertyBlock scan, Vector4 raster, in QuestSplatField field,
            CoverPass pass = CoverPass.Solid, QuestWingHistory probe = null)
        {
            int layer = probe == null ? this.layer : Program(field.Pattern);
            int n = probe == null ? VisibleLimit : CanProbe(layer, false) ? 1 : 0;
            if (n <= 0 || (pass != CoverPass.Solid && !SoftFor(layer)) ||
                layer != Program(field.Pattern) || field.QuietRadius < 2f ||
                !anchors.IsValid() || (layer == 0 && !blocks.IsValid())) return 0;
            var draw = materials[layer];
            if (!draw || !draw.shader || !draw.shader.isSupported || !shapes[layer]) return 0;
            try
            {
                int batch = scan.GetInteger(BatchSize);
                float scale = material.GetFloat(ModelScale);
                float alpha = (probe == null ? Opacity : 1f) * field.SurfaceOpacity *
                    Mathf.Clamp01(material.GetFloat(Transparency));
                var eye = scan.GetVector(Eye);
                var quiet = scan.GetVector(Quiet);
                if (batch < 1 || !(alpha > 0f) || !(eye.w > 0f) || quiet.w < 2f ||
                    !float.IsFinite(scale) || Mathf.Abs(scale) < 1e-6f) return 0;
                var model = scan.GetMatrix(Matrix) * Matrix4x4.Scale(Vector3.one * scale);
                block.SetMatrix(World, model);
                block.SetMatrix(Clip, scan.GetMatrix(SourceClip));
                block.SetVector(RootId, pivot);
                block.SetVector(Raster, raster);
                block.SetVector(Origin, field.Origin);
                block.SetVector(Influence, field.Influence);
                block.SetVector(Eye, eye);
                block.SetVector(Shift, scan.GetVector(Shift));
                block.SetVector(Quiet, quiet);
                block.SetVector(Knobs, new Vector4(scale, field.Clock.z, alpha, field.HasEmitter ? 1f : 0f));
                var inputs = probe ?? history;
                block.SetVectorArray(Samples, inputs.Signals);
                block.SetVectorArray(Phases, inputs.Ticks);
                block.SetVectorArray(Nodes, nodes);
                if (pass != CoverPass.Translucent)
                {
                    bool envelope = pass == CoverPass.Envelope;
                    int cover = probe == null ? Math.Min(envelope ? EnvelopeCount : 16384, count) : 1;
                    block.SetVector(Range, new Vector4(count, cover, batch, 0));
                    block.SetBuffer(Points, anchors);
                    commands.DrawMeshInstancedProcedural(quads, 0, draw, envelope ? 2 : 0,
                        1 + (cover - 1) / batch, block);
                    if (envelope) return n;
                }
                else block.SetFloat(Texel, 1f / EnvelopeSide);
                int capacity = layer == 0 ? CellCount : count;
                colors[0] = Encoded(field.Cool);
                colors[1] = Encoded(field.Mid);
                colors[2] = Encoded(field.Warm);
                block.SetVectorArray(Tints, colors);
                block.SetVector(Range, new Vector4(capacity, n, Batch, field.CustomPalette ? 1f : 0f));
                block.SetBuffer(Points, layer == 0 ? blocks : anchors);
                commands.DrawMeshInstancedProcedural(shapes[layer], 0, draw,
                    pass == CoverPass.Translucent ? 3 : 1, 1 + (n - 1) / Batch, block);
                return n;
            }
            catch (Exception e) when (Recoverable(e))
            {
                if (probe != null) return 0;
                failed = true;
                Debug.LogWarning("SplatXR disabled attached motion on this scan. " + e.Message);
                return 0;
            }
        }

        private static void Discard(Object obj)
        {
            if (!obj) return;
            if (Application.isPlaying) Object.Destroy(obj);
            else Object.DestroyImmediate(obj);
        }

        internal void Release()
        {
            Enabled = false;
            Reset();
            // The parent brush layer owns the shared anchor buffer.
            anchors = null;
            blocks?.Dispose();
            blocks = null;
            for (int i = 0; i < materials.Length; ++i)
            {
                Discard(shapes[i]); shapes[i] = null;
                Discard(materials[i]); materials[i] = null;
            }
        }
    }
}
