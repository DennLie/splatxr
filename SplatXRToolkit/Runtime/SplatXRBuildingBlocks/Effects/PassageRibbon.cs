using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace SplatXR
{
    /// <summary>
    /// Construct once when the app is ready. Submit once per frame to the
    /// main XR camera, even while the old and new archives are absent.
    /// </summary>
    public sealed class PassageRibbon : IDisposable
    {
        public const int Count = 1536;
        static readonly int ClockId = Shader.PropertyToID("_PassageClock");
        static readonly int AnchorId = Shader.PropertyToID("_PassageAnchor");
        static readonly int HeadId = Shader.PropertyToID("_PassageHead");
        static readonly Vector3 Size = new Vector3(12, 6, 12);
        readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
        Mesh mesh;
        Material material;

        public PassageRibbon(Shader shader)
        {
            if (!shader || !shader.isSupported || shader.name != "Hidden/SplatXR/PassageRibbon") throw new ArgumentException("Passage ribbon shader unavailable.");
            var vertices = new Vector3[Count * 4];
            var triangles = new int[Count * 6];
            for (int i = 0; i < Count; ++i)
            {
                int p = 4 * i, q = 6 * i;
                vertices[p]     = new Vector3(-1, -1, i);
                vertices[p + 1] = new Vector3( 1, -1, i);
                vertices[p + 2] = new Vector3( 1,  1, i);
                vertices[p + 3] = new Vector3(-1,  1, i);
                triangles[q] = triangles[q + 3] = p;
                triangles[q + 1] = p + 1;
                triangles[q + 2] = triangles[q + 4] = p + 2;
                triangles[q + 5] = p + 3;
            }
            try
            {
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                mesh = new Mesh { name = "SplatXR passage", hideFlags = HideFlags.HideAndDontSave };
                mesh.vertices = vertices;
                mesh.SetTriangles(triangles, 0, false);
                mesh.bounds = new Bounds(Vector3.zero, Size);
                mesh.UploadMeshData(true);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public bool Draw(Camera camera, Vector3 anchor, Vector3 liveHead, PassageFrame frame, int layer = 0)
        {
            if (!mesh || !material || !camera || frame.U <= .16f || layer < 0 || layer > 31 ||
                !float.IsFinite(anchor.sqrMagnitude) || !float.IsFinite(liveHead.sqrMagnitude)) return false;
            block.SetVector(ClockId, new Vector4(frame.U, frame.Beat64, frame.Bass, frame.Treble));
            block.SetVector(AnchorId, anchor);
            block.SetVector(HeadId, liveHead);
            var rp = new RenderParams(material)
            {
                camera = camera,
                layer = layer,
                worldBounds = new Bounds(anchor, Size),
                matProps = block,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                lightProbeUsage = LightProbeUsage.Off
            };
            Graphics.RenderMesh(rp, mesh, 0, Matrix4x4.Translate(anchor));
            return true;
        }

        public void Dispose()
        {
            QuestSplatRenderer.DestroyOwned(mesh);
            QuestSplatRenderer.DestroyOwned(material);
            mesh = null;
            material = null;
        }
    }
}
