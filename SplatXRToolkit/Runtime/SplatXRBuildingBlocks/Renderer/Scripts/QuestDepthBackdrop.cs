using UnityEngine;
using UnityEngine.Rendering;

namespace SplatXR
{
    // The library publishes a new scene from the renderer's LateUpdate.
    [DefaultExecutionOrder(1000)]
    [AddComponentMenu("SplatXR/Quest Depth Backdrop")]
    public sealed class QuestDepthBackdrop : MonoBehaviour
    {
        private static readonly int WorldToAnchorId = Shader.PropertyToID("_WorldToAnchor");
        private static readonly int MonoEyeId = Shader.PropertyToID("_MonoEye");

        private static readonly int TintId = Shader.PropertyToID("_BackdropTint");
        private static readonly int GainsId = Shader.PropertyToID("_LayerGains");

        [Header("Static backdrop. Stay close to the baked viewpoint.")]
        [SerializeField, Tooltip("The transform is the baked center pose, looking along local +Z. Use a positive uniform world scale. Large translations can reveal holes or incorrect depth.")]
        private QuestDepthBackdropAsset asset;
        [SerializeField, Tooltip("Only this camera draws the backdrop. Include this object's layer in its culling mask. Leave empty to disable drawing.")]
        private Camera targetCamera;
        [SerializeField, Range(0, 1), Tooltip("For a mono camera choose the left (0) or right (1) baked eye. Multiview selects the eye automatically.")]
        private int monoEye;

        [Header("Optional scene pairing")]
        [SerializeField, Tooltip("Assign the library and exact near file name. New backdrops also check the loaded package content.")]
        private QuestSceneLibrary library;
        [SerializeField, Tooltip("Include .sxrq. Leave both pairing fields empty for a standalone backdrop.")]
        private string nearFile;

        public QuestSceneLibrary Library { get => library; set => library = value; }
        public string NearFile { get => nearFile; set => nearFile = value; }

        [Header("Appearance")]
        [SerializeField, Tooltip("Tint and opacity for all three layers. The underlying scene asset stays unchanged.")]
        private Color tint = Color.white;
        [SerializeField, Min(0), Tooltip("Linear brightness. Drive this value with animation or an audio envelope.")]
        private float intensity = 1f;
        [SerializeField, Tooltip("Additional linear brightness for near, middle and far layers, respectively.")]
        private Vector3 layerIntensity = Vector3.one;

        public Color Tint { get => tint; set => tint = value; }
        public float Intensity { get => intensity; set => intensity = value; }
        public Vector3 LayerIntensity { get => layerIntensity; set => layerIntensity = value; }
        public void SetIntensity(float value) => intensity = value;

        private static float Gain(float x) => float.IsFinite(x) ? Mathf.Clamp(x, 0, 64) : 1f;

        public QuestDepthBackdropAsset Asset { get => asset; set => asset = value; }
        public Camera TargetCamera { get => targetCamera; set => targetCamera = value; }
        public int MonoEye { get => monoEye; set => monoEye = Mathf.Clamp(value, 0, 1); }

        private Mesh enclosure;
        private MaterialPropertyBlock properties;
        private bool warnedScale;

        internal bool MatchesScene()
        {
            bool hasName = !string.IsNullOrEmpty(nearFile);
            if (library == null) return !hasName;
            if (!hasName || !library.isActiveAndEnabled || library.CurrentFile != nearFile) return false;
            // Keep name-only pairing for already published assets. A filename
            // can be reused for a different scan after a package replacement.
            var expected = asset != null ? asset.NearContentId : null;
            return string.IsNullOrEmpty(expected) || expected == library.CurrentContentId;
        }

        private void LateUpdate()
        {
            Camera view = targetCamera;
            if (view == null || !view.isActiveAndEnabled || view.orthographic ||
                (view.cullingMask & (1 << gameObject.layer)) == 0 || asset == null || asset.Material == null)
                return;

            if (!MatchesScene()) return;

            var anchor = transform;
            var pose = anchor.localToWorldMatrix;
            if (!HasUniformScale(pose, anchor.localScale))
            {
                if (!warnedScale)
                    Debug.LogWarning("Quest Depth Backdrop needs a positive uniform world scale without shear.", this);
                warnedScale = true;
                return;
            }
            warnedScale = false;
            if (enclosure == null) enclosure = MakeCube();
            properties ??= new MaterialPropertyBlock();
            properties.SetMatrix(WorldToAnchorId, anchor.worldToLocalMatrix);
            properties.SetFloat(MonoEyeId, monoEye);
            // Keep appearance local to this instance. RGB scales linear light,
            // alpha fades the already-composited background as a single unit.
            Color color = tint.linear;
            float gain = Gain(intensity);
            properties.SetVector(TintId, new Vector4(Gain(color.r) * gain, Gain(color.g) * gain,
                Gain(color.b) * gain, Mathf.Clamp01(Gain(color.a))));
            properties.SetVector(GainsId, new Vector4(Gain(layerIntensity.z), Gain(layerIntensity.y),
                Gain(layerIntensity.x), 0));

            // Only the rasterization shell grows with camera displacement. The
            // projected scene and its depth planes stay fixed at the baked pose.
            Vector3 center = pose.GetColumn(3);
            Vector3 eye = view.cameraToWorldMatrix.GetColumn(3);
            float radius = (eye - center).magnitude + Mathf.Max(8f, 2f * view.nearClipPlane);
            var draw = new RenderParams(asset.Material)
            {
                camera = view,
                layer = gameObject.layer,
                worldBounds = new Bounds(center, Vector3.one * (2f * radius)),
                matProps = properties,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                lightProbeUsage = LightProbeUsage.Off
            };
            Graphics.RenderMesh(draw, enclosure, 0, Matrix4x4.TRS(center, Quaternion.identity, Vector3.one * radius));
        }

        // Check the basis too. Rotated children of scaled parents can inherit shear.
        internal static bool HasUniformScale(Matrix4x4 pose, Vector3 localScale)
        {
            Vector3 x = pose.GetColumn(0), y = pose.GetColumn(1), z = pose.GetColumn(2);
            float size = x.sqrMagnitude, tolerance = size * 1e-5f;
            return localScale.x > 0 && localScale.y > 0 && localScale.z > 0 &&
                size > 0 && float.IsFinite(size) && Vector3.Dot(Vector3.Cross(x, y), z) > 0 &&
                Mathf.Abs(y.sqrMagnitude - size) <= tolerance && Mathf.Abs(z.sqrMagnitude - size) <= tolerance &&
                Mathf.Abs(Vector3.Dot(x, y)) <= tolerance && Mathf.Abs(Vector3.Dot(x, z)) <= tolerance &&
                Mathf.Abs(Vector3.Dot(y, z)) <= tolerance;
        }

        private static Mesh MakeCube()
        {
            var mesh = new Mesh { name = "SplatXR backdrop enclosure", hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = new[]
            {
                new Vector3(-1, -1, -1), new Vector3(1, -1, -1), new Vector3(1, 1, -1), new Vector3(-1, 1, -1),
                new Vector3(-1, -1, 1), new Vector3(1, -1, 1), new Vector3(1, 1, 1), new Vector3(-1, 1, 1)
            };
            mesh.triangles = new[]
            {
                0, 1, 2, 0, 2, 3,  4, 7, 6, 4, 6, 5,
                0, 3, 7, 0, 7, 4,  1, 5, 6, 1, 6, 2,
                0, 4, 5, 0, 5, 1,  3, 2, 6, 3, 6, 7
            };
            mesh.UploadMeshData(true);
            return mesh;
        }

        private void OnDisable()
        {
            if (enclosure == null) return;
            if (Application.isPlaying) Destroy(enclosure);
            else DestroyImmediate(enclosure);
            enclosure = null;
        }
    }
}
