using System;
using System.Globalization;
using UnityEngine;

namespace SplatXR
{
    // USplat CSV: a header line, then one splat per line as
    // x,y,z,opacity,f_dc_0,f_dc_1,f_dc_2,cov0,cov1,cov2,cov3,cov4,cov5
    public static class SplatCsvLoader
    {
        internal const int ColumnCount = 13;

        public const int RecommendedMaxSplats = 200000;

        public static bool Load(TextAsset csvFile, out Vector3[] positions, out Vector3[] colors, out float[] opacities,
            out Vector3[] covariances0_3, out Vector3[] covariances3_6)
        {
            positions = colors = covariances0_3 = covariances3_6 = null;
            opacities = null;

            if (csvFile == null) return false;

            if (QuestSplatBinary.IsBinary(csvFile))
            {
                if (!QuestSplatBinary.TryRead(csvFile, out positions, out colors, out opacities,
                        out covariances0_3, out covariances3_6)) return false;
                WarnIfLarge(csvFile, positions.Length);
                return true;
            }

            ReadOnlySpan<char> rows = csvFile.text.AsSpan();
            TakeUntil(ref rows, '\n'); // Header
            // Count non-blank rows so a final newline doesn't force five large array copies.
            int capacity = CountRows(rows);

            positions = new Vector3[capacity];
            colors = new Vector3[capacity];
            opacities = new float[capacity];
            covariances0_3 = new Vector3[capacity];
            covariances3_6 = new Vector3[capacity];

            Span<float> values = stackalloc float[ColumnCount];
            int count = 0;
            int skipped = 0;
            int firstSkippedLine = 0;
            int lineNumber = 1;

            while (!rows.IsEmpty)
            {
                var line = TakeUntil(ref rows, '\n');
                lineNumber++;
                if (line.IsWhiteSpace()) continue;

                if (!TryParseValues(line, values))
                {
                    if (skipped == 0) firstSkippedLine = lineNumber;
                    skipped++;
                    continue;
                }

                positions[count] = new Vector3(values[0], values[1], values[2]);
                opacities[count] = values[3];
                colors[count] = new Vector3(values[4], values[5], values[6]);
                covariances0_3[count] = new Vector3(values[7], values[8], values[9]);
                covariances3_6[count] = new Vector3(values[10], values[11], values[12]);
                count++;
            }

            if (count < capacity)
            {
                System.Array.Resize(ref positions, count);
                System.Array.Resize(ref colors, count);
                System.Array.Resize(ref opacities, count);
                System.Array.Resize(ref covariances0_3, count);
                System.Array.Resize(ref covariances3_6, count);
            }

            if (skipped > 0)
            {
                Debug.LogWarning($"[SplatXR] Skipped {skipped} malformed line(s) in {csvFile.name} (first at line {firstSkippedLine}). " +
                                 $"Each line needs {ColumnCount} comma-separated numbers.", csvFile);
            }

            WarnIfLarge(csvFile, count);
            return true;
        }

        private static void WarnIfLarge(TextAsset csvFile, int count)
        {
            if (count > RecommendedMaxSplats)
            {
                Debug.LogWarning($"[SplatXR] {csvFile.name} has {count:N0} splats, which is more than the recommended maximum of " +
                                 $"{RecommendedMaxSplats:N0}. Rendering may be slow; consider cropping, decimating the splat, or using the LoD Renderer.", csvFile);
            }
        }

        private static int CountRows(ReadOnlySpan<char> rows)
        {
            int count = 0;
            while (!rows.IsEmpty)
            {
                if (!TakeUntil(ref rows, '\n').IsWhiteSpace()) count++;
            }
            return count;
        }

        private static ReadOnlySpan<char> TakeUntil(ref ReadOnlySpan<char> text, char delimiter)
        {
            int end = text.IndexOf(delimiter);
            if (end < 0)
            {
                var last = text;
                text = default;
                return last;
            }
            var value = text.Slice(0, end);
            text = text.Slice(end + 1);
            return value;
        }

        internal static bool TryParseValues(ReadOnlySpan<char> line, Span<float> values, bool strict = false)
        {
            // Only the strict stream importer requires the last field to consume the whole line.
            for (int i = 0; i < ColumnCount; i++)
            {
                var field = strict && i == ColumnCount - 1 ? line : TakeUntil(ref line, ',');
                if (!float.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
