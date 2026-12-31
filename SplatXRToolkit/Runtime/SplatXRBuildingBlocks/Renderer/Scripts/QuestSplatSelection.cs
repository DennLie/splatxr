using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using UnityEngine;

[assembly: InternalsVisibleTo("SplatXRToolkit.Tests.Editor")]
[assembly: InternalsVisibleTo("SplatXRToolkit.Tests.PlayMode")]

namespace SplatXR
{
    // One instance per dataset. Centers and radii stay immutable. Select runs on one worker
    // at a time and overwrites the first returned-count elements of Order.
    internal sealed class QuestSplatSelection
    {
        private const int BlockSize = 256;
        private readonly Vector3[] centers;
        private readonly float[] radii;
        private readonly Bounds[] blocks;
        private readonly Bounds[] centerBounds;
        private readonly BlockMasks[] blockMasks;
        // Each run of adjacent spatial cells shares a conservative plane test.
        private const int GroupSize = 32;
        private readonly BlockGroup[] groups;

        // Preserve the actual center and extent values used by ClipBlock. An
        // aggregate AABB reconstructed from its corners can shrink by rounding.
        private struct BlockGroup
        {
            public Vector3 Low, High, Extents;

            public void Include(Bounds block, bool first)
            {
                Low = first ? block.center : Vector3.Min(Low, block.center);
                High = first ? block.center : Vector3.Max(High, block.center);
                Extents = first ? block.extents : Vector3.Max(Extents, block.extents);
            }
        }

        private struct BlockMasks
        {
            public int Left, Right;
            // Tight center limits across all four levels. The conservative
            // block used for rejection also includes the support radii.
            public Vector3 Min, Max;
        }
        private readonly Frustum leftEye = new Frustum();
        private readonly Frustum rightEye = new Frustum();
        private readonly int originalCount;
        private int[] candidates;
        private ushort[] keys;
        private int[] buckets = Array.Empty<int>();
        private DepthRadix depth;
        internal bool CanSortExact => centers.Length > 0 && centers.Length <= FirstTag;
        // Only inspect after joining the worker, before detaching its output.
        internal bool UsedExactDistance { get; private set; }
        internal int FilledVisibleCount { get; private set; }
        internal int ExactScratchBytes => depth?.Bytes ?? 0;

        // Join first. A switch to a different renderer path may not call
        // Select again. Keep the published prefix and the planner intact.
        internal void ReleaseExactScratch()
        {
            depth = null;
            UsedExactDistance = false;
        }

        private readonly QuestLodPlanner planner;
        internal Vector3[] Centers => centers;
        internal int Originals => originalCount;
        // Only between joining and rescheduling the matching sort. The
        // group reuses a single 16-bit scatter. Reject multi-pass snapshots
        // here so a newly joined group will recapture from the final IDs.
        internal QuestScanOrder.Result CaptureGroup(QuestScanOrder list, QuestScanOrder.Source target,
            ReadOnlySpan<int> gpuIds, int version, in Matrix4x4 matrix, in Vector3 eye) =>
            refined || buckets.Length == 0 ? QuestScanOrder.Result.Stale : list.CaptureScatter(target, gpuIds, candidates, keys, buckets, version, matrix, eye);

        internal QuestScanOrder.Result CaptureBlendGroup(QuestScanOrder list, QuestScanOrder.Source target,
            ReadOnlySpan<int> gpuIds, int version, in Matrix4x4 matrix, in Vector3 eye,
            QuestLodBlend.Worker worker, in QuestLodBlend.Packet packet) =>
            refined || buckets.Length == 0 ? QuestScanOrder.Result.Stale :
                list.CaptureBlendScatter(target, gpuIds, candidates, keys, buckets, version,
                    matrix, eye, worker, packet);

        public int[] Order { get; private set; }
        public int ProxyCount { get; private set; }
        internal void SavePulseHistory() => planner?.SavePulseHistory();
        internal void RestorePulseHistory() => planner?.RestorePulseHistory();
        public float EstimatedPixels => planner?.EstimatedPixels ?? 0;
        public bool OverBudget => planner?.OverBudget ?? false;

        private readonly QuestLodCell[] cells;
        private readonly byte[] proxyOpacity;

        internal bool CanBlend => proxyOpacity != null && cells != null && centers.Length < (1 << 24);
        internal QuestLodBlend CreateBlend() => new QuestLodBlend(cells, originalCount, centers, proxyOpacity);
        internal bool CanCascade => CanBlend && centers.Length <= QuestLodCascade.FirstTag;
        internal QuestLodCascade CreateCascade() => new QuestLodCascade(cells, originalCount, centers, proxyOpacity);
        private int nextBlock;
        private Vector3 low, high;

        public QuestSplatSelection(Vector3[] centers, float[] radii, QuestLodTree tree = null,
            Vector4[] weights = null, bool deferBounds = false)
            : this(centers, radii, tree?.OriginalIds.Length ?? centers?.Length ?? 0,
                tree?.Cells, weights, tree?.Detail, deferBounds) { }

        // Prepared scenes already store the GPU records in spatial order.
        internal QuestSplatSelection(Vector3[] centers, float[] radii, int originalCount, QuestLodCell[] cells,
            Vector4[] weights, float[] detail, bool deferBounds, byte[] proxyOpacity = null)
        {
            this.centers = centers ?? throw new ArgumentNullException(nameof(centers));
            this.radii = radii ?? throw new ArgumentNullException(nameof(radii));
            if (radii.Length != centers.Length)
                throw new ArgumentException("Expected one radius per splat.", nameof(radii));

            this.originalCount = originalCount;
            this.cells = cells;
            this.proxyOpacity = proxyOpacity;
            Order = candidates = Array.Empty<int>();
            keys = Array.Empty<ushort>();
            if (cells != null)
            {
                planner = new QuestLodPlanner(cells, originalCount, weights, detail);
                blocks = new Bounds[cells.Length];
                centerBounds = new Bounds[cells.Length];
                blockMasks = new BlockMasks[cells.Length];
                groups = new BlockGroup[(cells.Length + GroupSize - 1) / GroupSize];
            }
            else
            {
                Order = new int[originalCount];
                blocks = new Bounds[(centers.Length + BlockSize - 1) / BlockSize];
            }

            if (blocks.Length == 0) return;
            low = high = centers[0];
            if (!deferBounds) BuildBounds(blocks.Length);
        }

        // Only the initialization path calls this. Each step finishes whole cells,
        // keeping partial bounds private until the last block is complete.
        internal bool BuildBounds(int batch)
        {
            if (batch <= 0) throw new ArgumentOutOfRangeException(nameof(batch));
            if (nextBlock == blocks.Length) return true;
            int end = nextBlock + Math.Min(batch, blocks.Length - nextBlock);
            for (int i = nextBlock; i < end; ++i)
            {
                // Without a hierarchy retain the contiguous blocks and source IDs.
                int start = i * BlockSize;
                var cell = cells != null ? cells[i] :
                    new QuestLodCell(start, Math.Min(BlockSize, originalCount - start), 0);
                Vector3 first = centers[cell.Start];
                var x = new AxisBounds(first.x);
                var y = new AxisBounds(first.y);
                var z = new AxisBounds(first.z);
                var originals = new Bounds(first, Vector3.zero);
                for (int range = 0; range < (cells == null ? 1 : 2); ++range)
                {
                    int begin = range == 0 ? cell.Start : originalCount + cell.ProxyStart;
                    int count = range == 0 ? cell.Count : cell.Size(1) + cell.Size(2) + cell.Size(3);
                    for (int j = begin; j < begin + count; ++j)
                    {
                        Vector3 p = centers[j];
                        float radius = radii[j];
                        x.Include(p.x, radius);
                        y.Include(p.y, radius);
                        z.Include(p.z, radius);
                        // Preserve the planner's floating-point order on the original centers.
                        if (cells != null && range == 0 && j != begin) originals.Encapsulate(p);
                    }
                }
                if (cells != null)
                {
                    centerBounds[i] = originals;
                    blockMasks[i].Min = new Vector3(x.MinCenter, y.MinCenter, z.MinCenter);
                    blockMasks[i].Max = new Vector3(x.MaxCenter, y.MaxCenter, z.MaxCenter);
                }
                var min = new Vector3(x.Min, y.Min, z.Min);
                var max = new Vector3(x.Max, y.Max, z.Max);
                blocks[i] = Support(min, max);
                if (groups != null) groups[i / GroupSize].Include(blocks[i], i % GroupSize == 0);
                low = Vector3.Min(low, min);
                high = Vector3.Max(high, max);
            }
            nextBlock = end;
            if (end < blocks.Length) return false;
            LocalBounds = Support(low, high);
            return true;
        }

        internal Bounds LocalBounds { get; private set; }

        // Accumulate both intervals in one pass without building temporary boxes
        // or repeatedly converting their extrema back to centers and extents.
        private struct AxisBounds
        {
            public float Min, Max, MinCenter, MaxCenter;

            public AxisBounds(float first) => Min = Max = MinCenter = MaxCenter = first;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void Include(float point, float radius)
            {
                if (point < MinCenter) MinCenter = point;
                if (point > MaxCenter) MaxCenter = point;
                if (point - radius < Min) Min = point - radius;
                if (point + radius > Max) Max = point + radius;
            }
        }

        private static Bounds Support(Vector3 low, Vector3 high)
        {
            Vector3 middle = low * .5f + high * .5f;
            Vector3 half = Vector3.Max(middle - low, high - middle);
            // Cover rounding of center +/- radius and the conversion back to
            // center and extents. Scale by endpoint magnitude even for a tiny
            // support far from the origin. Do not feed this pad to the planner.
            const float guard = 2f / (1 << 23);
            return new Bounds { center = middle, extents = half + guard * Vector3.Max(-low, high) };
        }

        // Called only between jobs. The caller owns the detached output until it
        // supplies that array again. Sorting scratch stays with the selector.
        internal int[] ExchangeOrder(int[] spare)
        {
            UsedExactDistance = false;
            FilledVisibleCount = 0;
            var completed = Order;
            Order = spare ?? Array.Empty<int>();
            return completed;
        }

        // Only after joining a live selection. A prepared-view request can
        // overtake a completed blend before even its first upload. Restore
        // the clean order and matching metadata for normal live fallback.
        internal int DropOutgoing(QuestLodBlend.Worker completed, int count)
        {
            int clean = QuestLodBlend.Compact(Order, count, completed.Positions, completed.Extras);
            ProxyCount -= completed.Extras;
            return clean;
        }

        internal int DropOutgoing(QuestLodCascade.Worker completed, int count)
        {
            if (completed.Extras == 0) return count;
            int clean = QuestLodCascade.Compact(Order, count);
            if (count - clean != completed.Extras)
                throw new InvalidOperationException("Stale original transition.");
            ProxyCount -= completed.Extras;
            return clean;
        }

        // Keep the existing growth policy outside the opt-in exact path.
        // No copy is needed. The completed prefix is uploaded before the next Select.
        private void EnsureCapacity(int required)
        {
            if (depth != null)
            {
                if (required <= Order.Length && required <= depth.Capacity) return;
                int slots = 1;
                if (required > 16384) slots = (required + 16383) & ~16383;
                else while (slots < required) slots *= 2;
                slots = Math.Min(slots, originalCount);
                if (required > Order.Length) Order = new int[slots];
                depth.Reserve(slots);
                return;
            }
            if (required <= Order.Length && required <= keys.Length) return;
            int capacity = 1;
            while (capacity < required && capacity <= originalCount / 2) capacity *= 2;
            if (capacity < required) capacity = originalCount;
            if (required > Order.Length) Order = new int[capacity];
            if (required <= keys.Length) return;
            candidates = new int[capacity];
            keys = new ushort[capacity];
        }

        public int Select(Matrix4x4 localToWorld, Vector3 cameraPosition, Plane[] left, Plane[] right,
            float padding, bool crop, Vector3 cropMin, Vector3 cropMax, Quaternion inverseCropRotation,
            QuestLodView lodView = default, bool preciseDistance = false, float radiusScale = 1f,
            QuestLodBlend.Worker blend = null, bool refineDistance = false,
            QuestLodCascade.Worker cascade = null)
        {
            UsedExactDistance = false;
            FilledVisibleCount = 0;
            if (cascade != null && (blend != null || !CanCascade || !preciseDistance || !refineDistance || crop))
                throw new InvalidOperationException("Unsupported cascade selection.");
            if (nextBlock != blocks.Length)
                throw new InvalidOperationException("Splat bounds are not ready.");
            bool cull = left != null && left.Length != 0;
            bool stereo = cull && right != null && right.Length != 0;
            if (cull) leftEye.Set(left, localToWorld, padding, radiusScale);
            if (stereo) rightEye.Set(right, localToWorld, padding, radiusScale);
            Vector3 cropCenter = (cropMin + cropMax) * 0.5f;
            Vector3 halfSize = (cropMax - cropMin) * 0.5f;
            ProxyCount = 0;
            refined = refineDistance && preciseDistance && centers.Length <= FirstTag;
            bool live = planner != null && cull && !crop && preciseDistance &&
                lodView.SkipPixelEstimate && lodView.PixelBudget <= 0f && lodView.StabilizeLod &&
                lodView.SplatBudget > 0;
            lodView.FillVisible &= live && lodView.SplatBudget < originalCount;
            if (lodView.ExactDistance && live && refined && CanSortExact)
            {
                if (depth == null)
                {
                    candidates = buckets = Array.Empty<int>();
                    keys = Array.Empty<ushort>();
                    depth = new DepthRadix();
                }
            }
            else
            {
                depth = null;
                if (buckets.Length == 0) buckets = new int[1 << 16];
            }
            if (planner != null)
            {
                planner.Begin(lodView, localToWorld, centerBounds);
                int leftPlanes = 0, rightPlanes = -1;
                for (int i = 0; i < blocks.Length; ++i)
                {
                    // Only the undecided planes need a per-block test. Keep separate
                    // masks for asymmetric eyes and preserve the original cell order.
                    if (cull && i % GroupSize == 0)
                    {
                        ref readonly BlockGroup group = ref groups[i / GroupSize];
                        leftPlanes = leftEye.ClipGroup(group);
                        if (stereo) rightPlanes = rightEye.ClipGroup(group);
                    }
                    Bounds block = blocks[i];
                    bool outside = false;
                    if (crop)
                    {
                        Vector3 p = inverseCropRotation * (block.center - cropCenter);
                        float radius = block.extents.magnitude;
                        outside = Math.Abs(p.x) > halfSize.x + radius || Math.Abs(p.y) > halfSize.y + radius ||
                            Math.Abs(p.z) > halfSize.z + radius;
                    }
                    // Retain which planes intersect each cell. The selected level
                    // is contained by the same conservative bounds.
                    ref BlockMasks masks = ref blockMasks[i];
                    masks.Left = outside ? -1 : leftPlanes <= 0 ? leftPlanes : leftEye.ClipBlock(block, leftPlanes);
                    masks.Right = outside ? -1 : rightPlanes <= 0 ? rightPlanes : rightEye.ClipBlock(block, rightPlanes);
                    planner.Consider(i, centerBounds[i], localToWorld, masks.Left >= 0, masks.Right >= 0);
                }
                planner.Refine();
                int required = planner.PlannedCount;
                int slack = cascade != null ? QuestLodCascade.MaxExtra : blend != null ? QuestLodBlend.MaxExtra : 0;
                if (slack > 0 && lodView.SplatBudget > required)
                    required = Math.Min(originalCount, Math.Min(lodView.SplatBudget, required + slack));
                if (lodView.FillVisible) required = Math.Max(required, planner.FillCapacity);
                EnsureCapacity(required);
            }
            else
            {
                // A caller can detach the last order even without a LoD planner.
                EnsureCapacity(originalCount);
            }
            // Fold camera translation into the transform once per view. This also
            // avoids constructing two Vector3s per candidate in the inner loop.
            localToWorld.m03 -= cameraPosition.x;
            localToWorld.m13 -= cameraPosition.y;
            localToWorld.m23 -= cameraPosition.z;
            // Use the short path only for exactly diagonal linear transforms.
            bool diagonal = localToWorld.m01 == 0 && localToWorld.m02 == 0 &&
                localToWorld.m10 == 0 && localToWorld.m12 == 0 &&
                localToWorld.m20 == 0 && localToWorld.m21 == 0;
            if (depth != null) depth.Begin();
            else Array.Clear(buckets, 0, refined ? LowBins + 256 : buckets.Length);
            int count = 0;
            int[] visible = null;
            if (lodView.FillVisible && !planner.OverBudget)
            {
                // In the two-pass path candidates[] is idle until scattering.
                // With a single pass or exact records, Order[] is idle.
                visible = depth == null && refined ? candidates : Order;
                int limit = Math.Min(lodView.SplatBudget, Math.Min(Order.Length, depth?.Capacity ?? candidates.Length));
                int spare = cascade != null ? QuestLodCascade.MaxExtra : blend != null ? QuestLodBlend.MaxExtra : 0;
                int removed = CaptureEdges(visible);
                int free = limit - (planner.PlannedCount - removed) - spare;
                if (removed > 0 && free >= 12)
                {
                    for (int b = 0; b < blocks.Length; ++b)
                    {
                        ref readonly BlockMasks mark = ref blockMasks[b];
                        if (mark.Left >= -1 && (mark.Left == 0 || mark.Right == 0))
                            planner.OfferVisible(b);
                    }
                    FilledVisibleCount = planner.PromoteVisible(free);
                }
            }

            for (int b = 0; b < blocks.Length; ++b)
            {
                bool proxy = false;
                int start = b * BlockSize;
                int size = Math.Min(BlockSize, centers.Length - start);
                if (planner != null && !planner.Range(b, out start, out size, out proxy)) continue;
                int leftMask = planner != null ? blockMasks[b].Left : cull ? leftEye.ClipBlock(blocks[b]) : 0;
                int rightMask = planner != null ? blockMasks[b].Right : stereo ? rightEye.ClipBlock(blocks[b]) : -1;
                if (leftMask < -1 && visible != null)
                {
                    if (rightMask == size) cascade?.Observe(b, start, size, count);
                    GatherEdges(visible, -2 - leftMask, rightMask, count, localToWorld, diagonal);
                    if (proxy) ProxyCount += rightMask;
                    count += rightMask;
                    continue;
                }
                if (leftMask < 0 && rightMask < 0) continue;
                bool clip = leftMask != 0 && rightMask != 0;
                if (clip)
                {
                    // Skip the extra box test for tiny ranges. An eye containing
                    // every center makes the whole range visible in the stereo union.
                    var limits = size >= 16 ? blockMasks : null;
                    if (leftMask > 0) clip = leftEye.Prepare(leftMask, limits, b);
                    if (clip && rightMask > 0) clip = rightEye.Prepare(rightMask, limits, b);
                }

                int end = start + size;
                int before = count;
                // The whole proxy range and its parent must fit in one
                // eye. Do not mix partially clipped or cropped groups.
                if (blend != null && proxy && !crop && !clip)
                    blend.Observe(b, start, size, before);
                if (diagonal && !clip && !crop)
                {
                    if (preciseDistance)
                    {
                        AddDenseRange(start, end, count, localToWorld);
                        count += size;
                    }
                    else
                    {
                        for (int i = start; i < end; ++i)
                        {
                            ref readonly Vector3 center = ref centers[i];
                            float x = localToWorld.m00 * center.x + localToWorld.m03;
                            float y = localToWorld.m11 * center.y + localToWorld.m13;
                            float z = localToWorld.m22 * center.z + localToWorld.m23;
                            AddCandidate(i, count++, x, y, z, false);
                        }
                    }
                    cascade?.Observe(b, start, size, before);
                    if (proxy) ProxyCount += size;
                    continue;
                }
                if (diagonal && !crop && preciseDistance)
                {
                    count = AddCrossingRange(start, end, count, localToWorld, leftMask > 0, rightMask > 0);
                    if (count - before == size) cascade?.Observe(b, start, size, before);
                    if (proxy) ProxyCount += count - before;
                    continue;
                }
                for (int i = start; i < end; ++i)
                {
                    Vector3 center = centers[i];
                    if (crop)
                    {
                        Vector3 p = inverseCropRotation * (center - cropCenter);
                        if (Math.Abs(p.x) > halfSize.x || Math.Abs(p.y) > halfSize.y || Math.Abs(p.z) > halfSize.z)
                            continue;
                    }
                    if (clip && !(leftMask > 0 && leftEye.Intersects(center, radii[i])) &&
                                !(rightMask > 0 && rightEye.Intersects(center, radii[i])))
                        continue;

                    float x = localToWorld.m00 * center.x + localToWorld.m01 * center.y + localToWorld.m02 * center.z + localToWorld.m03;
                    float y = localToWorld.m10 * center.x + localToWorld.m11 * center.y + localToWorld.m12 * center.z + localToWorld.m13;
                    float z = localToWorld.m20 * center.x + localToWorld.m21 * center.y + localToWorld.m22 * center.z + localToWorld.m23;
                    AddCandidate(i, count++, x, y, z, preciseDistance);
                }
                if (count - before == size) cascade?.Observe(b, start, size, before);
                if (proxy) ProxyCount += count - before;
            }

            int capacity = refined ? Math.Min(Order.Length, depth?.Capacity ?? candidates.Length) : Order.Length;
            int extra = cascade != null ? cascade.FinishLive(count, capacity, localToWorld, buckets, Order, depth) :
                blend?.FinishLive(count, capacity, localToWorld, buckets, refined, depth) ?? 0;
            if (count == 0) return 0;
            if (depth != null)
            {
                depth.Sort(count, extra, Order, cascade?.DepthSplits ?? blend?.Positions, blend != null);
                if (extra != 0) blend?.CompleteExact();
                ProxyCount += extra;
                UsedExactDistance = true;
                return count + extra;
            }
            if (refined)
            {
                SortRefined(count, extra, blend, cascade);
                ProxyCount += extra;
                return count + extra;
            }
            // Descending prefix offsets, then scatter in input order for deterministic ties.
            Prefix(buckets, 0, buckets.Length);
            if (extra != 0)
            {
                blend.Scatter(candidates, keys, buckets, Order, count);
                ProxyCount += extra;
                return count + extra;
            }
            for (int i = 0; i < count; ++i)
                Order[buckets[keys[i]]++] = candidates[i];
            return count;
        }

        // Only cells requiring per-splat tests get an entry in the idle
        // output buffer. Mark.Left <= -2 encodes the start, Right the count.
        private int CaptureEdges(int[] visible)
        {
            int rejects = 0, pos = 0;
            for (int b = 0; b < blocks.Length; ++b)
            {
                ref BlockMasks mark = ref blockMasks[b];
                int l = mark.Left, r = mark.Right;
                if (l == 0 || r == 0 || (l < 0 && r < 0)) continue;
                if (!planner.Range(b, out int start, out int size, out _)) continue;
                var limits = size >= 16 ? blockMasks : null;
                if (l > 0 && !leftEye.Prepare(l, limits, b)) { mark.Left = 0; continue; }
                if (r > 0 && !rightEye.Prepare(r, limits, b)) { mark.Right = 0; continue; }
                int at = pos;
                for (int i = start; i < start + size; ++i)
                {
                    var p = centers[i];
                    float radius = radii[i];
                    if ((l > 0 && leftEye.Intersects(p, radius)) || (r > 0 && rightEye.Intersects(p, radius)))
                        visible[pos++] = i;
                }
                mark.Left = -2 - at;
                mark.Right = pos - at;
                rejects += size - mark.Right;
            }
            return rejects;
        }

        private void GatherEdges(int[] visible, int at, int n, int pos, in Matrix4x4 matrix, bool diagonal)
        {
            var input = centers;
            var histogram = buckets;
            var distances = keys;
            bool fine = refined;
            var ids = fine ? Order : candidates;
            if (diagonal)
            {
                float sx = matrix.m00, sy = matrix.m11, sz = matrix.m22;
                float tx = matrix.m03, ty = matrix.m13, tz = matrix.m23;
                for (int j = at; j < at + n; ++j)
                {
                    int id = visible[j];
                    ref readonly Vector3 p = ref input[id];
                    float x = sx * p.x + tx;
                    float y = sy * p.y + ty;
                    float z = sz * p.z + tz;
                    GatherRoom(x, y, z, id, pos++, ids, distances, histogram, fine, depth);
                }
                return;
            }
            for (int j = at; j < at + n; ++j)
            {
                int id = visible[j];
                ref readonly Vector3 p = ref input[id];
                float x = matrix.m00 * p.x + matrix.m01 * p.y + matrix.m02 * p.z + matrix.m03;
                float y = matrix.m10 * p.x + matrix.m11 * p.y + matrix.m12 * p.z + matrix.m13;
                float z = matrix.m20 * p.x + matrix.m21 * p.y + matrix.m22 * p.z + matrix.m23;
                GatherRoom(x, y, z, id, pos++, ids, distances, histogram, fine, depth);
            }
        }

        // Preserve the eye union, key rounding and original candidate order
        // for partially clipped ranges with a diagonal transform and no crop.
        private int AddCrossingRange(int start, int end, int pos, in Matrix4x4 matrix, bool left, bool right)
        {
            var input = centers;
            var support = radii;
            var histogram = buckets;
            var distances = keys;
            bool fine = refined;
            var exact = depth;
            var ids = fine ? Order : candidates;
            var l = leftEye;
            var r = rightEye;
            float sx = matrix.m00, sy = matrix.m11, sz = matrix.m22;
            float tx = matrix.m03, ty = matrix.m13, tz = matrix.m23;
            if (left && right && l.Single && r.Single)
            {
                LocalPlane a = l.First, b = r.First;
                for (int i = start; i < end; ++i)
                {
                    ref readonly Vector3 center = ref input[i];
                    float radius = support[i];
                    if (a.At(center) < -radius * a.RadiusScale &&
                        b.At(center) < -radius * b.RadiusScale) continue;
                    float x = sx * center.x + tx;
                    float y = sy * center.y + ty;
                    float z = sz * center.z + tz;
                    GatherRoom(x, y, z, i, pos++, ids, distances, histogram, fine, exact);
                }
                return pos;
            }
            for (int i = start; i < end; ++i)
            {
                ref readonly Vector3 center = ref input[i];
                float radius = support[i];
                if (!(left && l.Intersects(center, radius)) &&
                    !(right && r.Intersects(center, radius))) continue;
                float x = sx * center.x + tx;
                float y = sy * center.y + ty;
                float z = sz * center.z + tz;
                GatherRoom(x, y, z, i, pos++, ids, distances, histogram, fine, exact);
            }
            return pos;
        }

        // The entire range survives clipping. Hoist array and transform
        // loads out of the per-splat loop, preserving the input order.
        private void AddDenseRange(int start, int end, int pos, in Matrix4x4 matrix)
        {
            var input = centers;
            var histogram = buckets;
            var distances = keys;
            bool fine = refined;
            var exact = depth;
            var ids = fine ? Order : candidates;
            float sx = matrix.m00, sy = matrix.m11, sz = matrix.m22;
            float tx = matrix.m03, ty = matrix.m13, tz = matrix.m23;
            if (sx == 1f && sy == 1f && sz == 1f)
            {
                for (int i = start; i < end; ++i)
                {
                    ref readonly Vector3 center = ref input[i];
                    GatherRoom(center.x + tx, center.y + ty, center.z + tz, i, pos++, ids, distances, histogram, fine, exact);
                }
                return;
            }
            for (int i = start; i < end; ++i)
            {
                ref readonly Vector3 center = ref input[i];
                float x = sx * center.x + tx;
                float y = sy * center.y + ty;
                float z = sz * center.z + tz;
                GatherRoom(x, y, z, i, pos++, ids, distances, histogram, fine, exact);
            }
        }

        // Scratch layout: low key in keys[], upper byte in Order[] above each
        // 24-bit id. The first scatter writes candidates[], the second restores
        // plain ids to Order[]. Only a tagged transition adds flags after sorting.
        private bool refined;
        private const int IdMask = (1 << 24) - 1;
        internal const int FirstTag = (1 << 24) - QuestLodBlend.MaxExtra;
        private const int FractionBits = 16;
        private const int LowBits = FractionBits - 3;
        private const int LowBins = 1 << LowBits;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int RefinedKey(float squared)
        {
            // Reserve 30 full exponents for distances in [1/16, 2048) world units.
            // Map the two tails monotonically into the remaining two ranges.
            int bits = new FloatBits { Value = squared }.Bits;
            int coarse = bits >> (23 - FractionBits);
            int raw = coarse - (119 << FractionBits);
            if (unchecked((uint)raw) < (30u << FractionBits))
                return raw + (1 << FractionBits);
            if (raw < 0) return Math.Max(0, coarse >> 7);
            return (31 << FractionBits) + ((raw - (30 << FractionBits)) >> 7);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int RecordKey(float squared, int id, int pos,
            ushort[] low, int[] histogram)
        {
            int k = RefinedKey(squared);
            int a = k & (LowBins - 1), b = k >> LowBits;
            low[pos] = (ushort)a;
            ++histogram[a];
            ++histogram[LowBins + b];
            return id | (b << 24);
        }

        // Keep the same float argument boundary as AddCandidate, including
        // on legacy x86 Mono runtimes with extended intermediates.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void GatherRoom(float x, float y, float z, int id, int pos,
            int[] ids, ushort[] low, int[] histogram, bool fine, DepthRadix exact)
        {
            float squared = x * x + y * y + z * z;
            if (exact != null)
            {
                exact.Add(pos, id, squared);
                return;
            }
            if (fine)
            {
                ids[pos] = RecordKey(squared, id, pos, low, histogram);
                return;
            }
            ushort key = PreciseDistanceKey(squared);
            ++histogram[key];
            low[pos] = key;
            ids[pos] = id;
        }

        private static void Prefix(int[] histogram, int start, int end)
        {
            int offset = 0;
            for (int i = end - 1; i >= start; --i)
            {
                int count = histogram[i];
                histogram[i] = offset;
                offset += count;
            }
        }

        private void SortRefined(int count, int extra, QuestLodBlend.Worker blend, QuestLodCascade.Worker cascade)
        {
            var histogram = buckets;
            var target = Order;
            var scratch = candidates;
            var low = keys;
            Prefix(histogram, 0, LowBins);
            Prefix(histogram, LowBins, LowBins + 256);
            if (extra == 0)
            {
                for (int i = 0; i < count; ++i)
                    scratch[histogram[low[i]]++] = target[i];
                for (int i = 0; i < count; ++i)
                {
                    int item = scratch[i];
                    int upper = (int)(unchecked((uint)item) >> 24);
                    target[histogram[LowBins + upper]++] = item & IdMask;
                }
                return;
            }
            if (cascade != null)
            {
                cascade.Scatter(target, low, histogram, scratch, count);
                for (int i = 0; i < count + extra; ++i)
                {
                    int item = scratch[i];
                    int upper = (int)(unchecked((uint)item) >> 24);
                    target[histogram[LowBins + upper]++] = cascade.Decode(item & IdMask);
                }
                return;
            }
            blend.Scatter(target, low, histogram, scratch, count, true);
            int[] slots = blend.Positions;
            for (int i = 0; i < count + extra; ++i)
            {
                int item = scratch[i];
                int upper = (int)(unchecked((uint)item) >> 24);
                int dst = histogram[LowBins + upper]++;
                int id = item & IdMask;
                if (id >= FirstTag)
                {
                    int tag = id - FirstTag;
                    id = slots[tag];
                    slots[tag] = dst;
                }
                target[dst] = id;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void AddCandidate(int i, int position, float x, float y, float z, bool preciseDistance)
        {
            if (preciseDistance)
            {
                GatherRoom(x, y, z, i, position, refined ? Order : candidates, keys, buckets, refined, depth);
                return;
            }
            ushort key = DistanceKey(x * x + y * y + z * z);
            ++buckets[key];
            keys[position] = key;
            candidates[position] = i;
        }

        // Exact positive binary32 distances. The output stays one word per
        // splat because the renderer can park it or size an upload from it.
        internal sealed class DepthRadix
        {
            private struct Entry
            {
                internal int Key, Id;
            }

            private readonly int[] low = new int[512], mid = new int[512], high = new int[8192];
            private Entry[] records = Array.Empty<Entry>(), scratch = Array.Empty<Entry>();
            internal int Capacity => records.Length;
            internal int Bytes => 16 * Capacity + 4 * (low.Length + mid.Length + high.Length);

            internal void Reserve(int capacity)
            {
                if (capacity <= records.Length) return;
                records = new Entry[capacity];
                scratch = new Entry[capacity];
            }

            internal void Begin()
            {
                Array.Clear(low, 0, low.Length);
                Array.Clear(mid, 0, mid.Length);
                Array.Clear(high, 0, high.Length);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal void Add(int slot, int id, float squared)
            {
                int key = new FloatBits { Value = squared }.Bits & int.MaxValue;
                ++low[key & 511];
                ++mid[(key >> 9) & 511];
                ++high[key >> 18];
                records[slot] = new Entry { Key = key, Id = id };
            }

            internal void Tag(int start, int count, int cohort)
            {
                for (int i = start; i < start + count; ++i) records[i].Id |= cohort;
            }

            // Parents occupy the reserved tail of records. Merge them before
            // their four children in the first scatter, including equal keys.
            // Legacy blend slots hold first the split, then the original ID,
            // finally its destination. Cascade words retain all drawing flags.
            internal void Sort(int count, int extra, int[] order, int[] splits, bool trackSlots)
            {
                int[] l = low, m = mid, h = high;
                Entry[] a = records, b = scratch;
                int n = count + extra;
                Prefix(l, 0, l.Length);
                Prefix(m, 0, m.Length);
                Prefix(h, 0, h.Length);

                int i = 0;
                for (int e = 0; e < extra; ++e)
                {
                    int stop = splits[e];
                    for (; i < stop; ++i)
                    {
                        Entry item = a[i];
                        b[l[item.Key & 511]++] = item;
                    }
                    Entry parent = a[count + e];
                    if (trackSlots)
                    {
                        splits[e] = parent.Id;
                        parent.Id = ~e;
                    }
                    b[l[parent.Key & 511]++] = parent;
                }
                for (; i < count; ++i)
                {
                    Entry item = a[i];
                    b[l[item.Key & 511]++] = item;
                }
                for (i = 0; i < n; ++i)
                {
                    Entry item = b[i];
                    a[m[(item.Key >> 9) & 511]++] = item;
                }
                if (!trackSlots || extra == 0)
                {
                    for (i = 0; i < n; ++i)
                    {
                        Entry item = a[i];
                        order[h[item.Key >> 18]++] = item.Id;
                    }
                    return;
                }
                for (i = 0; i < n; ++i)
                {
                    Entry item = a[i];
                    int dst = h[item.Key >> 18]++;
                    int id = item.Id;
                    if (id < 0)
                    {
                        int index = ~id;
                        id = splits[index];
                        splits[index] = dst;
                    }
                    order[dst] = id;
                }
            }
        }

        // Also works on Unity profiles without BitConverter.SingleToInt32Bits.
        [StructLayout(LayoutKind.Explicit)]
        private struct FloatBits
        {
            [FieldOffset(0)] public float Value;
            [FieldOffset(0)] public int Bits;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ushort DistanceKey(float squaredDistance)
        {
            // Positive IEEE floats sort by their bit pattern. Keep 6 exponent bits
            // (2^-30 to 2^34 squared units) and 10 mantissa bits. A far outlier
            // therefore never changes the precision of the nearby splats.
            int bits = new FloatBits { Value = squaredDistance }.Bits;
            int key = (bits >> 13) - ((127 - 30) << 10);
            return (ushort)Math.Min(ushort.MaxValue, Math.Max(0, key));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static ushort PreciseDistanceKey(float squaredDistance)
        {
            // Reserve 12 mantissa bits for distances [0.125, 16) in world units.
            // The remaining 24 lower and 40 higher exponents use 7 bits each.
            const int start = 121 << 12, width = 14 << 12, bias = 24 << 7;
            int bits = new FloatBits { Value = squaredDistance }.Bits;
            int fine = (bits >> 11) - start;
            if (unchecked((uint)fine) < width) return (ushort)(fine + bias);
            int coarse = fine < 0 ? bias + (fine >> 5) : bias + width + ((fine - width) >> 5);
            return (ushort)Math.Min(ushort.MaxValue, Math.Max(0, coarse));
        }

        private sealed class Frustum
        {
            private readonly LocalPlane[] planes = new LocalPlane[6];
            private readonly LocalPlane[] crossing = new LocalPlane[6];
            private int planeCount;
            private int crossingCount;

            private float supportScale;

            public void Set(Plane[] worldPlanes, Matrix4x4 localToWorld, float padding, float radiusScale)
            {
                supportScale = Math.Max(1f, radiusScale);
                planeCount = worldPlanes.Length;
                if (planeCount > planes.Length)
                    throw new ArgumentException("A camera frustum has at most six planes.", nameof(worldPlanes));
                // Multiply by the transpose via managed column reads on the worker.
                Vector3 x = localToWorld.GetColumn(0);
                Vector3 y = localToWorld.GetColumn(1);
                Vector3 z = localToWorld.GetColumn(2);
                Vector3 translation = localToWorld.GetColumn(3);
                for (int i = 0; i < planeCount; ++i)
                {
                    Vector3 n = worldPlanes[i].normal;
                    float d = worldPlanes[i].distance + Math.Max(0, padding) * n.magnitude;
                    Vector3 local = new Vector3(Vector3.Dot(n, x), Vector3.Dot(n, y), Vector3.Dot(n, z));
                    planes[i] = new LocalPlane(local, Vector3.Dot(n, translation) + d, supportScale);
                }
            }

            // Negative means outside, zero means fully inside. A positive mask
            // identifies the planes still requiring per-splat tests.
            public int ClipBlock(Bounds block, int remaining = -1)
            {
                if (remaining < 0) remaining = (1 << planeCount) - 1;
                int mask = 0;
                for (int i = 0; remaining != 0; ++i, remaining >>= 1)
                {
                    if ((remaining & 1) == 0) continue;
                    ref readonly LocalPlane plane = ref planes[i];
                    float center = plane.At(block.center);
                    float extent = Vector3.Dot(plane.AbsoluteNormal, block.extents) * supportScale;
                    if (center < -extent) return -1;
                    if (center < extent) mask |= 1 << i;
                }
                return mask;
            }

            public int ClipGroup(in BlockGroup group)
            {
                int mask = 0;
                for (int i = 0; i < planeCount; ++i)
                {
                    int bit = planes[i].Mask(group, supportScale, 1 << i);
                    if (bit < 0) return -1;
                    mask |= bit;
                }
                return mask;
            }

            public bool Single => crossingCount == 1;
            public LocalPlane First => crossing[0];

            // A large radius can push the block through a plane even when
            // every center, including all proxies, is on the visible side.
            public bool Prepare(int mask, BlockMasks[] limits, int block)
            {
                crossingCount = 0;
                for (int i = 0; mask != 0; ++i, mask >>= 1)
                {
                    if ((mask & 1) == 0) continue;
                    if (limits != null && planes[i].ContainsCenters(limits[block].Min, limits[block].Max)) continue;
                    crossing[crossingCount++] = planes[i];
                }
                return crossingCount != 0;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool Intersects(Vector3 center, float radius)
            {
                for (int i = 0; i < crossingCount; ++i)
                {
                    ref readonly LocalPlane plane = ref crossing[i];
                    if (plane.At(center) < -radius * plane.RadiusScale) return false;
                }
                return true;
            }
        }

        private readonly struct LocalPlane
        {
            private readonly Vector3 normal;
            private readonly float distance;
            public readonly Vector3 AbsoluteNormal;
            public readonly float RadiusScale;

            public LocalPlane(Vector3 normal, float distance, float supportScale)
            {
                this.normal = normal;
                this.distance = distance;
                AbsoluteNormal = new Vector3(Math.Abs(normal.x), Math.Abs(normal.y), Math.Abs(normal.z));
                // Support of a transformed sphere along this plane normal, including shear.
                RadiusScale = normal.magnitude * supportScale;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public float At(Vector3 center) =>
                normal.x * center.x + normal.y * center.y + normal.z * center.z + distance;

            // Bound the extrema of the same plane equation and projected
            // extent used in ClipBlock. A larger support scale remains safe.
            public int Mask(in BlockGroup group, float scale, int bit)
            {
                Vector3 low = group.Low, high = group.High;
                float extent = Vector3.Dot(AbsoluteNormal, group.Extents) * scale;
                Vector3 minimum = new Vector3(normal.x >= 0 ? low.x : high.x, normal.y >= 0 ? low.y : high.y,
                    normal.z >= 0 ? low.z : high.z);
                if (At(minimum) >= extent) return 0;
                Vector3 maximum = new Vector3(normal.x >= 0 ? high.x : low.x, normal.y >= 0 ? high.y : low.y,
                    normal.z >= 0 ? high.z : low.z);
                return At(maximum) < -extent ? -1 : bit;
            }

            // Evaluate the minimum corner with the very same plane equation
            // used by Intersects. Radius can only expand the visible interval.
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool ContainsCenters(Vector3 low, Vector3 high) =>
                At(new Vector3(normal.x >= 0 ? low.x : high.x, normal.y >= 0 ? low.y : high.y,
                    normal.z >= 0 ? low.z : high.z)) >= 0f;
        }
    }
}
