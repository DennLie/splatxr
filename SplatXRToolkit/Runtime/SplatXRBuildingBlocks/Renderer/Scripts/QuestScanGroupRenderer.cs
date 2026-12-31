using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace SplatXR
{
    // Kept next to the submission path, separate from the public group API.
    internal sealed partial class QuestSplatRenderer
    {
        private GroupSlot groupSlot;
        internal int JoinBudget;
        private int[] joinedIds;
        private int joinedVersion;

        // Only a detached copy made at the first successful upload is safe.
        // Selection.Order can belong to a worker by the next frame.
        private void RememberJoin(int[] order, int count)
        {
            joinedIds = null;
            int budget = JoinBudget;
            JoinBudget = 0;
            if (count < 1 || count > budget || budget > 64 * 65535 ||
                groupSlot != null || TemporaryCoverage || taggedOrder || cascading ||
                publishedView.UsesLiveQuality || publishedView.Detail != null || AdditionalProxies != 0)
                return;
            joinedIds = new int[count];
            Array.Copy(order, joinedIds, count);
            joinedVersion = orderVersion;
        }

        internal bool CanJoin(int available) => groupSlot == null && HasOrder && Ready &&
            !TemporaryCoverage && !taggedOrder && !cascading && !publishedView.UsesLiveQuality &&
            AdditionalProxies == 0 && joinedIds != null && joinedVersion == orderVersion &&
            SubmittedCount == joinedIds.Length && joinedIds.Length <= available;

        internal GroupSlot CreateSlot(QuestScanProjection writer, int capacity, int slot)
        {
            if (groupSlot != null || !Ready || !Packed || !baseShader || !LodActive ||
                !selection.CanBlend || !material || !quads) return null;
            int[] kernels = writer.GroupKernels(pages);
            return kernels == null ? null : new GroupSlot(this, kernels, capacity, slot);
        }

        internal sealed partial class GroupSlot
        {
            internal int Index { get; private set; }
            internal void MoveTo(int index) => Index = index;
            internal bool Owns(QuestSceneLibrary library) => owner == library.Current;
            internal bool CanCarry(QuestScanGroup group, int frame) =>
                Group == group && Current && owner.LastSubmission.InFrame(frame) &&
                owner.LastSubmission.PreparedProjection;
            internal readonly QuestScanOrder.Source Source;
            internal Vector3 Eye;
            internal QuestScanGroup Group { get; private set; }
            private readonly QuestSplatRenderer owner;
            private readonly int[] kernels;
            private QuestScanOrder.Result publication = QuestScanOrder.Result.Stale;
            private QuestLodBlend.Packet weights;
            private QuestLodBlend.Pose pose;
            private int activeGroups, layer, side, family;
            private bool warmup, pulse, atRest;
            private QuestFieldPattern pattern, painting;
            private float passage;
            private Shader composite;
            private GraphicsBuffer order;
            private QuestFieldFragments pieces;
            private MaterialPropertyBlock flight;
            private QuestScanProbe probe;

            internal GroupSlot(QuestSplatRenderer owner, int[] kernels, int capacity, int slot)
            {
                this.owner = owner;
                this.kernels = kernels;
                Index = slot;
                int n = owner.selection.Originals;
                Source = new QuestScanOrder.Source(owner.selection.Centers, n, Math.Min(n, capacity), true);
            }

            internal bool Seed(QuestScanOrder target)
            {
                publication = target.Capture(Source, owner.joinedIds, owner.orderVersion);
                return publication == QuestScanOrder.Result.Ok;
            }

            internal void Attach(QuestScanGroup group)
            {
                if (owner.cascading)
                {
                    owner.scanPass?.Detach();
                    owner.BeginOrderFrame();
                    owner.StopBlend();
                }
                owner.SetLiveQuality(default, false);
                Group = group;
                owner.groupSlot = this;
                owner.joinedIds = null;
                DetachPass();
                owner.portalCommands?.Detach();
                // Ask for a fresh order for this pose. Only an explicit seed can
                // cover the first frame while that selection is pending.
                owner.hasView = false;
            }

            internal void Remove()
            {
                if (owner.groupSlot == this) owner.groupSlot = null;
                Group = null;
            }

            internal void DetachPass() => owner.scanPass?.Detach();
            internal bool Current => owner.groupSlot == this && publication == QuestScanOrder.Result.Ok &&
                owner.HasOrder && owner.SubmittedCount == Source.Count &&
                Source.Matches(owner.orderVersion, weights.Count == 0 ? default : weights);
            internal QuestScanGroupStatus Failure => publication == QuestScanOrder.Result.Capacity
                ? QuestScanGroupStatus.Capacity : publication == QuestScanOrder.Result.Stale
                ? QuestScanGroupStatus.Waiting : QuestScanGroupStatus.InvalidOrder;

            // Called on the main thread, after acceptance and before another
            // job may mutate Order. Never read a worker's arrays from Offer.
            internal void Publish(int[] ids, bool joined)
            {
                if (owner.cascading || owner.taggedOrder || owner.publishedView.UsesLiveQuality)
                {
                    publication = QuestScanOrder.Result.Stale;
                    return;
                }
                var list = Group.Order;
                int count = owner.orderCount;
                int version = owner.orderVersion;
                var view = owner.publishedView;
                var packet = owner.mixEnabled ? owner.blend.Weights(Time.frameCount) : default;
                var local = count == 0 ? ReadOnlySpan<int>.Empty : ids.AsSpan(0, count);
                publication = QuestScanOrder.Result.Stale;
                if (joined && count > 0 && view.PreciseDistance && packet.Count == 0)
                {
                    if (view.Detail == null && ids == owner.selection.Order)
                        publication = owner.selection.CaptureGroup(list, Source, local, version, view.Matrix, view.Eye);
                    else if (view.Detail != null && ids == owner.detailOrder?.Order)
                        publication = owner.detailOrder.CaptureGroup(list, Source, local, version, view.Matrix, view.Eye);
                }
                else if (joined && count > 0 && view.PreciseDistance && view.Detail == null &&
                    packet.Count > 0 && ids == owner.mixedIds)
                {
                    // SetOrder detached this accepted union before publishing it.
                    publication = owner.selection.CaptureBlendGroup(list, Source, local, version,
                        view.Matrix, view.Eye, owner.blend.JoinedGroupWorker, packet);
                }
                // Also covers a compacted end of a fade, a retained fallback,
                // a coarse list or a transition sorted at the capture point.
                if (publication != QuestScanOrder.Result.Ok)
                    publication = list.Capture(Source, local, version, packet.Count == 0 ? default : packet);
            }

            internal void Offer(Camera view, int layer, Matrix4x4 matrix, Vector3 eye,
                Shader composite, int side, GraphicsBuffer order, int family, QuestFieldPattern pattern,
                QuestFieldPattern painting, float passage, QuestLodBlend.Packet weights,
                QuestLodBlend.Pose pose, int groups, bool pulse, QuestScanProbe probe,
                QuestFieldFragments pieces, MaterialPropertyBlock flight, bool warmup, bool atRest)
            {
                if (owner.cascading || owner.taggedOrder || !QuestScanPass.Neutral(owner.material) ||
                    (Index == 0 ? !composite || side <= 0 : pieces != null))
                {
                    Group.Reject(QuestScanGroupStatus.Unsupported);
                    return;
                }
                this.layer = layer;
                this.composite = composite;
                this.side = side;
                this.order = order;
                this.family = family;
                this.pattern = pattern;
                this.painting = painting;
                this.passage = passage;
                this.weights = weights;
                this.pose = pose;
                this.pulse = pulse;
                activeGroups = groups;
                this.probe = probe;
                this.pieces = pieces;
                this.flight = flight;
                this.warmup = warmup;
                this.atRest = atRest;
                Group.Offer(this, view, layer, matrix, eye);
            }

            internal bool Queue(Camera camera, int count)
            {
                owner.scanPass ??= new QuestScanPass();
                var display = Group.Display;
                display.SetInteger(OrderCountId, count);
                display.SetInteger(BatchSizeId, owner.batchSize);
                return owner.scanPass.Queue(camera, composite, layer, owner.quads, owner.material, display,
                    1 + (count - 1) / owner.batchSize, probe, side, pieces, flight, warmup,
                    Group.Projection, group: Group);
            }

            internal bool AllowsSpot(in Vector4 foot)
            {
                if (Source.Count <= 0 || !atRest || pulse || warmup || probe != null || !(passage < 0f))
                    return false;
                if (Index != 0) return family < 0;
                if (!(Eye.y > foot.y + .012f)) return false;
                if (family < 0) return true;
                // The live field follows this same world eye. Require the entire
                // support disc inside the horizontal cylinder, including its rim.
                float radius = owner.properties.GetVector(QuietId).w;
                float x = foot.x - Eye.x, z = foot.z - Eye.z;
                return radius >= 2f && radius <= 10f && Math.Sqrt(x * x + z * z) + .105f <= radius;
            }

            internal bool Project(CommandBuffer commands, Camera view, Vector4 raster, int targetStart,
                Vector4 manualSpot = default)
            {
                owner.properties.SetVector("_SplatScanRaster", raster);
                return Group.Projection.Dispatch(commands, view, owner.material, owner.properties, order,
                    family, owner.pages, kernels, targetStart, manualSpot: manualSpot);
            }

            internal void Commit()
            {
                if (Source.Count == 0) return;
                if (owner.mixEnabled) owner.blend.Record(Time.frameCount, weights, pose);
                owner.BlendingGroups = activeGroups;
                owner.UsingLocalPulse = pulse;
                owner.LastSubmission = new QuestSubmission(Time.frameCount, 1, Source.Count,
                    owner.orderVersion, owner.AppliedSplatBudget, true, family >= 0,
                    gameField: pattern, fragmentCount: warmup ? 0 : pieces?.Count ?? 0,
                    preparedFlight: Index == 0 && owner.scanPass.PreparedFlight,
                    preparedProjection: true, gamePainting: painting, passagePhase: passage);
            }
        }
    }
}
