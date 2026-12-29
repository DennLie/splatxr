using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace SplatXR
{
    // Uncompressed Gaussian PLY. All scene transforms belong to the caller.
    internal static class QuestSourcePly
    {
        private const float C0 = 0.28209479177387814f;

        internal static int Read(Stream stream, Action<int> begin,
            Action<Vector3, Vector3, float, Vector3, Quaternion> add, Action<string> warning = null,
            Action<int, float[]> harmonics = null, Action<int, string> sogSidecar = null)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            if (begin == null) throw new ArgumentNullException(nameof(begin));
            if (add == null) throw new ArgumentNullException(nameof(add));
            if (!stream.CanRead || !stream.CanSeek)
                throw new ArgumentException("PLY import requires a readable, seekable stream.", nameof(stream));
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Expected a little-endian editor.");

            stream.Position = 0;
            var fields = new Dictionary<string, (int offset, string type)>(StringComparer.Ordinal);
            int count = Header(stream, fields, out int stride, out bool extraSH,
                sogSidecar != null, out string sogId);
            Field Require(string name)
            {
                if (!fields.TryGetValue(name, out var field))
                    throw new InvalidDataException($"Missing PLY vertex property '{name}'.");
                return new Field(name, field.offset, field.type);
            }

            Field x = Require("x"), y = Require("y"), z = Require("z");
            Field r = Require("f_dc_0"), g = Require("f_dc_1"), b = Require("f_dc_2");
            Field sx = Require("scale_0"), sy = Require("scale_1"), sz = Require("scale_2");
            Field qw = Require("rot_0"), qx = Require("rot_1"), qy = Require("rot_2"), qz = Require("rot_3");
            bool linear = fields.ContainsKey("opacity_linear");
            if (!linear && !fields.ContainsKey("opacity"))
                throw new InvalidDataException("Missing PLY vertex opacity or opacity_linear.");
            Field alpha = Require(linear ? "opacity_linear" : "opacity");

            long required = (long)count * stride, available = stream.Length - stream.Position;
            if (available < required)
                throw new InvalidDataException($"Truncated PLY vertex data. Expected {required} bytes, found {available}.");
            if (sogId != null && (extraSH || linear || stride != 56 || available != required))
                throw new InvalidDataException("A SOG sidecar requires the original DC-only PLY from SogToPly.");
            Field[] rest = null;
            float[] coefficients = null;
            if (harmonics != null && extraSH)
            {
                int n = 0;
                foreach (string key in fields.Keys)
                    if (key.StartsWith("f_rest_", StringComparison.Ordinal)) ++n;
                if (n != 0)
                {
                    if (n != 9 && n != 24 && n != 45)
                        throw new InvalidDataException("Expected 9, 24 or 45 f_rest_* fields for directional colors.");
                    rest = new Field[n];
                    for (int j = 0; j < n; ++j) rest[j] = Require("f_rest_" + j.ToString(CultureInfo.InvariantCulture));
                    coefficients = new float[45];
                    extraSH = false;
                }
            }
            begin(count);

            // Reuse a single row of R, G and B coefficients, padded with zeroes
            // up to degree three. The default path does not read any f_rest_*.
            int batch = Math.Min(count, Math.Max(1, 65536 / stride));
            byte[] data = new byte[batch * stride];
            int clamped = 0, index = 0;
            while (index < count)
            {
                int bytes = Math.Min(batch, count - index) * stride;
                for (int filled = 0; filled < bytes;)
                {
                    int n = stream.Read(data, filled, bytes - filled);
                    if (n == 0) throw new InvalidDataException($"Truncated PLY vertex {index + filled / stride + 1}.");
                    filled += n;
                }
                for (int p = 0; p < bytes; p += stride)
                {
                    ++index;
                    var center = new Vector3(x.Get(data, p, index), y.Get(data, p, index), z.Get(data, p, index));
                    var rgb = new Vector3(.5f + C0 * r.Get(data, p, index), .5f + C0 * g.Get(data, p, index),
                        .5f + C0 * b.Get(data, p, index));
                    var scale = new Vector3(sx.Scale(data, p, index), sy.Scale(data, p, index), sz.Scale(data, p, index));
                    double a = alpha.Number(data, p);
                    // A decompressed UNORM alpha of 0 or 1 has a logit of -Infinity or +Infinity.
                    if (!linear) a = 1.0 / (1.0 + Math.Exp(-a));
                    if (!double.IsFinite(a)) throw new InvalidDataException($"Non-finite PLY opacity at vertex {index}.");
                    if (linear && (a < 0 || a > 1))
                    {
                        a = a < 0 ? 0 : 1;
                        ++clamped;
                    }

                    // Normalize in double precision to handle both tiny and very large float rotations.
                    double w = qw.Get(data, p, index), i = qx.Get(data, p, index);
                    double j = qy.Get(data, p, index), k = qz.Get(data, p, index);
                    double length = Math.Sqrt(w * w + i * i + j * j + k * k);
                    if (length == 0) throw new InvalidDataException($"Zero PLY quaternion at vertex {index}.");
                    var rotation = new Quaternion((float)(i / length), (float)(j / length),
                        (float)(k / length), (float)(w / length));
                    add(center, rgb, (float)a, scale, rotation);
                    if (rest != null)
                    {
                        int width = rest.Length / 3;
                        for (int c = 0; c < 3; ++c)
                        for (int j0 = 0; j0 < width; ++j0)
                            coefficients[15 * c + j0] = rest[width * c + j0].Get(data, p, index);
                        harmonics(count, coefficients);
                    }
                }
            }
            if (sogId != null) sogSidecar(count, sogId);
            if (warning != null && (clamped > 0 || extraSH))
            {
                string text = clamped > 0 ? $"Clamped {clamped} opacity_linear values to [0, 1]." : "";
                if (extraSH) text += (clamped > 0 ? " " : "") +
                    "Higher-order spherical harmonics were omitted. RGB uses the DC coefficients only.";
                warning(text);
            }
            return count;
        }

        private readonly struct Field
        {
            private readonly string name;
            private readonly int offset;
            private readonly bool wide;

            public Field(string name, int offset, string type)
            {
                this.name = name;
                this.offset = offset;
                wide = type == "double" || type == "float64";
                if (!wide && type != "float" && type != "float32")
                    throw new InvalidDataException($"PLY vertex property '{name}' must be floating point, found '{type}'.");
            }

            public double Number(byte[] data, int p) => wide
                ? BitConverter.ToDouble(data, p + offset) : BitConverter.ToSingle(data, p + offset);

            public float Get(byte[] data, int p, int index)
            {
                float value = (float)Number(data, p);
                if (!float.IsFinite(value))
                    throw new InvalidDataException($"Invalid PLY '{name}' at vertex {index}. Expected a finite float.");
                return value;
            }

            public float Scale(byte[] data, int p, int index)
            {
                float value = (float)Math.Exp(Get(data, p, index));
                if (!float.IsFinite(value) || value <= 0)
                    throw new InvalidDataException($"PLY '{name}' at vertex {index} is outside the linear scale range.");
                return value;
            }
        }

        private static int Header(Stream stream, Dictionary<string, (int offset, string type)> fields,
            out int stride, out bool extraSH, bool readSidecar, out string sogId)
        {
            // A text reader may consume the beginning of the binary payload.
            var line = new StringBuilder();
            int remaining = 65536, count = 0;
            bool binary = false;
            string element = null;
            stride = 0;
            extraSH = false;
            sogId = null;
            for (int number = 1; ; ++number)
            {
                line.Clear();
                while (true)
                {
                    if (--remaining < 0) throw new InvalidDataException("PLY header exceeds 64 KiB.");
                    int value = stream.ReadByte();
                    if (value < 0) throw new InvalidDataException("Missing PLY end_header or newline.");
                    if (value == '\n') break;
                    line.Append((char)value);
                }
                string[] words = line.ToString().Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (number == 1)
                {
                    if (words.Length != 1 || words[0] != "ply") throw new InvalidDataException("Invalid PLY signature.");
                    continue;
                }
                if (readSidecar && words.Length >= 2 && words[0] == "obj_info" && words[1] == "SplatXR-SOGSH")
                {
                    if (sogId != null || words.Length != 4 || words[2] != "1" || words[3].Length != 64)
                        throw new InvalidDataException("Invalid or duplicate SOG sidecar declaration.");
                    sogId = words[3];
                    continue;
                }
                if (words.Length == 0 || words[0] == "comment" || words[0] == "obj_info") continue;
                if (words[0] == "format")
                {
                    if (binary || words.Length != 3 || words[1] != "binary_little_endian" || words[2] != "1.0")
                        throw new InvalidDataException("Expected a single binary_little_endian PLY 1.0 format.");
                    binary = true;
                    continue;
                }
                if (!binary) throw new InvalidDataException("Missing PLY format before element declarations.");
                if (words[0] == "element")
                {
                    if (words.Length != 3 || !int.TryParse(words[2], NumberStyles.None,
                        CultureInfo.InvariantCulture, out int size))
                        throw new InvalidDataException($"Invalid PLY element count on line {number}.");
                    element = words[1];
                    if (element == "vertex")
                    {
                        if (count != 0 || size == 0) throw new InvalidDataException("Expected one non-empty PLY vertex element.");
                        count = size;
                    }
                    else if (size > 0 && count == 0)
                        throw new InvalidDataException($"Expected PLY vertices before '{element}'. Unpack compressed PLY first.");
                    else if (size > 0 && element == "sh") extraSH = true;
                    continue;
                }
                if (words[0] == "property" && element != null)
                {
                    if (element != "vertex") continue; // Trailing elements are not consumed.
                    if (words.Length != 3 || words[1] == "list")
                        throw new InvalidDataException($"Expected a scalar PLY vertex property on line {number}.");
                    string name = words[2], type = words[1];
                    if (!fields.TryAdd(name, (stride, type)))
                        throw new InvalidDataException($"Duplicate PLY vertex property '{name}'.");
                    if (name.StartsWith("f_rest_", StringComparison.Ordinal)) extraSH = true;
                    stride += type switch
                    {
                        "char" or "uchar" or "int8" or "uint8" => 1,
                        "short" or "ushort" or "int16" or "uint16" => 2,
                        "int" or "uint" or "int32" or "uint32" or "float" or "float32" => 4,
                        "double" or "float64" or "int64" or "uint64" => 8,
                        _ => throw new InvalidDataException($"Unsupported PLY vertex type '{type}' on line {number}.")
                    };
                    continue;
                }
                if (words[0] == "end_header" && words.Length == 1)
                {
                    if (count == 0) throw new InvalidDataException("Missing PLY vertex element.");
                    return count;
                }
                throw new InvalidDataException($"Invalid PLY declaration on line {number}.");
            }
        }
    }
}
