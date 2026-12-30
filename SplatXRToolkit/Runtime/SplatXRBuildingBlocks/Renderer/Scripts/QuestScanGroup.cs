using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Slot = SplatXR.QuestSplatRenderer.GroupSlot;

namespace SplatXR
{
    /// <summary>Result of the latest grouped submission attempt. Queued is not a GPU fence.</summary>
    public enum QuestScanGroupStatus { Waiting, Queued, Empty, Capacity, Unsupported, InvalidOrder, Disposed }

    /// <summary>
    /// One opt-in, single-camera group of loaded QuestSceneLibrary scans.
    /// Attach on the main thread before Update. Keep the members enabled, give
    /// each a local budget and use Limit for the hard aggregate bound. Release
    /// before loading a replacement or switching away from isolated projection.
    /// </summary>
    public sealed partial class QuestScanGroup : IDisposable
    {
        private readonly Slot[] slots;
        private readonly QuestScanOrder.Member[] members;
        private readonly QuestScanOrder.Member[] previous;
        internal QuestScanOrder Order { get; private set; }
        internal QuestScanProjection Projection { get; private set; }
        internal MaterialPropertyBlock Display { get; private set; } = new MaterialPropertyBlock();
        private Four[] targets;
        private Camera camera;
        private Vector3 lastEye;
        private int frame = -1, offered, limit;
        private bool haveTargets;
        internal int LayerMask { get; private set; }
        public int Capacity { get; }
        public int Count { get; private set; }
        public int Frame { get; private set; } = -1;
        public QuestScanGroupStatus Status { get; private set; }
        public bool QueuedInFrame(int value) => Status == QuestScanGroupStatus.Queued && Frame == value;

        private Vector4 manualSpot;
        private int spotFrame;

        /// <summary>
        /// Optional visual contact on the background of a two-scan group. Call on the
        /// main thread before submission each frame. XYZ is the confirmed horizontal
        /// foot in world metres. W is linear-light attenuation in (0, .28].
        /// Zero, invalid input or omission disables the contact. No hit or placement
        /// is inferred. The host owns tracking, pose validation and cancellation.
        /// </summary>
        public void SetManualSpot(Vector4 spot)
        {
            manualSpot = slots.Length == 2 && Status != QuestScanGroupStatus.Disposed &&
                spot.w > 0f && spot.w <= .28f && float.IsFinite(spot.x) &&
                float.IsFinite(spot.y) && float.IsFinite(spot.z) ? spot : default;
            spotFrame = Time.frameCount;
        }

        /// <summary>Zero suppresses all nonempty submissions. No source is truncated.</summary>
        public int Limit
        {
            get => limit;
            set
            {
                if ((uint)value > Capacity) throw new ArgumentOutOfRangeException(nameof(value));
                limit = value;
            }
        }

        // The shared projection buffer uses four uint4 rows per record.
        // Its disjoint tail stores four destination indices per uint4 row.
        [StructLayout(LayoutKind.Sequential)]
        internal struct Four { public int A, B, C, D; }

        /// <summary>Allocation to pass to PrepareScanProjection on the background only.</summary>
        public static int RequiredEntries(int maxTotal)
        {
            if (maxTotal < 1 || maxTotal > 64 * 65535 ||
                maxTotal + (maxTotal + 15) / 16 > 64 * 65535)
                throw new ArgumentOutOfRangeException(nameof(maxTotal));
            return maxTotal + (maxTotal + 15) / 16;
        }

        /// <summary>
        /// Bind one background and 1 to 255 additional loaded scans in stable tie order.
        /// Only the background needs a prepared, enabled projection and focus side.
        /// A failed bind leaves the existing renderers intact.
        /// </summary>
        public static bool TryCreate(QuestSceneLibrary background, int maxTotal, out QuestScanGroup group,
            params QuestSceneLibrary[] objects)
        {
            group = null;
            if (!background || background.IsLoading || objects == null || objects.Length < 1 ||
                objects.Length > 255) return false;
            var renderers = new QuestSplatRenderer[objects.Length + 1];
            renderers[0] = background.Current;
            for (int i = 0; i < objects.Length; i++)
            {
                if (!objects[i] || objects[i].IsLoading) return false;
                renderers[i + 1] = objects[i].Current;
            }
            return TryBind(renderers, maxTotal, out group);
        }

        internal static bool TryBind(QuestSplatRenderer[] renderers, int maxTotal, out QuestScanGroup group)
        {
            group = null;
            if (renderers == null || renderers.Length < 2 || renderers.Length > 256 ||
                maxTotal < 1 || maxTotal > 64 * 65535 || maxTotal + (maxTotal + 15) / 16 > 64 * 65535)
                return false;
            var writer = renderers[0]?.Projection;
            if (writer == null || !writer.CanGroup(RequiredEntries(maxTotal))) return false;
            var slots = new Slot[renderers.Length];
            for (int i = 0; i < slots.Length; ++i)
            {
                for (int j = 0; j < i; ++j)
                    if (renderers[i] == renderers[j]) return false;
                slots[i] = renderers[i]?.CreateSlot(writer, maxTotal, i);
                if (slots[i] == null) return false;
            }
            group = new QuestScanGroup(slots, maxTotal, writer);
            return true;
        }

        private QuestScanGroup(Slot[] slots, int capacity, QuestScanProjection writer)
        {
            this.slots = slots;
            Capacity = limit = capacity;
            Projection = writer;
            members = new QuestScanOrder.Member[slots.Length];
            previous = new QuestScanOrder.Member[slots.Length];
            Order = new QuestScanOrder(capacity);
            targets = new Four[(capacity + 3) / 4];
            foreach (var slot in slots) slot.Attach(this);
        }

        // A visibility change on a secondary member can happen before
        // PreCull. Its order and material also belong to the leader.
        internal void BeforeMemberUpdate(Slot slot)
        {
            if (Frame != Time.frameCount) return;
            if (Status == QuestScanGroupStatus.Queued ||
                (Status == QuestScanGroupStatus.Waiting && offered != 0 && members[slot.Index].Data != null))
                Reject(QuestScanGroupStatus.Waiting);
        }

        internal void Reject(QuestScanGroupStatus status)
        {
            slots[0].DetachPass();
            offered = Count = 0;
            if (status != QuestScanGroupStatus.Waiting) camera = null;
            Frame = Time.frameCount;
            Status = status;
        }

        internal void Offer(Slot slot, Camera view, int layer, in Matrix4x4 matrix, in Vector3 eye)
        {
            int now = Time.frameCount;
            if (Frame == now && (Status == QuestScanGroupStatus.Unsupported ||
                Status == QuestScanGroupStatus.Capacity || Status == QuestScanGroupStatus.InvalidOrder)) return;
            if (offered == 0 || frame != now)
            {
                if (Status == QuestScanGroupStatus.Queued && Frame == now) slots[0].DetachPass();
                offered = Count = LayerMask = 0;
                frame = Frame = now;
                camera = view;
                Status = QuestScanGroupStatus.Waiting;
                for (int i = 0; i < slots.Length; ++i) members[i] = default;
            }
            if (view != camera || members[slot.Index].Data != null ||
                (view.cullingMask & (1 << layer)) == 0)
            {
                Reject(QuestScanGroupStatus.Unsupported);
                return;
            }
            LayerMask |= 1 << layer;
            slot.Eye = eye;
            members[slot.Index] = new QuestScanOrder.Member(slot.Index, slot.Source, matrix);
            if (++offered != slots.Length) return;
            offered = 0;
            try
            {
                var result = Submit(eye);
                if (result != QuestScanGroupStatus.Queued) Reject(result);
            }
            catch (Exception e) when (e is UnityException || e is ArgumentException ||
                e is InvalidOperationException || e is NotSupportedException)
            {
                Reject(QuestScanGroupStatus.Unsupported);
            }
        }

        private QuestScanGroupStatus Submit(in Vector3 eye)
        {
            int n = 0;
            bool reuse = haveTargets && lastEye.Equals(eye);
            for (int i = 0; i < slots.Length; ++i)
            {
                var slot = slots[i];
                if (!slot.Eye.Equals(eye)) return QuestScanGroupStatus.Unsupported;
                if (!slot.Current) return slot.Failure;
                if (slot.Source.Count > limit - n) return QuestScanGroupStatus.Capacity;
                n += slot.Source.Count;
                ref var member = ref members[i];
                if (slot.Source.Ranked && (!slot.Source.RankedMatrix.Equals(member.Matrix) ||
                    !slot.Source.RankedEye.Equals(eye)))
                {
                    if (Order.PrepareMotion(slot.Source) != QuestScanOrder.Result.Ok)
                        return QuestScanGroupStatus.InvalidOrder;
                    member = new QuestScanOrder.Member(i, slot.Source, member.Matrix);
                }
                reuse &= previous[i].Generation == member.Generation && previous[i].Matrix.Equals(member.Matrix);
            }
            if (n == 0) return QuestScanGroupStatus.Empty;
            if (!Projection.Enabled || !QuestScanProjection.Compatible(camera))
                return QuestScanGroupStatus.Unsupported;
            if (!reuse)
            {
                haveTargets = false;
                if (Order.Build(members, eye, limit, QuestScanOrder.Mode.Duo) != QuestScanOrder.Result.Ok ||
                    Order.Count != n) return QuestScanGroupStatus.InvalidOrder;
                Order.Targets.AsSpan(0, n).CopyTo(MemoryMarshal.Cast<Four, int>(targets.AsSpan()));
                if (!Projection.UploadTargets(targets, n, Capacity)) return QuestScanGroupStatus.Unsupported;
                Array.Copy(members, previous, slots.Length);
                lastEye = eye;
                haveTargets = true;
            }
            Count = n;
            if (!slots[0].Queue(camera, n)) return QuestScanGroupStatus.Unsupported;
            foreach (var slot in slots) slot.Commit();
            return Status = QuestScanGroupStatus.Queued;
        }

        internal bool Record(CommandBuffer commands, Camera view, RenderTextureDescriptor desc, Vector4 raster)
        {
            if (view != camera || (view.cullingMask & LayerMask) != LayerMask || Count == 0) return false;
            // The queue status is committed only after both dispatches are recorded.
            Vector4 spot = manualSpot.w > 0f && spotFrame == Frame && Frame == Time.frameCount &&
                slots[0].AllowsSpot(manualSpot) && slots[1].AllowsSpot(manualSpot) ? manualSpot : default;
            Projection.BeginEyes(commands, view, desc);
            foreach (var slot in slots)
                if (slot.Source.Count > 0 && !slot.Project(commands, view, raster,
                    16 * Capacity + Order.Offset(slot.Index), slot.Index == 0 ? spot : default)) return false;
            Projection.EndEyes(commands);
            return true;
        }

        /// <summary>Drop the whole command stream before releasing any participant.</summary>
        public void Dispose()
        {
            if (Status == QuestScanGroupStatus.Disposed) return;
            Reject(QuestScanGroupStatus.Disposed);
            foreach (var slot in slots) slot.Remove();
            Order.Reset();
            Order = null;
            Projection = null;
            Display = null;
            targets = null;
            Array.Clear(slots, 0, slots.Length);
            Array.Clear(members, 0, members.Length);
            Array.Clear(previous, 0, previous.Length);
        }
    }
}
