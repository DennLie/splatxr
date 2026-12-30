using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using UnityEngine;

namespace SplatXR
{
    // One data-only file. No executable content, Unity object graph or scene-specific
    // renderer settings. GPU records are already reflected and in spatial order.
    internal sealed class QuestScenePackage
    {
        private const string Magic = "SXRQPKG\0";
        private const int Version = 1, CellSize = 256, HashSize = 32, HeaderSize = 32;
        // Three packed pages at the Quest 3's 128 MiB storage-buffer range.
        internal const int MaxRecords = 3 * 4194304;
        // Exactly one source. A feed belongs to a private, unbound upload until
        // this package and its required sidecars have passed validation.
        internal readonly QuestPackedSplatData[] Records;
        internal readonly QuestPackedFeed Feed;
        internal readonly Vector3[] Centers;
        internal readonly int[] SourceIds;
        internal readonly QuestSplatSelection Selection;
        internal int OriginalCount => SourceIds.Length;
        // SHA-256 of the existing v1 payload, excluding the trailer itself.
        internal string ContentId { get; }

        private QuestScenePackage(QuestPackedSplatData[] records, int[] ids, Vector3[] centers,
            QuestSplatSelection selection, string contentId, QuestPackedFeed feed)
        {
            ContentId = contentId;
            Records = records;
            Feed = feed;
            Centers = centers;
            SourceIds = ids;
            Selection = selection;
        }

        private static int Groups(int n, int size) => (n - 1) / size + 1;

        internal static int RecordCount(int n)
        {
            if (n <= 0 || n > MaxRecords ||
                n + Groups(n, 4) + Groups(n, 16) + Groups(n, 64) > MaxRecords)
                throw new InvalidDataException($"Cannot prepare {n:N0} originals. A Quest scene must fit " +
                    $"within {MaxRecords:N0} packed records including all three LoD levels. Split large scenes before baking.");
            return n + Groups(n, 4) + Groups(n, 16) + Groups(n, 64);
        }

        // Header, source permutation, three priorities per cell, GPU records,
        // support radii, four raster weights per cell and a SHA-256 trailer.
        internal static long ByteLength(int n) =>
            HeaderSize + 4L * n + 28L * Groups(n, CellSize) + 36L * RecordCount(n) + HashSize;

        private static QuestLodCell[] Cells(int n)
        {
            var cells = new QuestLodCell[Groups(n, CellSize)];
            int proxy = 0;
            for (int i = 0; i < cells.Length; i++)
            {
                int start = i * CellSize;
                var cell = new QuestLodCell(start, Math.Min(CellSize, n - start), proxy);
                cells[i] = cell;
                proxy += cell.Size(1) + cell.Size(2) + cell.Size(3);
            }
            return cells;
        }

        private static byte[] Header(int n)
        {
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Little-endian data required.");
            var b = new byte[HeaderSize];
            for (int i = 0; i < Magic.Length; i++) b[i] = (byte)Magic[i];
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(8), Version);
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(12), n);
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(16), RecordCount(n));
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(20), QuestPackedSplatData.Stride);
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(24), CellSize);
            return b;
        }

        private static bool FinitePair(uint pair) =>
            (pair & 0x7c00u) != 0x7c00u && (pair & 0x7c000000u) != 0x7c000000u;

        private static bool ValidRadius(Vector3 p, float radius) =>
            radius >= 0f && float.IsFinite(p.sqrMagnitude + radius * radius);

        private static void CheckRecord(in QuestPackedSplatData record, float radius, int i)
        {
            if (!ValidRadius(record.Center, radius) ||
                !FinitePair(record.RedGreen) || !FinitePair(record.BlueOpacity) ||
                (record.BlueOpacity >> 16) > 0x3c00u || !FinitePair(record.L00L10) ||
                !FinitePair(record.L11L20) || !FinitePair(record.L22L21))
                throw new InvalidDataException($"Invalid packed record {i}.");
        }

        private static void CheckWeights(Vector4[] weights)
        {
            for (int i = 0; i < weights.Length; ++i)
                for (int k = 0; k < 4; ++k)
                    if (!(weights[i][k] >= 0f && float.IsFinite(weights[i][k])))
                        throw new InvalidDataException($"Invalid raster weight in cell {i}.");
        }

        internal static string Write(Stream destination, QuestSplatData[] originals, QuestLodTree tree,
            float[] detail, Action<string, float> progress = null)
        {
            if (!destination.CanWrite || !destination.CanSeek || destination.Position != 0 || destination.Length != 0)
                throw new ArgumentException("Expected a new seekable output stream.", nameof(destination));
            int n = originals.Length, total = RecordCount(n);
            if (!tree.IsValid(n) || !MemoryMarshal.AsBytes(tree.Cells.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(Cells(n).AsSpan())) ||
                !QuestLodAsset.ValidDetail(tree.Cells, detail))
                throw new InvalidDataException("Mismatched Quest LoD data.");

            using var io = new Transfer(destination, true, default);
            io.Move(Header(n));
            io.Move(MemoryMarshal.AsBytes(tree.OriginalIds.AsSpan()));
            io.Move(MemoryMarshal.AsBytes(detail.AsSpan()));
            var weights = new QuestSplatRenderer.CellWeights(tree.Cells);
            var radii = new float[total];
            var chunk = new QuestPackedSplatData[Math.Min(16384, total)];
            var proxies = tree.Proxies;
            for (int start = 0; start < total; start += chunk.Length)
            {
                int count = Math.Min(chunk.Length, total - start);
                for (int j = 0; j < count; ++j)
                {
                    int i = start + j;
                    var record = i < n ? originals[tree.OriginalIds[i]] : proxies[i - n];
                    chunk[j] = new QuestPackedSplatData(record);
                    radii[i] = record.Radius * 1.001f;
                    CheckRecord(chunk[j], radii[i], i);
                    weights.Add(QuestLodPlanner.Weight(record));
                }
                io.Move(MemoryMarshal.AsBytes(chunk.AsSpan(0, count)));
                progress?.Invoke("Packing GPU data", .7f + .25f * (start + count) / total);
            }
            CheckWeights(weights.Values);
            io.Move(MemoryMarshal.AsBytes(radii.AsSpan()));
            io.Move(MemoryMarshal.AsBytes(weights.Values.AsSpan()));
            var contentId = io.Finish();
            if (destination.Position != ByteLength(n)) throw new IOException("Incomplete Quest scene.");
            return contentId;
        }

#if UNITY_EDITOR
        // Only the three refinement priorities of each complete cell can change.
        internal string CopyWithLiveDetail(Stream source, Stream destination, ReadOnlySpan<float> factors,
            CancellationToken token, out int changed)
        {
            if (factors.Length != Groups(OriginalCount, CellSize))
                throw new ArgumentException("Expected a priority multiplier per cell.", nameof(factors));
            return CopyCalibrated(source, destination, default, factors, token, out changed);
        }

        static int ScalePriorities(Span<float> detail, ReadOnlySpan<float> factors, int originals)
        {
            int changed = 0;
            for (int i = 0; i < factors.Length; ++i)
            {
                float scale = factors[i];
                if (scale == 1f) continue;
                if (!(scale > 0 && scale < 1) || i >= originals / CellSize)
                    throw new InvalidDataException("Invalid visibility multiplier or shortened cell.");
                int j = 3 * i;
                float a = Math.Max(.5f, detail[j] * scale);
                // Keep the existing monotonicity and contrast bounds even after rounding.
                float ceiling = 5.000001f * a;
                float b = Math.Min(ceiling, Math.Max(.5f, detail[j + 1] * scale));
                float c = Math.Min(ceiling, Math.Max(.5f, detail[j + 2] * scale));
                if (a == detail[j] && b == detail[j + 1] && c == detail[j + 2]) continue;
                detail[j] = a;
                detail[j + 1] = b;
                detail[j + 2] = c;
                ++changed;
            }
            return changed;
        }

        // Colors never enter the spatial bounds, cell priorities, opacity or raster weights.
        // Stream the verified v1 source into a new package and replace only proxy RGB.
        internal string CopyWithProxyColors(Stream source, Stream destination, ReadOnlySpan<ushort> colors,
            CancellationToken token)
        {
            if (colors.Length != 3 * (Records.Length - OriginalCount))
                throw new ArgumentException("Expected one RGB value per proxy.", nameof(colors));
            return CopyCalibrated(source, destination, colors, default, token, out _);
        }

        private string CopyCalibrated(Stream source, Stream destination, ReadOnlySpan<ushort> colors,
            ReadOnlySpan<float> factors, CancellationToken token, out int changed)
        {
            int n = OriginalCount, count = Records.Length - n;
            if (source == destination || !source.CanRead || !source.CanSeek || source.Length != ByteLength(n) ||
                !destination.CanWrite || !destination.CanSeek || destination.Length != 0 || destination.Position != 0)
                throw new ArgumentException("Expected a matching scene and empty output.");
            source.Position = 0;
            using var input = new Transfer(source, false, token);
            using var output = new Transfer(destination, true, token);
            var buffer = new byte[256 * 1024];
            void Copy(int length)
            {
                while (length > 0)
                {
                    int take = Math.Min(buffer.Length, length);
                    var bytes = buffer.AsSpan(0, take);
                    input.Move(bytes);
                    output.Move(bytes);
                    length -= take;
                }
            }

            int cells = Groups(n, CellSize);
            Copy(HeaderSize + 4 * n);
            changed = 0;
            if (factors.IsEmpty)
                Copy(12 * cells);
            else
            {
                var detail = new float[3 * cells];
                var values = MemoryMarshal.AsBytes(detail.AsSpan());
                input.Move(values);
                changed = ScalePriorities(detail, factors, n);
                output.Move(values);
            }
            if (colors.IsEmpty) Copy(32 * Records.Length);
            else Copy(32 * n);
            for (int first = 0; !colors.IsEmpty && first < count;)
            {
                int take = Math.Min(count - first, buffer.Length / 32);
                var bytes = buffer.AsSpan(0, 32 * take);
                input.Move(bytes);
                var half = MemoryMarshal.Cast<byte, ushort>(bytes);
                for (int i = 0; i < take; ++i)
                {
                    for (int j = 0; j < 3; ++j)
                    {
                        ushort code = colors[3 * (first + i) + j];
                        if ((code & 0x7c00) == 0x7c00)
                            throw new InvalidDataException("A proxy color is not finite.");
                        half[16 * i + 6 + j] = code;
                    }
                }
                output.Move(bytes);
                first += take;
            }
            Copy(4 * Records.Length + 16 * cells);
            if (input.Finish() != ContentId)
                throw new InvalidDataException("The selected source changed during calibration.");
            var id = output.Finish();
            if (destination.Position != source.Length) throw new IOException("Incomplete calibrated package.");
            return id;
        }
#endif

        // This method may run on a worker. It never uses a material, camera or GPU handle.
        internal static QuestScenePackage Read(Stream input, CancellationToken token = default,
            int recordLimit = MaxRecords, string expectedId = null, QuestPackedFeed feed = null,
            QuestSceneStart.Samples startSamples = null)
        {
            if (!QuestSceneCompression.AtStart(input))
                throw new ArgumentException("Expected an input stream with known length at byte zero.", nameof(input));
            token.ThrowIfCancellationRequested();
            using var io = new Transfer(input, false, token);
            var header = new byte[HeaderSize];
            io.Move(header);
            for (int i = 0; i < Magic.Length; i++)
                if (header[i] != Magic[i]) throw new InvalidDataException("Expected a SplatXR Quest scene (.sxrq).");
            int n = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12));
            int total = RecordCount(n);
            if (!header.AsSpan().SequenceEqual(Header(n)) || input.Length != ByteLength(n))
                throw new InvalidDataException("Unsupported or incomplete Quest scene. Export it again.");
            if (total > recordLimit)
                throw new InvalidDataException($"Scene requires {total:N0} records, device limit is {recordLimit:N0}.");

            var cells = Cells(n);
            var ids = new int[n];
            io.Move(MemoryMarshal.AsBytes(ids.AsSpan()));
            // A framed start reuses this single bit per record after validating
            // the permutation, including the three levels of replacement splats.
            var seen = new uint[Groups(startSamples == null ? n : total, 32)];
            for (int i = 0; i < n; ++i)
            {
                int id = ids[i];
                uint bit = 1u << (id & 31);
                if ((uint)id >= n || (seen[id >> 5] & bit) != 0)
                    throw new InvalidDataException($"Invalid or repeated original ID at slot {i}.");
                seen[id >> 5] |= bit;
            }
            var detail = new float[3 * cells.Length];
            io.Move(MemoryMarshal.AsBytes(detail.AsSpan()));
            if (!QuestLodAsset.ValidDetail(cells, detail))
                throw new InvalidDataException("Invalid Quest LoD priorities.");
            var records = feed == null ? new QuestPackedSplatData[total] : null;
            var centers = new Vector3[total];
            var proxyOpacity = new byte[(total - n + 3) / 4];
            startSamples?.Begin(n, seen);
            feed?.Start(total);
            for (int start = 0; start < total; start += QuestPackedFeed.Block)
            {
                int count = Math.Min(QuestPackedFeed.Block, total - start);
                var part = feed == null ? records.AsSpan(start, count) : feed.Rent(token).AsSpan(0, count);
                io.Move(MemoryMarshal.AsBytes(part));
                for (int j = 0; j < count; ++j)
                {
                    int i = start + j;
                    // Radii follow the packed array in v1. Validate their
                    // combined range against the retained centers below.
                    CheckRecord(part[j], 0f, i);
                    centers[i] = part[j].Center;
                    if (i >= n)
                        QuestLodBlend.SetClass(proxyOpacity, i - n, QuestLodBlend.AlphaClass(part[j].BlueOpacity));
                    startSamples?.Observe(i, part[j].BlueOpacity);
                }
                feed?.Publish();
            }
            var radii = new float[total];
            io.Move(MemoryMarshal.AsBytes(radii.AsSpan()));
            var weights = new Vector4[cells.Length];
            io.Move(MemoryMarshal.AsBytes(weights.AsSpan()));
            var contentId = io.Finish(expectedId);
            CheckWeights(weights);
            for (int i = 0; i < total; ++i)
            {
                if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
                if (!ValidRadius(centers[i], radii[i]))
                    throw new InvalidDataException($"Invalid packed record {i}.");
            }
            var selection = new QuestSplatSelection(centers, radii, n, cells, weights, detail, true, proxyOpacity);
            while (!selection.BuildBounds(32)) token.ThrowIfCancellationRequested();
            token.ThrowIfCancellationRequested();
            return new QuestScenePackage(records, ids, centers, selection, contentId, feed);
        }

        internal static bool ValidId(string id)
        {
            if (id == null || id.Length != 64) return false;
            foreach (char c in id)
                if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')) return false;
            return true;
        }

        // The trailer and an optional ID from the build are independent checks
        // of the same payload. Never trust a trailer without reading its payload.
        internal static string VerifiedId(byte[] digest, string expectedId)
        {
            string id = BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant();
            if (expectedId != null && id != expectedId)
                throw new InvalidDataException("Unexpected SplatXR payload. Check the selected file version.");
            return id;
        }

        // A bounded scratch buffer keeps both the digest and the stream independent
        // of the file size. Never materialize the complete file as a second byte[].
        internal sealed class Transfer : IDisposable
        {
            private readonly Stream stream;
            private readonly bool writing;
            private readonly CancellationToken token;
            private readonly HashAlgorithm hash = SHA256.Create();
            private readonly byte[] scratch = new byte[256 * 1024];

            public Transfer(Stream stream, bool writing, CancellationToken token)
            {
                this.stream = stream;
                this.writing = writing;
                this.token = token;
            }

            private void Fill(int n)
            {
                int offset = 0;
                while (offset < n)
                {
                    token.ThrowIfCancellationRequested();
                    int read = stream.Read(scratch, offset, n - offset);
                    if (read == 0) throw new EndOfStreamException("Truncated Quest scene.");
                    offset += read;
                }
            }

            public void Move(Span<byte> bytes)
            {
                while (!bytes.IsEmpty)
                {
                    token.ThrowIfCancellationRequested();
                    int n = Math.Min(bytes.Length, scratch.Length);
                    if (writing)
                    {
                        bytes.Slice(0, n).CopyTo(scratch);
                        stream.Write(scratch, 0, n);
                    }
                    else
                    {
                        Fill(n);
                        scratch.AsSpan(0, n).CopyTo(bytes);
                    }
                    hash.TransformBlock(scratch, 0, n, scratch, 0);
                    bytes = bytes.Slice(n);
                }
            }

            public string Finish(string expectedId = null)
            {
                hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                var digest = hash.Hash;
                if (writing) stream.Write(digest, 0, HashSize);
                else
                {
                    Fill(HashSize);
                    if (!scratch.AsSpan(0, HashSize).SequenceEqual(digest) || stream.Position != stream.Length)
                        throw new InvalidDataException("Quest scene integrity check failed. Copy or export it again.");
                }
                return VerifiedId(digest, expectedId);
            }

            public void Dispose() => hash.Dispose();
        }
    }
}
