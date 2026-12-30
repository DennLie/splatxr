using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Threading;

namespace SplatXR
{
    /// <summary>Lossless, sequential storage for prepared Quest scenes and companions.</summary>
    public static class QuestSceneCompression
    {
        // SXRC v1, little endian. File header = magic, version (i32), original length (i64).
        // Each block = decoded bytes, stored bytes, record width, mode (four i32),
        // stored data, SHA-256 over these 16 header bytes and stored data. Even unused
        // DEFLATE padding is covered. The original file's own digest stays in the stream.
        // Only this bounded, length-aware stream can stand in for a seekable
        // file in the existing forward-only payload parsers.
        internal static bool AtStart(Stream stream) => stream != null && stream.CanRead &&
            (stream.CanSeek || stream is Reader) && stream.Position == 0;

        private const int Container = 0x43525853, Version = 1;
        private const int Scene = 0x51525853, Colors = 0x48525853, Views = 0x56525853;
        private const int Header = 16, Digest = 32, BlockSize = 1024 * 1024;
        private const int Stored = 0, Planes = 1, DeltaPlanes = 2;

        /// <summary>
        /// Read one exact, bounded file starting at the current position. Never seeks.
        /// Length and Position count original bytes. Consume the entire stream and use
        /// the normal scene reader for the original digest, parent ID and format checks.
        /// Unless leaveOpen is set, also closes the source on failure to open.
        /// </summary>
        public static Stream OpenRead(Stream source, long storedBytes, long maxUnpackedBytes,
            bool leaveOpen = false, CancellationToken cancellation = default)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            try
            {
                if (!source.CanRead) throw new ArgumentException("Expected a readable stream.", nameof(source));
                if (maxUnpackedBytes < 1) throw new ArgumentOutOfRangeException(nameof(maxUnpackedBytes));
                if (storedBytes < 4) throw new InvalidDataException("Truncated Quest file.");
                var header = new byte[Header];
                Fill(source, header, 0, 4, cancellation);
                int magic = Field(header, 0);
                if (Original(magic) && storedBytes <= maxUnpackedBytes)
                    return new Reader(source, leaveOpen, cancellation, storedBytes, storedBytes - 4, header);
                if (magic != Container || storedBytes < Header + Header + Digest + 1)
                    throw new InvalidDataException("Unexpected or oversized Quest file.");
                Fill(source, header, 4, Header - 4, cancellation);
                long length = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(8));
                if (Field(header, 4) != Version || length < 4 || length > maxUnpackedBytes)
                    throw new InvalidDataException("Unsupported SXRC version or invalid original length.");
                return new Reader(source, leaveOpen, cancellation, length, storedBytes - Header, null);
            }
            catch
            {
                if (!leaveOpen) source.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Write one original SXRQ, SXRH or SXRV from position zero. The source must
        /// report Length and Position. Neither stream is repositioned or closed.
        /// Publish the target only on success. A cancellation or invalid source may
        /// leave partial output, including when the final original digest is wrong.
        /// </summary>
        public static void Write(Stream source, Stream target, CancellationToken cancellation = default)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (target == null) throw new ArgumentNullException(nameof(target));
            if (!source.CanRead || source.Position != 0)
                throw new ArgumentException("Expected a readable Quest file at byte zero.", nameof(source));
            if (!target.CanWrite || ReferenceEquals(source, target))
                throw new ArgumentException("Expected a separate writable stream.", nameof(target));
            cancellation.ThrowIfCancellationRequested();
            long length = source.Length;
            if (length < 64) throw new InvalidDataException("Truncated Quest file.");
            int capacity = (int)Math.Min(length, BlockSize);
            var raw = new byte[capacity];
            Fill(source, raw, 0, 32, cancellation);
            var sections = Layout(raw, length);
            long expected = Digest;
            foreach (var section in sections) expected += section.bytes;
            if (expected != length) throw new InvalidDataException("Unexpected Quest file length.");

            var planes = new byte[capacity];
            Set(planes, 0, Container);
            Set(planes, 4, Version);
            BinaryPrimitives.WriteInt64LittleEndian(planes.AsSpan(8), length);
            target.Write(planes, 0, Header);
            using var payloadHash = SHA256.Create();
            using var blockHash = SHA256.Create();
            using var packed = new MemoryStream(capacity + 16384);
            int prefix = 32;
            foreach (var section in sections)
            {
                int width = section.width;
                int limit = BlockSize / width * width;
                long left = section.bytes;
                while (left != 0)
                {
                    int count = (int)Math.Min(left, limit);
                    Fill(source, raw, prefix, count - prefix, cancellation);
                    prefix = 0;
                    payloadHash.TransformBlock(raw, 0, count, raw, 0);
                    Emit(count, width, section.mode);
                    left -= count;
                }
            }
            payloadHash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            Fill(source, raw, 0, Digest, cancellation);
            if (!raw.AsSpan(0, Digest).SequenceEqual(payloadHash.Hash))
                throw new InvalidDataException("Invalid original Quest payload digest.");
            Emit(Digest, 1, Stored);

            void Emit(int count, int width, int mode)
            {
                cancellation.ThrowIfCancellationRequested();
                packed.SetLength(0);
                packed.Position = Header;
                if (mode != Stored)
                {
                    if (mode == DeltaPlanes) Delta(raw, count, false);
                    Shuffle(raw, planes, count, width, false);
                    using (var deflate = new DeflateStream(packed, CompressionLevel.Optimal, true))
                    {
                        for (int i = 0; i < count; i += 65536)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            deflate.Write(planes, i, Math.Min(count - i, 65536));
                        }
                    }
                    if (packed.Length - Header >= count)
                    {
                        if (mode == DeltaPlanes) Delta(raw, count, true);
                        mode = Stored;
                    }
                }
                int size = mode == Stored ? count : (int)packed.Length - Header;
                byte[] data = packed.GetBuffer();
                if (mode == Stored) Buffer.BlockCopy(raw, 0, data, Header, count);
                Set(data, 0, count);
                Set(data, 4, size);
                Set(data, 8, mode == Stored ? 1 : width);
                Set(data, 12, mode);
                byte[] hash = blockHash.ComputeHash(data, 0, Header + size);
                cancellation.ThrowIfCancellationRequested();
                target.Write(data, 0, Header + size);
                target.Write(hash, 0, Digest);
                cancellation.ThrowIfCancellationRequested();
            }
        }

        // Each section starts a new block. No record crosses a boundary. Higher
        // detail IDs in SXRV are ordered, while SXRQ source IDs form a permutation.
        private static (long bytes, int width, int mode)[] Layout(byte[] header, long length)
        {
            int magic = Field(header, 0);
            if (magic == Scene && Field(header, 4) == 0x00474b50 && Field(header, 8) == 1 &&
                Field(header, 12) > 0) // SXRQPKG\0
            {
                long originals = Field(header, 12), cells = (originals + 255) / 256;
                long records = originals + (originals + 3) / 4 + (originals + 15) / 16 + (originals + 63) / 64;
                if (Field(header, 16) != records || Field(header, 20) != 32 ||
                    Field(header, 24) != 256 || Field(header, 28) != 0)
                    throw new InvalidDataException("Invalid SXRQ record layout.");
                return new (long, int, int)[] {
                    (32, 1, Stored), (4 * originals, 4, Planes), (12 * cells, 12, Planes),
                    (32 * records, 32, Planes), (4 * records, 4, Planes), (16 * cells, 16, Planes)
                };
            }
            int version = Field(header, 4);
            long n = Field(header, 8), extra = Field(header, 12);
            if (magic == Colors && version == 1 && n > 0 && extra > 0 && extra <= 65536)
                return new (long, int, int)[] {
                    (128, 1, Stored), (16 * ((n + 1) / 2), 8, Planes), (48 * extra, 16, Planes)
                };
            if (magic == Views && (version == 1 || version == 2) && n > 0 &&
                extra > 0 && extra <= 32 && length % 4 == 0 &&
                length >= 80 + 72 * extra + Digest && length <= 80 + 68 * extra + 16 * 1024 * 1024 + Digest)
                return new (long, int, int)[] { (80, 1, Stored), (length - 80 - Digest, 4, DeltaPlanes) };
            throw new InvalidDataException("Expected a prepared SXRQ, SXRH or SXRV file.");
        }

        // Internal for the byte-layout compatibility tests. Incoming blocks
        // have already passed the container width and bounds checks.
        internal static void Shuffle(byte[] records, byte[] planes, int count, int width, bool decode)
        {
            if (decode && BitConverter.IsLittleEndian)
            {
                if (IntPtr.Size == 8 && (width == 8 || width == 16 || width == 32) &&
                    count % (8 * width) == 0)
                {
                    DecodeOctets(records, planes, count, width);
                    return;
                }
                if ((width == 4 || width == 12) && count % (4 * width) == 0)
                {
                    DecodeQuads(records, planes, count, width);
                    return;
                }
            }

            int i = 0;
            for (int lane = 0; lane < width; ++lane)
            {
                if (decode)
                    for (int j = lane; j < count; j += width) records[j] = planes[i++];
                else
                    for (int j = lane; j < count; j += width) planes[i++] = records[j];
            }
        }

        // Each group of eight adjacent records contributes one word to
        // each of eight byte planes. Transpose the tile in registers, then
        // place each result at its full record stride. No extra arrays.
        private static void DecodeOctets(byte[] records, byte[] planes, int count, int width)
        {
            var source = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(planes.AsSpan(0, count));
            var target = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(records.AsSpan(0, count));
            int rows = count / width, stride = rows / 8, step = width / 8;
            for (int lane = 0; lane < step; ++lane)
            {
                int src = lane * rows;
                for (int dst = lane; dst < target.Length; dst += width, ++src)
                {
                    ulong v0 = source[src], v1 = source[src + stride];
                    ulong v2 = source[src + 2 * stride], v3 = source[src + 3 * stride];
                    ulong v4 = source[src + 4 * stride], v5 = source[src + 5 * stride];
                    ulong v6 = source[src + 6 * stride], v7 = source[src + 7 * stride];

                    // Transpose this 8x8 byte tile by interleaving bytes,
                    // then adjacent pairs, then groups of four.
                    const ulong bytes = 0x00ff00ff00ff00ffUL, pairs = 0x0000ffff0000ffffUL;
                    ulong t = ((v0 >> 8) ^ v1) & bytes;
                    v0 ^= t << 8; v1 ^= t;
                    t = ((v2 >> 8) ^ v3) & bytes;
                    v2 ^= t << 8; v3 ^= t;
                    t = ((v4 >> 8) ^ v5) & bytes;
                    v4 ^= t << 8; v5 ^= t;
                    t = ((v6 >> 8) ^ v7) & bytes;
                    v6 ^= t << 8; v7 ^= t;

                    t = ((v0 >> 16) ^ v2) & pairs;
                    v0 ^= t << 16; v2 ^= t;
                    t = ((v1 >> 16) ^ v3) & pairs;
                    v1 ^= t << 16; v3 ^= t;
                    t = ((v4 >> 16) ^ v6) & pairs;
                    v4 ^= t << 16; v6 ^= t;
                    t = ((v5 >> 16) ^ v7) & pairs;
                    v5 ^= t << 16; v7 ^= t;

                    t = ((v0 >> 32) ^ v4) & 0xffffffffUL;
                    v0 ^= t << 32; v4 ^= t;
                    t = ((v1 >> 32) ^ v5) & 0xffffffffUL;
                    v1 ^= t << 32; v5 ^= t;
                    t = ((v2 >> 32) ^ v6) & 0xffffffffUL;
                    v2 ^= t << 32; v6 ^= t;
                    t = ((v3 >> 32) ^ v7) & 0xffffffffUL;
                    v3 ^= t << 32; v7 ^= t;

                    target[dst] = v0;
                    target[dst + step] = v1;
                    target[dst + 2 * step] = v2;
                    target[dst + 3 * step] = v3;
                    target[dst + 4 * step] = v4;
                    target[dst + 5 * step] = v5;
                    target[dst + 6 * step] = v6;
                    target[dst + 7 * step] = v7;
                }
            }
        }

        // The ID, radius and priority sections have narrower records.
        private static void DecodeQuads(byte[] records, byte[] planes, int count, int width)
        {
            var source = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(planes.AsSpan(0, count));
            var target = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(records.AsSpan(0, count));
            int rows = count / width, stride = rows / 4, step = width / 4;
            for (int lane = 0; lane < step; ++lane)
            {
                int src = lane * rows;
                for (int dst = lane; dst < target.Length; dst += width, ++src)
                {
                    uint v0 = source[src], v1 = source[src + stride];
                    uint v2 = source[src + 2 * stride], v3 = source[src + 3 * stride];
                    uint t = ((v0 >> 8) ^ v1) & 0x00ff00ffu;
                    v0 ^= t << 8; v1 ^= t;
                    t = ((v2 >> 8) ^ v3) & 0x00ff00ffu;
                    v2 ^= t << 8; v3 ^= t;
                    t = ((v0 >> 16) ^ v2) & 0xffffu;
                    v0 ^= t << 16; v2 ^= t;
                    t = ((v1 >> 16) ^ v3) & 0xffffu;
                    v1 ^= t << 16; v3 ^= t;
                    target[dst] = v0;
                    target[dst + step] = v1;
                    target[dst + 2 * step] = v2;
                    target[dst + 3 * step] = v3;
                }
            }
        }

        private static void Delta(byte[] data, int count, bool decode)
        {
            int previous = 0;
            for (int i = 0; i < count; i += 4)
            {
                int word = Field(data, i);
                int value = unchecked(decode ? previous + word : word - previous);
                Set(data, i, value);
                previous = decode ? value : word;
            }
        }

        private static bool Original(int magic) => magic == Scene || magic == Colors || magic == Views;
        private static int Field(byte[] bytes, int offset) =>
            BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset));
        private static void Set(byte[] bytes, int offset, int value) =>
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);

        private static void Fill(Stream stream, byte[] data, int offset, int count, CancellationToken token)
        {
            while (count > 0)
            {
                token.ThrowIfCancellationRequested();
                int read = stream.Read(data, offset, Math.Min(count, 65536));
                if (read == 0) throw new EndOfStreamException("Truncated Quest data.");
                offset += read;
                count -= read;
            }
            token.ThrowIfCancellationRequested();
        }

        // DEFLATE readers can buffer unused input or treat early EOF as success.
        // Supply the last byte separately. An end marker must consume it without
        // ever asking the source for another byte.
        private sealed class BlockInput : MemoryStream
        {
            private bool pastEnd;
            internal BlockInput(byte[] data, int size) : base(data, Header, size, false) { }
            internal bool Complete => Position == Length && !pastEnd;

            private int Limit(int count)
            {
                int left = (int)(Length - Position);
                if (count != 0 && left == 0) pastEnd = true;
                return left > 1 ? Math.Min(count, left - 1) : count;
            }

            public override int Read(byte[] buffer, int offset, int count) =>
                base.Read(buffer, offset, Limit(count));
            public override int Read(Span<byte> buffer) =>
                base.Read(buffer.Slice(0, Limit(buffer.Length)));
        }

        private sealed class Reader : Stream
        {
            private readonly Stream source;
            private readonly bool leaveOpen;
            private readonly CancellationToken token;
            private readonly long length;
            private readonly byte[] data, planes;
            private readonly SHA256 hash;
            private long position, remaining, blocksLeft;
            private int start, buffered;
            private bool disposed, failed;

            internal Reader(Stream source, bool leaveOpen, CancellationToken token, long length,
                long remaining, byte[] prefix)
            {
                this.source = source;
                this.leaveOpen = leaveOpen;
                this.token = token;
                this.length = length;
                this.remaining = remaining;
                if (prefix != null)
                {
                    data = prefix;
                    buffered = 4;
                    return;
                }
                // At most seven sections, each with at most one short final block.
                blocksLeft = 7 + length / (BlockSize - 31);
                if (remaining - length > blocksLeft * (Header + Digest))
                    throw new InvalidDataException("Excessive SXRC storage length.");
                int capacity = (int)Math.Min(length, BlockSize);
                data = new byte[capacity + Header + Digest];
                planes = new byte[capacity];
                hash = SHA256.Create();
            }

            public override bool CanRead => !disposed;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length { get { CheckOpen(); return length; } }
            public override long Position
            {
                get { CheckOpen(); return position; }
                set => throw new NotSupportedException();
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                CheckOpen();
                if (buffer == null) throw new ArgumentNullException(nameof(buffer));
                if (offset < 0 || count < 0 || offset > buffer.Length - count)
                    throw new ArgumentOutOfRangeException();
                token.ThrowIfCancellationRequested();
                if (count == 0 || position == length) return 0;
                if (failed) throw new InvalidDataException("Cannot resume a failed Quest stream.");
                failed = true;
                int read;
                if (buffered == 0 && planes == null)
                {
                    read = source.Read(buffer, offset, (int)Math.Min(count, remaining));
                    if (read == 0) throw new EndOfStreamException("Truncated Quest file.");
                    remaining -= read;
                }
                else
                {
                    if (buffered == 0) LoadBlock();
                    read = Math.Min(buffered, count);
                    Buffer.BlockCopy(data, start, buffer, offset, read);
                    start += read;
                    buffered -= read;
                }
                token.ThrowIfCancellationRequested();
                position += read;
                failed = false;
                return read;
            }

            private void LoadBlock()
            {
                if (remaining < Header + 1 + Digest || blocksLeft-- == 0)
                    throw new InvalidDataException("Missing or excessive SXRC blocks.");
                Fill(source, data, 0, Header, token);
                int count = Field(data, 0), size = Field(data, 4);
                int width = Field(data, 8), mode = Field(data, 12);
                bool layout = mode == Stored ? width == 1 && size == count :
                    size < count && (mode == DeltaPlanes ? width == 4 :
                    mode == Planes && (width == 4 || width == 8 || width == 12 || width == 16 || width == 32));
                if (!layout || count <= 0 || count > BlockSize || count > length - position ||
                    count % width != 0 || size <= 0 || size > remaining - Header - Digest)
                    throw new InvalidDataException("Invalid SXRC block layout.");
                remaining -= Header + size + Digest;
                if ((count == length - position) != (remaining == 0))
                    throw new InvalidDataException("Incorrect SXRC file length.");
                Fill(source, data, Header, size + Digest, token);
                if (!data.AsSpan(Header + size, Digest).SequenceEqual(hash.ComputeHash(data, 0, Header + size)))
                    throw new InvalidDataException("Damaged SXRC block.");
                if (mode == Stored) start = Header;
                else
                {
                    // Reuse the encoded input buffer for the decoded records.
                    using (var bytes = new BlockInput(data, size))
                    using (var deflate = new DeflateStream(bytes, CompressionMode.Decompress, true))
                    {
                        Fill(deflate, planes, 0, count, token);
                        if (deflate.ReadByte() != -1 || !bytes.Complete)
                            throw new InvalidDataException("Incorrect DEFLATE block length.");
                    }
                    Shuffle(data, planes, count, width, true);
                    if (mode == DeltaPlanes) Delta(data, count, true);
                    start = 0;
                }
                if (position == 0 && (count < 4 || !Original(Field(data, start))))
                    throw new InvalidDataException("Unexpected SXRC payload.");
                buffered = count;
            }

            private void CheckOpen()
            {
                if (disposed) throw new ObjectDisposedException(nameof(Reader));
            }

            public override void Flush() => CheckOpen();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing && !disposed)
                {
                    disposed = true;
                    hash?.Dispose();
                    if (!leaveOpen) source.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
