using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Threading;

namespace SplatXR
{
    // One optional SXRB v1 companion for both QuestBrushLayer and QuestWingLayer.
    // Read the final scene after all calibration. No source importer, camera, GPU or random state.
    public static class QuestBrushBaker
    {
        public readonly struct Result
        {
            public readonly string File, SceneId, PayloadSha256, ArchiveSha256;
            public readonly int Count, StoredBytes, Ground, Body, Detail;

            internal Result(string path, string id, string payload, string archive, int size, int[] counts)
            {
                File = path;
                SceneId = id;
                PayloadSha256 = payload;
                ArchiveSha256 = archive;
                StoredBytes = size;
                Ground = counts[0];
                Body = counts[1];
                Detail = counts[2];
                Count = Ground + Body + Detail;
            }
        }

        /// <summary>
        /// Prepare optional surface anchors next to a verified raw or portable Quest scene.
        /// The scene must already have its final orientation and scale. The output uses
        /// the same name with an .sxrb extension and cannot overwrite a previous export.
        /// Enable isolatedObject for a scan of a single subject.
        /// </summary>
        public static Result Export(string source, Action<string, float> progress = null,
            CancellationToken token = default, int maxAnchors = 32768, bool isolatedObject = false)
        {
            token.ThrowIfCancellationRequested();
            string path = Path.GetFullPath(source);
            string name = Path.GetFileName(path);
            if (!QuestSceneLibrary.ValidName(name) || string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name)))
                throw new ArgumentException("Select a prepared .sxrq scene.", nameof(source));
            string folder = Path.GetDirectoryName(path);
            string destination = Path.ChangeExtension(path, ".sxrb");
            string companion = Path.GetFileName(destination);
            void CheckNames()
            {
                QuestSceneLibrary.CheckFolder(folder);
                bool found = false;
                foreach (string entry in Directory.EnumerateFileSystemEntries(folder))
                {
                    token.ThrowIfCancellationRequested();
                    string sibling = Path.GetFileName(entry);
                    if (string.Equals(sibling, companion, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Brush destination already exists. Choose a separate copy of the scene.");
                    if (!string.Equals(sibling, name, StringComparison.OrdinalIgnoreCase)) continue;
                    if (sibling != name || found)
                        throw new IOException("Select the exact, unambiguous scene name.");
                    found = true;
                }
                if (!found) throw new FileNotFoundException("Missing prepared scene.", path);
            }

            CheckNames();
            var stamp = new FileInfo(path);
            long length = stamp.Length, modified = stamp.LastWriteTimeUtc.Ticks;
            using var input = QuestSceneFiles.OpenFile(path, token);
            string part = Path.Combine(folder, "." + Guid.NewGuid().ToString("N") + ".part");
            bool created = false;
            try
            {
                Result result;
                using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    created = true;
                    result = Bake(input, output, progress, token, maxAnchors, isolatedObject, destination);
                }
                CheckNames();
                stamp.Refresh();
                if (stamp.Length != length || stamp.LastWriteTimeUtc.Ticks != modified ||
                    (stamp.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new IOException("Source changed during brush preparation.");
                token.ThrowIfCancellationRequested();
                File.Move(part, destination);
                created = false;
                return result;
            }
            finally
            {
                if (created) File.Delete(part);
            }
        }

        // Input is the stream returned by QuestSceneFiles.OpenFile or QuestSceneCompression.OpenRead.
        // Caller owns both streams. Only publish the new output after this method returns successfully.
        internal static Result Bake(Stream input, Stream output, Action<string, float> progress = null,
            CancellationToken token = default, int maxAnchors = 32768, bool isolatedObject = false, string path = null)
        {
            if (maxAnchors < 1 || maxAnchors > QuestBrushArchive.MaxAnchors)
                throw new ArgumentOutOfRangeException(nameof(maxAnchors));
            if (input == null || !input.CanRead) throw new ArgumentException("Expected a readable scene.", nameof(input));
            if (output == null || !output.CanWrite || !output.CanRead || !output.CanSeek ||
                output.Position != 0 || output.Length != 0 || ReferenceEquals(input, output))
                throw new ArgumentException("Provide a new, empty, seekable read/write stream.", nameof(output));

            void Report(string title, float fraction)
            {
                token.ThrowIfCancellationRequested();
                progress?.Invoke(title, fraction);
                token.ThrowIfCancellationRequested();
            }
            Report("Checking prepared scene", 0);
            var scene = QuestScenePackage.Read(input, token);
            Report("Measuring original splats", .18f);
            var field = new Field(scene, isolatedObject, maxAnchors, token);
            Report("Ordering surface samples", .24f);
            field.Order();
            for (int level = 0; level < 3; ++level)
            {
                string title = level == 0 ? "Ground" : level == 1 ? "Body" : "Detail";
                float start = .32f + .2f * level;
                Report(title + " surface coverage", start);
                field.Choose(level);
                Report(title + " stroke directions", start + .13f);
                field.Paint(level);
            }
            Report("Writing brush companion", .93f);
            int count = field.Count;
            if (count < 1) throw new InvalidDataException("No visible surface for brush anchors.");
            const int stride = QuestBrushAnchor.Stride, block = 8192;
            using var hash = SHA256.Create();
            byte[] digest = hash.ComputeHash(field.Rows, 0, count * stride);
            var header = new byte[80];
            Int(header, 0, 0x42525853);
            Int(header, 4, 1);
            Int(header, 8, count);
            Int(header, 12, stride);
            for (int i = 0; i < 32; ++i) header[16 + i] = Convert.ToByte(scene.ContentId.Substring(2 * i, 2), 16);
            digest.CopyTo(header, 48);
            output.Write(header, 0, header.Length);
            // SXRB v1 explicitly supports uncompressed blocks. Keep archival bytes repeatable
            // across editor compression libraries, including signed zeros and all seed patterns.
            for (int first = 0; first < count; first += block)
            {
                token.ThrowIfCancellationRequested();
                int bytes = Math.Min(block, count - first) * stride;
                Int(header, 0, bytes);
                output.Write(header, 0, 4);
                output.Write(field.Rows, first * stride, bytes);
            }
            output.Flush();
            Report("Verifying brush anchors", .97f);
            output.Position = 0;
            string Hex(byte[] value) => BitConverter.ToString(value).Replace("-", "").ToLowerInvariant();
            var result = new Result(path, scene.ContentId, Hex(digest), Hex(hash.ComputeHash(output)),
                checked((int)output.Length), field.Counts);
            output.Position = 0;
            var verified = QuestBrushSet.Read(output, result.StoredBytes, result.SceneId, result.PayloadSha256,
                result.ArchiveSha256, count, Math.Min(count, 32768), cancellation: token);
            if (verified.SourceCount != count || output.Position != output.Length)
                throw new InvalidDataException("Brush verification failed.");
            Report("Verified brush companion", 1f);
            return result;
        }

        static void Int(byte[] b, int i, int value) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(i), value);
        static void Float(byte[] b, int i, float value) => Int(b, i, BitConverter.SingleToInt32Bits(value));
        static float Sat(float value) => Math.Max(0, Math.Min(1, value));
        static byte Byte(float value) => (byte)(Sat(value) * 255f + .5f);
        static void Pack(byte[] b, int i, Vector3 rgb, float a)
        {
            b[i] = Byte(rgb.X);
            b[i + 1] = Byte(rgb.Y);
            b[i + 2] = Byte(rgb.Z);
            b[i + 3] = Byte(a);
        }

        static uint Mix(uint value)
        {
            unchecked
            {
                value ^= value >> 16;
                value *= 0x7feb352du;
                value ^= value >> 15;
                value *= 0x846ca68bu;
                return value ^ (value >> 16);
            }
        }

        // Independent, deterministic races for representative selection, cell selection and grain.
        static double Unit(uint hash) => (hash + .5) / 4294967296.0;
        static Vector3 Position(in QuestPackedSplatData p) => new Vector3(p.Center.x, p.Center.y, p.Center.z);
        static Vector3 Color(in QuestPackedSplatData p) => new Vector3(Sat(Half(p.RedGreen)),
            Sat(Half(p.RedGreen >> 16)), Sat(Half(p.BlueOpacity)));

        // The SDK validates all packed half values as finite, including the three shared scale bits.
        static float Half(uint bits)
        {
            int e = (int)(bits >> 10) & 31;
            int m = (int)(bits & 1023);
            float value = e == 0 ? m * (1f / 16777216) :
                BitConverter.Int32BitsToSingle(((e + 112) << 23) | (m << 13));
            return (bits & 32768) == 0 ? value : -value;
        }

        // C = L L^T. The norm of L's cofactors measures surface area even for a flat splat.
        readonly struct Shape
        {
            readonly double a, b, c, d, e, f;
            internal readonly double Area, Trace;
            internal Shape(in QuestPackedSplatData p)
            {
                int bin = (int)(((p.L00L10 >> 15) & 1) | ((p.L11L20 >> 14) & 2) | ((p.L22L21 >> 13) & 4));
                double scale = BitConverter.Int32BitsToSingle((127 + 18 * bin - 72) << 23);
                a = Half(p.L00L10 & 32767) * scale;
                b = Half(p.L00L10 >> 16) * scale;
                c = Half(p.L11L20 & 32767) * scale;
                d = Half(p.L11L20 >> 16) * scale;
                e = Half(p.L22L21 & 32767) * scale;
                f = Half(p.L22L21 >> 16) * scale;
                Trace = a * a + b * b + c * c + d * d + e * e + f * f;
                double t = b * f - d * c;
                Area = Math.Sqrt(a * a * (c * c + f * f + e * e) + t * t + (b * b + c * c) * e * e);
            }

            internal void AddTo(ref Frame frame)
            {
                if (Trace <= 0) return;
                double scale = .42 / Trace;
                frame.XX += scale * a * a;
                frame.XY += scale * a * b;
                frame.XZ += scale * a * d;
                frame.YY += scale * (b * b + c * c);
                frame.YZ += scale * (b * d + c * f);
                frame.ZZ += scale * (d * d + e * e + f * f);
            }
        }

        // Combine the actual ellipsoid with the colour-coherent surface neighbourhood.
        // Power iteration on the moment matrix follows the longest direction. On the
        // cofactor matrix it follows the normal. Provide a stable frame at rank loss.
        struct Frame
        {
            internal double XX, XY, XZ, YY, YZ, ZZ;
            internal void Add(Vector3 delta, double w)
            {
                XX += w * delta.X * delta.X;
                XY += w * delta.X * delta.Y;
                XZ += w * delta.X * delta.Z;
                YY += w * delta.Y * delta.Y;
                YZ += w * delta.Y * delta.Z;
                ZZ += w * delta.Z * delta.Z;
            }

            static Vector3 Longer(Vector3 a, Vector3 b) => a.LengthSquared() >= b.LengthSquared() ? a : b;
            static Vector3 UnitOr(Vector3 a, Vector3 fallback) =>
                a.LengthSquared() > 1e-14f ? Vector3.Normalize(a) : fallback;
            static Vector3 Axis(Vector3 x, Vector3 y, Vector3 z, Vector3 fallback)
            {
                Vector3 v = UnitOr(Longer(x, Longer(y, z)), fallback);
                for (int i = 0; i < 4; ++i) v = UnitOr(v.X * x + v.Y * y + v.Z * z, v);
                return v;
            }

            internal Vector3 Tangent(Vector3 outward, out float shade)
            {
                var x = new Vector3((float)XX, (float)XY, (float)XZ);
                var y = new Vector3((float)XY, (float)YY, (float)YZ);
                var z = new Vector3((float)XZ, (float)YZ, (float)ZZ);
                var axis = Axis(x, y, z, Vector3.UnitX);
                var up = Math.Abs(axis.Y) < .85f ? Vector3.UnitY : Vector3.UnitZ;
                var fallback = Vector3.Normalize(Vector3.Cross(axis, up));
                var normal = Axis(Vector3.Cross(y, z), Vector3.Cross(z, x), Vector3.Cross(x, y), fallback);
                normal = UnitOr(normal - Vector3.Dot(normal, axis) * axis, fallback);
                if (Vector3.Dot(normal, outward) < 0) normal = -normal;
                shade = .5f + .5f * Vector3.Dot(normal, new Vector3(-.31f, .81f, -.49f));
                if (Vector3.Dot(axis, new Vector3(.82f, .44f, .36f)) < 0) axis = -axis;
                return axis;
            }
        }

        // Bound memory independently of the number of occupied cells. The largest
        // (least deserving) exponential-race key stays at the root until displaced.
        readonly struct Pick : IComparable<Pick>
        {
            internal readonly int At;
            internal readonly float Coverage, Contrast;
            readonly double key;
            internal Pick(int at, double score, double coverage, float contrast)
            {
                At = at;
                key = score;
                Coverage = (float)coverage;
                Contrast = contrast;
            }
            public int CompareTo(Pick other) => At.CompareTo(other.At);
            bool Worse(Pick other) => key > other.key || (key == other.key && At > other.At);
            internal void Offer(Pick[] heap, ref int length, int limit)
            {
                if (length < limit)
                {
                    int at = length++;
                    while (at > 0 && Worse(heap[(at - 1) / 2]))
                    {
                        heap[at] = heap[(at - 1) / 2];
                        at = (at - 1) / 2;
                    }
                    heap[at] = this;
                    return;
                }
                if (!heap[0].Worse(this)) return;
                int root = 0;
                for (int child = 1; child < length; child = 2 * root + 1)
                {
                    if (child + 1 < length && heap[child + 1].Worse(heap[child])) ++child;
                    if (!heap[child].Worse(this)) break;
                    heap[root] = heap[child];
                    root = child;
                }
                heap[root] = this;
            }
        }

        sealed class Field
        {
            const int Bits = 13, IdBits = 24;
            readonly QuestPackedSplatData[] records;
            readonly bool isolated;
            readonly CancellationToken token;
            readonly int originals, budget;
            readonly ulong[] order;
            readonly bool[] used;
            readonly Pick[] picks;
            readonly Vector3 center;
            readonly double radius;
            readonly uint salt;
            int depth, picked;
            double step;
            internal readonly byte[] Rows;
            internal readonly int[] Counts = new int[3];
            internal int Count { get; private set; }

            static bool Visible(in QuestPackedSplatData r) => (r.BlueOpacity >> 16) >= 0x1c05u;

            internal Field(QuestScenePackage scene, bool solo, int limit, CancellationToken cancellation)
            {
                records = scene.Records;
                originals = scene.OriginalCount;
                isolated = solo;
                token = cancellation;
                salt = Convert.ToUInt32(scene.ContentId.Substring(0, 8), 16);
                int active = 0;
                for (int i = 0; i < originals; ++i)
                {
                    if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
                    if (Visible(records[i])) ++active;
                }
                if (active == 0) throw new InvalidDataException("No visible originals for brush anchors.");
                order = new ulong[active];
                used = new bool[originals];
                budget = Math.Min(active, limit);
                picks = new Pick[budget];
                Rows = new byte[budget * QuestBrushAnchor.Stride];

                // Robust spatial scale, independent of the model's translation and units.
                // Evenly sample the complete spatial order, including the back of the subject.
                int samples = Math.Min(active, 8192);
                var x = new float[samples];
                var y = new float[samples];
                var z = new float[samples];
                var distance = new double[samples];
                int seen = 0, filled = 0;
                double surface = 0;
                for (int i = 0; i < originals && filled < samples; ++i)
                {
                    if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
                    if (!Visible(records[i]) || seen++ != ((2L * filled + 1) * active) / (2L * samples)) continue;
                    Vector3 p = Position(records[i]);
                    x[filled] = p.X;
                    y[filled] = p.Y;
                    z[filled] = p.Z;
                    distance[filled++] = i;
                    surface = Math.Max(surface, new Shape(records[i]).Trace);
                }
                Array.Sort(x);
                Array.Sort(y);
                Array.Sort(z);
                center = new Vector3(x[samples / 2], y[samples / 2], z[samples / 2]);
                for (int i = 0; i < samples; ++i)
                {
                    Vector3 d = Position(records[(int)distance[i]]) - center;
                    distance[i] = (double)d.X * d.X + (double)d.Y * d.Y + (double)d.Z * d.Z;
                }
                Array.Sort(distance);
                double squared = distance[(samples - 1) * 9 / 10];
                if (squared <= 0) squared = Math.Max(distance[samples - 1], 16 * surface);
                if (!(squared > 0) || squared > 1e39)
                    throw new InvalidDataException("Cannot determine a finite brush scale from the scene.");
                radius = Math.Sqrt(squared);
            }

            // 3 x 13 spatial bits, followed by the unique original's 24-bit slot.
            // Keep the central six radii linear and compress the two outlier tails.
            ulong Axis(double coordinate)
            {
                double d = coordinate / radius;
                if (d > 3) d = 4 - 1 / (d - 2);
                if (d < -3) d = -4 - 1 / (d + 2);
                ulong v = (ulong)Math.Min(8191, Math.Max(0, (d + 4) * 1024));
                v = (v | v << 16) & 0x001f0000ff0000ffUL;
                v = (v | v << 8) & 0x100f00f00f00f00fUL;
                v = (v | v << 4) & 0x10c30c30c30c30c3UL;
                return (v | v << 2) & 0x1249249249249249UL;
            }

            internal void Order()
            {
                int next = 0;
                for (int i = 0; i < originals; ++i)
                {
                    if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
                    if (!Visible(records[i])) continue;
                    var point = Position(records[i]) - center;
                    ulong cell = Axis(point.X) | Axis(point.Y) << 1 | Axis(point.Z) << 2;
                    order[next++] = cell << IdBits | (uint)i;
                }
                Array.Sort(order);
                token.ThrowIfCancellationRequested();
            }

            int Id(int at) => (int)(order[at] & 0xffffff);
            int Shift => IdBits + 3 * (Bits - depth);

            bool Enough(int target)
            {
                ulong last = ulong.MaxValue;
                int shift = Shift;
                for (int i = 0; i < order.Length; ++i)
                {
                    if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
                    ulong cell = order[i] >> shift;
                    if (last == cell || used[Id(i)]) continue;
                    if (--target == 0) return true;
                    last = cell;
                }
                return false;
            }

            internal void Choose(int level)
            {
                picked = 0;
                int cumulative = level == 0 ? (budget + 4) / 5 : level == 1 ? (11 * budget + 10) / 20 : budget;
                int limit = cumulative - Count;
                if (limit <= 0) return;
                depth = Math.Max(depth + 1, (isolated ? 6 : 7) + level);
                int target = Math.Min(order.Length - Count, limit + limit / 3);
                while (depth < 10 + level && !Enough(target)) ++depth;
                step = 8 * radius / (1 << depth);
                uint stream = Mix(salt ^ (uint)level);
                int shift = Shift;
                for (int first = 0; first < order.Length;)
                {
                    int next = first;
                    ulong cell = order[first] >> shift;
                    Vector3 sum = Vector3.Zero;
                    double mass = 0, coverage = 0, sum2 = 0, best = double.MaxValue;
                    int at = -1;
                    do
                    {
                        if ((next & 8191) == 0) token.ThrowIfCancellationRequested();
                        int id = Id(next);
                        ref readonly var record = ref records[id];
                        float alpha = Half(record.BlueOpacity >> 16);
                        var shape = new Shape(record);
                        double opacity = Math.Min(1, alpha * 3.25 * shape.Area / (step * step));
                        if (alpha < .72f && shape.Trace > .0625 * radius * radius) opacity *= .03;
                        // Thin wires may have zero area. Give them a small, bounded vote.
                        opacity = Math.Max(opacity, .002 * alpha);
                        double weight = Math.Sqrt(opacity) * (.22 + .78 * Math.Sqrt(alpha));
                        Vector3 pigment = Color(record);
                        sum += (float)weight * pigment;
                        sum2 += weight * pigment.LengthSquared();
                        mass += weight;
                        coverage += opacity;
                        if (!used[id])
                        {
                            double rank = -Math.Log(Unit(Mix((uint)id ^ stream))) / weight;
                            if (rank < best) { best = rank; at = next; }
                        }
                        ++next;
                    } while (next < order.Length && order[next] >> shift == cell);
                    first = next;
                    if (at < 0) continue;
                    Vector3 mean = sum / (float)mass;
                    float salience = Sat(3.5f * (float)Math.Sqrt(Math.Max(0, sum2 / mass - mean.LengthSquared())));
                    float chroma = Math.Max(mean.X, Math.Max(mean.Y, mean.Z)) - Math.Min(mean.X, Math.Min(mean.Y, mean.Z));
                    double gain = (.075 + Math.Min(coverage, 3)) * (1 + (.5 + level) * salience);
                    if (level == 2) gain *= .22 + salience + .35 * chroma;
                    uint seed = Mix((uint)Id(at) ^ stream ^ 0xa01861fbu);
                    new Pick(at, -Math.Log(Unit(seed)) / gain, coverage, salience).Offer(picks, ref picked, limit);
                }
                Array.Sort(picks, 0, picked);
            }

            // Stay on the chosen original's exact centre. The neighbourhood only
            // supplies the ground colour, edge accent and directional evidence.
            internal void Paint(int level)
            {
                for (int i = 0; i < picked; ++i)
                {
                    if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                    Pick pick = picks[i];
                    int id = Id(pick.At);
                    used[id] = true;
                    ref readonly var record = ref records[id];
                    var p = Position(record);
                    var rgb = Color(record);
                    var frame = new Frame();
                    new Shape(record).AddTo(ref frame);
                    float mass = 1, difference = 0;
                    var sum = rgb;
                    int stop = Math.Min(order.Length, pick.At + 25);
                    for (int j = Math.Max(0, pick.At - 24); j < stop; ++j)
                    {
                        if (j == pick.At) continue;
                        ref readonly var neighbor = ref records[Id(j)];
                        Vector3 d = (Position(neighbor) - p) / (float)step;
                        float r2 = d.LengthSquared();
                        if (!(r2 < 6.25f)) continue;
                        Vector3 neighborRgb = Color(neighbor);
                        float delta = (rgb - neighborRgb).LengthSquared();
                        float w = Half(neighbor.BlueOpacity >> 16) / ((1 + 1.8f * r2) * (1 + 10 * delta));
                        frame.Add(d, w / (.035 + r2));
                        sum += w * neighborRgb;
                        mass += w;
                        difference += w * delta;
                    }
                    Vector3 ground = sum / mass;
                    Vector3 pigment = level == 0 ? Vector3.Lerp(rgb, ground, .40f) :
                        rgb + (level == 1 ? .35f : .60f) * (rgb - ground);
                    Vector3 tangent = frame.Tangent(isolated ? p - center : center - p, out float shade);
                    uint seed = Mix((uint)id ^ salt ^ 0x371af619u);
                    float size = (float)(step * (.86 + .33 * Unit(Mix(seed))));
                    if (!(size > 0) || !float.IsFinite(size * size))
                        throw new InvalidDataException("Invalid brush size. Rescale the scene and bake again.");
                    float edge = Sat(pick.Contrast + 6 * (float)Math.Sqrt(difference / mass));
                    float opacity = Math.Clamp(1 - (float)Math.Exp(-3.2 * pick.Coverage), .12f, .98f);
                    if (level == 1) opacity *= .77f + .22f * edge;
                    if (level == 2) opacity *= .30f + .68f * edge;
                    int at = Count++ * QuestBrushAnchor.Stride;
                    Float(Rows, at, p.X);
                    Float(Rows, at + 4, p.Y);
                    Float(Rows, at + 8, p.Z);
                    Float(Rows, at + 12, size);
                    Pack(Rows, at + 16, pigment, opacity);
                    Pack(Rows, at + 20, ground, .5f * level);
                    Pack(Rows, at + 24, .5f * (tangent + Vector3.One), shade);
                    Int(Rows, at + 28, unchecked((int)seed));
                }
                Counts[level] = picked;
            }
        }
    }
}
