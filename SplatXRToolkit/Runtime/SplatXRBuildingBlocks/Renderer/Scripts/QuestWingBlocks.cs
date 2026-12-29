using System;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Threading;

namespace SplatXR
{
    // One instance, not a Unity Mesh. The shader expands its 36 vertex IDs
    // into six faces. Position and cell size have the original SXRB units.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal readonly struct QuestWingBlock
    {
        internal const int Stride = 32;
        internal const int VertexCount = 36;
        internal readonly float X, Y, Z, Size;
        internal readonly float R, G, B, Weight;

        internal QuestWingBlock(double x, double y, double z, double size,
            double r, double g, double b, double weight)
        {
            X = (float)x; Y = (float)y; Z = (float)z; Size = (float)size;
            R = (float)r; G = (float)g; B = (float)b; Weight = (float)weight;
        }
    }

    /// <summary>
    /// CPU-only counterpart of the PC block builder. Run after SXRB verification
    /// on the loading thread, before releasing the selected brush data.
    /// </summary>
    internal static class QuestWingBlocks
    {
        internal const int MaxBlocks = 32768;

        /// <summary>
        /// The root and span are the shared effect frame, before material or model
        /// scaling. For locations each anchor derives its own radial span. Limit
        /// applies to accepted cells only, never to the source samples.
        /// </summary>
        internal static QuestWingBlock[] Build(QuestBrushSet data, bool solo,
            float rootX, float rootY, float rootZ, float span,
            int limit = MaxBlocks, CancellationToken cancellation = default)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (limit < 0 || limit > MaxBlocks) throw new ArgumentOutOfRangeException(nameof(limit));
            if (!float.IsFinite(rootX) || !float.IsFinite(rootY) || !float.IsFinite(rootZ))
                throw new ArgumentException("Expected a finite scan-local pivot.");
            if (!(span > 0) || !float.IsFinite(span * span))
                throw new ArgumentOutOfRangeException(nameof(span));
            cancellation.ThrowIfCancellationRequested();
            int minimum = solo ? 3 : 2;
            int n = data.Count, maximum = n / minimum;
            int capacity = Math.Min(limit, maximum);
            if (capacity == 0) return Array.Empty<QuestWingBlock>();

            // No dictionary objects or per-cell heap arrays. The load factor
            // stays below 0.8. The head table doubles as a staging area once
            // the chains are complete, including indices of overflow cells.
            int slots = 8;
            while (slots < n + (n >> 2)) slots <<= 1;
            int words = capacity * (QuestWingBlock.Stride / sizeof(int));
            int workspace = Math.Max(slots, words + maximum - capacity);
            int[] heads = null;
            ulong[] nodes = null;
            try
            {
                heads = ArrayPool<int>.Shared.Rent(workspace);
                nodes = ArrayPool<ulong>.Shared.Rent(n);
                Array.Clear(heads, 0, slots);
                Group(data.Anchors, solo, rootX, rootY, rootZ, span, heads, slots - 1, nodes, cancellation);
                var staged = MemoryMarshal.Cast<int, QuestWingBlock>(heads.AsSpan(0, words));
                int accepted = 0;
                for (int i = 0; i < n; ++i)
                {
                    if ((i & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                    // Zero key = skipped record or non-head. Zero link = singleton.
                    ulong node = nodes[i];
                    if ((node >> 32) == 0 || (node & uint.MaxValue) == 0) continue;
                    if (!Aggregate(data.Anchors, nodes, i, solo, span, cancellation, out var block)) continue;
                    if (accepted < capacity) staged[accepted] = block;
                    else heads[words + accepted - capacity] = i;
                    ++accepted;
                }
                cancellation.ThrowIfCancellationRequested();
                if (accepted == 0) return Array.Empty<QuestWingBlock>();
                if (accepted <= capacity) return staged.Slice(0, accepted).ToArray();

                // A smaller budget should cover the whole object. Sample the
                // middle of each interval in stable first-observation order.
                var output = new QuestWingBlock[capacity];
                for (int i = 0; i < capacity; ++i)
                {
                    if ((i & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                    int j = (int)(((2L * i + 1L) * accepted) / (2L * capacity));
                    if (j < capacity) output[i] = staged[j];
                    else if (!Aggregate(data.Anchors, nodes, heads[words + j - capacity], solo,
                        span, cancellation, out output[i]))
                        throw new InvalidOperationException("The selected anchor cell changed.");
                }
                cancellation.ThrowIfCancellationRequested();
                return output;
            }
            finally
            {
                if (nodes != null) ArrayPool<ulong>.Shared.Return(nodes);
                if (heads != null) ArrayPool<int>.Shared.Return(heads);
            }
        }

        private static double SpanAt(double length) => Math.Min(27.0, Math.Max(.70, .318 * length));

        // floor(6 * log2(span/.7)), in six fixed bands per octave. No
        // per-anchor transcendental or platform-dependent logarithm near 2^k.
        private static uint Shell(double span)
        {
            double q = span / .70;
            uint group = 0;
            if (q >= 16) { group += 24; q *= .0625; }
            if (q >= 4) { group += 12; q *= .25; }
            if (q >= 2) { group += 6; q *= .5; }
            return group + (q < 1.4142135623730951
                ? (q < 1.122462048309373 ? 0u : q < 1.2599210498948732 ? 1u : 2u)
                : (q < 1.5874010519681994 ? 3u : q < 1.7817974362806785 ? 4u : 5u));
        }

        private static uint Key(in QuestBrushAnchor row, bool solo, double nx, double ny, double nz, double span)
        {
            if ((row.Pigment >> 24) < 28 || !(row.Size > 0)) return 0;
            double x = row.X, y = row.Y, z = row.Z;
            double distance = Math.Sqrt(x * x + y * y + z * z);
            if ((!solo && distance < 1.6) || !(distance < 480)) return 0;
            if (!solo) span = SpanAt(distance);
            double h = span / 13.0;
            if (row.Size > 1.45 * h) return 0;
            double ix = (x - nx) / h, iy = (y - ny) / h, iz = (z - nz) / h;
            // Test before conversion, even for an extreme but finite root.
            if (ix < -240 || ix >= 241 || iy < -240 || iy >= 241 || iz < -240 || iz >= 241) return 0;
            uint cx = (uint)((int)Math.Floor(ix) + 256);
            uint cy = (uint)((int)Math.Floor(iy) + 256);
            uint cz = (uint)((int)Math.Floor(iz) + 256);
            uint shell = solo ? 0 : Shell(span);
            // 9 + 9 + 9 + 5 bits. The coordinate bias leaves zero free.
            return cx | (cy << 9) | (cz << 18) | (shell << 27);
        }

        private static void Group(QuestBrushAnchor[] rows, bool solo, double nx, double ny, double nz,
            double span, int[] heads, int mask, ulong[] nodes, CancellationToken token)
        {
            // Insert backwards. Every list then visits the source in PC order,
            // regardless of the probing sequence or the current pool capacity.
            for (int i = rows.Length - 1; i >= 0; --i)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                uint key = Key(rows[i], solo, nx, ny, nz, span);
                if (key == 0) { nodes[i] = 0; continue; }
                uint hash = unchecked((key ^ (key >> 16)) * 0x9e3779b1u);
                int slot = (int)((hash ^ (hash >> 16)) & (uint)mask);
                int head = heads[slot];
                while (head != 0 && nodes[head - 1] >> 32 != key)
                {
                    slot = (slot + 1) & mask;
                    head = heads[slot];
                }
                // Only the earliest sample retains the key in its upper word.
                // All lower words remain one-based links, including duplicates.
                if (head != 0) nodes[head - 1] &= uint.MaxValue;
                nodes[i] = ((ulong)key << 32) | (uint)head;
                heads[slot] = i + 1;
            }
        }

        private static bool Aggregate(QuestBrushAnchor[] rows, ulong[] nodes, int first,
            bool solo, double span, CancellationToken token, out QuestWingBlock block)
        {
            block = default;
            int count = 0, peak = 0;
            double sx = 0, sy = 0, sz = 0, sh = 0, sr = 0, sg = 0, sb = 0;
            double sw = 0, xx = 0, yy = 0, zz = 0;
            for (int j = first; j >= 0; j = (int)(nodes[j] & uint.MaxValue) - 1)
            {
                if ((++count & 1023) == 0) token.ThrowIfCancellationRequested();
                ref readonly var row = ref rows[j];
                uint rgb = row.Pigment;
                int a = (int)(rgb >> 24);
                double x = row.X, y = row.Y, z = row.Z;
                double h = (solo ? span : SpanAt(Math.Sqrt(x * x + y * y + z * z))) / 13.0;
                double w = (a / 255.0) * (.3 + (row.Ground >> 24) / 255.0);
                sx += w * x; sy += w * y; sz += w * z; sh += w * h;
                sr += w * (rgb & 255); sg += w * ((rgb >> 8) & 255); sb += w * ((rgb >> 16) & 255);
                sw += w; xx += w * x * x; yy += w * y * y; zz += w * z * z;
                if (a > peak) peak = a;
            }
            if ((solo && count < 3) || sw < .65 || peak < 91) return false;
            double inv = 1.0 / sw;
            double px = sx * inv, py = sy * inv, pz = sz * inv, size = sh * inv;
            if ((xx + yy + zz) * inv - (px * px + py * py + pz * pz) > size * size * 1.6)
                return false;
            block = new QuestWingBlock(px, py, pz, size, sr * inv / 255.0,
                sg * inv / 255.0, sb * inv / 255.0, Math.Min(1.0, .46 + .096 * sw));
            return true;
        }
    }
}
