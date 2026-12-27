using UnityEngine;

namespace SplatXR
{
    /// <summary>
    /// Main-thread bridge from a game's own beat markers and band levels to
    /// a packed Quest renderer. No microphone, playback or audio module needed.
    /// This component owns QuestColor and QuestPulse while enabled.
    /// </summary>
    [DefaultExecutionOrder(-50), DisallowMultipleComponent, RequireComponent(typeof(BaseRendererSplatXR))]
    public sealed class SplatAudioResponse : MonoBehaviour
    {
        [Tooltip("World-space hit point. If unset, use the renderer's origin.")]
        public Transform focus;
        [Min(0), Tooltip("World units. Zero colors the entire scan.")]
        public float colorRadius;
        [Range(0, 1)] public float colorMix = .35f;
        [ColorUsage(false, false)] public Color bassColor = new Color(.15f, .65f, 1);
        [ColorUsage(false, false)] public Color midColor = new Color(.2f, 1, .6f);
        [ColorUsage(false, false)] public Color highColor = new Color(1, .4f, .15f);
        [ColorUsage(false, false)] public Color beatColor = new Color(.9f, .25f, 1);
        [Min(0), Tooltip("Radius in renderer local units. Zero disarms the pulse and allows static prepared views.")]
        public float pulseRadius = .6f;
        [Range(-1, 1), Tooltip("Use negative values to contract instead of expanding.")]
        public float motion = .4f;
        [Range(.01f, 1f), Tooltip("Seconds for a band to fall to half strength without new input.")]
        public float bandHalfLife = .07f;
        [Range(.01f, 1f)] public float beatHalfLife = .085f;

        public Vector3 Bands => envelope.Bands;
        public float Beat => envelope.Beat;

        private BaseRendererSplatXR scan;
        private Envelope envelope;
        private Transform previousFocus;
        private Vector3 linearColor;
        private float mix;
        private bool paused;

        // Unity compares a destroyed transform equal to null. A destroyed
        // target must not move its last hit to the renderer's origin.
        private bool LostTarget => !ReferenceEquals(previousFocus, null) &&
            ReferenceEquals(previousFocus, focus) && !focus;

        internal struct Envelope
        {
            public Vector3 Bands { get; private set; }
            public float Beat { get; private set; }
            private double last;

            private static float Unit(float value) => float.IsFinite(value) ? Mathf.Clamp01(value) : 0f;
            private static float Tail(double age, float halfLife)
            {
                if (!float.IsFinite(halfLife) || halfLife <= 0f) return 0f;
                return Mathf.Exp(-.69314718f * (float)age / Mathf.Clamp(halfLife, .01f, 1f));
            }

            internal void Step(double now, float bandDecay, float beatDecay, Vector3 levels = default,
                float hit = 0, double age = 0)
            {
                if (!double.IsFinite(now) || now < last) this = default;
                if (!double.IsFinite(now)) return;
                double dt = now - last;
                last = now;
                var previous = Bands * Tail(dt, bandDecay);
                Bands = Vector3.Max(previous, new Vector3(Unit(levels.x), Unit(levels.y), Unit(levels.z)));
                if (Bands.sqrMagnitude < 1e-6f) Bands = default;
                float current = double.IsFinite(age) && age >= 0 ? Unit(hit) * Tail(age, beatDecay) : 0f;
                Beat = Mathf.Max(Beat * Tail(dt, beatDecay), current);
                if (Beat < .001f) Beat = 0f;
            }
        }

        // Publish early enough for both renderer paths. Setters also publish
        // immediately for game scripts running after this Update but before drawing.
        void OnEnable()
        {
            scan = GetComponent<BaseRendererSplatXR>();
            scan.SignalSource = this;
            paused = false;
            ResetSignals();
        }

        void Update() => Drive(default, 0, 0);

        /// <summary>Normalized low, mid and high energy. Call before the renderer's Update.</summary>
        public void SetBands(float bass, float mid, float high) => Drive(new Vector3(bass, mid, high), 0, 0);

        /// <summary>One main-thread event, or a UnityEvent with a normalized strength.</summary>
        public void Hit(float strength) => Drive(default, strength, 0);

        /// <summary>
        /// Use the game's clock for scheduled beats. Call once at or after the marker.
        /// Age is current time minus marker time, in seconds on the same clock.
        /// Future or invalid markers are not consumed.
        /// </summary>
        public bool HitAt(float strength, double ageSeconds)
        {
            if (!float.IsFinite(strength) || strength <= 0 || !double.IsFinite(ageSeconds) || ageSeconds < 0)
                return false;
            return Drive(default, strength, ageSeconds);
        }

        private bool Drive(Vector3 levels, float hit, double age)
        {
            if (!isActiveAndEnabled || !scan || paused) return false;
            if (LostTarget)
            {
                Clear();
                return false;
            }
            envelope.Step(Time.unscaledTimeAsDouble, bandHalfLife, beatHalfLife, levels, hit, age);
            Apply();
            return true;
        }

        private void Apply()
        {
            float peak = Mathf.Max(Beat, Mathf.Max(Bands.x, Mathf.Max(Bands.y, Bands.z)));
            if (peak > 0 && colorMix > 0)
            {
                Color palette = (bassColor.linear * Bands.x + midColor.linear * Bands.y +
                    highColor.linear * Bands.z + beatColor.linear * Beat) / (Bands.x + Bands.y + Bands.z + Beat);
                linearColor = new Vector3(palette.r, palette.g, palette.b);
                mix = peak * colorMix;
            }
            else mix = 0;
            BindToPose();
        }

        // Rebinding never advances the envelopes or consumes a marker.
        internal void BindToPose()
        {
            if (LostTarget)
            {
                Clear();
                return;
            }
            previousFocus = focus ? focus : null;
            Vector3 point = focus ? focus.position : transform.position;
            scan.QuestColor = colorRadius == 0f
                ? QuestSplatColor.Global(linearColor, mix)
                : QuestSplatColor.Spot(point, colorRadius, linearColor, mix);
            scan.QuestPulse = motion != 0 && pulseRadius > 0
                ? new QuestLocalPulse(transform.InverseTransformPoint(point), pulseRadius,
                    motion * Mathf.Max(Beat, Bands.x))
                : default;
        }

        /// <summary>Clear a previous track, seek or pause. Keep the movement envelope ready.</summary>
        public void ResetSignals()
        {
            envelope = default;
            if (isActiveAndEnabled && scan) Apply();
        }

        void OnApplicationPause(bool value)
        {
            if (paused == value) return;
            paused = value;
            ResetSignals();
        }

        void OnDisable()
        {
            if (scan && scan.SignalSource == this) scan.SignalSource = null;
            Clear();
        }

        private void Clear()
        {
            envelope = default;
            mix = 0;
            if (!scan) return;
            scan.QuestColor = default;
            scan.QuestPulse = default;
        }
    }
}
