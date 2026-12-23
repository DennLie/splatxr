using System;
using System.Collections.Generic;
using UnityEngine;

namespace SplatXR
{
    internal static class QuestLodBuilder
    {
        internal const int CellSize = 256;
        private const int LargestGroup = 64;

        public static QuestLodTree Build(QuestSplatData[] originals)
        {
            if (originals == null) throw new ArgumentNullException(nameof(originals));
            int n = originals.Length;
            var ids = new int[n];
            for (int i = 0; i < n; i++) ids[i] = i;
            new SpatialOrder(originals, ids).Split(0, n);

            var cells = new QuestLodCell[Groups(n, CellSize)];
            var proxies = new QuestSplatData[Groups(n, 4) + Groups(n, 16) + Groups(n, LargestGroup)];
            var merger = new Merger();
            int next = 0;
            for (int i = 0; i < cells.Length; i++)
            {
                int start = i * CellSize;
                int end = Math.Min(start + CellSize, n);
                cells[i] = new QuestLodCell(start, end - start, next);
                // Fit each level to the originals, avoiding compounded alpha and covariance errors.
                for (int size = 4; size <= LargestGroup; size *= 4)
                    for (int j = start; j < end; j += size)
                        proxies[next++] = merger.Merge(originals, ids, j, Math.Min(size, end - j));
            }
            return new QuestLodTree(ids, cells, proxies);
        }

        private static int Groups(int n, int size) => (n + size - 1) / size;

        // Partition indices only. Every split aligns with the next smaller group size,
        // so each 64-splat cluster contains four nested 16-splat clusters, etc.
        private sealed class SpatialOrder : IComparer<int>
        {
            private readonly QuestSplatData[] data;
            private readonly int[] ids;
            private int axis;

            public SpatialOrder(QuestSplatData[] data, int[] ids)
            {
                this.data = data;
                this.ids = ids;
            }

            public void Split(int start, int count)
            {
                if (count <= 4) return;
                Vector3 min = data[ids[start]].CenterOpacity;
                Vector3 max = min;
                for (int i = start + 1; i < start + count; i++)
                {
                    Vector3 p = data[ids[i]].CenterOpacity;
                    min = Vector3.Min(min, p);
                    max = Vector3.Max(max, p);
                }
                Vector3 span = max - min;
                axis = span.y > span.x ? 1 : 0;
                if (span.z > span[axis]) axis = 2;
                int stride = CellSize;
                while (stride >= count) stride /= 4;
                int left = (count + stride) / (2 * stride) * stride;
                Partition(start, start + count - 1, start + left);
                Split(start, left);
                Split(start + left, count - left);
            }

            public int Compare(int a, int b)
            {
                int c = data[a].CenterOpacity[axis].CompareTo(data[b].CenterOpacity[axis]);
                return c != 0 ? c : a.CompareTo(b);
            }

            // Quickselect avoids sorting each subtree in full. Fall back to a bounded
            // comparison sort for pathological pivot sequences.
            private void Partition(int lo, int hi, int split)
            {
                for (int pass = 0; lo < hi; pass++)
                {
                    if (pass == 32)
                    {
                        Array.Sort(ids, lo, hi - lo + 1, this);
                        return;
                    }
                    int i = lo, j = hi, pivot = ids[lo + (hi - lo) / 2];
                    while (i <= j)
                    {
                        while (Compare(ids[i], pivot) < 0) i++;
                        while (Compare(ids[j], pivot) > 0) j--;
                        if (i <= j)
                        {
                            (ids[i], ids[j]) = (ids[j], ids[i]);
                            i++;
                            j--;
                        }
                    }
                    if (split <= j) hi = j;
                    else if (split >= i) lo = i;
                    else return;
                }
            }
        }

        // Reuse a single group of scratch storage for the entire build.
        private sealed class Merger
        {
            private readonly QuestSplatData[] group = new QuestSplatData[LargestGroup];
            private readonly double[] areas = new double[LargestGroup];
            private readonly int[] queue = new int[LargestGroup];

            public QuestSplatData Merge(QuestSplatData[] data, int[] ids, int start, int count)
            {
                if (count == 1) return data[ids[start]];
                int n = 0;
                for (int i = start; i < start + count; i++)
                {
                    ref readonly var record = ref data[ids[i]];
                    if (record.CenterOpacity.w <= 0) continue;
                    group[n] = record;
                    areas[n] = Area(record.CovA, record.CovB);
                    queue[n] = n;
                    n++;
                }
                if (n == 0) return data[ids[start]];

                // One proxy cannot represent disconnected objects. Keep the connected
                // component with the greatest opacity-weighted projected area. This can
                // drop a smaller island at coarse levels, but avoids filling empty space.
                int first = 0, end = 0, tail = 0;
                double mass = 0;
                while (tail < n)
                {
                    int head = tail++;
                    double sum = 0;
                    for (int i = head; i < tail; i++)
                    {
                        int k = queue[i];
                        sum += areas[k] * group[k].CenterOpacity.w;
                        for (int j = tail; j < n; j++)
                        {
                            if (!Overlaps(group[k], group[queue[j]])) continue;
                            (queue[j], queue[tail]) = (queue[tail], queue[j]);
                            tail++;
                        }
                    }
                    if (sum > mass)
                    {
                        first = head;
                        end = tail;
                        mass = sum;
                    }
                }
                if (end - first <= 1) return group[queue[first]];
                return Fit(first, end, mass);
            }

            private QuestSplatData Fit(int first, int end, double mass)
            {
                Vector3 origin = group[queue[first]].CenterOpacity;
                Vector3 offset = Vector3.zero, color = Vector3.zero;
                double totalArea = 0;
                int dominant = queue[first];
                for (int i = first; i < end; i++)
                {
                    int k = queue[i];
                    ref readonly var record = ref group[k];
                    double contribution = areas[k] * record.CenterOpacity.w;
                    if (contribution > areas[dominant] * group[dominant].CenterOpacity.w) dominant = k;
                    totalArea += areas[k];
                    float weight = (float)(contribution / mass);
                    offset += ((Vector3)record.CenterOpacity - origin) * weight;
                    color += (Vector3)record.Color * weight;
                }
                Vector3 center = origin + offset;
                Vector3 a = Vector3.zero, b = Vector3.zero;
                for (int i = first; i < end; i++)
                {
                    int k = queue[i];
                    ref readonly var record = ref group[k];
                    float weight = (float)(areas[k] * record.CenterOpacity.w / mass);
                    Vector3 d = (Vector3)record.CenterOpacity - center;
                    // Covariance of a mixture: mean child covariance plus center spread.
                    a += ((Vector3)record.CovA + d * d.x) * weight;
                    b += ((Vector3)record.CovB + new Vector3(d.y * d.y, d.y * d.z, d.z * d.z)) * weight;
                }

                // Crossing thin splats can have coincident centers yet generate a large
                // opaque sheet. Limit footprint inflation to 25% of the summed areas.
                double area = Area(a, b);
                if (area > 1.25 * totalArea) return group[dominant];

                // Estimate coverage inside the larger footprint. Coincident identical
                // Gaussians reproduce the composited center alpha exactly.
                double transmittance = 1;
                for (int i = first; i < end; i++)
                {
                    int k = queue[i];
                    transmittance *= 1 - group[k].CenterOpacity.w * Math.Min(1, areas[k] / area);
                }
                return new QuestSplatData(new Vector4(center.x, center.y, center.z, (float)(1 - transmittance)),
                    color, a, b);
            }

            // RMS projected area on the three coordinate planes, up to a common factor.
            private static double Area(Vector3 a, Vector3 b)
            {
                double minors = (double)a.x * b.x - (double)a.y * a.y +
                                (double)a.x * b.z - (double)a.z * a.z +
                                (double)b.x * b.z - (double)b.y * b.y;
                return Math.Sqrt(Math.Max(1e-48, minors / 3));
            }

            private static bool Overlaps(in QuestSplatData x, in QuestSplatData y)
            {
                Vector3 d = (Vector3)x.CenterOpacity - (Vector3)y.CenterOpacity;
                Vector3 a = x.CovA + y.CovA;
                Vector3 b = x.CovB + y.CovB;
                // Compare separation to the combined variance along the separation
                // direction, so a long tangential axis need not join parallel surfaces.
                float variance = a.x * d.x * d.x + b.x * d.y * d.y + b.z * d.z * d.z +
                    2 * (a.y * d.x * d.y + a.z * d.x * d.z + b.y * d.y * d.z);
                float distance2 = d.sqrMagnitude;
                return distance2 * distance2 <= 8 * variance;
            }
        }
    }
}
