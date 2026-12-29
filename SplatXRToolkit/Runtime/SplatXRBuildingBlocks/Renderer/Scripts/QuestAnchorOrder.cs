using System;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace SplatXR
{
    // One fixed stereo selection, already filtered and in the original
    // candidate traversal order. Never feed last frame's distance order here.
    // Use on a single worker. Order belongs to this anchor until the next sort.
    internal sealed class QuestAnchorOrder
    {
        // Can be shared by anchors sorted serially on one worker.
        internal sealed class Scratch
        {
            internal readonly int[] Buckets = new int[1 << 16];
            internal readonly ushort[] Keys;

            public Scratch(int capacity)
            {
                if (capacity < 0) throw new ArgumentOutOfRangeException(nameof(capacity));
                Keys = new ushort[capacity];
            }
        }

        private readonly Scratch scratch;
        private readonly int[] ids;
        private readonly Vector3[] centers;
        private Matrix4x4 last;
        private bool hasOrder;

        // Only between joining and rescheduling the matching sort.
        internal QuestScanOrder.Result CaptureGroup(QuestScanOrder list, QuestScanOrder.Source target,
            ReadOnlySpan<int> gpuIds, int version, in Matrix4x4 matrix, in Vector3 eye) =>
            list.CaptureScatter(target, gpuIds, ids, scratch.Keys, scratch.Buckets, version, matrix, eye);

        public int[] Order { get; }
        public int Count { get; private set; }
        public bool Reused { get; private set; }

        public QuestAnchorOrder(int capacity, Scratch scratch = null)
        {
            if (capacity < 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            if (scratch != null && capacity > scratch.Keys.Length)
                throw new ArgumentException("Insufficient sorting scratch.", nameof(scratch));
            this.scratch = scratch ?? new Scratch(capacity);
            ids = new int[capacity];
            centers = new Vector3[capacity];
            Order = new int[capacity];
        }

        // IDs index the same local, already reflected centers as QuestSplatSelection.
        // Refresh whenever membership, source data or spatial tie order changes.
        public void SetSource(int[] spatialIds, Vector3[] globalCenters, int count)
        {
            hasOrder = Reused = false;
            Count = 0;
            if (spatialIds == null) throw new ArgumentNullException(nameof(spatialIds));
            if (globalCenters == null) throw new ArgumentNullException(nameof(globalCenters));
            if ((uint)count > ids.Length || count > spatialIds.Length)
                throw new ArgumentOutOfRangeException(nameof(count));
            for (int i = 0; i < count; ++i)
            {
                int id = spatialIds[i];
                if ((uint)id >= globalCenters.Length)
                    throw new ArgumentException("Invalid global ID.", nameof(spatialIds));
                ids[i] = id;
                centers[i] = globalCenters[id];
            }
            Count = count;
        }

        // Exact component comparisons, including camera-relative translation.
        // The head orientation never enters the shared distance key.
        private bool SameTransform(in Matrix4x4 m) =>
            m.m03 == last.m03 && m.m13 == last.m13 && m.m23 == last.m23 &&
            m.m00 == last.m00 && m.m01 == last.m01 && m.m02 == last.m02 &&
            m.m10 == last.m10 && m.m11 == last.m11 && m.m12 == last.m12 &&
            m.m20 == last.m20 && m.m21 == last.m21 && m.m22 == last.m22;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ushort Key(float x, float y, float z) =>
            QuestSplatSelection.PreciseDistanceKey(x * x + y * y + z * z);

        public int Sort(Matrix4x4 localToWorld, Vector3 cameraPosition)
        {
            localToWorld.m03 -= cameraPosition.x;
            localToWorld.m13 -= cameraPosition.y;
            localToWorld.m23 -= cameraPosition.z;
            int n = Count;
            Reused = hasOrder && SameTransform(localToWorld);
            if (Reused || n == 0) return n;

            var input = centers;
            var totals = scratch.Buckets;
            var keys = scratch.Keys;
            Array.Clear(totals, 0, totals.Length);
            bool diagonal = localToWorld.m01 == 0 && localToWorld.m02 == 0 &&
                localToWorld.m10 == 0 && localToWorld.m12 == 0 &&
                localToWorld.m20 == 0 && localToWorld.m21 == 0;
            float tx = localToWorld.m03, ty = localToWorld.m13, tz = localToWorld.m23;
            float sx = localToWorld.m00, sy = localToWorld.m11, sz = localToWorld.m22;
            if (diagonal && sx == 1f && sy == 1f && sz == 1f)
            {
                for (int i = 0; i < n; ++i)
                {
                    ref readonly Vector3 p = ref input[i];
                    ushort k = Key(p.x + tx, p.y + ty, p.z + tz);
                    ++totals[k];
                    keys[i] = k;
                }
            }
            else if (diagonal)
            {
                for (int i = 0; i < n; ++i)
                {
                    ref readonly Vector3 p = ref input[i];
                    ushort k = Key(sx * p.x + tx, sy * p.y + ty, sz * p.z + tz);
                    ++totals[k];
                    keys[i] = k;
                }
            }
            else
            {
                for (int i = 0; i < n; ++i)
                {
                    ref readonly Vector3 p = ref input[i];
                    float x = sx * p.x + localToWorld.m01 * p.y + localToWorld.m02 * p.z + tx;
                    float y = localToWorld.m10 * p.x + sy * p.y + localToWorld.m12 * p.z + ty;
                    float z = localToWorld.m20 * p.x + localToWorld.m21 * p.y + sz * p.z + tz;
                    ushort k = Key(x, y, z);
                    ++totals[k];
                    keys[i] = k;
                }
            }
            int offset = 0;
            for (int k = totals.Length - 1; k >= 0; --k)
            {
                int size = totals[k];
                totals[k] = offset;
                offset += size;
            }
            var output = Order;
            var source = ids;
            for (int i = 0; i < n; ++i)
                output[totals[keys[i]]++] = source[i];

            last = localToWorld;
            hasOrder = true;
            return n;
        }
    }
}
