using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SplatXR
{
    // Must match SplatData in SplatXRProjection.cginc. Store each Gaussian only once,
    // in the same X-reflected coordinate system as the legacy mesh.
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct QuestSplatData
    {
        public readonly Vector4 CenterOpacity, Color, CovA, CovB;

        // Proxy records are already in the reflected coordinate system.
        public QuestSplatData(Vector4 centerOpacity, Vector4 color, Vector4 covA, Vector4 covB)
        {
            CenterOpacity = centerOpacity;
            Color = color;
            CovA = covA;
            CovB = covB;
        }

        public QuestSplatData(Vector3 p, Vector3 rgb, float alpha, Vector3 a, Vector3 b)
        {
            CenterOpacity = new Vector4(-p.x, p.y, p.z, alpha);
            Color = rgb;
            CovA = new Vector4(a.x, -a.y, -a.z, 0);
            CovB = b;
        }

        // For a positive semidefinite covariance, its trace bounds the largest
        // eigenvalue. The shader cuts off the Gaussian at sqrt(8) standard deviations.
        public float Radius => Mathf.Sqrt(8f * Mathf.Max(0f, CovA.x + CovB.x + CovB.z));
    }

    internal sealed class QuestSplatRenderer : IDisposable
    {
        private static readonly int DataId = Shader.PropertyToID("_SplatData");
        private static readonly int Page1Id = Shader.PropertyToID("_SplatPage1");
        private static readonly int Page2Id = Shader.PropertyToID("_SplatPage2");
        private static readonly int PageSizeId = Shader.PropertyToID("_SplatPageSize");
        private const int MaxBatchSize = 128;
        private static readonly int OrderCountId = Shader.PropertyToID("_SplatOrderCount");
        private static readonly int BatchSizeId = Shader.PropertyToID("_SplatBatchSize");
        private static readonly int OrderId = Shader.PropertyToID("_SplatOrder");
        private static readonly int MatrixId = Shader.PropertyToID("_SplatLocalToWorld");
        private static readonly int BackdropId = Shader.PropertyToID("_SplatBackdropStartSq");
        private static readonly int OriginalCountId = Shader.PropertyToID("_SplatOriginalCount");
        private const string PulseShader = "SplatXR/SplatEffectPulse";
        private static readonly int InflationId = Shader.PropertyToID("_InflationIntensity");
        private const string RainShader = "SplatXR/SplatEffectDigitalRain";
        private static readonly int RainDirectionId = Shader.PropertyToID("_RainDirection");
        private static readonly int RainHeightId = Shader.PropertyToID("_RainHeight");
        private static readonly int RainScaleId = Shader.PropertyToID("_RainScale");
        private static readonly int StreakLengthId = Shader.PropertyToID("_StreakLength");
        private static readonly int EffectActiveId = Shader.PropertyToID("_EffectActive");
        private static readonly int EffectTimeId = Shader.PropertyToID("_EffectTime");
        // Disintegrate offsets each world axis by at most 0.5 before rotating XZ
        // and interpolating back to rest. The length never exceeds sqrt(3) / 2.
        private const float DisintegratePadding = 0.87f;
        private const string DisintegrateShader = "SplatXR/SplatEffectDisintegrate";
        private static readonly int ScaleId = Shader.PropertyToID("_ScaleFactor");
        private static readonly ProfilerMarker PackMarker = new ProfilerMarker("SplatXR.Quest.PackAndUpload");
        private static readonly ProfilerMarker SelectMarker = new ProfilerMarker("SplatXR.Quest.SelectAndSort");
        private static readonly ProfilerMarker UploadMarker = new ProfilerMarker("SplatXR.Quest.UploadOrder");
        private static readonly ProfilerMarker DrawMarker = new ProfilerMarker("SplatXR.Quest.Submit");
        private readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
        private readonly Plane[] left = new Plane[6], right = new Plane[6];
        private readonly GraphicsBuffer[] orders = new GraphicsBuffer[2];
        private QuestSplatSelection selection;
        private Upload upload;
        private BoundsJob boundsJob;
        public bool Ready => selection != null;
        internal bool HasOrder { get; private set; }
        private QuestScenePackage preparing;
        private int uploaded;
        private readonly GraphicsBuffer[] pages;
        private Material material;
        private readonly int batchSize;
        private Mesh quads;
        private int front;
        private Task<int> pending;
        private View lastView;
        private double startedAt, displayedAt;
        private QuestTurnTracker turnTracker;
        private bool sampledStereo;
        private bool hasView;
        private float workerMs;

        private Effect shaderEffect;
        private Motion orderMotion;

        // Supported shaders share the buffer layout and sort by the original centers.
        // Change only our private material. Keep both buffers and any pending selection.
        public Shader SplatShader
        {
            get => material.shader;
            set
            {
                material.shader = value;
                shaderEffect = ShaderEffect(value);
            }
        }

        public static bool SupportsShader(Shader shader) => shader != null && shader.isSupported &&
            (shader == Shader.Find("SplatXR/SplatShader") || shader == Shader.Find("SplatXR/SplatEffectRadialReveal") ||
             shader == Shader.Find(DisintegrateShader) || shader == Shader.Find("SplatXR/SplatEffectGrow") ||
             shader == Shader.Find(RainShader) || shader == Shader.Find(PulseShader)) &&
            shader.keywordSpace.FindKeyword("SPLATXR_BUFFERED").isValid &&
            shader.keywordSpace.FindKeyword("SPLATXR_PACKED").isValid &&
            shader.keywordSpace.FindKeyword("SPLATXR_PAGED").isValid &&
            shader.keywordSpace.FindKeyword("SPLATXR_TRIM").isValid;

        public bool Packed { get; }
        public bool LodActive { get; }
        private int orderCount, orderProxyCount;
        private bool hideOrder;
        public int ProxyCount => hideOrder ? 0 : orderProxyCount;
        public float EstimatedPixels { get; private set; }
        public bool OverBudget { get; private set; }
        private QuestAdaptiveBudget feedback;
        private int lastSubmittedFrame;
        public float LastAppGpuMs => feedback.GpuMs;
        public float RefreshHz => feedback.RefreshHz;
        public float BudgetScale => feedback.Scale;
        public int AppliedSplatBudget { get; private set; }
        public float AppliedPixelBudget { get; private set; }
        public int SubmittedCount => hideOrder ? 0 : orderCount;
        public float SelectionMs { get; private set; }
        public float OrderAgeMs => displayedAt == 0 ? 0 : (float)((Time.realtimeSinceStartupAsDouble - displayedAt) * 1000);

        public static bool IsSupported => SystemInfo.supportsInstancing &&
            SystemInfo.graphicsShaderLevel >= 45 && SystemInfo.maxComputeBufferInputsVertex >= 2;

        // The global order needs one vertex buffer input. The paged shader
        // declares three more, even when only the first two pages are needed.
        internal static int RecordsPerPage(int count, int stride, long maxBytes, int inputs)
        {
            if (count <= 0 || stride <= 0) throw new ArgumentOutOfRangeException();
            long capacity = maxBytes / stride;
            if (capacity < 1 || inputs < 2)
                throw new NotSupportedException("Insufficient GPU storage for splat data and draw order.");
            if (count <= capacity) return count;
            if (inputs < 4)
                throw new NotSupportedException("Paged splats require four vertex buffer inputs including draw order.");
            if (count > 3 * capacity)
                throw new NotSupportedException($"{count} splats including proxies exceed three GPU pages " +
                    $"of {capacity} records each. Enable packing or reduce the source size.");
            return (int)capacity;
        }

        public QuestSplatRenderer(Material source, int originalCount, bool packed, QuestLodTree tree,
            long maxPageBytes = long.MaxValue, QuestScenePackage prepared = null)
        {
            if (prepared != null && (!packed || tree != null || originalCount != prepared.OriginalCount))
                throw new ArgumentException("Prepared scenes require their own packed LoD records.", nameof(prepared));
            Packed = packed;
            LodActive = tree != null || prepared != null;
            if (originalCount <= 0) throw new ArgumentException("Expected a nonempty splat source.");
            int count = prepared?.Records.Length ?? checked(originalCount + (tree == null ? 0 : tree.Proxies.Length));
            int stride = packed ? QuestPackedSplatData.Stride : 64;
            int capacity = RecordsPerPage(count, stride, Math.Min(maxPageBytes, SystemInfo.maxGraphicsBufferSize),
                SystemInfo.maxComputeBufferInputsVertex);
            pages = new GraphicsBuffer[1 + (count - 1) / capacity];
            preparing = prepared;
            if (prepared == null) upload = new Upload(originalCount, packed, tree, count);
            try
            {
                for (int i = 0; i < pages.Length; ++i)
                    pages[i] = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                        Math.Min(capacity, count - i * capacity), stride);
                properties.SetBuffer(DataId, pages[0]);
                if (pages.Length > 1)
                {
                    properties.SetInteger(PageSizeId, capacity);
                    properties.SetBuffer(Page1Id, pages[1]);
                    // Bind every declared slot. No ID addresses the unused last page.
                    properties.SetBuffer(Page2Id, pages.Length == 3 ? pages[2] : pages[0]);
                }
                properties.SetInteger(OriginalCountId, originalCount);
                material = new Material(source) { hideFlags = HideFlags.HideAndDontSave };
                shaderEffect = ShaderEffect(material.shader);
                batchSize = Math.Min(MaxBatchSize, originalCount);
                properties.SetInteger(BatchSizeId, batchSize);
                quads = new Mesh { name = "SplatXR Quest quads", hideFlags = HideFlags.HideAndDontSave };
                BuildQuads(quads, batchSize);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        // Fewer instances, in exactly the same transparent primitive order.
        // Store each slot in local Z. The shader uses XY only for the corners.
        private static void BuildQuads(Mesh mesh, int count)
        {
            var vertices = new Vector3[count * 4];
            var triangles = new int[count * 6];
            for (int i = 0; i < count; ++i)
            {
                int v = 4 * i, t = 6 * i;
                vertices[v] = new Vector3(-1, -1, i);
                vertices[v + 1] = new Vector3(1, -1, i);
                vertices[v + 2] = new Vector3(-1, 1, i);
                vertices[v + 3] = new Vector3(1, 1, i);
                triangles[t] = v;
                triangles[t + 1] = v + 2;
                triangles[t + 2] = v + 1;
                triangles[t + 3] = v + 2;
                triangles[t + 4] = v + 3;
                triangles[t + 5] = v + 1;
            }
            mesh.vertices = vertices;
            mesh.triangles = triangles;
            mesh.UploadMeshData(true);
        }

        // Prepared scenes arrive in GPU order. Upload only whole records, never
        // cross a page, then drop the CPU copy of the packed data.
        internal bool PreparePackage(float budgetMs)
        {
            if (Ready) return true;
            if (preparing == null) throw new InvalidOperationException("No prepared scene.");
            using (PackMarker.Auto())
            {
                double started = Time.realtimeSinceStartupAsDouble;
                int capacity = pages[0].count;
                var records = preparing.Records;
                while (uploaded < records.Length)
                {
                    int local = uploaded % capacity;
                    int count = Math.Min(16384, Math.Min(records.Length - uploaded, capacity - local));
                    pages[uploaded / capacity].SetData(records, uploaded, local, count);
                    uploaded += count;
                    if (uploaded < records.Length && (Time.realtimeSinceStartupAsDouble - started) * 1000 >= budgetMs)
                        return false;
                }
                selection = preparing.Selection;
                preparing = null;
                return true;
            }
        }

        // A partial upload owns the same pages as the final draw. No camera
        // or selection worker can see its contents until all bounds are ready.
        public bool Prepare(QuestSplatBinary.View view, Vector3[] positions, Vector3[] colors,
            float[] opacities, Vector3[] covA, Vector3[] covB, float budgetMs)
        {
            if (Ready) return true;
            if (boundsJob != null)
            {
                if (!boundsJob.Result.IsCompleted) return false;
                selection = boundsJob.Result.GetAwaiter().GetResult();
                boundsJob = null;
                return true;
            }
            using (PackMarker.Auto())
            {
                if (!upload.Advance(pages, view, positions, colors, opacities, covA, covB, budgetMs))
                    return false;
            }
            boundsJob = upload.Job;
            if (boundsJob == null) selection = upload.Selection;
            upload = null;
            return Ready;
        }

        // The worker never references Upload, its source, or any GPU resource.
        private sealed class BoundsJob
        {
            public readonly Task<QuestSplatSelection> Result;
            private volatile bool discarded;

            public BoundsJob(QuestSplatSelection candidate)
            {
                Result = Task.Run(() =>
                {
                    while (!discarded)
                        if (candidate.BuildBounds(16)) return candidate;
                    return null;
                });
            }

            public void Discard()
            {
                discarded = true;
                // Observe a fault even when this renderer has been torn down.
                _ = Result.ContinueWith(t => { _ = t.Exception; },
                    System.Threading.CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }

        // Retain only managed arrays between steps. Reopen borrowed binary
        // slices and proxy spans locally on every call on the main thread.
        private sealed class Upload
        {
            private readonly int originalCount;
            private readonly QuestLodTree tree;
            private readonly QuestSplatData[] full;
            private readonly QuestPackedSplatData[] compact;
            private readonly Vector3[] centers;
            private readonly float[] radii;
            private readonly CellWeights weights;
            private int offset;
            public int Count => centers.Length;
            public BoundsJob Job { get; private set; }
            public QuestSplatSelection Selection { get; private set; }

            public Upload(int originalCount, bool packed, QuestLodTree tree, int count)
            {
                this.originalCount = originalCount;
                this.tree = tree;
                int chunk = Math.Min(16384, count);
                if (packed) compact = new QuestPackedSplatData[chunk];
                else full = new QuestSplatData[chunk];
                centers = new Vector3[count];
                radii = new float[count];
                if (tree != null) weights = new CellWeights(tree.Cells);
            }

            private void Store(int i, int j, in QuestSplatData record)
            {
                if (compact != null) compact[j] = new QuestPackedSplatData(record);
                else full[j] = record;
                centers[i] = record.CenterOpacity;
                radii[i] = record.Radius * (compact != null ? 1.001f : 1f);
                if (weights != null) weights.Add(QuestLodPlanner.Weight(record));
            }

            public bool Advance(GraphicsBuffer[] pages, QuestSplatBinary.View view, Vector3[] positions,
                Vector3[] colors, float[] opacities, Vector3[] covA, Vector3[] covB, float budgetMs)
            {
                bool sliced = budgetMs > 0 && float.IsFinite(budgetMs);
                double start = Time.realtimeSinceStartupAsDouble;
                int chunk = sliced ? 1024 : 16384;
                ReadOnlySpan<QuestSplatData> proxies = tree == null ? default : tree.Proxies;
                do
                {
                    if (offset < Count)
                    {
                        // Only the GPU write offset is page-local. Source IDs, cell
                        // weights, bounds and the transparent draw order stay global.
                        int capacity = pages[0].count;
                        int page = offset / capacity;
                        int local = offset - page * capacity;
                        GraphicsBuffer data = pages[page];
                        int length = Math.Min(chunk, data.count - local);
                        int originals = Math.Clamp(originalCount - offset, 0, length);
                        if (view.Count > 0)
                        {
                            for (int j = 0; j < originals; ++j)
                            {
                                int i = offset + j;
                                Store(i, j, view[tree == null ? i : tree.OriginalIds[i]]);
                            }
                        }
                        else
                        {
                            for (int j = 0; j < originals; ++j)
                            {
                                int i = offset + j;
                                int id = tree == null ? i : tree.OriginalIds[i];
                                Store(i, j, new QuestSplatData(positions[id], colors[id], opacities[id], covA[id], covB[id]));
                            }
                        }
                        for (int j = originals; j < length; ++j)
                            Store(offset + j, j, proxies[offset + j - originalCount]);
                        if (compact != null) data.SetData(compact, 0, local, length);
                        else data.SetData(full, 0, local, length);
                        offset += length;
                    }
                    else
                    {
                        Selection ??= new QuestSplatSelection(centers, radii, tree, weights?.Values, deferBounds: true);
                        if (sliced && tree != null)
                        {
                            Job = new BoundsJob(Selection);
                            return true;
                        }
                        if (Selection.BuildBounds(sliced ? 16 : int.MaxValue)) return true;
                    }
                }
                while (!sliced || (Time.realtimeSinceStartupAsDouble - start) * 1000 < budgetMs);
                return false;
            }
        }

        // The upload visits all original cells, then levels 1, 2 and 3 of
        // each cell in turn. Accumulate without a float scratch array per splat.
        internal sealed class CellWeights
        {
            private readonly QuestLodCell[] cells;
            private int index, level, remaining;
            private float sum;
            internal readonly Vector4[] Values;

            internal CellWeights(QuestLodCell[] cells)
            {
                this.cells = cells;
                Values = new Vector4[cells.Length];
                remaining = cells[0].Count;
            }

            internal void Add(float weight)
            {
                sum += weight;
                if (--remaining > 0) return;
                Values[index][level] = sum;
                sum = 0;
                if (level == 0)
                {
                    if (++index == cells.Length) { index = 0; level = 1; }
                }
                else if (++level == 4)
                {
                    if (++index == cells.Length) return;
                    level = 1;
                }
                remaining = cells[index].Size(level);
            }
        }

        internal enum Effect { Static, Disintegrate, Rain, Pulse }

        private static Effect ShaderEffect(Shader shader)
        {
            switch (shader.name)
            {
                case DisintegrateShader: return Effect.Disintegrate;
                case RainShader: return Effect.Rain;
                case PulseShader: return Effect.Pulse;
                default: return Effect.Static;
            }
        }

        // Snapshot the full path, independent of effect time, stagger and loop phase.
        // Clipping and sorting run on a worker that must never read a material.
        internal readonly struct Motion
        {
            public readonly Effect Kind;
            private readonly Vector3 direction;
            private readonly float height, scale, streak;
            internal readonly Vector3 Offset, Extension;
            internal readonly float PulseAmplitude;
            public float RadiusScale => Kind == Effect.Pulse ? 1f + .3f * PulseAmplitude : Mathf.Max(1f, Mathf.Abs(scale));

            internal Motion(Effect kind, Vector3 rainDirection = default, float rainHeight = 0f,
                float rainScale = 1f, float streakLength = 0f, float pulseIntensity = 0f)
            {
                Kind = kind;
                PulseAmplitude = Mathf.Abs(pulseIntensity);
                direction = rainDirection;
                height = rainHeight;
                scale = rainScale;
                streak = streakLength;
                Vector3 unit = direction.sqrMagnitude > 1e-8f ? direction.normalized : Vector3.down;
                Offset = -height * unit;
                Extension = Mathf.Sqrt(8f) * streak * unit;
            }

            public static Motion Capture(Effect shader, Material source)
            {
                if (shader == Effect.Pulse && source.GetFloat(EffectActiveId) > 0.5f)
                    return new Motion(Effect.Pulse, pulseIntensity: source.GetFloat(InflationId));
                if (shader == Effect.Disintegrate &&
                    (source.GetFloat(EffectActiveId) > 0.5f || source.GetFloat(EffectTimeId) > 0f))
                    return new Motion(Effect.Disintegrate);
                if (shader == Effect.Rain && source.GetFloat(EffectActiveId) > 0.5f &&
                    source.GetFloat(EffectTimeId) < 1f)
                    return new Motion(Effect.Rain, source.GetVector(RainDirectionId), source.GetFloat(RainHeightId),
                        source.GetFloat(RainScaleId), source.GetFloat(StreakLengthId));
                return default;
            }

            // The offset is measured in local units AFTER _ScaleFactor. Use the
            // unscaled model here, including reflection and possible parent shear.
            // Max absolute row sum of M^T M bounds its largest eigenvalue.
            internal float PulsePadding(Matrix4x4 model)
            {
                if (Kind != Effect.Pulse) return 0f;
                Vector3 x = model.GetColumn(0), y = model.GetColumn(1), z = model.GetColumn(2);
                float xy = Mathf.Abs(Vector3.Dot(x, y)), xz = Mathf.Abs(Vector3.Dot(x, z));
                float yz = Mathf.Abs(Vector3.Dot(y, z));
                float max = Mathf.Max(x.sqrMagnitude + xy + xz,
                    Mathf.Max(y.sqrMagnitude + xy + yz, z.sqrMagnitude + xz + yz));
                return .100001f * PulseAmplitude * Mathf.Sqrt(max);
            }

            public bool Matches(in Motion other) => Kind == other.Kind && PulseAmplitude == other.PulseAmplitude &&
                (Kind != Effect.Rain ||
                (direction.Equals(other.direction) && height == other.height && scale == other.scale && streak == other.streak));

            public void Expand(Plane[] planes)
            {
                if (Kind != Effect.Rain) return;
                // The center travels from Offset to zero and the streak can
                // extend on either side. Each world plane needs its own pad.
                for (int i = 0; i < planes.Length; ++i)
                {
                    Vector3 n = planes[i].normal;
                    planes[i].distance += Mathf.Max(0f, Vector3.Dot(n, Offset)) +
                        Mathf.Abs(Vector3.Dot(n, Extension));
                }
            }

            public void ApplyRain(Material target)
            {
                target.SetVector(RainDirectionId, direction);
                target.SetFloat(RainHeightId, height);
                target.SetFloat(RainScaleId, scale);
                target.SetFloat(StreakLengthId, streak);
            }
        }

        private struct View
        {
            public Matrix4x4 Matrix, Left, Right;
            public Vector3 Eye, CropMin, CropMax, Rotation;
            public Quaternion InverseCropRotation;
            public bool Stereo, Crop, Predicting, PreciseDistance;
            public Motion Motion;
            public float Padding;
            public QuestLodView Lod;

            public bool Matches(in View other) =>
                Matrix == other.Matrix && Left == other.Left && Right == other.Right &&
                Eye == other.Eye && Stereo == other.Stereo && Padding == other.Padding &&
                Motion.Matches(other.Motion) &&
                // A turn can cross the same pose twice with opposite velocities.
                !Predicting && !other.Predicting && PreciseDistance == other.PreciseDistance &&
                Lod.SplatBudget == other.Lod.SplatBudget && Lod.PixelBudget == other.Lod.PixelBudget &&
                Lod.PeripheralReduction == other.Lod.PeripheralReduction &&
                Lod.PrioritizeLocalDetail == other.Lod.PrioritizeLocalDetail &&
                Lod.HalfSize == other.Lod.HalfSize && Lod.Near == other.Lod.Near && Lod.Far == other.Lod.Far &&
                Crop == other.Crop && (!Crop || (CropMin == other.CropMin && CropMax == other.CropMax && Rotation == other.Rotation));
        }

        public void Render(Camera camera, Material source, Transform transform, float interval, float padding,
            bool crop, Vector3 cropMin, Vector3 cropMax, Vector3 rotation, int splatBudget, float pixelBudget,
            QuestTurnMode turnMode = QuestTurnMode.Standard, bool trimEdges = false, float backdropStart = 0f,
            float peripheralPriority = 1f, bool denseProxies = false, bool preciseDistance = false,
            Camera portalLeft = null, Camera portalRight = null, bool prioritizeLocalDetail = false, bool submit = true,
            QuestDisplayTiming timing = default)
        {
            if (!Ready) return;
            bool pair = portalLeft != null && portalRight != null;
            Matrix4x4 model = transform.localToWorldMatrix;
            var motion = Motion.Capture(shaderEffect, source);
            var view = new View
            {
                Matrix = model * Matrix4x4.Scale(Vector3.one * source.GetFloat(ScaleId)),
                Eye = camera.transform.position, Stereo = pair || camera.stereoEnabled,
                Motion = motion,
                Padding = Mathf.Max(0, padding) + motion.PulsePadding(model) +
                    (motion.Kind == Effect.Disintegrate ? DisintegratePadding : 0f),
                PreciseDistance = preciseDistance,
                Crop = crop, CropMin = cropMin, CropMax = cropMax, Rotation = rotation
            };
            int height = LodActive ? camera.scaledPixelHeight : 0;
            int width = LodActive ? camera.scaledPixelWidth : 0;
            // Track every pose, even if a worker owns the previous snapshot.
            // Publishing the last unpredicted view after a stop must also count
            // as a change when the camera matrices haven't moved again.
            QuestTurn hint = default;
            if (sampledStereo != view.Stereo) turnTracker = default;
            sampledStereo = view.Stereo;
            if (turnMode != QuestTurnMode.Standard && LodActive && !camera.orthographic)
            {
                var turn = turnTracker.Sample(camera, Time.realtimeSinceStartupAsDouble, camera.transform.rotation);
                interval = turn.Interval(interval);
                hint = turn.DetailHint(turnMode);
                view.Predicting = hint.Predicting;
            }
            else turnTracker = default;
            Matrix4x4 lp = default, rp = default;
            if (pair)
            {
                // One selection in the union of the two actual offscreen frusta.
                lp = portalLeft.projectionMatrix;
                rp = portalRight.projectionMatrix;
                view.Left = lp * portalLeft.worldToCameraMatrix;
                view.Right = rp * portalRight.worldToCameraMatrix;
                if (LodActive)
                {
                    width = portalLeft.targetTexture.width;
                    height = portalLeft.targetTexture.height;
                    view.Lod.Left = new QuestLodEye(view.Left, lp, hint);
                    view.Lod.Right = new QuestLodEye(view.Right, rp, hint);
                }
            }
            else if (view.Stereo)
            {
                lp = camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left);
                rp = camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Right);
                view.Left = lp * camera.GetStereoViewMatrix(Camera.StereoscopicEye.Left);
                view.Right = rp * camera.GetStereoViewMatrix(Camera.StereoscopicEye.Right);
                if (LodActive)
                {
                    int eyeHeight = UnityEngine.XR.XRSettings.eyeTextureHeight;
                    if (eyeHeight > 0) height = eyeHeight;
                    int eyeWidth = UnityEngine.XR.XRSettings.eyeTextureWidth;
                    if (eyeWidth > 0) width = eyeWidth;
                    view.Lod.Left = new QuestLodEye(view.Left, lp, hint);
                    view.Lod.Right = new QuestLodEye(view.Right, rp, hint);
                }
            }
            else
            {
                view.Left = camera.cullingMatrix;
                if (LodActive)
                {
                    lp = camera.projectionMatrix;
                    view.Lod.Left = new QuestLodEye(view.Left, lp, hint);
                }
            }
            if (LodActive)
            {
                view.Lod.HalfSize = new Vector2(width * 0.5f, height * 0.5f);
                view.Lod.Near = camera.nearClipPlane;
                view.Lod.Far = camera.farClipPlane;
                if (pair)
                {
                    // Portal projection matrices can override the serialized clip planes.
                    var l = lp.decomposeProjection;
                    var r = rp.decomposeProjection;
                    view.Lod.Near = Mathf.Min(l.zNear, r.zNear);
                    view.Lod.Far = Mathf.Max(l.zFar, r.zFar);
                }
                if (timing.Enabled && (splatBudget > 0 || pixelBudget > 0))
                {
                    int frame = Time.frameCount;
                    bool matchingDraw = HasOrder && lastSubmittedFrame == unchecked(frame - 1) &&
                        AppliedSplatBudget == feedback.Limit(splatBudget) &&
                        AppliedPixelBudget == feedback.LimitPixels(pixelBudget);
                    feedback.Sample(frame, timing.GpuSeconds, timing.RefreshHz, matchingDraw);
                    splatBudget = feedback.Limit(splatBudget);
                    pixelBudget = feedback.LimitPixels(pixelBudget);
                }
                else feedback = default;
                view.Lod.SplatBudget = splatBudget;
                view.Lod.PixelBudget = pixelBudget;
                view.Lod.PrioritizeLocalDetail = prioritizeLocalDetail;
                if (!camera.orthographic && peripheralPriority >= 0.1f && peripheralPriority < 1f)
                    view.Lod.PeripheralReduction = 1f - peripheralPriority;
            }

            if (pending != null && pending.IsCompleted)
            {
                int count = pending.GetAwaiter().GetResult();
                pending = null;
                // An in-flight stationary selection might omit splats moving into view.
                if (motion.Kind == Effect.Static || lastView.Motion.Kind == motion.Kind)
                    PublishOrder(count);
            }

            double now = Time.realtimeSinceStartupAsDouble;
            if (pending == null && (!hasView || !motion.Matches(lastView.Motion) ||
                (now - startedAt >= interval && !view.Matches(lastView))))
            {
                // Plane arrays and lastView are immutable for the duration of one task.
                // The worker never touches a camera, material, mesh or graphics buffer.
                ExtractPlanes(view.Left, left, hint.Limits(lp, false), motion);
                if (view.Stereo) ExtractPlanes(view.Right, right, hint.Limits(rp, false), motion);
                startedAt = now;
                view.InverseCropRotation = crop ? Quaternion.Inverse(Quaternion.Euler(rotation)) : Quaternion.identity;
                lastView = view;
                hasView = true;
                pending = Task.Run(Select);
            }

            // Rain starts fully transparent. Never show the completed model
            // while waiting for the first order that covers the fall path.
            // Keep the order for the next visible frame, even when paused at zero.
            hideOrder = motion.Kind == Effect.Rain &&
                (orderMotion.Kind != Effect.Rain || source.GetFloat(EffectTimeId) <= 0f);
            if (!submit || SubmittedCount == 0) return;
            lastSubmittedFrame = Time.frameCount;
            using (DrawMarker.Auto())
            {
                // Keep the source asset and its keyword state intact, including in Play Mode.
                material.CopyPropertiesFromMaterial(source);
                // Keep the last complete order. Time and color remain live. If the
                // rain path changes every frame, draw the path covered by that order
                // until the worker publishes the next one, without starving updates.
                if (motion.Kind == Effect.Disintegrate && motion.Kind != orderMotion.Kind)
                {
                    material.SetFloat(EffectActiveId, 0f);
                    material.SetFloat(EffectTimeId, 0f);
                    motion = default;
                }
                else if (motion.Kind == Effect.Pulse && motion.PulseAmplitude > orderMotion.PulseAmplitude)
                {
                    // A previous order may not cover a larger swing. Keep the
                    // phase live, limiting only our private copy until publication.
                    float limit = orderMotion.PulseAmplitude;
                    material.SetFloat(InflationId, Mathf.Clamp(source.GetFloat(InflationId), -limit, limit));
                }
                else if (motion.Kind == Effect.Rain && !motion.Matches(orderMotion))
                {
                    motion = orderMotion;
                    motion.ApplyRain(material);
                }
                material.enableInstancing = true;
                material.EnableKeyword("SPLATXR_BUFFERED");
                if (pages.Length > 1) material.EnableKeyword("SPLATXR_PAGED");
                else material.DisableKeyword("SPLATXR_PAGED");
                if (Packed) material.EnableKeyword("SPLATXR_PACKED");
                else material.DisableKeyword("SPLATXR_PACKED");
                if (denseProxies && ProxyCount > 0) material.EnableKeyword("SPLATXR_DENSE_PROXIES");
                else material.DisableKeyword("SPLATXR_DENSE_PROXIES");
                if (trimEdges)
                {
                    material.EnableKeyword("SPLATXR_TRIM");
                    properties.SetFloat(BackdropId, backdropStart > 0f ? backdropStart * backdropStart : 0f);
                }
                else material.DisableKeyword("SPLATXR_TRIM");
                properties.SetMatrix(MatrixId, model);
                var renderParams = new RenderParams(material)
                {
                    camera = pair ? portalLeft : camera,
                    layer = transform.gameObject.layer,
                    worldBounds = WorldBounds(selection.LocalBounds, view.Matrix, view.Padding, motion),
                    matProps = properties,
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = false,
                    lightProbeUsage = LightProbeUsage.Off
                };
                int instances = 1 + (SubmittedCount - 1) / batchSize;
                Graphics.RenderMeshPrimitives(renderParams, quads, 0, instances);
                if (pair)
                {
                    renderParams.camera = portalRight;
                    Graphics.RenderMeshPrimitives(renderParams, quads, 0, instances);
                }
            }
        }

        private void PublishOrder(int count)
        {
            orderMotion = lastView.Motion;
            orderCount = count;
            AppliedSplatBudget = lastView.Lod.SplatBudget;
            AppliedPixelBudget = lastView.Lod.PixelBudget;
            orderProxyCount = selection.ProxyCount;
            EstimatedPixels = selection.EstimatedPixels;
            OverBudget = selection.OverBudget;
            SelectionMs = workerMs;
            displayedAt = startedAt;
            if (count > 0)
            {
                using (UploadMarker.Auto())
                {
                    front ^= 1;
                    // Size the inactive buffer from the completed plan. Keep the
                    // other buffer intact while the previous draw may still need it.
                    if (orders[front] == null || orders[front].count < count)
                    {
                        var replacement = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                            selection.Order.Length, sizeof(uint));
                        orders[front]?.Dispose();
                        orders[front] = replacement;
                    }
                    orders[front].SetData(selection.Order, 0, 0, count);
                    properties.SetInteger(OrderCountId, count);
                    properties.SetBuffer(OrderId, orders[front]);
                }
            }
            HasOrder = true;
        }

        private static void ExtractPlanes(Matrix4x4 clip, Plane[] planes, Vector4 limits, in Motion motion)
        {
            if (motion.Kind == Effect.Rain)
            {
                // Preserve the original effect's 1.2 NDC guard and any extra turn lead.
                limits.x = Mathf.Min(limits.x, -1.2f);
                limits.y = Mathf.Max(limits.y, 1.2f);
                limits.z = Mathf.Min(limits.z, -1.2f);
                limits.w = Mathf.Max(limits.w, 1.2f);
            }
            GeometryUtility.CalculateFrustumPlanes(QuestTurn.Expand(clip, limits), planes);
            motion.Expand(planes);
        }

        internal static Bounds WorldBounds(Bounds bounds, Matrix4x4 matrix, float padding, Motion motion = default)
        {
            Vector3 e = bounds.extents * motion.RadiusScale;
            Vector3 width = Vector3.zero;
            for (int axis = 0; axis < 3; ++axis)
                width[axis] = Mathf.Abs(matrix[axis, 0]) * e.x + Mathf.Abs(matrix[axis, 1]) * e.y +
                    Mathf.Abs(matrix[axis, 2]) * e.z + Mathf.Max(0f, padding);
            Vector3 center = matrix.MultiplyPoint3x4(bounds.center);
            if (motion.Kind == Effect.Rain)
            {
                center += motion.Offset * 0.5f;
                for (int axis = 0; axis < 3; ++axis)
                    width[axis] += Mathf.Abs(motion.Offset[axis]) * 0.5f + Mathf.Abs(motion.Extension[axis]);
            }
            return new Bounds(center, width * 2);
        }

        private int Select()
        {
            using (SelectMarker.Auto())
            {
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                int count = selection.Select(lastView.Matrix, lastView.Eye, left, lastView.Stereo ? right : null,
                    lastView.Padding, lastView.Crop, lastView.CropMin, lastView.CropMax,
                    lastView.InverseCropRotation, lastView.Lod, lastView.PreciseDistance, lastView.Motion.RadiusScale);
                workerMs = (float)((System.Diagnostics.Stopwatch.GetTimestamp() - start) *
                    1000.0 / System.Diagnostics.Stopwatch.Frequency);
                return count;
            }
        }

        public void Dispose()
        {
            // An outstanding worker owns only its managed snapshot. It can finish
            // without blocking the main thread or writing to a replacement renderer.
            boundsJob?.Discard();
            boundsJob = null;
            foreach (var page in pages) page?.Dispose();
            foreach (var order in orders) order?.Dispose();
            DestroyOwned(quads);
            DestroyOwned(material);
        }

        private static void DestroyOwned(Object owned)
        {
            if (owned == null) return;
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                Object.DestroyImmediate(owned);
                return;
            }
#endif
            Object.Destroy(owned);
        }
    }
}
