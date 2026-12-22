using System;
using UnityEngine;

namespace SplatXR
{
    internal struct QuestLodView
    {
        public int SplatBudget;
        public float PixelBudget;
        public Vector2 HalfSize;
        public float Near, Far;
        public QuestLodEye Left, Right;
    }

    internal readonly struct QuestLodEye
    {
        private readonly Matrix4x4 clip;
        private readonly Vector4 lens;

        public QuestLodEye(Matrix4x4 clip, Matrix4x4 projection)
        {
            this.clip = clip;
            lens = new Vector4(projection.m00, projection.m11, projection.m02, projection.m12);
        }

        public QuestCellProjection Project(Vector3 center, float extent, in QuestLodView view)
        {
            Vector4 point = clip * new Vector4(center.x, center.y, center.z, 1);
            float x = point.x + lens.z * point.w, y = point.y + lens.w * point.w;
            float u = x / Math.Max(0.0001f, Math.Abs(lens.x));
            float v = y / Math.Max(0.0001f, Math.Abs(lens.y));
            float focal = view.HalfSize.y * Math.Abs(lens.y);
            float distance2 = point.w * point.w + u * u + v * v;
            // Frustum padding protects fast head turns. Keep most of the detail
            // budget for cells actually in view, including the other eye's view.
            float priority = point.w >= view.Near && Math.Abs(point.x) <= 1.1f * point.w &&
                Math.Abs(point.y) <= 1.1f * point.w ? 1f : 0.05f;
            var result = new QuestCellProjection
            {
                AngularScale = priority * focal * focal / Math.Max(0.000001f, distance2)
            };
            if (point.w + extent < view.Near || point.w - extent > view.Far) return result;

            // Avoid a singularity when the camera moves through a cell. Model
            // the centers as distributed across its footprint for edge clipping.
            float z = Math.Max(0.001f, Math.Max(Math.Max(extent, view.Near), point.w));
            float ratio = focal / z;
            float stretch = 1f + 0.5f * Math.Min(2f, (u * u + v * v) / (z * z));
            result.Factor = ratio * ratio * stretch;
            result.Radius = extent * ratio;
            result.MarginX = view.HalfSize.x * (1f - Math.Abs(x / z - lens.z));
            result.MarginY = view.HalfSize.y * (1f - Math.Abs(y / z - lens.w));
            return result;
        }
    }

    internal struct QuestCellProjection
    {
        public float AngularScale, Factor, Radius, MarginX, MarginY;

        public float VisibleArea(float weight, int n, Vector2 halfSize)
        {
            if (Factor <= 0f) return 0f;
            // The shader adds a 0.3 pixel^2 filter and limits each basis to 1024 px.
            float area = Math.Min(4194304f, weight * Factor / n + 9.6f);
            float radius = Math.Min(1024f, Math.Max(0.5f * Mathf.Sqrt(area), Radius));
            if (MarginX >= radius && MarginY >= radius) return area * n;
            float w = Math.Min(MarginX + radius, 2 * Math.Min(halfSize.x, radius));
            float h = Math.Min(MarginY + radius, 2 * Math.Min(halfSize.y, radius));
            return w > 0 && h > 0 ? area * n * (w * h / (4 * radius * radius)) : 0f;
        }
    }

    // One active range per spatial cell. A parent representation and its children
    // are never drawn together. All ranges share a single global transparency sort.
    internal sealed class QuestLodPlanner
    {
        private struct Choice
        {
            public int Level, Previous;
            public float Priority, Score;
            public Vector4 Pixels;
        }

        private readonly QuestLodCell[] cells;
        private readonly int originalCount;
        private readonly Vector4[] weights;
        private readonly Choice[] choices;
        private readonly int[] heap;
        private int heapCount, total, fullCount;
        private double pixels;
        private float scaleSquared, scale;
        private QuestLodView view;

        public float EstimatedPixels => (float)pixels;
        public bool OverBudget => (view.SplatBudget > 0 && total > view.SplatBudget) ||
            (view.PixelBudget > 0 && pixels > view.PixelBudget);

        // Area of a sqrt(8)-sigma quad using the RMS of the three orthogonal
        // projected ellipse areas. This is a scheduling estimate, not GPU timing.
        public static float Weight(in QuestSplatData splat)
        {
            Vector4 a = splat.CovA, b = splat.CovB;
            float minors = a.x * b.x + a.x * b.z + b.x * b.z - a.y * a.y - a.z * a.z - b.y * b.y;
            return 32f * Mathf.Sqrt(Mathf.Max(0, minors / 3f));
        }

        public QuestLodPlanner(QuestLodCell[] cells, int originalCount, Vector4[] weights)
        {
            this.cells = cells;
            this.originalCount = originalCount;
            this.weights = weights;
            choices = new Choice[cells.Length];
            heap = new int[cells.Length];
            for (int i = 0; i < cells.Length; ++i) choices[i].Level = -1;
        }

        public void Begin(QuestLodView view, Matrix4x4 matrix)
        {
            this.view = view;
            scaleSquared = (matrix.GetColumn(0).sqrMagnitude + matrix.GetColumn(1).sqrMagnitude +
                matrix.GetColumn(2).sqrMagnitude) / 3f;
            scale = Mathf.Sqrt(scaleSquared);
            heapCount = total = fullCount = 0;
            pixels = 0;
        }

        public void Consider(int i, Bounds bounds, Matrix4x4 matrix, bool left, bool right)
        {
            ref Choice choice = ref choices[i];
            choice.Previous = choice.Level;
            choice.Level = -1;
            if (!left && !right) return;
            Vector3 center = matrix.MultiplyPoint3x4(bounds.center);
            float extent = bounds.extents.magnitude * scale;
            var l = left ? view.Left.Project(center, extent, view) : default;
            var r = right ? view.Right.Project(center, extent, view) : default;
            var cell = cells[i];
            choice.Priority = Math.Max(l.AngularScale, r.AngularScale) * extent * extent;
            bool unlimited = (view.SplatBudget <= 0 || view.SplatBudget >= originalCount) && view.PixelBudget <= 0;
            choice.Level = unlimited ? 0 : 3;
            for (int k = 0; k <= choice.Level; ++k)
            {
                int n = cell.Size(k);
                float weight = weights[i][k] * scaleSquared;
                choice.Pixels[k] = l.VisibleArea(weight, n, view.HalfSize) + r.VisibleArea(weight, n, view.HalfSize);
            }
            total += cell.Size(choice.Level);
            pixels += choice.Pixels[choice.Level];
            if (choice.Level != 0)
            {
                fullCount += cell.Count;
                heap[heapCount++] = i;
            }
        }

        public void Refine()
        {
            if (heapCount == 0) return;
            // Frustum and crop rejection can make all remaining originals fit.
            if (view.PixelBudget <= 0 && fullCount <= view.SplatBudget)
            {
                total = fullCount;
                pixels = 0;
                for (int j = 0; j < heapCount; ++j)
                {
                    ref Choice c = ref choices[heap[j]];
                    c.Level = 0;
                    pixels += c.Pixels[0];
                }
                heapCount = 0;
                return;
            }

            // Reserve baseline coverage first. Prefer cells with the greatest
            // projected spacing in either eye. Keep a little hysteresis on movement.
            for (int j = 0; j < heapCount; ++j) UpdateScore(heap[j]);
            Heapify();
            while (heapCount > 0)
            {
                int i = heap[0];
                ref Choice choice = ref choices[i];
                var cell = cells[i];
                int level = choice.Level;
                if (view.SplatBudget > 0 && total + cell.Size(level - 1) - cell.Size(level) > view.SplatBudget)
                {
                    // Counts never decrease. Discard all unaffordable steps in
                    // one pass, keeping free and partial-cell upgrades eligible.
                    int keep = 0;
                    for (int j = 1; j < heapCount; ++j)
                    {
                        int id = heap[j], k = choices[id].Level;
                        if (total + cells[id].Size(k - 1) - cells[id].Size(k) <= view.SplatBudget)
                            heap[keep++] = id;
                    }
                    heapCount = keep;
                    Heapify();
                    continue;
                }
                for (int finer = level - 1; finer >= 0; --finer)
                {
                    int next = total + cell.Size(finer) - cell.Size(level);
                    if (view.SplatBudget > 0 && next > view.SplatBudget) break;
                    double cost = pixels + choice.Pixels[finer] - choice.Pixels[level];
                    // Merged ellipses can be larger than their children. Allow
                    // skipping an expensive intermediate level or reducing an overrun.
                    if (view.PixelBudget > 0 && cost > view.PixelBudget && cost >= pixels) continue;
                    total = next;
                    pixels = cost;
                    choice.Level = finer;
                    break;
                }
                // Only the root changed. Replace it with its next refinement
                // or remove it, then restore the heap with a single sift.
                if (choice.Level < level && choice.Level > 0) UpdateScore(i);
                else i = heap[--heapCount];
                if (heapCount > 0) SiftDown(0, i);
            }
        }

        public bool Range(int index, out int start, out int count, out bool proxy)
        {
            int level = choices[index].Level;
            proxy = level > 0;
            if (level < 0)
            {
                start = count = 0;
                return false;
            }
            start = cells[index].Offset(level) + (proxy ? originalCount : 0);
            count = cells[index].Size(level);
            return true;
        }

        private bool Higher(int a, int b)
        {
            float x = choices[a].Score, y = choices[b].Score;
            return x > y || (x == y && a < b);
        }

        private void UpdateScore(int cell)
        {
            ref Choice c = ref choices[cell];
            c.Score = c.Priority * (c.Previous >= 0 && c.Previous < c.Level ? 1.15f : 1f) / cells[cell].Size(c.Level);
        }

        private void Heapify()
        {
            for (int p = heapCount / 2 - 1; p >= 0; --p)
                SiftDown(p, heap[p]);
        }

        private void SiftDown(int p, int cell)
        {
            while (2 * p + 1 < heapCount)
            {
                int child = 2 * p + 1;
                if (child + 1 < heapCount && Higher(heap[child + 1], heap[child])) ++child;
                if (!Higher(heap[child], cell)) break;
                heap[p] = heap[child];
                p = child;
            }
            heap[p] = cell;
        }
    }
}
