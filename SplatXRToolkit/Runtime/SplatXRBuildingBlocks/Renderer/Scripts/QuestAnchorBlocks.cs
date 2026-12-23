using System;
using System.IO;

namespace SplatXR
{
    // SXRQ v1. The builder may reassign originals among each complete,
    // aligned run of four proxies of the same level (QuestLodBuilder.Refine).
    // A partial run at the end of the last cell is never refined.
    internal static class QuestAnchorBlocks
    {
        private const int MaxRecords = 3 * 4194304;

        // The caller must bound the ID against the total packed record count.
        // Count is the nominal number of originals, possibly short in the tail.
        internal static int Start(int n, int id, out int count, out int stride)
        {
            if (id < n) { count = stride = 1; return id; }
            int p = id - n, first = (p / 84) * 256, index = p % 84;
            int length = Math.Min(256, n - first), n4 = (length + 3) / 4, n16 = (length + 15) / 16;
            stride = index < n4 ? 4 : index < n4 + n16 ? 16 : 64;
            int start = first + stride * (index < n4 ? index : index < n4 + n16 ? index - n4 : index - n4 - n16);
            count = Math.Min(stride, n - start);
            if (count <= 0) throw new InvalidDataException("Invalid proxy slot.");
            return start;
        }

        // The nominal stride, not the clipped count, determines alignment.
        // All three block widths divide a cell, so alignment is global too.
        internal static int Range(int n, int start, int stride, out int parents, out int end)
        {
            int width = 4 * stride, first = start & -width;
            if (stride > 1 && first + width <= n)
            {
                parents = 4;
                end = first + width;
                return first;
            }
            parents = 1;
            end = Math.Min(n, start + stride);
            return start;
        }

        // Use the finest complete level that fits a conservative transition
        // allowance. With very large scans, 64 is the only complete option.
        internal static int CoarseStride(int originalCount, int capacity)
        {
            if (originalCount < 1 || originalCount > MaxRecords || capacity < 1 || capacity > originalCount)
                throw new ArgumentOutOfRangeException();
            int allowance = Math.Min(180000, 3 * capacity / 4);
            return (originalCount + 3) / 4 <= allowance ? 4 :
                (originalCount + 15) / 16 <= allowance ? 16 : 64;
        }

        // Include each group once, including a partial final cell.
        internal static void Coarse(int originalCount, int stride, Span<int> slots)
        {
            if (originalCount < 1 || originalCount > MaxRecords ||
                (stride != 4 && stride != 16 && stride != 64) ||
                slots.Length != (originalCount + stride - 1) / stride)
                throw new ArgumentException("Invalid temporary order capacity.");
            int cursor = originalCount;
            int k = 0;
            for (int first = 0; first < originalCount; first += 256)
            {
                int n = Math.Min(256, originalCount - first);
                int n4 = (n + 3) / 4, n16 = (n + 15) / 16;
                int id = cursor + (stride == 4 ? 0 : stride == 16 ? n4 : n4 + n16);
                for (int i = 0; i < n; i += stride)
                    slots[k++] = id++;
                cursor += n4 + n16 + (n + 63) / 64;
            }
            if (k != slots.Length || cursor > MaxRecords)
                throw new InvalidDataException("Invalid coarse record layout.");
        }

        // Validate an anchor after reading it, before sorting it for the camera.
        // This checks the structural exclusion rule in one pass without allocation.
        // Binding to the scene digest and proving provenance need separate checks.
        public static int Validate(int originalCount, ReadOnlySpan<int> spatialIds)
        {
            int n = originalCount;
            if (n <= 0 || n > MaxRecords || spatialIds.Length == 0 || spatialIds.Length > n)
                throw new InvalidDataException("Invalid anchor dimensions.");
            int total = n + (n + 3) / 4 + (n + 15) / 16 + (n + 63) / 64;
            if (total > MaxRecords) throw new InvalidDataException("Invalid packed record count.");

            int nominalEnd = 0, proxyEnd = 0, lastOriginal = -1;
            int previousCell = -1, previousStride = 0, proxyCount = 0;
            foreach (int id in spatialIds)
            {
                if ((uint)id >= (uint)total) throw new InvalidDataException("Invalid anchor ID.");
                int start = Start(n, id, out int count, out int stride);
                if (start < nominalEnd) throw new InvalidDataException("Overlapping or unordered anchor slots.");
                nominalEnd = start + count;
                if (stride == 1)
                {
                    if (start < proxyEnd) throw new InvalidDataException("Original inside a retained refinement block.");
                    lastOriginal = start;
                    continue;
                }
                ++proxyCount;
                int cell = start / 256;
                if (cell == previousCell && stride != previousStride)
                    throw new InvalidDataException("More than one anchor proxy level in a cell.");
                previousCell = cell;
                previousStride = stride;
                int first = Range(n, start, stride, out _, out proxyEnd);
                if (lastOriginal >= first)
                    throw new InvalidDataException("Retained proxy may contain a preceding original.");
            }
            return proxyCount;
        }
    }
}
