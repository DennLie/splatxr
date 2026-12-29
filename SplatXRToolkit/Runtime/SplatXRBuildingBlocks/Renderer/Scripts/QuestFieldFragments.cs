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
        internal const string EmitterKeyword = "SPLATXR_FIELD_EMITTER";
        private readonly Material material, emitterMaterial, preparedMaterial;
        private const string PreparedKeyword = "SPLATXR_FIELD_PREPARED";
        private const string BasicKernel = "SplatXRBuildFlights", EmitterKernel = "SplatXRBuildEmitterFlights";
        private const int GroupSize = 64;
        private static readonly int SourcesId = Shader.PropertyToID("_SplatFlightSources");
        private static readonly int PosesId = Shader.PropertyToID("_SplatFlightPoses");
        private static readonly int CountId = Shader.PropertyToID("_SplatFlightCount");
        private static readonly int OriginId = Shader.PropertyToID("_SplatFieldOrigin");
        private static readonly int EyeId = Shader.PropertyToID("_SplatFieldEye");
        private static readonly int[] FlightParams =
        {
            FlightId, OriginId, EyeId, Shader.PropertyToID("_SplatQuietZone"),
            Shader.PropertyToID("_SplatFieldClock"), Shader.PropertyToID("_SplatFieldSignal"),
            Shader.PropertyToID("_SplatFieldCool"), Shader.PropertyToID("_SplatFieldMid"),
            Shader.PropertyToID("_SplatFieldWarm")
        };
        private readonly ComputeShader motion;
        private readonly ComputeBuffer sources, poses;
        private readonly int basic, emitter;
        private int queued;
        private bool retired;
        private int warmupFrame = -1;
        private MaterialPropertyBlock dormant;
        private readonly int[] anchors;
        internal int Count { get; }

        // An evenly spaced subset of the occupied cells, independent of the
        // current view, animation, LoD and which eye is being drawn.
        internal static bool FromEmitter(int piece, int total)
        {
            if (total <= 0 || (uint)piece >= total) return false;
            int launches = Math.Min(128, (total + 5) / 6);
            return piece * launches % total < launches;
        }

        internal static bool Supports(QuestFieldPattern kind) =>
            (kind >= QuestFieldPattern.VoxelWave && kind <= QuestFieldPattern.Rain) ||
            (kind >= QuestFieldPattern.Crystal && kind <= QuestFieldPattern.Fireflies);

        // A sparse cube map about the entry position approximates the first
        // visible layer. It is not a depth buffer. Each occupied bin retains
        // one original point, with no synthetic anchors in empty space.
        internal static int[] Select(Vector3[] centers, int originals, Vector3 entry) =>
            Collect(centers, originals, entry, out _);

        private static void KeepClosest(int[] slots, float[] depths, int k, int id, float squared)
        {
            if (slots[k] >= 0 && squared >= depths[k]) return;
            slots[k] = id;
            depths[k] = squared;
        }

        // Twice the angular resolution for pointing, with no change to the
        // draw count. Both grids sample the same originals in a single pass.
        internal static int[] Collect(Vector3[] centers, int originals, Vector3 entry, out int[] targets)
        {
            targets = Array.Empty<int>();
            if (centers == null || originals <= 0 || originals > centers.Length ||
                !float.IsFinite(entry.sqrMagnitude)) return Array.Empty<int>();
            var result = new int[Limit];
            Array.Fill(result, -1);
            var nearest = new float[Limit];
            targets = new int[4 * Limit];
            Array.Fill(targets, -1);
            var fine = new float[targets.Length];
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
                int gx = Mathf.Clamp((int)((1 + u) * Width), 0, 2 * Width - 1);
                int gy = Mathf.Clamp((int)((1 + w) * Width), 0, 2 * Width - 1);
                int k = (face * Width + gy / 2) * Width + gx / 2;
                int detail = (face * 2 * Width + gy) * 2 * Width + gx;
                KeepClosest(result, nearest, k, id, squared);
                KeepClosest(targets, fine, detail, id, squared);
            }
            int used = 0;
            for (int i = 0; i < targets.Length; ++i)
                if (targets[i] >= 0) targets[used++] = targets[i];
            Array.Resize(ref targets, used);
            return result;
        }

        internal int FindAnchor(Vector3[] centers, Ray aim, float minRange, float maxRange, float halfAngleDegrees,
            Predicate<Vector3> eligible) =>
            Find(anchors, centers, aim, minRange, maxRange, halfAngleDegrees, eligible);

        // Query the finer grid of original points, excluding proxies and empty bins.
        // The ray can originate anywhere, including after walking away from entry.
        internal static int Find(int[] slots, Vector3[] centers, Ray aim, float minRange, float maxRange,
            float halfAngleDegrees, Predicate<Vector3> eligible = null)
        {
            if (slots == null || centers == null || !(minRange >= 0 && maxRange >= minRange) ||
                !float.IsFinite(maxRange * maxRange) || !(halfAngleDegrees >= 0 && halfAngleDegrees < 90) ||
                !float.IsFinite(aim.origin.sqrMagnitude)) return -1;
            var direction = aim.direction.normalized;
            if (!(direction.sqrMagnitude > .99f)) return -1;
            float sin = Mathf.Sin(halfAngleDegrees * Mathf.Deg2Rad);
            float bestError = sin * sin, bestDistance = float.PositiveInfinity;
            float near = minRange * minRange, far = maxRange * maxRange;
            int best = -1;
            foreach (int slot in slots)
            {
                if ((uint)slot >= centers.Length) continue;
                var offset = centers[slot] - aim.origin;
                float squared = offset.sqrMagnitude;
                if (!(squared > 0 && squared >= near && squared <= far && Vector3.Dot(offset, direction) > 0))
                    continue;
                float error = Vector3.Cross(offset, direction).sqrMagnitude / squared;
                if (error < bestError || (error == bestError && squared < bestDistance))
                {
                    if (eligible != null && !eligible(centers[slot])) continue;
                    best = slot;
                    bestError = error;
                    bestDistance = squared;
                }
            }
            return best;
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

        internal QuestFieldFragments(Shader shader, Vector3[] centers, int originals, Vector3 entry,
            ComputeShader flight = null)
        {
            if (!shader || !shader.isSupported || shader.name != Name) return;
            int[] bins = Collect(centers, originals, entry, out anchors);
            foreach (int i in bins) if (i >= 0) ++Count;
            if (Count == 0) return;
            int[] roots = Roots(bins);
            var points = new Vector3[Count * 8];
            var corners = new Vector3[Count * 8];
            var launches = new Vector4[Count * 8];
            var indices = new int[Count * 36];
            var caps = new int[Count * 12];
            int piece = 0;
            for (int i = 0; i < bins.Length; ++i)
            {
                if (bins[i] < 0) continue;
                int first = piece * 8;
                Vector4 launch = centers[roots[i]];
                // The magnitude remains the stable, nonzero seed. Using the
                // sign for the optional accent keeps a single shared mesh.
                launch.w = FromEmitter(piece, Count) ? -(i + 1) : i + 1;
                for (int v = 0; v < 8; ++v)
                {
                    points[first + v] = centers[bins[i]];
                    corners[first + v] = new Vector3((v & 1) * 2 - 1, (v & 2) - 1, (v >> 2) * 2 - 1);
                    launches[first + v] = launch;
                }
                for (int t = 0; t < 36; ++t) indices[piece * 36 + t] = first + Triangles[t];
                // Trail alpha is zero along the four side walls. Keep both
                // end faces in the same order so each eye can see a different side.
                Array.Copy(indices, piece * 36, caps, piece * 12, 12);
                ++piece;
            }
            bool meshReady = false;
            try
            {
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                emitterMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                emitterMaterial.EnableKeyword(EmitterKeyword);
                mesh = new Mesh { name = "Scan fragments", hideFlags = HideFlags.HideAndDontSave };
                mesh.vertices = points;
                mesh.normals = corners;
                mesh.tangents = launches;
                mesh.subMeshCount = 2;
                mesh.SetTriangles(indices, 0);
                mesh.SetTriangles(caps, 1, false);
                mesh.UploadMeshData(true);
                meshReady = true;
                if (!flight || !SystemInfo.supportsComputeShaders || SystemInfo.graphicsShaderLevel < 45 ||
                    SystemInfo.maxComputeBufferInputsVertex < 1 ||
                    !shader.keywordSpace.FindKeyword(PreparedKeyword).isValid ||
                    !Kernel(flight, BasicKernel, out basic) || !Kernel(flight, EmitterKernel, out emitter)) return;

                // One source point and one launch root per piece. The order
                // matches the vertex indices of both immutable submeshes.
                var pairs = new Vector4[Count * 2];
                for (int i = 0; i < Count; ++i)
                {
                    pairs[i * 2] = points[i * 8];
                    pairs[i * 2 + 1] = launches[i * 8];
                }
                sources = new ComputeBuffer(pairs.Length, 16, ComputeBufferType.Structured);
                sources.SetData(pairs);
                poses = new ComputeBuffer(Count * 5, 16, ComputeBufferType.Structured);
                preparedMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                preparedMaterial.EnableKeyword(PreparedKeyword);
                preparedMaterial.SetBuffer(PosesId, poses);
                motion = flight;
            }
            catch (Exception e) when (meshReady && (e is UnityException || e is NotSupportedException ||
                e is OutOfMemoryException))
            {
                // Buffer allocation can fail even with compute support. The
                // original material, mesh and aim points are still usable.
                ReleaseFlight();
                preparedMaterial = null;
                sources = poses = null;
                Debug.LogWarning("SplatXR using vertex flights. " + e.Message);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private bool CanPrepare => motion && preparedMaterial && sources.IsValid() && poses.IsValid();

        internal bool RequestWarmup()
        {
            if (retired || !CanPrepare) return false;
            if (dormant == null)
            {
                // Use the ordinary capped mesh, compute kernel and prepared material.
                // Keep both scales finite. Zero clock gain and zero bands make every
                // pose hidden, even when the last live draw used a custom emitter.
                dormant = new MaterialPropertyBlock();
                Bind(dormant, 1f, QuestFieldPattern.Fireworks, 1f);
                dormant.SetVector(OriginId, new Vector4(0, 0, 0, 1));
                dormant.SetVector(EyeId, new Vector4(0, 0, 0, 1));
            }
            warmupFrame = Time.frameCount;
            return true;
        }

        internal MaterialPropertyBlock TakeWarmup()
        {
            if (warmupFrame < 0) return null;
            bool pending = warmupFrame == Time.frameCount;
            warmupFrame = -1;
            return pending ? dormant : null;
        }

        internal void Bind(MaterialPropertyBlock properties, float scale, QuestFieldPattern mode, float opacity,
            bool emitter = false)
        {
            properties.SetVector(FlightId, new Vector4(scale, (int)mode, opacity, emitter ? 1f : 0f));
        }

        // Resolve from the submitted block, never from mutable renderer state.
        // Supernova needs a solid cube while charging.
        internal static int Submesh(MaterialPropertyBlock properties)
        {
            var mode = (QuestFieldPattern)(int)properties.GetVector(FlightId).y;
            return mode == QuestFieldPattern.Comets || mode == QuestFieldPattern.Fountain ||
                mode == QuestFieldPattern.Fireworks ? 1 : 0;
        }

        // A later submission must not flip a keyword on another camera's
        // queued draw. Both materials are immutable for the life of this mesh.
        internal Material MaterialFor(MaterialPropertyBlock properties) =>
            properties.GetVector(FlightId).w > 0f ? emitterMaterial : material;

        private static bool Kernel(ComputeShader flight, string name, out int index)
        {
            index = -1;
            if (!flight.HasKernel(name)) return false;
            index = flight.FindKernel(name);
            if (index < 0 || !flight.IsSupported(index)) return false;
            flight.GetKernelThreadGroupSizes(index, out uint x, out uint y, out uint z);
            return x == GroupSize && y == 1 && z == 1;
        }

        // Record constants, computation and draw in the same camera command
        // buffer. Replaying a camera restores its exact beat and emitter even
        // if another view of this scene has overwritten the scratch buffer.
        internal bool PrepareFlight(CommandBuffer commands, MaterialPropertyBlock properties)
        {
            if (!CanPrepare) return false;
            int kernel = properties.GetVector(FlightId).w > 0f ? emitter : basic;
            foreach (int id in FlightParams)
                commands.SetComputeVectorParam(motion, id, properties.GetVector(id));
            commands.SetComputeIntParam(motion, CountId, Count);
            commands.SetComputeBufferParam(motion, kernel, SourcesId, sources);
            commands.SetComputeBufferParam(motion, kernel, PosesId, poses);
            commands.DispatchCompute(motion, kernel, (Count + GroupSize - 1) / GroupSize, 1, 1);
            return true;
        }

        internal void Queue(CommandBuffer commands, MaterialPropertyBlock properties, bool prepared = false) =>
            commands.DrawMesh(mesh, Matrix4x4.identity, prepared ? preparedMaterial : MaterialFor(properties),
                Submesh(properties), 0, properties);

        internal void Draw(RenderParams parameters, MaterialPropertyBlock flight)
        {
            parameters.matProps = flight;
            parameters.material = MaterialFor(flight);
            Graphics.RenderMesh(parameters, mesh, Submesh(flight), Matrix4x4.identity);
        }

        // A library may replace the mesh after LateUpdate but before either
        // camera executes its command buffer. The buffer keeps the submitted
        // geometry alive until detached or recorded again, including both
        // eyes of a portal. Never release the compute buffers mid-draw.
        internal static void TrackDraw(ref QuestFieldFragments held, QuestFieldFragments next)
        {
            if (held == next) return;
            if (next != null) ++next.queued;
            var old = held;
            held = next;
            if (old != null && --old.queued == 0 && old.retired) old.Release();
        }

        public void Dispose()
        {
            if (retired) return;
            retired = true;
            if (queued == 0) Release();
        }

        private void ReleaseFlight()
        {
            QuestSplatRenderer.DestroyOwned(preparedMaterial);
            poses?.Dispose();
            sources?.Dispose();
        }

        private void Release()
        {
            ReleaseFlight();
            QuestSplatRenderer.DestroyOwned(mesh);
            QuestSplatRenderer.DestroyOwned(emitterMaterial);
            QuestSplatRenderer.DestroyOwned(material);
        }
    }
}
