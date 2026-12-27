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

        // Culling uses one list for the stereo union. If one eye contains
        // every affected center at rest, expanding the live frustum cannot
        // add a missing pulse center from the selected level. Test in source
        // coordinates so the check also works for an older published matrix.
        internal bool Inside(in Matrix4x4 clip, in Matrix4x4 fromRecords, float materialScale,
            bool keep, Plane[] planes)
        {
            if (!Armed || !float.IsFinite(materialScale) || Mathf.Abs(materialScale) < 1e-6f)
                return false;

            // The shader applies the current material scale before displacement.
            // fromRecords already includes the scale used to build this list.
            Vector3 center = ((Vector3)Sphere) / materialScale;
            float radius = 1f / (Mathf.Sqrt(Sphere.w) * Mathf.Abs(materialScale));
            if (!float.IsFinite(center.sqrMagnitude) || !float.IsFinite(radius) || !(radius > 0f))
                return false;
            // Enter inside the visible frame. Allow 10% while staying inside.
            // Live selection has at least 15% plus its independent mask padding.
            const float edge = 1.1f;
            GeometryUtility.CalculateFrustumPlanes(keep ?
                QuestTurn.Expand(clip, new Vector4(-edge, edge, -edge, edge)) : clip, planes);
            Vector3 x = fromRecords.GetColumn(0), y = fromRecords.GetColumn(1);
            Vector3 z = fromRecords.GetColumn(2), translation = fromRecords.GetColumn(3);
            float margin = .0001f * (1f + translation.magnitude +
                x.magnitude * Mathf.Abs(center.x) + y.magnitude * Mathf.Abs(center.y) +
                z.magnitude * Mathf.Abs(center.z));
            for (int i = 0; i < 6; ++i)
            {
                ref readonly Plane p = ref planes[i];
                Vector3 n = p.normal;
                // Support of the transformed sphere along this plane normal.
                // Remains conservative with shear, reflection and nonuniform scale.
                var local = new Vector3(Vector3.Dot(n, x), Vector3.Dot(n, y), Vector3.Dot(n, z));
                float d = Vector3.Dot(local, center) + Vector3.Dot(n, translation) + p.distance;
                if (!(n.sqrMagnitude > .5f) || !(d > radius * local.magnitude + margin))
                    return false;
            }
            return true;
        }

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
