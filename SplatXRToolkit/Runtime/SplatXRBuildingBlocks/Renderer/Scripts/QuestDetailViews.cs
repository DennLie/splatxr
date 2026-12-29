using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using UnityEngine;

namespace SplatXR
{
    // One static three-dimensional selection shared by both eyes. Membership
    // stays fixed within a small envelope. Distance order remains view dependent.
    internal sealed class QuestDetailView
    {
        public readonly Vector3 Position;
        public readonly Quaternion Rotation;
        public readonly float Fov, Aspect, EyeDistance, Near, Far;
        public readonly float Radius, Degrees, QuadPixels;
        public readonly int Width, Height, ProxyCount, OriginalCount;
        public readonly int Count;

        // A v2 subset addresses the nearest explicit list, always in its spatial
        // order. Keep the bitset packed until a worker activates this level.
        private readonly int[] rootIds, mask;
        internal readonly QuestDetailView Parent;
        internal int[] Storage => mask ?? rootIds;
        internal int MaskWords => (rootIds.Length + 31) / 32;

        private int[] Encode(int[] ids)
        {
            var bits = new int[MaskWords];
            int next = 0;
            for (int i = 0; i < rootIds.Length && next < ids.Length; ++i)
            {
                if (rootIds[i] != ids[next]) continue;
                bits[i >> 5] |= 1 << (i & 31);
                ++next;
            }
            if (next != ids.Length) throw new InvalidDataException("Unordered Quest detail subset.");
            return bits;
        }

        // Every selected slot inherits the validated root's bounds, order
        // and disjoint refinement groups. No new ID can enter through a mask.
        private int ValidateMask()
        {
            if (mask.Length != MaskWords)
                throw new InvalidDataException("Invalid Quest detail subset length.");
            int tail = rootIds.Length & 31;
            if (tail != 0 && ((uint)mask[mask.Length - 1] >> tail) != 0)
                throw new InvalidDataException("Invalid Quest detail subset padding.");
            int selected = 0, proxies = 0;
            for (int word = 0; word < mask.Length; ++word)
            {
                int bits = mask[word];
                if (Parent.mask != null && (bits & ~Parent.mask[word]) != 0)
                    throw new InvalidDataException("Quest detail levels are not nested.");
                for (int j = 0; bits != 0; ++j, bits = (int)((uint)bits >> 1))
                {
                    if ((bits & 1) == 0) continue;
                    ++selected;
                    if (rootIds[32 * word + j] >= OriginalCount) ++proxies;
                }
            }
            if (selected != Count) throw new InvalidDataException("Invalid Quest detail subset count.");
            return proxies;
        }

        private int[] ExpandInto(int[] dest)
        {
            if (mask == null) return rootIds;
            if (dest.Length < Count) throw new ArgumentException("Insufficient detail capacity.", nameof(dest));
            int next = 0;
            // ValidateMask already checked padding and population. Until the last
            // set bit, a skipped slot can safely reuse the next output position.
            for (int word = 0; word < mask.Length; ++word)
            {
                uint bits = unchecked((uint)mask[word]);
                for (int i = word * 32; bits != 0; ++i, bits >>= 1)
                {
                    dest[next] = rootIds[i];
                    next += (int)(bits & 1);
                }
            }
            return dest;
        }

        internal void SetSource(QuestAnchorOrder order, Vector3[] centers)
        {
            // SetSource copies these slots before overwriting Order with the sort.
            order.SetSource(ExpandInto(order.Order), centers, Count);
        }

        // Editor verification only. Rendering uses the worker's existing scratch.
        internal int[] SpatialIds() => mask == null ? rootIds : ExpandInto(new int[Count]);

        // Only lists made for the exact same camera and validity envelope
        // can share the outcome of the per-eye checks. Unity's == operators
        // on vectors and rotations use a tolerance.
        // The last requested eye stays the reference. Small steps accumulate
        // until they cross the distance bound or a fresh sort is due.
        internal bool CanHoldOrder(Vector3 shift, float scale, double elapsed)
        {
            if (!(elapsed >= 0 && elapsed < .04 && scale > 0f && scale < float.PositiveInfinity)) return false;
            float limit = Mathf.Min(.008f, Mathf.Min(EyeDistance * .125f, Radius * .25f) * scale);
            return shift.sqrMagnitude <= limit * limit;
        }

        internal bool SameCapture(QuestDetailView other) =>
            other != null && OriginalCount == other.OriginalCount &&
            Position.Equals(other.Position) && Rotation.Equals(other.Rotation) &&
            Fov == other.Fov && Width == other.Width && Height == other.Height &&
            EyeDistance == other.EyeDistance && Near == other.Near && Far == other.Far &&
            Radius == other.Radius && Degrees == other.Degrees;

        public QuestDetailView(Vector3 position, Quaternion rotation, float fov, int width, int height,
            float eyeDistance, float near, float far, float radius, float degrees, float quadPixels,
            int originalCount, int[] ids, QuestDetailView parent = null, int selectedCount = 0)
        {
            // Validate before passing any index to a structured graphics buffer.
            QuestScenePackage.RecordCount(originalCount);
            Count = selectedCount == 0 ? ids?.Length ?? 0 : selectedCount;
            if (!(Mathf.Abs(position.x) <= 1e6f && Mathf.Abs(position.y) <= 1e6f && Mathf.Abs(position.z) <= 1e6f &&
                Mathf.Abs(Quaternion.Dot(rotation, rotation) - 1f) <= .0001f &&
                fov >= 10f && fov <= 160f && width >= 64 && width <= 8192 && height >= 64 && height <= 8192 &&
                eyeDistance > 0 && eyeDistance <= 1000f && near > 0f && far > near && far <= 1e8f &&
                radius >= 0f && radius <= 1000f && degrees >= 0f && degrees <= 15f &&
                quadPixels >= 0f && quadPixels <= 1e15f && ids != null && Count > 0 &&
                Count <= Math.Min(originalCount, QuestDetailViews.MaxPerView)))
                throw new InvalidDataException("Invalid Quest detail view parameters.");
            OriginalCount = originalCount;
            Position = position;
            Rotation = Quaternion.Normalize(rotation);
            Fov = fov;
            Width = width;
            Height = height;
            Aspect = (float)width / height;
            EyeDistance = eyeDistance;
            Near = near;
            Far = far;
            Radius = radius;
            Degrees = degrees;
            QuadPixels = quadPixels;
            Parent = parent;
            if (parent == null)
            {
                if (selectedCount != 0) throw new InvalidDataException("Missing Quest detail parent.");
                rootIds = ids;
                ProxyCount = QuestAnchorBlocks.Validate(originalCount, ids);
            }
            else
            {
                if (!SameCapture(parent) || Count >= parent.Count)
                    throw new InvalidDataException("Incompatible Quest detail subset.");
                rootIds = parent.rootIds;
                // The editor supplies ordered IDs, the reader supplies packed words.
                mask = selectedCount == 0 ? Encode(ids) : ids;
                ProxyCount = ValidateMask();
            }
        }
    }

    // Optional companion to the unchanged .sxrq file. The header includes
    // the parent package's verified content ID. No external paths or objects.
    internal sealed class QuestDetailViews
    {
        private const int Magic = 0x56525853; // SXRV
        private const int Plain = 1, Subsets = 2, MaxViews = 32;
        internal const int MaxWords = 4 * 1024 * 1024;
        internal const int MaxPerView = 1024 * 1024;
        private const int Header = 4 * sizeof(int) + 64, Record = 17 * sizeof(int), Digest = 32;
        internal const int MaxBytes = Header + MaxViews * Record + MaxWords * sizeof(int) + Digest;
        public readonly QuestDetailView[] Items;
        public readonly int Capacity;
        private readonly int version = Plain;
        public readonly string ContentId;
        internal string VerifiedPayloadId { get; private set; }
        public readonly int OriginalCount;

        static void ValidateId(string contentId)
        {
            if (!QuestScenePackage.ValidId(contentId))
                throw new InvalidDataException("Invalid Quest content ID.");
        }

        public QuestDetailViews(string contentId, int originalCount, QuestDetailView[] items)
        {
            ValidateId(contentId);
            if (items == null || items.Length == 0 || items.Length > MaxViews)
                throw new InvalidDataException("Invalid Quest detail view header.");
            int total = 0;
            QuestScenePackage.RecordCount(originalCount);
            QuestDetailView previous = null;
            foreach (var item in items)
            {
                if (item == null || item.OriginalCount != originalCount || item.Storage.Length > MaxWords - total ||
                    (item.Parent != null && item.Parent != previous))
                    throw new InvalidDataException("Invalid Quest detail view entry count.");
                if (item.Parent != null) version = Subsets;
                total += item.Storage.Length;
                Capacity = Math.Max(Capacity, item.Count);
                previous = item;
            }
            ContentId = contentId;
            OriginalCount = originalCount;
            Items = items;
        }

        // Optional loading-time sort for a fast turn across an entire overlap.
        // Store one fitting level per capture, never more than 16 MiB of IDs.
        // Do not change the spatial lists, their serialized form or their owner.
        private int[][] transitionOrders;

        internal QuestDetailViews WithTransitionOrders(Vector3[] centers, int budget,
            CancellationToken token, int maxIds = MaxWords)
        {
            token.ThrowIfCancellationRequested();
            if (maxIds < 0 || maxIds > MaxWords) throw new ArgumentOutOfRangeException(nameof(maxIds));
            if (centers == null || centers.Length != QuestScenePackage.RecordCount(OriginalCount))
                throw new ArgumentException("Expected all original and proxy centers.", nameof(centers));
            var orders = new int[Items.Length][];
            QuestAnchorOrder sorter = null;
            for (int i = 0; i < Items.Length; ++i)
            {
                var item = Items[i];
                if (item.Count > budget || item.Count > maxIds) continue;
                bool selected = true;
                for (int j = 0; j < Items.Length; ++j)
                {
                    var other = Items[j];
                    if (other.Count <= budget && (other.Count > item.Count ||
                        (other.Count == item.Count && j < i)) && item.SameCapture(other))
                    {
                        selected = false;
                        break;
                    }
                }
                if (!selected) continue;
                token.ThrowIfCancellationRequested();
                sorter ??= new QuestAnchorOrder(Math.Min(Capacity, Math.Min(budget, maxIds)));
                item.SetSource(sorter, centers);
                sorter.Sort(Matrix4x4.identity, item.Position);
                token.ThrowIfCancellationRequested();
                orders[i] = new int[item.Count];
                Array.Copy(sorter.Order, orders[i], item.Count);
                maxIds -= item.Count;
            }
            return new QuestDetailViews(ContentId, OriginalCount, Items) { transitionOrders = orders };
        }

        // Find must have approved this exact view for both eyes this frame.
        // Bound the temporary sort error to half an eye separation of motion.
        internal int[] TransitionOrder(QuestDetailView view, in Matrix4x4 matrix, Vector3 eye)
        {
            if (transitionOrders == null || view == null) return null;
            int slot = Array.IndexOf(Items, view);
            if (slot < 0 || transitionOrders[slot] == null) return null;
            float limit = .5f * view.EyeDistance * ((Vector3)matrix.GetColumn(0)).magnitude;
            return (matrix.MultiplyPoint3x4(view.Position) - eye).sqrMagnitude <= limit * limit
                ? transitionOrders[slot] : null;
        }

        static void WritePayload(Stream destination, byte[] data, int size)
        {
            using var sha = SHA256.Create();
            byte[] digest = sha.ComputeHash(data, 0, size);
            destination.Write(data, 0, size);
            destination.Write(digest, 0, digest.Length);
        }

        internal void Write(Stream destination)
        {
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Little-endian required.");
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer, System.Text.Encoding.ASCII, true);
            writer.Write(Magic);
            writer.Write(version);
            writer.Write(OriginalCount);
            writer.Write(Items.Length);
            writer.Write(System.Text.Encoding.ASCII.GetBytes(ContentId));
            foreach (var v in Items)
            {
                writer.Write(v.Position.x);
                writer.Write(v.Position.y);
                writer.Write(v.Position.z);
                writer.Write(v.Rotation.x);
                writer.Write(v.Rotation.y);
                writer.Write(v.Rotation.z);
                writer.Write(v.Rotation.w);
                writer.Write(v.Fov);
                writer.Write(v.Width);
                writer.Write(v.Height);
                writer.Write(v.EyeDistance);
                writer.Write(v.Near);
                writer.Write(v.Far);
                writer.Write(v.Radius);
                writer.Write(v.Degrees);
                writer.Write(v.QuadPixels);
                writer.Write(v.Parent == null ? v.Count : -v.Count);
                writer.Flush();
                buffer.Write(MemoryMarshal.AsBytes(v.Storage.AsSpan()));
            }
            WritePayload(destination, buffer.GetBuffer(), (int)buffer.Length);
        }

#if UNITY_EDITOR
        // The source is the companion already read for this calibration. Rewriting
        // from parsed views would normalize stored camera quaternions a second time.
        internal void CopyWithSceneId(Stream source, Stream destination, string newId, CancellationToken token)
        {
            if (source == destination || !source.CanSeek || !source.CanRead || !destination.CanWrite ||
                !destination.CanSeek || destination.Length != 0 || destination.Position != 0)
                throw new ArgumentException("Expected a readable companion and empty output.");
            ValidateId(newId);
            source.Position = 0;
            var bytes = VerifiedBytes(source, token);
            int size = bytes.Length - Digest;
            const int offset = Header - 64;
            if (System.Text.Encoding.ASCII.GetString(bytes, offset, 64) != ContentId)
                throw new InvalidDataException("Mismatched Quest scene.");
            System.Text.Encoding.ASCII.GetBytes(newId, 0, 64, bytes, offset);
            token.ThrowIfCancellationRequested();
            WritePayload(destination, bytes, size);
        }
#endif

        static byte[] VerifiedBytes(Stream source, CancellationToken cancellation, string expectedId = null)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Little-endian required.");
            if (!QuestSceneCompression.AtStart(source) || source.Length < Header + Record + 4 + Digest ||
                source.Length > MaxBytes)
                throw new InvalidDataException("Invalid Quest detail view length.");
            var bytes = new byte[(int)source.Length];
            int pos = 0;
            while (pos < bytes.Length)
            {
                cancellation.ThrowIfCancellationRequested();
                int n = source.Read(bytes, pos, Math.Min(65536, bytes.Length - pos));
                if (n == 0) throw new EndOfStreamException("Truncated Quest detail views.");
                pos += n;
            }
            int size = bytes.Length - Digest;
            using var sha = SHA256.Create();
            byte[] digest = sha.ComputeHash(bytes, 0, size);
            if (source.Length != bytes.Length || !bytes.AsSpan(size).SequenceEqual(digest))
                throw new InvalidDataException("Quest detail view integrity check failed.");
            if (expectedId != null) QuestScenePackage.VerifiedId(digest, expectedId);
            return bytes;
        }

        internal static QuestDetailViews Read(Stream source, string contentId, int originalCount,
            CancellationToken cancellation = default, string expectedId = null)
        {
            byte[] bytes = VerifiedBytes(source, cancellation, expectedId);
            int size = bytes.Length - Digest;
            using var buffer = new MemoryStream(bytes, 0, size, false);
            using var reader = new BinaryReader(buffer);
            int magic = reader.ReadInt32(), format = reader.ReadInt32();
            if (magic != Magic || (format != Plain && format != Subsets) || reader.ReadInt32() != originalCount)
                throw new InvalidDataException("Incompatible Quest detail views.");
            int count = reader.ReadInt32();
            if (count < 1 || count > MaxViews || System.Text.Encoding.ASCII.GetString(reader.ReadBytes(64)) != contentId)
                throw new InvalidDataException("Detail views do not match this Quest scene.");
            var views = new QuestDetailView[count];
            int total = 0;
            for (int i = 0; i < count; ++i)
            {
                cancellation.ThrowIfCancellationRequested();
                if (size - buffer.Position < Record)
                    throw new InvalidDataException("Truncated Quest detail view header.");
                var position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var rotation = new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                float fov = reader.ReadSingle();
                int width = reader.ReadInt32(), height = reader.ReadInt32();
                float ipd = reader.ReadSingle(), near = reader.ReadSingle(), far = reader.ReadSingle();
                float radius = reader.ReadSingle(), degrees = reader.ReadSingle(), pixels = reader.ReadSingle();
                int n = reader.ReadInt32();
                QuestDetailView parent = null;
                if (n < 0 && format == Subsets && i > 0 && n >= -MaxPerView)
                    parent = views[i - 1];
                int selected = parent == null ? 0 : -n;
                int words = parent == null ? n : parent.MaskWords;
                if (words < 1 || words > Math.Min(MaxPerView, originalCount) || words > MaxWords - total ||
                    selected >= (parent?.Count ?? int.MaxValue) || words * sizeof(int) > size - buffer.Position)
                    throw new InvalidDataException("Invalid Quest detail view length.");
                var data = new int[words];
                Buffer.BlockCopy(bytes, (int)buffer.Position, data, 0, words * sizeof(int));
                buffer.Position += words * sizeof(int);
                total += words;
                views[i] = new QuestDetailView(position, rotation, fov, width, height, ipd, near, far, radius,
                    degrees, pixels, originalCount, data, parent, selected);
            }
            cancellation.ThrowIfCancellationRequested();
            if (buffer.Position != size)
                throw new InvalidDataException("Unexpected data after Quest detail views.");
            var result = new QuestDetailViews(contentId, originalCount, views)
            {
                VerifiedPayloadId = expectedId ?? QuestScenePackage.VerifiedId(bytes.AsSpan(size, Digest).ToArray(), null)
            };
            if (format != result.version) throw new InvalidDataException("Missing Quest detail subset.");
            return result;
        }
    }
}
