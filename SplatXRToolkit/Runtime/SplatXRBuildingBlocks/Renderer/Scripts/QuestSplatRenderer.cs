using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SplatXR
{
    // Must match SplatData in SplatXRSplatShader. Store each Gaussian only once,
    // in the same X-reflected coordinate system as the legacy mesh.
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct QuestSplatData
    {
        public readonly Vector4 CenterOpacity, Color, CovA, CovB;

        public QuestSplatData(Vector3 p, Vector3 rgb, float alpha, Vector3 a, Vector3 b)
        {
            CenterOpacity = new Vector4(-p.x, p.y, p.z, alpha);
            Color = rgb;
            CovA = new Vector4(a.x, -a.y, -a.z, 0);
            CovB = b;
        }

        // For a positive semidefinite covariance, its trace bounds the largest
        // eigenvalue. The shader cuts off the Gaussian at sqrt(8) standard deviations.
        public float Radius => Mathf.Sqrt(8f * Mathf.Max(0f, CovA.x + CovB.x + CovB.z));
    }

    internal sealed class QuestSplatRenderer : IDisposable
    {
        private static readonly int DataId = Shader.PropertyToID("_SplatData");
        private static readonly int OrderId = Shader.PropertyToID("_SplatOrder");
        private static readonly int MatrixId = Shader.PropertyToID("_SplatLocalToWorld");
        private static readonly int ScaleId = Shader.PropertyToID("_ScaleFactor");
        private static readonly ProfilerMarker SelectMarker = new ProfilerMarker("SplatXR.Quest.SelectAndSort");
        private static readonly ProfilerMarker UploadMarker = new ProfilerMarker("SplatXR.Quest.UploadOrder");
        private static readonly ProfilerMarker DrawMarker = new ProfilerMarker("SplatXR.Quest.Submit");
        private readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
        private readonly Plane[] left = new Plane[6], right = new Plane[6];
        private readonly GraphicsBuffer[] orders = new GraphicsBuffer[2];
        private readonly QuestSplatSelection selection;
        private readonly Bounds localBounds;
        private GraphicsBuffer data;
        private Material material;
        private Mesh quad;
        private int front;
        private Task<int> pending;
        private View lastView;
        private double startedAt, displayedAt;
        private bool hasView;
        private float workerMs;

        public Shader SplatShader => material.shader;
        public int SubmittedCount { get; private set; }
        public float SelectionMs { get; private set; }
        public float OrderAgeMs => displayedAt == 0 ? 0 : (float)((Time.realtimeSinceStartupAsDouble - displayedAt) * 1000);

        public static bool IsSupported => SystemInfo.supportsInstancing &&
            SystemInfo.graphicsShaderLevel >= 45 && SystemInfo.maxComputeBufferInputsVertex >= 2;

        public QuestSplatRenderer(Material source, Vector3[] positions, Vector3[] colors,
            float[] opacities, Vector3[] covA, Vector3[] covB)
        {
            int count = positions.Length;
            var packed = new QuestSplatData[count];
            var centers = new Vector3[count];
            var radii = new float[count];
            var bounds = new Bounds();
            for (int i = 0; i < count; ++i)
            {
                var record = new QuestSplatData(positions[i], colors[i], opacities[i], covA[i], covB[i]);
                packed[i] = record;
                centers[i] = record.CenterOpacity;
                radii[i] = record.Radius;
                var box = new Bounds(centers[i], Vector3.one * (2 * radii[i]));
                if (i == 0) bounds = box;
                else bounds.Encapsulate(box);
            }
            localBounds = bounds;
            selection = new QuestSplatSelection(centers, radii);

            try
            {
                data = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, 64);
                data.SetData(packed);
                for (int i = 0; i < orders.Length; ++i)
                    orders[i] = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, sizeof(uint));
                properties.SetBuffer(DataId, data);
                material = new Material(source) { hideFlags = HideFlags.HideAndDontSave };
                quad = new Mesh { name = "SplatXR Quest quad", hideFlags = HideFlags.HideAndDontSave };
                quad.vertices = new[] { new Vector3(-1, -1), new Vector3(1, -1), new Vector3(-1, 1), new Vector3(1, 1) };
                quad.triangles = new[] { 0, 2, 1, 2, 3, 1 };
                quad.UploadMeshData(true);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private struct View
        {
            public Matrix4x4 Matrix, Left, Right;
            public Vector3 Eye, CropMin, CropMax, Rotation;
            public Quaternion InverseCropRotation;
            public bool Stereo, Crop;
            public float Padding;

            public bool Matches(in View other) =>
                Matrix == other.Matrix && Left == other.Left && Right == other.Right &&
                Eye == other.Eye && Stereo == other.Stereo && Padding == other.Padding &&
                Crop == other.Crop && (!Crop || (CropMin == other.CropMin && CropMax == other.CropMax && Rotation == other.Rotation));
        }

        public void Render(Camera camera, Material source, Transform transform, float interval, float padding,
            bool crop, Vector3 cropMin, Vector3 cropMax, Vector3 rotation)
        {
            Matrix4x4 model = transform.localToWorldMatrix;
            var view = new View
            {
                Matrix = model * Matrix4x4.Scale(Vector3.one * source.GetFloat(ScaleId)),
                Eye = camera.transform.position, Stereo = camera.stereoEnabled, Padding = padding,
                Crop = crop, CropMin = cropMin, CropMax = cropMax, Rotation = rotation
            };
            if (view.Stereo)
            {
                view.Left = camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left) *
                    camera.GetStereoViewMatrix(Camera.StereoscopicEye.Left);
                view.Right = camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Right) *
                    camera.GetStereoViewMatrix(Camera.StereoscopicEye.Right);
            }
            else view.Left = camera.cullingMatrix;

            if (pending != null && pending.IsCompleted)
            {
                SubmittedCount = pending.GetAwaiter().GetResult();
                SelectionMs = workerMs;
                displayedAt = startedAt;
                pending = null;
                if (SubmittedCount > 0)
                {
                    using (UploadMarker.Auto())
                    {
                        front ^= 1;
                        orders[front].SetData(selection.Order, 0, 0, SubmittedCount);
                        properties.SetBuffer(OrderId, orders[front]);
                    }
                }
            }

            double now = Time.realtimeSinceStartupAsDouble;
            if (pending == null && (!hasView || (now - startedAt >= interval && !view.Matches(lastView))))
            {
                // Plane arrays and lastView are immutable for the duration of one task.
                // The worker never touches a camera, material, mesh or graphics buffer.
                ExtractPlanes(view.Left, left);
                if (view.Stereo) ExtractPlanes(view.Right, right);
                startedAt = now;
                view.InverseCropRotation = crop ? Quaternion.Inverse(Quaternion.Euler(rotation)) : Quaternion.identity;
                lastView = view;
                hasView = true;
                pending = Task.Run(Select);
            }

            if (SubmittedCount == 0) return;
            using (DrawMarker.Auto())
            {
                // Keep the source asset and its keyword state intact, including in Play Mode.
                material.CopyPropertiesFromMaterial(source);
                material.enableInstancing = true;
                material.EnableKeyword("SPLATXR_BUFFERED");
                properties.SetMatrix(MatrixId, model);
                var renderParams = new RenderParams(material)
                {
                    camera = camera,
                    layer = transform.gameObject.layer,
                    worldBounds = WorldBounds(localBounds, view.Matrix, padding),
                    matProps = properties,
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = false,
                    lightProbeUsage = LightProbeUsage.Off
                };
                Graphics.RenderMeshPrimitives(renderParams, quad, 0, SubmittedCount);
            }
        }

        private static void ExtractPlanes(Matrix4x4 clip, Plane[] planes)
        {
            // Reserve angular headroom for motion between asynchronous updates.
            clip.SetRow(0, clip.GetRow(0) / 1.15f);
            clip.SetRow(1, clip.GetRow(1) / 1.15f);
            GeometryUtility.CalculateFrustumPlanes(clip, planes);
        }

        internal static Bounds WorldBounds(Bounds bounds, Matrix4x4 matrix, float padding)
        {
            Vector3 e = bounds.extents;
            Vector3 width = Vector3.zero;
            for (int axis = 0; axis < 3; ++axis)
                width[axis] = Mathf.Abs(matrix[axis, 0]) * e.x + Mathf.Abs(matrix[axis, 1]) * e.y +
                    Mathf.Abs(matrix[axis, 2]) * e.z + Mathf.Max(0f, padding);
            return new Bounds(matrix.MultiplyPoint3x4(bounds.center), width * 2);
        }

        private int Select()
        {
            using (SelectMarker.Auto())
            {
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                int count = selection.Select(lastView.Matrix, lastView.Eye, left, lastView.Stereo ? right : null,
                    lastView.Padding, lastView.Crop, lastView.CropMin, lastView.CropMax,
                    lastView.InverseCropRotation);
                workerMs = (float)((System.Diagnostics.Stopwatch.GetTimestamp() - start) *
                    1000.0 / System.Diagnostics.Stopwatch.Frequency);
                return count;
            }
        }

        public void Dispose()
        {
            // An outstanding worker owns only its managed snapshot. It can finish
            // without blocking the main thread or writing to a replacement renderer.
            data?.Dispose();
            foreach (var order in orders) order?.Dispose();
            if (quad != null) Object.Destroy(quad);
            if (material != null) Object.Destroy(material);
        }
    }
}
