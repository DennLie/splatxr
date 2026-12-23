using System;
using UnityEngine;

namespace SplatXR
{
    // Bake one priority per refinement step. Measure color variation inside each
    // group that a proxy replaces, using the builder's exact spatial permutation.
    // The player only needs the three resulting floats per cell.
    internal static class QuestLodDetail
    {
        internal static float[] Bake(QuestSplatData[] source, QuestLodTree tree)
        {
            var result = new float[checked(3 * tree.Cells.Length)];
            for (int i = 0; i < tree.Cells.Length; ++i)
            {
                Vector3 v = Factors(source, tree.OriginalIds, tree.Cells[i]);
                result[3 * i] = v.x;
                result[3 * i + 1] = v.y;
                result[3 * i + 2] = v.z;
            }
            return result;
        }

        // Each group starts a new running mean. Only the residual sum carries
        // over, so constant colors remain exactly constant even for non-dyadic RGB.
        private struct ColorVariation
        {
            private double red, green, blue, residual;
            public void Add(Vector4 c, int offset)
            {
                if (offset == 0) { red = c.x; green = c.y; blue = c.z; return; }
                double r = c.x - red, g = c.y - green, b = c.z - blue;
                double inverse = 1.0 / (offset + 1);
                red += r * inverse; green += g * inverse; blue += b * inverse;
                residual += r * (c.x - red) + g * (c.y - green) + b * (c.z - blue);
            }

            public float Factor(double shared)
            {
                // Cap the contrast boost at 5x once local RGB variation reaches 0.1.
                double rms = Math.Sqrt(Math.Max(0, residual / (QuestLodBuilder.CellSize * 3)));
                return (float)(shared * (1 + 4 * Math.Min(1, rms / 0.1)));
            }
        }

        private struct Axis
        {
            private double low, high;
            public void Add(double center, double radius, bool first)
            {
                low = first ? center - radius : Math.Min(low, center - radius);
                high = first ? center + radius : Math.Max(high, center + radius);
            }
            public double Half => (high - low) * 0.5;
        }

        private static bool Unit(float value) => value >= 0 && value <= 1.00001f;

        internal static Vector3 Factors(QuestSplatData[] source, int[] ids, QuestLodCell cell)
        {
            // The final partial cell has groups of different sizes.
            if (cell.Count != QuestLodBuilder.CellSize) return Vector3.one;
            ColorVariation four = default, sixteen = default, sixtyFour = default;
            Axis x = default, y = default, z = default;
            double opacity = 0, area = 0;
            for (int i = 0; i < cell.Count; ++i)
            {
                ref readonly var d = ref source[ids[cell.Start + i]];
                var p = d.CenterOpacity;
                var c = d.Color;
                if (!(p.w >= 0 && p.w <= 1) || !Unit(c.x) || !Unit(c.y) || !Unit(c.z))
                    return Vector3.one;
                double xx = d.CovA.x, xy = d.CovA.y, xz = d.CovA.z;
                double yy = d.CovB.x, yz = d.CovB.y, zz = d.CovB.z;
                if (!double.IsFinite(xx + xy + xz + yy + yz + zz)) return Vector3.one;
                double minors = xx * yy - xy * xy + xx * zz - xz * xz + yy * zz - yz * yz;
                area += Math.Sqrt(Math.Max(0, minors / 3));
                double radius = Math.Sqrt(Math.Max(0, 8 * (xx + yy + zz)));
                x.Add(p.x, radius, i == 0);
                y.Add(p.y, radius, i == 0);
                z.Add(p.z, radius, i == 0);
                opacity += p.w;
                four.Add(c, i & 3);
                sixteen.Add(c, i & 15);
                sixtyFour.Add(c, i & 63);
            }
            double size2 = x.Half*x.Half + y.Half*y.Half + z.Half*z.Half;
            if (!double.IsFinite(size2)) return Vector3.one;
            // Relative projected area avoids spending most of the budget on
            // large, sparse cells. Favor lower mean opacity where merging can
            // lose overlapping layers. Neither term changes the pixel estimate.
            double density = size2 > 1e-14 ? area / size2 : 1;
            double coverage = Math.Sqrt(Math.Clamp(density, 0.25, 4));
            double shared = 1 / (0.4 + 0.6 * (opacity / cell.Count)) * coverage;
            return new Vector3(four.Factor(shared), sixteen.Factor(shared), sixtyFour.Factor(shared));
        }
    }
}
