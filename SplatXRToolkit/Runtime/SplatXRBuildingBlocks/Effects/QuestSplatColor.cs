using UnityEngine;

namespace SplatXR
{
    /// <summary>
    /// A frame of color from gameplay, including audio-driven accents. Assign
    /// on the main thread before the renderer updates. Default returns to the
    /// authored image. The source material and splat buffers stay unchanged.
    /// </summary>
    public readonly struct QuestSplatColor
    {
        internal readonly Vector4 Tint;
        internal readonly Vector4 Sphere;
        public bool Active => Tint.w > 0 || Wave.Active || Field.Active;
        public QuestSplatField Field { get; }
        public QuestLightWave Wave { get; }

        /// <summary>Replace only this frame's moving light. Default removes the light and keeps the tint.</summary>
        public QuestSplatColor WithWave(QuestLightWave wave) => new QuestSplatColor(this, wave);

        private QuestSplatColor(QuestSplatColor color, QuestLightWave wave)
        {
            Tint = color.Tint;
            Sphere = color.Sphere;
            Wave = wave;
            Field = color.Field;
        }

        /// <summary>Set or clear the room field without changing the grade or light wave.</summary>
        public QuestSplatColor WithField(QuestSplatField field) => new QuestSplatColor(this, field);

        private QuestSplatColor(QuestSplatColor color, QuestSplatField field)
        {
            Tint = color.Tint;
            Sphere = color.Sphere;
            Wave = color.Wave;
            Field = field;
        }

        /// <summary>Linear RGB selects hue, not brightness. White removes chroma.</summary>
        public static QuestSplatColor Global(Vector3 linearRgb, float amount) =>
            new QuestSplatColor(linearRgb, amount, default);

        /// <summary>Smooth falloff from a world point to zero at the specified radius.</summary>
        public static QuestSplatColor Spot(Vector3 center, float radius, Vector3 linearRgb, float amount)
        {
            if (!float.IsFinite(center.sqrMagnitude) || !float.IsFinite(radius) ||
                radius < .001f || radius > 10000f) return default;
            return new QuestSplatColor(linearRgb, amount,
                new Vector4(center.x, center.y, center.z, 1f / (radius * radius)));
        }

        private QuestSplatColor(Vector3 rgb, float amount, Vector4 sphere)
        {
            this = default;
            if (!float.IsFinite(rgb.sqrMagnitude) || !float.IsFinite(amount) || amount <= 0f) return;
            // Subtract green first so a grey input stays exactly neutral.
            float red = Mathf.Clamp01(rgb.x) - Mathf.Clamp01(rgb.y);
            float blue = Mathf.Clamp01(rgb.z) - Mathf.Clamp01(rgb.y);
            float y = .2126f * red + .0722f * blue;
            var axis = new Vector3(red - y, -y, blue - y);
            float norm = Mathf.Max(Mathf.Abs(axis.x), Mathf.Max(Mathf.Abs(axis.y), Mathf.Abs(axis.z)));
            axis /= Mathf.Max(norm, .001f);
            Tint = new Vector4(axis.x, axis.y, axis.z, Mathf.Clamp01(amount));
            Sphere = sphere;
        }
    }
}
