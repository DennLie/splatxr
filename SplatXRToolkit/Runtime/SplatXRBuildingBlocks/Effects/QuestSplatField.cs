using UnityEngine;

namespace SplatXR
{
    /// <summary>Stable program IDs. Off has exactly the same behavior as an unbound field.</summary>
    public enum QuestFieldPattern
    {
        Off = 0,
        Shockwave = 1, Tide = 2, Equalizer = 3, Heartbeat = 4, Aurora = 5, Plasma = 6,
        VoxelWave = 7, Mosaic = 8, Checker = 9, PixelDust = 10, Glitch = 11, Rain = 12,
        Vortex = 13, Helix = 14, Gravity = 15, Lotus = 16, Harp = 17, Crystal = 18,
        Comets = 19, Fountain = 20, Supernova = 21, Fireworks = 22, Shards = 23, Fireflies = 24
    }

    /// <summary>
    /// A snapshot of one spatial music effect for the packed Quest renderer.
    /// The caller owns transport, smoothing and tracking. No data is kept between samples.
    /// The origin, length scale and optional spherical mask are in scan-local units
    /// after material scale. Supply the same snapshot to both eyes.
    /// </summary>
    public readonly struct QuestSplatField
    {
        public QuestFieldPattern Pattern { get; }
        /// <summary>Some prepared pieces will launch at the field origin.</summary>
        public bool HasEmitter { get; }
        public bool Active => Pattern != QuestFieldPattern.Off;
        /// <summary>Horizontal radius, in world metres, around the current viewer.</summary>
        public float QuietRadius { get; }

        /// <summary>
        /// Hold geometry still around the viewer and leave only a slow, subtle tint.
        /// The protected cylinder follows translation, independent of headset rotation.
        /// The optional outer influence is separate. Zero restores the legacy behavior.
        /// </summary>
        public QuestSplatField WithQuietZone(float metres = 2f)
        {
            if (!Active || !(metres >= 0f && metres <= 10f)) return default;
            return metres == QuietRadius ? this :
                new QuestSplatField(this, Cool, Mid, Warm, HasEmitter, Influence, metres);
        }

        // TryFrameEyes has already established that the transform is uniform.
        // Pull the world Y covector back to scan space. Its sign is immaterial.
        internal Vector4 QuietAxis(in Matrix4x4 current)
        {
            if (QuietRadius == 0f) return default;
            Vector3 axis = current.GetRow(1);
            axis /= Mathf.Sqrt(axis.sqrMagnitude);
            return new Vector4(axis.x, axis.y, axis.z, QuietRadius);
        }
        internal int Family => ((int)Pattern - 1) / 6;
        internal readonly Vector4 Origin, Signal, Clock;
        internal readonly Vector4 Cool, Mid, Warm;

        /// <summary>
        /// Use absolute song position in beats, three normalized band envelopes,
        /// and a normalized onset envelope. Radius zero addresses the full scan.
        /// Silence, invalid data or zero amount returns an inactive snapshot.
        /// </summary>
        public static QuestSplatField Sample(QuestFieldPattern pattern, Vector3 origin,
            double beats, Vector3 bands, float onset, float amount = 1f, float size = 1f, float radius = 0f)
        {
            if (pattern < QuestFieldPattern.Shockwave || pattern > QuestFieldPattern.Fireflies ||
                !double.IsFinite(beats) || beats < 0 || !float.IsFinite(origin.sqrMagnitude) ||
                !float.IsFinite(bands.sqrMagnitude) || !float.IsFinite(onset) ||
                !float.IsFinite(amount) || amount <= 0f || !(size >= .05f && size <= 100f) ||
                !ValidRadius(radius))
                return default;
            var input = new Vector4(Mathf.Clamp01(bands.x), Mathf.Clamp01(bands.y),
                Mathf.Clamp01(bands.z), Mathf.Clamp01(onset));
            if (input.sqrMagnitude < 1e-10f) return default;
            return new QuestSplatField(pattern, origin, beats, input, Mathf.Clamp01(amount), size, radius);
        }

        private QuestSplatField(QuestFieldPattern pattern, Vector3 origin, double beats,
            Vector4 input, float amount, float size, float radius)
        {
            Pattern = pattern;
            HasEmitter = false;
            QuietRadius = 0f;
            Origin = new Vector4(origin.x, origin.y, origin.z, 1f / size);
            Signal = input;
            // Keep the fractional beat accurate on long tracks. All shader phases repeat within 64 beats.
            Clock = new Vector4((float)(beats % 64.0), ((int)pattern - 1) % 6, amount,
                InverseRadiusSquared(radius));
            int first = 3 * ((int)pattern - 1);
            Cool = Colors[first];
            Mid = Colors[first + 1];
            Warm = Colors[first + 2];
        }

        // RGB still carries only the palette. The spare words of the three
        // float4 uniforms carry mask center minus program origin in scan units.
        internal Vector4 Influence => new Vector4(Cool.w, Mid.w, Warm.w, Clock.w);

        /// <summary>
        /// Move just the spherical falloff while the pattern and optional
        /// emitter stay fixed to the scan. Use post-material scan coordinates.
        /// A positive radius replaces any previous mask. Zero restores the
        /// whole scan. Invalid input clears this frame instead of widening it.
        /// </summary>
        public QuestSplatField WithInfluence(Vector3 center, float radius)
        {
            if (!Active || !float.IsFinite(center.sqrMagnitude) || !ValidRadius(radius))
                return default;
            Vector3 offset = radius == 0f ? default : center - (Vector3)Origin;
            if (!float.IsFinite(offset.sqrMagnitude)) return default;
            var influence = new Vector4(offset.x, offset.y, offset.z, InverseRadiusSquared(radius));
            return new QuestSplatField(this, Cool, Mid, Warm, HasEmitter, influence);
        }

        private static bool ValidRadius(float radius) =>
            radius == 0f || (radius >= .01f && radius <= 10000f);

        private static float InverseRadiusSquared(float radius) =>
            radius == 0f ? 0f : 1f / (radius * radius);

        private QuestSplatField(in QuestSplatField source, Vector4 cool, Vector4 mid, Vector4 warm,
            bool emitter, Vector4 influence, float quiet = -1f)
        {
            Pattern = source.Pattern;
            QuietRadius = quiet < 0f ? source.QuietRadius : quiet;
            HasEmitter = emitter;
            Origin = source.Origin;
            Signal = source.Signal;
            var clock = source.Clock;
            clock.w = influence.w;
            Clock = clock;
            cool.w = influence.x;
            mid.w = influence.y;
            warm.w = influence.z;
            Cool = cool;
            Mid = mid;
            Warm = warm;
        }

        /// <summary>
        /// Redirect a bounded subset of the optional flying pieces to the
        /// field origin. No effect on programs without pieces or on silence.
        /// Prepare the mesh on the scene library once before use.
        /// </summary>
        public QuestSplatField WithEmitter(bool enabled = true)
        {
            enabled &= QuestFieldFragments.Supports(Pattern);
            return enabled == HasEmitter ? this : new QuestSplatField(this, Cool, Mid, Warm, enabled, Influence);
        }

        /// <summary>Two linear RGB endpoints for an authored game palette. Invalid colors retain the existing pair.</summary>
        public QuestSplatField WithPalette(Vector3 cool, Vector3 warm)
        {
            if (!Active || !float.IsFinite(cool.sqrMagnitude) || !float.IsFinite(warm.sqrMagnitude))
                return this;
            Vector4 a = Clamp(cool), b = Clamp(warm);
            return new QuestSplatField(this, a, .5f * (a + b), b, HasEmitter, Influence);
        }

        /// <summary>Linear RGB for the shadows, middle stop and crest, independent of the motion.</summary>
        public QuestSplatField WithPalette(Vector3 cool, Vector3 mid, Vector3 warm)
        {
            if (!Active || !float.IsFinite(cool.sqrMagnitude) || !float.IsFinite(mid.sqrMagnitude) ||
                !float.IsFinite(warm.sqrMagnitude)) return this;
            return new QuestSplatField(this, Clamp(cool), Clamp(mid), Clamp(warm), HasEmitter, Influence);
        }

        // Both views are expressed in the same scan coordinates. A published order
        // can still be in use after the viewer or the scan itself moved.
        internal bool TryFrameEyes(in Matrix4x4 current, Vector3 eye,
            in Matrix4x4 order, Vector3 sortedEye, float materialScale,
            out Vector4 live, out Vector4 shift)
        {
            shift = default;
            if (!TryOrderEye(current, eye, materialScale, out live) ||
                !TryOrderEye(order, sortedEye, materialScale, out var prior)) return false;
            Vector3 offset = (Vector3)live - (Vector3)prior;
            float square = offset.sqrMagnitude;
            if (!float.IsFinite(square)) return false;
            shift = new Vector4(offset.x, offset.y, offset.z, square);
            return true;
        }

        // Uniform scale preserves a local sphere under the recorded world transform.
        internal bool TryOrderEye(in Matrix4x4 order, Vector3 eye, float materialScale, out Vector4 result)
        {
            result = default;
            if (!Active || !float.IsFinite(materialScale) || Mathf.Abs(materialScale) < 1e-6f ||
                !QuestLocalPulse.Uniform(order)) return false;
            Vector3 x = order.GetColumn(0), y = order.GetColumn(1), z = order.GetColumn(2);
            Vector3 relative = eye - (Vector3)order.GetColumn(3);
            float f = materialScale / x.sqrMagnitude;
            Vector3 local = new Vector3(Vector3.Dot(relative, x), Vector3.Dot(relative, y),
                Vector3.Dot(relative, z)) * f;
            if (!float.IsFinite(local.sqrMagnitude)) return false;
            result = new Vector4(local.x, local.y, local.z, Mathf.Sqrt(x.sqrMagnitude) / Mathf.Abs(materialScale));
            return float.IsFinite(result.w);
        }

        private static Vector4 Clamp(Vector3 c) =>
            new Vector4(Mathf.Clamp01(c.x), Mathf.Clamp01(c.y), Mathf.Clamp01(c.z), 0);

        // Three sRGB stops per program, converted once. A third stop lets
        // complementary colors change via a saturated hue instead of grey.
        private static readonly Vector4[] Colors =
        {
            Stop(0x0834f8), Stop(0x04fdff), Stop(0xff207b), // Shockwave
            Stop(0x2114c7), Stop(0x009dff), Stop(0x33ffd7), // Tide
            Stop(0x3650f5), Stop(0xd105ff), Stop(0xfdf404), // Equalizer
            Stop(0x6b00cd), Stop(0xff034f), Stop(0xff8100), // Heartbeat
            Stop(0x5011e9), Stop(0x0098ff), Stop(0x46ff52), // Aurora
            Stop(0xff0055), Stop(0x8f0fff), Stop(0x00faff), // Plasma
            Stop(0x0438e2), Stop(0x05efff), Stop(0xffad03), // VoxelWave
            Stop(0x7222f5), Stop(0xff108b), Stop(0xffea16), // Mosaic
            Stop(0x8500ff), Stop(0xff07b2), Stop(0xbdff04), // Checker
            Stop(0x007cff), Stop(0xec08ff), Stop(0x01ffe2), // PixelDust
            Stop(0xff1c29), Stop(0x6310ff), Stop(0x00fddd), // Glitch
            Stop(0x360bc8), Stop(0x03a7d6), Stop(0x36ff05), // Rain
            Stop(0x6432ff), Stop(0xec00cc), Stop(0x01f6ff), // Vortex
            Stop(0xff10ac), Stop(0x3309de), Stop(0x99ff04), // Helix
            Stop(0x290ca8), Stop(0x0062ff), Stop(0xff3812), // Gravity
            Stop(0x8003ff), Stop(0xff0565), Stop(0xffb113), // Lotus
            Stop(0x0d68e3), Stop(0x00f495), Stop(0xff0df7), // Harp
            Stop(0x350ed0), Stop(0x18e0fc), Stop(0xffd750), // Crystal
            Stop(0xff5e06), Stop(0xff0c55), Stop(0x00cafa), // Comets
            Stop(0x3945ff), Stop(0x21fcff), Stop(0xacff21), // Fountain
            Stop(0x2413cc), Stop(0xfa1717), Stop(0xffea0d), // Supernova
            Stop(0x00d6ff), Stop(0x8400fa), Stop(0xff006e), // Fireworks
            Stop(0x6310ec), Stop(0xf8037a), Stop(0xff9209), // Shards
            Stop(0x0a1ee1), Stop(0x02efe6), Stop(0xdfff19), // Fireflies
        };

        private static Vector4 Stop(int rgb)
        {
            float Linear(int channel)
            {
                float c = (channel & 255) / 255f;
                return c <= .04045f ? c / 12.92f : Mathf.Pow((c + .055f) / 1.055f, 2.4f);
            }
            return new Vector4(Linear(rgb >> 16), Linear(rgb >> 8), Linear(rgb), 0);
        }
    }
}
