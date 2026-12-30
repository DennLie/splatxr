using System;
using System.Diagnostics;

namespace SplatXR.GameInput
{
    // One immutable observation per capture, stamped on the process Stopwatch.
    // Increase Stream on a source switch, seek or analyser reset. Sample indices
    // are optional, but when supplied they must share one source timeline.
    public readonly struct GameAudio
    {
        public readonly long Stream, CaptureTicks, EventId, Bars, Sample, EventSample;
        public readonly double BarPhase;
        public readonly float Bass, Mid, High, Attack;

        public GameAudio(long stream, long captureTicks, long eventId, long bars, double barPhase,
            float bass, float mid, float high, float attack, long sample = -1, long eventSample = -1)
        {
            Stream = stream;
            CaptureTicks = captureTicks;
            EventId = eventId;
            Bars = bars;
            BarPhase = barPhase;
            Bass = bass;
            Mid = mid;
            High = high;
            Attack = attack;
            Sample = sample;
            EventSample = eventSample;
        }

        internal bool SamePayload(in GameAudio other) =>
            Stream == other.Stream && EventId == other.EventId &&
            Bars == other.Bars && BarPhase == other.BarPhase &&
            Bass == other.Bass && Mid == other.Mid && High == other.High && Attack == other.Attack &&
            Sample == other.Sample && EventSample == other.EventSample;
    }

    // Optional transport for this rendered frame. Capture timestamps and
    // onset IDs still come exclusively from the immutable audio observation.
    public readonly struct MusicPosition
    {
        public readonly long Bars;
        public readonly double BarPhase;
        public readonly bool Supplied;

        public MusicPosition(long bars, double barPhase)
        {
            Bars = bars;
            BarPhase = barPhase;
            Supplied = true;
        }

        internal bool Valid => Bars >= 0 && BarPhase >= 0 && BarPhase < 1;
        internal bool Before(in MusicPosition other) =>
            Bars < other.Bars || (Bars == other.Bars && BarPhase < other.BarPhase);
    }

    public readonly struct ScanSignal
    {
        public readonly bool Active, Fired;
        public readonly double Beat64;
        public readonly float Bass, Mid, High, Onset;

        internal ScanSignal(in GameAudio value, float onset, bool fired, in MusicPosition position)
        {
            Active = true;
            Fired = fired;
            Beat64 = 4.0 * ((position.Bars % 16) + position.BarPhase);
            Bass = value.Bass;
            Mid = value.Mid;
            High = value.High;
            Onset = onset;
        }
    }

    // One instance per input, consumed once before rendering both eyes.
    public sealed class AudioFeed
    {
        public static readonly long MaxAge = Stopwatch.Frequency / 4;
        const double TailSeconds = .12;
        GameAudio previous;
        MusicPosition displayed;
        long closedAt, lastRead, lastMove, lastObserved;
        // Quarantine isolated future packets without raising the valid clock
        // floor into the future. No per-frame allocations.
        readonly long[] future = new long[8];
        int nextFuture;
        public bool HasCapture { get; private set; }
        public GameAudio LastInput => HasCapture ? previous : default;
        float tail;

        static bool Unit(float value) => value >= 0f && value <= 1f;

        // Call on focus loss or pause even if the next Update will be skipped.
        public void Close(long now)
        {
            lastObserved = Math.Max(lastObserved, now);
            closedAt = lastObserved;
            HasCapture = false;
            tail = 0f;
        }

        // Reset the source counters, never the process time or admission fence.
        public void Reset(long now)
        {
            Close(now);
            previous = default;
            displayed = default;
        }

        bool Quarantined(long stamp, long now)
        {
            for (int i = 0; i < future.Length; ++i)
                if (future[i] == stamp) return true;
            if (stamp <= now) return false;
            future[nextFuture] = stamp;
            nextFuture = (nextFuture + 1) % future.Length;
            return true;
        }

        public ScanSignal Read(in GameAudio value, long now, bool allowed, MusicPosition position = default)
        {
            long stamp = value.CaptureTicks;
            if (!allowed || now < lastObserved)
            {
                if (stamp > now && now >= lastObserved) Quarantined(stamp, now);
                Close(now);
                return default;
            }
            lastObserved = now;
            bool same = previous.CaptureTicks > 0 && value.Stream == previous.Stream;
            var capture = new MusicPosition(value.Bars, value.BarPhase);
            bool live = position.Supplied;
            if (!live) position = capture;
            bool moved = !same || displayed.Before(position);
            bool reversed = same && (position.Before(displayed) || value.Bars < previous.Bars ||
                (value.Bars == previous.Bars && value.BarPhase < previous.BarPhase));
            bool replay = stamp < previous.CaptureTicks || value.Stream < previous.Stream ||
                (same && (value.EventId < previous.EventId || value.Sample < previous.Sample)) ||
                (stamp == previous.CaptureTicks && (!HasCapture || !value.SamePayload(previous)));
            if (stamp <= closedAt || Quarantined(stamp, now) || now - stamp > MaxAge || replay || reversed ||
                (!moved && now - lastMove > MaxAge) || !capture.Valid || !position.Valid ||
                position.Before(capture) || value.EventId < 0 ||
                value.Sample < -1 || value.EventSample < -1 || value.EventSample > value.Sample ||
                !Unit(value.Bass) || !Unit(value.Mid) || !Unit(value.High) || !Unit(value.Attack))
            {
                // Discard the broken capture without moving the fence on each
                // repeat of an old packet. A future timestamp cannot poison it.
                if (stamp <= now && stamp > closedAt) closedAt = stamp;
                HasCapture = false;
                tail = 0;
                return default;
            }

            // Fired is a one-shot, Onset the decaying value for the shader.
            // Never replay an event sampled before the last accepted window.
            bool continuous = HasCapture && same && (value.Sample < 0) == (previous.Sample < 0) &&
                now - lastRead <= MaxAge &&
                stamp - previous.CaptureTicks <= MaxAge;
            bool fired = continuous && value.EventId > previous.EventId && value.Attack > 0 &&
                (value.Sample < 0 || value.EventSample > previous.Sample);
            bool noBands = value.Bass == 0 && value.Mid == 0 && value.High == 0;
            if (!continuous || (noBands && value.Attack == 0)) tail = 0f;
            else if (fired) tail = value.Attack;
            else if (tail > 0)
            {
                tail *= (float)Math.Exp(-(now - lastRead) / (TailSeconds * Stopwatch.Frequency));
                if (tail < .001f) tail = 0;
            }

            // The live clock may run faster than band capture. Its progress must
            // never update the capture timestamp or repeat an audio event.
            if (moved) lastMove = live ? now : stamp;
            displayed = position;
            previous = value;
            lastRead = now;
            HasCapture = true;
            return noBands && tail == 0 ? default : new ScanSignal(value, tail, fired, position);
        }
    }
}
