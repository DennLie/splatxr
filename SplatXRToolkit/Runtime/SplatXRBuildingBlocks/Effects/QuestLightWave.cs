using UnityEngine;

namespace SplatXR
{
    /// <summary>
    /// One frame of light on a packed scan. All dimensions use the scan's
    /// local units after material scale, before any animated displacement.
    /// Linear RGB and strength are normalized. Default leaves the image alone.
    /// </summary>
    public readonly struct QuestLightWave
    {
        internal readonly Vector4 Center;
        internal readonly Vector4 Shape;
        internal readonly Vector4 Tint;
        public bool Active => Tint.w > 0f;

        /// <summary>A spherical front around a hit. The center lights up at radius zero.</summary>
        public static QuestLightWave Shell(Vector3 origin, float radius, float halfWidth,
            Vector3 linearRgb, float strength) =>
            ValidExtent(halfWidth) ? new QuestLightWave(origin, radius, halfWidth, default, linearRgb, strength) : default;

        /// <summary>A local XZ ring, fading to zero at origin.y +/- halfHeight.</summary>
        public static QuestLightWave Ring(Vector3 origin, float radius, float halfWidth, float halfHeight,
            Vector3 linearRgb, float strength)
        {
            if (!ValidExtent(halfWidth) || !ValidExtent(halfHeight)) return default;
            return new QuestLightWave(origin, radius, halfWidth, new Vector3(0, 1f / halfHeight, 0),
                linearRgb, strength);
        }

        /// <summary>A planar band centered on the plane through point with the specified normal.</summary>
        public static QuestLightWave Band(Vector3 point, Vector3 normal, float halfWidth,
            Vector3 linearRgb, float strength)
        {
            float square = normal.sqrMagnitude;
            if (!(square > 1e-10f) || !float.IsFinite(square) || !ValidExtent(halfWidth)) return default;
            return new QuestLightWave(point, 0, -halfWidth, normal / Mathf.Sqrt(square), linearRgb, strength);
        }

        private static bool ValidExtent(float extent) =>
            extent >= .001f && extent <= 10000f;

        private QuestLightWave(Vector3 origin, float radius, float width, Vector3 axis,
            Vector3 rgb, float strength)
        {
            this = default;
            if (!float.IsFinite(origin.sqrMagnitude) || !float.IsFinite(radius) || radius < 0 ||
                !float.IsFinite(rgb.sqrMagnitude) || !float.IsFinite(strength) || strength <= 0f)
                return;
            Vector3 color = new Vector3(Mathf.Clamp01(rgb.x), Mathf.Clamp01(rgb.y), Mathf.Clamp01(rgb.z));
            if (color.sqrMagnitude == 0f) return;
            Center = new Vector4(origin.x, origin.y, origin.z, radius);
            // Negative inverse width denotes a plane. A ring carries the
            // vertical falloff in axis.y, a spherical shell has no axis.
            Shape = new Vector4(axis.x, axis.y, axis.z, 1f / width);
            Tint = new Vector4(color.x, color.y, color.z, Mathf.Clamp01(strength));
        }
    }
}
