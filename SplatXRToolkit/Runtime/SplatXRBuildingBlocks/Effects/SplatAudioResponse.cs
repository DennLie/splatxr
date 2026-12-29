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
        /// <summary>Choose which game signal drives the signed displacement.</summary>
        public enum MotionSignal { BassOrBeat = 0, Beat = 1, Bass = 2, Mid = 3, High = 4 }

        /// <summary>Select levels to mix in linear light. Other levels remain available to motion.</summary>
        [System.Flags]
        public enum ColorSignals
        {
            None = 0, Bass = 1, Mid = 2, High = 4, Beat = 8,
            All = Bass | Mid | High | Beat
        }

        [Tooltip("Only these levels contribute to tint hue and intensity.")]
        public ColorSignals colorFrom = ColorSignals.All;
        [Tooltip("Choose Beat to keep hits distinct even when the bass stays loud.")]
        public MotionSignal motionFrom = MotionSignal.BassOrBeat;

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
        [Tooltip("Turn a fully visible, uniformly scaled region around its direction to the shared ordering eye.")]
        public bool twist;
        [Range(-1, 1), Tooltip("Negative values contract a radial pulse or reverse the local twist.")]
        public float motion = .4f;
        [Range(.01f, 1f), Tooltip("Seconds for a band to fall to half strength without new input.")]
        public float bandHalfLife = .07f;
        [Range(.01f, 1f)] public float beatHalfLife = .085f;

        public Vector3 Bands => envelope.Bands;
        public float Beat => envelope.Beat;

        /// <summary>
        /// True when this component can receive a well-formed signal now.
        /// This main-thread check does not change the envelopes, wait for a
        /// visible frame or guarantee that the scan is ready to animate.
        /// </summary>
        public bool CanAcceptSignals => isActiveAndEnabled && scan && !paused && !LostTarget;

        /// <summary>
        /// Changes on reset, including reactivation and app pause or resume.
        /// Compare for equality on the main thread to discard queued old input.
        /// </summary>
        public uint ResetVersion { get; private set; }

        private BaseRendererSplatXR scan;
        private Envelope envelope;
        private bool paused;
        private bool hasPulseFrame;
        private int pulseFrame;
        private QuestLocalPulse firstHit, secondHit;
        private QuestLightWave light;
        private int lightFrame;
        private QuestSplatField field;
        private int fieldFrame;

        // A game can rebind the same palette for several cameras in one frame.
        // Compare components exactly, including small changes close to grey.
        private struct Swatch
        {
            private Color source;
            private Color linear;

            internal Color Read(Color value)
            {
                if (!source.Equals(value))
                {
                    source = value;
                    linear = value.linear;
                }
                return linear;
            }
        }

        private Swatch bassSwatch, midSwatch, highSwatch, beatSwatch;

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

        /// <summary>
        /// Add a light to the current Unity frame. The game samples its own
        /// clock and supplies an absolute wave position before drawing.
        /// This layer is independent of SetFrame, Hit and SetPulseFrame.
        /// Last write wins. Default clears the light immediately. True means
        /// accepted, not necessarily drawn. See QuestSubmission.GameWave.
        /// </summary>
        public bool SetWaveFrame(QuestLightWave wave)
        {
            if (!AcceptInput()) return false;
            light = wave;
            lightFrame = Time.frameCount;
            BindToPose();
            return true;
        }

        /// <summary>
        /// Add a room or object field for this Unity frame. The last call wins.
        /// Radial hits and the light wave can coexist with a field. A nonzero local twist
        /// takes precedence. Check QuestSubmission.GameField after drawing.
        /// </summary>
        public bool SetFieldFrame(QuestSplatField value)
        {
            if (!AcceptInput()) return false;
            field = value;
            fieldFrame = Time.frameCount;
            BindToPose();
            return true;
        }

        /// <summary>
        /// Submit one complete mix, replacing previous bands, tint, field, wave
        /// and hand overrides. Two radial hits share the displacement limit.
        /// A twist is rejected without replacing the current frame.
        /// </summary>
        public bool SetMixFrame(in QuestMixFrame frame, QuestLocalPulse first = default,
            QuestLocalPulse second = default)
        {
            if (!AcceptInput() || !QuestLocalPulse.MixPair(ref first, ref second, frame.HandGain))
                return false;
            envelope = default;
            field = frame.Field;
            light = frame.Wave;
            if (!field.Active && (light.Active || first.Armed))
                field = QuestSplatField.Guard(frame.Quiet);
            fieldFrame = lightFrame = pulseFrame = Time.frameCount;
            hasPulseFrame = true;
            firstHit = first;
            secondHit = second;
            BindToPose();
            return true;
        }

        private bool AcceptInput()
        {
            if (!isActiveAndEnabled || !scan || paused) return false;
            if (!LostTarget) return true;
            Clear();
            return false;
        }

        private enum UpdateKind { Peak, Frame, BandFrame }

        private bool Drive(Vector3 levels, float hit, double age, double bandAge = 0,
            UpdateKind update = UpdateKind.Peak)
        {
            if (!AcceptInput()) return false;
            double now = Time.unscaledTimeAsDouble;
            if (update == UpdateKind.BandFrame)
            {
                envelope.Step(now, bandHalfLife, beatHalfLife);
                envelope.Replace(now, levels, envelope.Beat);
            }
            else if (update == UpdateKind.Frame) envelope.Replace(now, levels, hit);
            else envelope.Step(now, bandHalfLife, beatHalfLife, levels, hit, age, bandAge);
            BindToPose();
            return true;
        }

        private QuestSplatColor ColorAt(Vector3 point)
        {
            if (!(colorMix > 0) || colorFrom == ColorSignals.None) return default;
            float bass = (colorFrom & ColorSignals.Bass) != 0 ? Bands.x : 0f;
            float mid = (colorFrom & ColorSignals.Mid) != 0 ? Bands.y : 0f;
            float high = (colorFrom & ColorSignals.High) != 0 ? Bands.z : 0f;
            float hit = (colorFrom & ColorSignals.Beat) != 0 ? Beat : 0f;
            float peak = Mathf.Max(hit, Mathf.Max(bass, Mathf.Max(mid, high)));
            if (!(peak > 0)) return default;

            Color palette = default;
            if (bass > 0) palette += bassSwatch.Read(bassColor) * bass;
            if (mid > 0) palette += midSwatch.Read(midColor) * mid;
            if (high > 0) palette += highSwatch.Read(highColor) * high;
            if (hit > 0) palette += beatSwatch.Read(beatColor) * hit;
            palette /= bass + mid + high + hit;
            var linear = new Vector3(palette.r, palette.g, palette.b);
            return colorRadius == 0f
                ? QuestSplatColor.Global(linear, peak * colorMix)
                : QuestSplatColor.Spot(point, colorRadius, linear, peak * colorMix);
        }

        private float MotionLevel => motionFrom switch
        {
            MotionSignal.BassOrBeat => Mathf.Max(Beat, Bands.x),
            MotionSignal.Beat => Beat,
            MotionSignal.Bass => Bands.x,
            MotionSignal.Mid => Bands.y,
            MotionSignal.High => Bands.z,
            _ => 0f
        };

        /// <summary>
        /// Override movement for this Unity frame with up to two radial hits
        /// in scan-local space, after material scale. Call before drawing.
        /// Music color and the normal envelopes keep running independently.
        /// Use at most half strength per hit to guarantee the shared bounds.
        /// A rejected pair on a valid target retains the previous frame input.
        /// A true result confirms receipt, even while the renderer is loading.
        /// Check QuestPulseReady after drawing. Send default to silence
        /// motion for the frame. The usual motion source resumes next frame.
        /// </summary>
        public bool SetPulseFrame(QuestLocalPulse first, QuestLocalPulse second = default)
        {
            if (!AcceptInput() || !QuestLocalPulse.TryPair(ref first, ref second)) return false;
            pulseFrame = Time.frameCount;
            hasPulseFrame = true;
            firstHit = first;
            secondHit = second;
            BindToPose();
            return true;
        }

        private bool PulseFrameActive => hasPulseFrame && pulseFrame == Time.frameCount;
        internal QuestLocalPulse CurrentSecondPulse =>
            PulseFrameActive && !paused && !LostTarget ? secondHit : default;

        // Preserve the usual selection footprint while a one-frame hand
        // override is active. The renderer still tests each real hit separately.
        internal QuestLocalPulse CurrentPulseRegion =>
            PulseFrameActive && !twist && !paused && !LostTarget ? PulseAt(Point) : default;

        private Vector3 Point => focus ? focus.position : transform.position;

        // A game can move the target or disarm motion before Update.
        // Querying readiness must neither publish values nor advance time.
        internal QuestLocalPulse CurrentPulse =>
            paused || LostTarget ? default : PulseFrameActive ? firstHit : PulseAt(Point);

        private QuestLocalPulse PulseAt(Vector3 point) =>
            motion != 0 && pulseRadius > 0
                ? (twist
                    ? QuestLocalPulse.Twist(transform.InverseTransformPoint(point), pulseRadius, motion * MotionLevel)
                    : new QuestLocalPulse(transform.InverseTransformPoint(point), pulseRadius, motion * MotionLevel))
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
            if (light.Active && lightFrame != Time.frameCount) light = default;
            if (field.Active && fieldFrame != Time.frameCount) field = default;
            var color = ColorAt(point);
            if (light.Active) color = color.WithWave(light);
            scan.QuestColor = field.Active ? color.WithField(field) : color;
            hasPulseFrame = PulseFrameActive;
            scan.QuestPulse = hasPulseFrame ? firstHit : PulseAt(point);
        }

        /// <summary>Clear a previous track, seek or pause. Keep the movement envelope ready.</summary>
        public void ResetSignals()
        {
            unchecked { ResetVersion++; }
            hasPulseFrame = false;
            light = default;
            field = default;
            envelope = default;
            if (isActiveAndEnabled && scan) BindToPose();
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
            hasPulseFrame = false;
            light = default;
            field = default;
            envelope = default;
            if (!scan) return;
            scan.QuestColor = default;
            scan.QuestPulse = default;
        }
    }
}
