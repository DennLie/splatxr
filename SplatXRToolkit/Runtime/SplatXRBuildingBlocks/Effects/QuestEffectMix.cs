using System;
using UnityEngine;

namespace SplatXR
{
    /// <summary>Full follows all four envelopes. A solo input drives all four controls.</summary>
    public enum QuestMixInput { Full, Bass, Mid, High, Beat }
    public enum QuestMixLight { Off, Shell, Ring, Sweep }

    [Flags]
    public enum QuestMixMute { None = 0, Motion = 1, Paint = 2, Light = 4, Hands = 8, All = 15 }

    /// <summary>
    /// A portable game preset. The caller owns transport, smoothing, storage and
    /// override policy. Save outside the frame loop. Sampling allocates no objects.
    /// </summary>
    [Serializable]
    public struct QuestEffectMix
    {
        public int Version;
        public QuestFieldPattern MotionPattern, PaintPattern;
        public QuestMixLight Lighting;
        public QuestMixInput MotionFrom, PaintFrom, LightFrom, HandsFrom;
        public QuestMixMute Muted;
        [Range(0, 1)] public float Master, Motion, Paint, Light, Hands;
        public Vector3 LightColor;
        public float Size;

        /// <summary>
        /// Optional movement-only size in scan units. Zero inherits Size.
        /// RoomWeight is the fixed blend for distant locations. Never use live eye depth.
        /// </summary>
        public float MotionSize;
        [Range(0, 1)] public float RoomWeight;

        /// <summary>
        /// Set the grid once from the registered pivot depth. Use zero for
        /// individual objects. The ratio is a separate user control (25–400%).
        /// No position, time, pigment, light or comfort settings are changed.
        /// </summary>
        public bool TrySetMotionGrid(float registeredDepth, float ratio = 1f)
        {
            if (!(registeredDepth >= 0f && float.IsFinite(registeredDepth)) ||
                !(ratio >= .25f && ratio <= 4f) || !(Size >= .05f && Size <= 100f)) return false;
            float w = Mathf.SmoothStep(0f, 1f, (registeredDepth - 10f) / 14f);
            float target = Mathf.Max(Size, Mathf.Min(15f, .2f * registeredDepth));
            float size = ratio * Mathf.Lerp(Size, target, w);
            if (!(size >= .05f && size <= 100f)) return false;
            MotionSize = size;
            RoomWeight = w;
            return true;
        }

        // Store attenuation so V1 JSON without these optional controls still
        // draws the whole surface. Game-facing properties are linear opacity.
        [SerializeField, Range(0, 1)] private float CellFade, SparkFade, FanFade;
        public float CellOpacity { get => 1f - CellFade; set => CellFade = 1f - value; }
        public float SparkOpacity { get => 1f - SparkFade; set => SparkFade = 1f - value; }
        public float FanOpacity { get => 1f - FanFade; set => FanFade = 1f - value; }

        private float SurfaceFade => MotionPattern == QuestFieldPattern.VoxelWave ? CellFade :
            MotionPattern == QuestFieldPattern.Fireworks ? SparkFade :
            MotionPattern == QuestFieldPattern.Strings ? FanFade : 0f;

        public static QuestEffectMix Create(QuestFieldPattern motion = QuestFieldPattern.Off,
            QuestFieldPattern painting = QuestFieldPattern.Off)
        {
            if (QuestSplatField.IsPainting(motion) && painting == QuestFieldPattern.Off)
            {
                painting = motion;
                motion = QuestFieldPattern.Off;
            }
            return new QuestEffectMix
            {
                Version = 1, MotionPattern = motion, PaintPattern = painting,
                Master = 1f, Motion = 1f, Paint = 1f, Light = .7f, Hands = 1f, Size = 1f,
                LightColor = new Vector3(.20f, .83f, 1f)
            };
        }

        private static bool Gain(float value) => value >= 0f && value <= 1f;
        private static bool Input(QuestMixInput value) => value >= QuestMixInput.Full && value <= QuestMixInput.Beat;

        public bool Valid =>
            Version == 1 && (Muted & ~QuestMixMute.All) == 0 &&
            Gain(Master) && Gain(Motion) && Gain(Paint) && Gain(Light) && Gain(Hands) &&
            Gain(CellFade) && Gain(SparkFade) && Gain(FanFade) &&
            Size >= .05f && Size <= 100f && Gain(RoomWeight) &&
            (MotionSize == 0f ? RoomWeight == 0f : MotionSize >= .05f && MotionSize <= 100f) &&
            Gain(LightColor.x) && Gain(LightColor.y) && Gain(LightColor.z) &&
            Input(MotionFrom) && Input(PaintFrom) && Input(LightFrom) && Input(HandsFrom) &&
            Lighting >= QuestMixLight.Off && Lighting <= QuestMixLight.Sweep &&
            MotionPattern >= QuestFieldPattern.Off && MotionPattern <= QuestFieldPattern.Sailboat &&
            !QuestSplatField.IsPainting(MotionPattern) &&
            (PaintPattern == QuestFieldPattern.Off || QuestSplatField.IsPainting(PaintPattern));

        public string Save()
        {
            if (!Valid) throw new InvalidOperationException("Invalid SplatXR mix.");
            return JsonUtility.ToJson(this);
        }

        public static bool TryLoad(string json, out QuestEffectMix preset)
        {
            preset = default;
            if (string.IsNullOrEmpty(json) || json.Length > 2048) return false;
            try
            {
                var value = JsonUtility.FromJson<QuestEffectMix>(json);
                if (!value.Valid) return false;
                preset = value;
                return true;
            }
            catch (ArgumentException) { return false; }
        }

        private float Level(QuestMixMute layer, float value) =>
            (Muted & layer) != 0 ? 0f : Master * value;

        private static Vector4 Route(QuestMixInput input, Vector4 music) =>
            input == QuestMixInput.Full ? music : Vector4.one * music[(int)input - 1];

        private static float Energy(QuestMixInput input, Vector4 music) =>
            input == QuestMixInput.Full ? Mathf.Max(Mathf.Max(music.x, music.y), Mathf.Max(music.z, music.w)) :
                music[(int)input - 1];

        /// <summary>
        /// Sample a preset at an absolute song position. The anchor and size
        /// use scan units after material scale. The quiet radius is a live
        /// horizontal distance in world metres and is never read from a preset.
        /// </summary>
        public bool TrySample(Vector3 anchor, double beats, Vector3 bands, float beat,
            out QuestMixFrame frame, float quietMetres = 2f)
        {
            frame = default;
            if (!Valid || !float.IsFinite(anchor.sqrMagnitude) || !double.IsFinite(beats) ||
                beats < 0 || !float.IsFinite(bands.sqrMagnitude) || !float.IsFinite(beat) ||
                !(quietMetres >= 0f && quietMetres <= 10f)) return false;
            if (Master == 0f || Muted == QuestMixMute.All) return true;
            var music = new Vector4(Mathf.Clamp01(bands.x), Mathf.Clamp01(bands.y),
                Mathf.Clamp01(bands.z), Mathf.Clamp01(beat));
            Vector4 a = Route(MotionFrom, music), b = Route(PaintFrom, music);
            var active = QuestSplatField.Sample(MotionPattern, anchor, beats, a, a.w,
                Level(QuestMixMute.Motion, Motion), Size);
            if (MotionSize > 0f) active = active.WithMotionGrid(MotionSize, RoomWeight);
            float fade = SurfaceFade;
            if (fade > 0f) active = active.WithSurfaceOpacity(1f - fade);
            float paint = Level(QuestMixMute.Paint, Paint);
            if (paint > 0f && PaintPattern != QuestFieldPattern.Off)
            {
                // In silence a single stationary painting needs no scratch buffer.
                active = active.Active ? active.WithPainting(PaintPattern, b, b.w, paint) :
                    QuestSplatField.Sample(PaintPattern, anchor, beats, b, b.w, paint, Size);
            }
            float light = Level(QuestMixMute.Light, Light) * Energy(LightFrom, music);
            var wave = SampleLight(anchor, beats, light);
            float hands = Level(QuestMixMute.Hands, Hands) * (.35f + .65f * Energy(HandsFrom, music));
            frame = new QuestMixFrame(active.WithQuietZone(quietMetres), wave, hands, quietMetres);
            return true;
        }

        private QuestLightWave SampleLight(Vector3 anchor, double beats, float level)
        {
            if (level <= 0f || Lighting == QuestMixLight.Off) return default;
            float phase = (float)(beats % 8.0) * (.25f * Mathf.PI);
            float r = Mathf.Sin(phase);
            float radius = (2.6f - 2.4f * Mathf.Cos(phase)) * Size;
            switch (Lighting)
            {
                case QuestMixLight.Shell:
                    return QuestLightWave.Shell(anchor, radius, .54f * Size, LightColor, level);
                case QuestMixLight.Ring:
                    return QuestLightWave.Ring(anchor, radius, .48f * Size, 1.8f * Size, LightColor, level);
                default:
                    var axis = new Vector3(.8f, .48f, -.36f);
                    return QuestLightWave.Band(anchor + axis * (3f * Size * r), axis, .7f * Size, LightColor, level);
            }
        }
    }

    /// <summary>Use the same immutable sample for both eyes. Hand input is optional.</summary>
    public readonly struct QuestMixFrame
    {
        public readonly QuestSplatField Field;
        public readonly QuestLightWave Wave;
        public readonly float HandGain;
        internal readonly float Quiet;

        internal QuestMixFrame(QuestSplatField field, QuestLightWave wave, float handGain, float quiet)
        {
            Field = field;
            Wave = wave;
            HandGain = handGain;
            Quiet = quiet;
        }

        /// <summary>Replace only the field, for a tracked mask, emitter or game palette.</summary>
        public QuestMixFrame WithField(QuestSplatField field) =>
            new QuestMixFrame(field.WithQuietZone(Quiet), Wave, HandGain, Quiet);
    }
}
