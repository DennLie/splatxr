using SplatXR;
using UnityEngine;

/// <summary>
/// Optional, sole writer for one SplatAudioResponse. Select Sequence to test
/// without audio, then select Game and submit the four real levels each frame.
/// The renderer and the game keep ownership of the focus, magnitude and colors.
/// </summary>
[DefaultExecutionOrder(-40), DisallowMultipleComponent, RequireComponent(typeof(SplatAudioResponse))]
public sealed class ScanSignalSimulator : MonoBehaviour
{
    [SerializeField] private ScanSignalDemo.Program source;
    private SplatAudioResponse response;
    private ScanSignalDemo.Program activeSource;
    private SplatAudioResponse.ColorSignals previousColor;
    private SplatAudioResponse.MotionSignal previousMotion;
    private double start;
    private bool suspended, unfocused, routed;
    private ScanSignalDemo.Writer writer;

    public ScanSignalDemo.Program Source
    {
        get => source;
        set
        {
            source = value;
            SyncSource();
        }
    }

    private void OnEnable()
    {
        suspended = false;
        // A headless replay has no window to focus. Explicit pause and
        // focus messages still clear input in every environment.
        unfocused = !Application.isBatchMode && !Application.isFocused;
        response = GetComponent<SplatAudioResponse>();
        if (!response) return;
        previousColor = response.colorFrom;
        previousMotion = response.motionFrom;
        ScanSignalSetup.MusicColorsAndHitMotion(response);
        routed = true;
        Restart();
    }

    public void Restart()
    {
        if (!routed) return;
        activeSource = source;
        writer = default;
        start = Time.unscaledTimeAsDouble;
        if (response) response.ResetSignals();
    }

    private void SyncSource()
    {
        if (activeSource != source) Restart();
    }

    private bool CanWrite => routed && !suspended && !unfocused && isActiveAndEnabled &&
        response && response.CanAcceptSignals;

    /// <summary>Send the game's current normalized levels on the main thread.</summary>
    public bool SubmitGameFrame(float low, float mid, float high, float beat)
    {
        SyncSource();
        return source == ScanSignalDemo.Program.Game && CanWrite &&
            response.SetFrame(low, mid, high, beat);
    }

    /// <summary>Evaluate a test frame directly. Automatic playback uses unscaled time.</summary>
    public bool SampleAt(double seconds)
    {
        SyncSource();
        if (source == ScanSignalDemo.Program.Game || !CanWrite) return false;
        var values = ScanSignalDemo.Sample(seconds, source);
        Vector3 center = response.focus ? transform.InverseTransformPoint(response.focus.position) : Vector3.zero;
        return writer.Apply(response, center, values);
    }

    private void Update()
    {
        SyncSource();
        if (source != ScanSignalDemo.Program.Game) SampleAt(Time.unscaledTimeAsDouble - start);
    }

    private void OnApplicationPause(bool paused)
    {
        if (suspended == paused) return;
        suspended = paused;
        Restart();
    }

    private void OnApplicationFocus(bool focused)
    {
        if (unfocused == !focused) return;
        unfocused = !focused;
        Restart();
    }

    private void OnDisable()
    {
        if (routed && response)
        {
            response.colorFrom = previousColor;
            response.motionFrom = previousMotion;
            response.ResetSignals();
        }
        writer = default;
        routed = false;
        response = null;
    }
}
