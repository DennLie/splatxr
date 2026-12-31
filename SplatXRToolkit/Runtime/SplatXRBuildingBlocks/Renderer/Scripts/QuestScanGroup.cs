using System;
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
        private Slot[] slots;
        private QuestScanOrder.Member[] members;
        private QuestScanOrder.Member[] previous;
        internal QuestScanOrder Order { get; private set; }
        internal QuestScanProjection Projection { get; private set; }
        internal MaterialPropertyBlock Display { get; private set; } = new MaterialPropertyBlock();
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
            Order = new QuestScanOrder(capacity, duoOnly: true);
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
                if (!Projection.UploadTargets(Order.Rows, n, Capacity)) return QuestScanGroupStatus.Unsupported;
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

        private bool CanEdit(Camera view, QuestSceneLibrary room)
        {
            if (view != camera || !QueuedInFrame(unchecked(Time.frameCount - 1)) ||
                !SupportsRoom(view, room) || !slots[0].Owns(room) ||
                Projection != room.Current.Projection ||
                !Projection.CanGroup(RequiredEntries(Capacity))) return false;
            foreach (var slot in slots)
                if (!slot.CanCarry(this, Frame)) return false;
            return true;
        }

        /// <summary>
        /// Join a hidden, newly loaded prop at a zero-based prop index. The
        /// background stays first. Call before any renderer Update, after a
        /// complete frame with room in Limit for the new selection. Opt in
        /// with GroupJoinBudget before loading the prop and enable its mesh
        /// immediately on success. A refusal leaves the group unchanged.
        /// </summary>
        public bool TryInsert(Camera view, QuestSceneLibrary room, QuestSceneLibrary prop, int index)
        {
            if (slots.Length == 256 || (uint)index >= slots.Length ||
                !CanEdit(view, room) || !SupportsPair(view, room, prop) ||
                !prop.TryGetComponent<MeshRenderer>(out var mesh) || mesh.enabled ||
                !prop.Current.CanJoin(Limit - Count)) return false;
            int at = index + 1;
            var extra = prop.Current.CreateSlot(Projection, Capacity, at);
            if (extra == null || !extra.Seed(Order)) return false;
            ChangeMembers(at, extra);
            return true;
        }

        /// <summary>
        /// Remove one prop while keeping the room and at least one other prop.
        /// Call before any renderer Update, immediately after a complete group
        /// frame on the same camera. Disable or release the removed prop before
        /// it updates. The next draw must pass all checks again. A refusal leaves
        /// this group intact, so the caller may fall back to a full rebind.
        /// </summary>
        public bool TryRemove(Camera view, QuestSceneLibrary room, QuestSceneLibrary prop)
        {
            if (slots.Length < 3 || !prop || prop == room || !CanEdit(view, room)) return false;
            for (int i = 1; i < slots.Length; ++i)
            {
                if (!slots[i].Owns(prop)) continue;
                ChangeMembers(i, null);
                return true;
            }
            return false;
        }

        private void ChangeMembers(int at, Slot extra)
        {
            // Allocate only the short member lists. Keep each surviving local
            // publication, including its immutable source and version. The
            // global targets, eye and contact are invalid for a different group.
            int n = slots.Length + (extra == null ? -1 : 1);
            var next = new Slot[n];
            var inputs = new QuestScanOrder.Member[n];
            var prior = new QuestScanOrder.Member[n];
            Array.Copy(slots, next, at);
            if (extra == null)
                Array.Copy(slots, at + 1, next, at, n - at);
            else
            {
                next[at] = extra;
                Array.Copy(slots, at, next, at + 1, slots.Length - at);
            }
            slots[0].DetachPass();
            if (extra == null) slots[at].Remove();
            else extra.Attach(this);
            for (int i = at; i < n; ++i) next[i].MoveTo(i);
            slots = next;
            members = inputs;
            previous = prior;
            camera = null;
            frame = Frame = -1;
            Count = LayerMask = offered = 0;
            haveTargets = false;
            manualSpot = default;
            Order.Reset();
            Status = QuestScanGroupStatus.Waiting;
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
            Array.Clear(slots, 0, slots.Length);
            Array.Clear(members, 0, members.Length);
            Array.Clear(previous, 0, previous.Length);
        }
    }
}
