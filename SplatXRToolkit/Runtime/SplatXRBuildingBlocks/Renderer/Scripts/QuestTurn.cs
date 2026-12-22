using System;
using UnityEngine;

namespace SplatXR
{
    public enum QuestTurnMode
    {
        Standard,
        FasterUpdates,
        Anticipate
    }

    // Sample on the main thread, including frames where the selector is busy.
    // A turn is expressed in the current head's right and up directions.
    internal struct QuestTurnTracker
    {
        private double time;
        private object camera;
        private Vector3 forward;
        private Vector2 velocity;
        private bool initialized;

        public QuestTurn Sample(object cameraKey, double now, Quaternion rotation)
        {
            double dt = now - time;
            Vector3 old = forward;
            Vector2 previous = velocity;
            bool continuous = initialized && ReferenceEquals(camera, cameraKey) && dt >= 0.003 && dt <= 0.05;
            time = now;
            camera = cameraKey;
            forward = rotation * Vector3.forward;
            initialized = true;
            velocity = default;
            if (!continuous || !(Vector3.Dot(old, forward) > 0.98f)) return default;

            var delta = new Vector2(-Vector3.Dot(old, rotation * Vector3.right),
                -Vector3.Dot(old, rotation * Vector3.up));
            Vector2 current = delta / (float)dt;
            float speed = current.magnitude;
            // Ignore jitter, tracking jumps and pure roll. For a small rotation
            // the lateral displacement of the unit forward vector is in radians.
            if (!(speed > 1.05f && speed < 8f)) return default;
            velocity = current;
            float prior = previous.magnitude;
            if (prior == 0f || Vector2.Dot(previous, current) < 0.8f * speed * prior)
                return new QuestTurn(default);
            return new QuestTurn(current * (Math.Min(prior, speed) / speed));
        }
    }

    internal readonly struct QuestTurn
    {
        private readonly bool fast;
        private readonly Vector2 speed;

        internal QuestTurn(Vector2 velocity)
        {
            fast = true;
            speed = velocity;
        }

        public float Interval(float configured) => fast ? Math.Min(configured, 0.020f) : configured;
        public bool Predicting => speed.sqrMagnitude > 0f;

        public QuestTurn DetailHint(QuestTurnMode mode) =>
            mode == QuestTurnMode.Anticipate ? this : default;

        // Signed NDC bounds (left, right, bottom, top). Expand only the leading
        // edge of the culling guard. Keep enough detail in the current view.
        public Vector4 Limits(Matrix4x4 projection, bool detail)
        {
            float edge = detail ? 1.1f : 1.15f;
            var bounds = new Vector4(-edge, edge, -edge, edge);
            if (!Predicting) return bounds;
            Axis(speed.x, projection.m00, projection.m02, detail, ref bounds.x, ref bounds.y);
            Axis(speed.y, projection.m11, projection.m12, detail, ref bounds.z, ref bounds.w);
            return bounds;
        }

        private static void Axis(float rate, float focal, float offset, bool detail, ref float low, ref float high)
        {
            if (Math.Abs(rate) < 0.05f || !(focal > 0.1f) || !(Math.Abs(offset) < 1f)) return;
            float angle = Math.Min(Math.Abs(rate) * (detail ? 0.027f : 0.060f), detail ? 0.09f : 0.20f);
            float sign = Math.Sign(rate);
            // Convert the signed edge from this eye's offset projection to a
            // tangent, add the angular lead and project back to NDC.
            float edge = detail ? 1.1f : 1f;
            float t = (edge + sign * offset) / focal;
            float d = (float)Math.Tan(angle);
            float reach = focal * (t + d) / Math.Max(0.01f, 1f - t * d) - sign * offset;
            reach = Math.Min(reach, detail ? 1.5f : 1.85f);
            if (rate > 0f) high = Math.Max(high, reach);
            else low = Math.Min(low, -reach);
        }

        public static Matrix4x4 Expand(Matrix4x4 clip, Vector4 limits)
        {
            Vector4 w = clip.GetRow(3);
            clip.SetRow(0, (clip.GetRow(0) - w * ((limits.x + limits.y) * 0.5f)) / ((limits.y - limits.x) * 0.5f));
            clip.SetRow(1, (clip.GetRow(1) - w * ((limits.z + limits.w) * 0.5f)) / ((limits.w - limits.z) * 0.5f));
            return clip;
        }
    }
}
