using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using UnityEngine;

namespace SplatXR
{
    // One writer per camera group. Allocate the group and sources at load, then
    // Capture on local order publication and Build for the pose that will draw.
    // Never call Capture/Build concurrently or write through the output arrays.
    internal sealed class QuestScanOrder
    {
        internal enum Result { Ok, Capacity, InvalidSource, InvalidSelection, InvalidBlend, Stale, InvalidPose, InvalidSlot }
        internal enum Mode { Direct, Duo, Both }

        // Canonical tie order and the matching index in the existing local GPU
        // order. Centers belong to the immutable, verified SXRQ v1 package.
        internal sealed class Source
        {
            internal readonly Vector3[] Centers;
            internal readonly int Originals;
            internal readonly int[] Ids, Ends;
            internal int[] Local;
            internal int Count, OrderVersion;
            internal long Generation;
            internal QuestLodBlend.Packet Blend;
            internal bool Ranked, HasTraversal;
            internal Matrix4x4 RankedMatrix;
            internal Vector3 RankedEye;

            internal Source(Vector3[] centers, int originals, int capacity, bool enableRanked = false)
            {
                if (centers == null || originals < 1 || originals > QuestScenePackage.MaxRecords ||
                    centers.Length != originals + (originals + 3) / 4 + (originals + 15) / 16 + (originals + 63) / 64 ||
                    centers.Length > QuestScenePackage.MaxRecords || capacity < 0 || capacity > QuestScenePackage.MaxRecords)
                    throw new ArgumentException("Expected packed Quest centers and a fixed visible capacity.");
                Centers = centers;
                Originals = originals;
                Ids = new int[capacity];
                Local = new int[capacity];
                Ends = enableRanked ? new int[Classes] : null;
            }

            // Quarters may advance on repeated draws of the same union.
            internal bool Matches(int version, in QuestLodBlend.Packet blend)
            {
                if (Generation == 0 || version != OrderVersion || blend.Count != Blend.Count ||
                    blend.Token != Blend.Token || blend.Parent != Blend.Parent) return false;
                for (int i = 0; i < blend.Count; i++)
                {
                    var a = Blend[i];
                    var b = blend[i];
                    if (a.OldBase != b.OldBase || a.NewBase != b.NewBase || a.NewCount != b.NewCount ||
                        a.Compensate != b.Compensate || b.Quarter < 1 || b.Quarter > 4) return false;
                }
                return true;
            }
        }

        internal readonly struct Member
        {
            // Stable, camera-local slot. Reserve zero for the background.
            internal readonly int Slot;
            internal readonly Source Data;
            internal readonly Matrix4x4 Matrix;
            internal readonly long Generation;

            internal Member(int slot, Source source, in Matrix4x4 localToWorldWithMaterialScale)
            {
                Slot = slot;
                Data = source;
                Generation = source?.Generation ?? 0;
                Matrix = localToWorldWithMaterialScale;
            }

            internal bool Current => Data != null && Generation != 0 && Generation == Data.Generation;
        }

        private const int Slots = 256, Classes = 1 << 16, Radix = 1 << 13;
        private readonly int[] buckets = new int[Classes], roomCounts = new int[Classes];
        private readonly int[] bySlot = new int[Slots], offsets = new int[Slots];
        private readonly int[] ranks, low;
        private int[] sorted;
        private readonly ushort[] keys;
        private Member room;
        private Vector3 roomEye;

        // Direct: [global slot] -> (member slot << 24) | packed local ID.
        // Duo: [Offset(slot) + index in the submitted local GPU list] -> global slot.
        internal readonly uint[] Packed;
        // The shared projection buffer uses four uint4 rows per record.
        // Its disjoint tail stores four destination indices per uint4 row.
        [StructLayout(LayoutKind.Sequential)]
        internal struct Four { public int A, B, C, D; }

        internal readonly Four[] Rows;
        private Span<int> Output => MemoryMarshal.Cast<Four, int>(Rows.AsSpan()).Slice(0, keys.Length);
        internal ReadOnlySpan<int> Targets => Output;
        internal int Count { get; private set; }
        internal long Revision { get; private set; }
        internal Mode Written { get; private set; }
        internal bool ReusedRoomKeys { get; private set; }
        internal int Offset(int slot) => (uint)slot < Slots && Revision != 0 ? offsets[slot] : -1;

        internal QuestScanOrder(int capacity, int maxRankedRecords = 0, bool duoOnly = false)
        {
            if (capacity < 1 || capacity > QuestScenePackage.MaxRecords)
                throw new ArgumentOutOfRangeException(nameof(capacity));
            if ((uint)maxRankedRecords > QuestScenePackage.MaxRecords)
                throw new ArgumentOutOfRangeException(nameof(maxRankedRecords));
            ranks = new int[Math.Max(capacity, (maxRankedRecords + 31) / 32)];
            low = new int[capacity];
            sorted = new int[capacity];
            keys = new ushort[capacity];
            Packed = duoOnly ? null : new uint[capacity];
            Rows = new Four[(capacity + 3) / 4];
        }

        // Release the cached background (and therefore its centers) at unload.
        internal void Reset()
        {
            room = default;
            ReusedRoomKeys = false;
            for (int i = 0; i < Slots; i++) offsets[i] = -1;
            Count = 0;
            Written = Mode.Both;
            ++Revision;
        }

        // Promote the stored live GPU order once when its eye or transform
        // changes. No need to refer back to the selector's mutable buffers.
        // Recreate Member after a successful promotion (Generation changes).
        internal Result PrepareMotion(Source data)
        {
            if (data == null || data.Generation == 0) return Result.Stale;
            if (!data.Ranked) return Result.Ok;
            if (data.HasTraversal)
            {
                if (data.Count > low.Length) return Result.Capacity;
                // CaptureScatter already owns the immutable traversal.
                data.Ranked = data.HasTraversal = false;
                ++data.Generation;
                return Result.Ok;
            }
            return Capture(data, data.Ids.AsSpan(0, data.Count), data.OrderVersion, data.Blend);
        }

        // Only the just-joined, precise SDK scatter can supply this immutable
        // traversal. A trusted selection has already removed overlapping LoDs.
        // Replay scatter, checking each local ID and every bucket.
        // A compacted/parked/transition list must use Capture instead.
        internal Result CaptureScatter(Source dst, ReadOnlySpan<int> gpuIds, ReadOnlySpan<int> spatial,
            ReadOnlySpan<ushort> depth, ReadOnlySpan<int> ends, int version,
            in Matrix4x4 matrix, in Vector3 eye)
        {
            if (dst == null || dst.Ends == null) return Result.InvalidSource;
            if (!Affine(matrix) || !Finite(eye)) return Result.InvalidPose;
            int n = gpuIds.Length;
            if (n > dst.Ids.Length || n > keys.Length) return Result.Capacity;
            if (n > dst.Originals || ends.Length != Classes || ends[0] != n ||
                spatial.Length < n || depth.Length < n) return Result.InvalidSelection;
            // The start of key k is the end of k+1. Replay the original
            // forward scatter and require every bucket to end at its input.
            ends.Slice(1).CopyTo(buckets);
            buckets[Classes - 1] = 0;
            for (int i = 0; i < n; ++i)
            {
                int j = buckets[depth[i]]++;
                if ((uint)j >= n || spatial[i] != gpuIds[j] || (uint)spatial[i] >= dst.Centers.Length)
                    return Result.InvalidSelection;
                sorted[i] = j;
            }
            if (!buckets.AsSpan().SequenceEqual(ends)) return Result.InvalidSelection;
            // The common case is a moving view. Keep the validated spatial
            // IDs so that promotion requires no pass over the GPU order.
            spatial.Slice(0, n).CopyTo(dst.Ids);
            if (dst.Local.Length == sorted.Length)
            {
                var old = dst.Local;
                dst.Local = sorted;
                sorted = old;
            }
            else Array.Copy(sorted, dst.Local, n);
            ends.CopyTo(dst.Ends);
            dst.Blend = default;
            dst.Count = n;
            dst.OrderVersion = version;
            dst.Ranked = dst.HasTraversal = true;
            dst.RankedEye = eye;
            dst.RankedMatrix = matrix;
            ++dst.Generation;
            return Result.Ok;
        }

        // Replay only the just-joined, single-pass SDK scatter. Its base traversal
        // is the same trusted input as CaptureScatter. A blended cell inserts one
        // old ID before each four children. Never modify the live room key cache.
        internal Result CaptureBlendScatter(Source dst, ReadOnlySpan<int> gpuIds, ReadOnlySpan<int> spatial,
            ReadOnlySpan<ushort> depth, ReadOnlySpan<int> ends, int version,
            in Matrix4x4 matrix, in Vector3 eye, QuestLodBlend.Worker worker, in QuestLodBlend.Packet packet)
        {
            if (dst == null || worker == null || !worker.Finished || packet.Token == 0 ||
                packet.Token != worker.Output.Token || packet.Parent != worker.Output.Parent ||
                packet.Count < 1 || packet.Count > QuestLodBlend.MaxGroups ||
                packet.Count != worker.Output.Count) return Result.Stale;
            int n = gpuIds.Length, extra = worker.Extras;
            if (n > low.Length) return Result.Capacity;
            int live = n - extra;
            if (extra <= 0 || extra > QuestLodBlend.MaxExtra || live < 0 ||
                spatial.Length < live || depth.Length < live) return Result.InvalidSelection;

            var merged = low.AsSpan(0, n);
            var mergedKeys = MemoryMarshal.Cast<int, ushort>(ranks.AsSpan()).Slice(0, n);
            int at = 0, old = 0;
            for (int k = 0; k < packet.Count; k++)
            {
                var g = packet[k];
                var issued = worker.Output[k];
                int split = worker.GroupSplit(k);
                if (split < at || split > live || g.OldBase != issued.OldBase || g.NewBase != issued.NewBase ||
                    g.NewCount != issued.NewCount || g.Compensate != issued.Compensate ||
                    (k > 0 && g.OldBase <= packet[k - 1].OldBase) || g.OldBase < dst.Originals ||
                    g.OldBase >= dst.Centers.Length ||
                    !ValidGroup(dst.Originals, ((g.OldBase - dst.Originals) / 84) << 8, g) ||
                    live - split < g.NewCount || extra - old < g.NewCount / 4) return Result.InvalidBlend;
                spatial.Slice(at, split - at).CopyTo(merged.Slice(at + old));
                depth.Slice(at, split - at).CopyTo(mergedKeys.Slice(at + old));
                at = split;
                for (int p = 0; p < g.NewCount / 4; p++)
                {
                    merged[at + old] = g.OldBase + p;
                    mergedKeys[at + old] = worker.GroupDepth(old);
                    ++old;
                    for (int child = 0; child < 4; child++, at++)
                    {
                        if (spatial[at] != g.NewBase + 4 * p + child) return Result.InvalidBlend;
                        merged[at + old] = spatial[at];
                        mergedKeys[at + old] = depth[at];
                    }
                }
            }
            if (old != extra) return Result.InvalidBlend;
            spatial.Slice(at, live - at).CopyTo(merged.Slice(at + old));
            depth.Slice(at, live - at).CopyTo(mergedKeys.Slice(at + old));
            Result status = CaptureScatter(dst, gpuIds, merged, mergedKeys, ends, version, matrix, eye);
            if (status == Result.Ok)
            {
                // Preserve Capture's generation and motion semantics for an active blend.
                dst.Blend = packet;
                dst.Ranked = dst.HasTraversal = false;
            }
            return status;
        }

        // Once per publication, recover the original cell traversal from a
        // local distance order. Reusing the previous depth order as a tie
        // breaker would make coincident objects depend on the previous pose.
        internal Result Capture(Source dst, ReadOnlySpan<int> gpuIds, int orderVersion,
            in QuestLodBlend.Packet blend = default)
        {
            if (dst == null) return Result.InvalidSource;
            int n = gpuIds.Length;
            if (n > dst.Ids.Length || n > keys.Length) return Result.Capacity;
            if (n > dst.Originals) return Result.InvalidSelection;
            if ((uint)blend.Count > QuestLodBlend.MaxGroups || blend.Count != 0 && blend.Token == 0)
                return Result.InvalidBlend;
            // 26 bits cover all allowed packed centers and four rank classes.
            Array.Clear(buckets, 0, 2 * Radix);
            bool spatial = true;
            for (int i = 0; i < n; i++)
            {
                int id = gpuIds[i];
                if ((uint)id >= dst.Centers.Length) return Result.InvalidSelection;
                int start = QuestAnchorBlocks.Start(dst.Originals, id, out _, out int stride);
                int rank = (start << 2) + (stride == 64 ? 0 : stride == 16 ? 1 : stride == 4 ? 2 : 3);
                ranks[i] = rank;
                if (i != 0 && rank < ranks[i - 1]) spatial = false;
                ++buckets[rank & (Radix - 1)];
                ++buckets[Radix + (rank >> 13)];
            }
            if (spatial)
            {
                for (int i = 0; i < n; i++) sorted[i] = i;
            }
            else
            {
                int first = 0, second = 0;
                for (int i = 0; i < Radix; i++)
                {
                    int a = buckets[i], b = buckets[i + Radix];
                    buckets[i] = first;
                    buckets[i + Radix] = second;
                    first += a;
                    second += b;
                }
                for (int i = 0; i < n; i++) low[buckets[ranks[i] & (Radix - 1)]++] = i;
                for (int i = 0; i < n; i++)
                {
                    int j = low[i];
                    sorted[buckets[Radix + (ranks[j] >> 13)]++] = j;
                }
            }
            Result check = Validate(dst.Originals, gpuIds, blend);
            if (check != Result.Ok) return check;
            // A live-to-moving promotion can read from the same storage.
            if (gpuIds.Overlaps(dst.Ids))
            {
                gpuIds.CopyTo(low);
                gpuIds = low.AsSpan(0, n);
            }
            for (int i = 0; i < n; i++)
            {
                int j = sorted[i];
                dst.Ids[i] = gpuIds[j];
                dst.Local[i] = j;
            }
            dst.Blend = blend;
            dst.Count = n;
            dst.OrderVersion = orderVersion;
            dst.Ranked = dst.HasTraversal = false;
            ++dst.Generation;
            return Result.Ok;
        }

        // Fast path for a joined, accepted live Select(... preciseDistance:true)
        // only. Ids AND ends must come from the same unmodified SDK scatter.
        // Prepared views, compaction, changed poses and uncoupled tables use Capture.
        internal Result CaptureLive(Source dst, ReadOnlySpan<int> gpuIds, ReadOnlySpan<int> exclusiveEnds,
            int orderVersion, in Matrix4x4 matrix, in Vector3 eye, in QuestLodBlend.Packet blend = default)
        {
            if (dst == null || dst.Ends == null) return Result.InvalidSource;
            if (!Affine(matrix) || !Finite(eye)) return Result.InvalidPose;
            int n = gpuIds.Length, total = dst.Centers.Length, originals = dst.Originals;
            int words = (total + 31) / 32;
            if (n > dst.Ids.Length || n > keys.Length || words > ranks.Length) return Result.Capacity;
            if (n > originals || exclusiveEnds.Length != Classes) return Result.InvalidSelection;
            int higher = 0;
            for (int k = Classes - 1; k >= 0; --k)
            {
                int end = exclusiveEnds[k];
                if (end < higher || end > n) return Result.InvalidSelection;
                higher = end;
            }
            if (higher != n) return Result.InvalidSelection;
            if ((uint)blend.Count > QuestLodBlend.MaxGroups || blend.Count != 0 && blend.Token == 0)
                return Result.InvalidBlend;
            // Reuse scratch as a seen-ID bitmap and one allowed-level mask per
            // cell. Only a declared transition can contain two live levels.
            Array.Clear(ranks, 0, words);
            Array.Clear(buckets, 0, (originals + 255) >> 8);
            for (int i = 0; i < blend.Count; i++)
            {
                var g = blend[i];
                if (g.OldBase < originals || g.OldBase >= total ||
                    (i > 0 && g.OldBase <= blend[i - 1].OldBase)) return Result.InvalidBlend;
                int cell = (g.OldBase - originals) / 84;
                if (buckets[cell] != 0 || !ValidGroup(originals, cell << 8, g)) return Result.InvalidBlend;
                buckets[cell] = g.NewCount == 16 ? 12 : 6;
            }
            for (int i = 0; i < n; i++)
            {
                int id = gpuIds[i];
                if ((uint)id >= total) return Result.InvalidSelection;
                int bit = 1 << (id & 31);
                if ((ranks[id >> 5] & bit) != 0) return Result.InvalidSelection;
                ranks[id >> 5] |= bit;
                int cell = id >> 8, level = 1;
                if (id >= originals)
                {
                    int proxy = id - originals;
                    cell = proxy / 84;
                    int at = proxy - cell * 84;
                    int length = Math.Min(256, originals - (cell << 8));
                    int n4 = (length + 3) >> 2;
                    level = at < n4 ? 2 : at < n4 + ((length + 15) >> 4) ? 4 : 8;
                }
                int allowed = buckets[cell];
                if (allowed == 0) buckets[cell] = level;
                else if ((allowed & level) == 0) return Result.InvalidSelection;
            }
            for (int i = 0; i < blend.Count; i++)
            {
                var g = blend[i];
                if (!Present(g.NewBase, g.NewCount) || !Present(g.OldBase, g.NewCount / 4))
                    return Result.InvalidBlend;
            }
            gpuIds.CopyTo(dst.Ids);
            exclusiveEnds.CopyTo(dst.Ends);
            dst.Blend = blend;
            dst.Count = n;
            dst.OrderVersion = orderVersion;
            dst.Ranked = true;
            dst.HasTraversal = false;
            dst.RankedEye = eye;
            dst.RankedMatrix = matrix;
            ++dst.Generation;
            return Result.Ok;
        }

        private bool Present(int first, int count)
        {
            for (int id = first; id < first + count; ++id)
                if ((ranks[id >> 5] & (1 << (id & 31))) == 0) return false;
            return true;
        }

        private static bool ValidGroup(int originals, int first, in QuestLodBlend.Group g)
        {
            int offset = originals + (first >> 8) * 84;
            return (first & 255) == 0 && first + 256 <= originals && g.Quarter >= 1 && g.Quarter <= 4 &&
                (g.NewCount == 16 || g.NewCount == 64) &&
                g.NewBase == offset + (g.NewCount == 16 ? 64 : 0) &&
                g.OldBase == offset + (g.NewCount == 16 ? 80 : 64);
        }

        // Match QuestAnchorBlocks.Validate, with exactly one additional legal
        // case: an intact live cell emitted by QuestLodBlend.Worker.Scatter.
        private Result Validate(int originals, ReadOnlySpan<int> ids, in QuestLodBlend.Packet blend)
        {
            int end = 0, proxyEnd = 0, lastOriginal = -1, prevCell = -1, prevStride = 0;
            int group = 0;
            for (int i = 0; i < ids.Length;)
            {
                int local = sorted[i], rank = ranks[local], first = rank >> 2;
                if (first < end) return Result.InvalidSelection;
                if (group < blend.Count && ids[local] == blend[group].OldBase)
                {
                    var g = blend[group++];
                    if (!ValidGroup(originals, first, g) ||
                        ids.Length - i < g.NewCount + g.NewCount / 4) return Result.InvalidBlend;
                    for (int p = 0; p < g.NewCount / 4; p++)
                    {
                        if (ids[sorted[i++]] != g.OldBase + p) return Result.InvalidBlend;
                        for (int child = 0; child < 4; child++)
                            if (ids[sorted[i++]] != g.NewBase + p * 4 + child) return Result.InvalidBlend;
                    }
                    end = first + 256;
                    continue;
                }
                int stride = 1 << (2 * (3 - (rank & 3)));
                end = first + stride;
                if (stride == 1)
                {
                    if (first < proxyEnd) return Result.InvalidSelection;
                    lastOriginal = first;
                }
                else
                {
                    int cell = first >> 8;
                    if (cell == prevCell && prevStride != stride) return Result.InvalidSelection;
                    prevCell = cell;
                    prevStride = stride;
                    if (lastOriginal >= QuestAnchorBlocks.Range(originals, first, stride, out _, out proxyEnd))
                        return Result.InvalidSelection;
                }
                ++i;
            }
            return group == blend.Count ? Result.Ok : Result.InvalidBlend;
        }

        private static bool Finite(in Vector3 p) => float.IsFinite(p.x) && float.IsFinite(p.y) && float.IsFinite(p.z);

        private static bool Affine(in Matrix4x4 m) =>
            m.m30 == 0f && m.m31 == 0f && m.m32 == 0f && m.m33 == 1f &&
            float.IsFinite(m.m00) && float.IsFinite(m.m01) && float.IsFinite(m.m02) && float.IsFinite(m.m03) &&
            float.IsFinite(m.m10) && float.IsFinite(m.m11) && float.IsFinite(m.m12) && float.IsFinite(m.m13) &&
            float.IsFinite(m.m20) && float.IsFinite(m.m21) && float.IsFinite(m.m22) && float.IsFinite(m.m23);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Add(int i, float x, float y, float z, ushort[] keys, int[] buckets)
        {
            float distance = x * x + y * y + z * z;
            if (!float.IsFinite(distance)) return false;
            ushort key = QuestSplatSelection.PreciseDistanceKey(distance);
            keys[i] = key;
            ++buckets[key];
            return true;
        }

        private bool CountKeys(in Member item, in Vector3 eye, int start)
        {
            var m = item.Matrix;
            float tx = m.m03 - eye.x, ty = m.m13 - eye.y, tz = m.m23 - eye.z;
            var data = item.Data;
            if (data.Ranked)
            {
                int higher = 0;
                for (int k = Classes - 1; k >= 0; --k)
                {
                    int end = data.Ends[k];
                    buckets[k] += end - higher;
                    higher = end;
                }
                return true;
            }
            var ids = data.Ids;
            var centers = data.Centers;
            var distances = keys;
            var histogram = buckets;
            int count = data.Count;
            if (m.m01 == 0 && m.m02 == 0 && m.m10 == 0 && m.m12 == 0 && m.m20 == 0 && m.m21 == 0)
            {
                float sx = m.m00, sy = m.m11, sz = m.m22;
                if (sx == 1f && sy == 1f && sz == 1f)
                {
                    int j = 0;
                    for (; j <= count - 4; j += 4)
                    {
                        Vector3 p0 = centers[ids[j + 0]];
                        Vector3 p1 = centers[ids[j + 1]];
                        Vector3 p2 = centers[ids[j + 2]];
                        Vector3 p3 = centers[ids[j + 3]];
                        if (!Add(start + j + 0, p0.x + tx, p0.y + ty, p0.z + tz, distances, histogram)) return false;
                        if (!Add(start + j + 1, p1.x + tx, p1.y + ty, p1.z + tz, distances, histogram)) return false;
                        if (!Add(start + j + 2, p2.x + tx, p2.y + ty, p2.z + tz, distances, histogram)) return false;
                        if (!Add(start + j + 3, p3.x + tx, p3.y + ty, p3.z + tz, distances, histogram)) return false;
                    }
                    for (int i = j; i < count; i++)
                    {
                        ref readonly Vector3 p = ref centers[ids[i]];
                        if (!Add(start + i, p.x + tx, p.y + ty, p.z + tz, distances, histogram)) return false;
                    }
                    return true;
                }
                for (int i = 0; i < count; i++)
                {
                    ref readonly Vector3 p = ref centers[ids[i]];
                    if (!Add(start + i, sx * p.x + tx, sy * p.y + ty, sz * p.z + tz, distances, histogram))
                        return false;
                }
            }
            else
            {
                for (int i = 0; i < count; i++)
                {
                    ref readonly Vector3 p = ref centers[ids[i]];
                    float x = m.m00 * p.x + m.m01 * p.y + m.m02 * p.z + tx;
                    float y = m.m10 * p.x + m.m11 * p.y + m.m12 * p.z + ty;
                    float z = m.m20 * p.x + m.m21 * p.y + m.m22 * p.z + tz;
                    if (!Add(start + i, x, y, z, distances, histogram)) return false;
                }
            }
            return true;
        }

        // A failed request never overwrites the last successful output. The
        // caller must retain the matching page, transform and blend snapshot.
        internal Result Build(ReadOnlySpan<Member> members, in Vector3 eye, int limit, Mode mode = Mode.Both)
        {
            if ((uint)mode > (uint)Mode.Both || (mode != Mode.Duo && Packed == null))
                return Result.InvalidSource;
            Span<int> targets = Output;
            if (limit < 0 || limit > keys.Length) return Result.Capacity;
            if (members.Length > Slots) return Result.InvalidSlot;
            if (!Finite(eye)) return Result.InvalidPose;
            Array.Clear(bySlot, 0, Slots);
            int count = 0;
            for (int i = 0; i < members.Length; i++)
            {
                ref readonly var member = ref members[i];
                int slot = member.Slot;
                if ((uint)slot >= Slots || bySlot[slot] != 0) return Result.InvalidSlot;
                if (!member.Current) return Result.Stale;
                if (!Affine(member.Matrix)) return Result.InvalidPose;
                if (member.Data.Ranked && (!member.Data.RankedMatrix.Equals(member.Matrix) ||
                    !member.Data.RankedEye.Equals(eye))) return Result.Stale;
                if (member.Data.Count > limit - count) return Result.Capacity;
                count += member.Data.Count;
                bySlot[slot] = i + 1;
            }
            // Only reuse the background prefix for an identical published
            // selection and exact matrix and eye. Never approximate head motion.
            bool reuse = false;
            if (bySlot[0] != 0)
            {
                ref readonly var background = ref members[bySlot[0] - 1];
                reuse = room.Data == background.Data && room.Generation == background.Generation &&
                    room.Matrix.Equals(background.Matrix) && roomEye.Equals(eye);
            }
            // A ranked room already supplies every cumulative count. Only
            // the unranked cache needs a separate histogram across frames.
            bool reuseCounts = reuse && !room.Data.Ranked;
            if (reuseCounts) Array.Copy(roomCounts, buckets, Classes);
            else { room = default; Array.Clear(buckets, 0, Classes); }
            Source mergedRoom = null;
            int at = 0;
            for (int slot = 0; slot < Slots; slot++)
            {
                int index = bySlot[slot] - 1;
                if (index < 0) continue;
                ref readonly var item = ref members[index];
                if (slot == 0 && item.Data.Ranked && mode == Mode.Duo)
                    mergedRoom = item.Data;
                else if (slot != 0 || !reuseCounts)
                {
                    if (!CountKeys(item, eye, at)) return Result.InvalidPose;
                    if (slot == 0 && !item.Data.Ranked) Array.Copy(buckets, roomCounts, Classes);
                }
                if (slot == 0) { room = item; roomEye = eye; }
                at += item.Data.Count;
            }
            int prefix = 0;
            if (mergedRoom != null)
            {
                // A room entry wins ties against every prop. Between nonempty
                // prop bins, the whole room run has one constant displacement.
                int j = 0;
                for (int key = Classes - 1; key >= 0; key--)
                {
                    int size = buckets[key];
                    if (size == 0) continue;
                    int end = mergedRoom.Ends[key];
                    for (; j < end; j++) targets[j] = j + prefix;
                    buckets[key] = end + prefix;
                    prefix += size;
                }
                for (; j < mergedRoom.Count; j++) targets[j] = j + prefix;
            }
            else for (int key = Classes - 1; key >= 0; key--)
            {
                int size = buckets[key];
                buckets[key] = prefix;
                prefix += size;
            }
            // Ascending stable slot, then spatial candidate order. A tagged
            // record is never split or dropped to make a budget fit.
            at = 0;
            for (int slot = 0; slot < Slots; slot++)
            {
                int index = bySlot[slot] - 1;
                offsets[slot] = index < 0 ? -1 : at;
                if (index < 0) continue;
                Source data = members[index].Data;
                uint owner = (uint)slot << 24;
                if (slot == 0 && mergedRoom != null)
                {
                    at = data.Count;
                    continue;
                }
                if (data.Ranked)
                {
                    var ids = data.Ids;
                    if (mode != Mode.Duo && data.HasTraversal)
                    {
                        // Only the optional packed output needs GPU-ordered IDs.
                        for (int i = 0; i < data.Count; i++) low[data.Local[i]] = ids[i];
                        ids = low;
                    }
                    // This source's equal-key runs are already in traversal order.
                    int j = 0;
                    for (int k = Classes - 1; k >= 0; --k)
                    {
                        int end = data.Ends[k];
                        if (j == end) continue;
                        int dest = buckets[k];
                        for (; j < end; j++, dest++)
                        {
                            if (mode != Mode.Duo) Packed[dest] = owner | (uint)ids[j];
                            if (mode != Mode.Direct) targets[at + j] = dest;
                        }
                        buckets[k] = dest;
                    }
                }
                else if (mode == Mode.Duo)
                {
                    var slice = targets.Slice(at, data.Count);
                    var local = data.Local;
                    var histogram = buckets;
                    var distances = keys;
                    for (int i = 0; i < slice.Length; i++)
                        slice[local[i]] = histogram[distances[at + i]]++;
                }
                else for (int i = 0; i < data.Count; i++)
                {
                    int destination = buckets[keys[at + i]]++;
                    Packed[destination] = owner | (uint)data.Ids[i];
                    if (mode != Mode.Direct) targets[at + data.Local[i]] = destination;
                }
                at += data.Count;
            }
            ReusedRoomKeys = reuse;
            Count = count;
            Written = mode;
            ++Revision;
            return Result.Ok;
        }
    }
}
