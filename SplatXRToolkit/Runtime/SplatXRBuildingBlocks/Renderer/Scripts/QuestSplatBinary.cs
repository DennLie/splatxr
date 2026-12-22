using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;

namespace SplatXR
{
    // The .bytes payload mirrors the five arrays consumed by both rendering paths.
    // All values are little endian, in source coordinates, before the X reflection.
    internal static class QuestSplatBinary
    {
        private const string Magic = "SXRQBIN\0";
        private const int Version = 1;
        private const int GuidOffset = 16;
        private const int GuidLength = 32;
        private const int HeaderSize = GuidOffset + GuidLength;
        private const int BytesPerSplat = 13 * sizeof(float);

        public static bool IsBinary(TextAsset file) => file != null && HasMagic(file.GetData<byte>());

        private static bool HasMagic(NativeArray<byte> bytes)
        {
            if (bytes.Length < Magic.Length) return false;
            for (int i = 0; i < Magic.Length; i++)
                if (bytes[i] != Magic[i]) return false;
            return true;
        }

        private static bool IsHex(int c) =>
            (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

        private static bool ReadHeader(NativeArray<byte> bytes, out int count)
        {
            count = 0;
            if (!BitConverter.IsLittleEndian || bytes.Length < HeaderSize || !HasMagic(bytes)) return false;
            var fields = bytes.GetSubArray(8, 8).Reinterpret<int>(sizeof(byte));
            if (fields[0] != Version) return false;
            count = fields[1];
            // Validate the entire payload with wide arithmetic before allocating anything.
            if (count <= 0 || bytes.Length != HeaderSize + (long)count * BytesPerSplat) return false;
            bool missing = bytes[GuidOffset] == 0;
            for (int i = GuidOffset; i < HeaderSize; i++)
                if (missing ? bytes[i] != 0 : !IsHex(bytes[i])) return false;
            return true;
        }

        public static string SourceGuid(TextAsset file)
        {
            if (file == null) return null;
            var bytes = file.GetData<byte>();
            if (!ReadHeader(bytes, out _) || bytes[GuidOffset] == 0) return null;
            var guid = new char[GuidLength];
            for (int i = 0; i < guid.Length; i++) guid[i] = (char)bytes[GuidOffset + i];
            return new string(guid);
        }

        public static bool TryRead(TextAsset file, out Vector3[] positions, out Vector3[] colors,
            out float[] opacities, out Vector3[] covA, out Vector3[] covB)
        {
            // GetData and its typed slices borrow the asset's storage. Only the
            // five final arrays are copied, and no borrowed views leave this call.
            var bytes = file.GetData<byte>();
            if (!ReadHeader(bytes, out int count))
            {
                positions = colors = covA = covB = null;
                opacities = null;
                Debug.LogWarning($"[SplatXR] Invalid Quest splat binary {file.name}. Rebuild it from the original CSV.", file);
                return false;
            }

            int offset = HeaderSize;
            positions = Copy<Vector3>(bytes, ref offset, count, 3 * sizeof(float));
            colors = Copy<Vector3>(bytes, ref offset, count, 3 * sizeof(float));
            opacities = Copy<float>(bytes, ref offset, count, sizeof(float));
            covA = Copy<Vector3>(bytes, ref offset, count, 3 * sizeof(float));
            covB = Copy<Vector3>(bytes, ref offset, count, 3 * sizeof(float));
            return true;
        }

        private static T[] Copy<T>(NativeArray<byte> bytes, ref int offset, int count, int stride) where T : struct
        {
            int length = count * stride;
            var result = new T[count];
            bytes.GetSubArray(offset, length).Reinterpret<T>(sizeof(byte)).CopyTo(result);
            offset += length;
            return result;
        }

        public static void Write(Stream destination, string sourceGuid, Vector3[] positions, Vector3[] colors,
            float[] opacities, Vector3[] covA, Vector3[] covB)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Quest data requires little-endian storage.");
            int count = positions?.Length ?? 0;
            if (count == 0 || colors?.Length != count || opacities?.Length != count ||
                covA?.Length != count || covB?.Length != count || HeaderSize + (long)count * BytesPerSplat > int.MaxValue)
                throw new ArgumentException("Expected five nonempty arrays of equal length fitting a Unity TextAsset.");

            Span<byte> header = stackalloc byte[HeaderSize];
            header.Clear();
            for (int i = 0; i < Magic.Length; i++) header[i] = (byte)Magic[i];
            BinaryPrimitives.WriteInt32LittleEndian(header.Slice(8), Version);
            BinaryPrimitives.WriteInt32LittleEndian(header.Slice(12), count);
            if (!string.IsNullOrEmpty(sourceGuid))
            {
                if (sourceGuid.Length != GuidLength)
                    throw new ArgumentException("Expected 32 hexadecimal characters.", nameof(sourceGuid));
                for (int i = 0; i < sourceGuid.Length; i++)
                {
                    if (!IsHex(sourceGuid[i]))
                        throw new ArgumentException("Expected 32 hexadecimal characters.", nameof(sourceGuid));
                    header[GuidOffset + i] = (byte)sourceGuid[i];
                }
            }
            destination.Write(header);
            WriteArray(destination, positions);
            WriteArray(destination, colors);
            WriteArray(destination, opacities);
            WriteArray(destination, covA);
            WriteArray(destination, covB);
        }

        private static void WriteArray<T>(Stream stream, T[] values) where T : struct
        {
            // Some Stream implementations rent temporary storage for span writes.
            var bytes = MemoryMarshal.AsBytes(values.AsSpan());
            while (!bytes.IsEmpty)
            {
                int length = Math.Min(64 * 1024, bytes.Length);
                stream.Write(bytes.Slice(0, length));
                bytes = bytes.Slice(length);
            }
        }
    }
}
