using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using System.IO;

namespace SplatXR
{
    public class BlendingPortalCamera : MonoBehaviour
    {
        public Camera.StereoscopicEye targetStereoscopicEye;

        [Tooltip("In XR, follow the pose and projection of the selected eye. Requires a rigid, unscaled rig.")]
        public bool matchHeadsetView;
        [Tooltip("In XR, size this portal target to the current eye texture instead of 1680 x 1760.")]
        public bool matchEyeTextureSize;

        private Quaternion initialRotation;
        private bool followingEye, wasInXR;
        private RenderTexture camouflageTexture;
        private MaterialLibrary materialLibrary;
        private Camera centerEyeAnchorCamera;

        private float halfIPD = 0.03f;

        private void DisableUnboundCamera()
        {
            var eye = GetComponent<Camera>();
            if (eye != null && eye.targetTexture == null) eye.enabled = false;
            enabled = false;
        }

        void Start()
        {
            materialLibrary = FindAnyObjectByType<MaterialLibrary>();
            if (materialLibrary == null || materialLibrary.portalMaterial == null)
            {
                Debug.LogError($"[BlendingPortalCamera] {name}: no MaterialLibrary with a portalMaterial found in the scene. Add the SplatBlendingPortal prefab.", this);
                DisableUnboundCamera();
                return;
            }

            centerEyeAnchorCamera = transform.parent != null ? transform.parent.GetComponentInParent<Camera>() : null;
            if (centerEyeAnchorCamera == null) centerEyeAnchorCamera = Camera.main;
            if (centerEyeAnchorCamera == null)
            {
                Debug.LogError($"[BlendingPortalCamera] {name}: no XR camera found. Parent this object under the CenterEyeAnchor camera.", this);
                DisableUnboundCamera();
                return;
            }

            initialRotation = transform.localRotation;
            setEyePosition();
            var camera = GetComponent<Camera>();
            if (camera == null || !EnsureTarget(camera))
            {
                Debug.LogError($"[BlendingPortalCamera] {name}: cannot initialize the portal camera target.", this);
                DisableUnboundCamera();
                return;
            }
            wasInXR = XRSettings.enabled;
            if (!wasInXR) camera.projectionMatrix = centerEyeAnchorCamera.projectionMatrix;
        }

        internal static Vector2Int TargetSize(bool xr, bool match, int width, int height)
        {
            if (!xr) return new Vector2Int(488, 512);
            if (match && width > 0 && height > 0) return new Vector2Int(width, height);
            return new Vector2Int(1680, 1760);
        }

        private string EyeSlot => targetStereoscopicEye == Camera.StereoscopicEye.Left
            ? "_LeftEyeTex" : "_RightEyeTex";

        private bool EnsureTarget(Camera camera)
        {
            bool xr = XRSettings.enabled;
            bool match = xr && matchEyeTextureSize;
            var size = TargetSize(xr, match, match ? XRSettings.eyeTextureWidth : 0,
                match ? XRSettings.eyeTextureHeight : 0);
            var prior = camouflageTexture;
            if (prior != null && prior.width == size.x && prior.height == size.y)
            {
                if (!prior.IsCreated() && !prior.Create()) return false;
                if (PortalMaterial.GetTexture(EyeSlot) != prior)
                    PortalMaterial.SetTexture(EyeSlot, prior);
                return true;
            }

            var next = new RenderTexture(size.x, size.y, 24)
            {
                antiAliasing = Mathf.Max(1, QualitySettings.antiAliasing),
                name = "SplatXR portal " + targetStereoscopicEye
            };
            if (!next.Create())
            {
                Destroy(next);
                return false;
            }
            camera.targetTexture = next;
            PortalMaterial.SetTexture(EyeSlot, next);
            camouflageTexture = next;
            if (prior != null)
            {
                prior.Release();
                Destroy(prior);
            }
            return true;
        }

        private int preparedFrame = -1;
        private bool projectionReady;
        internal Material PortalMaterial => materialLibrary != null ? materialLibrary.portalMaterial : null;

        // Both components run in LateUpdate. Whichever runs first prepares this eye.
        private void LateUpdate() => PrepareEye();

        private void PrepareEye()
        {
            if (preparedFrame == Time.frameCount || camouflageTexture == null || PortalMaterial == null) return;
            preparedFrame = Time.frameCount;
            projectionReady = false;
            var camera = GetComponent<Camera>();
            if (camera == null || camera.targetTexture != camouflageTexture || !EnsureTarget(camera)) return;
            if (centerEyeAnchorCamera == null) return;
            bool xr = XRSettings.enabled;
            if (wasInXR && !xr) camera.projectionMatrix = centerEyeAnchorCamera.projectionMatrix;
            wasInXR = xr;
            if (!xr || !matchHeadsetView)
            {
                if (followingEye)
                {
                    transform.localRotation = initialRotation;
                    setEyePosition();
                    followingEye = false;
                }
            }
            if (xr)
            {
                if (!TryGetEyeProjection(out Matrix4x4 projection)) return;
                camera.projectionMatrix = projection;
            }
            projectionReady = true;
            camera.aspect = (float)camouflageTexture.width / camouflageTexture.height;
        }

        internal bool TryGetBufferedEye(Camera anchor, Camera.StereoscopicEye eye, int mask, out Camera result)
        {
            result = null;
            if (!isActiveAndEnabled || targetStereoscopicEye != eye || centerEyeAnchorCamera != anchor ||
                transform.parent != anchor.transform || PortalMaterial == null || camouflageTexture == null)
                return false;

            var camera = GetComponent<Camera>();
            if (camera == null || !camera.isActiveAndEnabled || camera.targetTexture != camouflageTexture ||
                camera.stereoTargetEye != StereoTargetEyeMask.None || camera.stereoEnabled || camera.orthographic ||
                !(camera.depth < anchor.depth) || (camera.cullingMask & mask) == 0) return false;

            PrepareEye();
            if (!projectionReady || !IsValidProjection(camera.projectionMatrix)) return false;
            result = camera;
            return true;
        }

        private static readonly List<XRDisplaySubsystem> displaySubsystems = new List<XRDisplaySubsystem>();

        private bool TryGetEyeProjection(out Matrix4x4 projection)
        {
            int eye = targetStereoscopicEye == Camera.StereoscopicEye.Left ? 0 : 1;

            SubsystemManager.GetSubsystems(displaySubsystems);
            foreach (var display in displaySubsystems)
            {
                if (!display.running) continue;

                int passCount = display.GetRenderPassCount();
                if (passCount == 0) continue;

                display.GetRenderPass(passCount == 1 ? 0 : Mathf.Min(eye, passCount - 1), out XRDisplaySubsystem.XRRenderPass pass);
                int parameters = pass.GetRenderParameterCount();
                if (parameters == 0 || (passCount == 1 && parameters < 2)) continue;
                int paramIndex = parameters > 1 ? eye : 0;
                pass.GetRenderParameter(centerEyeAnchorCamera, paramIndex, out XRDisplaySubsystem.XRRenderParameter parameter);

                projection = parameter.projection;
                if (IsValidProjection(projection) && (!matchHeadsetView || FollowEye(parameter.view)))
                    return true;
            }

            if (centerEyeAnchorCamera.stereoEnabled)
            {
                projection = centerEyeAnchorCamera.GetStereoProjectionMatrix(targetStereoscopicEye);
                if (IsValidProjection(projection) && (!matchHeadsetView ||
                    FollowEye(centerEyeAnchorCamera.GetStereoViewMatrix(targetStereoscopicEye)))) return true;
            }

            projection = default;
            return false;
        }

        private bool FollowEye(Matrix4x4 view)
        {
            if (!TryEyePose(view, out var position, out var rotation)) return false;
            transform.SetPositionAndRotation(position, rotation);
            followingEye = true;
            return true;
        }

        internal static bool TryEyePose(Matrix4x4 view, out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = Quaternion.identity;
            for (int i = 0; i < 16; ++i)
                if (!float.IsFinite(view[i])) return false;
            // A Unity camera looks down -Z in view space. Reject tracking data with scale,
            // shear or the wrong handedness rather than inventing a stereo offset.
            const float epsilon = .001f;
            if (Mathf.Abs(view.m30) > 1e-6f || Mathf.Abs(view.m31) > 1e-6f ||
                Mathf.Abs(view.m32) > 1e-6f || Mathf.Abs(1f - view.m33) > 1e-6f) return false;
            Vector3 right = view.GetRow(0);
            Vector3 up = view.GetRow(1);
            Vector3 forward = -view.GetRow(2);
            if (Mathf.Abs(right.sqrMagnitude - 1f) > epsilon ||
                Mathf.Abs(up.sqrMagnitude - 1f) > epsilon ||
                Mathf.Abs(Vector3.Dot(right, up)) > epsilon ||
                (Vector3.Cross(right, up) - forward).sqrMagnitude > epsilon * epsilon) return false;
            var origin = new Vector3(-view.m03, -view.m13, -view.m23);
            position = origin.x * right + origin.y * up - origin.z * forward;
            if (!float.IsFinite(position.x) || !float.IsFinite(position.y) || !float.IsFinite(position.z))
                return false;
            rotation = Quaternion.LookRotation(forward, up);
            return true;
        }

        private static bool IsValidProjection(Matrix4x4 m)
        {
            for (int i = 0; i < 16; ++i)
                if (!float.IsFinite(m[i])) return false;
            return m.m00 != 0f && m.m11 != 0f;
        }

        void OnDisable()
        {
            preparedFrame = -1;
            projectionReady = false;
            if (PortalMaterial != null && camouflageTexture != null &&
                PortalMaterial.GetTexture(EyeSlot) == camouflageTexture)
                PortalMaterial.SetTexture(EyeSlot, null);
        }

        void OnDestroy()
        {
            if (camouflageTexture == null) return;

            Camera portalCamera = GetComponent<Camera>();
            if (portalCamera != null && portalCamera.targetTexture == camouflageTexture)
            {
                portalCamera.enabled = false;
                portalCamera.targetTexture = null;
            }

            camouflageTexture.Release();
            Destroy(camouflageTexture);
            camouflageTexture = null;
        }

        private void setEyePosition()
        {
            if (targetStereoscopicEye == Camera.StereoscopicEye.Left)
            {
                transform.localPosition = new Vector3(-1 * halfIPD, 0, 0);
            }
            else if (targetStereoscopicEye == Camera.StereoscopicEye.Right)
            {
                transform.localPosition = new Vector3(halfIPD, 0, 0);
            }
        }


        public void SaveRenderTextureToFile(RenderTexture renderTextureToSave, string filePath)
        {
            RenderTexture currentRT = RenderTexture.active;
            RenderTexture.active = renderTextureToSave;

            Texture2D texture = new Texture2D(renderTextureToSave.width, renderTextureToSave.height, TextureFormat.RGB24, false);
            texture.ReadPixels(new Rect(0, 0, renderTextureToSave.width, renderTextureToSave.height), 0, 0);
            texture.Apply();

            RenderTexture.active = currentRT;

            byte[] textureBytes = texture.EncodeToJPG();
            string fullPath = Path.Combine(Application.persistentDataPath, filePath);
            File.WriteAllBytes(fullPath, textureBytes);
        }

        public void SaveTextureToFile(Texture2D textureToSave, string filePath)
        {
            byte[] textureBytes = textureToSave.EncodeToJPG();
            string fullPath = Path.Combine(Application.persistentDataPath, filePath);
            File.WriteAllBytes(fullPath, textureBytes);
        }


    }
}
