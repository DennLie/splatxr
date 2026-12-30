using System.Collections.Generic;
using UnityEngine;

namespace SplatXR
{
    internal sealed partial class QuestSplatRenderer
    {
        private QuestLodCascade cascade;
        private QuestLodCascade.Worker pendingCascade;
        private bool cascading;
        // Kept until the actual buffer is replaced, even after the fade ends.
        private bool taggedOrder;
        private Shader tagShader;

        private bool CanTag(Material source, Shader composite) =>
            groupSlot == null && source && source.shader == tagShader && material && material.shader == tagShader &&
            QuestScanProjection.HasTaggedLayout(tagShader) &&
            (ReferenceEquals(composite, null) || QuestScanProjection.HasTaggedLayout(composite)) &&
            (Projection == null || Projection.TaggedOrderReady) &&
            (paintLayer == null || paintLayer.TaggedOrderReady);

        private int BindCascade(in QuestLodCascade.Frame weights)
        {
            // The old packet path treats z == 0 as disabled. Each tagged
            // parent and its four children use one of the other lanes.
            properties.SetVector(ProxyFadeIds[0], new Vector4(.25f * weights.Fresh,
                .25f * weights.FromOne, 0, .25f * weights.FromTwo));
            for (int i = 1; i < boundGroups; ++i)
                properties.SetVector(ProxyFadeIds[i], Vector4.zero);
            boundGroups = 1;
            return cascade.Active(weights);
        }

        // A direct draw may execute after another call to Render. Track
        // actual uses, including a clean draw preceding the first tagged one.
        // Queued commands have their own cancellation path in QuestScanPass.
        private int useFrame, usedSlots;
        private bool usedMaterial, directDraw;
        private GraphicsBuffer usedPaint;
        private List<GraphicsBuffer> heldBuffers;
        private List<Material> heldMaterials;

        private void RememberDirect(GraphicsBuffer order)
        {
            if (ReferenceEquals(order, orders[front])) usedSlots |= 1 << front;
            else usedPaint = order;
            directDraw = usedMaterial = true;
        }

        private void ReleaseDirect()
        {
            if (heldBuffers != null)
            {
                foreach (var old in heldBuffers) old.Dispose();
                heldBuffers.Clear();
            }
            if (heldMaterials != null)
            {
                foreach (var old in heldMaterials) DestroyOwned(old);
                heldMaterials.Clear();
            }
            directDraw = usedMaterial = false;
            usedPaint = null;
            usedSlots = 0;
        }

        private void BeginOrderFrame()
        {
            if (useFrame == Time.frameCount) return;
            useFrame = Time.frameCount;
            ReleaseDirect();
        }

        private void PreserveDirectMaterial()
        {
            if (!usedMaterial) return;
            var copy = new Material(material) { hideFlags = HideFlags.HideAndDontSave };
            (heldMaterials ??= new List<Material>()).Add(material);
            material = copy;
            usedMaterial = false;
        }

        // Prefer either unused slot before allocating. A normal draw per
        // frame never allocates more than the existing pair of order buffers.
        private int WritableSlot()
        {
            int target = front ^ 1;
            if ((usedSlots & (1 << target)) == 0) return target;
            if ((usedSlots & (1 << front)) == 0) return front;
            (heldBuffers ??= new List<GraphicsBuffer>()).Add(orders[target]);
            orders[target] = null;
            usedSlots &= ~(1 << target);
            return target;
        }

        internal bool ProtectPaint(ref GraphicsBuffer output)
        {
            if (!ReferenceEquals(output, usedPaint)) return true;
            var spare = new GraphicsBuffer(GraphicsBuffer.Target.Structured, output.count, sizeof(uint));
            if (!spare.IsValid())
            {
                spare.Dispose();
                return false;
            }
            (heldBuffers ??= new List<GraphicsBuffer>()).Add(output);
            output = spare;
            usedPaint = null;
            return true;
        }
    }
}
