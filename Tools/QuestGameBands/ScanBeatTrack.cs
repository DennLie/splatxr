using System;
using SplatXR;
using UnityEngine;

/// <summary>
/// Optional, silent game-side sample. Construct once per timeline. Either
/// dispatch timed hits to the existing envelope or sample a curve each frame.
/// Never use the schedule to decide whether a gameplay collision occurred.
/// </summary>
public sealed class ScanBeatTrack
{
    public readonly struct Cue
    {
        public readonly double Seconds;
        public readonly float Strength;

        public Cue(double seconds, float strength = 1f)
        {
            Seconds = seconds;
            Strength = strength;
        }
    }

    private readonly Cue[] cues;
    private SplatAudioResponse target;
    private Transform focus;
    private uint reset;
    private double lastTime;

    /// <summary>First unconsumed hit. Save this index before resuming the same track.</summary>
    public int NextIndex { get; private set; }

    /// <summary>Supply finite, nondecreasing times and strengths in (0, 1].</summary>
    public ScanBeatTrack(params Cue[] markers)
    {
        if (markers == null) throw new ArgumentNullException(nameof(markers));
        cues = (Cue[])markers.Clone();
        double previous = double.NegativeInfinity;
        foreach (var cue in cues)
        {
            if (!double.IsFinite(cue.Seconds) || cue.Seconds < previous ||
                !(cue.Strength > 0f && cue.Strength <= 1f))
                throw new ArgumentException("Expected sorted finite times and strengths in (0, 1].", nameof(markers));
            previous = cue.Seconds;
        }
    }

    /// <summary>Find a new starting point after a seek or a loop.</summary>
    public int FirstAtOrAfter(double seconds)
    {
        if (!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        int lo = 0, hi = cues.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (cues[mid].Seconds < seconds) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>Bind the hit stream on the main thread after setting the focus and resetting the response.</summary>
    public bool Arm(SplatAudioResponse response, int firstIndex = 0)
    {
        Stop();
        if (!response || !response.CanAcceptSignals || firstIndex < 0 || firstIndex > cues.Length)
            return false;
        target = response;
        focus = target.focus;
        reset = target.ResetVersion;
        NextIndex = firstIndex;
        lastTime = double.NegativeInfinity;
        return true;
    }

    /// <summary>Release the target. Leave the game-owned bands and any earlier hit untouched.</summary>
    public void Stop()
    {
        target = null;
        focus = null;
    }

    /// <summary>
    /// Call once per frame on the main thread before rendering. Use one real-time
    /// clock in seconds for both the markers and now. Positive lead advances the
    /// visual cue. Optional early allowance may advance it further by that amount.
    /// On false the stream is disarmed. Fix the cause and arm it explicitly.
    /// </summary>
    public bool Dispatch(double now, double leadSeconds = 0, double earlySeconds = 0)
    {
        double display = now + leadSeconds;
        if (!target || !target.CanAcceptSignals || reset != target.ResetVersion ||
            !ReferenceEquals(target.focus, focus) ||
            !double.IsFinite(display) || now < lastTime ||
            !double.IsFinite(earlySeconds) || earlySeconds < 0)
        {
            Stop();
            return false;
        }

        lastTime = now;
        while (NextIndex < cues.Length)
        {
            var cue = cues[NextIndex];
            // Compare clock readings against the deadline. Subtracting
            // nearly equal readings first can miss the allowed frame.
            double deadline = cue.Seconds - leadSeconds;
            if (now < deadline - earlySeconds) break;
            double age = now - deadline;
            if (!target.HitAt(cue.Strength, Math.Max(0, age)))
            {
                Stop();
                return false;
            }
            NextIndex++;
        }
        return true;
    }

    /// <summary>
    /// Alternative for a game owning all four levels. Return the strongest
    /// overlapping curve with its peak on the marker. Times are song seconds,
    /// lead is in real seconds, and rate is song seconds per real second.
    /// Stateless. Does not advance the hit cursor or write to the renderer.
    /// </summary>
    public float PeakLevel(double songSeconds, double leadSeconds = 0, double rate = 1)
    {
        double advance = leadSeconds * rate;
        double at = songSeconds + advance;
        if (!double.IsFinite(at) || !(rate > 0)) return 0f;
        float peak = 0f;
        for (int i = FirstAtOrAfter(at - .075); i < cues.Length; i++)
        {
            // Compare in the caller's clock before subtracting near-equal
            // values. A tiny nonzero tail would keep motion enabled.
            double marker = cues[i].Seconds - advance;
            if (songSeconds <= marker - .050) break;
            if (songSeconds >= marker + .075) continue;
            double age = (songSeconds - marker) + .050;
            peak = Math.Max(peak, ScanSignalSetup.HitLevel(age, cues[i].Strength));
        }
        return peak;
    }
}
