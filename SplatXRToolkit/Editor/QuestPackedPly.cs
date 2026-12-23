using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace SplatXR
{
    // PlayCanvas compressed PLY, as described by splat-transform v3.13.1
    // src/lib/readers/decompress-ply.ts. All returned coordinates are still in PLY space.
    internal static class QuestPackedPly
    {
        private const int ChunkSize = 256;
        private static readonly string[] BoundsNames =
        {
            "min_x", "min_y", "min_z", "max_x", "max_y", "max_z",
            "min_scale_x", "min_scale_y", "min_scale_z", "max_scale_x", "max_scale_y", "max_scale_z",
            "min_r", "min_g", "min_b", "max_r", "max_g", "max_b"
        };
        private static readonly string[] PackedNames =
            { "packed_position", "packed_rotation", "packed_scale", "packed_color" };

        private sealed class Element
        {
            public int Count;
            public long Offset;
            public readonly List<int> Fields = new List<int>();
        }

        // A probe only. Route even malformed compressed files to the strict reader.
        internal static bool IsPacked(Stream stream)
        {
            long saved = stream.Position;
            try
            {
                stream.Position = 0;
                if (Line(stream) != "ply") return false;
                while (true)
                {
                    var fields = Tokens(stream);
                    if (fields[0] == "end_header") return false;
                    if (fields[0] == "element" && fields.Length >= 2 && fields[1] == "chunk") return true;
                    if (fields[0] == "property" && fields.Length >= 3 &&
                        Array.IndexOf(PackedNames, fields[2]) >= 0) return true;
                }
            }
            catch (InvalidDataException) { return false; }
            finally { stream.Position = saved; }
        }

        internal static int Read(Stream stream, Action<int> begin,
            Action<Vector3, Vector3, float, Vector3, Quaternion> add, Action<string> warning = null)
        {
            if (begin == null) throw new ArgumentNullException(nameof(begin));
            if (add == null) throw new ArgumentNullException(nameof(add));
            stream.Position = 0;
            var chunks = new Element();
            var vertices = new Element();
            bool hasSh = ReadHeader(stream, chunks, vertices);
            begin(vertices.Count); // Apply the caller's memory budget before allocating the chunk table.

            using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
            stream.Position = chunks.Offset;
            var bounds = ReadBounds(reader, chunks);
            stream.Position = vertices.Offset;
            int position = vertices.Fields.IndexOf(0), rotation = vertices.Fields.IndexOf(1);
            int scale = vertices.Fields.IndexOf(2), color = vertices.Fields.IndexOf(3);
            Span<uint> data = stackalloc uint[4];
            for (int i = 0; i < vertices.Count; i++)
            {
                for (int j = 0; j < 4; j++) data[j] = reader.ReadUInt32();
                int start = i / ChunkSize * BoundsNames.Length;
                var p = Unpack(bounds, start, data[position]);
                var log = Unpack(bounds, start + 6, data[scale]);
                var sigma = new Vector3((float)Math.Exp(log.x), (float)Math.Exp(log.y), (float)Math.Exp(log.z));
                uint rgba = data[color];
                var rgb = new Vector3(
                    Interpolate(bounds, start + 12, (rgba >> 24) / 255.0),
                    Interpolate(bounds, start + 13, ((rgba >> 16) & 255) / 255.0),
                    Interpolate(bounds, start + 14, ((rgba >> 8) & 255) / 255.0));
                add(p, rgb, (rgba & 255) / 255f, sigma, DecodeRotation(data[rotation]));
            }
            // SH bytes have no representation in the DC-only renderer. Their schema and
            // extent have already been checked, including when SH follows the vertices.
            stream.Position = stream.Length;
            if (hasSh)
                warning?.Invoke("Skipped higher-order spherical harmonic (SH) bands in compressed PLY. Only base RGB is imported.");
            return vertices.Count;
        }

        private static string Line(Stream stream)
        {
            var text = new StringBuilder();
            while (true)
            {
                int ch = stream.ReadByte();
                if (ch == '\n') return text.ToString().TrimEnd('\r');
                // Bound scratch memory if binary payload is mistaken for header text.
                if (ch < 0 || ch == 0 || text.Length == 65536)
                    throw new InvalidDataException("Invalid or unterminated PLY header line.");
                text.Append((char)ch);
            }
        }

        private static string[] Tokens(Stream stream)
        {
            while (true)
            {
                var tokens = Line(stream).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length > 0 && tokens[0] != "comment" && tokens[0] != "obj_info") return tokens;
            }
        }

        private static bool ReadHeader(Stream stream, Element chunks, Element vertices)
        {
            if (Line(stream) != "ply") throw new InvalidDataException("Missing PLY signature.");
            var format = Tokens(stream);
            if (format.Length != 3 || format[0] != "format" || format[1] != "binary_little_endian" || format[2] != "1.0")
                throw new InvalidDataException("Compressed PLY requires binary_little_endian 1.0.");

            var sh = new Element();
            Element current = null;
            long bytes = 0;
            while (true)
            {
                var f = Tokens(stream);
                if (f.Length == 1 && f[0] == "end_header") break;
                if (f.Length != 3) throw new InvalidDataException("Malformed compressed PLY header.");
                if (f[0] == "element")
                {
                    current = f[1] == "chunk" ? chunks : f[1] == "vertex" ? vertices : f[1] == "sh" ? sh : null;
                    if (current == null || current.Count != 0 ||
                        !int.TryParse(f[2], NumberStyles.None, CultureInfo.InvariantCulture, out current.Count) ||
                        current.Count <= 0)
                        throw new InvalidDataException($"Invalid compressed PLY element '{f[1]}'.");
                    current.Offset = bytes;
                    continue;
                }
                if (current == null || f[0] != "property")
                    throw new InvalidDataException("Expected compressed PLY property.");
                int index = -1;
                if (current == chunks && (f[1] == "float" || f[1] == "float32"))
                    index = Array.IndexOf(BoundsNames, f[2]);
                if (current == vertices && (f[1] == "uint" || f[1] == "uint32"))
                    index = Array.IndexOf(PackedNames, f[2]);
                if (current == sh && (f[1] == "uchar" || f[1] == "uint8") &&
                    f[2].StartsWith("f_rest_", StringComparison.Ordinal) &&
                    int.TryParse(f[2].Substring(7), NumberStyles.None, CultureInfo.InvariantCulture, out int coefficient) &&
                    coefficient < 45 && f[2] == "f_rest_" + coefficient.ToString(CultureInfo.InvariantCulture))
                    index = coefficient;
                if (index < 0 || current.Fields.Contains(index))
                    throw new InvalidDataException($"Unexpected or duplicate compressed PLY property '{f[2]}'.");
                current.Fields.Add(index);
                bytes += current.Count * (current == sh ? 1L : 4L);
            }

            int width = chunks.Fields.Count;
            if ((width != 12 && width != 18) || chunks.Fields.Exists(i => i >= width) ||
                vertices.Fields.Count != 4 || chunks.Count != 1 + (vertices.Count - 1) / ChunkSize)
                throw new InvalidDataException("Compressed PLY chunk layout does not match vertices.");
            int rest = sh.Fields.Count;
            if (sh.Count != 0 && (sh.Count != vertices.Count || (rest != 9 && rest != 24 && rest != 45) ||
                                  sh.Fields.Exists(i => i >= rest)))
                throw new InvalidDataException("Invalid compressed PLY spherical harmonic layout.");
            if (bytes != stream.Length - stream.Position)
                throw new InvalidDataException("Compressed PLY payload length does not match the header.");
            chunks.Offset += stream.Position;
            vertices.Offset += stream.Position;
            return sh.Count > 0;
        }

        private static float[] ReadBounds(BinaryReader reader, Element chunks)
        {
            var values = new float[chunks.Count * BoundsNames.Length];
            for (int start = 0; start < values.Length; start += BoundsNames.Length)
            {
                // Older files store RGB directly as UNORM8 without color bounds.
                values[start + 15] = values[start + 16] = values[start + 17] = 1f;
                foreach (int slot in chunks.Fields)
                {
                    float value = reader.ReadSingle();
                    if (float.IsNaN(value) || float.IsInfinity(value))
                        throw new InvalidDataException("Non-finite compressed PLY chunk bound.");
                    values[start + slot] = value;
                }
                for (int group = 0; group < 18; group += 6)
                for (int axis = 0; axis < 3; axis++)
                {
                    int index = start + group + axis;
                    float min = values[index], max = values[index + 3];
                    if (min > max) throw new InvalidDataException("Reversed compressed PLY chunk bounds.");
                    if (group == 6 && ((float)Math.Exp(min) <= 0 || float.IsInfinity((float)Math.Exp(max))))
                        throw new InvalidDataException("Unrepresentable compressed PLY scale.");
                }
            }
            return values;
        }

        // Interpolate in double so even opposite large finite endpoints cannot overflow.
        private static float Interpolate(float[] bounds, int axis, double t) =>
            (float)(bounds[axis] * (1 - t) + bounds[axis + 3] * t);

        private static Vector3 Unpack(float[] bounds, int start, uint word) =>
            new Vector3(Interpolate(bounds, start, (word >> 21) / 2047.0),
                        Interpolate(bounds, start + 1, ((word >> 11) & 1023) / 1023.0),
                        Interpolate(bounds, start + 2, (word & 2047) / 2047.0));

        private static double Component(uint word) => ((word & 1023) - 511.5) * (Math.Sqrt(2) / 1023);

        private static Quaternion DecodeRotation(uint word)
        {
            // The tag indexes the omitted positive largest component in PLY order WXYZ.
            double a = Component(word >> 20), b = Component(word >> 10), c = Component(word);
            double sum = a * a + b * b + c * c;
            // Each stored component may be half a quantization step away from a tie.
            double largest = Math.Max(a * a, Math.Max(b * b, c * c));
            if (sum + largest > 1 + 4.0 / 1023)
                throw new InvalidDataException("Invalid smallest-three compressed PLY rotation.");
            float missing = (float)Math.Sqrt(1 - sum);
            switch (word >> 30)
            {
                case 0: return new Quaternion((float)a, (float)b, (float)c, missing);
                case 1: return new Quaternion(missing, (float)b, (float)c, (float)a);
                case 2: return new Quaternion((float)b, missing, (float)c, (float)a);
                default: return new Quaternion((float)b, (float)c, missing, (float)a);
            }
        }
    }
}
