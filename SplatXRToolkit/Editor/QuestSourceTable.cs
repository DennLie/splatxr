using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace SplatXR
{
    // Caller owns the seekable stream and validates the decoded source-space values.
    // Both formats use bounded scratch storage, independent of the number of splats.
    internal static class QuestSourceTable
    {
        internal static int ReadCsv(Stream stream, Action<int> begin,
            Action<Vector3, Vector3, float, Vector3, Vector3> add)
        {
            long start = Check(stream, begin, add);
            // Count and check the shape before the caller reserves its output.
            var buffer = new char[32 * 1024];
            int count = CsvPass(stream, buffer, null, (int.MaxValue - QuestSplatBinary.HeaderSize) / QuestSplatBinary.BytesPerSplat);
            if (count == 0) throw new InvalidDataException("SplatXR CSV has no data rows.");
            begin(count);
            stream.Position = start;
            if (CsvPass(stream, buffer, add, count) != count)
                throw new InvalidDataException("SplatXR CSV changed while reading.");
            return count;
        }

        private static int CsvPass(Stream stream, char[] buffer,
            Action<Vector3, Vector3, float, Vector3, Vector3> add, int limit)
        {
            // A UTF-8 BOM is optional. Reject invalid bytes and embedded NULs.
            using var reader = new StreamReader(stream, new UTF8Encoding(true, true), false, 16384, true);
            Span<float> f = stackalloc float[SplatCsvLoader.ColumnCount];
            int lines = 0, pending = 0;
            while (true)
            {
                int read;
                try { read = reader.Read(buffer, pending, buffer.Length - pending); }
                catch (DecoderFallbackException e) { throw new InvalidDataException("SplatXR CSV must be valid UTF-8.", e); }
                ReadOnlySpan<char> rest = buffer.AsSpan(0, pending + read);
                while (!rest.IsEmpty)
                {
                    int end = rest.IndexOf('\n');
                    if (end < 0 && read != 0) break;
                    var row = end < 0 ? rest : rest.Slice(0, end);
                    rest = end < 0 ? default : rest.Slice(end + 1);
                    if (!row.IsEmpty && row[row.Length - 1] == '\r') row = row.Slice(0, row.Length - 1);
                    if (++lines == 1) { CheckHeader(row); continue; }
                    if (lines - 1 > limit) throw new InvalidDataException("Too many SplatXR CSV rows.");
                    if (add == null)
                    {
                        int columns = 1;
                        bool value = false;
                        foreach (char c in row)
                        {
                            if (c == '\0' || c == '\r' || (c == ',' && !value)) { value = false; break; }
                            if (c == ',') { ++columns; value = false; }
                            else if (!value && !char.IsWhiteSpace(c)) value = true;
                        }
                        if (!value || columns != f.Length)
                            throw new InvalidDataException($"Expected 13 nonempty columns at CSV line {lines}.");
                    }
                    else
                    {
                        if (!SplatCsvLoader.TryParseValues(row, f, strict: true))
                            throw new InvalidDataException($"Invalid number at CSV line {lines}.");
                        add(Triple(f, 0), Triple(f, 4), f[3], Triple(f, 7), Triple(f, 10));
                    }
                }
                if (read == 0) break;
                pending = rest.Length;
                if (pending == buffer.Length) throw new InvalidDataException($"CSV line {lines + 1} is too long.");
                rest.CopyTo(buffer);
            }
            if (lines == 0) throw new InvalidDataException("Missing SplatXR CSV header.");
            return lines - 1;
        }

        private static void CheckHeader(ReadOnlySpan<char> line)
        {
            var fields = line.ToString().Split(',');
            for (int i = 0; i < fields.Length; ++i) fields[i] = fields[i].Trim();
            switch (string.Join(",", fields).ToLowerInvariant())
            {
                case "x,y,z,opacity,f_dc_0,f_dc_1,f_dc_2,cov6_0,cov6_1,cov6_2,cov6_3,cov6_4,cov6_5":
                case "x,y,z,opacity,f_dc_0,f_dc_1,f_dc_2,cov0,cov1,cov2,cov3,cov4,cov5":
                case "x,y,z,opacity,r,g,b,xx,xy,xz,yy,yz,zz":
                    return;
                default: throw new InvalidDataException("Expected a SplatXR CSV header in position, opacity, RGB, covariance order.");
            }
        }

        internal static int ReadBinary(Stream stream, Action<int> begin,
            Action<Vector3, Vector3, float, Vector3, Vector3> add)
        {
            long start = Check(stream, begin, add);
            var header = new byte[QuestSplatBinary.HeaderSize];
            ReadExactly(stream, header, 0, header.Length);
            if (!QuestSplatBinary.ReadHeader(header, stream.Length - start, out int count))
                throw new InvalidDataException("Invalid Quest splat binary header or payload size.");
            long data = start + header.Length;
            begin(count);

            // QuestSplatBinary.Write stores five separate columns. Seek once
            // per column and block instead of loading all five full arrays.
            const int batch = 1024;
            var buffer = new byte[Math.Min(count, batch) * QuestSplatBinary.BytesPerSplat];
            for (int first = 0; first < count; first += batch)
            {
                int n = Math.Min(batch, count - first);
                void Column(int offset, int width)
                {
                    stream.Position = data + sizeof(float) * ((long)offset * count + width * first);
                    ReadExactly(stream, buffer, sizeof(float) * offset * n, sizeof(float) * width * n);
                }
                Column(0, 3);
                Column(3, 3);
                Column(6, 1);
                Column(7, 3);
                Column(10, 3);
                var f = MemoryMarshal.Cast<byte, float>(buffer.AsSpan());
                for (int i = 0; i < n; ++i)
                    add(Triple(f, i * 3), Triple(f, n * 3 + i * 3), f[n * 6 + i],
                        Triple(f, n * 7 + i * 3), Triple(f, n * 10 + i * 3));
            }
            return count;
        }

        private static Vector3 Triple(ReadOnlySpan<float> f, int i) => new Vector3(f[i], f[i + 1], f[i + 2]);

        private static long Check(Stream stream, Action<int> begin, Delegate add)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            if (begin == null) throw new ArgumentNullException(nameof(begin));
            if (add == null) throw new ArgumentNullException(nameof(add));
            if (!stream.CanRead || !stream.CanSeek) throw new ArgumentException("Expected a readable, seekable stream.", nameof(stream));
            return stream.Position;
        }

        private static void ReadExactly(Stream stream, byte[] buffer, int offset, int length)
        {
            while (length > 0)
            {
                int read = stream.Read(buffer, offset, length);
                if (read == 0) throw new InvalidDataException("Truncated Quest splat binary.");
                offset += read;
                length -= read;
            }
        }
    }
}
