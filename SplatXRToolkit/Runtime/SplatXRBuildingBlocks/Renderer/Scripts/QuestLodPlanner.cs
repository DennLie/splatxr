using System;
using UnityEngine;

namespace SplatXR
{
    internal struct QuestLodView
    {
        public int SplatBudget;
        public float PixelBudget;
        public float PeripheralReduction;
        public bool PrioritizeLocalDetail;
        public bool StabilizeLod;
        public bool SkipPixelEstimate;
        internal bool FillVisible, ExactDistance;
        // Independent, offline views cannot retain the previous camera's levels.
        public bool ResetHistory;
        // A cancelled expansion must not feed its unused levels to a new view.
        internal bool DiscardLastLevels;
        public Vector2 HalfSize;
        public float Near, Far;
        public QuestLodEye Left, Right;
    }

    internal readonly struct QuestLodEye
    {
        private readonly Matrix4x4 clip;
        private readonly Vector2 offset;
        private readonly Vector4 detail;
        private readonly float fx, fy, maxAxis, focalY;

        public QuestLodEye(Matrix4x4 clip, Matrix4x4 projection, QuestTurn turn = default)
        {
            this.clip = clip;
            offset = new Vector2(projection.m02, projection.m12);
            detail = turn.Limits(projection, true);
            fx = Math.Max(0.0001f, Math.Abs(projection.m00));
            focalY = Math.Abs(projection.m11);
            fy = Math.Max(0.0001f, focalY);
            maxAxis = Math.Max(fx, fy);
        }

        // The same culling matrix can still have a different optical center.
        internal bool SameProjection(in QuestLodEye other) =>
            clip.Equals(other.clip) && offset.Equals(other.offset) && detail.Equals(other.detail) &&
            fx == other.fx && fy == other.fy && focalY == other.focalY;

        // Both projection paths use the same frustum and radial weights.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private float Weight(float px, float py, float depth, float dx, float dy, float extent, in QuestLodView view)
        {
            // Frustum padding protects fast head turns. Keep most of the detail
            // budget for cells actually in view, including the other eye's view.
            float priority;
            if (view.StabilizeLod)
            {
                // A hard step in priority swaps entire cells near the padded
                // edge. Taper around it in clip space. Give a cell that still
                // reaches into the image a wider transition than a small cell.
                priority = 0.1f;
                if (depth >= view.Near && depth > 0f)
                {
                    float margin = Math.Min(Math.Min(px - detail.x * depth, detail.y * depth - px),
                        Math.Min(py - detail.z * depth, detail.w * depth - py));
                    float extra = 1.5f * extent * maxAxis;
                    float a = Mathf.Clamp01((margin + 0.13f * depth + extra) /
                        (0.4f * depth + 1.5f * extra));
                    priority += (1f - 0.1f) * a * a * (3f - 2f * a);
                }
            }
            else
            {
                priority = depth >= view.Near &&
                    px >= detail.x * depth && px <= detail.y * depth &&
                    py >= detail.z * depth && py <= detail.w * depth ? 1f : 0.05f;
            }
            if (view.PeripheralReduction > 0f && depth > view.Near)
            {
                // Screen center differs from the optical axis for asymmetric eyes.
                // Taper refinement from 15 to 35 degrees, giving broad cells
                // some credit for extending toward the center. Costs stay unchanged.
                const float inner = 0.2679492f, outer = 0.70020754f;
                float eccentricity = Math.Max(0f, Mathf.Sqrt(dx * dx + dy * dy) - 0.35f * extent) / depth;
                float t = Mathf.Clamp01((eccentricity - inner) / (outer - inner));
                priority *= 1f - view.PeripheralReduction * (t * t * (3f - 2f * t));
            }
            return priority;
        }

        // Squared tangent of the center direction, relative to the image
        // midpoint. The existing base plan already accounts for cell extent.
        internal float CenterDistance2(Vector3 center, float near)
        {
            if (maxAxis == 0f) return float.MaxValue;
            float w = clip.m30 * center.x + clip.m31 * center.y + clip.m32 * center.z + clip.m33;
            if (!(w > near)) return float.MaxValue;
            float x = (clip.m00 * center.x + clip.m01 * center.y + clip.m02 * center.z + clip.m03) / fx;
            float y = (clip.m10 * center.x + clip.m11 * center.y + clip.m12 * center.z + clip.m13) / fy;
            return (x * x + y * y) / (w * w);
        }

        // A count-only view needs neither clip Z nor the projected pixel bounds.
        // Preserve the dot product order used by Matrix4x4 * Vector4, including
        // the eye offsets. Store x and y before division to preserve Mono's
        // rounding. Only reuse the division on a symmetric axis.
        internal float ProjectPriority(Vector3 center, float extent, in QuestLodView view)
        {
            if (maxAxis == 0f) return 0f;
            float px = clip.m00 * center.x + clip.m01 * center.y + clip.m02 * center.z + clip.m03;
            float py = clip.m10 * center.x + clip.m11 * center.y + clip.m12 * center.z + clip.m13;
            float depth = clip.m30 * center.x + clip.m31 * center.y + clip.m32 * center.z + clip.m33;
            float dx = px / fx, dy = py / fy;
            float x = px + offset.x * depth, y = py + offset.y * depth;
            float u = offset.x == 0f ? dx : x / fx;
            float v = offset.y == 0f ? dy : y / fy;
            float distance2 = depth * depth + u * u + v * v;
            float focal = view.HalfSize.y * focalY;
            float priority = Weight(px, py, depth, dx, dy, extent, view);
            // Mono may retain extra precision in an expression result. Match
            // the float field in QuestCellProjection before comparing eyes.
            return (float)(priority * focal * focal / Math.Max(0.000001f, distance2));
        }

        public QuestCellProjection Project(Vector3 center, float extent, in QuestLodView view)
        {
            Vector4 point = clip * new Vector4(center.x, center.y, center.z, 1);
            float x = point.x + offset.x * point.w, y = point.y + offset.y * point.w;
            // Default-initialized views have no projection. Preserve zero
            // angular weight and pixel area even for those placeholder eyes.
            float scaleX = maxAxis == 0f ? .0001f : fx;
            float scaleY = maxAxis == 0f ? .0001f : fy;
            float u = x / scaleX, v = y / scaleY;
            float focal = view.HalfSize.y * focalY;
            float distance2 = point.w * point.w + u * u + v * v;
            float priority = Weight(point.x, point.y, point.w, point.x / scaleX, point.y / scaleY, extent, view);
            var result = new QuestCellProjection
            {
                AngularScale = priority * focal * focal / Math.Max(0.000001f, distance2)
            };
            if (view.SkipPixelEstimate || point.w + extent < view.Near || point.w - extent > view.Far)
                return result;

            // Avoid a singularity when the camera moves through a cell. Model
            // the centers as distributed across its footprint for edge clipping.
            float z = Math.Max(0.001f, Math.Max(Math.Max(extent, view.Near), point.w));
            // Approximate the fraction of centers in front of the near plane
            // by the volume of a spherical cap. Keep the full cell for selection.
            if (extent > 0f && point.w - extent < view.Near)
            {
                float t = Math.Min(1f, Math.Max(0f, 0.5f + 0.5f * (point.w - view.Near) / extent));
                result.NearCoverage = t * t * (3f - 2f * t);
            }
            else result.NearCoverage = 1f;
            float ratio = focal / z;
            float stretch = 1f + 0.5f * Math.Min(2f, (u * u + v * v) / (z * z));
            result.Factor = ratio * ratio * stretch;
            result.Radius = extent * ratio;
            result.MarginX = view.HalfSize.x * (1f - Math.Abs(x / z - offset.x));
            result.MarginY = view.HalfSize.y * (1f - Math.Abs(y / z - offset.y));
            return result;
        }
    }

    internal struct QuestCellProjection
    {
        public float AngularScale, Factor, Radius, MarginX, MarginY, NearCoverage;

        public float VisibleArea(float weight, int n, Vector2 halfSize)
        {
            if (Factor <= 0f) return 0f;
            // The shader adds a 0.3 pixel^2 filter and limits each basis to 1024 px.
            float area = Math.Min(4194304f, weight * Factor / n + 9.6f);
            float radius = Math.Min(1024f, Math.Max(0.5f * Mathf.Sqrt(area), Radius));
            float cost = area * n * NearCoverage;
            if (MarginX >= radius && MarginY >= radius) return cost;
            float w = Math.Min(MarginX + radius, 2 * Math.Min(halfSize.x, radius));
            float h = Math.Min(MarginY + radius, 2 * Math.Min(halfSize.y, radius));
            return w > 0 && h > 0 ? cost * (w * h / (4 * radius * radius)) : 0f;
        }
    }

    // One active range per spatial cell. A parent representation and its children
    // are never drawn together. All ranges share a single global transparency sort.
    internal sealed class QuestLodPlanner
    {
        private struct Choice
        {
            // Levels are -1..3. Pack both to reuse the existing storage
            // for a pending-cell link during count-only refinement.
            public sbyte Level;
            public byte Supplemental; // bit 0 current, bit 1 previous. Base decisions stay independent.
            public sbyte Previous;
            public byte PendingEyes;
            public int Next;
            public float Priority;
            public Vector4 Pixels;
        }

        private readonly QuestLodCell[] cells;
        private readonly int originalCount;
        private readonly Vector4[] weights;
        private readonly float[] bakedDetail;
        private float[] detail;
        private readonly Choice[] choices;
        // Keep the comparison key next to its cell ID so each heap level
        // needs only consecutive reads, even when the cells are far apart.
        private struct Step
        {
            public int Cell;
            public float Score;
        }

        private readonly Step[] heap;
        private int heapCount, total, fullCount;
        // All ordinary 256-splat cells cost at least 12 to refine.
        // -1: uniform. -2: multiple exceptions, keep the general algorithm.
        private readonly int exceptionalCell = -1;
        private double pixels;
        private float scaleSquared, scale;
        private QuestLodView view;
        private Bounds[] centerBounds;
        private Matrix4x4 toWorld;

        // Includes all base ranges before individual frustum and crop tests.
        // After a rejection, supplemental steps can use the remaining slots.
        // May exceed the requested budget when even the coarsest level is too large.
        public int PlannedCount => total;
        // Edge rejection can free a whole upgrade. Size the fill pass for
        // block-visible originals only, independent of prior sort capacity.
        internal int FillCapacity => Math.Min(fullCount, view.SplatBudget);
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

        public QuestLodPlanner(QuestLodCell[] cells, int originalCount, Vector4[] weights, float[] detail = null)
        {
            this.cells = cells;
            this.originalCount = originalCount;
            this.weights = weights;
            bakedDetail = detail;
            for (int i = 0; i < cells.Length; ++i)
            {
                if (cells[i].Count == 256) continue;
                if (exceptionalCell != -1) { exceptionalCell = -2; break; }
                exceptionalCell = i;
            }
            choices = new Choice[cells.Length];
            heap = new Step[cells.Length];
            ResetLevels();
        }

        private sbyte[] beforePulse;
        // A newly enabled fill starts at full admission, even when the
        // camera already owns a stable base plan. Save the input for pulses.
        private bool previousFill, pulseFill;

        // Replay the inputs, not the result of the last refinement. A second
        // retention bonus on its output can change a budget-limited selection.
        internal void SavePulseHistory()
        {
            pulseFill = previousFill;
            beforePulse ??= new sbyte[choices.Length];
            for (int i = 0; i < choices.Length; ++i)
                beforePulse[i] = (sbyte)(((choices[i].Previous + 1) << 1) | (choices[i].Supplemental >> 1));
        }

        internal void RestorePulseHistory()
        {
            view.FillVisible = pulseFill;
            for (int i = 0; i < choices.Length; ++i)
            {
                choices[i].Level = (sbyte)((beforePulse[i] >> 1) - 1);
                choices[i].Supplemental = (byte)(beforePulse[i] & 1);
            }
        }

        private void ResetLevels()
        {
            for (int i = 0; i < choices.Length; ++i)
            {
                choices[i].Level = -1;
                choices[i].Supplemental = 0;
            }
        }

        public void Begin(QuestLodView view, Matrix4x4 matrix, Bounds[] centers = null)
        {
            // Only the selector supplies these immutable bounds. Standalone
            // callers that pass individual bounds retain eager evaluation.
            centerBounds = centers;
            toWorld = matrix;
            bool policyChanged = this.view.StabilizeLod != view.StabilizeLod;
            if (!view.DiscardLastLevels) previousFill = this.view.FillVisible;
            this.view = view;
            // A pixel limit must always see the full stereo cost, including
            // when the limit is enabled between successive sorts.
            this.view.SkipPixelEstimate &= view.PixelBudget <= 0f;
            var nextDetail = view.PrioritizeLocalDetail ? bakedDetail : null;
            // Switching scoring policies must discard the previous policy's retention bonus.
            if (view.ResetHistory || policyChanged || nextDetail != detail) ResetLevels();
            else if (view.DiscardLastLevels)
            {
                for (int i = 0; i < choices.Length; ++i)
                {
                    choices[i].Level = choices[i].Previous;
                    choices[i].Supplemental >>= 1;
                }
            }
            detail = nextDetail;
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
            choice.Supplemental = (byte)((choice.Supplemental & 1) << 1);
            choice.PendingEyes = 0;
            choice.Level = -1;
            if (!left && !right) return;
            Vector3 center = matrix.MultiplyPoint3x4(bounds.center);
            float extent = bounds.extents.magnitude * scale;
            var cell = cells[i];
            bool unlimited = (view.SplatBudget <= 0 || view.SplatBudget >= originalCount) && view.PixelBudget <= 0;
            choice.Level = (sbyte)(unlimited ? 0 : 3);
            if (view.SkipPixelEstimate)
            {
                float l = left ? view.Left.ProjectPriority(center, extent, view) : 0f;
                float r = right ? view.Right.ProjectPriority(center, extent, view) : 0f;
                choice.Priority = Math.Max(l, r) * extent * extent;
                // Refine can reuse this cell after a pass with costs enabled.
                // Keep all four levels at zero, even on an unlimited view.
                choice.Pixels = default;
            }
            else
            {
                var l = left ? view.Left.Project(center, extent, view) : default;
                var r = right ? view.Right.Project(center, extent, view) : default;
                choice.Priority = Math.Max(l.AngularScale, r.AngularScale) * extent * extent;
                // A count-only decision never consults pixel costs. Guess how
                // far to evaluate from the previous level, never the chosen level.
                int first = choice.Level == 3 && choice.Previous > 0 && view.PixelBudget <= 0f &&
                    centerBounds != null ? choice.Previous : 0;
                if (first > 0) choice.PendingEyes = (byte)((left ? 1 : 0) | (right ? 2 : 0));
                for (int k = first; k <= choice.Level; ++k)
                {
                    int n = cell.Size(k);
                    float weight = weights[i][k] * scaleSquared;
                    choice.Pixels[k] = l.VisibleArea(weight, n, view.HalfSize) + r.VisibleArea(weight, n, view.HalfSize);
                }
            }
            total += cell.Size(choice.Level);
            pixels += choice.Pixels[choice.Level];
            if (choice.Level != 0)
            {
                fullCount += cell.Count;
                heap[heapCount++].Cell = i;
            }
        }

        // Recreate the projections only if this cell actually becomes finer
        // than predicted. Use the same eye masks, rounding and summation order.
        private void CompletePixels(int i, ref Choice choice)
        {
            Bounds bounds = centerBounds[i];
            Vector3 center = toWorld.MultiplyPoint3x4(bounds.center);
            float extent = bounds.extents.magnitude * scale;
            var l = (choice.PendingEyes & 1) != 0 ? view.Left.Project(center, extent, view) : default;
            var r = (choice.PendingEyes & 2) != 0 ? view.Right.Project(center, extent, view) : default;
            var cell = cells[i];
            for (int k = 0; k < choice.Previous; ++k)
            {
                int n = cell.Size(k);
                float weight = weights[i][k] * scaleSquared;
                choice.Pixels[k] = l.VisibleArea(weight, n, view.HalfSize) + r.VisibleArea(weight, n, view.HalfSize);
            }
            choice.PendingEyes = 0;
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
                    ref Choice c = ref choices[heap[j].Cell];
                    if (c.PendingEyes != 0) CompletePixels(heap[j].Cell, ref c);
                    c.Level = 0;
                    pixels += c.Pixels[0];
                }
                heapCount = 0;
                return;
            }

            if (view.PixelBudget <= 0f && heapCount >= 512 && RefineByCount()) return;

            // Reserve baseline coverage first. Prefer cells with the greatest
            // projected spacing in either eye. Keep a little hysteresis on movement.
            for (int j = 0; j < heapCount; ++j) heap[j].Score = Score(heap[j].Cell);
            RefineHeap(default, -1);
        }

        private void RefineHeap(Span<int> first, int band)
        {
            Heapify();
            while (heapCount > 0)
            {
                Step root = heap[0];
                int i = root.Cell;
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
                        int id = heap[j].Cell, k = choices[id].Level;
                        if (total + cells[id].Size(k - 1) - cells[id].Size(k) <= view.SplatBudget)
                            heap[keep++] = heap[j];
                    }
                    heapCount = keep;
                    Heapify();
                    continue;
                }
                for (int finer = level - 1; finer >= 0; --finer)
                {
                    int next = total + cell.Size(finer) - cell.Size(level);
                    if (view.SplatBudget > 0 && next > view.SplatBudget) break;
                    if (choice.PendingEyes != 0 && finer < choice.Previous) CompletePixels(i, ref choice);
                    double cost = pixels + choice.Pixels[finer] - choice.Pixels[level];
                    // Merged ellipses can be larger than their children. Allow
                    // skipping an expensive intermediate level or reducing an overrun.
                    if (view.PixelBudget > 0 && cost > view.PixelBudget && cost >= pixels) continue;
                    total = next;
                    pixels = cost;
                    choice.Level = (sbyte)finer;
                    break;
                }
                // Only the root changed. Replace it with its next refinement
                // or remove it, then restore the heap with a single sift.
                if (choice.Level < level && choice.Level > 0)
                {
                    root.Score = Score(i);
                    int lower = band > 0 ? Band(root.Score) : band;
                    if (lower < band)
                    {
                        choice.Next = first[lower];
                        first[lower] = i + 1;
                        root = heap[--heapCount];
                    }
                }
                else root = heap[--heapCount];
                if (heapCount > 0) SiftDown(0, root);
            }
        }

        // Positive IEEE floats sort by their bit pattern. Clamping only merges
        // edge buckets. The exact float and cell index still order every heap.
        private static int Band(float score)
        {
            // 32 bins per exponent from 2^-12 up to 2^20.
            int k = (BitConverter.SingleToInt32Bits(score) >> 18) - (115 << 5);
            return k < 0 ? 0 : k > 1023 ? 1023 : k;
        }

        // Every refinement keeps or decreases its score: count grows, the
        // prior-level bonus can only disappear and baked detail is monotone.
        // Consume one priority band at a time, keeping exact order within it.
        private bool RefineByCount()
        {
            Span<int> first = stackalloc int[1024];
            first.Clear();
            // Use one-based links. Maintain the input heap for a fallback
            // if a bad projection has produced an unordered key.
            for (int j = 0; j < heapCount; ++j)
            {
                int id = heap[j].Cell;
                float score = Score(id);
                if (!(score >= 0f)) return false;
                int band = Band(score);
                choices[id].Next = first[band];
                first[band] = id + 1;
            }

            heapCount = 0;
            int budget = view.SplatBudget;
            for (int band = first.Length - 1; band >= 0; --band)
            {
                if (first[band] == 0) continue;
                if (budget - total < 12 && exceptionalCell != -2)
                {
                    // Counts never decrease. Only this cell could still gain
                    // levels, including free upgrades. Keep normal arithmetic.
                    int id = exceptionalCell;
                    if (id >= 0 && choices[id].Level > 0)
                    {
                        heap[0] = new Step { Cell = id, Score = Score(id) };
                        heapCount = 1;
                        RefineHeap(default, -1);
                    }
                    break;
                }
                // Even when a full upgrade no longer fits, a partial cell
                // may still be affordable, including a zero-cost refinement.
                for (int link = first[band]; link != 0; link = choices[link - 1].Next)
                {
                    int id = link - 1, k = choices[id].Level;
                    if (total + cells[id].Size(k - 1) - cells[id].Size(k) <= budget)
                        heap[heapCount++] = new Step { Cell = id, Score = Score(id) };
                }
                if (heapCount > 0) RefineHeap(first, band);
            }
            return true;
        }

        // Refine has drained the base heap. Use its links and heap again for
        // one independently retained step on complete, fully visible cells.
        internal void OfferVisible(int i)
        {
            ref Choice c = ref choices[i];
            int old = c.Level;
            if (old <= 0 || cells[i].Count != 256) return;
            float score = Score(i);
            if (!(score > 0f)) return;

            Vector3 p = toWorld.MultiplyPoint3x4(centerBounds[i].center);
            float r2 = Math.Min(view.Left.CenterDistance2(p, view.Near), view.Right.CenterDistance2(p, view.Near));
            // Smoothly taper only the spare budget between 15 and 35 degrees.
            const float inner = .07179677f, outer = .4902906f;
            float t = Mathf.Clamp01((outer - r2) / (outer - inner));
            score *= 1f + 11f * t * t * (3f - 2f * t);
            if (old == 1) score *= 1.8f; // favor real samples over an intermediate proxy step

            // Score already retains a step from a finer base level. Retain the
            // supplemental level separately so it cannot bias the next base plan.
            bool retained = c.Previous == old && (c.Supplemental & 2) != 0;
            if (retained) score *= 2.15f;
            // Leave two 192-slot steps of admission hysteresis on a running
            // view. Restore existing detail up to the cap, fill reset views fully.
            c.Next = 3 * cells[i].Size(old) + (!previousFill || retained || c.Previous < old ? 0 : 384);
            heap[heapCount++] = new Step { Cell = i, Score = score };
        }

        internal int PromoteVisible(int room)
        {
            int before = room;
            Heapify();
            while (heapCount > 0 && room >= 12)
            {
                int i = heap[0].Cell;
                ref Choice c = ref choices[i];
                if (c.Next > room)
                {
                    // Monotone room and only three step costs with two thresholds.
                    int keep = 0;
                    for (int j = 1; j < heapCount; ++j)
                        if (choices[heap[j].Cell].Next <= room) heap[keep++] = heap[j];
                    heapCount = keep;
                    Heapify();
                    continue;
                }
                room -= 3 * cells[i].Size(c.Level);
                c.Supplemental |= 1;
                if (--heapCount > 0) SiftDown(0, heap[heapCount]);
            }
            heapCount = 0;
            return before - room;
        }

        public bool Range(int index, out int start, out int count, out bool proxy)
        {
            int level = choices[index].Level - (choices[index].Supplemental & 1);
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

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static bool Higher(in Step a, in Step b) =>
            a.Score > b.Score || (a.Score == b.Score && a.Cell < b.Cell);

        private float Score(int cell)
        {
            ref Choice c = ref choices[cell];
            // Score is called only for levels 1..3. Preserve pixel cost and coverage.
            float priority = c.Priority;
            if (detail != null) priority *= detail[3 * cell + c.Level - 1];
            // The bonus applies only to steps restoring a previously held
            // level, so the scores within a cell are still non-increasing.
            float retention = view.StabilizeLod ? 2.15f : 1.15f;
            return priority * (c.Previous >= 0 && c.Previous < c.Level ? retention : 1f) / cells[cell].Size(c.Level);
        }

        private void Heapify()
        {
            // Four adjacent children per parent halve the number of dependent
            // reads on a descent compared with a binary heap.
            for (int p = (heapCount + 2) / 4 - 1; p >= 0; --p)
                SiftDown(p, heap[p]);
        }

        private void SiftDown(int p, Step cell)
        {
            while (4 * p + 1 < heapCount)
            {
                int first = 4 * p + 1;
                int child = first;
                if (first + 1 < heapCount && Higher(heap[first + 1], heap[child])) child = first + 1;
                if (first + 2 < heapCount && Higher(heap[first + 2], heap[child])) child = first + 2;
                if (first + 3 < heapCount && Higher(heap[first + 3], heap[child])) child = first + 3;
                if (!Higher(heap[child], cell)) break;
                heap[p] = heap[child];
                p = child;
            }
            heap[p] = cell;
        }
    }
}
