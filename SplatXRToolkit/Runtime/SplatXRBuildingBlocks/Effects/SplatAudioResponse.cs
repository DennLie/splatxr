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

        /// <summary>
        /// Changes on reset, including reactivation and app pause or resume.
        /// Compare for equality on the main thread to discard queued old input.
        /// </summary>
        public uint ResetVersion { get; private set; }

        private BaseRendererSplatXR scan;
        private Envelope envelope;
        private Vector3 linearColor;
        private float mix;
        private bool paused;

        // Unity compares a destroyed transform equal to null. A destroyed
        // target must not move its last hit to the renderer's origin.
        // Unassigned inspector slots can use a zero-ID editor placeholder.
        private bool LostTarget
        {
            get
            {
                if (ReferenceEquals(focus, null) || focus) return false;
#if UNITY_6000_4_OR_NEWER
                return focus.GetEntityId() != EntityId.None;
#else
                return focus.GetInstanceID() != 0;
#endif
            }
        }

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

            private static float Audible(float level) => level >= .001f ? level : 0f;
            private static Vector3 Clamp(Vector3 levels) =>
                new Vector3(Unit(levels.x), Unit(levels.y), Unit(levels.z));
            private static Vector3 Audible(Vector3 levels) =>
                new Vector3(Audible(levels.x), Audible(levels.y), Audible(levels.z));

            internal void Replace(double now, Vector3 levels, float beat)
            {
                last = now;
                Bands = Clamp(levels);
                Beat = Unit(beat);
            }

            internal void Step(double now, float bandDecay, float beatDecay, Vector3 levels = default,
                float hit = 0, double age = 0, double bandAge = 0)
            {
                if (!double.IsFinite(now) || now < last) this = default;
                if (!double.IsFinite(now)) return;
                double dt = now - last;
                last = now;
                // Multiple packets in one update must commute. Gate each
                // band separately and preserve any explicit frame at dt=0.
                if (dt > 0)
                {
                    Bands = Audible(Bands * Tail(dt, bandDecay));
                    Beat = Audible(Beat * Tail(dt, beatDecay));
                }
                var incoming = Clamp(levels);
                if (bandAge != 0)
                    incoming *= double.IsFinite(bandAge) && bandAge > 0 ? Tail(bandAge, bandDecay) : 0f;
                Bands = Vector3.Max(Bands, Audible(incoming));
                float current = double.IsFinite(age) && age >= 0 ? Unit(hit) * Tail(age, beatDecay) : 0f;
                Beat = Mathf.Max(Beat, Audible(current));
            }
        }

        // Publish early enough for both renderer paths. Setters also publish
        // immediately for game scripts running after this Update but before drawing.
        void OnEnable()
        {
            scan = GetComponent<BaseRendererSplatXR>();
            scan.SignalSource = this;
            ResetSignals();
        }

        void Update() => Drive(default, 0, 0);

        /// <summary>Normalized low, mid and high energy. Call before the renderer's Update.</summary>
        public void SetBands(float bass, float mid, float high) => Drive(new Vector3(bass, mid, high), 0, 0);

        /// <summary>
        /// Add a delayed spectrum sample. Pass its age in real seconds, e.g.
        /// current time minus sample time on the same clock. Deliver each sample
        /// once. At the same update, peaks combine independently in each band.
        /// A sample from the future is rejected, so the caller can retry later.
        /// </summary>
        public bool SetBandsAt(float bass, float mid, float high, double ageSeconds)
        {
            if (!double.IsFinite(ageSeconds) || ageSeconds < 0) return false;
            return Drive(new Vector3(bass, mid, high), 0, 0, bandAge: ageSeconds);
        }

        /// <summary>
        /// Replace all four levels in a single update. Use for a game-controlled
        /// envelope, including scrubbing or a variable playback rate. Supply
        /// one normalized frame before each draw. With no further input the
        /// ordinary unscaled release resumes from this frame.
        /// </summary>
        public bool SetFrame(float bass, float mid, float high, float beat) =>
            Drive(new Vector3(bass, mid, high), beat, 0, update: UpdateKind.Frame);

        /// <summary>
        /// Replace only the band levels, including lower levels and silence.
        /// The beat keeps its independent unscaled release and Hit events.
        /// Call once per frame when the game owns the three band envelopes.
        /// </summary>
        public bool SetBandFrame(float bass, float mid, float high) =>
            Drive(new Vector3(bass, mid, high), 0, 0, update: UpdateKind.BandFrame);

        /// <summary>One main-thread event, or a UnityEvent with a normalized strength.</summary>
        public void Hit(float strength) => Drive(default, strength, 0);

        /// <summary>
        /// Use the game's clock for scheduled beats. Call once at or after the marker.
        /// Pass real elapsed seconds since the marker, matching the unscaled
        /// release. Use SetFrame if the game controls the entire time envelope.
        /// Future or invalid markers are not consumed.
        /// </summary>
        public bool HitAt(float strength, double ageSeconds)
        {
            if (!float.IsFinite(strength) || strength <= 0 || !double.IsFinite(ageSeconds) || ageSeconds < 0)
                return false;
            return Drive(default, strength, ageSeconds);
        }

        private enum UpdateKind { Peak, Frame, BandFrame }

        private bool Drive(Vector3 levels, float hit, double age, double bandAge = 0,
            UpdateKind update = UpdateKind.Peak)
        {
            if (!isActiveAndEnabled || !scan || paused) return false;
            if (LostTarget)
            {
                Clear();
                return false;
            }
            double now = Time.unscaledTimeAsDouble;
            if (update == UpdateKind.BandFrame)
            {
                envelope.Step(now, bandHalfLife, beatHalfLife);
                envelope.Replace(now, levels, envelope.Beat);
            }
            else if (update == UpdateKind.Frame) envelope.Replace(now, levels, hit);
            else envelope.Step(now, bandHalfLife, beatHalfLife, levels, hit, age, bandAge);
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

        private Vector3 Point => focus ? focus.position : transform.position;

        // A game can move the target or disarm motion before Update.
        // Querying readiness must neither publish values nor advance time.
        internal QuestLocalPulse CurrentPulse => paused || LostTarget ? default : PulseAt(Point);

        private QuestLocalPulse PulseAt(Vector3 point) =>
            motion != 0 && pulseRadius > 0
                ? new QuestLocalPulse(transform.InverseTransformPoint(point), pulseRadius,
                    motion * Mathf.Max(Beat, Bands.x))
                : default;

        // Rebinding never advances the envelopes or consumes a marker.
        internal void BindToPose()
        {
            if (LostTarget)
            {
                Clear();
                return;
            }
            Vector3 point = Point;
            scan.QuestColor = colorRadius == 0f
                ? QuestSplatColor.Global(linearColor, mix)
                : QuestSplatColor.Spot(point, colorRadius, linearColor, mix);
            scan.QuestPulse = PulseAt(point);
        }

        /// <summary>Clear a previous track, seek or pause. Keep the movement envelope ready.</summary>
        public void ResetSignals()
        {
            unchecked { ResetVersion++; }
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
