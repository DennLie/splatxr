// Optional Unity adapter. Place on the game's own dedicated music AudioSource.
using System.Threading;
using UnityEngine;
using Clock = System.Diagnostics.Stopwatch;

namespace SplatXR.GameInput
{
    [DefaultExecutionOrder(-40), DisallowMultipleComponent, RequireComponent(typeof(AudioSource))]
    public sealed class SplatMusicInput : MonoBehaviour
    {
        [Tooltip("SplatAudioResponse on the scan. Use one band writer per response.")]
        public SplatAudioResponse response;
        [Tooltip("RMS level mapped to 1 in the low, middle and high bands.")]
        public Vector3 fullScale = new Vector3(.20f, .12f, .06f);
        [Min(0), Tooltip("RMS at or below this value produces no new response.")]
        public float noiseFloor = .001f;

        public int DroppedPackets => Volatile.Read(ref meter)?.Dropped ?? 0;
        public int RejectedBlocks => Volatile.Read(ref meter)?.Rejected ?? 0;

        AudioSource source;
        AudioClip boundClip;
        SplatAudioResponse bound;
        SplatBandMeter meter;
        Transform boundFocus;
        uint boundVersion;
        Playback playback;
        bool paused, unfocused, hadPlayback;
        int configuration, boundConfiguration;
        static readonly double TickSeconds = 1.0 / Clock.Frequency;

        void OnEnable()
        {
            source = GetComponent<AudioSource>();
            AudioSettings.OnAudioConfigurationChanged += OnAudioConfigurationChanged;
            Prepare(false);
        }

        void OnDisable()
        {
            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
            Release();
        }

        void OnAudioConfigurationChanged(bool deviceChanged)
        {
            Interlocked.Increment(ref configuration);
            Volatile.Write(ref meter, null);
        }

        void OnApplicationPause(bool value)
        {
            if (paused == value) return;
            paused = value;
            if (value) Release();
            else Prepare(false);
        }

        void OnApplicationFocus(bool value)
        {
            if (unfocused == !value) return;
            unfocused = !value;
            if (!value) Release();
            else Prepare(false);
        }

        void Release()
        {
            Volatile.Write(ref meter, null);
            // The next target must not inherit energy already sent to the
            // previous one. A new game revision may own a different frame.
            if (playback.Active && bound && boundVersion == bound.ResetVersion)
                bound.SetBandFrame(0, 0, 0);
            hadPlayback = false;
            playback = default;
            boundFocus = null;
            bound = null;
            boundClip = null;
        }

        bool Available() => isActiveAndEnabled && !paused && !unfocused &&
            source && source.isActiveAndEnabled && !source.mute && source.volume > 0 &&
            (!AudioListener.pause || source.ignoreListenerPause) &&
            response && response.isActiveAndEnabled;

        bool Prepare(bool reset)
        {
            Release();
            if (!Available()) return false;
            boundConfiguration = Volatile.Read(ref configuration);
            int hz = AudioSettings.outputSampleRate;
            if (hz < 8000 || hz > 192000) return false;
            if (reset) response.ResetSignals();
            bound = response;
            boundFocus = response.focus;
            boundVersion = response.ResetVersion;
            hadPlayback = source.isPlaying && !source.isVirtual;
            boundClip = source.clip;
            Volatile.Write(ref meter, new SplatBandMeter(hz));
            return true;
        }

        /// <summary>
        /// Main thread only. Call immediately before playing a new track or
        /// seeking. Explicitly resets all four player-controlled levels.
        /// </summary>
        public bool ResetTrack() => Prepare(true);

        /// <summary>
        /// Discard previous buffers before Play or UnPause without clearing
        /// gameplay hits. Call after setting the clip and unmuting the source.
        /// </summary>
        public bool PreparePlayback() => Prepare(false);

        // Audio thread. Never change or retain the buffer. A callback in flight
        // during a reset can only write to its abandoned meter instance.
        void OnAudioFilterRead(float[] data, int channels)
        {
            var active = Volatile.Read(ref meter);
            if (active != null)
                active.Process(data, channels, Clock.GetTimestamp() * TickSeconds);
        }

        void Update()
        {
            if (!Available())
            {
                Release();
                return;
            }
            var active = Volatile.Read(ref meter);
            if (active == null || bound != response || source.clip != boundClip ||
                !ReferenceEquals(boundFocus, response.focus) ||
                boundVersion != response.ResetVersion ||
                boundConfiguration != Volatile.Read(ref configuration))
            {
                Prepare(false);
                return;
            }
            // Drop old packets once at the pause boundary. Leave the new
            // meter armed so the first callback after UnPause can be read.
            if (!source.isPlaying || source.isVirtual)
            {
                if (hadPlayback) Prepare(false);
                return;
            }
            hadPlayback = true;
            playback.Apply(active, response, fullScale, noiseFloor, Clock.GetTimestamp() * TickSeconds);
        }

        static float Level(float signal, float ceiling, float gate, double age, float decay)
        {
            if (age > .25 || !double.IsFinite(age) || !float.IsFinite(ceiling) ||
                ceiling <= gate || signal <= gate || !float.IsFinite(signal)) return 0;
            float peak = Mathf.Clamp01((signal-gate) / (ceiling-gate));
            return peak * Mathf.Exp(decay * (float)System.Math.Max(0,age));
        }

        // Use the callback clock for the entire band envelope. A frame's
        // unscaled game time can be well behind the audio thread on a stall.
        internal struct Playback
        {
            Vector3 levels;
            double last;

            internal bool Active => levels.sqrMagnitude > 0;
            static float Audible(float value) => value >= .001f ? value : 0;

            internal bool Apply(SplatBandMeter input, SplatAudioResponse target,
                Vector3 reference, float gate, double now)
            {
                bool valid = target && target.isActiveAndEnabled && double.IsFinite(now) &&
                    float.IsFinite(target.bandHalfLife) && target.bandHalfLife > 0 &&
                    float.IsFinite(gate) && gate >= 0;
                float decay = valid ? -.69314718f / Mathf.Clamp(target.bandHalfLife, .01f, 1f) : 0;
                bool wasActive = Active;
                if (valid && now >= last)
                    levels *= Mathf.Exp(decay * (float)(now-last));
                else levels = default;
                last = now;
                // Honor both elapsed wall time and the samples processed since
                // each packet, even when callbacks arrive in quick succession.
                for (int i=0; i<64 && input.TryTake(out var sample, out double lag); ++i)
                {
                    if (!valid) continue;
                    levels.x = Mathf.Max(levels.x, Level(sample.Low, reference.x, gate, now-sample.BassTime+lag, decay));
                    levels.y = Mathf.Max(levels.y, Level(sample.Mid, reference.y, gate, now-sample.DetailTime+lag, decay));
                    levels.z = Mathf.Max(levels.z, Level(sample.High, reference.z, gate, now-sample.DetailTime+lag, decay));
                }
                levels = new Vector3(Audible(levels.x), Audible(levels.y), Audible(levels.z));
                if (!valid)
                {
                    if (wasActive && target) target.SetBandFrame(0, 0, 0);
                    return false;
                }
                if (!wasActive && !Active) return false;
                if (target.SetBandFrame(levels.x, levels.y, levels.z)) return true;
                this = default;
                return false;
            }
        }
    }
}
