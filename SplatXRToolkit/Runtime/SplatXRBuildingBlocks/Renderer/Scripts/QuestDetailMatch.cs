using UnityEngine;

namespace SplatXR
{
    // Match the actual projection of each eye in the coordinate system of
    // the packed records. A head direction alone does not bound an asymmetric
    // frustum. The four corner directions must fit the prepared view.
    internal static class QuestDetailMatch
    {
        private readonly struct Eye
        {
            public readonly Vector3 Origin, Right, Up, Forward;
            private readonly float left, right, bottom, top;
            private readonly float depthSlope, depthOffset;

            private Eye(Vector3 origin, Vector3 x, Vector3 y, Vector3 z, float l, float r, float b, float t,
                float slope, float offset)
            {
                Origin = origin;
                Right = x;
                Up = y;
                Forward = z;
                left = l;
                right = r;
                bottom = b;
                top = t;
                depthSlope = slope;
                depthOffset = offset;
            }

            // In a conventional perspective matrix W is distance along the
            // forward axis. Solve x/w and y/w for the four limiting rays.
            public static bool TryGet(in Matrix4x4 m, float scale, out Eye result)
            {
                result = default;
                Vector3 z = (Vector3)m.GetRow(3) / scale;
                if (!(Mathf.Abs(z.sqrMagnitude - 1f) <= .0001f)) return false;
                Vector3 x = (Vector3)m.GetRow(0) / scale;
                Vector3 y = (Vector3)m.GetRow(1) / scale;
                float px = Vector3.Dot(z, x), py = Vector3.Dot(z, y);
                x -= z * px;
                y -= z * py;
                float fx = x.magnitude, fy = y.magnitude;
                if (!(fx > .01f && fx < 100f && fy > .01f && fy < 100f)) return false;
                x /= fx;
                y /= fy;
                if (!(Mathf.Abs(Vector3.Dot(x, y)) <= .0001f &&
                    Vector3.Dot(Vector3.Cross(x, y), z) >= .9999f)) return false;
                Vector3 depth = (Vector3)m.GetRow(2) / scale;
                if (!(Vector3.Cross(depth, z).sqrMagnitude <= 1e-8f && depth.sqrMagnitude > 0)) return false;
                float dz = -m.m33 / scale;
                Vector3 origin = x * ((-m.m03 / scale - px * dz) / fx) +
                    y * ((-m.m13 / scale - py * dz) / fy) + z * dz;
                // CPU camera matrices use clip depth [-W,+W]. The actual
                // eye projection may override the camera's clip properties.
                float slope = Vector3.Dot(depth, z) / z.sqrMagnitude;
                float offset = m.m23 / scale + slope * dz;
                if (!(slope > 1f && offset < 0f)) return false;
                result = new Eye(origin, x, y, z, (-1f - px) / fx, (1f - px) / fx,
                    (-1f - py) / fy, (1f - py) / fy, slope, offset);
                return true;
            }

            public bool Within(QuestDetailView view, out float turn)
            {
                turn = 0f;
                // Compare at the prepared endpoints. Dividing by slope - 1
                // is ill-conditioned for distant far planes.
                if (!((depthSlope + 1f) * view.Near + depthOffset <= .0001f * view.Near &&
                    (depthSlope - 1f) * view.Far + depthOffset >= -.000001f * view.Far)) return false;
                Quaternion inverse = Quaternion.Inverse(view.Rotation);
                Vector3 f = inverse * Forward, u = inverse * Up, x = inverse * Right;
                float cosine = Mathf.Cos(view.Degrees * Mathf.Deg2Rad);
                // The trace of the relative rotation is 1 + 2*cos(angle).
                if (!((f.z + u.y + x.x - 1f) * .5f >= cosine - 1e-6f)) return false;
                // Squared chord distance relative to the allowed rotation.
                // Sum all three axes for roll and avoid subtracting two
                // nearly equal cosines when the directions are close.
                float chord = (f - Vector3.forward).sqrMagnitude + (u - Vector3.up).sqrMagnitude +
                    (x - Vector3.right).sqrMagnitude;
                turn = chord / Mathf.Max(4f * (1f - cosine), 1e-5f);
                float h = Mathf.Tan(view.Fov * (Mathf.Deg2Rad * .5f));
                float w = h * view.Aspect;
                Vector3 l = f + x * left, r = f + x * right;
                Vector3 b = u * bottom, t = u * top;
                return Fits(l + b, w, h) && Fits(l + t, w, h) && Fits(r + b, w, h) && Fits(r + t, w, h);
            }

            private static bool Fits(Vector3 d, float w, float h) =>
                d.z > 0 && Mathf.Abs(d.x) <= w * d.z + 1e-5f && Mathf.Abs(d.y) <= h * d.z + 1e-5f;
        }

        internal static QuestDetailView Find(QuestDetailViews views, in Matrix4x4 model, Vector3 camera,
            in Matrix4x4 left, in Matrix4x4 right, bool stereo, float near, float far,
            int budget, QuestDetailView preferred = null) =>
            Find(views, model, camera, left, right, stereo, near, far, budget, preferred, out _);

        internal static QuestDetailView Find(QuestDetailViews views, in Matrix4x4 model, Vector3 camera,
            in Matrix4x4 left, in Matrix4x4 right, bool stereo, float near, float far,
            int budget, QuestDetailView preferred, out bool preferredValid) =>
            Find(views, model, camera, left, right, stereo, near, far, budget, preferred, out preferredValid, out _);

        internal static QuestDetailView Find(QuestDetailViews views, in Matrix4x4 model, Vector3 camera,
            in Matrix4x4 left, in Matrix4x4 right, bool stereo, float near, float far,
            int budget, QuestDetailView preferred, out bool preferredValid, out bool nearTurnLimit)
        {
            preferredValid = false;
            nearTurnLimit = false;
            if (views == null || budget <= 0 || budget >= views.OriginalCount) return null;
            Vector3 x = model.GetColumn(0), y = model.GetColumn(1), z = model.GetColumn(2);
            float scale = x.magnitude;
            if (!(scale > 1e-6f && scale <= 1e6f)) return null;
            x /= scale;
            y /= scale;
            z /= scale;
            if (!(Mathf.Abs(y.sqrMagnitude - 1f) < .0001f && Mathf.Abs(z.sqrMagnitude - 1f) < .0001f &&
                Mathf.Abs(Vector3.Dot(x, y)) < .0001f && Mathf.Abs(Vector3.Dot(x, z)) < .0001f &&
                Mathf.Abs(Vector3.Dot(y, z)) < .0001f && Vector3.Dot(Vector3.Cross(x, y), z) > .9999f)) return null;

            if (!Eye.TryGet(left * model, scale, out Eye l)) return null;
            Eye r = l;
            if (stereo && !Eye.TryGet(right * model, scale, out r)) return null;
            Vector3 center = .5f * (l.Origin + r.Origin);
            // Do not share a depth key with a different camera or with a
            // displaced custom culling frustum.
            if (!((model.MultiplyPoint3x4(center) - camera).sqrMagnitude < .000025f)) return null;
            float separation = (l.Origin - r.Origin).magnitude;
            float best = float.MaxValue, closestTurn = float.MaxValue;
            QuestDetailView result = null;
            bool severalDirections = false;
            foreach (var view in views.Items)
            {
                if (view.Count > budget || !(near / scale >= view.Near * .9999f &&
                    far / scale <= view.Far * 1.0001f)) continue;
                if (stereo && !(Mathf.Abs(separation - view.EyeDistance) <= view.EyeDistance * .20f &&
                    Vector3.Dot(r.Origin - l.Origin, l.Right) >= separation * .99f)) continue;
                float distance = (view.Position - center).sqrMagnitude;
                if (!(distance <= view.Radius * view.Radius + 1e-9f) || !l.Within(view, out float turn)) continue;
                if (stereo)
                {
                    if (!r.Within(view, out float other)) continue;
                    turn = Mathf.Max(turn, other);
                }
                closestTurn = Mathf.Min(closestTurn, turn);
                if (result != null && result.Rotation != view.Rotation) severalDirections = true;
                // Measure translation and rotation in units of their own limits.
                // With unscaled angles the preference bonus can exceed the
                // entire turn range and delay a handoff until the old view expires.
                float score = distance / Mathf.Max(view.Radius * view.Radius, 1e-8f) + turn;
                if (view == preferred)
                {
                    preferredValid = true;
                    score -= .08f;
                }
                else if (preferred != null && preferred.Count > budget && view.SameCapture(preferred))
                {
                    // Changing quality preserves pose hysteresis, while the
                    // old list itself stays invalid at the smaller budget.
                    score -= .08f;
                }
                if (score >= best) continue;
                best = score;
                result = view;
            }
            // The score and hysteresis select a pose. Within it a previous
            // low-cost list must not block recovery when the limit rises.
            if (result != null)
                foreach (var level in views.Items)
                    if (level.Count > result.Count && level.Count <= budget &&
                        result.SameCapture(level)) result = level;
            // Turning in three-degree steps can leave a five-degree view
            // before a later request. Start near 60% of the last available
            // angle. In an overlap, wait until all directions reach 70%.
            nearTurnLimit = result != null && closestTurn >= (severalDirections ? .49f : .35f);
            return result;
        }
    }
}
