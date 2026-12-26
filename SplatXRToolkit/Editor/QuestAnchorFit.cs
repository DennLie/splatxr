// Static anchor preparation for the 32-byte packed SXRQ layout. No scene objects or graphics calls.
using System;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;

namespace SplatXR
{
    internal static partial class QuestAnchorFit
    {
        public const string ProfileId = "spatial-blocks-v4";
        internal const string VisibilityProfile = "visibility";
        const int MaxRecords = 3 * 4194304;
        const int Step = 2;
        const double Expansion = 1.95;
        const float Radians = MathF.PI / 180f;

        // All positions and axes are expressed in the same local space as the packed centers.
        // A View represents a pinhole camera, looking in the positive Forward direction.
        public readonly struct View
        {
            public readonly Vector3 Position, Right, Up, Forward;
            public readonly float VerticalFovDegrees;

            public View(Vector3 position, Vector3 right, Vector3 up, Vector3 forward, float verticalFovDegrees)
            {
                Position = position;
                Right = right;
                Up = up;
                Forward = forward;
                VerticalFovDegrees = verticalFovDegrees;
            }
        }

        public sealed class Settings
        {
            public View Head = new View(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 75f);
            // null adds two wider lateral probes. An empty array uses only the stereo pair.
            public View[] Guards;
            public int Width = 1056, Height = 1056;
            public float IPD = .064f, Near = .05f, Far = 500f;
            public int Budget = 280000;
            // Limits apply to the sum of estimated clipped disk samples in both eyes.
            // A positive explicit limit takes precedence. Zero plus AutoDiskBudget=false
            // means only the count constraint applies.
            public double MaxDiskPixels = 0;
            public bool AutoDiskBudget = true;
            // Check isolated contributors in both eyes and all configured guard views.
            public bool ProtectCoverage = true;
            public int MaxScratchMiB = 384;

            internal Settings Snapshot()
            {
                var copy = (Settings)MemberwiseClone();
                if (Guards != null)
                {
                    if (Guards.Length > 16) throw new ArgumentOutOfRangeException(nameof(Guards));
                    copy.Guards = (View[])Guards.Clone();
                }
                return copy;
            }
        }

        public sealed class Result
        {
            // Global packed-record IDs in ascending source-group start order. Sort for rendering.
            public int[] SpatialIds;
            public int Count => SpatialIds.Length;
            public int RequestedBudget, ParentCount;
            public int OriginalCount, ProxyCount, CenterOriginals, CenterCount;
            public int ExpandedGroups, ExpandedBlocks, InsertedOriginals, BaseCount, FullCount;
            public int CoverageCandidates;
            public double EstimatedDiskPixels, EstimatedQuadPixels, BaseDiskPixels, EffectiveDiskBudget;
            public double BaseCoverage;
            public bool AutoBudgetApplied;
            public string Profile;
            public long EstimatedScratchBytes;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct Record
        {
            public Vector3 Center;
            public ushort R, G, B, A, XX, YX, YY, ZX, ZZ, ZY;
        }

        struct Sample
        {
            public float Quad, Disk, Visible, Peak, Mass;
        }

        struct Candidate
        {
            public int Id;
            public float Quad, Disk;
            public double Value;
        }

        struct CoveragePixel
        {
            public float KeptLight, BestLight;
            public int Best;
        }

        struct Priority : IComparable<Priority>
        {
            public int Index, Delta;
            public double Value;
            public int CompareTo(Priority other)
            {
                int order = other.Value.CompareTo(Value);
                return order != 0 ? order : Index.CompareTo(other.Index);
            }
        }

        static readonly float[] Half = DecodeTable();
        static readonly float[] Scale = { 2.117582368135751e-22f, 5.551115123125783e-17f,
            1.4551915228366852e-11f, 3.814697265625e-6f, 1f, 262144f, 68719476736f, 18014398509481984f };

        static float[] DecodeTable()
        {
            var table = new float[65536];
            for (int i = 0; i < table.Length; ++i)
            {
                int e = (i >> 10) & 31, m = i & 1023;
                float v = e == 0 ? m / 16777216f :
                    e == 31 ? float.NaN : BitConverter.Int32BitsToSingle(((e + 112) << 23) | (m << 13));
                table[i] = i < 32768 ? v : -v;
            }
            return table;
        }

        static int Total(int n)
        {
            if (n <= 0 || n > MaxRecords)
                throw new ArgumentOutOfRangeException(nameof(n));
            int total = n + (n + 3) / 4 + (n + 15) / 16 + (n + 63) / 64;
            if (total > MaxRecords) throw new ArgumentOutOfRangeException(nameof(n));
            return total;
        }

        static bool Unit(Vector3 a) => MathF.Abs(a.LengthSquared() - 1f) < .0001f;
        static bool Perpendicular(Vector3 a, Vector3 b) => MathF.Abs(Vector3.Dot(a, b)) < .0001f;
        static bool Finite(float v) => !float.IsInfinity(v) && !float.IsNaN(v);

        static void ValidateView(in View v)
        {
            if (!(v.VerticalFovDegrees >= 1 && v.VerticalFovDegrees <= 175) ||
                !Finite(v.Position.LengthSquared()) || !Unit(v.Right) || !Unit(v.Up) || !Unit(v.Forward) ||
                !Perpendicular(v.Right, v.Up) || !Perpendicular(v.Right, v.Forward) ||
                !Perpendicular(v.Up, v.Forward))
                throw new ArgumentException("Expected a finite camera with orthonormal axes and a 1 to 175 degree vertical FOV.");
        }

        static void ValidateSettings(Settings s)
        {
            if (s == null) throw new ArgumentNullException(nameof(s));
            if (s.Budget < 1 || s.Budget > MaxRecords ||
                s.Width < Step || s.Width > 8192 || s.Height < Step || s.Height > 8192 ||
                !(s.Near > 0 && s.Far > s.Near && Finite(s.Far) && s.IPD >= 0 && Finite(s.IPD)) ||
                !(s.MaxDiskPixels >= 0 && s.MaxDiskPixels < double.PositiveInfinity) ||
                s.MaxScratchMiB <= 0 || (s.Guards != null && s.Guards.Length > 16))
                throw new ArgumentOutOfRangeException(nameof(s), "Invalid resolution, camera limits, memory limit or budget.");
            ValidateView(s.Head);
            if (s.Guards != null)
                for (int i = 0; i < s.Guards.Length; ++i) ValidateView(s.Guards[i]);
        }

        static int Extra(int budget) => (int)Math.Round(budget * Expansion);

        // Conservative bound on managed storage allocated by this algorithm, including
        // its result. Excludes caller-owned inputs, callbacks and runtime/JIT overhead.
        public static long EstimateScratchBytes(int originalCount, int baseCount, int fullCount, Settings settings)
        {
            int proxyCount = Total(originalCount) - originalCount;
            ValidateSettings(settings);
            if (baseCount <= 0 || baseCount > originalCount || fullCount <= 0 || fullCount > originalCount)
                throw new ArgumentException("Expected nonempty, nonoverlapping stereo selections.");
            int candidates = Math.Min(originalCount, baseCount + Extra(settings.Budget));
            int keep = Math.Min(candidates, settings.Budget);
            long pixels = ((settings.Width + Step - 1) / Step) * ((settings.Height + Step - 1) / Step);
            long coverage = settings.ProtectCoverage
                ? 12L * settings.Width * settings.Height : 0;
            return 1048576L + coverage + 4L * (originalCount + proxyCount) + (originalCount + 255L) / 256 +
                   4L * pixels + 20L * fullCount +
                   40L * baseCount + 36L * candidates + 20L * keep;
        }

        static View Offset(in View v, float amount)
        {
            return new View(v.Position + v.Right * amount, v.Right, v.Up, v.Forward, v.VerticalFovDegrees);
        }

        static View Guard(in View head, int sign, float ipd)
        {
            float angle = sign * 7f * MathF.PI / 180f;
            float c = MathF.Cos(angle), s = MathF.Sin(angle);
            // Use eye separation as the unit reference. Changing the import
            // scale must change the probe offset by the same factor.
            float offset = .28f * (ipd / .064f);
            return new View(head.Position + sign * offset * head.Right,
                c * head.Right - s * head.Forward, head.Up, s * head.Right + c * head.Forward,
                MathF.Min(175, head.VerticalFovDegrees + 17f));
        }

        static View[] Views(Settings s)
        {
            var result = new View[2 + (s.Guards == null ? 2 : s.Guards.Length)];
            result[0] = Offset(s.Head, -.5f * s.IPD);
            result[1] = Offset(s.Head, .5f * s.IPD);
            if (s.Guards == null)
            {
                result[2] = Guard(s.Head, -1, s.IPD);
                result[3] = Guard(s.Head, 1, s.IPD);
            }
            else Array.Copy(s.Guards, 0, result, 2, s.Guards.Length);
            foreach (var v in result) ValidateView(v);
            return result;
        }

        static void ValidateRecords(ReadOnlySpan<Record> records, CancellationToken token)
        {
            for (int i = 0; i < records.Length; ++i)
            {
                if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
                ref readonly var r = ref records[i];
                if (!Finite(r.Center.LengthSquared()) || r.A > 0x3c00 ||
                    !Finite(Half[r.R] + Half[r.G] + Half[r.B]) ||
                    !Finite(Half[r.XX] + Half[r.YX] + Half[r.YY] + Half[r.ZX] + Half[r.ZZ] + Half[r.ZY]))
                    throw new InvalidDataException("Invalid center, alpha, color or covariance at record " + i + ".");
            }
        }

        // A slot denotes a spatially ordered source record, not a file-level source ID.
        static int GroupStart(int n, int id, out int count) =>
            QuestAnchorBlocks.Start(n, id, out count, out _);

        static int DistanceKey(float d)
        {
            if (!Finite(d)) throw new InvalidDataException("Unrepresentable camera-relative distance.");
            int fine = (BitConverter.SingleToInt32Bits(d) >> 11) - (121 << 12);
            int k = fine < 0 ? fine >> 5 : fine < 57344 ? fine : 57344 + ((fine - 57344) >> 5);
            return Math.Min(65535, Math.Max(0, 3072 + k));
        }

        // Mono and native players can round the distance sum differently. Require
        // one consistent convention per list, including stable ties in spatial order.
        static void ValidateOrder(ReadOnlySpan<Record> records, ReadOnlySpan<int> order, int n,
            Vector3 head, int[] lookup, bool full, CancellationToken token)
        {
            bool single = true, wide = true;
            int previous = 65536, previousWide = 65536, slot = -1;
            var levels = full ? null : new byte[(n + 255) / 256];
            for (int i = 0; i < order.Length; ++i)
            {
                if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
                int id = order[i];
                if ((uint)id >= (uint)(full ? n : records.Length))
                    throw new InvalidDataException("An input ID is outside the permitted range.");
                int start = QuestAnchorBlocks.Start(n, id, out int length, out int stride);
                if (full)
                {
                    if (lookup[id] != 0) throw new InvalidDataException("Duplicate original in the full selection.");
                    lookup[id] = i + 1;
                }
                else
                {
                    int cell = start / 256;
                    if (levels[cell] != 0 && levels[cell] != stride)
                        throw new InvalidDataException("Expected a single base level per cell.");
                    levels[cell] = (byte)stride;
                    if (id < n && lookup[id] == 0)
                        throw new InvalidDataException("Base original missing from the full stereo selection.");
                    for (int j = start; j < start + length; ++j)
                    {
                        if (lookup[j] < 0) throw new InvalidDataException("Overlapping base groups.");
                        lookup[j] = ~lookup[j];
                    }
                }
                Vector3 p = records[id].Center - head;
                int narrow = DistanceKey(p.X * p.X + p.Y * p.Y + p.Z * p.Z);
                int broad = DistanceKey((float)((double)p.X * p.X + (double)p.Y * p.Y + (double)p.Z * p.Z));
                single &= previous > narrow || (previous == narrow && slot < start);
                wide &= previousWide > broad || (previousWide == broad && slot < start);
                if (!single && !wide)
                    throw new InvalidDataException("Expected precise far-to-near order with spatial ties.");
                previous = narrow;
                previousWide = broad;
                slot = start;
            }
        }

        // Form the projection-matrix scale before converting it to pixels.
        static float Focal(in View view, int height) =>
            (.5f * height) * (1f / MathF.Tan(.5f * view.VerticalFovDegrees * MathF.PI / 180f));

        static float Clamp(float x) => MathF.Min(1f, MathF.Max(0f, x));

        static float Angle(Vector3 delta, in View view)
        {
            float x = Vector3.Dot(view.Right, delta), y = Vector3.Dot(view.Up, delta);
            return MathF.Atan2(MathF.Sqrt(x * x + y * y), Vector3.Dot(view.Forward, delta)) / Radians;
        }

        static float CenterWeight(Vector3 p, in View view, float strength)
        {
            float offset = Angle(p - view.Position, view) / 17f;
            return 1f + strength * MathF.Exp(-offset * offset);
        }

        // Probe the same local camera volume used by the static detail view.
        // Each eye has a separate transmittance field. Retaining a slot in
        // any probe keeps it for every eye. Never alter the input scene.
        sealed class VisibilityProbe
        {
            public float[] Cutoff;
            public float[] Limit;
            public bool Recover;
            public float[] Lost;
            public bool[] Keep, ClipRisk;
            public int[] Slots;
        }

        static void SortProbe(ReadOnlySpan<Record> records, int[] ids, Vector3 center, int[] bins,
            ushort[] keys, int[] order, int[] slots)
        {
            Array.Clear(bins, 0, bins.Length);
            for (int i = 0; i < ids.Length; ++i)
            {
                var d = records[ids[i]].Center - center;
                int key = DistanceKey((float)((double)d.X * d.X + (double)d.Y * d.Y + (double)d.Z * d.Z));
                keys[i] = (ushort)key;
                ++bins[key];
            }
            int start = 0;
            for (int k = bins.Length - 1; k >= 0; --k)
            {
                int n = bins[k];
                bins[k] = start;
                start += n;
            }
            for (int i = 0; i < ids.Length; ++i)
            {
                int at = bins[keys[i]]++;
                order[at] = ids[i];
                slots[at] = i;
            }
        }

        internal static Result FilterVisibility(ReadOnlySpan<byte> raw, int originals, int[] spatialIds,
            Settings settings, float radius, float cutoff, Action<string, float> progress = null,
            CancellationToken token = default, float degrees = 15)
        {
            token.ThrowIfCancellationRequested();
            if (!(degrees >= 0 && degrees <= 15)) throw new ArgumentOutOfRangeException(nameof(degrees));
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Little-endian records required.");
            if (raw.Length != 32 * Total(originals))
                throw new InvalidDataException("Packed record byte count does not match the number of originals.");
            if (!(radius >= 0 && radius <= 1000)) throw new ArgumentOutOfRangeException(nameof(radius));
            if (!(cutoff >= 1f / 255 && cutoff <= .05f)) throw new ArgumentOutOfRangeException(nameof(cutoff));
            ValidateSettings(settings);
            if (spatialIds == null) throw new ArgumentNullException(nameof(spatialIds));
            QuestAnchorBlocks.Validate(originals, spatialIds);

            var cfg = settings.Snapshot();
            int n = spatialIds.Length;
            if (n > cfg.Budget)
                throw new ArgumentException("The selected groups exceed the input limit.", nameof(spatialIds));
            long bytes = 40L * n + 16L * cfg.Width * cfg.Height + 4L * 65536 + 16384;
            if (bytes > cfg.MaxScratchMiB * 1048576L)
                throw new InvalidOperationException("Insufficient scratch memory for the visibility probes.");
            var records = MemoryMarshal.Cast<byte, Record>(raw);
            ValidateRecords(records, token);
            int length = cfg.Width * cfg.Height;
            var probe = new VisibilityProbe
            {
                Cutoff = new float[length], Limit = new float[length], Keep = new bool[n], ClipRisk = new bool[n], Lost = new float[length], Slots = new int[n]
            };
            // The cone includes a margin around the central 15 degrees for a
            // small turn while holding the same list. Scale the contribution
            // threshold and the accumulated error separately on each ray.
            float focal = Focal(cfg.Head, cfg.Height);
            float protectedDegrees = 18 + MathF.Max(5, degrees);
            float start = MathF.Tan(protectedDegrees * Radians);
            float transition = MathF.Tan((protectedDegrees + 15) * Radians) - start;
            for (int y = 0, ray = 0; y < cfg.Height; ++y)
            {
                if ((y & 31) == 0) token.ThrowIfCancellationRequested();
                for (int x = 0; x < cfg.Width; ++x, ++ray)
                {
                    float dx = x + .5f - .5f * cfg.Width, dy = y + .5f - .5f * cfg.Height;
                    float t = Clamp((MathF.Sqrt(dx * dx + dy * dy) / focal - start) / transition);
                    probe.Cutoff[ray] = cutoff * (.25f + .75f * t);
                    probe.Limit[ray] = .02f + .055f * t;
                }
            }
            var trans = new float[length];
            var order = new int[n];
            var keys = new ushort[n];
            var bins = new int[65536];
            var samples = new Sample[n];
            var head = cfg.Head;
            // A depth test at the anchor cannot predict which side of a
            // clipping plane a record will occupy throughout this view. The
            // change in depth is bounded by the translation plus the length
            // of the change in the forward vector times distance to the head.
            float chord = 2 * MathF.Sin(.5f * degrees * Radians) + .002f;
            for (int i = 0; i < n; ++i)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                var v = records[spatialIds[i]].Center - head.Position;
                float z = Vector3.Dot(v, head.Forward);
                float reach = radius + chord * v.Length();
                if (MathF.Abs(z - cfg.Near) <= reach || MathF.Abs(z - cfg.Far) <= reach)
                    probe.ClipRisk[i] = probe.Keep[i] = true;
            }
            int positions = radius == 0 ? 1 : 15;
            var result = new Result
            {
                BaseCount = n, RequestedBudget = settings.Budget, Profile = VisibilityProfile,
                EstimatedScratchBytes = bytes
            };
            for (int pass = 0; pass < 2; ++pass)
            for (int i = 0; i < positions; ++i)
            {
                probe.Recover = pass == 1;
                var v = i == 0 ? Vector3.Zero : i <= 2 ? Vector3.UnitX * (3 - i * 2) :
                    i <= 4 ? Vector3.UnitY * (7 - i * 2) : i <= 6 ? Vector3.UnitZ * (11 - i * 2) :
                    new Vector3(((i - 7) & 1) == 0 ? -1 : 1, ((i - 7) & 2) == 0 ? -1 : 1,
                        ((i - 7) & 4) == 0 ? -1 : 1) * .577350269f;
                Vector3 center = head.Position + radius * (head.Right * v.X + head.Up * v.Y + head.Forward * v.Z);
                var view = new View(center, head.Right, head.Up, head.Forward, head.VerticalFovDegrees);
                SortProbe(records, spatialIds, center, bins, keys, order, probe.Slots);
                for (int j = 0; j < 2; ++j)
                {
                    int eye = 2 * (i + pass * positions) + j;
                    Report(progress, token, $"Visibility probe {eye + 1} of {positions * 4}", (float)eye / (4 * positions));
                    Array.Clear(probe.Lost, 0, length);
                    var camera = Offset(view, (j - .5f) * cfg.IPD);
                    SampleView(records, originals, order, cfg, camera, eye, 2 * positions, trans, samples,
                        token, visibility: probe);
                }
            }
            token.ThrowIfCancellationRequested();
            int retained = 0;
            for (int i = 0; i < n; ++i)
                if (probe.Keep[i]) ++retained;
            // Do not turn a sparse or sub-pixel view into a blank selection.
            if (retained == 0)
            {
                Array.Fill(probe.Keep, true);
                retained = n;
            }
            result.SpatialIds = new int[retained];
            int k = 0;
            for (int i = 0; i < n; ++i)
            {
                if (!probe.Keep[i]) continue;
                result.SpatialIds[k++] = spatialIds[i];
                result.EstimatedQuadPixels += samples[i].Quad;
                result.EstimatedDiskPixels += samples[i].Disk;
            }
            result.ProxyCount = QuestAnchorBlocks.Validate(originals, result.SpatialIds);
            result.OriginalCount = retained - result.ProxyCount;
            Report(progress, token, "Visibility probes complete", 1f);
            return result;
        }

        // Add front-to-back visibility on one shifted lattice. Only the two anchor
        // eyes charge area. The other views defend against newly exposed silhouettes.
        static double SampleView(ReadOnlySpan<Record> records, int n, ReadOnlySpan<int> order,
            Settings cfg, in View view, int viewIndex, int views, float[] trans, Sample[] sums,
            CancellationToken token, Span<Candidate> pool = default, bool[] chosen = null, CoveragePixel[] coverage = null,
            ChildPixel[] child = null, bool score = false, bool protectChild = false,
            Span<CoveragePixel> local = default, VisibilityProbe visibility = null, ColorProbe colorFit = null,
            int cellGrid = 0, int[] cellOwner = null)
        {
            bool inspect = coverage != null;
            // Use the full lattice for the main eyes on both passes. Shift a
            // half-resolution lattice for the additional positions, revisiting
            // exactly the same rays during weak-layer recovery.
            int probeIndex = visibility == null ? viewIndex : viewIndex % views;
            int grid = cellGrid > 0 ? cellGrid : colorFit?.Grid ?? (inspect || (visibility != null && probeIndex < 2) ? 1 : Step);
            int offset = colorFit?.Shift ?? (probeIndex + 1) % grid;
            if (cellGrid > 0) offset %= Math.Min(cfg.Width, cfg.Height);
            float shift = offset + .5f;
            int width = (cfg.Width + grid - 1 - offset) / grid;
            int height = (cfg.Height + grid - 1 - offset) / grid;
            int count = width * height;
            if (inspect) Array.Clear(coverage, 0, count);
            else for (int i = 0; i < count; ++i) trans[i] = 1;
            float focal = Focal(view, cfg.Height);
            float ratio = Focal(cfg.Head, cfg.Height) / focal;
            float scaleWeight = (2f * grid * grid / views) * ratio * ratio;
            float scaleCost = ((float)cfg.Width * cfg.Height) / count;
            for (int i = (inspect ? pool.Length : order.Length) - 1; i >= 0; --i)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                int id = inspect ? pool[i].Id : child != null ? pool[order[i]].Id : order[i];
                int slot = visibility == null ? i : visibility.Slots[i];
                ref readonly Record a = ref records[id];
                Vector3 v = a.Center - view.Position;
                float z = Vector3.Dot(v, view.Forward), alpha = Half[a.A];
                if (z < cfg.Near || z > cfg.Far || alpha < 1f / 255f) continue;
                // Nearby floaters can cross the camera's near plane on a turn.
                // Keep those records but do not use them to hide farther ones.
                bool clipped = visibility != null && (visibility.ClipRisk[slot] || z < 2f * cfg.IPD);
                if (clipped)
                {
                    visibility.Keep[slot] = true;
                    if (viewIndex >= 2) continue;
                }
                float tx = Vector3.Dot(v, view.Right) / z, ty = Vector3.Dot(v, view.Up) / z;
                float x = .5f * cfg.Width + tx * focal, y = .5f * cfg.Height + ty * focal;
                float scale = Scale[(a.XX >> 15) | ((a.YY >> 15) << 1) | ((a.ZZ >> 15) << 2)] * focal / z;
                float l00 = Half[a.XX & 32767], l10 = Half[a.YX], l11 = Half[a.YY & 32767];
                float l20 = Half[a.ZX], l21 = Half[a.ZY], l22 = Half[a.ZZ & 32767];
                Vector3 ax = view.Right - tx * view.Forward, ay = view.Up - ty * view.Forward;
                Vector3 u = new Vector3(l00 * ax.X + l10 * ax.Y + l20 * ax.Z, l11 * ax.Y + l21 * ax.Z, l22 * ax.Z) * scale;
                Vector3 w = new Vector3(l00 * ay.X + l10 * ay.Y + l20 * ay.Z, l11 * ay.Y + l21 * ay.Z, l22 * ay.Z) * scale;
                float xx = u.LengthSquared() + .3f, xy = Vector3.Dot(u, w), yy = w.LengthSquared() + .3f;
                float mean = .5f * (xx + yy), diff = .5f * (xx - yy);
                float gap = MathF.Sqrt(MathF.Max(.1f, diff * diff + xy * xy));
                if (!Finite(gap) || !Finite(mean) || !Finite(x) || !Finite(y))
                    throw new InvalidDataException("Projected covariance or center exceeds finite range.");
                if (mean <= gap) continue;
                float big = MathF.Min(1024, MathF.Sqrt(8 * (mean + gap)));
                float small = MathF.Min(1024, MathF.Sqrt(8 * (mean - gap)));
                float ac = mean + gap - xx, len = MathF.Sqrt(xy * xy + ac * ac);
                if (!Finite(len)) throw new InvalidDataException("Ellipse axis exceeds finite range.");
                float c = len > 0 ? xy / len : 1, s = len > 0 ? ac / len : 0;
                float boost = id < n ? 1 : 1 + 2 * Clamp((alpha - .70f) * 4);
                float trim = MathF.Sqrt(Clamp(.25f * MathF.Log(MathF.Max(1f, 510 * alpha * boost)) + .00001f));
                float dx = trim * (big * MathF.Abs(c) + small * MathF.Abs(s));
                float dy = trim * (big * MathF.Abs(s) + small * MathF.Abs(c));
                if (x + dx < 0 || y + dy < 0 || x - dx >= cfg.Width || y - dy >= cfg.Height) continue;
                int x0 = Math.Max(0, (int)MathF.Ceiling((x - dx - shift) / grid));
                int x1 = Math.Min(width, (int)MathF.Floor((x + dx - shift) / grid) + 1);
                int y0 = Math.Max(0, (int)MathF.Ceiling((y - dy - shift) / grid));
                int y1 = Math.Min(height, (int)MathF.Floor((y + dy - shift) / grid) + 1);
                if (x0 >= x1 || y0 >= y1) continue;
                if ((x1 - x0) * (y1 - y0) > 4096) token.ThrowIfCancellationRequested();
                // Large projected ellipses can cover a ray with their outer
                // tails at both sample eyes and miss it after a small tilt.
                // For child coverage only, trust the inner half of an ellipse
                // wider than a focal length in radius. Leave actual costs and
                // rendering unchanged.
                float maxRho = protectChild && big > focal ? .25f : 1f;
                float energy = 0;
                if (inspect)
                {
                    float color = Clamp(MathF.Max(Half[a.R], MathF.Max(Half[a.G], Half[a.B])));
                    energy = color * (color * (color * .305306011f + .682171111f) + .012522878f);
                    if (!chosen[i] && energy * alpha < .006f) continue;
                }
                Vector3 linear = colorFit != null ? FitColor(a) : child == null ? default : new Vector3(
                    Linear(Half[a.R]), Linear(Half[a.G]), Linear(Half[a.B]));
                int quad = 0, disk = 0;
                float visible = 0, peak = 0, mass = 0;
                // Intersect long rows with the narrow side of the trimmed quad.
                // Keep the original lattice, hit tests and order of all additions.
                float sin = MathF.Abs(s);
                bool clip = x1 - x0 >= 16 && sin >= 1f / 64f && sin <= 2 && MathF.Abs(c) <= 2 &&
                    MathF.Abs(x) <= 16384 && MathF.Abs(y) <= 16384 &&
                    2 * trim * small < .75f * (x1 - x0) * grid * sin;
                double slope = clip ? c / ((double)s * grid) : 0;
                // Here |px|, |py| <= 24576 and both products are <= 49152.
                // 1/32 covers float subtraction, products, difference and division
                // rounding in the m test, in numerator units before dividing by small.
                double radius = clip ? ((double)trim * small + 1.0 / 32) / (sin * grid) : 0;
                for (int row = y0; row < y1; ++row)
                {
                    float py = row * grid + shift - y;
                    int probe = !local.IsEmpty && (row & 7) == 4 && row < (height & ~7)
                        ? (row >> 3) * (width >> 3) : -1;
                    int start = x0, end = x1;
                    if (clip)
                    {
                        double middle = ((double)x - shift) / grid + py * slope;
                        start = Math.Max(start, (int)(middle - radius));
                        end = Math.Min(end, (int)(middle + radius) + 1);
                    }
                    for (int col = start; col < end; ++col)
                    {
                        int p = row * width + col;
                        int ray = visibility == null || grid == 1 ? p :
                            (row * grid + offset) * cfg.Width + col * grid + offset;
                        // A residual ray below the cutoff cannot expose a
                        // stronger candidate, even if all later layers are removed.
                        if (viewIndex >= 2 && visibility != null && trans[p] < visibility.Cutoff[ray]) continue;
                        bool sampleHere = probe >= 0 && (col & 7) == 4 && col < (width & ~7);
                        if (inspect && !sampleHere && coverage[p].KeptLight >= .004f) continue;
                        float px = col * grid + shift - x;
                        float l = (px * c + py * s) / big, m = (py * c - px * s) / small;
                        if (MathF.Abs(l) > trim || MathF.Abs(m) > trim) continue;
                        ++quad;
                        float rho = l * l + m * m;
                        if (rho > maxRho) continue;
                        ++disk;
                        if (clipped || (viewIndex < 2 && visibility != null && trans[p] < visibility.Cutoff[ray])) continue;
                        if (colorFit != null && trans[p] < 1e-7f) continue;
                        float opacity = alpha * MathF.Min(1, boost * MathF.Exp(-4 * rho));
                        if (colorFit != null)
                        {
                            float weight = trans[p] * opacity;
                            trans[p] -= weight;
                            colorFit.Add(i, p, id >= n, weight, linear);
                            continue;
                        }
                        if (inspect)
                        {
                            ref CoveragePixel pixel = ref coverage[p];
                            float light = energy * opacity;
                            if (sampleHere)
                            {
                                ref CoveragePixel hit = ref local[probe + (col >> 3)];
                                if (chosen[i]) hit.KeptLight += light;
                                else if (light > hit.BestLight)
                                {
                                    hit.Best = i;
                                    hit.BestLight = light;
                                }
                                if (pixel.KeptLight >= .004f) continue;
                            }
                            // Keep the best existing source separate from the sum of
                            // the remaining selected contributions. A second trim can
                            // otherwise displace the pixel's sole strong contributor.
                            bool resident = pixel.BestLight > 0 && chosen[pixel.Best];
                            if (chosen[i])
                            {
                                if (light >= .006f && (!resident || light > pixel.BestLight))
                                {
                                    if (resident) pixel.KeptLight += pixel.BestLight;
                                    pixel.BestLight = light;
                                    pixel.Best = i;
                                }
                                else pixel.KeptLight += light;
                            }
                            else if (!resident && light > pixel.BestLight)
                            {
                                pixel.BestLight = light;
                                pixel.Best = i;
                            }
                            continue;
                        }
                        if (child != null)
                        {
                            float value = child[p].Sample(linear, opacity, ref trans[p], score);
                            visible += value;
                            peak = MathF.Max(peak, value);
                            continue;
                        }
                        if (cellOwner != null && cellOwner[p] != id / 256 + 1)
                        {
                            // Consecutive records in this pass belong to one cell.
                            // Start its ray at full transmission, even behind another cell.
                            cellOwner[p] = id / 256 + 1;
                            trans[p] = 1f;
                        }
                        float wgt = trans[p] * opacity;
                        trans[p] -= wgt;
                        if (visibility != null && !visibility.Keep[slot])
                        {
                            // Weak layers can form an opaque surface together.
                            // Bound lost mass and leave at most Cutoff in the tail.
                            if (wgt >= visibility.Cutoff[ray]) visibility.Keep[slot] = true;
                            else if (visibility.Recover)
                            {
                                float lost = visibility.Lost[p] + wgt;
                                if (lost > visibility.Limit[ray]) visibility.Keep[slot] = true;
                                else visibility.Lost[p] = lost;
                            }
                        }
                        visible += wgt;
                        peak = MathF.Max(peak, wgt);
                        mass += opacity;
                    }
                }
                if (inspect || colorFit != null) continue;
                if (child != null)
                {
                    if (score) pool[order[i]].Value += visible * scaleWeight + (2f / views) * peak;
                    continue;
                }
                if (cellGrid > 0)
                {
                    ref Sample cell = ref sums[id / 256];
                    if (cellOwner != null) cell.Mass += visible;
                    else
                    {
                        cell.Visible += visible;
                        cell.Mass += mass;
                    }
                    continue;
                }
                ref Sample sample = ref sums[slot];
                if (viewIndex < 2)
                {
                    sample.Quad += quad * scaleCost;
                    sample.Disk += disk * scaleCost;
                }
                if (visibility != null) continue;
                sample.Visible += visible * scaleWeight;
                sample.Peak = MathF.Max(sample.Peak, peak);
                sample.Mass += mass * scaleWeight;
            }
            if (inspect || child != null || colorFit != null || cellGrid > 0) return 0;
            double sum = 0;
            for (int i = 0; i < count; ++i) sum += 1 - trans[i];
            return sum / count;
        }

        static float Linear(float v)
        {
            v = Clamp(v);
            return v * (v * (v * .305306011f + .682171111f) + .012522878f);
        }

        // Estimate the cost of dropping a splat in the presence of the other
        // selected layers. 72% retention models independent thinning and avoids
        // treating nearly opaque stacks as if all their back layers were free.
        struct ChildPixel
        {
            public Vector3 Remaining;
            public float Empty, Weight;

            public float Sample(Vector3 color, float alpha, ref float transmittance, bool score)
            {
                const float retention = .72f;
                float front = transmittance;
                float contribution = front * alpha * retention;
                transmittance -= contribution;
                if (!score)
                {
                    Remaining += color * contribution;
                    return 0;
                }
                // Remaining includes this layer. Subtract its expected emission
                // to recover the effect of replacing the colour behind it.
                float scale = alpha / (1 - retention * alpha);
                Vector3 change = Vector3.Abs(color * front - Remaining);
                Remaining -= color * contribution;
                return scale * (Weight * (change.X + change.Y + change.Z) + .08f * Empty)
                    + .12f * contribution;
            }
        }

        // Re-evaluate the highest tier once. Its members have a different
        // neighbourhood from the original full pass or the coarse input.
        static void RankChildren(ReadOnlySpan<Record> records, int n, Span<Candidate> pool,
            int[] spatialIds, int[] lookup, Settings cfg, View[] views, float[] trans,
            Action<string, float> progress, float start, float span, CancellationToken token)
        {
            int Key(int id, ReadOnlySpan<Record> data)
            {
                Vector3 p = data[id].Center - cfg.Head.Position;
                return DistanceKey((float)((double)p.X * p.X + (double)p.Y * p.Y + (double)p.Z * p.Z));
            }

            // Stable depth order for compositing. Keep pool indices and the
            // split between retained and inserted members unchanged.
            var counts = new int[65536];
            var order = new int[pool.Length];
            for (int i = 0; i < pool.Length; ++i)
            {
                if ((i & 8191) == 0) token.ThrowIfCancellationRequested();
                int id = pool[i].Id;
                ++counts[Key(id, records)];
                lookup[GroupStart(n, id, out _)] = i;
                pool[i].Value = .001 * Half[records[id].A];
            }
            int next = 0;
            for (int i = counts.Length - 1; i >= 0; --i)
            {
                int count = counts[i];
                counts[i] = next;
                next += count;
            }
            for (int i = 0; i < spatialIds.Length; ++i)
            {
                if ((i & 8191) == 0) token.ThrowIfCancellationRequested();
                int id = spatialIds[i];
                order[counts[Key(id, records)]++] = lookup[GroupStart(n, id, out _)];
            }

            var pixels = new ChildPixel[trans.Length];
            for (int view = 0; view < views.Length; ++view)
            {
                Report(progress, token, "Estimating lower level contrast", start + span * view / views.Length);
                Array.Clear(pixels, 0, pixels.Length);
                SampleView(records, n, order, cfg, views[view], view, views.Length, trans, null, token,
                    pool, child: pixels);
                for (int p = 0; p < pixels.Length; ++p)
                {
                    if ((p & 16383) == 0) token.ThrowIfCancellationRequested();
                    ref ChildPixel point = ref pixels[p];
                    point.Empty = trans[p];
                    Vector3 c = point.Remaining;
                    point.Weight = (1f / 6f) / MathF.Sqrt(.01f + (c.X + c.Y + c.Z) / 3);
                }
                SampleView(records, n, order, cfg, views[view], view, views.Length, trans, null, token,
                    pool, child: pixels, score: true);
            }
            for (int i = 0; i < pool.Length; ++i)
                pool[i].Value *= CenterWeight(records[pool[i].Id].Center, cfg.Head, 9f);
        }

        // Reserve the strongest selected contributor if the others alone leave
        // the pixel dim. Otherwise, when the entire selected sum is too low,
        // promote one discarded candidate. Rebalance under the original limits.
        static int Protect(ReadOnlySpan<Record> records, int n, Span<Candidate> pool, bool[] keep,
            Settings cfg, View[] views, CancellationToken token, bool child, float[] trans, int[] lookup,
            CoveragePixel[] pixels)
        {
            int bumped = 0;
            void Promote(ref Candidate candidate)
            {
                double floor = 32 + .32 * candidate.Disk;
                if (candidate.Value >= floor) return;
                candidate.Value = floor;
                ++bumped;
            }

            // Both buffers are idle here. Collect rebuilds lookup afterwards.
            // One 12-byte record per full 8x8 block fits in the Step=2 float grid.
            int samples = child ? (cfg.Width >> 3) * (cfg.Height >> 3) : 0;
            var sparse = MemoryMarshal.Cast<float, CoveragePixel>(trans.AsSpan()).Slice(0, samples);
            if (samples != 0) Array.Clear(lookup, 0, pool.Length);
            for (int eye = 0; eye < views.Length; ++eye)
            {
                var local = eye < 2 ? sparse : default;
                local.Clear();
                SampleView(records, n, default, cfg, views[eye], eye, views.Length, null, null, token,
                    pool, keep, pixels, protectChild: child, local: local);
                // A bright source can vanish even when many dim tails prevent
                // black pixels. Three hits across the stereo pair require at
                // least two distinct grid points even with identical eyes.
                foreach (ref readonly var hit in local)
                {
                    if (hit.BestLight >= .25f && 3f * hit.KeptLight < hit.BestLight &&
                        ++lookup[hit.Best] == 3) Promote(ref pool[hit.Best]);
                }
                for (int j = 0; j < pixels.Length; ++j)
                {
                    ref CoveragePixel pixel = ref pixels[j];
                    if (pixel.KeptLight >= .004f || pixel.BestLight < .006f) continue;
                    Promote(ref pool[pixel.Best]);
                }
            }
            return bumped;
        }

        static double Contrast(in Record a, in Record b)
        {
            return (MathF.Abs(Clamp(Half[a.R]) - Clamp(Half[b.R])) +
                    MathF.Abs(Clamp(Half[a.G]) - Clamp(Half[b.G])) +
                    MathF.Abs(Clamp(Half[a.B]) - Clamp(Half[b.B]))) / 3f;
        }

        // When culling removed a parent, visible originals in its nominal
        // range still have positive entries. A missing original is 0 or ~0.
        static int VisibleOriginal(int slot) => (slot < 0 ? ~slot : slot) - 1;

        static int ParentBlock(int n, int id, out int first, out int parents, out int stride, out int end)
        {
            int start = QuestAnchorBlocks.Start(n, id, out _, out stride);
            first = QuestAnchorBlocks.Range(n, start, stride, out parents, out end);
            return id - (start - first) / stride;
        }

        // The original coverage map is indexed by global slot. The complement marks
        // a slot claimed by a base group. An entry of ~0 was outside the full union.
        static int RankGroups(ReadOnlySpan<Record> records, int n, ReadOnlySpan<int> order, in View head,
            int[] lookup, int[] position, Sample[] coarse, Sample[] fine, Priority[] ranking, CancellationToken token)
        {
            int eligible = 0;
            for (int i = 0; i < order.Length; ++i)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                int id = order[i];
                if (id < n) continue;
                int parentId = ParentBlock(n, id, out int first, out int parents, out int stride, out int end);
                int size = (end - first) / parents;
                if (size <= 1 || (id != parentId && position[parentId - n] != 0)) continue;
                // Retire the entire parent set together. At a frustum edge, some
                // original slots may be outside the supplied full stereo union.
                // They cannot be introduced and must not veto nearby visible detail.
                double extraDisk = 0, benefit = 0;
                int children = 0, active = 0;
                for (int k = 0; k < parents; ++k)
                {
                    int index = position[parentId - n + k] - 1;
                    if (index >= 0)
                    {
                        // Only the first surviving sibling can nominate the block.
                        if (active == 0 && index != i) break;
                        ++active;
                        extraDisk -= coarse[index].Disk;
                    }
                    ref readonly Record parent = ref records[parentId + k];
                    double visible = 0, detail = 0, peak = 0;
                    int start = first + k * stride;
                    for (int j = start; j < start + size; ++j)
                    {
                        int at = VisibleOriginal(lookup[j]);
                        if (at < 0) continue;
                        ++children;
                        ref Sample point = ref fine[at];
                        extraDisk += point.Disk;
                        visible += point.Visible;
                        peak += point.Peak;
                        detail += (float)(point.Visible * Contrast(records[j], parent));
                    }
                    benefit += (.08 * visible + detail + .03 * peak) * CenterWeight(parent.Center, head, 7f);
                }
                if (active == 0 || children <= active || benefit <= 0) continue;
                double work = children - active + .01 * Math.Max(0, extraDisk);
                ranking[eligible++] = new Priority { Index = i, Delta = children - active, Value = benefit / work };
            }
            Array.Sort(ranking, 0, eligible);
            return eligible;
        }

        static Candidate MakeCandidate(int id, int n, in Record rec, in Sample sample, in View head)
        {
            double interest = CenterWeight(rec.Center, head, 5f) * (id < n ? 1.4 : 1);
            float prior = sample.Mass > 0 ? 1 : 2 * Half[rec.A];
            return new Candidate {
                Id = id, Disk = sample.Disk, Quad = sample.Quad,
                Value = (sample.Visible + 2 * sample.Peak + .015f * prior) * interest
            };
        }

        static Candidate[] Expand(ReadOnlySpan<Record> records, int n, ReadOnlySpan<int> order,
            int[] lookup, Sample[] coarse, Sample[] fine, Settings cfg, Result result, CancellationToken token)
        {
            var ranking = new Priority[order.Length];
            var position = new int[records.Length - n];
            for (int i = 0; i < order.Length; ++i)
                if (order[i] >= n) position[order[i] - n] = i + 1;
            int eligible = RankGroups(records, n, order, cfg.Head, lookup, position, coarse, fine, ranking, token);
            int extra = 0, capacity = Extra(cfg.Budget);
            var replace = new bool[order.Length];
            for (int i = 0; i < eligible; ++i)
            {
                int parent = ParentBlock(n, order[ranking[i].Index], out _, out int parents, out _, out _);
                int delta = ranking[i].Delta;
                if (extra + delta > capacity) continue;
                extra += delta;
                for (int k = 0; k < parents; ++k)
                {
                    int index = position[parent - n + k] - 1;
                    if (index < 0) continue;
                    replace[index] = true;
                    ++result.ExpandedGroups;
                }
                ranking[result.ExpandedBlocks++] = ranking[i];
            }
            var pool = new Candidate[order.Length + extra];
            int next = 0;
            for (int i = 0; i < order.Length; ++i)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                if (replace[i]) continue;
                int id = order[i];
                pool[next++] = MakeCandidate(id, n, records[id], coarse[i], cfg.Head);
            }
            // Stable input order breaks ties in the final selection. The unexpanded
            // candidates precede the newly introduced children, grouped by level.
            for (int level = 4; level <= 64; level *= 4)
            for (int i = 0; i < result.ExpandedBlocks; ++i)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                ParentBlock(n, order[ranking[i].Index], out int first, out _, out int stride, out int end);
                if (stride != level) continue;
                for (int j = first; j < end; ++j)
                {
                    int at = VisibleOriginal(lookup[j]);
                    if (at < 0) continue;
                    pool[next++] = MakeCandidate(j, n, records[j], fine[at], cfg.Head);
                }
            }
            if (next != pool.Length) throw new InvalidDataException("Unexpected expansion length.");
            return pool;
        }

        static double Median(double a, double b, double c)
        {
            if (a < b) return b < c ? b : Math.Max(a, c);
            return a < c ? a : Math.Max(b, c);
        }

        static void Swap(double[] values, int i, int j)
        {
            double value = values[i];
            values[i] = values[j];
            values[j] = value;
        }

        // Partition only temporary scalar scores. The original spatial IDs never move.
        // Returning the first index equal to the threshold avoids another counting pass.
        static double Threshold(double[] values, int length, int rank, out int greater, CancellationToken token)
        {
            int lo = 0, hi = length - 1;
            for (int depth = 0; ; ++depth)
            {
                token.ThrowIfCancellationRequested();
                if (hi - lo < 24 || depth == 48)
                {
                    Array.Sort(values, lo, hi - lo + 1);
                    double threshold = values[lo + hi - rank];
                    greater = lo;
                    for (int j = hi; j >= lo && values[j] > threshold; --j) ++greater;
                    return threshold;
                }
                double pivot = Median(values[lo], values[(lo + hi) / 2], values[hi]);
                int begin = lo, end = hi, i = lo;
                while (i <= end)
                {
                    if (values[i] > pivot) Swap(values, begin++, i++);
                    else if (values[i] < pivot) Swap(values, i, end--);
                    else ++i;
                }
                if (rank < begin) hi = begin - 1;
                else if (rank > end) lo = end + 1;
                else { greater = begin; return pivot; }
            }
        }

        static double Weight(in Candidate c, float scale) => c.Value / (1f + scale * c.Disk);

        static double Select(Span<Candidate> pool, int requested, float scale, bool[] selected,
            double[] scratch, CancellationToken token, double quadScale)
        {
            token.ThrowIfCancellationRequested();
            int count = pool.Length;
            int ties = 0;
            double cut = -1;
            if (requested < count)
            {
                for (int i = 0; i < count; ++i) scratch[i] = Weight(pool[i], scale);
                cut = Threshold(scratch, count, requested - 1, out int greater, token);
                ties = requested - greater;
            }
            double total = 0, quads = 0;
            for (int i = 0; i < count; ++i)
            {
                double v = Weight(pool[i], scale);
                bool take = v > cut || (v == cut && ties-- > 0);
                selected[i] = take;
                if (take)
                {
                    total += pool[i].Disk;
                    quads += pool[i].Quad;
                }
            }
            return Math.Max(total, quads * quadScale);
        }

        // Per build, never shared between anchors. Selection overwrites the active
        // prefix on every pass, including the second pass after coverage checks.
        sealed class TrimBuffers
        {
            public readonly bool[] Selected;
            public readonly double[] Scores;
            public Priority[] Weakest;

            public TrimBuffers(int capacity)
            {
                Selected = new bool[capacity];
                Scores = new double[capacity];
            }
        }

        static bool[] Trim(Span<Candidate> pool, Settings cfg, double limit, TrimBuffers buffers,
            CancellationToken token, double quadScale)
        {
            int count = Math.Min(cfg.Budget, pool.Length);
            var selected = buffers.Selected;
            var scores = buffers.Scores;
            double total = Select(pool, count, 0f, selected, scores, token, quadScale);
            if (limit == 0 || total <= limit) return selected;

            if (count < pool.Length)
            {
                float left = 0, right = 16;
                for (int pass = 0; pass < 21; ++pass)
                {
                    float mid = (left + right) * .5f;
                    double area = Select(pool, count, mid, selected, scores, token, quadScale);
                    if (area <= limit) right = mid;
                    else left = mid;
                }
                total = Select(pool, count, right, selected, scores, token, quadScale);
                if (total <= limit) return selected;
            }

            // At very small budgets both proportional targets may be
            // incompatible. Only the disk budget is a hard constraint.
            if (quadScale > 0)
            {
                total = Select(pool, count, 16, selected, scores, token, 0);
                if (total <= limit) return selected;
            }

            // The requested count is a ceiling. Large, low-value contributors may
            // still exceed the area budget even at the largest penalty.
            // Budgets and pool sizes only decrease after the first trim.
            var weakest = buffers.Weakest ??= new Priority[count];
            int length = 0;
            for (int i = 0; i < pool.Length; ++i)
            {
                if (!selected[i] || pool[i].Disk <= 0) continue;
                weakest[length++] = new Priority { Index = i, Value = -pool[i].Value / pool[i].Disk };
            }
            Array.Sort(weakest, 0, length);
            int removed = 0;
            while (removed < length && total > limit)
            {
                int i = weakest[removed++].Index;
                total -= pool[i].Disk;
                selected[i] = false;
            }
            // An opaque, wide splat can win at every tested penalty yet
            // exceed the whole area allowance. Keep the highest-value
            // affordable contributor before declaring the level impossible.
            if (removed == count)
            {
                int best = -1;
                for (int i = 0; i < pool.Length; ++i)
                {
                    if ((i & 8191) == 0) token.ThrowIfCancellationRequested();
                    if (pool[i].Disk <= limit && (best < 0 || pool[i].Value > pool[best].Value))
                        best = i;
                }
                if (best >= 0) selected[best] = true;
            }
            return selected;
        }

        static void Collect(ReadOnlySpan<Record> records, int n, int[] lookup, Span<Candidate> pool,
            bool[] keep, int firstNew, Settings cfg, Result result, CancellationToken token)
        {
            Array.Clear(lookup, 0, lookup.Length);
            for (int i = 0; i < pool.Length; ++i)
            {
                if ((i & 8191) == 0) token.ThrowIfCancellationRequested();
                if (!keep[i]) continue;
                ref Candidate c = ref pool[i];
                result.EstimatedDiskPixels += c.Disk;
                result.EstimatedQuadPixels += c.Quad;
                int start = GroupStart(n, c.Id, out _);
                if (lookup[start] != 0) throw new InvalidDataException("Duplicate group start.");
                lookup[start] = c.Id + 1;
                if (i >= firstNew) ++result.InsertedOriginals;
                if (c.Id < n) ++result.OriginalCount;
                else ++result.ProxyCount;
                if (Angle(records[c.Id].Center - cfg.Head.Position, cfg.Head) <= 15f)
                {
                    ++result.CenterCount;
                    if (c.Id < n) ++result.CenterOriginals;
                }
            }
            result.SpatialIds = new int[result.OriginalCount + result.ProxyCount];
            if (result.Count == 0 || result.Count > cfg.Budget)
                throw new InvalidOperationException("The budget cannot accommodate a nonempty selection.");
            if (result.EffectiveDiskBudget > 0 &&
                result.EstimatedDiskPixels > result.EffectiveDiskBudget + .001)
                throw new InvalidOperationException("The area target could not be met.");
            int next = 0, end = 0;
            for (int slot = 0; slot < lookup.Length; ++slot)
            {
                if (lookup[slot] == 0) continue;
                int id = lookup[slot] - 1;
                int start = GroupStart(n, id, out int size);
                if (start != slot || start < end) throw new InvalidDataException("Conflicting output groups.");
                end = start + size;
                result.SpatialIds[next++] = id;
            }
            if (next != result.Count) throw new InvalidDataException("Output count mismatch.");
            QuestAnchorBlocks.Validate(n, result.SpatialIds);
        }

        static void Report(Action<string, float> progress, CancellationToken token, string label, float value)
        {
            token.ThrowIfCancellationRequested();
            progress?.Invoke(label, value);
            token.ThrowIfCancellationRequested();
        }

        // Keep only the parent list's members so changing the time budget
        // never replaces a group or reveals a different coarse approximation.
        static Span<Candidate> Subset(Span<Candidate> pool, bool[] selected, int count, ref int insertedStart,
            CancellationToken cancellation)
        {
            // The destination never overtakes the source. Keep order even on ties.
            int at = 0, inherited = 0;
            for (int i = 0; i < pool.Length; ++i)
            {
                if ((i & 8191) == 0) cancellation.ThrowIfCancellationRequested();
                if (!selected[i]) continue;
                if (i < insertedStart) ++inherited;
                pool[at++] = pool[i];
            }
            if (at != count) throw new InvalidDataException("Selection size changed while preparing a lower level.");
            insertedStart = inherited;
            return pool.Slice(0, count);
        }

        static long AdditionalScratch(Settings cfg, int[] limits, int originals, int baseCount)
        {
            int previous = cfg.Budget;
            int parent = Math.Min(cfg.Budget, Math.Min(originals, baseCount + Extra(cfg.Budget)));
            long bytes = 0;
            foreach (int limit in limits)
            {
                if (limit < 1 || limit >= previous)
                    throw new ArgumentException("Additional splat limits must be positive and strictly decreasing.");
                previous = limit;
                if (parent <= limit) continue; // even the largest possible list already fits
                if (bytes == 0)
                    bytes += 262144L + 4L * parent +
                        20L * ((cfg.Width + Step - 1) / Step) * ((cfg.Height + Step - 1) / Step);
                // All levels reuse the parent pool, trim buffers and coverage map.
                // Only the spatial output and managed headers persist per level.
                bytes += 4096L + 4L * limit;
                parent = limit;
            }
            return bytes;
        }

        public static Result Build(ReadOnlySpan<byte> packedRecords, int originalCount,
            ReadOnlySpan<int> baseOrder, ReadOnlySpan<int> fullOrder, Settings settings,
            Action<string, float> progress = null, CancellationToken cancellation = default) =>
            BuildLevels(packedRecords, originalCount, baseOrder, fullOrder, settings,
                Array.Empty<int>(), progress, cancellation)[0];

        internal static Result[] BuildLevels(ReadOnlySpan<byte> packedRecords, int originalCount,
            ReadOnlySpan<int> baseOrder, ReadOnlySpan<int> fullOrder, Settings settings, int[] lowerBudgets,
            Action<string, float> progress = null, CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Little-endian records required.");
            if (packedRecords.Length != 32 * Total(originalCount))
                throw new InvalidDataException("Packed record byte count does not match the number of originals.");
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            Settings cfg = settings.Snapshot();
            if (lowerBudgets == null || lowerBudgets.Length >= 32)
                throw new ArgumentException("Provide at most 31 additional limits.", nameof(lowerBudgets));
            var limits = (int[])lowerBudgets.Clone();
            long bytes = EstimateScratchBytes(originalCount, baseOrder.Length, fullOrder.Length, cfg)
                + AdditionalScratch(cfg, limits, originalCount, baseOrder.Length);
            if (bytes > cfg.MaxScratchMiB * 1048576L)
                throw new InvalidOperationException("Insufficient scratch memory budget for this anchor.");
            var result = new Result {
                RequestedBudget = cfg.Budget, Profile = ProfileId, EstimatedScratchBytes = bytes,
                BaseCount = baseOrder.Length, FullCount = fullOrder.Length
            };
            var records = MemoryMarshal.Cast<byte, Record>(packedRecords);
            if (records.Length != Total(originalCount)) throw new InvalidDataException("Unsupported record stride.");
            Report(progress, cancellation, "Validating packed records and stereo orders", 0);
            ValidateRecords(records, cancellation);
            var lookup = new int[originalCount];
            ValidateOrder(records, fullOrder, originalCount, cfg.Head.Position, lookup, true, cancellation);
            ValidateOrder(records, baseOrder, originalCount, cfg.Head.Position, lookup, false, cancellation);
            var views = Views(cfg);
            var coarse = new Sample[baseOrder.Length];
            var fine = new Sample[fullOrder.Length];
            var trans = new float[((cfg.Width + Step - 1) / Step) * ((cfg.Height + Step - 1) / Step)];
            for (int i = 0; i < views.Length; ++i)
            {
                Report(progress, cancellation, "Estimating base visibility", .08f + .16f * i / views.Length);
                double coverage = SampleView(records, originalCount, baseOrder, cfg, views[i], i,
                    views.Length, trans, coarse, cancellation);
                if (i < 2) result.BaseCoverage += .5 * coverage;
            }
            for (int i = 0; i < coarse.Length; ++i) result.BaseDiskPixels += coarse[i].Disk;
            result.AutoBudgetApplied = cfg.MaxDiskPixels == 0 && cfg.AutoDiskBudget;
            // Empirical area cap. Preserve a larger share of the footprint where
            // the two base views still have significant mean transmittance.
            result.EffectiveDiskBudget = result.AutoBudgetApplied
                ? result.BaseDiskPixels * (.58 + .24 * (1 - result.BaseCoverage)) : cfg.MaxDiskPixels;
            if (result.AutoBudgetApplied && result.EffectiveDiskBudget <= 0)
                throw new InvalidOperationException("No sampled stereo coverage to estimate an automatic disk budget.");
            for (int i = 0; i < views.Length; ++i)
            {
                Report(progress, cancellation, "Estimating original detail", .24f + .46f * i / views.Length);
                SampleView(records, originalCount, fullOrder, cfg, views[i], i, views.Length, trans, fine, cancellation);
            }
            Report(progress, cancellation, "Refining visible proxy groups", .70f);
            Span<Candidate> candidates = Expand(records, originalCount, baseOrder, lookup, coarse, fine, cfg, result, cancellation);
            int insertedStart = result.BaseCount - result.ExpandedGroups;
            var results = new System.Collections.Generic.List<Result>(limits.Length + 1);
            var buffers = new TrimBuffers(candidates.Length);
            var pixels = cfg.ProtectCoverage ? new CoveragePixel[cfg.Width * cfg.Height] : null;
            bool[] keep = null;
            for (int level = 0; level <= limits.Length; ++level)
            {
                cancellation.ThrowIfCancellationRequested();
                float span = .18f / (limits.Length + 1);
                float start = .82f + level * span;
                double quadScale = 0;
                if (level != 0)
                {
                    int limit = limits[level - 1];
                    // A very small input or strict fill limit may already fit.
                    if (result.Count <= limit) continue;
                    candidates = Subset(candidates, keep, result.Count, ref insertedStart, cancellation);
                    if (result.ParentCount == 0)
                        RankChildren(records, originalCount, candidates, result.SpatialIds, lookup, cfg,
                            views, trans, progress, start, span * .15f, cancellation);
                    if (result.EstimatedQuadPixels > 0 && result.EffectiveDiskBudget > 0)
                        quadScale = result.EstimatedDiskPixels / result.EstimatedQuadPixels;
                    cfg.Budget = limit;
                    result = new Result
                    {
                        RequestedBudget = limit, ParentCount = result.Count,
                        Profile = ProfileId, EstimatedScratchBytes = bytes,
                        BaseCount = result.BaseCount, FullCount = result.FullCount,
                        ExpandedGroups = result.ExpandedGroups, ExpandedBlocks = result.ExpandedBlocks,
                        BaseCoverage = result.BaseCoverage, BaseDiskPixels = result.BaseDiskPixels,
                        EffectiveDiskBudget = result.EffectiveDiskBudget == 0 ? 0
                            : result.EstimatedDiskPixels * limit / result.Count
                    };
                }

                Report(progress, cancellation, $"Balancing up to {cfg.Budget} splats", start + .15f * span);
                keep = Trim(candidates, cfg, result.EffectiveDiskBudget, buffers, cancellation, quadScale);
                if (cfg.ProtectCoverage)
                {
                    Report(progress, cancellation, "Checking isolated coverage across views", start + .20f * span);
                    result.CoverageCandidates = Protect(records, originalCount, candidates, keep, cfg, views,
                        cancellation, result.ParentCount != 0, trans, lookup, pixels);
                    if (result.CoverageCandidates != 0)
                        keep = Trim(candidates, cfg, result.EffectiveDiskBudget, buffers, cancellation, quadScale);
                }
                Report(progress, cancellation, "Ordering spatial slots", start + .88f * span);
                Collect(records, originalCount, lookup, candidates, keep, insertedStart, cfg, result, cancellation);
                results.Add(result);
            }
            Report(progress, cancellation, "Anchor prepared", 1f);
            return results.ToArray();
        }
    }
}
