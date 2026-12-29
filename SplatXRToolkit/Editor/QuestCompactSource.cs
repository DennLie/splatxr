using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace SplatXR
{
    // Editor only. TB29 v1 stores SOG rows in source order. TBSH29 v1 wraps
    // those rows with a half-precision SH3 palette and one byte per original.
    internal static class QuestCompactSource
    {
        private const int MaxBytes = 128 * 1024 * 1024, MaxCount = 9400000;
        private const int Outer = 28, Inner = 20, PaletteBytes = 256 * 45 * 2;
        private const int Tile = 16, Lanes = 4096, Slots = 4096;
        private const float C0 = .28209479177387814f;

        private static InvalidDataException Bad(string reason) =>
            new InvalidDataException("Invalid compact splat source. " + reason);

        private static uint Crc(byte[] bytes, int first, int end)
        {
            var table = new uint[256];
            for (uint i = 0; i < table.Length; ++i)
            {
                uint x = i;
                for (int j = 0; j < 8; ++j) x = (x >> 1) ^ ((x & 1) == 0 ? 0u : 0xedb88320u);
                table[i] = x;
            }
            uint crc = uint.MaxValue;
            for (int i = first; i < end; ++i) crc = table[(crc ^ bytes[i]) & 255] ^ (crc >> 8);
            return ~crc;
        }

        // The v1 encoder writes canonical, sorted, compact JSON. Accept only
        // its fixed grammar, with no recursive JSON, extra keys or file paths
        // interpreted from the attribution, changes or display name.
        private sealed class Header
        {
            private readonly string text;
            private int pos;
            internal readonly int Count;
            internal readonly int[] Bins = new int[4];
            internal readonly double[] Bounds = new double[6];
            internal readonly string Blue, ScaleZ;

            private bool Take(string token)
            {
                if (token.Length > text.Length - pos ||
                    string.CompareOrdinal(text, pos, token, 0, token.Length) != 0) return false;
                pos += token.Length;
                return true;
            }

            private void Need(string token)
            {
                if (!Take(token)) throw Bad("Unexpected v1 metadata at character " + pos + ".");
            }

            private void SkipString()
            {
                Need("\"");
                while (pos < text.Length)
                {
                    char c = text[pos++];
                    if (c == '"') return;
                    if (c < ' ') throw Bad("Control character in metadata.");
                    if (c != '\\') continue;
                    if (Take("u"))
                    {
                        for (int i = 0; i < 4; ++i)
                            if (pos == text.Length || !Uri.IsHexDigit(text[pos++])) throw Bad("Invalid Unicode escape.");
                    }
                    else if (pos == text.Length || "\"\\/bfnrt".IndexOf(text[pos++]) < 0)
                        throw Bad("Invalid metadata escape.");
                }
                throw Bad("Unterminated metadata string.");
            }

            private string Number(bool real)
            {
                int start = pos;
                if (real) Take("-");
                if (!Take("0")) Digits();
                if (real && Take(".")) Digits();
                if (real && (Take("e") || Take("E")))
                {
                    if (!Take("-")) Take("+");
                    Digits();
                }
                if (pos - start > 32) throw Bad("Metadata number too long.");
                return text.Substring(start, pos - start);
            }

            private void Digits()
            {
                int first = pos;
                while (pos < text.Length && text[pos] >= '0' && text[pos] <= '9') ++pos;
                if (first == pos) throw Bad("Expected metadata number.");
            }

            private int Integer(int min, int max)
            {
                if (!int.TryParse(Number(false), NumberStyles.None, CultureInfo.InvariantCulture, out int x) ||
                    x < min || x > max) throw Bad($"Expected an integer between {min} and {max}.");
                return x;
            }

            private string Predictor(bool color)
            {
                if (Take("0")) return "first";
                if (Take("1")) return "second";
                if (Take("\"mid\"")) return "mid";
                if (color && Take("\"green2red\"")) return "green2red";
                if (!color && Take("\"small\"")) return "small";
                throw Bad("Unsupported prediction mode.");
            }

            internal Header(byte[] bytes, int offset, int size)
            {
                try { text = new UTF8Encoding(false, true).GetString(bytes, offset, size); }
                catch (DecoderFallbackException) { throw Bad("Metadata is not UTF-8."); }
                Need("{\"attribution\":"); SkipString();
                Need(",\"bins\":[");
                for (int i = 0; i < 4; ++i)
                {
                    if (i > 0) Need(",");
                    Bins[i] = Integer(12, 256);
                }
                Need("],\"bounds\":[[");
                for (int i = 0; i < 6; ++i)
                {
                    if (i > 0) Need(i == 3 ? "],[" : ",");
                    if (!double.TryParse(Number(true), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
                        || !(Math.Abs(v) <= 40) || (i >= 3 && v < Bounds[i - 3])) throw Bad("Invalid spatial bounds.");
                    Bounds[i] = v;
                }
                Need("]],\"changes\":"); SkipString();
                Need(",\"count\":"); Count = Integer(1, MaxCount);
                Need(",\"name\":"); SkipString();
                Need(",\"predictive\":["); Blue = Predictor(true); Need(","); ScaleZ = Predictor(false);
                Need("],\"source_manifest\":\"");
                if (text.Length - pos != 66 || !QuestScenePackage.ValidId(text.Substring(pos, 64)))
                    throw Bad("Invalid source manifest digest.");
                pos += 64;
                Need("\"}");
            }
        }

        private sealed class Reader
        {
            private readonly byte[] data;
            private readonly int end, n;
            private int pos;
            private readonly uint[] state;
            private readonly uint[][] tables = new uint[15][];
            private readonly float[][] books = new float[4][];
            private readonly Header header;

            private int Take(int size)
            {
                if (size > end - pos) throw Bad("Truncated codebook, table or entropy stream.");
                pos += size;
                return pos - size;
            }

            // A lookup word contains an 8-bit symbol, frequency minus one
            // and cumulative start. Every context must span exactly 4096 slots.
            private uint[] Table(int contexts, int bins)
            {
                uint[] map = new uint[contexts * Slots];
                for (int c = 0; c < contexts; ++c)
                {
                    int start = 0;
                    for (int j = 0; j < bins; ++j)
                    {
                        int frequency = BitConverter.ToUInt16(data, Take(2));
                        if (frequency == 0) continue;
                        if (frequency > Slots - start) throw Bad("Frequency table overflow.");
                        uint entry = ((uint)j << 24) | ((uint)(frequency - 1) << 12) | (uint)start;
                        Array.Fill(map, entry, c * Slots + start, frequency);
                        start += frequency;
                    }
                    if (start != Slots) throw Bad("Incomplete frequency table.");
                }
                return map;
            }

            internal Reader(byte[] bytes, int first, int limit, Header meta)
            {
                data = bytes; pos = first; end = limit; n = meta.Count; header = meta;
                int[] k = meta.Bins;
                for (int group = 0; group < 4; ++group)
                {
                    var book = books[group] = new float[k[group]];
                    for (int i = 0; i < book.Length; ++i)
                    {
                        float x = BitConverter.ToSingle(data, Take(4));
                        bool valid = group == 0 ? Math.Abs(x) <= 1000 : group == 2 ? x >= -40 && x <= 20 : x >= 0 && x <= 255;
                        if (!valid || (i > 0 && x < book[i - 1])) throw Bad("Invalid or unordered codebook.");
                        book[i] = x;
                    }
                }
                tables[0] = Table(1,17);
                tables[1] = Table(17,17);
                tables[2] = Table(17 * 7,17);
                tables[3] = Table(17 * 7,17);
                tables[4] = Table(1,4);
                tables[5] = Table(1,k[0]);
                tables[6] = Table(Math.Min(32,k[0]),k[0]);
                tables[7] = Table(Math.Min(32,k[0]),k[0]);
                tables[8] = Table(1,k[1]);
                tables[9] = Table(17,k[2]);
                tables[10] = Table(Math.Min(32,k[2]),k[2]);
                tables[11] = Table(Math.Min(32,k[2]),k[2]);
                for (int i = 12; i < 15; ++i) tables[i] = Table(4,k[3]);
                state = new uint[Math.Min(n,Lanes)];
                for (int j = 0; j < state.Length; ++j)
                    if ((state[j] = BitConverter.ToUInt32(data, Take(4))) < 65536) throw Bad("Invalid rANS initial state.");
                if (((end - pos) & 1) != 0) throw Bad("Misaligned rANS words.");
            }

            private void Advance(int lane, uint next)
            {
                if (next < 65536) next = (next << 16) | BitConverter.ToUInt16(data, Take(2));
                if (next < 65536) throw Bad("Invalid rANS refill.");
                state[lane] = next;
            }

            private byte Symbol(int field, int row, int context)
            {
                int lane = row & (Lanes - 1);
                uint current = state[lane], slot = current & 4095;
                uint packed = tables[field][context * Slots + (int)slot];
                uint frequency = 1 + ((packed >> 12) & 4095);
                Advance(lane, (current >> 12) * frequency + (slot - (packed & 4095)));
                return (byte)(packed >> 24);
            }

            private ushort[][] Centers(byte[] tiles)
            {
                var result = new ushort[3][];
                var bits = new byte[3][];
                for (int axis = 0; axis < 3; ++axis)
                {
                    bits[axis] = new byte[n];
                    for (int i = 0; i < n; ++i)
                    {
                        int tile = tiles[i / Tile], context = tile;
                        if (axis != 0)
                        {
                            int previous = axis == 1 ? bits[0][i] : (bits[0][i] + bits[1][i]) / 2;
                            context = 7 * tile + Math.Min(6, Math.Max(0, previous - tile + 3));
                        }
                        bits[axis][i] = Symbol(1 + axis, i, context);
                    }
                    var column = result[axis] = new ushort[n];
                    int last = 0;
                    for (int i = 0; i < n; ++i)
                    {
                        int lane = i & (Lanes - 1), width = bits[axis][i];
                        uint current = state[lane];
                        int mask = (1 << width) - 1;
                        int z = mask + (int)(current & (uint)mask);
                        if (z > 65535) throw Bad("Spatial residual exceeds 16 bits.");
                        Advance(lane, current >> width);
                        last = (last + ((z >> 1) ^ -(z & 1))) & 65535;
                        column[i] = (ushort)last;
                    }
                }
                return result;
            }

            private static int Context(string mode, int first, int second, int k)
            {
                int x = mode == "first" ? first : mode == "second" ? second :
                    mode == "mid" ? (first + second) / 2 : mode == "small" ? Math.Min(first,second) :
                    Math.Max(0, Math.Min(k - 1, 2 * second - first));
                return x * Math.Min(k,32) / k;
            }

            private byte[] Field(int index, Func<int,int> context)
            {
                var symbols = new byte[n];
                for (int i = 0; i < n; ++i) symbols[i] = Symbol(index, i, context(i));
                return symbols;
            }

            private float[] Axis(int i)
            {
                var v = new float[65536];
                double lo = header.Bounds[i], range = header.Bounds[i+3] - lo;
                for (int j = 0; j < v.Length; ++j)
                {
                    double t = lo + range * j / 65535.0, a = Math.Abs(t);
                    double x = a < 1e-5 ? a * (1 + a * (.5 + a / 6)) : Math.Exp(a) - 1;
                    v[j] = (float)(t < 0 ? -x : x);
                }
                return v;
            }

            internal void Run(Action<int> begin, Action<Vector3,Vector3,float,Vector3,Quaternion> add,
                float[][] palette, Action<int,float[]> harmonics)
            {
                var tiles = new byte[(n + Tile - 1) / Tile];
                for (int i = 0; i < tiles.Length; ++i) tiles[i] = Symbol(0,i,0);
                var p = Centers(tiles);
                var omit = Field(4, i => 0);
                int kc = books[0].Length, ks = books[2].Length;
                var g = Field(5, i => 0);
                var r = Field(6, i => Context("second",0,g[i],kc));
                var b = Field(7, i => Context(header.Blue,r[i],g[i],kc));
                var a = Field(8, i => 0);
                var x = Field(9, i => tiles[i / Tile]);
                var y = Field(10, i => Context("first",x[i],0,ks));
                var z = Field(11, i => Context(header.ScaleZ,x[i],y[i],ks));
                var u = Field(12, i => omit[i]);
                var v = Field(13, i => omit[i]);
                var w = Field(14, i => omit[i]);
                if (pos != end || Array.Exists(state, value => value != 65536))
                    throw Bad("Trailing data or incorrect rANS final state.");

                var q = Array.ConvertAll(books[3], f => (f / 255.0 - .5) * Math.Sqrt(2));
                double Remaining(int i) => 1.0 - (q[u[i]] * q[u[i]] + q[v[i]] * q[v[i]] + q[w[i]] * q[w[i]]);
                for (int i = 0; i < n; ++i)
                    if (!(Remaining(i) > 0)) throw Bad($"Impossible rotation at splat {i + 1}.");

                // Validate the entire stream before handing any row to the baker.
                var px = Axis(0); var py = Axis(1); var pz = Axis(2);
                var rgb = Array.ConvertAll(books[0], f => .5f + C0 * f);
                var sigma = Array.ConvertAll(books[2], f => (float)Math.Exp(f));
                begin(n);
                for (int i = 0; i < n; ++i)
                {
                    var center = new Vector3(px[p[0][i]], py[p[1][i]], pz[p[2][i]]);
                    var color = new Vector3(rgb[r[i]], rgb[g[i]], rgb[b[i]]);
                    var scale = new Vector3(sigma[x[i]], sigma[y[i]], sigma[z[i]]);
                    float j = (float)q[u[i]], k = (float)q[v[i]], l = (float)q[w[i]], m = (float)Math.Sqrt(Remaining(i));
                    // Insert the omitted component in WXYZ order, then convert to Unity XYZW.
                    var rotation = omit[i] == 0 ? new Quaternion(j,k,l,m) : omit[i] == 1 ? new Quaternion(m,k,l,j) :
                        omit[i] == 2 ? new Quaternion(k,m,l,j) : new Quaternion(k,l,m,j);
                    add(center, color, books[1][a[i]] / 255f, scale, rotation);
                    if (palette != null && harmonics != null) harmonics(n, palette[data[end + PaletteBytes + i]]);
                }
            }
        }

        internal static void Read(Stream stream, bool directional, Action<int> begin,
            Action<Vector3,Vector3,float,Vector3,Quaternion> add, Action<int,float[]> harmonics = null,
            Action<string> warning = null)
        {
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Little-endian editor required.");
            if (stream == null || !stream.CanRead || !stream.CanSeek || stream.Position != 0)
                throw new ArgumentException("Expected a readable compact file at position zero.");
            long length = stream.Length;
            if (length < Outer + Inner) throw Bad("File is too short for compact v1 data.");
            if (length > MaxBytes) throw Bad("File exceeds the 128 MiB limit.");
            var data = new byte[(int)length];
            for (int p = 0; p < data.Length;)
            {
                int got = stream.Read(data, p, data.Length - p);
                if (got <= 0 || got > data.Length - p) throw Bad("Truncated input.");
                p += got;
            }
            int start = directional ? Outer : 0;
            int size = directional ? BitConverter.ToInt32(data,8) : data.Length;
            if (directional)
            {
                if (Encoding.ASCII.GetString(data,0,8) != "TBSH29\u0001\0" || BitConverter.ToInt32(data,12) != 8)
                    throw Bad("Expected a v1 .tbsh with 8-bit SH3 indices.");
                int labels = BitConverter.ToInt32(data,20);
                if (size < Inner || size > MaxBytes) throw Bad("Invalid embedded TB29 size.");
                if (BitConverter.ToInt32(data,16) != PaletteBytes) throw Bad("Expected 256 SH3 palette entries.");
                if (labels < 1 || labels > MaxCount) throw Bad("Invalid SH label count.");
                if (Outer + (long)size + PaletteBytes + labels != data.Length)
                    throw Bad("SH wrapper length mismatch. Check for truncation or trailing data.");
                if (Crc(data,Outer,data.Length) != BitConverter.ToUInt32(data,24)) throw Bad("SH checksum mismatch.");
            }
            int end = start + size, metaBytes = BitConverter.ToInt32(data,start+8);
            if (Encoding.ASCII.GetString(data,start,8) != "TB29\u0001\0\0\0") throw Bad("Expected a v1 TB29 header.");
            if (BitConverter.ToInt32(data,start+12) != size - Inner) throw Bad("TB29 body length mismatch.");
            if (metaBytes < 1 || metaBytes > 16384 || metaBytes > size - Inner)
                throw Bad("Invalid metadata length. Expected up to 16 KiB within the body.");
            if (Crc(data,start+Inner,end) != BitConverter.ToUInt32(data,start+16)) throw Bad("Base checksum mismatch.");
            var meta = new Header(data,start+Inner,metaBytes);
            QuestScenePackage.RecordCount(meta.Count);
            float[][] palette = null;
            if (directional)
            {
                if (meta.Count != BitConverter.ToInt32(data,20)) throw Bad("SH label count mismatch.");
                palette = new float[256][];
                for (int i = 0; i < 256; ++i)
                {
                    palette[i] = new float[45];
                    for (int j = 0; j < 45; ++j)
                    {
                        float value = Mathf.HalfToFloat(BitConverter.ToUInt16(data,end + 2 * (45*i + j)));
                        if (!(Math.Abs(value) <= 127f)) throw Bad("Invalid SH coefficient.");
                        palette[i][(j % 3) * 15 + j / 3] = value;
                    }
                }
            }
            new Reader(data,start+Inner+metaBytes,end,meta).Run(begin,add,palette,harmonics);
            if (directional && harmonics == null) warning?.Invoke("Enable Directional Colors to include the embedded SH3 palette.");
        }
    }
}
