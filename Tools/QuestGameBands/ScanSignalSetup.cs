using SplatXR;

/// <summary>Game-side sample. Call from the main thread before the scan is drawn.</summary>
public static class ScanSignalSetup
{
    // Call once when connecting the game. Keep focus and radius under game control.
    public static void MusicColorsAndHitMotion(SplatAudioResponse response)
    {
        response.motionFrom = SplatAudioResponse.MotionSignal.Beat;
        response.colorFrom = SplatAudioResponse.ColorSignals.Bass
                           | SplatAudioResponse.ColorSignals.Mid
                           | SplatAudioResponse.ColorSignals.High;
    }

    // An optional curve for known beat markers. Supply age in seconds on the
    // same game clock as the music. Zero before onset and after release.
    public static float HitLevel(double ageSeconds, float strength)
    {
        if (!(ageSeconds > 0 && ageSeconds < .125) || !float.IsFinite(strength) || strength <= 0f)
            return 0f;
        double t = ageSeconds <= .050 ? ageSeconds / .050 : (.125 - ageSeconds) / .075;
        return (strength < 1f ? strength : 1f) * (float)(t * t * (3 - 2 * t));
    }

    // Prefer absolute times on a song clock. At the exact end, subtracting
    // the start can round the age down and leave an invisible active pulse.
    public static float HitLevelAt(double now, double start, float strength)
    {
        if (!(now > start && now < start + .125)) return 0f;
        return HitLevel(now - start, strength);
    }

    // This path owns all four levels. Do not mix it with another input writer.
    // Send the band's current levels every update, also after a hit has ended.
    public static bool SongFrame(SplatAudioResponse response, float low, float mid, float high,
        double currentSongTime, double lastHitTime, float strength)
    {
        return response && response.SetFrame(low, mid, high,
            HitLevelAt(currentSongTime, lastHitTime, strength));
    }
}
