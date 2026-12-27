using SplatXR;
using UnityEngine;

/// <summary>
/// Optional, silent accompaniment to ScanSignalDemo.Sample. Evaluate on
/// the same absolute clock, then pass the result to SetWaveFrame.
/// No stored phase, event queue, extra material or playback component.
/// </summary>
public static class ScanLightDemo
{
    // Distance and time are separate. Doubling display rate must not
    // change the position or brightness at a given moment in the song.
    public static QuestLightWave Sample(double elapsed, Vector3 anchor, float size = 1f)
    {
        if (!double.IsFinite(elapsed) || elapsed < 0 || !float.IsFinite(size) || size <= 0f)
            return default;
        double t = elapsed % ScanSignalDemo.Duration;
        if (t >= 11) return default;
        float phase = (float)(t % 1);
        if (t < 3)
        {
            // The first three seconds follow the isolated game bands.
            var bands = ScanSignalDemo.Sample(t);
            float peak = Mathf.Max(bands.Bass, Mathf.Max(bands.Mid, bands.High));
            Vector3 hue = t < 1 ? new Vector3(.02f, .52f, 1f)
                : t < 2 ? new Vector3(.12f, 1f, .40f) : new Vector3(1f, .21f, .025f);
            var point = anchor + new Vector3((phase - .5f) * 2.8f, -.3f, 0) * size;
            return QuestLightWave.Band(point, new Vector3(1, .32f, 0), .32f * size, hue, peak);
        }
        // Every second beat in the demo starts a new wave. End the last
        // one before the next start, including when seeking across a cut.
        float gain = Smooth(phase * 12) * Smooth((1f - phase) * 4);
        if (t < 6)
            return QuestLightWave.Shell(anchor, phase * 2.15f * size, .31f * size,
                new Vector3(1f, .21f, .025f), gain);
        if (t < 9)
            return QuestLightWave.Ring(anchor - Vector3.up * (.55f * size),
                phase * 2.3f * size, .34f * size, 1.15f * size, new Vector3(.015f, .94f, .85f), gain);
        var center = anchor + Vector3.up * ((2.65f * phase - 1.45f) * size);
        return QuestLightWave.Band(center, new Vector3(-.2f, 1f, 0), .26f * size,
            new Vector3(.96f, .055f, .66f), gain);
    }

    private static float Smooth(float value)
    {
        float t = Mathf.Clamp01(value);
        return t * t * (3 - 2 * t);
    }
}
