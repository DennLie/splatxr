using UnityEngine;

namespace SplatXR
{
    /// <summary>
    /// A compact expansion or contraction of the packed base scan. Center and
    /// radius are in the renderer's local coordinates after the material scale.
    /// Keep armed with strength zero between beats. Assign default when done.
    /// </summary>
    public readonly struct QuestLocalPulse
    {
        internal readonly Vector4 Sphere;
        internal readonly float Gain;
        public bool Armed => Sphere.w > 0f;

        public QuestLocalPulse(Vector3 localCenter, float radius, float strength)
        {
            this = default;
            if (!float.IsFinite(localCenter.sqrMagnitude) || !float.IsFinite(strength) ||
                !float.IsFinite(radius) || radius < .01f || radius > 100f) return;
            Sphere = new Vector4(localCenter.x, localCenter.y, localCenter.z, 1f / (radius * radius));
            Gain = Mathf.Clamp(strength, -1, 1) * Mathf.Min(.2f, .1f / radius);
        }
    }
}
