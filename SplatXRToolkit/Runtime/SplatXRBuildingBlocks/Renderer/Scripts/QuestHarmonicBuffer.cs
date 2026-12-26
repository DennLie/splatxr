using System;
using UnityEngine;

namespace SplatXR
{
    // One instance per optional companion. Retire CPU blocks after the
    // last bounded upload, before the next scene can start loading.
    internal sealed class QuestHarmonicBuffer : IDisposable
    {
        internal const string Keyword = "SPLATXR_DIRECTIONAL";
        private static readonly int Rays = Shader.PropertyToID("_SplatRayData");
        private static readonly int Offset = Shader.PropertyToID("_SplatRayOffset");
        private static readonly int Basis = Shader.PropertyToID("_SplatRayBasis");
        private GraphicsBuffer gpu;
        private QuestSplatHarmonics source;
        private int uploaded;
        private readonly Matrix4x4 toSource;
        internal string Warning { get; private set; }
        internal bool Ready => source == null && gpu != null;

        internal QuestHarmonicBuffer(QuestSplatHarmonics colors, bool paged)
        {
            // The multi-page variant declares three data slots, including
            // an unused slot on two-page devices. The sorted IDs need one.
            if (SystemInfo.maxComputeBufferInputsVertex < (paged ? 5 : 3) ||
                16L * colors.Blocks.Length > SystemInfo.maxGraphicsBufferSize)
            {
                Warning = "This device cannot bind the additional directional color buffer.";
                return;
            }
            source = colors;
            var basis = Matrix4x4.identity;
            for (int i = 0; i < 9; ++i) basis[i / 3, i % 3] = colors.Basis[i];
            toSource = basis;
        }

        internal bool Advance(MaterialPropertyBlock properties, double start, float budgetMs)
        {
            if (source == null) return true;
            try
            {
                var data = source.Blocks;
                gpu ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, data.Length, 16);
                while (uploaded < data.Length)
                {
                    int n = Math.Min(16384, data.Length - uploaded);
                    gpu.SetData(data, uploaded, uploaded, n);
                    uploaded += n;
                    if (uploaded < data.Length && (Time.realtimeSinceStartupAsDouble - start) * 1000 >= budgetMs)
                        return false;
                }
                properties.SetInteger(Offset, source.PaletteStart);
                properties.SetBuffer(Rays, gpu);
                source = null;
            }
            catch (Exception error) when (error is InvalidOperationException || error is ArgumentException ||
                error is UnityException || error is OutOfMemoryException)
            {
                Dispose();
                Warning = "Using static colors. " + error.Message;
            }
            return true;
        }

        internal bool SetBasis(MaterialPropertyBlock properties, Matrix4x4 worldToLocal, float scale)
        {
            if (!Ready || !float.IsFinite(scale) || scale == 0) return false;
            // Undo object motion and non-uniform transforms. Only the sign of
            // the uniform material scale matters after direction normalization.
            Matrix4x4 basis = toSource * worldToLocal;
            float determinant = basis.determinant;
            if (!float.IsFinite(determinant) || determinant == 0) return false;
            if (scale < 0)
                for (int i = 0; i < 3; ++i)
                    for (int j = 0; j < 3; ++j) basis[i, j] = -basis[i, j];
            properties.SetMatrix(Basis, basis);
            return true;
        }

        public void Dispose()
        {
            gpu?.Dispose();
            gpu = null;
            source = null;
        }
    }
}
