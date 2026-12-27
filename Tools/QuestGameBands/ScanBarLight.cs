using SplatXR;
using UnityEngine;

/// <summary>
/// Optional game-side example. Sample an existing four-beat bar clock.
/// No player, audio analysis, controller input or additional Update.
/// </summary>
public static class ScanBarLight
{
    public enum Pattern { Off, Shell, Ring, Sweep }

    /// <summary>
    /// Use the same bar number and phase for both eyes. Zero is the first
    /// bar. Center and dimensions are in local scan units after material scale.
    /// For Ring, place center at the intended height. For Sweep, specify a
    /// nonzero travel direction. Send the result once via SetWaveFrame.
    /// </summary>
    public static QuestLightWave Sample(Pattern pattern, long bar, float barPhase,
        Vector3 center, Vector3 linearRgb, float strength, int beatsPerWave = 2,
        float size = 1f, Vector3 sweepNormal = default)
    {
        if (bar < 0 || !(barPhase >= 0f && barPhase <= 1f) ||
            !(strength > 0f) || !float.IsFinite(strength) ||
            !(size > 0f) || !float.IsFinite(size))
            return default;

        // Only parity matters for a two-bar cycle. Keep long song positions
        // out of float arithmetic. A seek needs no replay of prior events.
        float t;
        switch (beatsPerWave)
        {
            case 1:
            case 2:
            case 4:
                float phase = barPhase * (4 / beatsPerWave);
                t = phase - Mathf.Floor(phase);
                break;
            case 8:
                t = ((bar & 1L) + barPhase) * .5f;
                break;
            default:
                return default;
        }
        // Keep the front dark when wrapping to its origin.
        float gain = Mathf.Clamp01(strength) * Smooth(8f * t) * Smooth(4f * (1f - t));
        if (!(gain > 0f)) return default;
        switch (pattern)
        {
            case Pattern.Shell:
                return QuestLightWave.Shell(center, 2.15f * t * size, .31f * size, linearRgb, gain);
            case Pattern.Ring:
                return QuestLightWave.Ring(center, 2.3f * t * size, .34f * size, 1.15f * size, linearRgb, gain);
            case Pattern.Sweep:
                float square = sweepNormal.sqrMagnitude;
                if (!(square > 1e-10f) || !float.IsFinite(square)) return default;
                Vector3 normal = sweepNormal / Mathf.Sqrt(square);
                Vector3 point = center + normal * ((t - .5f) * 2.8f * size);
                return QuestLightWave.Band(point, normal, .30f * size, linearRgb, gain);
            default:
                return default;
        }
    }

    private static float Smooth(float value)
    {
        float t = Mathf.Clamp01(value);
        return t * t * (3f - 2f * t);
    }
}
