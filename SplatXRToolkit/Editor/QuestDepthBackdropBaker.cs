using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SplatXR
{
    // Three transparent layers per field of view. Keep the source unmodified
    // so the full renderer can still be used for animation and other viewpoints.
    internal static class QuestDepthBackdropBaker
    {
        private const int Chunk = 131072;

        internal static void Bake(QuestSplatData[] source, string assetPath, float start,
            Vector3 planes, float verticalFov, int resolution, float eyeSeparation,
            Action<string, float> progress, Bounds? effectBox = null, float detailFov = 0f,
            string nearContentId = null, string effectContentId = null)
        {
            if (source == null || source.Length == 0) throw new ArgumentException("Expected a non-empty source.");
            if (effectBox.HasValue && !QuestDepthBackdropWindow.ValidBox(effectBox.Value))
                throw new ArgumentOutOfRangeException(nameof(effectBox));
            if (!QuestDepthBackdropWindow.ValidSettings(start, planes, verticalFov, resolution, eyeSeparation))
                throw new ArgumentOutOfRangeException(nameof(planes));
            if (!QuestDepthBackdropWindow.ValidDetailFov(detailFov, verticalFov))
                throw new ArgumentOutOfRangeException(nameof(detailFov), "Use 0 to disable the inner view or choose 25° ≤ inner FOV < outer FOV.");
            if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith("Assets/", StringComparison.Ordinal) ||
                !assetPath.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) || assetPath.Contains('\\') ||
                assetPath.Contains("//") || assetPath.Contains("/./") || assetPath.Contains("/../") ||
                !AssetDatabase.IsValidFolder(assetPath.Substring(0, assetPath.LastIndexOf('/'))))
                throw new ArgumentException("Choose a new asset in an existing Assets folder.", nameof(assetPath));
            if (QualitySettings.activeColorSpace != ColorSpace.Linear || !SystemInfo.supports2DArrayTextures ||
                SystemInfo.supportedRenderTargetCount < 2 ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) ||
                !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
                throw new NotSupportedException("Baking requires Linear color, texture arrays, two half-float targets and float readback.");
            var bakeShader = Shader.Find("Hidden/SplatXR/BakeDepthBackdrop");
            var shader = Shader.Find("SplatXR/QuestDepthBackdrop");
            if (!bakeShader || !shader || !bakeShader.isSupported || !shader.isSupported ||
                ShaderUtil.ShaderHasError(bakeShader) || ShaderUtil.ShaderHasError(shader))
                throw new NotSupportedException("Check the depth backdrop shaders in the current graphics API.");
            bool dual = detailFov > 0;
            if (dual && (shader.FindPropertyIndex("_DetailProjection") < 0 ||
                !shader.keywordSpace.FindKeyword("SPLATXR_DETAIL_VIEW").isValid))
                throw new NotSupportedException("The current backdrop shader does not support a second field of view.");

            void RequireFreePath()
            {
                if (File.Exists(assetPath) || File.Exists(assetPath + ".meta") || Directory.Exists(assetPath) ||
                    AssetDatabase.LoadMainAssetAtPath(assetPath) != null)
                    throw new IOException("Backdrop output already exists. Choose a new name.");
            }

            RequireFreePath();
            progress?.Invoke("Ordering static background", 0);
            long[] sorted = Order(source, start, effectBox, out int count);
            if (count == 0) throw new InvalidDataException("No splats reach the start depth.");
            float depthScale = Mathf.Min(2f, start);
            float focal = .5f / Mathf.Tan(verticalFov * (Mathf.Deg2Rad * .5f));
            Texture2DArray layers = null, depth = null;
            Material material = null;
            QuestDepthBackdropAsset asset = null;
            bool saved = false;
            try
            {
                layers = new Texture2DArray(resolution, resolution, dual ? 12 : 6, TextureFormat.RGBA32, false, false)
                { name = "Stereo layers", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                depth = new Texture2DArray(resolution, resolution, dual ? 4 : 2, TextureFormat.RGBA32, false, true)
                { name = "Inverse depths", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                Render(bakeShader, source, sorted, count, layers, depth, depthScale, planes,
                    verticalFov, detailFov, eyeSeparation, progress);
                progress?.Invoke("Saving depth backdrop", .99f);
                layers.Apply(false, true);
                depth.Apply(false, true);
                material = new Material(shader) { name = "Stereo backdrop", enableInstancing = true };
                material.SetTexture("_Layers", layers);
                material.SetTexture("_InverseZ", depth);
                material.SetVector("_Focal", new Vector4(focal, focal, 0, 0));
                if (dual)
                {
                    float focalDetail = .5f / Mathf.Tan(detailFov * (Mathf.Deg2Rad * .5f));
                    material.SetVector("_DetailProjection", new Vector4(focalDetail, focalDetail, start, 0));
                    material.EnableKeyword("SPLATXR_DETAIL_VIEW");
                }
                material.SetVector("_Planes", new Vector4(planes.z, planes.y, planes.x, eyeSeparation));
                material.SetFloat("_DepthScale", depthScale);
                asset = ScriptableObject.CreateInstance<QuestDepthBackdropAsset>();
                asset.Initialize(material, source.Length, count, start, verticalFov, resolution,
                    nearContentId, effectContentId);
                RequireFreePath();
                AssetDatabase.CreateAsset(asset, assetPath);
                if (AssetDatabase.GetAssetPath(asset) != assetPath) throw new IOException("Could not create backdrop asset.");
                AssetDatabase.AddObjectToAsset(layers, asset);
                AssetDatabase.AddObjectToAsset(depth, asset);
                AssetDatabase.AddObjectToAsset(material, asset);
                if (!AssetDatabase.Contains(layers) || !AssetDatabase.Contains(depth) || !AssetDatabase.Contains(material))
                    throw new IOException("Could not attach the stereo textures and material.");
                EditorUtility.SetDirty(asset);
                AssetDatabase.SaveAssetIfDirty(asset);
                saved = true;
            }
            finally
            {
                if (!saved)
                {
                    if (asset != null && AssetDatabase.GetAssetPath(asset) == assetPath)
                        AssetDatabase.DeleteAsset(assetPath);
                    DestroyTemporary(asset);
                    DestroyTemporary(material);
                    DestroyTemporary(layers);
                    DestroyTemporary(depth);
                }
            }
        }

        private static void DestroyTemporary(Object value)
        {
            if (value && !EditorUtility.IsPersistent(value)) Object.DestroyImmediate(value);
        }

        private static long[] Order(QuestSplatData[] source, float start, Bounds? effectBox, out int count)
        {
            count = 0;
            for (int i = 0; i < source.Length; i++)
                if (QuestDepthBackdropWindow.IsStatic(source[i].CenterOpacity, start, effectBox)) ++count;
            var order = new long[count];
            int next = 0;
            for (int i = 0; i < source.Length; i++)
            {
                float z = source[i].CenterOpacity.z;
                if (!QuestDepthBackdropWindow.IsStatic(source[i].CenterOpacity, start, effectBox)) continue;
                // Positive Z has monotonic float bits. Order back-to-front, with the
                // source index as a deterministic tie breaker shared by both eyes.
                long key = int.MaxValue - BitConverter.SingleToInt32Bits(z);
                order[next++] = (key << 32) | (uint)i;
            }
            Array.Sort(order);
            return order;
        }

        private static float Boundary(float a, float b) => 2f * a / (1f + a / b);

        private static void Render(Shader shader, QuestSplatData[] source, long[] order, int count,
            Texture2DArray layers, Texture2DArray depths, float depthScale, Vector3 planes, float fov,
            float detailFov, float separation, Action<string, float> progress)
        {
            int side = layers.width, capacity = Math.Min(Chunk, count);
            int[] ends = { 0, 0, count };
            // Midpoints in reciprocal depth minimize parallax error between planes.
            float outer = Boundary(planes.y, planes.z);
            float inner = Boundary(planes.x, planes.y);
            while (ends[0] < count && source[(int)order[ends[0]]].CenterOpacity.z >= outer) ++ends[0];
            ends[1] = ends[0];
            while (ends[1] < count && source[(int)order[ends[1]]].CenterOpacity.z >= inner) ++ends[1];

            var packed = new QuestPackedSplatData[capacity];
            int[] indices = new int[capacity];
            for (int i = 0; i < capacity; ++i) indices[i] = i;
            var previous = RenderTexture.active;
            RenderTexture color = null, depth = null;
            Texture2D read = null;
            Material bake = null;
            try
            {
                using var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, QuestPackedSplatData.Stride);
                using var identity = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, sizeof(int));
                using var commands = new CommandBuffer { name = "Bake stereo depth backdrop" };
                identity.SetData(indices);
                color = RenderTexture.GetTemporary(side, side, 16, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                depth = RenderTexture.GetTemporary(side, side, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                var targets = new RenderTargetIdentifier[] { color, depth };
                read = new Texture2D(side, side, TextureFormat.RGBAFloat, false, true);
                bake = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                bake.SetMatrix("_SplatLocalToWorld", Matrix4x4.identity);
                bake.SetVector("_BakeScreen", new Vector4(side, side, 0, 0));
                bake.SetBuffer("_SplatOrder", identity);
                bake.SetBuffer("_SplatData", buffer);
                bake.SetInteger("_SplatBatchSize", capacity);
                bake.SetFloat("_DepthScale", depthScale);
                bake.SetVector("_ColorTint", Vector4.one);
                foreach (string key in new[] { "_ScaleFactor", "_Transparency", "_Brightness", "_Contrast", "_Saturation" })
                    bake.SetFloat(key, 1f);
                var pixels = new Color32[side * side];
                var codes = new Color32[pixels.Length];
                // Outer L/R first, then optional inner L/R. Reuse the sorted ranges,
                // render targets, GPU buffers and readback storage for all four passes.
                for (int slice = 0; slice < depths.depth; ++slice)
                {
                    int eye = slice % 2;
                    bool detail = slice >= 2;
                    if (eye == 0)
                    {
                        var lens = Matrix4x4.Perspective(detail ? detailFov : fov, 1, .001f, 1000000);
                        bake.SetMatrix("_BakeLens", lens);
                        bake.SetMatrix("_BakeProjection", GL.GetGPUProjectionMatrix(lens, true));
                    }
                    float x = (eye == 0 ? -.5f : .5f) * separation;
                    var view = Matrix4x4.Scale(new Vector3(1, 1, -1)) * Matrix4x4.Translate(new Vector3(-x, 0, 0));
                    bake.SetMatrix("_BakeView", view);
                    Array.Clear(codes, 0, codes.Length);
                    bool visible = false;
                    int first = 0;
                    for (int band = 0; band < 3; ++band)
                    {
                        int end = ends[band];
                        commands.Clear();
                        commands.SetRenderTarget(targets, color);
                        commands.ClearRenderTarget(false, true, Color.clear);
                        Graphics.ExecuteCommandBuffer(commands);
                        for (int offset = first; offset < end; offset += capacity)
                        {
                            progress?.Invoke(detail ? "Rendering inner detail" : "Rendering stereo background",
                                .08f + .88f * (slice + (float)offset / count) / depths.depth);
                            int n = Math.Min(capacity, end - offset);
                            for (int i = 0; i < n; ++i)
                                packed[i] = new QuestPackedSplatData(source[(int)order[offset + i]]);
                            buffer.SetData(packed, 0, 0, n);
                            bake.SetInteger("_SplatOrderCount", n);
                            commands.Clear();
                            commands.SetRenderTarget(targets, color);
                            commands.DrawProcedural(Matrix4x4.identity, bake, 0, MeshTopology.Triangles, 6 * n);
                            Graphics.ExecuteCommandBuffer(commands);
                        }
                        visible |= ReadLayer(color, depth, read, pixels, codes, band);
                        layers.SetPixels32(pixels, (detail ? 6 : 0) + 2 * band + eye);
                        first = end;
                    }
                    if (!visible)
                        throw new InvalidDataException(detail
                            ? "The inner view has an empty eye. Widen the inner FOV, adjust the camera or disable the detail view."
                            : "The selected view has an empty eye. Check the orientation and start depth.");
                    depths.SetPixels32(codes, slice);
                }
            }
            finally
            {
                RenderTexture.active = previous;
                if (color) RenderTexture.ReleaseTemporary(color);
                if (depth) RenderTexture.ReleaseTemporary(depth);
                DestroyTemporary(read);
                DestroyTemporary(bake);
            }
        }

        private static byte Byte(float value) => (byte)Mathf.RoundToInt(255f * Mathf.Clamp01(value));

        private static bool ReadLayer(RenderTexture color, RenderTexture depth, Texture2D read,
            Color32[] pixels, Color32[] codes, int band)
        {
            var rect = new Rect(0, 0, read.width, read.height);
            RenderTexture.active = color;
            read.ReadPixels(rect, 0, 0, false);
            var data = read.GetRawTextureData<Color>();
            bool visible = false;
            for (int i = 0; i < pixels.Length; ++i)
            {
                Color c = data[i];
                byte alpha = Byte(c.a);
                visible |= alpha != 0;
                // The GPU already premultiplied and composited in linear light.
                pixels[i] = new Color32(Byte(Mathf.LinearToGammaSpace(c.r)), Byte(Mathf.LinearToGammaSpace(c.g)),
                    Byte(Mathf.LinearToGammaSpace(c.b)), alpha);
            }
            RenderTexture.active = depth;
            read.ReadPixels(rect, 0, 0, false);
            data = read.GetRawTextureData<Color>();
            for (int i = 0; i < codes.Length; ++i)
            {
                Color z = data[i];
                // Zero keeps the nominal layer depth when coverage is too low.
                byte code = z.a >= 15f / 255f ? (byte)Math.Max(1, (int)Byte(z.r / z.a)) : (byte)0;
                Color32 p = codes[i];
                if (band == 0) p.r = code;
                else if (band == 1) p.g = code;
                else p.b = code;
                p.a = 255;
                codes[i] = p;
            }
            return visible;
        }
    }
}
