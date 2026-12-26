using System;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;

namespace SplatXR
{
    internal static partial class QuestAnchorFit
    {
        internal sealed class ColorResult
        {
            public ushort[] Rgb;
            public float[] Support;
            public double Before, After;
            public int Changed, Grid, Poses, Hits;
        }

        // Combine repeated observations of a proxy by visible contribution.
        // Work in linear light and quantize only the final shared palette.
        internal sealed class ProxyPalette
        {
            readonly int originals;
            readonly Vector4[] sums;

            public ProxyPalette(int originalCount)
            {
                originals = originalCount;
                sums = new Vector4[Total(originalCount) - originalCount];
            }

            public void Include(ReadOnlySpan<byte> raw, int[] ids, ColorResult fit, CancellationToken token)
            {
                if (fit.After >= fit.Before || fit.Changed == 0) return;
                var records = MemoryMarshal.Cast<byte, Record>(raw);
                for (int i = 0; i < ids.Length; ++i)
                {
                    if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
                    int id = ids[i];
                    float w = fit.Support[i];
                    if (id < originals || w <= 1e-6f) continue;
                    int first = 3 * i;
                    Vector3 c = new Vector3(Channel(Half[fit.Rgb[first]]), Channel(Half[fit.Rgb[first + 1]]),
                        Channel(Half[fit.Rgb[first + 2]]));
                    Vector3 change = c - FitColor(records[id]);
                    sums[id - originals] += new Vector4(change * w, w);
                }
            }

            public ushort[] Finish(ReadOnlySpan<byte> raw, out int changed, CancellationToken token)
            {
                var records = MemoryMarshal.Cast<byte, Record>(raw);
                var colors = new ushort[3 * sums.Length];
                changed = 0;
                for (int i = 0; i < sums.Length; ++i)
                {
                    if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
                    ref readonly var r = ref records[i + originals];
                    Vector4 v = sums[i];
                    if (v.W > 0) v /= v.W;
                    ushort red = Adjust(r.R, v.X), green = Adjust(r.G, v.Y), blue = Adjust(r.B, v.Z);
                    if (red != r.R || green != r.G || blue != r.B) ++changed;
                    colors[3 * i] = red;
                    colors[3 * i + 1] = green;
                    colors[3 * i + 2] = blue;
                }
                return colors;
            }
        }

        // The fit uses the same gamma-to-linear polynomial as the runtime shader.
        // Keep HDR channels in the image formation, but never modify their codes.
        static float Channel(float c) => c * (c * (c * .305306011f + .682171111f) + .012522878f);

        static Vector3 FitColor(in Record r) =>
            new Vector3(Channel(Half[r.R]), Channel(Half[r.G]), Channel(Half[r.B]));

        static float DeltaLimit(ushort value, float limit)
        {
            if (value >= 0x3c01) return 0;
            float v = Half[value];
            return Channel(Clamp(v + limit)) - Channel(v);
        }

        static ushort Adjust(ushort value, float delta)
        {
            if (value >= 0x3c01 || delta == 0) return value;
            float target = Clamp(Channel(Half[value]) + delta);
            int low = 0, high = 0x3c00;
            while (low + 1 < high)
            {
                int mid = (low + high) / 2;
                if (Channel(Half[mid]) <= target) low = mid;
                else high = mid;
            }
            return (ushort)(target - Channel(Half[low]) <= Channel(Half[high]) - target ? low : high);
        }

        // Each nonnegative ray represents a fixed, front-to-back contribution.
        // A negative entry starts the contribution list of one spatial slot.
        readonly struct Hit
        {
            public readonly int Ray;
            public readonly float Weight;
            public Hit(int ray, float weight) { Ray = ray; Weight = weight; }
        }

        sealed class ColorProbe
        {
            const int Chunk = 65536;
            public readonly int Grid;
            public int Shift, Start, Count;
            public readonly Vector3[] Difference;
            public readonly float[] Importance;
            public readonly int[] Slots;
            public bool Reference;
            int last = -1;
            readonly Hit[][] chunks;

            public ColorProbe(int grid, int count, int[] slots, long hitBytes)
            {
                Grid = grid;
                Difference = new Vector3[count];
                Importance = new float[count];
                Slots = slots;
                int capacity = (int)Math.Min(int.MaxValue / Chunk, hitBytes / (8 * Chunk + 64));
                chunks = new Hit[capacity][];
            }

            void Append(int ray, float weight)
            {
                int index = Count / Chunk;
                if (index >= chunks.Length)
                    throw new InvalidOperationException("Insufficient scratch memory for visible proxy contributions.");
                var block = chunks[index] ??= new Hit[Chunk];
                block[Count++ % Chunk] = new Hit(ray, weight);
            }

            public void Add(int sorted, int pixel, bool proxy, float w, Vector3 linear)
            {
                int p = Start + pixel;
                if (Reference) Difference[p] += linear * w;
                else
                {
                    Difference[p] -= linear * w;
                    if (!proxy || w <= 1e-5f) return;
                    int slot = Slots[sorted];
                    if (last != slot)
                    {
                        last = slot;
                        Append(~slot, 0);
                    }
                    Append(p, w);
                }
            }

            public void CompleteTarget(int length)
            {
                for (int i = Start; i < Start + length; ++i)
                {
                    Vector3 c = Vector3.Max(Vector3.Zero, Vector3.Min(Vector3.One, Difference[i]));
                    Difference[i] = c;
                    Importance[i] = MathF.Min(4, MathF.Max(.5f, .28f / (.025f + (c.X + c.Y + c.Z) / 3)));
                }
            }

            public double Residual(Vector3[] delta, Vector3[] error, CancellationToken token)
            {
                Array.Copy(Difference, error, error.Length);
                int left = Count;
                Vector3 c = default;
                foreach (var block in chunks)
                {
                    if (left == 0) break;
                    token.ThrowIfCancellationRequested();
                    int take = Math.Min(Chunk, left);
                    for (int j = 0; j < take; ++j)
                    {
                        ref readonly var h = ref block[j];
                        if (h.Ray < 0) c = delta[~h.Ray];
                        else error[h.Ray] -= h.Weight * c;
                    }
                    left -= take;
                }
                double loss = 0;
                for (int i = 0; i < error.Length; ++i)
                    loss += error[i].LengthSquared() * Importance[i];
                return loss;
            }

            public void Gradient(Vector3[] error, Vector3[] gradient, float[] mass, CancellationToken token)
            {
                Array.Clear(gradient, 0, gradient.Length);
                Array.Clear(mass, 0, mass.Length);
                int slot = -1, left = Count;
                foreach (var block in chunks)
                {
                    if (left == 0) break;
                    token.ThrowIfCancellationRequested();
                    int take = Math.Min(Chunk, left);
                    for (int j = 0; j < take; ++j)
                    {
                        ref readonly var h = ref block[j];
                        if (h.Ray < 0) slot = ~h.Ray;
                        else
                        {
                            float w = h.Weight * Importance[h.Ray];
                            gradient[slot] += w * error[h.Ray];
                            mass[slot] += w;
                        }
                    }
                    left -= take;
                }
            }
        }

        static View ColorCamera(in View v, int pair, float radius, float degrees)
        {
            if (pair == 0) return v;
            float sign = pair == 1 ? 1 : -1;
            float angle = degrees * .6f * Radians * sign;
            float c = MathF.Cos(angle), s = MathF.Sin(angle);
            Vector3 delta = (.53f * v.Right - .28f * v.Up + .51f * v.Forward) * (radius * sign);
            return new View(v.Position + delta, c * v.Right - s * v.Forward, v.Up,
                c * v.Forward + s * v.Right, v.VerticalFovDegrees);
        }

        // Colors change only on a returned copy. The owner chooses which prepared
        // views to fit and writes a new scene and matching companion after success.
        internal static ColorResult RefineColors(ReadOnlySpan<byte> raw, int originals, int[] spatialIds,
            Settings settings, float radius, float degrees, Action<string, float> progress = null,
            CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (!(degrees >= 0 && degrees <= 15)) throw new ArgumentOutOfRangeException(nameof(degrees));
            if (!(radius >= 0 && radius <= 1000)) throw new ArgumentOutOfRangeException(nameof(radius));
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Little-endian records required.");
            if (raw.Length != 32 * Total(originals))
                throw new InvalidDataException("Packed record byte count does not match the number of originals.");
            ValidateSettings(settings);
            if (spatialIds == null) throw new ArgumentNullException(nameof(spatialIds));
            QuestAnchorBlocks.Validate(originals, spatialIds);
            var cfg = settings.Snapshot();
            int n = spatialIds.Length;
            if (n > cfg.Budget)
                throw new ArgumentException("Prepared list exceeds the calibration limit.", nameof(spatialIds));
            int poses = radius == 0 && degrees == 0 ? 2 : 6;
            // Keep the original display footprint and sample a staggered lattice
            // of rays. The matrices are stored sparsely, with a hard memory cap.
            int grid = 2;
            while (((cfg.Width + grid - 1) / grid) * ((cfg.Height + grid - 1) / grid) > 320000)
                ++grid;
            int pixels = ((cfg.Width + grid - 1) / grid) * ((cfg.Height + grid - 1) / grid);
            int size = pixels * poses;
            long fixedBytes = 14L * originals + 80L * n + 4L * pixels + 28L * size + 2097152;
            long hitBytes = cfg.MaxScratchMiB * 1048576L - fixedBytes;
            if (hitBytes < 1048576)
                throw new InvalidOperationException("Insufficient scratch memory for proxy color fitting.");
            var records = MemoryMarshal.Cast<byte, Record>(raw);
            ValidateRecords(records, token);
            int[] ids = new int[originals], order = new int[originals], slots = new int[originals];
            for (int i = 0; i < originals; ++i) ids[i] = i;
            var bins = new int[65536];
            var keys = new ushort[originals];
            var trans = new float[pixels];
            var fit = new ColorProbe(grid, size, slots, hitBytes);
            for (int k = 0; k < poses; ++k)
            {
                var head = ColorCamera(cfg.Head, k / 2, radius, degrees);
                var view = Offset(head, ((k & 1) == 0 ? -.5f : .5f) * cfg.IPD);
                ValidateView(view);
                fit.Start = k * pixels;
                fit.Shift = k % Math.Min(grid, Math.Min(cfg.Width, cfg.Height));
                for (int pass = 0; pass <= 1; ++pass)
                {
                    fit.Reference = pass == 0;
                    var input = fit.Reference ? ids : spatialIds;
                    Report(progress, token, fit.Reference ? "Rendering originals" : "Recording proxy contributions",
                        .65f * (2 * k + pass) / (poses * 2));
                    SortProbe(records, input, head.Position, bins, keys, order, slots);
                    SampleView(records, originals, order.AsSpan(0, input.Length), cfg, view, k, poses, trans, null,
                        token, colorFit: fit);
                    if (fit.Reference) fit.CompleteTarget(pixels);
                }
            }

            var result = new ColorResult
            {
                Grid = grid, Poses = poses, Hits = fit.Count, Rgb = new ushort[3 * n], Support = new float[n]
            };
            var lower = new Vector3[n];
            var upper = new Vector3[n];
            for (int i = 0; i < n; ++i)
            {
                int id = spatialIds[i];
                if (id < originals) continue;
                ref readonly var r = ref records[id];
                const float limit = .2f;
                lower[i] = new Vector3(DeltaLimit(r.R, -limit), DeltaLimit(r.G, -limit), DeltaLimit(r.B, -limit));
                upper[i] = new Vector3(DeltaLimit(r.R, limit), DeltaLimit(r.G, limit), DeltaLimit(r.B, limit));
            }
            var delta = new Vector3[n];
            var gradient = new Vector3[n];
            var error = new Vector3[size];
            // Each ray is a sum of nonnegative weights totalling at most one.
            // Dividing by the weighted column sum bounds the simultaneous step.
            float regularization = .1f / (grid * grid);
            const int steps = 9;
            for (int step = 0; step < steps; ++step)
            {
                Report(progress, token, "Calibrating proxy colors", .65f + .3f * step / steps);
                double loss = fit.Residual(delta, error, token);
                if (step == 0) result.Before = loss;
                fit.Gradient(error, gradient, result.Support, token);
                for (int i = 0; i < n; ++i)
                {
                    if (result.Support[i] <= 1e-6f) continue;
                    Vector3 correction = (gradient[i] - regularization * delta[i]) /
                        (result.Support[i] + regularization);
                    delta[i] = Vector3.Max(lower[i], Vector3.Min(upper[i], delta[i] + correction));
                }
            }

            for (int i = 0; i < n; ++i)
            {
                if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
                ref readonly var r = ref records[spatialIds[i]];
                Vector3 change = delta[i];
                ushort red = Adjust(r.R, change.X), green = Adjust(r.G, change.Y), blue = Adjust(r.B, change.Z);
                if (red != r.R || green != r.G || blue != r.B) ++result.Changed;
                result.Rgb[3 * i] = red;
                result.Rgb[3 * i + 1] = green;
                result.Rgb[3 * i + 2] = blue;
                delta[i] = new Vector3(Channel(Half[red]), Channel(Half[green]), Channel(Half[blue])) - FitColor(r);
            }
            result.After = fit.Residual(delta, error, token);
            if (!(result.Before >= 0 && result.Before < double.PositiveInfinity &&
                result.After >= 0 && result.After < double.PositiveInfinity))
                throw new InvalidDataException("Non-finite proxy color error.");
            Report(progress, token, "Proxy colors evaluated", 1f);
            return result;
        }
    }
}
