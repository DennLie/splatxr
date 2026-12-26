using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace SplatXR
{
    internal static partial class QuestAnchorFit
    {
        // Sample a step forward from both sides of the path, facing inward.
        // Match Guard's use of eye separation as the import scale reference.
        static View StepForward(in View head, int sign, float ipd)
        {
            float angle = -sign * 22f * MathF.PI / 180f;
            float c = MathF.Cos(angle), s = MathF.Sin(angle);
            var position = head.Position + (sign * .25f * head.Right + 1.15f * head.Forward) * (ipd / .064f);
            return new View(position, c * head.Right - s * head.Forward, head.Up,
                s * head.Right + c * head.Forward, head.VerticalFovDegrees);
        }

        // Bake one conservative multiplier per complete cell. This changes refinement
        // order only. Every original and every level of the tree remain available.
        internal static float[] DetailFactors(ReadOnlySpan<byte> raw, int originals, Settings[] cameras,
            Action<string, float> progress = null, CancellationToken token = default, bool walking = false)
        {
            token.ThrowIfCancellationRequested();
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Little-endian records required.");
            if (raw.Length != 32 * Total(originals))
                throw new InvalidDataException("Packed record byte count does not match the number of originals.");
            if (cameras == null) throw new ArgumentNullException(nameof(cameras));
            if (cameras.Length == 0 || cameras.Length > 256)
                throw new ArgumentException("Expected 1 to 256 capture viewpoints.", nameof(cameras));

            int cells = (originals + 255) / 256;
            int rays = 0, poses = 0, memory = int.MaxValue;
            var settings = new Settings[cameras.Length];
            var steps = new int[cameras.Length];
            var targets = new View[cameras.Length][];
            for (int i = 0; i < cameras.Length; ++i)
            {
                ValidateSettings(cameras[i]);
                var cfg = settings[i] = cameras[i].Snapshot();
                if (walking && cfg.Guards == null)
                    cfg.Guards = new[]
                    {
                        Guard(cfg.Head, -1, cfg.IPD), Guard(cfg.Head, 1, cfg.IPD),
                        StepForward(cfg.Head, -1, cfg.IPD), StepForward(cfg.Head, 1, cfg.IPD)
                    };
                targets[i] = Views(cfg);
                poses += targets[i].Length;
                memory = Math.Min(memory, cfg.MaxScratchMiB);
                // Keep projection and footprint in display pixels. Only subsample the rays.
                int grid = 1;
                int Count(int step) => ((cfg.Width + step - 1) / step) * ((cfg.Height + step - 1) / step);
                while (Count(grid) > 360000) ++grid;
                steps[i] = grid;
                rays = Math.Max(rays, Count(grid));
            }
            if (14L * originals + 32L * cells + 8L * rays + 2097152 > memory * 1048576L)
                throw new InvalidOperationException("Insufficient scratch memory for visibility calibration.");
            var records = MemoryMarshal.Cast<byte, Record>(raw);
            ValidateRecords(records, token);
            int[] ids = new int[originals], order = new int[originals], slots = new int[originals];
            for (int i = 0; i < originals; ++i) ids[i] = i;
            var bins = new int[65536];
            var keys = new ushort[originals];
            var trans = new float[rays];
            var owner = new int[rays];
            var sums = new Sample[cells];
            var support = new float[cells];
            var best = new float[cells];
            int pass = 0;
            for (int i = 0; i < settings.Length; ++i)
            {
                var cfg = settings[i];
                for (int k = 0; k < targets[i].Length; ++k)
                {
                    var eye = targets[i][k];
                    Report(progress, token, $"Sampling original splats from pose {pass + 1} of {poses}", (float)pass / poses);
                    // Both eyes share the head-centered order. Additional guards
                    // represent separate viewpoints and use their own center.
                    if (k != 1)
                        SortProbe(records, ids, k == 0 ? cfg.Head.Position : eye.Position, bins, keys, order, slots);
                    Array.Clear(sums, 0, sums.Length);
                    SampleView(records, originals, order, cfg, eye, k, targets[i].Length, trans, sums,
                        token, cellGrid: steps[i]);
                    // Summing alpha overestimates a cell's isolated opacity when
                    // its own splats overlap. Recompute that denominator on the
                    // same rays for cells which could still be demoted.
                    int used = 0;
                    for (int j = 0; j < originals / 256; ++j)
                    {
                        ref var cell = ref sums[j];
                        if (best[j] >= .04f || cell.Mass <= 0 || cell.Visible >= .04f * cell.Mass) continue;
                        Array.Copy(ids, 256 * j, slots, used, 256);
                        used += 256;
                        cell.Mass = 0;
                    }
                    if (used > 0)
                    {
                        Array.Clear(owner, 0, owner.Length);
                        SampleView(records, originals, slots.AsSpan(0, used), cfg, eye, k, targets[i].Length,
                            trans, sums, token, cellGrid: steps[i], cellOwner: owner);
                    }
                    for (int j = 0; j < cells; ++j)
                    {
                        ref readonly var cell = ref sums[j];
                        if (cell.Mass <= 0f) continue;
                        support[j] += cell.Mass;
                        best[j] = MathF.Max(best[j], cell.Visible / cell.Mass);
                    }
                    ++pass;
                }
            }

            var result = new float[cells];
            for (int j = 0; j < cells; ++j)
            {
                // A single view with at least 4% transmission protects the cell.
                // Sparse evidence fades to neutral below eight pixels of opacity.
                float factor = MathF.Pow(MathF.Min(1f, (best[j] + .001f) / .041f), .55f);
                result[j] = j == originals / 256 ? 1f : 1f + (factor - 1f) * Clamp(support[j] / 8f);
            }
            Report(progress, token, "Live detail priorities evaluated", 1f);
            return result;
        }
    }
}
