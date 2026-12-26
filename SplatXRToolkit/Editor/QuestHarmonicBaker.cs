using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
using Block = SplatXR.QuestSplatHarmonics.Block;

namespace SplatXR
{
    // One writer per import. Preserve repeated quantized vectors exactly while
    // they fit in the palette. Raw, unclustered PLY can exceed 65536 entries.
    internal sealed class QuestHarmonicBaker
    {
        private readonly int capacity;
        private readonly List<Row> palette = new List<Row>();
        private Dictionary<Row, ushort> labels = new Dictionary<Row, ushort>();
        private ushort[] indices;
        private Row[] unclustered;
        private int received;
        internal bool HasData => received > 0;

        internal QuestHarmonicBaker(int capacity = 65536)
        {
            if (capacity < 1 || capacity > 65536)
                throw new ArgumentOutOfRangeException(nameof(capacity));
            this.capacity = capacity;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Row : IEquatable<Row>
        {
            public Block R, G, B;

            public static Row Pack(float[] weights)
            {
                Row result = default;
                Span<byte> bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref result, 1));
                for (int c = 0; c < 3; ++c)
                {
                    float peak = 0;
                    for (int i = 0; i < 15; ++i)
                        peak = Math.Max(peak, Math.Abs(weights[15 * c + i]));
                    if (!(peak <= 127f)) throw new InvalidDataException("A directional coefficient is out of range.");
                    int scale = Math.Max(105, BitConverter.SingleToInt32Bits(peak / 127f) >> 23);
                    if (peak > 127f * BitConverter.Int32BitsToSingle(scale << 23)) ++scale;
                    float inv = BitConverter.Int32BitsToSingle((254 - scale) << 23);
                    for (int i = 0; i < 15; ++i)
                        bytes[16 * c + i] = checked((byte)(128 + Mathf.RoundToInt(weights[15 * c + i] * inv)));
                    bytes[16 * c + 15] = (byte)scale;
                }
                return result;
            }

            private static bool Same(in Block x, in Block y) =>
                x.X == y.X && x.Y == y.Y && x.Z == y.Z && x.W == y.W;

            public bool Equals(Row other) => Same(R, other.R) && Same(G, other.G) && Same(B, other.B);
            public override bool Equals(object obj) => obj is Row row && Equals(row);

            private static uint Mix(uint h, in Block b) =>
                unchecked(((((h * 397) ^ b.X) * 397 ^ b.Y) * 397 ^ b.Z) * 397 ^ b.W);
            public override int GetHashCode() => unchecked((int)Mix(Mix(Mix(17, R), G), B));

            public float Get(int axis)
            {
                int channel = axis / 15;
                Block v = channel == 0 ? R : channel == 1 ? G : B;
                int index = axis - 15 * channel;
                uint group = index < 4 ? v.X : index < 8 ? v.Y : index < 12 ? v.Z : v.W;
                int value = (int)((group >> (8 * (index & 3))) & 255) - 128;
                return value * BitConverter.Int32BitsToSingle((int)(v.W >> 24) << 23);
            }
        }

        internal void Add(int total, float[] coefficients)
        {
            if (indices == null)
            {
                QuestScenePackage.RecordCount(total);
                indices = new ushort[total];
            }
            if (total != indices.Length || received >= total || coefficients == null || coefficients.Length != 45)
                throw new InvalidDataException("Inconsistent directional color rows.");
            Row row = Row.Pack(coefficients);
            if (unclustered == null)
            {
                if (labels.TryGetValue(row, out ushort index))
                {
                    indices[received++] = index;
                    return;
                }
                if (palette.Count < capacity)
                {
                    ushort id = (ushort)palette.Count;
                    labels.Add(row, id);
                    palette.Add(row);
                    indices[received++] = id;
                    return;
                }

                // Expand only on the first overflow, using 48 bytes per original
                // instead of retaining a 45-float staging table for every file.
                unclustered = new Row[total];
                for (int i = 0; i < received; ++i) unclustered[i] = palette[indices[i]];
                labels = null;
                palette.Clear();
            }
            unclustered[received++] = row;
        }

        internal void Write(Stream destination, string sceneId, int[] sourceIds, QuestSplatData[] source,
            Quaternion rotation)
        {
            if (!HasData || received != indices.Length || received != source.Length || sourceIds.Length != received)
                throw new InvalidDataException("Directional color count differs from the original splats.");
            if (unclustered != null)
            {
                new Partition(unclustered, palette, indices).Build(capacity);
                unclustered = null;
            }
            int start = (received + 1) / 2;
            var data = new Block[start + 3 * palette.Count];
            for (int i = 0; i < received; ++i)
            {
                int id = sourceIds[i];
                Vector4 c = source[id].Color;
                uint rg = Mathf.FloatToHalf(c.x) | ((uint)Mathf.FloatToHalf(c.y) << 16);
                uint blueIndex = Mathf.FloatToHalf(c.z) | ((uint)indices[id] << 16);
                ref Block pair = ref data[i / 2];
                if ((i & 1) == 0) { pair.X = rg; pair.Y = blueIndex; }
                else { pair.Z = rg; pair.W = blueIndex; }
            }
            for (int i = 0; i < palette.Count; ++i)
            {
                int at = start + 3 * i;
                data[at] = palette[i].R;
                data[at + 1] = palette[i].G;
                data[at + 2] = palette[i].B;
            }
            // Invert the baker's X reflection, then the source rotation.
            // Translation and uniform scale cancel for unit view directions.
            var m = Matrix4x4.Rotate(rotation);
            float[] basis = { -m.m00, m.m10, m.m20, -m.m01, m.m11, m.m21, -m.m02, m.m12, m.m22 };
            QuestSplatHarmonics.Write(destination, sceneId, received, palette.Count, basis, data);
        }

        // Bounded-depth variance partitioning for unclustered coefficients.
        // Every original contributes to the final centroid, including repeats.
        private sealed class Partition
        {
            private readonly Row[] values;
            private readonly List<Row> colors;
            private readonly ushort[] output;
            private readonly int[] order;
            private readonly double[] sum = new double[45], squares = new double[45];
            private readonly float[] mean = new float[45];

            public Partition(Row[] values, List<Row> colors, ushort[] output)
            {
                this.values = values;
                this.colors = colors;
                this.output = output;
                order = new int[values.Length];
                for (int i = 0; i < order.Length; ++i) order[i] = i;
            }

            // Subdivide the group with the most remaining variation first.
            // A dense cluster of almost identical colors should not consume
            // half the palette. The source interval resolves ties reproducibly.
            private sealed class Group
            {
                internal int Start, End, Axis, Level;
                internal double Score, Threshold;
            }

            private readonly SortedSet<Group> groups = new SortedSet<Group>(
                Comparer<Group>.Create((a, b) => a.Score != b.Score ?
                    b.Score.CompareTo(a.Score) : a.Start.CompareTo(b.Start)));

            // A mean cut would assign two barely different common colors to
            // opposite groups while mixing a rare highlight into one of them.
            // Maximize between-group variance on the chosen axis instead.
            private const int Bins = 31;
            private readonly int[] histogram = new int[Bins];
            private readonly double[] mass = new double[Bins];

            private double Threshold(Group g)
            {
                double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
                for (int i = g.Start; i < g.End; ++i)
                {
                    double x = values[order[i]].Get(g.Axis);
                    lo = Math.Min(lo, x);
                    hi = Math.Max(hi, x);
                }
                if (!(lo < hi)) return g.Threshold;
                Array.Clear(histogram, 0, Bins);
                Array.Clear(mass, 0, Bins);
                double step = (hi - lo) / Bins;
                for (int i = g.Start; i < g.End; ++i)
                {
                    double x = values[order[i]].Get(g.Axis);
                    int bin = Math.Min(Bins - 1, (int)((x - lo) / step));
                    ++histogram[bin];
                    mass[bin] += x;
                }
                double best = 0, candidate = g.Threshold, total = 0;
                int count = 0, n = g.End - g.Start;
                for (int b = 0; b < Bins - 1; ++b)
                {
                    count += histogram[b];
                    total += mass[b];
                    if (count == 0 || count == n) continue;
                    double delta = total - count * g.Threshold;
                    double score = delta * delta / ((double)count * (n - count));
                    if (score <= best) continue;
                    best = score;
                    candidate = lo + (b + 1) * step;
                }
                return candidate;
            }

            public void Build(int slots)
            {
                Measure(0, order.Length, 0);
                while (groups.Count < slots && groups.Min.Score > 0)
                {
                    var g = groups.Min;
                    groups.Remove(g);
                    double threshold = Threshold(g);
                    int mid = g.Start;
                    for (int i = g.Start; i < g.End; ++i)
                    {
                        if (values[order[i]].Get(g.Axis) >= threshold) continue;
                        int tmp = order[i];
                        order[i] = order[mid];
                        order[mid++] = tmp;
                    }
                    if (mid == g.Start || mid == g.End) mid = g.Start + (g.End - g.Start) / 2;
                    Measure(g.Start, mid, g.Level + 1);
                    Measure(mid, g.End, g.Level + 1);
                }

                foreach (var g in groups)
                {
                    Array.Clear(sum, 0, sum.Length);
                    for (int i = g.Start; i < g.End; ++i)
                    {
                        int id = order[i];
                        output[id] = checked((ushort)colors.Count);
                        for (int j = 0; j < 45; ++j) sum[j] += values[id].Get(j);
                    }
                    for (int j = 0; j < 45; ++j) mean[j] = (float)(sum[j] / (g.End - g.Start));
                    colors.Add(Row.Pack(mean));
                }
            }

            private void Measure(int left, int end, int level)
            {
                var g = new Group { Start = left, End = end, Level = level };
                int n = end - left;
                // Bound the amount of work even for extremely skewed inputs.
                if (level < 32 && n > 1)
                {
                    Array.Clear(sum, 0, sum.Length);
                    Array.Clear(squares, 0, squares.Length);
                    for (int i = left; i < end; ++i)
                    {
                        ref Row v = ref values[order[i]];
                        for (int j = 0; j < 45; ++j)
                        {
                            double x = v.Get(j);
                            sum[j] += x;
                            squares[j] += x * x;
                        }
                    }
                    for (int j = 0; j < 45; ++j)
                    {
                        double diff = squares[j] - sum[j] * sum[j] / n;
                        if (diff <= g.Score) continue;
                        g.Score = diff;
                        g.Axis = j;
                        g.Threshold = sum[j] / n;
                    }
                }
                groups.Add(g);
            }
        }
    }
}
