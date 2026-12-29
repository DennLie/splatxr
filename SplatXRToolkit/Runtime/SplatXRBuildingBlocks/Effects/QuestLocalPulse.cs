using UnityEngine;

namespace SplatXR
{
    /// <summary>
    /// A local pulse or twist of the packed base scan. Center and
    /// radius are in the renderer's local coordinates after the material scale.
    /// Keep armed with strength zero between beats. Assign default when done.
    /// </summary>
    public readonly struct QuestLocalPulse
    {
        internal readonly Vector4 Sphere;
        internal readonly float Gain;
        internal readonly Vector4 Tint;
        public bool Armed => Sphere.w > 0f;

        /// <summary>True for an armed turn instead of radial expansion.</summary>
        public bool IsTwist { get; }

        /// <summary>
        /// Turn around the line from this center to the shared ordering eye.
        /// Like the radial pulse, strength is signed and clamped to [-1,1].
        /// Requires uniform scale and a fully covered local sphere.
        /// </summary>
        public static QuestLocalPulse Twist(Vector3 localCenter, float radius, float strength) =>
            new QuestLocalPulse(localCenter, radius, strength, true);

        // A rotation must preserve distances in the coordinate system of
        // the published sort. A reflection and a common scale are fine.
        internal static bool Uniform(in Matrix4x4 matrix)
        {
            Vector3 x = matrix.GetColumn(0), y = matrix.GetColumn(1), z = matrix.GetColumn(2);
            float norm = x.sqrMagnitude;
            float tolerance = 1e-5f * norm;
            return norm > 1e-12f && float.IsFinite(norm) &&
                Mathf.Abs(y.sqrMagnitude - norm) <= tolerance &&
                Mathf.Abs(z.sqrMagnitude - norm) <= tolerance &&
                Mathf.Abs(Vector3.Dot(x, y)) <= tolerance &&
                Mathf.Abs(Vector3.Dot(x, z)) <= tolerance &&
                Mathf.Abs(Vector3.Dot(y, z)) <= tolerance;
        }

        // The sort matrix maps unscaled records, while the effect uses
        // positions after the current material scale. Do not query either
        // eye here. Both eyes need the same rotation, even on a delayed list.
        internal bool TryTwistAxis(in Matrix4x4 order, Vector3 eye, float materialScale, out Vector3 axis)
        {
            axis = default;
            if (!IsTwist || !float.IsFinite(materialScale) || Mathf.Abs(materialScale) < 1e-6f ||
                !Uniform(order)) return false;
            Vector3 x = order.GetColumn(0), y = order.GetColumn(1), z = order.GetColumn(2);
            Vector3 relative = eye - (Vector3)order.GetColumn(3);
            var unrotated = new Vector3(Vector3.Dot(relative, x),
                Vector3.Dot(relative, y), Vector3.Dot(relative, z));
            var delta = unrotated * (materialScale / x.sqrMagnitude) - (Vector3)Sphere;
            float length = delta.sqrMagnitude;
            if (!(length > 1e-10f) || !float.IsFinite(length)) return false;
            axis = delta / Mathf.Sqrt(length);
            return true;
        }

        // Culling uses one list for the stereo union. If one eye contains
        // every affected center at rest, expanding the live frustum cannot
        // add a missing pulse center from the selected level. Test in source
        // coordinates so the check also works for an older published matrix.
        internal bool Inside(in Matrix4x4 clip, in Matrix4x4 fromRecords, float materialScale,
            bool keep, Plane[] planes) =>
            Coverage(clip, fromRecords, materialScale, keep, planes) > 0f;

        internal float Coverage(in Matrix4x4 clip, in Matrix4x4 fromRecords, float materialScale,
            bool keep, Plane[] planes)
        {
            if (!Armed || !float.IsFinite(materialScale) || Mathf.Abs(materialScale) < 1e-6f)
                return 0f;

            // The shader applies the current material scale before displacement.
            // fromRecords already includes the scale used to build this list.
            Vector3 center = ((Vector3)Sphere) / materialScale;
            float radius = 1f / (Mathf.Sqrt(Sphere.w) * Mathf.Abs(materialScale));
            if (!float.IsFinite(center.sqrMagnitude) || !float.IsFinite(radius) || !(radius > 0f))
                return 0f;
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
            float weight = 1f;
            for (int i = 0; i < 6; ++i)
            {
                ref readonly Plane p = ref planes[i];
                Vector3 n = p.normal;
                // Support of the transformed sphere along this plane normal.
                // Remains conservative with shear, reflection and nonuniform scale.
                var local = new Vector3(Vector3.Dot(n, x), Vector3.Dot(n, y), Vector3.Dot(n, z));
                float d = Vector3.Dot(local, center) + Vector3.Dot(n, translation) + p.distance;
                float support = radius * local.magnitude;
                if (!(n.sqrMagnitude > .5f) || !(d > support + margin)) return 0f;
                // Fade the last quarter radius before the coverage limit.
                if (IsTwist && support > 0f)
                    weight = Mathf.Min(weight, 4f * ((d - margin) / support - 1f));
            }
            weight = Mathf.Clamp01(weight);
            return weight * weight * (3f - 2f * weight);
        }

        private QuestLocalPulse(in QuestLocalPulse source, float multiplier)
        {
            Sphere = source.Sphere;
            Gain = source.Gain * multiplier;
            Tint = new Vector4(source.Tint.x, source.Tint.y, source.Tint.z, source.Tint.w * multiplier);
            IsTwist = false;
        }

        // Unlike the direct pulse API the mixer owns both hands. Reduce the
        // pair symmetrically before submission, keeping the relative gains.
        internal static bool MixPair(ref QuestLocalPulse a, ref QuestLocalPulse b, float mix)
        {
            if (a.IsTwist || b.IsTwist || !(mix >= 0f && mix <= 1f)) return false;
            if (mix == 0f) { a = b = default; return true; }
            if (a.Gain != 0f && b.Gain != 0f)
            {
                float x = Mathf.Abs(a.Gain), y = Mathf.Abs(b.Gain);
                float travel = x / Mathf.Sqrt(a.Sphere.w) + y / Mathf.Sqrt(b.Sphere.w);
                mix /= Mathf.Max(1f, Mathf.Max(5f * (x + y), 10f * travel));
            }
            a = new QuestLocalPulse(a, mix);
            b = new QuestLocalPulse(b, mix);
            return TryPair(ref a, ref b);
        }

        // Both deformations use the original center and share the existing
        // sort and culling envelope. Bound stretch and travel independently.
        // Never reduce the first hit when a second target appears.
        internal static bool TryPair(ref QuestLocalPulse a, ref QuestLocalPulse b, bool drawAccents = true)
        {
            if (a.IsTwist || b.IsTwist) return false;
            if (a.Gain == 0f)
            {
                a = b.Gain != 0f ? b : default;
                b = default;
                return true;
            }
            if (b.Gain == 0f)
            {
                b = default;
                return true;
            }
            // A colored counter-hit remains visible only if the shader
            // can render both accents. Keep legacy cancellation otherwise.
            if ((!drawAccents || (a.Tint.w == 0f && b.Tint.w == 0f)) &&
                a.Sphere.Equals(b.Sphere) && a.Gain == -b.Gain)
            {
                a = b = default;
                return true;
            }
            float x = Mathf.Abs(a.Gain), y = Mathf.Abs(b.Gain);
            return x + y <= .200001f &&
                x / Mathf.Sqrt(a.Sphere.w) + y / Mathf.Sqrt(b.Sphere.w) <= .100001f;
        }

        // Compare both supports in scan-local space, before the same
        // material scale and model transform are applied to each one.
        internal bool Contains(in QuestLocalPulse hit)
        {
            if (!Armed || !hit.Armed || IsTwist || hit.IsTwist) return false;
            float room = 1f / Mathf.Sqrt(Sphere.w) - 1f / Mathf.Sqrt(hit.Sphere.w);
            Vector3 offset = (Vector3)Sphere - (Vector3)hit.Sphere;
            return room >= 0f && offset.sqrMagnitude <= room * room;
        }

        public QuestLocalPulse(Vector3 localCenter, float radius, float strength)
            : this(localCenter, radius, strength, false) { }

        /// <summary>
        /// Add a local color accent to a radial hit. Linear RGB selects the hue.
        /// Color gain scales the clamped absolute hit strength. The resulting
        /// mix saturates at one without increasing the displacement.
        /// Both color and motion use the same undeformed support.
        /// </summary>
        public QuestLocalPulse(Vector3 localCenter, float radius, float strength, Vector3 linearRgb, float colorGain)
            : this(localCenter, radius, strength, false)
        {
            if (Gain != 0f && float.IsFinite(colorGain) && colorGain > 0f)
                Tint = QuestSplatColor.Global(linearRgb, colorGain * Mathf.Clamp01(Mathf.Abs(strength))).Tint;
        }

        private QuestLocalPulse(Vector3 localCenter, float radius, float strength, bool twist)
        {
            this = default;
            if (!float.IsFinite(localCenter.sqrMagnitude) || !float.IsFinite(strength) ||
                !float.IsFinite(radius) || radius < .01f || radius > 100f) return;
            IsTwist = twist;
            Sphere = new Vector4(localCenter.x, localCenter.y, localCenter.z, 1f / (radius * radius));
            Gain = Mathf.Clamp(strength, -1, 1) * Mathf.Min(.2f, .1f / radius);
        }
    }
}
