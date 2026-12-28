using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace SplatXR
{
    // One draw per camera with the same sorted list and material properties.
    // The cameras own separate targets. Neither can see the other eye's draw.
    internal sealed class QuestPortalCommands : IDisposable
    {
        private const CameraEvent Stage = CameraEvent.BeforeForwardAlpha;
        private Camera left, right;
        private RenderTexture leftTarget, rightTarget;
        private CommandBuffer commands;
        private QuestFieldFragments queuedPieces;
        private int frame, mask;

        private static bool Valid(Camera camera, RenderTexture target, int layerMask) =>
            camera && camera.isActiveAndEnabled && camera.cullingMask == layerMask &&
            camera.stereoTargetEye == StereoTargetEyeMask.None && !camera.stereoEnabled &&
            camera.targetTexture == target && target && target.IsCreated();

        // With two centered or reversed eyes the textures cannot form the requested pair.
        private static bool Ordered(Camera first, Camera second)
        {
            var origin = first.transform.parent;
            return origin && origin == second.transform.parent &&
                Vector3.Dot(second.transform.position - first.transform.position, origin.right) > 0f;
        }

        public bool Queued(Camera first, Camera second) =>
            frame == Time.frameCount && left == first && right == second &&
            Valid(left, leftTarget, mask) && Valid(right, rightTarget, mask) &&
            first.commandBufferCount > 0 && second.commandBufferCount > 0 && Ordered(first, second);

        public bool Queue(Camera first, Camera second, int layer, Mesh mesh, Material material,
            MaterialPropertyBlock properties, int instances, QuestFieldFragments pieces = null)
        {
            int layerMask = 1 << layer;
            if (!first || !second || first == second ||
                !Valid(first, first.targetTexture, layerMask) || !Valid(second, second.targetTexture, layerMask) ||
                first.targetTexture == second.targetTexture || !Ordered(first, second))
            {
                Detach();
                return false;
            }

            try
            {
                commands ??= new CommandBuffer { name = "SplatXR portal splats" };
                commands.Clear();
                commands.DrawMeshInstancedProcedural(mesh, 0, material, 0, instances, properties);
                pieces?.Queue(commands, properties);
                if (left != first || right != second ||
                    first.commandBufferCount == 0 || second.commandBufferCount == 0)
                {
                    Detach();
                    first.AddCommandBuffer(Stage, commands);
                    left = first;
                    second.AddCommandBuffer(Stage, commands);
                    right = second;
                    Camera.onPreCull += Expire;
                }
                QuestFieldFragments.TrackDraw(ref queuedPieces, pieces);
                leftTarget = first.targetTexture;
                rightTarget = second.targetTexture;
                frame = Time.frameCount;
                mask = layerMask;
                return true;
            }
            catch
            {
                Detach();
                throw;
            }
        }

        // Camera command buffers survive an Update. An interrupted or reused
        // portal must never replay its previous frame or target another layer.
        private void Expire(Camera camera)
        {
            if (frame != Time.frameCount || ((camera == left || camera == right) && !Queued(left, right)))
                Detach();
        }

        public void Detach()
        {
            if (ReferenceEquals(left, null) && ReferenceEquals(right, null)) return;
            Camera.onPreCull -= Expire;
            if (left && left.commandBufferCount > 0) left.RemoveCommandBuffer(Stage, commands);
            if (right && right.commandBufferCount > 0) right.RemoveCommandBuffer(Stage, commands);
            QuestFieldFragments.TrackDraw(ref queuedPieces, null);
            left = right = null;
            leftTarget = rightTarget = null;
        }

        public void Dispose()
        {
            Detach();
            commands?.Release();
            commands = null;
        }
    }
}
