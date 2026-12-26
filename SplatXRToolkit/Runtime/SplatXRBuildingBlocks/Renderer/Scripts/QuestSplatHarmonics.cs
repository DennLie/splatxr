using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SplatXR
{
    // Optional .sxrh companion. All indices use packed scene order. A block stores
    // two signed half3 base colors with one 16-bit palette index each. A palette
    // entry uses three blocks (R, G, B), each with 15 biased coefficients and a
    // shared power-of-two step. No per-frame CPU evaluation or resorting.
    internal sealed class QuestSplatHarmonics
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Block
        {
            public uint X, Y, Z, W;
        }

        private const int HeaderSize = 128, TrailerSize = 32;
        private const int Magic = 0x48525853; // SXRH
        internal readonly string ContentId;
        internal readonly int Count;
        internal readonly float[] Basis;
        internal readonly Block[] Blocks;
        internal int PaletteStart => (Count + 1) / 2;

        private QuestSplatHarmonics(string id, int count, float[] basis, Block[] blocks)
        {
            ContentId = id;
            Count = count;
            Basis = basis;
            Blocks = blocks;
        }

        private static int Layout(string id, int count, int palette)
        {
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Expected little endian data.");
            QuestScenePackage.RecordCount(count);
            if (palette < 1 || palette > 65536) throw new InvalidDataException("Invalid directional color palette size.");
            if (id == null || id.Length != 64) throw new InvalidDataException("Missing parent scene ID.");
            foreach (char c in id)
                if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f'))
                    throw new InvalidDataException("Invalid parent scene ID.");
            return (count + 1) / 2 + 3 * palette;
        }

        // Maps scene-local view directions into the coordinate frame of the
        // coefficients. Reflections are valid, translations and scale are not.
        private static void CheckBasis(float[] basis)
        {
            if (basis == null || basis.Length != 9) throw new InvalidDataException("Expected a 3x3 basis.");
            for (int i = 0; i < 3; ++i)
            for (int j = i; j < 3; ++j)
            {
                double dot = 0;
                for (int k = 0; k < 3; ++k)
                    dot += (double)basis[3 * i + k] * basis[3 * j + k];
                if (!(Math.Abs(dot - (i == j ? 1 : 0)) <= 1e-4))
                    throw new InvalidDataException("Directional color basis must be orthogonal.");
            }
        }

        private static void CheckColor(uint rg, uint blueIndex, int palette)
        {
            if ((rg & 0x7fffu) >= 0x7c00u || ((rg >> 16) & 0x7fffu) >= 0x7c00u ||
                (blueIndex & 0x7fffu) >= 0x7c00u || (blueIndex >> 16) >= palette)
                throw new InvalidDataException("Invalid base color or directional color index.");
        }

        private static void CheckData(Block[] data, int count, int palette, CancellationToken token)
        {
            int offset = (count + 1) / 2;
            for (int i = 0; i < offset; ++i)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                ref readonly Block row = ref data[i];
                CheckColor(row.X, row.Y, palette);
                if (2 * i + 1 < count) CheckColor(row.Z, row.W, palette);
                else if (row.Z != 0 || row.W != 0) throw new InvalidDataException("Expected a zero padding record.");
            }
            for (int i = offset; i < data.Length; ++i)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                uint exponent = data[i].W >> 24;
                if (exponent < 105 || exponent > 127)
                    throw new InvalidDataException("Directional color scale is out of range.");
            }
        }

        internal static void Write(Stream destination, string sceneId, int count, int palette, float[] basis,
            Block[] blocks, CancellationToken token = default)
        {
            if (destination == null || !destination.CanWrite || !destination.CanSeek ||
                destination.Position != 0 || destination.Length != 0)
                throw new ArgumentException("Expected an empty seekable output stream.", nameof(destination));
            token.ThrowIfCancellationRequested();
            if (blocks == null || blocks.Length != Layout(sceneId, count, palette))
                throw new InvalidDataException("Unexpected directional color data size.");
            CheckBasis(basis);
            CheckData(blocks, count, palette, token);
            byte[] header = new byte[HeaderSize];
            Span<int> fields = MemoryMarshal.Cast<byte, int>(header.AsSpan());
            fields[0] = Magic;
            fields[1] = 1;
            fields[2] = count;
            fields[3] = palette;
            Encoding.ASCII.GetBytes(sceneId, 0, 64, header, 16);
            MemoryMarshal.AsBytes(basis.AsSpan()).CopyTo(header.AsSpan(80));

            using var io = new QuestScenePackage.Transfer(destination, true, token);
            io.Move(header);
            io.Move(MemoryMarshal.AsBytes(blocks.AsSpan()));
            io.Finish();
        }

        internal static QuestSplatHarmonics Read(Stream source, string sceneId, int count,
            CancellationToken token = default)
        {
            if (source == null || !source.CanRead || !source.CanSeek || source.Position != 0)
                throw new ArgumentException("Expected a readable stream at the start.", nameof(source));
            token.ThrowIfCancellationRequested();
            if (source.Length < HeaderSize + TrailerSize)
                throw new InvalidDataException("Truncated directional color file.");
            using var io = new QuestScenePackage.Transfer(source, false, token);
            byte[] header = new byte[HeaderSize];
            io.Move(header);
            Span<int> fields = MemoryMarshal.Cast<byte, int>(header.AsSpan());
            if (fields[0] != Magic || fields[1] != 1 || fields[2] != count ||
                Encoding.ASCII.GetString(header, 16, 64) != sceneId)
                throw new InvalidDataException("Directional colors do not match this scene.");
            int palette = fields[3];
            int length = Layout(sceneId, count, palette);
            if (source.Length != HeaderSize + 16L * length + TrailerSize ||
                fields[29] != 0 || fields[30] != 0 || fields[31] != 0)
                throw new InvalidDataException("Invalid directional color file layout.");
            float[] basis = MemoryMarshal.Cast<byte, float>(header.AsSpan(80, 36)).ToArray();
            CheckBasis(basis);
            var blocks = new Block[length];
            io.Move(MemoryMarshal.AsBytes(blocks.AsSpan()));
            io.Finish();
            CheckData(blocks, count, palette, token);
            return new QuestSplatHarmonics(sceneId, count, basis, blocks);
        }
    }
}
