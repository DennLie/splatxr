using System;
using System.Buffers;
using System.Threading;

namespace SplatXR
{
    // Six ordered float4 records. Each xyz lies on an observed anchor, not at
    // the average of a cluster inside a possibly hollow subject.
    internal static class QuestWingNodes
    {
        internal const int Count = 6;
        private const int TargetSamples = 6000;

        private struct Candidate
        {
            public double X, Y, Z, Weight, Nearest;
            public int Group;
        }

        private struct Sum
        {
            public double X, Y, Z, Weight, Best;
        }

        private static double Distance(in Candidate a, in Candidate b)
        {
            double x = a.X - b.X, y = a.Y - b.Y, z = a.Z - b.Z;
            return x * x + y * y + z * z;
        }

        /// <summary>
        /// Use the same immutable SXRB data, pivot and span as QuestWingBlocks.
        /// Up to six xyz/radius records are placed on samples. Empty positions
        /// keep the supplied root and span, including on an all-rejected scan.
        /// </summary>
        internal static float[] Build(QuestBrushSet data, bool solo,
            float rootX, float rootY, float rootZ, float span,
            int limit = Count, CancellationToken cancellation = default)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (limit < 0 || limit > Count) throw new ArgumentOutOfRangeException(nameof(limit));
            if (!float.IsFinite(rootX) || !float.IsFinite(rootY) || !float.IsFinite(rootZ))
                throw new ArgumentException("Expected a finite scan-local pivot.");
            if (!(span > 0) || !float.IsFinite(span * span))
                throw new ArgumentOutOfRangeException(nameof(span));
            cancellation.ThrowIfCancellationRequested();
            var output = new float[4 * Count];
            for (int j = 0; j < output.Length; j += 4)
            {
                output[j] = rootX; output[j + 1] = rootY; output[j + 2] = rootZ; output[j + 3] = span;
            }
            if (limit == 0 || data.Count == 0) return output;
            int stride = Math.Max(1, data.Count / TargetSamples);
            double side = Math.Max(.70, span);
            var samples = ArrayPool<Candidate>.Shared.Rent((data.Count + stride - 1) / stride);
            try
            {
                int n = 0;
                for (int i = 0, j = 0; i < data.Count; i += stride, ++j)
                {
                    if ((j & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                    ref readonly var row = ref data.Anchors[i];
                    uint opacity = row.Pigment >> 24;
                    double ox = row.X, oy = row.Y, oz = row.Z;
                    if (opacity < 77 || !(row.Size > 0) || oz < .4 ||
                        Math.Sqrt(ox * ox + oz * oz) < 2.33 || row.Size > side * .163) continue;
                    double x = (ox - rootX) / side, y = (oy - rootY) / side, z = (oz - rootZ) / side;
                    double length = Math.Sqrt(x * x + y * y + z * z);
                    if (!(length <= (solo ? 1.73 : 4.7))) continue;
                    double w = (.44 + opacity / 255.0) * (.51 + (row.Ground >> 24) / 255.0)
                        / (1.0 + (solo ? .71 : .21) * length * length);
                    samples[n++] = new Candidate { X = x, Y = y, Z = z, Weight = w, Nearest = 1e5 };
                }
                cancellation.ThrowIfCancellationRequested();
                if (n == 0) return output;

                // Seed by support, then by weighted distance to the nearest
                // selected sample. Strict comparisons preserve source tie order.
                Span<int> nodes = stackalloc int[Count];
                int used = 0;
                for (int i = 0; i < limit; ++i)
                {
                    cancellation.ThrowIfCancellationRequested();
                    double best = -1;
                    int index = 0;
                    for (int j = 0; j < n; ++j)
                    {
                        ref var p = ref samples[j];
                        double merit = p.Weight;
                        if (i > 0)
                        {
                            p.Nearest = Math.Min(p.Nearest, Distance(p, samples[nodes[i - 1]]));
                            merit *= p.Nearest;
                        }
                        if (merit > best) { best = merit; index = j; }
                    }
                    if (best <= 0) break;
                    nodes[used++] = index;
                }

                Span<Sum> sums = stackalloc Sum[Count];
                for (int pass = 0; pass < 4; ++pass)
                {
                    cancellation.ThrowIfCancellationRequested();
                    for (int i = 0; i < used; ++i) sums[i] = new Sum { Best = double.PositiveInfinity };
                    for (int j = 0; j < n; ++j)
                    {
                        ref var p = ref samples[j];
                        int group = 0;
                        double best = Distance(p, samples[nodes[0]]);
                        for (int i = 1; i < used; ++i)
                        {
                            double squared = Distance(p, samples[nodes[i]]);
                            if (squared < best) { best = squared; group = i; }
                        }
                        p.Group = group;
                        ref var a = ref sums[group];
                        a.Weight += p.Weight;
                        a.X += p.Weight * p.X; a.Y += p.Weight * p.Y; a.Z += p.Weight * p.Z;
                    }
                    for (int i = 0; i < used; ++i)
                    {
                        ref var a = ref sums[i];
                        if (a.Weight == 0) continue;
                        a.X /= a.Weight; a.Y /= a.Weight; a.Z /= a.Weight;
                    }
                    for (int j = 0; j < n; ++j)
                    {
                        ref readonly var p = ref samples[j];
                        ref var a = ref sums[p.Group];
                        double x = p.X - a.X, y = p.Y - a.Y, z = p.Z - a.Z;
                        double distance = (x * x + y * y + z * z) / (.45 + p.Weight);
                        if (distance < a.Best) { a.Best = distance; nodes[p.Group] = j; }
                    }
                }

                // Preserve fourth-pass memberships while measuring radii from
                // the final representatives. The PC uses the same convention.
                for (int i = 0; i < used; ++i) sums[i].Best = 0;
                for (int j = 0; j < n; ++j)
                {
                    ref readonly var p = ref samples[j];
                    sums[p.Group].Best += p.Weight * Distance(samples[nodes[p.Group]], p);
                }
                for (int i = 0; i < used; ++i)
                {
                    ref readonly var p = ref samples[nodes[i]];
                    ref readonly var a = ref sums[i];
                    if (a.Weight == 0) continue;
                    double radius = Math.Sqrt(a.Best / Math.Max(.0001, a.Weight));
                    radius = Math.Max(solo ? .105 : .38, Math.Min(radius, solo ? .55 : 1.55));
                    output[4 * i] = (float)(p.X * side + rootX);
                    output[4 * i + 1] = (float)(p.Y * side + rootY);
                    output[4 * i + 2] = (float)(p.Z * side + rootZ);
                    output[4 * i + 3] = (float)(side * radius);
                }
                cancellation.ThrowIfCancellationRequested();
                return output;
            }
            finally { ArrayPool<Candidate>.Shared.Return(samples); }
        }
    }
}
