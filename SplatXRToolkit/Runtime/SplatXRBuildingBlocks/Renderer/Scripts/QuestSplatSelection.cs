using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using UnityEngine;

[assembly: InternalsVisibleTo("SplatXRToolkit.Tests.Editor")]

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
        private readonly Frustum leftEye = new Frustum();
        private readonly Frustum rightEye = new Frustum();
        private readonly int[] candidates;
        private readonly ushort[] keys;
        private readonly int[] buckets = new int[1 << 16];
        public int[] Order { get; }

        public QuestSplatSelection(Vector3[] centers, float[] radii)
        {
            this.centers = centers ?? throw new ArgumentNullException(nameof(centers));
            this.radii = radii ?? throw new ArgumentNullException(nameof(radii));
            if (radii.Length != centers.Length)
                throw new ArgumentException("Expected one radius per splat.", nameof(radii));

            Order = new int[centers.Length];
            candidates = new int[centers.Length];
            keys = new ushort[centers.Length];
            blocks = new Bounds[(centers.Length + BlockSize - 1) / BlockSize];
            // Contiguous blocks preserve source IDs even for input without spatial ordering.
            for (int b = 0; b < blocks.Length; ++b)
            {
                int start = b * BlockSize;
                int end = Math.Min(start + BlockSize, centers.Length);
                var bounds = new Bounds(centers[start], Vector3.zero);
                for (int i = start; i < end; ++i)
                {
                    var extent = Vector3.one * radii[i];
                    bounds.Encapsulate(centers[i] - extent);
                    bounds.Encapsulate(centers[i] + extent);
                }
                blocks[b] = bounds;
            }
        }

        public int Select(Matrix4x4 localToWorld, Vector3 cameraPosition, Plane[] left, Plane[] right,
            float padding, bool crop, Vector3 cropMin, Vector3 cropMax, Quaternion inverseCropRotation)
        {
            bool cull = left != null && left.Length != 0;
            bool stereo = cull && right != null && right.Length != 0;
            if (cull) leftEye.Set(left, localToWorld, padding);
            if (stereo) rightEye.Set(right, localToWorld, padding);
            Vector3 cropCenter = (cropMin + cropMax) * 0.5f;
            Vector3 halfSize = (cropMax - cropMin) * 0.5f;
            // Fold camera translation into the transform once per view. This also
            // avoids constructing two Vector3s per candidate in the inner loop.
            localToWorld.m03 -= cameraPosition.x;
            localToWorld.m13 -= cameraPosition.y;
            localToWorld.m23 -= cameraPosition.z;
            Array.Clear(buckets, 0, buckets.Length);
            int count = 0;

            for (int b = 0; b < blocks.Length; ++b)
            {
                bool inLeft = !cull || leftEye.ClipBlock(blocks[b]);
                bool inRight = stereo && rightEye.ClipBlock(blocks[b]);
                if (!inLeft && !inRight) continue;

                int start = b * BlockSize;
                int end = Math.Min(start + BlockSize, centers.Length);
                for (int i = start; i < end; ++i)
                {
                    Vector3 center = centers[i];
                    if (crop)
                    {
                        Vector3 p = inverseCropRotation * (center - cropCenter);
                        if (Math.Abs(p.x) > halfSize.x || Math.Abs(p.y) > halfSize.y || Math.Abs(p.z) > halfSize.z)
                            continue;
                    }
                    if (cull && !(inLeft && leftEye.Intersects(center, radii[i])) &&
                                !(inRight && rightEye.Intersects(center, radii[i])))
                        continue;

                    float x = localToWorld.m00 * center.x + localToWorld.m01 * center.y + localToWorld.m02 * center.z + localToWorld.m03;
                    float y = localToWorld.m10 * center.x + localToWorld.m11 * center.y + localToWorld.m12 * center.z + localToWorld.m13;
                    float z = localToWorld.m20 * center.x + localToWorld.m21 * center.y + localToWorld.m22 * center.z + localToWorld.m23;
                    ushort key = DistanceKey(x * x + y * y + z * z);
                    ++buckets[key];
                    keys[count] = key;
                    candidates[count++] = i;
                }
            }

            if (count == 0) return 0;
            // Descending prefix offsets, then scatter in input order for deterministic ties.
            int offset = 0;
            for (int k = buckets.Length - 1; k >= 0; --k)
            {
                int size = buckets[k];
                buckets[k] = offset;
                offset += size;
            }
            for (int i = 0; i < count; ++i)
                Order[buckets[keys[i]]++] = candidates[i];
            return count;
        }

        // Also works on Unity profiles without BitConverter.SingleToInt32Bits.
        [StructLayout(LayoutKind.Explicit)]
        private struct FloatBits
        {
            [FieldOffset(0)] public float Value;
            [FieldOffset(0)] public int Bits;
        }

        private static ushort DistanceKey(float squaredDistance)
        {
            // Positive IEEE floats sort by their bit pattern. Keep 6 exponent bits
            // (2^-30 to 2^34 squared units) and 10 mantissa bits. A far outlier
            // therefore never changes the precision of the nearby splats.
            int bits = new FloatBits { Value = squaredDistance }.Bits;
            int key = (bits >> 13) - ((127 - 30) << 10);
            return (ushort)Math.Min(ushort.MaxValue, Math.Max(0, key));
        }

        private sealed class Frustum
        {
            private readonly LocalPlane[] planes = new LocalPlane[6];
            private readonly LocalPlane[] crossing = new LocalPlane[6];
            private int planeCount;
            private int crossingCount;

            public void Set(Plane[] worldPlanes, Matrix4x4 localToWorld, float padding)
            {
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
                    planes[i] = new LocalPlane(local, Vector3.Dot(n, translation) + d);
                }
            }

            // Only planes crossing the block need testing per splat.
            public bool ClipBlock(Bounds block)
            {
                crossingCount = 0;
                for (int i = 0; i < planeCount; ++i)
                {
                    LocalPlane plane = planes[i];
                    float center = plane.At(block.center);
                    float extent = Vector3.Dot(plane.AbsoluteNormal, block.extents);
                    if (center < -extent) return false;
                    if (center < extent) crossing[crossingCount++] = plane;
                }
                return true;
            }

            public bool Intersects(Vector3 center, float radius)
            {
                for (int i = 0; i < crossingCount; ++i)
                {
                    LocalPlane plane = crossing[i];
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

            public LocalPlane(Vector3 normal, float distance)
            {
                this.normal = normal;
                this.distance = distance;
                AbsoluteNormal = new Vector3(Math.Abs(normal.x), Math.Abs(normal.y), Math.Abs(normal.z));
                // Support of a transformed sphere along this plane normal, including shear.
                RadiusScale = normal.magnitude;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public float At(Vector3 center) =>
                normal.x * center.x + normal.y * center.y + normal.z * center.z + distance;
        }
    }
}
