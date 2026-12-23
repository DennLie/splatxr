using UnityEngine;

namespace SplatXR.Samples
{
    /// <summary>
    /// Attach to the dedicated Pulse group. Supply an AudioSource for a level
    /// follower, or leave it empty and call SetLevel on the main thread.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    [DisallowMultipleComponent, RequireComponent(typeof(MeshRenderer))]
    public sealed class SplatAudioPulse : MonoBehaviour
    {
        [Tooltip("Optional. If empty, drive SetLevel(float) from an existing controller.")]
        public AudioSource source;
        [Tooltip("Optional. This component owns the backdrop intensity while enabled.")]
        public QuestDepthBackdrop backdrop;
        [Range(0, 1)] public float backdropLift = .12f;
        [Range(0, 2)] public float peak = 1.6f;
        [Min(.01f)] public float sensitivity = 4;
        [Range(0, .2f)] public float noiseFloor = .005f;
        [Min(0)] public float attackSeconds = .018f;
        [Min(0)] public float releaseSeconds = .13f;

        public float Level { get; private set; }

        static readonly int Active = Shader.PropertyToID("_EffectActive");
        static readonly int Phase = Shader.PropertyToID("_EffectTime");
        static readonly int Amplitude = Shader.PropertyToID("_InflationIntensity");
        readonly float[] samples = new float[512];
        MeshRenderer target;
        Material original, instance;
        QuestDepthBackdrop controlled;
        float baseline;
        bool following;

        void OnEnable()
        {
            target = GetComponent<MeshRenderer>();
            original = target.sharedMaterial;
            if (!original || !original.shader || original.shader.name != "SplatXR/SplatEffectPulse")
            {
                Debug.LogWarning("Assign SplatXR/SplatEffectPulse to this group's MeshRenderer first.", this);
                enabled = false;
                return;
            }

            // Do not write to a shared material or allocate a material per frame.
            instance = new Material(original) { hideFlags = HideFlags.DontSave };
            instance.SetFloat(Amplitude, Mathf.Clamp(peak, 0, 2));
            target.sharedMaterial = instance;
            SetLevel(0);
        }

        public void SetLevel(float value)
        {
            if (!instance || !isActiveAndEnabled) return;
            if (!target || target.sharedMaterial != instance)
            {
                enabled = false;
                return;
            }
            Level = float.IsNaN(value) || float.IsInfinity(value) ? 0 : Mathf.Clamp01(value);

            // Pulse uses sin(2*pi*phase). Keep the culling envelope fixed and
            // stay on the rising quarter-wave. Idle restores the original opacity.
            instance.SetFloat(Phase, Mathf.Asin(Level) / (2 * Mathf.PI));
            instance.SetFloat(Active, Level > 0 ? 1 : 0);

            if (controlled != backdrop)
            {
                if (controlled) controlled.Intensity = baseline;
                controlled = backdrop;
                if (controlled) baseline = controlled.Intensity;
            }
            if (controlled) controlled.SetIntensity(baseline * (1 + Level * Mathf.Clamp01(backdropLift)));
        }

        // Calculate channel energy before any stereo combination so opposite
        // polarities cannot cancel. The buffer is reused on the main thread.
        static float Energy(float[] data)
        {
            float sum = 0;
            for (int i = 0; i < data.Length; ++i) sum += data[i] * data[i];
            return sum / data.Length;
        }

        void Update()
        {
            if (!target || target.sharedMaterial != instance)
            {
                enabled = false;
                return;
            }
            if (!source && !following) return;
            float rms = 0;
            if (source && source.isActiveAndEnabled && source.isPlaying)
            {
                source.GetOutputData(samples, 0);
                float energy = Energy(samples);
                if (source.clip && source.clip.channels >= 2 && AudioSettings.speakerMode != AudioSpeakerMode.Mono)
                {
                    source.GetOutputData(samples, 1);
                    energy = .5f * (energy + Energy(samples));
                }
                rms = Mathf.Sqrt(energy);
            }
            float goal = Mathf.Clamp01((rms - noiseFloor) * sensitivity);
            float seconds = goal > Level ? attackSeconds : releaseSeconds;
            float t = seconds > 0 ? 1 - Mathf.Exp(-Time.unscaledDeltaTime / seconds) : 1;
            float next = Mathf.Lerp(Level, goal, t);
            if (next < .001f) next = 0;
            following = source || next > 0;
            SetLevel(next);
        }

        void OnDisable()
        {
            if (controlled) controlled.Intensity = baseline;
            if (instance)
            {
                if (target && target.sharedMaterial == instance) target.sharedMaterial = original;
                Destroy(instance);
            }
            controlled = null;
            instance = original = null;
            Level = 0;
            following = false;
        }
    }
}
