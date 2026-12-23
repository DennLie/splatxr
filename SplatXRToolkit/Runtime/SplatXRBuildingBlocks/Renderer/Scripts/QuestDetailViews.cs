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
        public readonly int[] Ids;

        // Only lists made for the exact same camera and validity envelope
        // can share the outcome of the per-eye checks. Unity's == operators
        // on vectors and rotations use a tolerance.
        internal bool SameCapture(QuestDetailView other) =>
            other != null && OriginalCount == other.OriginalCount &&
            Position.Equals(other.Position) && Rotation.Equals(other.Rotation) &&
            Fov == other.Fov && Width == other.Width && Height == other.Height &&
            EyeDistance == other.EyeDistance && Near == other.Near && Far == other.Far &&
            Radius == other.Radius && Degrees == other.Degrees;

        public QuestDetailView(Vector3 position, Quaternion rotation, float fov, int width, int height,
            float eyeDistance, float near, float far, float radius, float degrees, float quadPixels,
            int originalCount, int[] ids)
        {
            // Validate before passing any index to a structured graphics buffer.
            QuestScenePackage.RecordCount(originalCount);
            if (!(Mathf.Abs(position.x) <= 1e6f && Mathf.Abs(position.y) <= 1e6f && Mathf.Abs(position.z) <= 1e6f &&
                Mathf.Abs(Quaternion.Dot(rotation, rotation) - 1f) <= .0001f &&
                fov >= 10f && fov <= 160f && width >= 64 && width <= 8192 && height >= 64 && height <= 8192 &&
                eyeDistance > 0 && eyeDistance <= 1000f && near > 0f && far > near && far <= 1e8f &&
                radius >= 0f && radius <= 1000f && degrees >= 0f && degrees <= 15f &&
                quadPixels >= 0f && quadPixels <= 1e15f && ids != null && ids.Length > 0 &&
                ids.Length <= Math.Min(originalCount, QuestDetailViews.MaxPerView)))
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
            Ids = ids;
            ProxyCount = QuestAnchorBlocks.Validate(originalCount, ids);
        }
    }

    // Optional companion to the unchanged .sxrq file. The header includes
    // the parent package's verified content ID. No external paths or objects.
    internal sealed class QuestDetailViews
    {
        private const int Magic = 0x56525853; // SXRV
        private const int Version = 1, MaxViews = 32;
        internal const int MaxIds = 4 * 1024 * 1024;
        internal const int MaxPerView = 1024 * 1024;
        private const int Header = 4 * sizeof(int) + 64, Record = 17 * sizeof(int), Digest = 32;
        private const int MaxBytes = Header + MaxViews * Record + MaxIds * sizeof(int) + Digest;
        public readonly QuestDetailView[] Items;
        public readonly int Capacity;
        public readonly string ContentId;
        public readonly int OriginalCount;

        public QuestDetailViews(string contentId, int originalCount, QuestDetailView[] items)
        {
            if (string.IsNullOrEmpty(contentId) || contentId.Length != 64 || items == null ||
                items.Length == 0 || items.Length > MaxViews)
                throw new InvalidDataException("Invalid Quest detail view header.");
            foreach (char c in contentId)
                if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f'))
                    throw new InvalidDataException("Invalid Quest content ID.");
            int total = 0;
            QuestScenePackage.RecordCount(originalCount);
            foreach (var item in items)
            {
                if (item == null || item.OriginalCount != originalCount || item.Ids.Length > MaxIds - total)
                    throw new InvalidDataException("Invalid Quest detail view entry count.");
                total += item.Ids.Length;
                Capacity = Math.Max(Capacity, item.Ids.Length);
            }
            ContentId = contentId;
            OriginalCount = originalCount;
            Items = items;
        }

        internal void Write(Stream destination)
        {
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Little-endian required.");
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer, System.Text.Encoding.ASCII, true);
            writer.Write(Magic);
            writer.Write(Version);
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
                writer.Write(v.Ids.Length);
                writer.Flush();
                buffer.Write(MemoryMarshal.AsBytes(v.Ids.AsSpan()));
            }
            using var sha = SHA256.Create();
            int size = (int)buffer.Length;
            byte[] data = buffer.GetBuffer();
            byte[] digest = sha.ComputeHash(data, 0, size);
            destination.Write(data, 0, size);
            destination.Write(digest, 0, digest.Length);
        }

        internal static QuestDetailViews Read(Stream source, string contentId, int originalCount,
            CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Little-endian required.");
            if (!source.CanSeek || source.Position != 0 || source.Length < Header + Record + 4 + Digest ||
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
            if (source.Length != bytes.Length || !bytes.AsSpan(size).SequenceEqual(sha.ComputeHash(bytes, 0, size)))
                throw new InvalidDataException("Quest detail view integrity check failed.");
            using var buffer = new MemoryStream(bytes, 0, size, false);
            using var reader = new BinaryReader(buffer);
            if (reader.ReadInt32() != Magic || reader.ReadInt32() != Version || reader.ReadInt32() != originalCount)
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
                if (n < 1 || n > Math.Min(MaxPerView, originalCount) || n > MaxIds - total ||
                    n * sizeof(int) > size - buffer.Position)
                    throw new InvalidDataException("Invalid Quest detail view length.");
                var ids = new int[n];
                Buffer.BlockCopy(bytes, (int)buffer.Position, ids, 0, n * sizeof(int));
                buffer.Position += n * sizeof(int);
                total += n;
                views[i] = new QuestDetailView(position, rotation, fov, width, height, ipd, near, far, radius,
                    degrees, pixels, originalCount, ids);
            }
            cancellation.ThrowIfCancellationRequested();
            if (buffer.Position != size)
                throw new InvalidDataException("Unexpected data after Quest detail views.");
            return new QuestDetailViews(contentId, originalCount, views);
        }
    }
}
