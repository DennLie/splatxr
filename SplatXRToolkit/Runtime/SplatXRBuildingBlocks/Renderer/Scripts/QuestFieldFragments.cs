using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace SplatXR
{
    // One static mesh. The GPU flies its pieces from the original scan, even
    // while the LoD worker builds another order. No readback or per-frame upload.
    internal sealed class QuestFieldFragments : IDisposable
    {
        internal const string Name = "SplatXR/QuestFieldFragments";
        private const int Sides = 6, Width = 28, Cluster = 7;
        internal const int Limit = Sides * Width * Width;
        private const int SampleLimit = 65536;
        private static readonly int FlightId = Shader.PropertyToID("_SplatFlight");
        private readonly Mesh mesh;
        private readonly Material material;
        internal int Count { get; }

        internal static bool Supports(QuestFieldPattern kind) =>
            (kind >= QuestFieldPattern.VoxelWave && kind <= QuestFieldPattern.Rain) ||
            (kind >= QuestFieldPattern.Crystal && kind <= QuestFieldPattern.Fireflies);

        // A sparse cube map about the entry position approximates the first
        // visible layer. It is not a depth buffer. Each occupied bin retains
        // one original point, with no synthetic anchors in empty space.
        internal static int[] Select(Vector3[] centers, int originals, Vector3 entry)
        {
            if (centers == null || originals <= 0 || originals > centers.Length ||
                !float.IsFinite(entry.sqrMagnitude)) return Array.Empty<int>();
            var result = new int[Limit];
            Array.Fill(result, -1);
            var nearest = new float[Limit];
            int samples = Math.Min(originals, SampleLimit);
            for (int i = 0; i < samples; ++i)
            {
                int id = (int)((long)i * originals / samples);
                Vector3 v = centers[id] - entry;
                float squared = v.sqrMagnitude;
                if (!(squared > 1e-8f && float.IsFinite(squared))) continue;
                float x = Mathf.Abs(v.x), y = Mathf.Abs(v.y), z = Mathf.Abs(v.z);
                int face;
                float u, w;
                if (x >= y && x >= z) { face = v.x < 0 ? 1 : 0; u = v.z / x; w = v.y / x; }
                else if (y >= z) { face = v.y < 0 ? 3 : 2; u = v.x / y; w = v.z / y; }
                else { face = v.z < 0 ? 5 : 4; u = v.x / z; w = v.y / z; }
                int gx = Mathf.Clamp((int)((1 + u) * (Width / 2)), 0, Width - 1);
                int gy = Mathf.Clamp((int)((1 + w) * (Width / 2)), 0, Width - 1);
                int k = (face * Width + gy) * Width + gx;
                if (result[k] >= 0 && squared >= nearest[k]) continue;
                result[k] = id;
                nearest[k] = squared;
            }
            return result;
        }

        // Every cluster launches its firework from the member nearest its center.
        // Store this second anchor once. All other effects use individual points.
        private static int[] Roots(int[] bins)
        {
            var roots = new int[bins.Length];
            for (int face = 0; face < Sides; ++face)
                for (int y = 0; y < Width; y += Cluster)
                    for (int x = 0; x < Width; x += Cluster)
                    {
                        int start = (face * Width + y) * Width + x;
                        int best = int.MaxValue, root = -1;
                        for (int i = 0; i < Cluster * Cluster; ++i)
                        {
                            int a = i / Cluster, b = i % Cluster;
                            int id = bins[start + Width * a + b];
                            int dx = a - Cluster / 2, dy = b - Cluster / 2;
                            int d = dx * dx + dy * dy;
                            if (id < 0 || d >= best) continue;
                            best = d;
                            root = id;
                        }
                        for (int i = 0; i < Cluster * Cluster; ++i)
                            roots[start + Width * (i / Cluster) + i % Cluster] = root;
                    }
            return roots;
        }

        // X, Y, Z sign bits in order. Clockwise when seen from outside.
        private static readonly int[] Triangles =
        {
            0,2,1, 1,2,3,  4,5,6, 5,7,6,
            0,4,2, 2,4,6,  1,3,5, 3,7,5,
            0,1,4, 1,5,4,  2,6,3, 3,6,7
        };

        internal QuestFieldFragments(Shader shader, Vector3[] centers, int originals, Vector3 entry)
        {
            if (!shader || !shader.isSupported || shader.name != Name) return;
            int[] bins = Select(centers, originals, entry);
            foreach (int i in bins) if (i >= 0) ++Count;
            if (Count == 0) return;
            int[] roots = Roots(bins);
            var points = new Vector3[Count * 8];
            var corners = new Vector3[Count * 8];
            var launches = new Vector4[Count * 8];
            var indices = new int[Count * 36];
            int piece = 0;
            for (int i = 0; i < bins.Length; ++i)
            {
                if (bins[i] < 0) continue;
                int first = piece * 8;
                Vector4 launch = centers[roots[i]];
                launch.w = i + 1;
                for (int v = 0; v < 8; ++v)
                {
                    points[first + v] = centers[bins[i]];
                    corners[first + v] = new Vector3((v & 1) * 2 - 1, (v & 2) - 1, (v >> 2) * 2 - 1);
                    launches[first + v] = launch;
                }
                for (int t = 0; t < 36; ++t) indices[piece * 36 + t] = first + Triangles[t];
                ++piece;
            }
            try
            {
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                mesh = new Mesh { name = "Scan fragments", hideFlags = HideFlags.HideAndDontSave };
                mesh.vertices = points;
                mesh.normals = corners;
                mesh.tangents = launches;
                mesh.triangles = indices;
                mesh.UploadMeshData(true);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void Bind(MaterialPropertyBlock properties, float scale, QuestFieldPattern mode, float opacity)
        {
            properties.SetVector(FlightId, new Vector4(scale, (int)mode, opacity, 0));
        }

        internal void Queue(CommandBuffer commands, MaterialPropertyBlock properties) =>
            commands.DrawMesh(mesh, Matrix4x4.identity, material, 0, 0, properties);

        internal void Draw(RenderParams parameters)
        {
            parameters.material = material;
            Graphics.RenderMesh(parameters, mesh, 0, Matrix4x4.identity);
        }

        public void Dispose()
        {
            QuestSplatRenderer.DestroyOwned(mesh);
            QuestSplatRenderer.DestroyOwned(material);
        }
    }
}
