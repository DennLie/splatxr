using System;
using System.Buffers.Binary;
using System.IO;
using UnityEngine;

namespace SplatXR
{
    // Headerless 32-byte records described by https://github.com/antimatter15/splat/blob/main/convert.py
    // The caller owns the stream and must discard partial output on any failure.
    internal static class QuestRawSplat
    {
        private const int Stride = 32;

        internal static int Read(Stream stream, Action<int> begin,
            Action<Vector3, Vector3, float, Vector3, Quaternion> add)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            if (begin == null) throw new ArgumentNullException(nameof(begin));
            if (add == null) throw new ArgumentNullException(nameof(add));
            if (!stream.CanRead || !stream.CanSeek)
                throw new ArgumentException("Expected a readable, seekable .splat stream.", nameof(stream));
            stream.Position = 0;
            long length = stream.Length;
            if (length <= 0 || length % Stride != 0 || length / Stride > int.MaxValue)
                throw new InvalidDataException("Expected a non-empty .splat file with complete 32-byte records.");

            var buffer = new byte[(int)Math.Min(length, 64 * 1024)];
            int count = (int)(length / Stride);
            int index = 0;
            // Read just the first record before the caller applies its own size limit.
            int size = Stride;
            while (index < count)
            {
                for (int filled = 0; filled < size;)
                {
                    int n = stream.Read(buffer, filled, size - filled);
                    if (n == 0) throw new InvalidDataException("Unexpected end of .splat file.");
                    filled += n;
                }
                if (index == 0)
                {
                    CheckPrefix(buffer, length);
                    begin(count);
                }
                for (int offset = 0; offset < size; offset += Stride, ++index)
                {
                    ReadOnlySpan<byte> row = buffer.AsSpan(offset, Stride);
                    var center = new Vector3(Float(row), Float(row.Slice(4)), Float(row.Slice(8)));
                    var sigma = new Vector3(Float(row.Slice(12)), Float(row.Slice(16)), Float(row.Slice(20)));
                    if (!Finite(center) || !Finite(sigma) || sigma.x < 0 || sigma.y < 0 || sigma.z < 0)
                        throw new InvalidDataException($"Invalid .splat position or scale at record {index + 1}.");

                    // File WXYZ uses (byte - 128) / 128. Normalization cancels the common divisor.
                    int w = row[28] - 128, x = row[29] - 128, y = row[30] - 128, z = row[31] - 128;
                    int norm2 = w * w + x * x + y * y + z * z;
                    // A zero-filled record is padding or corrupt data. No unit rotation encodes as four zero bytes.
                    if (norm2 == 0 || BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(28)) == 0)
                        throw new InvalidDataException($"Invalid .splat rotation at record {index + 1}.");
                    float inv = 1f / (float)Math.Sqrt(norm2);
                    var rotation = new Quaternion(x * inv, y * inv, z * inv, w * inv);
                    var rgb = new Vector3(row[24] / 255f, row[25] / 255f, row[26] / 255f);
                    add(center, rgb, row[27] / 255f, sigma, rotation);
                }
                size = Math.Min(buffer.Length / Stride, count - index) * Stride;
            }
            if (stream.Length != length) throw new InvalidDataException(".splat length changed while reading.");
            return count;
        }

        private static float Float(ReadOnlySpan<byte> bytes) =>
            BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(bytes));

        private static bool Finite(Vector3 v) =>
            float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);

        private static void CheckPrefix(ReadOnlySpan<byte> data, long length)
        {
            int p = data[0] == 0xef && data[1] == 0xbb && data[2] == 0xbf ? 3 : 0;
            if ((data[p] | 32) == 'p' && (data[p + 1] | 32) == 'l' && (data[p + 2] | 32) == 'y' &&
                data[p + 3] <= 32)
                throw new InvalidDataException("PLY header found. Use the PLY importer.");

            uint tag = BinaryPrimitives.ReadUInt32LittleEndian(data);
            if (tag == 0x04034b50 || tag == 0x06054b50 || tag == 0x08074b50 || tag == 0x02014b50)
                throw new InvalidDataException("ZIP archive found. Extract the .splat file first.");

            // GaussianSplats3D .ksplat has no fixed magic. Detect its sectioned header
            // and its older 1024-byte header with separate arrays and optional buckets.
            uint slots = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4));
            uint sections = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(8));
            uint capacity = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(12));
            uint used = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(16));
            uint mode = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(20));
            bool sectioned = tag == 0x100 && mode <= 2 && sections <= slots && used <= capacity;
            // A 32-splat file starting at the origin also looks like an empty 1024-byte header.
            bool legacy = slots > 0 && ((tag == 0 && length == 1024L + 44L * slots) ||
                          (tag == 0x01000000 && mode == 12 && length == 1024L + 24L * slots + 12L * capacity));
            bool named = (data[0] | 32) == 'k' && (data[1] | 32) == 's' && (data[2] | 32) == 'p' &&
                         (data[3] | 32) == 'l' && (data[4] | 32) == 'a' && (data[5] | 32) == 't';
            if (sectioned || legacy || named)
                throw new InvalidDataException("Unsupported .ksplat header. Export a headerless .splat file.");
        }
    }
}
