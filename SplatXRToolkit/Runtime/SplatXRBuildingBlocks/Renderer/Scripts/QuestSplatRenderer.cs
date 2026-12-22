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

        // Proxy records are already in the reflected coordinate system.
        public QuestSplatData(Vector4 centerOpacity, Vector4 color, Vector4 covA, Vector4 covB)
        {
            CenterOpacity = centerOpacity;
            Color = color;
            CovA = covA;
            CovB = covB;
        }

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
        public bool Packed { get; }
        public bool LodActive { get; }
        public int ProxyCount { get; private set; }
        public float EstimatedPixels { get; private set; }
        public bool OverBudget { get; private set; }
        public int SubmittedCount { get; private set; }
        public float SelectionMs { get; private set; }
        public float OrderAgeMs => displayedAt == 0 ? 0 : (float)((Time.realtimeSinceStartupAsDouble - displayedAt) * 1000);

        public static bool IsSupported => SystemInfo.supportsInstancing &&
            SystemInfo.graphicsShaderLevel >= 45 && SystemInfo.maxComputeBufferInputsVertex >= 2;

        public QuestSplatRenderer(Material source, Vector3[] positions, Vector3[] colors,
            float[] opacities, Vector3[] covA, Vector3[] covB, bool packed = false, QuestLodTree tree = null)
        {
            Packed = packed;
            LodActive = tree != null;
            int originalCount = positions.Length;
            int count = checked(originalCount + (tree?.Proxies.Length ?? 0));
            int chunk = Math.Min(16384, count);
            var full = packed ? null : new QuestSplatData[chunk];
            var compact = packed ? new QuestPackedSplatData[chunk] : null;
            var centers = new Vector3[count];
            var radii = new float[count];
            var area = tree == null ? null : new float[count];
            var bounds = new Bounds();
            try
            {
                data = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, packed ? QuestPackedSplatData.Stride : 64);
                // Stream fixed-size upload chunks. Store full-detail splats in the
                // baked spatial order to keep selection and GPU reads contiguous.
                for (int offset = 0; offset < count; offset += chunk)
                {
                    int length = Math.Min(chunk, count - offset);
                    for (int j = 0; j < length; ++j)
                    {
                        int i = offset + j;
                        QuestSplatData record;
                        if (i >= originalCount) record = tree.Proxies[i - originalCount];
                        else
                        {
                            int id = tree == null ? i : tree.OriginalIds[i];
                            record = new QuestSplatData(positions[id], colors[id], opacities[id], covA[id], covB[id]);
                        }
                        if (packed) compact[j] = new QuestPackedSplatData(record);
                        else full[j] = record;
                        centers[i] = record.CenterOpacity;
                        radii[i] = record.Radius * (packed ? 1.001f : 1f);
                        if (area != null) area[i] = QuestLodPlanner.Weight(record);
                        var box = new Bounds(centers[i], Vector3.one * (2 * radii[i]));
                        if (i == 0) bounds = box;
                        else bounds.Encapsulate(box);
                    }
                    if (packed) data.SetData(compact, 0, offset, length);
                    else data.SetData(full, 0, offset, length);
                }
                localBounds = bounds;
                selection = new QuestSplatSelection(centers, radii, tree, SumWeights(tree, area));
                for (int i = 0; i < orders.Length; ++i)
                    orders[i] = new GraphicsBuffer(GraphicsBuffer.Target.Structured, originalCount, sizeof(uint));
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

        private static Vector4[] SumWeights(QuestLodTree tree, float[] area)
        {
            if (tree == null) return null;
            var weights = new Vector4[tree.Cells.Length];
            for (int i = 0; i < weights.Length; ++i)
            {
                var cell = tree.Cells[i];
                for (int level = 0; level < 4; ++level)
                {
                    int start = cell.Offset(level) + (level > 0 ? tree.OriginalIds.Length : 0);
                    int end = start + cell.Size(level);
                    float sum = 0;
                    for (int j = start; j < end; ++j) sum += area[j];
                    weights[i][level] = sum;
                }
            }
            return weights;
        }

        private struct View
        {
            public Matrix4x4 Matrix, Left, Right;
            public Vector3 Eye, CropMin, CropMax, Rotation;
            public Quaternion InverseCropRotation;
            public bool Stereo, Crop;
            public float Padding;
            public QuestLodView Lod;

            public bool Matches(in View other) =>
                Matrix == other.Matrix && Left == other.Left && Right == other.Right &&
                Eye == other.Eye && Stereo == other.Stereo && Padding == other.Padding &&
                Lod.SplatBudget == other.Lod.SplatBudget && Lod.PixelBudget == other.Lod.PixelBudget &&
                Lod.HalfSize == other.Lod.HalfSize && Lod.Near == other.Lod.Near && Lod.Far == other.Lod.Far &&
                Crop == other.Crop && (!Crop || (CropMin == other.CropMin && CropMax == other.CropMax && Rotation == other.Rotation));
        }

        public void Render(Camera camera, Material source, Transform transform, float interval, float padding,
            bool crop, Vector3 cropMin, Vector3 cropMax, Vector3 rotation, int splatBudget, float pixelBudget)
        {
            Matrix4x4 model = transform.localToWorldMatrix;
            var view = new View
            {
                Matrix = model * Matrix4x4.Scale(Vector3.one * source.GetFloat(ScaleId)),
                Eye = camera.transform.position, Stereo = camera.stereoEnabled, Padding = padding,
                Crop = crop, CropMin = cropMin, CropMax = cropMax, Rotation = rotation
            };
            int height = LodActive ? camera.scaledPixelHeight : 0;
            int width = LodActive ? camera.scaledPixelWidth : 0;
            if (view.Stereo)
            {
                var lp = camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left);
                var rp = camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Right);
                view.Left = lp * camera.GetStereoViewMatrix(Camera.StereoscopicEye.Left);
                view.Right = rp * camera.GetStereoViewMatrix(Camera.StereoscopicEye.Right);
                if (LodActive)
                {
                    int eyeHeight = UnityEngine.XR.XRSettings.eyeTextureHeight;
                    if (eyeHeight > 0) height = eyeHeight;
                    int eyeWidth = UnityEngine.XR.XRSettings.eyeTextureWidth;
                    if (eyeWidth > 0) width = eyeWidth;
                    view.Lod.Left = new QuestLodEye(view.Left, lp);
                    view.Lod.Right = new QuestLodEye(view.Right, rp);
                }
            }
            else
            {
                view.Left = camera.cullingMatrix;
                if (LodActive) view.Lod.Left = new QuestLodEye(view.Left, camera.projectionMatrix);
            }
            if (LodActive)
            {
                view.Lod.HalfSize = new Vector2(width * 0.5f, height * 0.5f);
                view.Lod.Near = camera.nearClipPlane;
                view.Lod.Far = camera.farClipPlane;
                view.Lod.SplatBudget = splatBudget;
                view.Lod.PixelBudget = pixelBudget;
            }

            if (pending != null && pending.IsCompleted)
            {
                SubmittedCount = pending.GetAwaiter().GetResult();
                ProxyCount = selection.ProxyCount;
                EstimatedPixels = selection.EstimatedPixels;
                OverBudget = selection.OverBudget;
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
                if (Packed) material.EnableKeyword("SPLATXR_PACKED");
                else material.DisableKeyword("SPLATXR_PACKED");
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
                    lastView.InverseCropRotation, lastView.Lod);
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
