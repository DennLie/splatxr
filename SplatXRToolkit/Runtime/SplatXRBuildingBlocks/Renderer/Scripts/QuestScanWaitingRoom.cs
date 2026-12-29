using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
#if !UNITY_6000_0_OR_NEWER
using GraphicsFormatUsage = UnityEngine.Experimental.Rendering.FormatUsage;
#endif

namespace SplatXR
{
    public sealed partial class QuestScanGroup
    {
        /// <summary>Check the actual view and both materials before joining a loaded pair.
        /// The additional MeshRenderer may still be hidden while preparing.</summary>
        public static bool SupportsPair(Camera view, QuestSceneLibrary room, QuestSceneLibrary prop)
        {
            return view && view.isActiveAndEnabled && view == Camera.main &&
                room && prop && room != prop && room.UseScanProjection &&
                room.Current != null && prop.Current != null &&
                room.Current.SupportsPairMember(view, room, true) &&
                prop.Current.SupportsPairMember(view, prop, false);
        }

        /// <summary>
        /// Optional, after both Updates. Only a missing publication can authorize this draw.
        /// The background reuses this frame's validated local order, shader and projection.
        /// The group stays Waiting with Count zero. No selection is rerun or partially merged.
        /// </summary>
        public bool TryQueueWaitingRoom(Camera view, QuestSceneLibrary room, QuestSceneLibrary prop)
        {
            int now = Time.frameCount;
            if (Status != QuestScanGroupStatus.Waiting || Frame != now || frame != now ||
                offered != 0 || slots.Length != 2 || camera != view || !view ||
                (view.cullingMask & LayerMask) != LayerMask || !SupportsPair(view, room, prop) ||
                Projection != room.Current.Projection || !Projection.CanGroup(RequiredEntries(Capacity)))
                return false;
            int n = room.Current.SubmittedCount;
            if (n <= 0 || n > Limit || prop.Current.SubmittedCount > Limit - n ||
                !slots[0].MayDrawAlone(this, room, view, members[0]) ||
                !slots[1].MayDrawAlone(this, prop, view, members[1])) return false;
            return slots[0].QueueWaitingRoom(view, n);
        }
    }

    internal sealed partial class QuestSplatRenderer
    {
        internal bool SupportsPairMember(Camera view, QuestSceneLibrary scene, bool background)
        {
            if (!Ready || !baseShader || !Packed || !LodActive || TemporaryCoverage ||
                !scene.isActiveAndEnabled || scene.IsLoading || scene.shadowCaster || scene.useDirectionalColors ||
                !scene.TryGetComponent<BaseRendererSplatXR>(out var model) || !model.isActiveAndEnabled ||
                model.Library != scene || model.questUsePortalPair || model.questPortalCommands ||
                model.EnableCropping || model.questBackdropStart > 0f || model.questFilterThinSplats ||
                model.questCorrectSplatShape || !model.questDenseProxies || !model.questTrimEdges ||
                !model.questPreciseRoomSort || model.QuestColor.Tint.w > 0f || model.QuestColor.Wave.Active ||
                model.QuestPulse.Armed || (model.SignalSource && model.SignalSource.CurrentSecondPulse.Armed) ||
                (view.cullingMask & (1 << scene.gameObject.layer)) == 0 ||
                !scene.TryGetComponent<MeshRenderer>(out var mesh) || mesh.forceRenderingOff ||
                (background && !mesh.enabled)) return false;
            var source = mesh.sharedMaterial;
            return source && material && source.shader && source.shader == SplatShader && source.shader.isSupported &&
                float.IsFinite(source.GetFloat(ScaleId)) && source.GetFloat(ScaleId) != 0f &&
                QuestScanPass.Neutral(source) && (!background || QuestScanPass.SupportsPairView(
                    view, source.shader, model.questScanComposite, model.questIsolatedScanSide));
        }

        internal sealed partial class GroupSlot
        {
            internal bool MayDrawAlone(QuestScanGroup pair, QuestSceneLibrary scene, Camera view,
                in QuestScanOrder.Member member)
            {
                if (Group != pair || scene.Current != owner || owner.groupSlot != this || !owner.HasOrder ||
                    owner.LastSubmission.InFrame(Time.frameCount) || member.Data != Source ||
                    member.Generation != Source.Generation || !Eye.Equals(view.transform.position) ||
                    layer != scene.gameObject.layer || !QuestScanPass.Neutral(owner.material) ||
                    (!Current && Failure != QuestScanGroupStatus.Waiting)) return false;
                var model = scene.GetComponent<BaseRendererSplatXR>();
                var mesh = scene.GetComponent<MeshRenderer>();
                var scale = mesh.sharedMaterial.GetFloat(ScaleId);
                return mesh.enabled && composite == model.questScanComposite && side == model.questIsolatedScanSide &&
                    owner.material.GetFloat(ScaleId) == scale &&
                    owner.material.GetFloat(TransparencyId) == mesh.sharedMaterial.GetFloat(TransparencyId) &&
                    member.Matrix.Equals(scene.transform.localToWorldMatrix * Matrix4x4.Scale(Vector3.one * scale));
            }

            internal bool QueueWaitingRoom(Camera view, int n)
            {
                owner.scanPass ??= new QuestScanPass();
                var pass = owner.scanPass;
                try
                {
                    if (pass.Queue(view, composite, layer, owner.quads, owner.material, owner.properties,
                        1 + (n - 1) / owner.batchSize, probe, side, pieces, flight, warmup,
                        Group.Projection, order, family) && pass.KeepWaitingRoom(Group.LayerMask))
                    {
                        if (owner.mixEnabled) owner.blend.Record(Time.frameCount, weights, pose);
                        owner.BlendingGroups = activeGroups;
                        owner.UsingLocalPulse = pulse;
                        owner.LastSubmission = new QuestSubmission(Time.frameCount, 1, n, owner.orderVersion,
                            owner.AppliedSplatBudget, true, family >= 0, gameField: pattern,
                            fragmentCount: warmup ? 0 : pieces?.Count ?? 0, preparedFlight: pass.PreparedFlight,
                            preparedProjection: true, gamePainting: painting, passagePhase: passage);
                        return true;
                    }
                }
                catch (Exception ex) when (ex is UnityException || ex is ArgumentException ||
                    ex is InvalidOperationException || ex is NotSupportedException) { }
                pass.Detach();
                return false;
            }
        }
    }

    internal sealed partial class QuestScanPass
    {
        internal static bool SupportsPairView(Camera view, Shader source, Shader shader, int side)
        {
            return shader && shader.isSupported && shader == Shader.Find(CompositeName) &&
                Target(view, out var desc) && FocusRaster(desc.width, desc.height, side).z > 0 &&
                QuestScanProjection.Compatible(view) && shader.keywordSpace.FindKeyword(FocusKeyword).isValid &&
                source.keywordSpace.FindKeyword(FocusKeyword).isValid &&
                SystemInfo.IsFormatSupported(GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormatUsage.Linear) &&
                SystemInfo.IsFormatSupported(GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormatUsage.Blend) &&
                SystemInfo.IsFormatSupported(GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormatUsage.Sample);
        }

        internal bool KeepWaitingRoom(int mask)
        {
            // A subsequent lens or culling change must drop the command, even in PreCull.
            fallback = default;
            layerMask = mask;
            return PreparedProjection && FocusedSize.x > 0;
        }
    }
}
