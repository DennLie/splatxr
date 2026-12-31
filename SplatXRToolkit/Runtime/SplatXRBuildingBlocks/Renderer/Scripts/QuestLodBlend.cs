using System;
using UnityEngine;

namespace SplatXR
{
    // One instance per live selector. The main thread owns publication and age.
    // The single worker owns its scratch from Capture until the Task is joined.
    internal sealed class QuestLodBlend
    {
        internal const int MaxGroups = 5, MaxExtra = 80;
        private const float CentralCone2 = .07179677f; // tan^2(15 degrees)
        private const float FallbackCone2 = 1f / 3f;   // tan^2(30 degrees)

        // Classify once in the existing packed proxy load loop. The cut is
        // the first positive binary16 value >= 1/255, then 0.5.
        internal static byte AlphaClass(uint blueOpacity)
        {
            uint a = blueOpacity >> 16;
            return a < 0x1c05u || a > 0x3c00u ? (byte)0 : a < 0x3800u ? (byte)1 : (byte)2;
        }

        // Four opacity classes per byte. Keep no packed CPU record alive.
        internal static void SetClass(byte[] table, int i, byte value)
        {
            int shift = (i & 3) * 2;
            table[i >> 2] = (byte)((table[i >> 2] & ~(3 << shift)) | (value << shift));
        }

        private static int Opacity(byte[] table, int i) =>
            (table[i >> 2] >> ((i & 3) * 2)) & 3;

        // Projection times view times localToWorld, BEFORE folding in the sort
        // camera's position. Use the actual image center as in QuestLodEye.Weight.
        internal readonly struct Pose
        {
            private readonly Matrix4x4 left, right;
            private readonly float near, far;
            internal bool Valid => near > 0f && far > near && far < float.PositiveInfinity;
            internal readonly bool AllowFallback;

            internal Pose(Matrix4x4 leftLocalClip, Matrix4x4 rightLocalClip,
                in Matrix4x4 lp, in Matrix4x4 rp, float near, float far, bool allowFallback = false)
            {
                bool l = Normalize(ref leftLocalClip, lp), r = Normalize(ref rightLocalClip, rp);
                left = leftLocalClip;
                right = rightLocalClip;
                this.near = l && r ? near : 0f;
                this.far = far;
                AllowFallback = allowFallback;
            }

            private static bool Finite(float v) => v >= float.MinValue && v <= float.MaxValue;

            private static bool Normalize(ref Matrix4x4 m, in Matrix4x4 projection)
            {
                if (!(Math.Abs(projection.m00) > 0f && Math.Abs(projection.m11) > 0f)) return false;
                float x = 1f / Math.Abs(projection.m00), y = 1f / Math.Abs(projection.m11);
                if (!(x > 0f && y > 0f && Finite(x) && Finite(y))) return false;
                m.m00 *= x; m.m01 *= x; m.m02 *= x; m.m03 *= x;
                m.m10 *= y; m.m11 *= y; m.m12 *= y; m.m13 *= y;
                return (m.m00 != 0f || m.m01 != 0f || m.m02 != 0f) &&
                    (m.m10 != 0f || m.m11 != 0f || m.m12 != 0f) &&
                    (m.m30 != 0f || m.m31 != 0f || m.m32 != 0f) &&
                    Finite(m.m00) && Finite(m.m01) && Finite(m.m02) && Finite(m.m03) &&
                    Finite(m.m10) && Finite(m.m11) && Finite(m.m12) && Finite(m.m13) &&
                    Finite(m.m30) && Finite(m.m31) && Finite(m.m32) && Finite(m.m33);
            }

            private float Eye(in Matrix4x4 m, in Vector3 p)
            {
                float z = m.m30 * p.x + m.m31 * p.y + m.m32 * p.z + m.m33;
                if (!(z > near && z < far)) return float.PositiveInfinity;
                float x = m.m00 * p.x + m.m01 * p.y + m.m02 * p.z + m.m03;
                float y = m.m10 * p.x + m.m11 * p.y + m.m12 * p.z + m.m13;
                x /= z;
                y /= z;
                return x * x + y * y;
            }

            internal bool Inside(in Vector3 p, ref float worst, float cone2 = CentralCone2)
            {
                worst = Math.Max(worst, Eye(left, p));
                if (!(worst <= cone2)) return false;
                worst = Math.Max(worst, Eye(right, p));
                return worst <= cone2;
            }
        }

        internal struct Group
        {
            internal int OldBase, NewBase, NewCount, Quarter;
            internal bool Compensate;
        }

        // A value token bound to the exact order. No reference into mutable
        // builder scratch. A parked order needs only its endpoint packet.
        internal struct Packet
        {
            internal long Token, Parent;
            internal int Count;
            private Group a, b, c, d, e;

            internal Group this[int i]
            {
                get
                {
                    switch (i)
                    {
                        case 0: return a;
                        case 1: return b;
                        case 2: return c;
                        case 3: return d;
                        case 4: return e;
                        default: throw new ArgumentOutOfRangeException(nameof(i));
                    }
                }
                set
                {
                    switch (i)
                    {
                        case 0: a = value; break;
                        case 1: b = value; break;
                        case 2: c = value; break;
                        case 3: d = value; break;
                        case 4: e = value; break;
                        default: throw new ArgumentOutOfRangeException(nameof(i));
                    }
                }
            }

            internal int Find(int newBase)
            {
                for (int i = 0; i < Count; ++i)
                    if (this[i].NewBase == newBase) return i;
                return -1;
            }

            internal Packet Endpoint()
            {
                Packet result = this;
                for (int i = 0; i < Count; ++i)
                {
                    Group g = this[i];
                    g.Quarter = 4;
                    result[i] = g;
                }
                return result;
            }
        }

        // Keep only the positions of outgoing entries. This belongs to the
        // displayed order even while another job is sorting its candidate.
        private readonly int[] oldPositions = new int[MaxExtra];
        private int oldCount;
        internal int Extras => oldCount;

        // Only between Publish and the next Capture on the main thread.
        internal Worker JoinedGroupWorker => !outstanding && worker.Finished &&
            worker.Output.Token == uploaded.Token ? worker : null;

        // A draw with a different material needs a clean order. Remove
        // outgoing entries in place. Never just truncate a sorted order.
        internal int Compact(int[] mixed, int count) =>
            Compact(mixed, count, oldPositions, oldCount);

        internal static int Compact(int[] mixed, int count, int[] oldPositions, int oldCount)
        {
            if (oldCount == 0) return count;
            for (int i = 1; i < oldCount; ++i)
            {
                int position = oldPositions[i], j = i;
                while (j > 0 && oldPositions[j - 1] > position)
                {
                    oldPositions[j] = oldPositions[j - 1];
                    --j;
                }
                oldPositions[j] = position;
            }
            int source = 0;
            for (int i = 0; i < oldCount; ++i)
            {
                int next = oldPositions[i];
                if (next < source || next >= count)
                    throw new InvalidOperationException("Stale proxy insertion.");
                if (i > 0 && next > source)
                    Array.Copy(mixed, source, mixed, source - i, next - source);
                source = next + 1;
            }
            if (source < count)
                Array.Copy(mixed, source, mixed, source - oldCount, count - source);
            return count - oldCount;
        }

        private readonly byte[] laneA, laneB, laneC;
        private readonly Worker worker;
        private byte[] published, drawn;
        private long sequence;
        private bool outstanding, usingDrawn;
        private Packet uploaded, submitted;
        private Pose selectedPose, drawnPose;
        private int lastFrame;

        internal QuestLodBlend(QuestLodCell[] cells, int originalCount, Vector3[] centers, byte[] proxyAlpha)
        {
            if (cells == null || centers == null || originalCount <= 0 ||
                proxyAlpha == null || proxyAlpha.Length != (centers.Length - originalCount + 3) / 4)
                throw new ArgumentException("Expected one opacity class per proxy.");
            laneA = new byte[cells.Length];
            laneB = new byte[cells.Length];
            laneC = new byte[cells.Length];
            worker = new Worker(cells, originalCount, centers, proxyAlpha);
        }

        // Call before Task.Run. A just-uploaded order may not have been drawn
        // yet. Its child is provisional until the parent is actually submitted.
        internal Worker Capture(in Pose pose, int cap, int frame = 0, bool allowSubmit = false)
        {
            if (outstanding || !pose.Valid || cap <= 0)
                throw new InvalidOperationException("Need one eligible live request at a time.");
            outstanding = true;
            // The currently uploaded list may be only a preload. A hidden
            // request starts from the last visible levels and pose, including
            // when multiple unsubmitted orders have replaced one another.
            // Neither of those arrays may be modified by the worker.
            byte[] spare = laneA != published && laneA != drawn ? laneA :
                           laneB != published && laneB != drawn ? laneB : laneC;
            usingDrawn = !allowSubmit;
            Packet source = usingDrawn ? submitted : Weights(frame);
            worker.Reset(++sequence, cap, usingDrawn ? drawn : published, spare,
                source, source.Token == submitted.Token ? drawnPose : selectedPose, pose);
            return worker;
        }

        // After joining and BEFORE uploading. Do not lose quarter 3 when
        // a predicted submission failed or was hidden. Keep the currently
        // uploaded order and retry the publication after a successful Record.
        internal bool CanPublish
        {
            get
            {
                if (!outstanding || !worker.Finished) return false;
                if (usingDrawn && worker.Output.Parent != submitted.Token) return false;
                int mask = worker.Retiring;
                if (mask == 0) return true;
                if (submitted.Token != worker.Output.Parent) return false;
                for (int i = 0; i < submitted.Count; ++i)
                    if ((mask & (1 << i)) != 0 && submitted[i].Quarter < 3) return false;
                return true;
            }
        }

        // A queue can be replaced during the same Unity frame. Quarter
        // three must be visible once before the outgoing IDs can retire.
        internal bool CanPublishAt(int frame) =>
            CanPublish && (worker.Retiring == 0 || frame != lastFrame);

        // Only after joining the worker and accepting this exact upload.
        // Return a value copy to store beside any fallback IDs.
        internal Packet Publish()
        {
            if (!CanPublish)
                throw new InvalidOperationException("Live order is not ready for publication.");
            outstanding = false;
            published = worker.Next;
            uploaded = worker.Output;
            selectedPose = worker.Current;
            oldCount = worker.Extras;
            if (oldCount != 0) Array.Copy(worker.Positions, oldPositions, oldCount);
            return uploaded.Endpoint();
        }

        // Join first, even on cancellation. Dropping a result leaves the
        // displayed history intact. No worker writes to the published lane.
        internal void Discard()
        {
            outstanding = false;
        }

        // Clear, coarse, detail, plain live, or restoration of a parked order.
        // A restored union MUST keep its outgoing IDs masked at quarter 4.
        internal void Replace(Packet parked = default)
        {
            oldCount = 0;
            drawn = published = null;
            selectedPose = default;
            uploaded = parked.Endpoint();
            uploaded.Token = ++sequence;
            uploaded.Parent = 0;
            submitted = default;
        }

        // Preview is pure. Calling it for both eyes never advances time.
        // False for a non-static draw with a mask-capable shader ends the mix.
        internal Packet Weights(int frame, bool allow = true)
        {
            Packet result = uploaded;
            if (result.Count == 0) return result;
            bool reuse = submitted.Token == result.Token;
            if (!allow || submitted.Token == 0 || (!reuse && submitted.Token != result.Parent))
                return result.Endpoint();
            for (int i = 0; i < result.Count; ++i)
            {
                Group g = result[i];
                int j = submitted.Find(g.NewBase);
                if (j >= 0)
                    g.Quarter = Math.Min(4, submitted[j].Quarter + (frame == lastFrame ? 0 : 1));
                else
                    g.Quarter = !reuse && g.Quarter == 0 ? 1 : 4;
                result[i] = g;
            }
            return result;
        }

        // Call once at Record after a successful draw or queue, not at upload.
        // A frame gap is one step, not a jump to the end of the fade.
        internal void Record(int frame, in Packet weights, in Pose actual)
        {
            if (weights.Token != uploaded.Token)
                throw new InvalidOperationException("Stale draw-order packet.");
            submitted = weights;
            drawn = published;
            drawnPose = actual;
            lastFrame = frame;
        }

        internal sealed class Worker
        {
            private struct Candidate
            {
                internal Group Range;
                internal int Cell, At, Covered;
                internal float Angle2;
                internal bool Opaque;
                internal bool Fallback => Angle2 > CentralCone2;
            }

            private readonly QuestLodCell[] cells;
            private readonly int originals;
            private readonly Vector3[] centers;
            private readonly byte[] alpha;
            private readonly Candidate[] small = new Candidate[MaxGroups], large = new Candidate[MaxGroups];
            private readonly Candidate[] chosen = new Candidate[MaxGroups];
            internal readonly int[] Positions = new int[MaxExtra];
            internal int Extras => extras;
            private readonly ushort[] extraKeys = new ushort[MaxExtra];
            internal int GroupSplit(int index) => chosen[index].At;
            internal ushort GroupDepth(int index) => extraKeys[index];
            private int nSmall, nLarge, cap, extras;
            private byte[] prior;
            private Packet source;
            private Pose previous;

            internal byte[] Next { get; private set; }
            internal Pose Current { get; private set; }
            internal Packet Output;
            internal bool Finished { get; private set; }
            internal int Retiring { get; private set; }

            internal Worker(QuestLodCell[] cells, int originalCount, Vector3[] centers, byte[] alpha)
            {
                this.cells = cells;
                originals = originalCount;
                this.centers = centers;
                this.alpha = alpha;
            }

            internal void Reset(long token, int cap, byte[] prior, byte[] next, in Packet source,
                in Pose previous, in Pose current)
            {
                this.prior = prior;
                this.source = source;
                this.previous = previous;
                this.cap = cap;
                Current = current;
                Next = next;
                Output = new Packet { Token = token, Parent = source.Token };
                Finished = false;
                nSmall = nLarge = extras = Retiring = 0;
                Array.Clear(next, 0, next.Length);
            }

            // Call once per intact proxy range in source order. The containing
            // eye must also cover the outgoing level. No partial or cropped cell.
            internal void Observe(int b, int start, int count, int before)
            {
                ref readonly QuestLodCell cell = ref cells[b];
                if (cell.Count != 256 || (count != 4 && count != 16 && count != 64)) return;
                int level = count == 4 ? 3 : count == 16 ? 2 : 1;
                if (start != originals + cell.Offset(level)) return;
                Next[b] = (byte)count;
                if (count == 4 || prior == null || !previous.Valid) return;
                int old = prior[b];
                bool carry = (old & 128) != 0;
                if (carry)
                {
                    int i = source.Find(originals + cell.Offset((old & 127) == 16 ? 2 : 1));
                    if (i < 0) return;
                    int q = source[i].Quarter;
                    // While a fade is still in flight, a reversal or another
                    // promotion returns to the new base. Never chain 3 levels.
                    carry = q < 4;
                    if (carry && (old & 127) != count) return;
                    if (q == 3)
                    {
                        Retiring |= 1 << i;
                        return;
                    }
                    old &= 127;
                }
                if (!carry && old * 4 != count) return;
                Candidate c = new Candidate
                {
                    Cell = b, At = before,
                    Range = new Group
                    {
                        OldBase = originals + cell.Offset(level + 1),
                        NewBase = start, NewCount = count,
                        Quarter = carry ? -1 : 0 // internal marker, never sent to GPU
                    }
                };
                if (!carry && !Measure(ref c)) return;
                if (count == 64) Insert(large, ref nLarge, c);
                else Insert(small, ref nSmall, c);
            }

            private bool Measure(ref Candidate c)
            {
                Group group = c.Range;
                bool allowFallback = previous.AllowFallback && Current.AllowFallback;
                float cone2 = allowFallback ? FallbackCone2 : CentralCone2;
                c.Angle2 = float.PositiveInfinity;
                for (int i = 0; i < group.NewCount / 4; ++i)
                {
                    int a = group.OldBase + i;
                    int oldAlpha = Opacity(alpha, a - originals);
                    if (oldAlpha == 0) continue;
                    float outer = 0;
                    if (!previous.Inside(centers[a], ref outer, cone2) || !Current.Inside(centers[a], ref outer, cone2)) continue;
                    for (int k = 0; k < 4; ++k)
                    {
                        int b = group.NewBase + 4 * i + k;
                        int newAlpha = Opacity(alpha, b - originals);
                        if (newAlpha == 0) continue;
                        float both = outer;
                        if (!previous.Inside(centers[b], ref both, cone2) || !Current.Inside(centers[b], ref both, cone2)) continue;
                        // For a group that touches the center, keep exactly the
                        // original coverage and opacity score regardless of pair order.
                        if (allowFallback && c.Covered != 0 && (both > CentralCone2) != c.Fallback)
                        {
                            if (!c.Fallback) continue;
                            c.Covered = 0;
                            c.Opaque = false;
                        }
                        c.Angle2 = Math.Min(c.Angle2, both);
                        c.Opaque |= oldAlpha == 2 && newAlpha == 2;
                        c.Covered += 256 / group.NewCount;
                    }
                }
                return c.Covered > 0;
            }

            private static bool Better(in Candidate a, in Candidate b)
            {
                if (a.Range.Quarter != b.Range.Quarter) return a.Range.Quarter < b.Range.Quarter;
                if (a.Fallback != b.Fallback) return !a.Fallback;
                if (a.Range.NewCount != b.Range.NewCount) return a.Range.NewCount > b.Range.NewCount;
                if (a.Opaque != b.Opaque) return a.Opaque;
                if (a.Angle2 != b.Angle2) return a.Angle2 < b.Angle2;
                if (a.Covered != b.Covered) return a.Covered > b.Covered;
                return a.At < b.At;
            }

            private static void Insert(Candidate[] list, ref int n, in Candidate c)
            {
                int i = n;
                while (i > 0 && Better(c, list[i - 1]))
                {
                    if (i < MaxGroups) list[i] = list[i - 1];
                    --i;
                }
                if (i < MaxGroups) list[i] = c;
                if (n < MaxGroups) ++n;
            }

            internal void CompleteExact() => Finished = true;

            // After culling, before the histogram prefix pass. capacity is the
            // existing order length, additionally capped for any downstream
            // expansion. No growth and no displacement of the base selection.
            internal int Finish(int count, int capacity, in Matrix4x4 folded, int[] buckets, bool refined = false) =>
                FinishLive(count, capacity, folded, buckets, refined, null);

            internal int FinishLive(int count, int capacity, in Matrix4x4 folded, int[] buckets, bool refined,
                QuestSplatSelection.DepthRadix depth)
            {
                int room = Math.Min(MaxExtra, Math.Min(capacity, cap) - count);
                int s = 0, l = 0, n = 0;
                while (n < MaxGroups && room >= 4)
                {
                    bool useLarge = room >= 16 && l < nLarge && (s == nSmall || Better(large[l], small[s]));
                    if (!useLarge && s == nSmall) break;
                    Candidate c = useLarge ? large[l++] : small[s++];
                    // Carries and central candidates sort first. Only an idle
                    // list may start a single wider transition. Never wait for it.
                    if (n != 0 && c.Fallback) break;
                    room -= c.Range.NewCount / 4;
                    int j = n++;
                    while (j > 0 && chosen[j - 1].At > c.At)
                    {
                        chosen[j] = chosen[j - 1];
                        --j;
                    }
                    chosen[j] = c;
                }

                Output.Count = n;
                for (int j = 0; j < n; ++j)
                {
                    Group g = chosen[j].Range;
                    // Re-evaluate the whole outgoing range, independent of
                    // visibility and gaze. A carried group must make the
                    // same decision even when different children are seen.
                    for (int i = 0; i < g.NewCount / 4; ++i)
                    {
                        if (Opacity(alpha, g.OldBase - originals + i) == 2) continue;
                        g.Compensate = true;
                        break;
                    }
                    Output[j] = g;
                    // Find by cell index, never by assuming fixed proxy strides.
                    Next[chosen[j].Cell] |= 128;
                    for (int i = g.OldBase; i < g.OldBase + g.NewCount / 4; ++i)
                    {
                        ref readonly Vector3 p = ref centers[i];
                        float x = folded.m00 * p.x + folded.m01 * p.y + folded.m02 * p.z + folded.m03;
                        float y = folded.m10 * p.x + folded.m11 * p.y + folded.m12 * p.z + folded.m13;
                        float z = folded.m20 * p.x + folded.m21 * p.y + folded.m22 * p.z + folded.m23;
                        float squared = x * x + y * y + z * z;
                        if (depth != null)
                        {
                            Positions[extras] = chosen[j].At + 4 * (i - g.OldBase);
                            depth.Add(count + extras, i, squared);
                            ++extras;
                        }
                        else if (refined)
                        {
                            Positions[extras] = QuestSplatSelection.RecordKey(squared,
                                QuestSplatSelection.FirstTag + extras, extras, extraKeys, buckets);
                            ++extras;
                        }
                        else
                        {
                            ushort key = QuestSplatSelection.PreciseDistanceKey(squared);
                            extraKeys[extras++] = key;
                            ++buckets[key];
                        }
                    }
                }
                Finished = extras == 0;
                return extras;
            }

            // Replaces only the existing scatter when Finish returned > 0.
            // Base ID order and all ties remain unchanged. The old ID precedes
            // its four children in source order. Only equal keys keep this tie.
            internal void Scatter(int[] candidates, ushort[] keys, int[] buckets, int[] order, int count, bool refined = false)
            {
                int at = 0, k = 0;
                for (int j = 0; j < Output.Count; ++j)
                {
                    int split = chosen[j].At;
                    for (; at < split; ++at) order[buckets[keys[at]]++] = candidates[at];
                    Group g = Output[j];
                    for (int i = 0; i < g.NewCount / 4; ++i)
                    {
                        int slot = buckets[extraKeys[k]]++;
                        // In the two-pass path, retain the id here until its
                        // tagged value reaches the final output position.
                        if (refined)
                        {
                            order[slot] = Positions[k];
                            Positions[k++] = g.OldBase + i;
                        }
                        else
                        {
                            Positions[k++] = slot;
                            order[slot] = g.OldBase + i;
                        }
                        for (int end = at + 4; at < end; ++at)
                            order[buckets[keys[at]]++] = candidates[at];
                    }
                }
                for (; at < count; ++at) order[buckets[keys[at]]++] = candidates[at];
                Finished = true;
            }
        }
    }
}
