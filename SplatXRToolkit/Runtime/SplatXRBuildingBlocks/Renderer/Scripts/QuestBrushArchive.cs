using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

namespace SplatXR
{
    /// <summary>
    /// Two 16-byte GPU rows in the reflected local space of the prepared scene.
    /// Byte lanes in each packed word run from least to most significant.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public readonly struct QuestBrushAnchor
    {
        public const int Stride = 32;
        public readonly float X, Y, Z, Size;
        /// <summary>sRGB pigment and opacity, four UNorm8 components.</summary>
        public readonly uint Pigment;
        /// <summary>Smoothed sRGB and detail level encoded as 0, 128 or 255.</summary>
        public readonly uint Ground;
        /// <summary>Encoded tangent (2 * RGB / 255 - 1) and surface shade.</summary>
        public readonly uint Tangent;
        /// <summary>Four UNorm8 random values. Every 32-bit pattern is valid.</summary>
        public readonly uint Seed;
    }

    /// <summary>Independent little-endian SXRB v1 brush companions for prepared SXRQ scenes.</summary>
    public static class QuestBrushArchive
    {
        public const int MaxAnchors = 300000;
        private const int Magic = 0x42525853, Version = 1, Header = 80, Block = 8192;
        private const int Stride = QuestBrushAnchor.Stride;
        public const int MaxStoredBytes = Header + MaxAnchors * Stride + 4 * ((MaxAnchors + Block - 1) / Block);

        /// <summary>
        /// Read one exact member from the current stream position. No seeking, no
        /// read past storedBytes, and no ownership of the stream. Supply the active
        /// SXRQ content ID, the trusted SHA-256 of the original 32-byte rows and
        /// the trusted SHA-256 of this entire SXRB file, as hexadecimal strings.
        /// All verification completes before the resulting array is returned.
        /// </summary>
        public static QuestBrushAnchor[] Read(Stream source, long storedBytes, string sceneId,
            string payloadSha256, string archiveSha256, int maxAnchors = MaxAnchors,
            CancellationToken cancellation = default)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (!source.CanRead) throw new ArgumentException("Expected a readable stream.", nameof(source));
            if (maxAnchors < 1 || maxAnchors > MaxAnchors) throw new ArgumentOutOfRangeException(nameof(maxAnchors));
            cancellation.ThrowIfCancellationRequested();
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Little-endian data required.");
            if (storedBytes < Header + 5 || storedBytes > MaxStoredBytes ||
                storedBytes > Header + maxAnchors * Stride + 4 * ((maxAnchors + Block - 1) / Block))
                throw new InvalidDataException("Invalid brush archive length.");

            var scene = ParsePin(sceneId, nameof(sceneId));
            var payload = ParsePin(payloadSha256, nameof(payloadSha256));
            var archive = ParsePin(archiveSha256, nameof(archiveSha256));
            using var storedHash = SHA256.Create();
            using var rawHash = SHA256.Create();
            var header = new byte[Header];
            Fill(source, header, Header, cancellation);
            storedHash.TransformBlock(header, 0, Header, header, 0);
            int count = Int(header, 8);
            if (Int(header, 0) != Magic || Int(header, 4) != Version || count < 1 ||
                count > maxAnchors || Int(header, 12) != Stride)
                throw new InvalidDataException("Unsupported SXRB layout or anchor count.");
            if (!header.AsSpan(16, 32).SequenceEqual(scene) || !header.AsSpan(48, 32).SequenceEqual(payload))
                throw new InvalidDataException("Brush data belongs to a different scene or payload.");
            int blocks = (count + Block - 1) / Block;
            int remaining = (int)storedBytes - Header;
            if (remaining < blocks * 5 || remaining > count * Stride + blocks * 4)
                throw new InvalidDataException("Unexpected SXRB block storage.");

            int capacity = Math.Min(Block, count) * Stride;
            var data = new byte[capacity];
            byte[] planes = null;
            var result = new QuestBrushAnchor[count];
            uint previous = 0;
            for (int first = 0; first < count; first += Block)
            {
                int n = Math.Min(Block, count - first);
                int bytes = n * Stride;
                if (remaining < 5) throw new InvalidDataException("Missing brush block.");
                Fill(source, header, 4, cancellation);
                storedHash.TransformBlock(header, 0, 4, header, 0);
                int stored = Int(header, 0);
                remaining -= 4;
                if (stored < 1 || stored > bytes || stored > remaining)
                    throw new InvalidDataException("Invalid brush block length.");
                remaining -= stored;
                int left = count - first - n;
                --blocks;
                if (remaining < blocks * 5 || remaining > left * Stride + blocks * 4)
                    throw new InvalidDataException("Invalid brush block boundary.");
                Fill(source, data, stored, cancellation);
                storedHash.TransformBlock(data, 0, stored, data, 0);
                if (stored < bytes)
                {
                    planes ??= new byte[capacity];
                    using (var block = new BlockInput(data, stored))
                    using (var inflate = new DeflateStream(block, CompressionMode.Decompress, true))
                    {
                        Fill(inflate, planes, bytes, cancellation);
                        if (inflate.ReadByte() != -1 || !block.Complete)
                            throw new InvalidDataException("Invalid brush DEFLATE boundary.");
                    }
                    Restore(data, planes, bytes);
                }
                rawHash.TransformBlock(data, 0, bytes, data, 0);
                var span = result.AsSpan(first, n);
                data.AsSpan(0, bytes).CopyTo(MemoryMarshal.AsBytes(span));
                Validate(span, ref previous, cancellation);
            }
            storedHash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            rawHash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            if (!archive.AsSpan().SequenceEqual(storedHash.Hash) || !payload.AsSpan().SequenceEqual(rawHash.Hash))
                throw new InvalidDataException("Brush archive or restored payload digest mismatch.");
            cancellation.ThrowIfCancellationRequested();
            return result;
        }

        private static void Restore(byte[] data, byte[] planes, int bytes)
        {
            int p = 0;
            for (int lane = 0; lane < Stride; ++lane)
                for (int i = lane; i < bytes; i += Stride) data[i] = planes[p++];
            var words = MemoryMarshal.Cast<byte, uint>(data.AsSpan(0, bytes));
            for (int j = 0; j < bytes; j += Stride)
            {
                // Reset the predictor at every block. The XOR is over the
                // original binary32 bit patterns, including signed zeros.
                int k = j >> 2;
                if (j != 0)
                {
                    words[k] ^= words[k - 8];
                    words[k + 1] ^= words[k - 7];
                    words[k + 2] ^= words[k - 6];
                    words[k + 3] ^= words[k - 5];
                }
                unchecked
                {
                    data[j + 16] += data[j + 17];
                    data[j + 18] += data[j + 17];
                    data[j + 20] += data[j + 16];
                    data[j + 21] += data[j + 17];
                    data[j + 22] += data[j + 18];
                }
            }
        }

        private static void Validate(ReadOnlySpan<QuestBrushAnchor> anchors, ref uint previous,
            CancellationToken cancellation)
        {
            for (int i = 0; i < anchors.Length; ++i)
            {
                if ((i & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                ref readonly var mark = ref anchors[i];
                if (!float.IsFinite(mark.X * mark.X + mark.Y * mark.Y + mark.Z * mark.Z) ||
                    !(mark.Size > 0) || !float.IsFinite(mark.Size * mark.Size))
                    throw new InvalidDataException("Invalid brush position or size.");
                uint level = mark.Ground >> 24;
                if ((level != 0 && level != 128 && level != 255) || level < previous)
                    throw new InvalidDataException("Invalid brush detail level.");
                previous = level;

                // A unit vector must intersect the decoded UNorm8 rounding
                // cell. In units of 1/255 the component error is at most 1.
                // Seed is four bytes, not a float or a unique identifier.
                uint t = mark.Tangent;
                int x = Math.Abs(2 * (int)(t & 255) - 255);
                int y = Math.Abs(2 * (int)((t >> 8) & 255) - 255);
                int z = Math.Abs(2 * (int)((t >> 16) & 255) - 255);
                int center = x * x + y * y + z * z + 3;
                int radius = 2 * (x + y + z);
                if (Math.Abs(center - 255 * 255) > radius)
                    throw new InvalidDataException("Brush tangent is inconsistent with a unit direction.");
            }
        }

        private static int Int(byte[] b, int i) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(i));

        private static void Fill(Stream stream, byte[] data, int length, CancellationToken token)
        {
            for (int i = 0; i < length;)
            {
                token.ThrowIfCancellationRequested();
                int request = Math.Min(length - i, 65536);
                int n = stream.Read(data, i, request);
                if (n <= 0 || n > request) throw new EndOfStreamException("Truncated brush data.");
                i += n;
            }
            token.ThrowIfCancellationRequested();
        }

        private static byte[] ParsePin(string text, string name)
        {
            int Digit(char c) => c >= '0' && c <= '9' ? c - '0' :
                c >= 'a' && c <= 'f' ? c - 'a' + 10 :
                c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
            if (text == null || text.Length != 64) throw new ArgumentException("Expected SHA-256 hex.", name);
            var result = new byte[32];
            for (int i = 0; i < result.Length; ++i)
            {
                int a = Digit(text[2 * i]), b = Digit(text[2 * i + 1]);
                if ((a | b) < 0) throw new ArgumentException("Expected SHA-256 hex.", name);
                result[i] = (byte)(a * 16 + b);
            }
            return result;
        }

        // A DEFLATE reader can buffer unused input and return zero on a
        // truncated stream. Hold back the final byte and track reads past it.
        private sealed class BlockInput : MemoryStream
        {
            private bool pastEnd;
            internal BlockInput(byte[] data, int size) : base(data, 0, size, false) { }
            internal bool Complete => Position == Length && !pastEnd;
            private int Limit(int request)
            {
                int left = (int)(Length - Position);
                if (request != 0 && left == 0) pastEnd = true;
                return left > 1 ? Math.Min(request, left - 1) : request;
            }
            public override int Read(byte[] data, int offset, int count) =>
                base.Read(data, offset, Limit(count));
            public override int Read(Span<byte> data) =>
                base.Read(data.Slice(0, Limit(data.Length)));
        }
    }
}
