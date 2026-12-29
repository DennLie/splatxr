using System;
using System.IO;
using System.Threading;

namespace SplatXR
{
    [Flags]
    public enum QuestBrushLevels
    {
        Ground = 1, Body = 2, Detail = 4,
        All = Ground | Body | Detail
    }

    /// <summary>
    /// A verified SXRB subset, built on the caller's loading thread. May be released
    /// after PrepareBrushLayer. No stream ownership and no Unity API calls.
    /// </summary>
    public sealed class QuestBrushSet
    {
        public string SceneId { get; }
        public int Count => Anchors.Length;
        public int SourceCount { get; }
        internal readonly QuestBrushAnchor[] Anchors;
        internal readonly int[] Rank;

        private QuestBrushSet(string sceneId, int sourceCount, QuestBrushAnchor[] rows, int[] rank)
        {
            SceneId = sceneId;
            SourceCount = sourceCount;
            Anchors = rows;
            Rank = rank;
        }

        public static QuestBrushSet Read(Stream source, long storedBytes, string sceneId,
            string payloadSha256, string archiveSha256, int expectedCount, int capacity,
            QuestBrushLevels levels = QuestBrushLevels.All, CancellationToken cancellation = default)
        {
            if (capacity < 1 || capacity > QuestBrushArchive.MaxAnchors)
                throw new ArgumentOutOfRangeException(nameof(capacity));
            if (levels == 0 || (levels & ~QuestBrushLevels.All) != 0)
                throw new ArgumentOutOfRangeException(nameof(levels));
            var rows = QuestBrushArchive.Read(source, storedBytes, sceneId, payloadSha256, archiveSha256,
                expectedCount, cancellation);
            if (rows.Length != expectedCount) throw new InvalidDataException("Unexpected SXRB anchor count.");
            return Select(sceneId, rows, capacity, levels, cancellation);
        }

        // The archive stores levels and spatial cells in order. A prefix would omit
        // entire sides of an object. Visit evenly spaced dyadic intervals instead.
        // The digital shift avoids bias toward the first cell for tiny budgets.
        private static int Reverse(int value, int bits)
        {
            uint v = (uint)value;
            v = ((v & 0x55555555u) << 1) | ((v >> 1) & 0x55555555u);
            v = ((v & 0x33333333u) << 2) | ((v >> 2) & 0x33333333u);
            v = ((v & 0x0f0f0f0fu) << 4) | ((v >> 4) & 0x0f0f0f0fu);
            v = ((v & 0x00ff00ffu) << 8) | ((v >> 8) & 0x00ff00ffu);
            v = ((v << 16) | (v >> 16)) ^ 0x6a09e667u;
            return (int)(v >> (32 - bits));
        }

        internal static QuestBrushSet Select(string sceneId, QuestBrushAnchor[] rows,
            int capacity, QuestBrushLevels levels, CancellationToken token)
        {
            // Validate() in the reader establishes monotonically increasing levels.
            int ground = 0, body = 0;
            for (int i = 0; i < rows.Length; ++i)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                uint level = rows[i].Ground >> 24;
                if (level == 0) ++ground;
                if (level == 128) ++body;
            }
            int g = (levels & QuestBrushLevels.Ground) != 0 ? ground : 0;
            int b = (levels & QuestBrushLevels.Body) != 0 ? body : 0;
            int f = (levels & QuestBrushLevels.Detail) != 0 ? rows.Length - ground - body : 0;
            int total = g + b + f;
            if (total == 0) throw new InvalidDataException("No anchors in the requested SXRB levels.");
            int count = Math.Min(capacity, total);
            int bits = 1;
            while ((1 << bits) < total) ++bits;
            var rank = new int[rows.Length];
            int picked = 0;
            for (int i = 0; picked < count; ++i)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                int j = Reverse(i, bits);
                if (j >= total) continue;
                int index = j < g ? j : j < g + b ? ground + j - g : ground + body + j - g - b;
                rank[index] = ++picked;
            }
            var selected = count == rows.Length ? rows : new QuestBrushAnchor[count];
            var priorities = new int[count];
            for (int i = 0, j = 0; i < rows.Length; ++i)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                if (rank[i] == 0) continue;
                // Preserve original order for equal depth even as the limit changes.
                if (selected != rows) selected[j] = rows[i];
                priorities[j++] = rank[i] - 1;
            }
            token.ThrowIfCancellationRequested();
            return new QuestBrushSet(sceneId, rows.Length, selected, priorities);
        }
    }

    // One stable, shared back-to-front order for both eyes. Translation cancels
    // from the depth difference. A change to color or music never uploads IDs.
    internal sealed class QuestBrushOrder
    {
        private readonly struct Point
        {
            internal readonly float X, Y, Z, Bias;
            internal Point(in QuestBrushAnchor row)
            {
                X = row.X; Y = row.Y; Z = row.Z;
                Bias = .71f * row.Size;
            }
        }

        private readonly Point[] points;
        private readonly int[] rank, active, key, temp;
        private readonly int[] low = new int[4096], high = new int[4096];
        private float forwardX, forwardY, forwardZ;
        private int previous = -1;
        internal readonly int[] Sorted;

        internal QuestBrushOrder(QuestBrushSet set)
        {
            int n = set.Count;
            points = new Point[n];
            for (int i = 0; i < n; ++i) points[i] = new Point(set.Anchors[i]);
            rank = set.Rank;
            active = new int[n];
            key = new int[n];
            temp = new int[n];
            Sorted = new int[n];
        }

        internal bool Update(int count, float x, float y, float z)
        {
            if (count < 1 || count > points.Length) throw new ArgumentOutOfRangeException(nameof(count));
            if (count == previous && x == forwardX && y == forwardY && z == forwardZ) return false;
            if (count != previous)
            {
                for (int i = 0, j = 0; i < rank.Length; ++i)
                    if (rank[i] < count) active[j++] = i;
            }
            Array.Clear(low, 0, 4096);
            Array.Clear(high, 0, 4096);
            for (int i = 0; i < count; ++i)
            {
                int id = active[i];
                ref readonly var p = ref points[id];
                float depth = x * p.X + y * p.Y + z * p.Z + p.Bias;
                uint bits = unchecked((uint)BitConverter.SingleToInt32Bits(depth));
                // A scan can straddle its local origin while entirely in front of
                // the viewer. Keep positive depths before negative ones on a turn.
                int k = (int)((bits ^ (bits >= 0x80000000u ? 0u : 0x7fffffffu)) >> 8);
                key[id] = k;
                ++low[k & 4095];
                ++high[k >> 12];
            }
            for (int i = 0, a = 0, b = 0; i < 4096; ++i)
            {
                int nextA = a + low[i], nextB = b + high[i];
                low[i] = a; high[i] = b;
                a = nextA; b = nextB;
            }
            for (int i = 0; i < count; ++i)
            {
                int id = active[i];
                temp[low[key[id] & 4095]++] = id;
            }
            for (int i = 0; i < count; ++i)
            {
                int id = temp[i];
                Sorted[high[key[id] >> 12]++] = id;
            }
            previous = count;
            forwardX = x; forwardY = y; forwardZ = z;
            return true;
        }
    }
}
