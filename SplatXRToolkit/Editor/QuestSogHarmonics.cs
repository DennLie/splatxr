using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace SplatXR
{
    // Editor input only. Decode in PLY order and let the existing baker handle
    // quantization, duplicate rows, the spatial permutation and the view basis.
    internal static class QuestSogHarmonics
    {
        private const int HeaderSize = 64, PrefixSize = 24, Coefficients = 45;

        internal static void Read(string path, Stream ply, int count, string pin, Action<int, float[]> add)
        {
            // The marker contains a digest, never a path supplied by the asset.
            if (!QuestScenePackage.ValidId(pin)) throw new InvalidDataException("Invalid SOG sidecar ID.");
            string file = Path.ChangeExtension(path, ".sogsh");
            if ((File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                throw new IOException("Expected a regular .sogsh file beside the PLY.");
            using var side = File.OpenRead(file);
            Read(side, ply, count, pin, add);
        }

        private static void Fill(Stream stream, byte[] data)
        {
            for (int offset = 0; offset < data.Length;)
            {
                int n = stream.Read(data, offset, data.Length - offset);
                if (n == 0) throw new InvalidDataException("Truncated SOG sidecar.");
                offset += n;
            }
        }

        internal static void Read(Stream side, Stream ply, int count, string pin, Action<int, float[]> add)
        {
            if (add == null) throw new ArgumentNullException(nameof(add));
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Little-endian editor required.");
            if (side == null || !side.CanRead || !side.CanSeek || side.Position != 0 ||
                ply == null || !ply.CanRead || !ply.CanSeek || ReferenceEquals(ply, side))
                throw new ArgumentException("Expected separate, readable and seekable PLY and .sogsh streams.");
            QuestScenePackage.RecordCount(count);
            if (!QuestScenePackage.ValidId(pin) || ply.Length <= 56L * count || ply.Length > 56L * count + 65536)
                throw new InvalidDataException("Invalid SOG sidecar ID or PLY length.");
            byte[] header = new byte[HeaderSize];
            Fill(side, header);
            int slots = BitConverter.ToInt32(header, 16), degree = BitConverter.ToInt32(header, 20);
            if (Encoding.ASCII.GetString(header, 0, 8) != "SXRSOGSH" || BitConverter.ToInt32(header, 8) != 1 ||
                BitConverter.ToInt32(header, 12) != count || slots < 1 || slots > 65536 || degree < 1 || degree > 3 ||
                BitConverter.ToInt64(header, 24) != ply.Length)
                throw new InvalidDataException("Invalid .sogsh header or mismatched PLY.");
            int paletteBytes = slots * Coefficients * sizeof(float);
            int length = checked(paletteBytes + 2 * count);
            if (side.Length != HeaderSize + length) throw new InvalidDataException("Unexpected .sogsh length.");

            // Hash the same open PLY that was parsed. Its header pins the sidecar's
            // 24-byte prefix and payload, excluding the PLY length and digest.
            using var hash = SHA256.Create();
            long saved = ply.Position;
            try
            {
                ply.Position = 0;
                if (!header.AsSpan(32, 32).SequenceEqual(hash.ComputeHash(ply)))
                    throw new InvalidDataException("The .sogsh file belongs to a different PLY.");
            }
            finally { ply.Position = saved; }

            // Hold one bounded palette and the 16-bit indices. Validate the entire
            // input before sending the first row to QuestHarmonicBaker.Add.
            var data = new byte[length];
            Fill(side, data);
            hash.Initialize();
            hash.TransformBlock(header, 0, PrefixSize, header, 0);
            hash.TransformBlock(data, 0, length, data, 0);
            hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            QuestScenePackage.VerifiedId(hash.Hash, pin);

            var palette = MemoryMarshal.Cast<byte, float>(data.AsSpan(0, paletteBytes));
            var labels = MemoryMarshal.Cast<byte, ushort>(data.AsSpan(paletteBytes));
            int width = (degree + 1) * (degree + 1) - 1;
            for (int j = 0; j < palette.Length; ++j)
                if (!(Math.Abs(palette[j]) <= 127f) || (j % 15 >= width && palette[j] != 0f))
                    throw new InvalidDataException("Invalid coefficient or missing-band padding in .sogsh.");
            for (int i = 0; i < count; ++i)
                if (labels[i] >= slots) throw new InvalidDataException($"Unknown .sogsh palette entry at splat {i + 1}.");

            var weights = new float[Coefficients];
            for (int i = 0; i < count; ++i)
            {
                palette.Slice(labels[i] * Coefficients, Coefficients).CopyTo(weights);
                add(count, weights);
            }
        }
    }
}
