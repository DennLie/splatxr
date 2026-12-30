using System;
using UnityEngine;
using BlendPose = SplatXR.QuestLodBlend.Pose;

namespace SplatXR
{
    // One writer on the selection worker. Capture, publication and the clock
    // are owned by the render thread. A draw can advance without a new list.
    internal sealed class QuestLodCascade
    {
        internal const int MaxExtra = 1024;
        internal const int FirstTag = (1 << 24) - 5 * MaxExtra;
        internal const int IdMask = (1 << 24) - 1;
        private const int Tagged = unchecked((int)0x80000000);
        private const int Parent = 1 << 26;
        private const int Compensate = 1 << 27;
        private const float Cone2 = .10557281f; // tan^2(18 degrees)

        // Plain IDs are always nonnegative. Values 1..3 designate the
        // new cohort and the groups carried from quarter one or two.
        internal struct Frame
        {
            internal long Token, Serial, First;
            internal int Fresh, FromOne, FromTwo;
            internal int Quarter(int cohort) =>
                cohort == 1 ? Fresh : cohort == 2 ? FromOne : cohort == 3 ? FromTwo : 4;
        }

        private readonly byte[] laneA, laneB, laneC;
        private byte[] published, drawn;
        private readonly Worker worker;
        private long sequence, token, captured;
        private int lastFrame;
        private Frame submitted;
        private BlendPose selectedPose, drawnPose;
        private bool outstanding, invalidated;
        private int nNew, nOne, nTwo;
        internal int Extras { get; private set; }

        internal QuestLodCascade(QuestLodCell[] cells, int originals, Vector3[] centers, byte[] alpha)
        {
            if (cells == null || alpha == null || centers.Length > FirstTag)
                throw new ArgumentException("Cascade requires a prepared scene with room for temporary tags.");
            laneA = new byte[cells.Length];
            laneB = new byte[cells.Length];
            laneC = new byte[cells.Length];
            worker = new Worker(cells, originals, centers, alpha);
        }

        internal Worker Capture(in BlendPose pose, int cap, int frame, bool allowSubmit)
        {
            if (outstanding || !pose.Valid || cap <= 0)
                throw new InvalidOperationException("Need one eligible selection at a time.");
            outstanding = true;
            invalidated = false;
            byte[] spare = laneA != published && laneA != drawn ? laneA :
                laneB != published && laneB != drawn ? laneB : laneC;
            var source = allowSubmit ? Weights(frame) : submitted;
            worker.Reset(++sequence, cap, allowSubmit ? published : drawn, spare, source,
                source.Token == submitted.Token ? drawnPose : selectedPose, pose,
                source.Token != submitted.Token);
            return worker;
        }

        internal bool CanPublishAt(int frame)
        {
            if (!outstanding || invalidated || !worker.Finished || worker.Source.Token != submitted.Token) return false;
            if (worker.Provisional && submitted.First != worker.Source.First) return false;
            return !worker.Retiring || (submitted.Serial >= worker.Source.Serial && frame != lastFrame);
        }

        internal void Publish(int frame)
        {
            if (!CanPublishAt(frame)) throw new InvalidOperationException("Stale transition.");
            outstanding = false;
            published = worker.Next;
            token = worker.Token;
            captured = worker.Source.Serial;
            selectedPose = worker.Current;
            Extras = worker.Extras;
            nNew = worker.NewCount;
            nOne = worker.FromOne;
            nTwo = worker.FromTwo;
        }

        // Detach only when the submitted order has tagged entries. Its
        // replacement was prepared on the worker during the first selection.
        internal int[] Detach(QuestSplatSelection selection, int[] reusable)
        {
            if (outstanding || Extras == 0) throw new InvalidOperationException("No mixed list to detach.");
            int[] spare = worker.TakeSpare();
            return selection.ExchangeOrder(reusable ?? spare);
        }

        internal void Discard() => outstanding = false;

        internal void Replace()
        {
            // Even before the very first visible draw, both tokens may
            // still be zero. Invalidate that job without releasing its lane.
            invalidated = outstanding;
            token = 0;
            captured = 0;
            drawn = published = null;
            selectedPose = drawnPose = default;
            submitted = default;
            nNew = nOne = nTwo = Extras = 0;
        }

        internal Frame Weights(int frame)
        {
            if (token == 0) return default;
            long serial = submitted.Serial + (submitted.Token == 0 || lastFrame != frame ? 1 : 0);
            long start = submitted.Token == token ? submitted.First : serial;
            int age = (int)Math.Min(3, Math.Max(0, serial - captured));
            return new Frame
            {
                Token = token,
                First = start,
                Serial = serial,
                Fresh = (int)Math.Min(4, 1 + serial - start),
                FromOne = 1 + age,
                FromTwo = Math.Min(4, 2 + age)
            };
        }

        internal int Active(in Frame frame) =>
            (frame.Fresh < 4 ? nNew : 0) + (frame.FromOne < 4 ? nOne : 0) + (frame.FromTwo < 4 ? nTwo : 0);

        internal void Record(int frame, in Frame weights, in BlendPose actual)
        {
            if (weights.Token != token || weights.Serial != Weights(frame).Serial)
                throw new InvalidOperationException("Stale order weights.");
            if (token == 0) return;
            submitted = weights;
            drawn = published;
            drawnPose = actual;
            lastFrame = frame;
        }

        internal static int Compact(int[] ids, int count)
        {
            int target = 0;
            for (int i = 0; i < count; ++i)
            {
                int item = ids[i];
                if ((item & Parent) == 0) ids[target++] = item & IdMask;
            }
            return target;
        }

        internal sealed class Worker
        {
            private struct Candidate
            {
                internal int Cell, Start, Count, Cohort;
            }

            private readonly QuestLodCell[] cells;
            private readonly int originals;
            private readonly Vector3[] centers;
            private readonly byte[] alpha;
            private readonly Candidate[] carried = new Candidate[MaxExtra / 4];
            private readonly Candidate[] large = new Candidate[MaxExtra / 64];
            private readonly Candidate[] small = new Candidate[MaxExtra / 4];
            private readonly Candidate[] chosen = new Candidate[MaxExtra / 4];
            private readonly int[] markers = new int[MaxExtra * 5];
            private readonly int[] parentKey = new int[MaxExtra];
            private readonly ushort[] parentLow = new ushort[MaxExtra];

            // Bound speculative memory, even with unlimited or unusually
            // large custom budgets. Later growth is handled by the selector.
            private int[] spare;
            private bool detached;
            private int nCarried, nLarge, nSmall, nChosen, room, cap;

            internal int[] TakeSpare()
            {
                detached = true;
                var result = spare;
                spare = null;
                return result;
            }
            private byte[] prior;
            private BlendPose previous;
            internal long Token { get; private set; }
            internal Frame Source { get; private set; }
            internal bool Provisional { get; private set; }
            internal bool Retiring { get; private set; }
            internal bool Finished { get; private set; }
            internal int Extras { get; private set; }
            internal int NewCount { get; private set; }
            internal int FromOne { get; private set; }
            internal int FromTwo { get; private set; }
            internal byte[] Next { get; private set; }
            internal BlendPose Current { get; private set; }

            internal Worker(QuestLodCell[] cells, int originals, Vector3[] centers, byte[] alpha)
            {
                this.cells = cells;
                this.originals = originals;
                this.centers = centers;
                this.alpha = alpha;
            }

            internal void Reset(long token, int cap, byte[] prior, byte[] next, in Frame source,
                in BlendPose previous, in BlendPose current, bool provisional)
            {
                this.prior = prior;
                this.cap = cap;
                this.previous = previous;
                Next = next;
                Source = source;
                Token = token;
                Current = current;
                Provisional = provisional;
                Array.Clear(next, 0, next.Length);
                nCarried = nLarge = nSmall = nChosen = Extras = 0;
                NewCount = FromOne = FromTwo = 0;
                Finished = Retiring = false;
            }

            private int Opacity(int id)
            {
                int i = id - originals;
                return (alpha[i >> 2] >> ((i & 3) * 2)) & 3;
            }

            // 1,2,3,4 encode counts 4,16,64,256. Bits three and four hold
            // the cohort. A zero lane marks clipped or incomplete coverage.
            internal void Observe(int b, int start, int count, int before)
            {
                ref readonly QuestLodCell cell = ref cells[b];
                if (cell.Count != 256) return;
                int level = count == 256 ? 4 : count == 64 ? 3 : count == 16 ? 2 : count == 4 ? 1 : 0;
                if (level == 0 || start != (level == 4 ? cell.Offset(0) : originals + cell.Offset(4 - level)))
                    return;
                Next[b] = (byte)level;
                if (level == 1 || prior == null || !previous.Valid) return;
                int old = prior[b] & 7, cohort = prior[b] >> 3;
                Candidate c = new Candidate { Cell = b, Start = before, Count = count };
                if (old == level && cohort != 0)
                {
                    int q = Source.Quarter(cohort);
                    if (q == 3) Retiring = true;
                    if (q > 2) return;
                    c.Cohort = 1 + q;
                    carried[nCarried++] = c;
                    return;
                }
                if (old + 1 != level || (count == 256 ? nLarge == large.Length : nSmall == small.Length))
                    return;
                int first = originals + cell.Offset(5 - level);
                for (int id = first; id < first + count / 4; ++id)
                {
                    if (Opacity(id) == 0) continue;
                    float angle = 0;
                    if (!previous.Inside(centers[id], ref angle, Cone2) ||
                        !Current.Inside(centers[id], ref angle, Cone2)) continue;
                    c.Cohort = 1;
                    if (count == 256) large[nLarge++] = c;
                    else small[nSmall++] = c;
                    break;
                }
            }

            // Pick carried groups first. Then prioritize original detail.
            // Keep the accepted groups ordered by their source position.
            private void Add(Candidate[] source, int n)
            {
                for (int j = 0; j < n && room >= 4; ++j)
                {
                    Candidate c = source[j];
                    if (room < c.Count / 4) continue;
                    room -= c.Count / 4;
                    Next[c.Cell] |= (byte)(c.Cohort << 3);
                    if (c.Cohort == 1) ++NewCount;
                    else if (c.Cohort == 2) ++FromOne;
                    else ++FromTwo;
                    int i = nChosen++;
                    while (i > 0 && chosen[i - 1].Start > c.Start)
                    {
                        chosen[i] = chosen[i - 1];
                        --i;
                    }
                    chosen[i] = c;
                }
            }

            // Exact IDs already carry the flags. Reuse the temporary tag table
            // for first-child positions in the stable depth merge instead.
            internal int[] DepthSplits => markers;

            internal int Finish(int count, int capacity, in Matrix4x4 folded, int[] histogram, int[] packed) =>
                FinishLive(count, capacity, folded, histogram, packed, null);

            internal int FinishLive(int count, int capacity, in Matrix4x4 folded, int[] histogram, int[] packed,
                QuestSplatSelection.DepthRadix depth)
            {
                if (!detached && spare == null && count > 0 && cap >= 20 && cap <= 400000)
                    spare = new int[Math.Min(cap, originals)];
                room = Math.Min(MaxExtra, Math.Min(capacity, cap) - count);
                Add(carried, nCarried);
                Add(large, nLarge);
                Add(small, nSmall);
                int tag = 0, extras = 0;
                for (int j = 0; j < nChosen; ++j)
                {
                    Candidate c = chosen[j];
                    int cohort = Tagged | (c.Cohort << 24);
                    int first = originals + cells[c.Cell].Offset(c.Count == 256 ? 1 : c.Count == 64 ? 2 : 3);
                    int parent = cohort | Parent | Compensate;
                    for (int i = first; i < first + c.Count / 4; ++i)
                        if (Opacity(i) == 2) { parent &= ~Compensate; break; }
                    for (int i = first; i < first + c.Count / 4; ++i)
                    {
                        ref readonly var p = ref centers[i];
                        float x = folded.m00 * p.x + folded.m01 * p.y + folded.m02 * p.z + folded.m03;
                        float y = folded.m10 * p.x + folded.m11 * p.y + folded.m12 * p.z + folded.m13;
                        float z = folded.m20 * p.x + folded.m21 * p.y + folded.m22 * p.z + folded.m23;
                        if (depth != null)
                        {
                            markers[extras] = c.Start + 4 * (i - first);
                            depth.Add(count + extras, parent | i, x*x + y*y + z*z);
                            ++extras;
                            continue;
                        }
                        parentKey[extras] = QuestSplatSelection.RecordKey(x*x + y*y + z*z,
                            FirstTag + tag, extras, parentLow, histogram);
                        ++extras;
                        markers[tag++] = parent | i;
                    }
                    if (depth != null)
                    {
                        depth.Tag(c.Start, c.Count, cohort);
                        continue;
                    }
                    for (int i = c.Start; i < c.Start + c.Count; ++i)
                    {
                        markers[tag] = cohort | (packed[i] & IdMask);
                        packed[i] = (packed[i] & ~IdMask) | (FirstTag + tag++);
                    }
                }
                Finished = true;
                return Extras = extras;
            }

            internal void Scatter(int[] packed, ushort[] low, int[] histogram, int[] order, int count)
            {
                int pos = 0, k = 0;
                for (int j = 0; j < nChosen; ++j)
                {
                    Candidate c = chosen[j];
                    for (; pos < c.Start; ++pos) order[histogram[low[pos]]++] = packed[pos];
                    while (pos < c.Start + c.Count)
                    {
                        order[histogram[parentLow[k]]++] = parentKey[k];
                        ++k;
                        int end = pos + 4;
                        for (; pos < end; ++pos) order[histogram[low[pos]]++] = packed[pos];
                    }
                }
                for (; pos < count; ++pos) order[histogram[low[pos]]++] = packed[pos];
            }

            internal int Decode(int id) => id >= FirstTag ? markers[id - FirstTag] : id;
        }
    }
}
