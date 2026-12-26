using UnityEngine;

namespace SplatXR
{
    /// <summary>
    /// Attach to a dedicated Built-in portal surface for a single buffered source.
    /// Keep the surface layer out of both eye cameras. This component owns the
    /// surface renderer's forceRenderingOff flag while attached.
    /// </summary>
    [RequireComponent(typeof(MeshRenderer)), DisallowMultipleComponent]
    public sealed class QuestPortalSurface : MonoBehaviour
    {
        public BaseRendererSplatXR source;

        private MeshRenderer surface;
        private bool restore;
        private int leftFrame = -1, rightFrame = -1, readyFrame = -1;
        private RenderTexture left, right;

        public bool ReadyInFrame(int frame) => readyFrame == frame && surface != null &&
            surface.enabled && !surface.forceRenderingOff && isActiveAndEnabled;

        private void Awake()
        {
            surface = GetComponent<MeshRenderer>();
            restore = surface.forceRenderingOff;
        }

        private void OnEnable()
        {
            Hide();
            Camera.onPreCull += BeforeCull;
            Camera.onPostRender += AfterRender;
        }

        private void Hide()
        {
            if (surface != null) surface.forceRenderingOff = true;
            readyFrame = -1;
        }

        private void OnDisable()
        {
            Camera.onPreCull -= BeforeCull;
            Camera.onPostRender -= AfterRender;
            Hide();
            leftFrame = rightFrame = -1;
            left = right = null;
        }

        private void OnDestroy()
        {
            if (surface != null) surface.forceRenderingOff = restore;
        }

        private void AfterRender(Camera camera)
        {
            if (source == null || !source.isActiveAndEnabled || !source.questUsePortalPair ||
                camera == null || !camera.isActiveAndEnabled || camera.targetTexture == null) return;
            var draw = source.QuestLastSubmission;
            int frame = Time.frameCount;
            if (draw.Passes != 2 || !draw.InFrame(frame)) return;
            if (source.questPortalLeft != null && camera.gameObject == source.questPortalLeft.gameObject)
            {
                left = camera.targetTexture;
                leftFrame = frame;
            }
            if (source.questPortalRight != null && camera.gameObject == source.questPortalRight.gameObject)
            {
                right = camera.targetTexture;
                rightFrame = frame;
            }
        }

        private void BeforeCull(Camera camera)
        {
            if (camera != Camera.main) return;
            int frame = Time.frameCount;
            if (surface == null || leftFrame != frame || rightFrame != frame ||
                source == null || !source.isActiveAndEnabled || !source.questUsePortalPair ||
                !source.QuestLastSubmission.InFrame(frame) || source.QuestLastSubmission.Passes != 2 ||
                left == null || right == null || left == right || !left.IsCreated() || !right.IsCreated() ||
                !Check(camera, source.questPortalLeft, Camera.StereoscopicEye.Left, left, "_LeftEyeTex") ||
                !Check(camera, source.questPortalRight, Camera.StereoscopicEye.Right, right, "_RightEyeTex") ||
                (source.questPortalCommands && !source.PortalQueued(
                    source.questPortalLeft.GetComponent<Camera>(), source.questPortalRight.GetComponent<Camera>())))
            {
                Hide();
                return;
            }

            readyFrame = frame;
            surface.forceRenderingOff = false;
        }

        private bool Check(Camera anchor, BlendingPortalCamera eye, Camera.StereoscopicEye side,
            RenderTexture captured, string slot)
        {
            var material = surface.sharedMaterial;
            return eye != null && material != null && eye.PortalMaterial == material &&
                eye.TryGetBufferedEye(anchor, side, 1 << source.gameObject.layer, out var camera) &&
                camera.targetTexture == captured && material.GetTexture(slot) == captured;
        }
    }
}
