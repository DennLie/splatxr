using System;
using UnityEngine;

namespace SplatXR
{
    // The baker owns the material and both texture arrays. Multiple cameras
    // can share this asset without modifying any of its material properties.
    public sealed class QuestDepthBackdropAsset : ScriptableObject
    {
        [SerializeField] private Material material;
        [SerializeField] private int sourceCount, farCount, resolution;
        [SerializeField] private float startDistance, verticalFov;
        [SerializeField, HideInInspector] private string nearContentId, effectContentId;

        public Material Material => material;
        public int SourceCount => sourceCount;
        public int FarCount => farCount;
        public float StartDistance => startDistance;
        public float VerticalFov => verticalFov;
        public int Resolution => resolution;
        // IDs can be empty in older assets or if no such package was exported.
        public string NearContentId => nearContentId;
        public string EffectContentId => effectContentId;

        internal void Initialize(Material material, int sourceCount, int farCount, float start,
            float verticalFov, int resolution, string nearContentId = null, string effectContentId = null)
        {
            if (material == null) throw new ArgumentNullException(nameof(material));
            if (sourceCount <= 0) throw new ArgumentOutOfRangeException(nameof(sourceCount));
            if (farCount < 0 || farCount > sourceCount) throw new ArgumentOutOfRangeException(nameof(farCount));
            if (!float.IsFinite(start) || start < 0) throw new ArgumentOutOfRangeException(nameof(start));
            if (!(verticalFov > 0 && verticalFov < 180)) throw new ArgumentOutOfRangeException(nameof(verticalFov));
            if (resolution <= 0) throw new ArgumentOutOfRangeException(nameof(resolution));
            this.material = material;
            this.sourceCount = sourceCount;
            this.farCount = farCount;
            startDistance = start;
            this.verticalFov = verticalFov;
            this.resolution = resolution;
            this.nearContentId = nearContentId;
            this.effectContentId = effectContentId;
        }
    }
}
