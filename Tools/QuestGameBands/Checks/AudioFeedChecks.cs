using System;
using System.Diagnostics;
using SplatXR.GameInput;
#if SDK
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using UnityEngine;
using SplatXR;
#endif

// Synthetic values only. No Unity lifecycle, audio playback or transport.
static class AudioFeedChecks
{
    static int checks, failures;
    static readonly long Start = Stopwatch.Frequency * 10;
    static long Ms(int milliseconds) => Start + Stopwatch.Frequency * milliseconds / 1000;
    static GameAudio V(long stamp, double phase = .25, long id = 9, long stream = 2,
        long bars = 1, float bass = .75f, float attack = .8f) =>
        new GameAudio(stream, stamp, id, bars, phase, bass, .5f, .25f, attack);

    static void Check(bool ok, string label)
    {
        if (!ok && ++failures <= 24) Console.WriteLine("FAIL " + label);
        ++checks;
    }

    static void Discontinuities()
    {
        var feed = new AudioFeed();
        var future = V(Ms(90), .4, 12);
        Check(!feed.Read(future, Start, true).Active, "future timestamp blocked");
        Check(feed.Read(V(Ms(10)), Ms(10), true).Active, "valid sample before future stamp");
        Check(!feed.Read(future, Ms(91), true).Active, "future packet cannot age into validity");
        Check(feed.Read(V(Ms(92), .41, 13), Ms(92), true).Onset == 0, "prime after future packet");
        feed = new AudioFeed();
        feed.Read(V(Start), Start, true);
        feed.Read(future, Ms(5), true);
        Check(!feed.Read(V(Start), Ms(6), true).Active, "rejection requires a new capture");
        feed = new AudioFeed();
        Check(!feed.Read(future, Ms(10), false).Active, "future while gated");
        Check(!feed.Read(future, Ms(90), true).Active, "gated future cannot age into validity");
        feed = new AudioFeed();
        Check(feed.Read(V(Start), Ms(200), true).Active, "delivery delay still within limit");
        Check(!feed.Read(V(Ms(240)), Ms(251), true).Active, "clock stall measured since capture");
        feed = new AudioFeed();
        Check(!feed.Read(V(long.MaxValue), Ms(1), true).Active &&
            feed.Read(V(Ms(2)), Ms(2), true).Active, "extreme future cannot poison current data");

        foreach (var changed in new[] {
            V(Start, bass: .1f), V(Start, attack: 1), V(Start, phase: .26), V(Start, bars: 2),
            new GameAudio(2, Start, 9, 1, .25, .75f, .1f, .25f, .8f),
            new GameAudio(2, Start, 9, 1, .25, .75f, .5f, .1f, .8f) })
        {
            feed = new AudioFeed();
            feed.Read(V(Start), Start, true);
            Check(!feed.Read(changed, Ms(10), true).Active, "modified duplicate rejected");
            Check(!feed.Read(V(Start), Ms(11), true).Active, "broken stamp remains blocked");
            var resumed = feed.Read(V(Ms(12), .28, 10), Ms(12), true);
            Check(resumed.Active && resumed.Onset == 0, "clean packet reprimes");
        }

        feed = new AudioFeed();
        feed.Read(V(Start), Start, true);
        Check(!feed.Read(V(Start), Ms(251), true).Active, "stale hold stops");
        Check(!feed.Read(V(Ms(201), .35, 10), Ms(210), true).Active, "host rollback after invalid read");
        var next = feed.Read(V(Ms(260), .5, 11), Ms(260), true);
        Check(next.Active && next.Onset == 0, "recovery does not fire stale beat");
        Check(feed.Read(V(Ms(270), .55, 12), Ms(270), true).Onset == .8f, "recovery accepts next event");
        Check(!feed.Read(V(Ms(271), .56, 13, stream: 1), Ms(271), true).Active,
            "older stream cannot take ownership");

        feed = new AudioFeed();
        feed.Read(V(Start), Start, true);
        feed.Read(V(Ms(10), .26, 10), Ms(10), true);
        var zero = new GameAudio(2, Ms(20), 10, 1, .27, 0, 0, 0, 0);
        var silent = feed.Read(zero, Ms(20), true);
        Check(!silent.Active && silent.Onset == 0 && silent.Bass == 0 && silent.Beat64 == 0,
            "measured zero clears the tail and returns an empty frame");
        Check(!feed.Read(zero, Ms(21), true).Active, "held zero stays empty");
        next = feed.Read(V(Ms(30), .28, 10), Ms(30), true);
        Check(next.Active && next.Onset == 0, "same event after zero stays consumed");
        Check(feed.Read(V(Ms(40), .29, 11), Ms(40), true).Onset > 0, "new onset after zero");
    }

    static void RenderClock(int hz)
    {
        var feed = new AudioFeed();
        int attacks = 0, repeated = 0;
        double previous = -1;
        const int seconds = 36;
        for (int i = 0; i < hz * seconds; ++i)
        {
            long now = Start + Stopwatch.Frequency * i / hz;
            int capture = i * 25 / hz;
            long stamp = Start + Stopwatch.Frequency * capture / 25;
            // Each immutable 25 Hz packet carries the clock at the time of capture.
            double bar = capture / 50.0;
            long tick = capture / 25;
            var input = V(stamp, bar - (long)bar, tick, bars: (long)bar);
            // Gameplay knows the transport position for this displayed frame.
            double live = i / (2.0 * hz);
            var position = new MusicPosition((long)live, live - (long)live);
            var result = feed.Read(input, now, true, position);
            Check(result.Active && Math.Abs(result.Beat64 - (live * 4) % 64) < 1e-10,
                "exact supplied transport without extrapolation");
            if (i != 0 && result.Beat64 == previous) ++repeated;
            if (result.Fired) ++attacks;
            Check(result.Fired == (i > 0 && i % hz == 0), "event follows the capture");
            Check(feed.LastInput.CaptureTicks == stamp && feed.LastInput.BarPhase == input.BarPhase,
                "render clock cannot rewrite the capture");
            previous = result.Beat64;
        }
        Check(repeated == 0, "no held animation frames with a live clock");
        Check(attacks == seconds - 1, "first observation only primes the edge");
        Console.WriteLine($"{hz} Hz, 25 captures/s, live clock, {repeated} repeated positions, {attacks} attacks");
    }

    static void ClockBoundaries()
    {
        var feed = new AudioFeed();
        var input = V(Start, .75);
        Check(feed.Read(input, Start, true, new MusicPosition(1, .9)).Active, "clock ahead of packet");
        var crossed = feed.Read(input, Ms(20), true, new MusicPosition(2, 0));
        Check(crossed.Active && !crossed.Fired && crossed.Beat64 == 8, "bar edge between packets");
        Check(!feed.Read(input, Ms(30), true, new MusicPosition(1, .99)).Active, "clock went backwards");
        Check(!feed.Read(input, Ms(35), true, new MusicPosition(2, .01)).Active, "rejected captured time");
        Check(!feed.Read(V(Ms(40), .1, 10, bars: 2), Ms(40), true, new MusicPosition(2, .05)).Active,
            "clock must not predate packet");
        Check(feed.Read(V(Ms(50), .2, 11, bars: 2), Ms(50), true, new MusicPosition(2, .23)).Onset == 0,
            "do not replay a missed event on recovery");
        Check(!feed.Read(V(Ms(60), .21, 12, bars: 2), Ms(60), true, new MusicPosition(2, double.NaN)).Active,
            "nonfinite phase");
        foreach (var x in new[] { -1d, 1, double.PositiveInfinity, double.NegativeInfinity })
            Check(!new AudioFeed().Read(input, Start, true, new MusicPosition(2, x)).Active,
                "out-of-range phase");
        Check(!new AudioFeed().Read(input, Start, true, new MusicPosition(-1, .8)).Active, "negative bar");
        feed = new AudioFeed();
        feed.Read(input, Start, true, new MusicPosition(1, .85));
        Check(!feed.Read(input, Ms(251), true, new MusicPosition(2, .25)).Active, "clock cannot refresh stale audio");
        feed.Reset(Ms(260));
        Check(feed.Read(V(Ms(265), 0, 0, 0, 0), Ms(265), true, new MusicPosition(0, .1)).Active,
            "reset permits fresh clock with lower bars");
        Check(!feed.Read(V(Ms(270), .01, 1, 0, 0), Ms(270), true).Active,
            "falling back to the capture must not rewind the displayed clock");
        feed = new AudioFeed();
        feed.Read(input, Start, true, new MusicPosition(1, .85));
        Check(feed.Read(V(Ms(1), 0, 0, 3, 0), Ms(1), true, new MusicPosition(0, 0)).Active,
            "new stream primes new clock");
        Check(!feed.Read(V(Ms(2), .01, 1, 3, 0), Ms(2), false, new MusicPosition(0, .01)).Active,
            "gated live clock");
        Check(!feed.Read(V(Ms(2), .01, 1, 3, 0), Ms(3), true, new MusicPosition(0, .015)).Active,
            "new display clock cannot replay a gated packet");
    }

    static void Transport()
    {
        var feed = new AudioFeed();
        var first = feed.Read(V(Start), Start, true);
        Check(first.Active && first.Beat64 == 5 && first.Onset == 0, "prime");
        Check(first.Bass == .75f && first.Mid == .5f && first.High == .25f, "lanes");
        var hit = feed.Read(V(Ms(10), .26, 10), Ms(10), true);
        Check(hit.Onset == .8f, "new event");
        var held = feed.Read(V(Ms(10), .26, 10), Ms(130), true);
        Check(Math.Abs(held.Onset - .8 / Math.E) < .00001, "held event decays");
        Check(!feed.Read(V(Ms(10), .33, 11), Ms(135), true).Active, "changed cached event");
        Check(!feed.Read(V(Ms(9), .34, 10), Ms(140), true).Active, "older capture");
        Check(!feed.Read(V(Ms(141), .32, 9), Ms(141), true).Active, "older event");
        Check(!feed.Read(V(Ms(142), .25, 10), Ms(142), true).Active, "reversed phase");
        Check(!feed.Read(V(Ms(143), .88, 10, bars: 0), Ms(143), true).Active, "reversed bar");
        Check(!feed.Read(V(Ms(143), .33, 11), Ms(143), true).Active, "rejected capture stays blocked");
        var resumed = feed.Read(V(Ms(144), .01, 1, 3, 0), Ms(144), true);
        Check(resumed.Active && resumed.Onset == 0 && resumed.Beat64 == .04, "new transport");
        Check(!feed.Read(V(Ms(145), .1, 2, 3, 0), Ms(145), false).Active, "mute");
        Check(!feed.Read(V(Ms(145), .1, 2, 3, 0), Ms(150), true).Active, "muted event replay");
        Check(feed.Read(V(Ms(151), .2, 3, 3, 0), Ms(151), true).Onset == 0, "resume primes");
        Check(feed.Read(V(Ms(165), .21, 4, 3, 0), Ms(165), true).Onset > 0, "rearmed");
        feed.Close(Ms(169));
        Check(!feed.Read(V(Ms(167), .3, 5, 3, 0), Ms(175), true).Active, "focus boundary");
        var after = feed.Read(V(Ms(200), .31, 5, 3, 0), Ms(200), true);
        Check(after.Active && after.Onset == 0, "fresh frame after focus");
        after = feed.Read(V(Ms(550), .55, 6, 3, 0), Ms(550), true);
        Check(after.Active && after.Onset == 0, "blocked render loop");
        Check(!feed.Read(V(Ms(560)), Ms(549), true).Active, "backwards host clock");
    }

    static void Bounds()
    {
        long end = Start + AudioFeed.MaxAge;
        var feed = new AudioFeed();
        Check(feed.Read(V(Start), end, true).Active, "250 ms inclusive");
        Check(!feed.Read(V(Start), end + 1, true).Active, "stale capture");
        Check(!feed.Read(V(end + 3), end + 2, true).Active, "future capture");
        Check(feed.Read(V(end + 2, .26), end + 2, true).Active, "future packet did not block recovery");
        Check(!feed.Read(V(0), end + 3, true).Active, "empty capture");
        foreach (double phase in new[] { -1d, 1, double.NaN, double.PositiveInfinity })
            Check(!new AudioFeed().Read(V(end + 4, phase), end + 4, true).Active, "bad phase");
        foreach (float bad in new[] { -.01f, 1.01f, float.NaN, float.NegativeInfinity })
        {
            Check(!new AudioFeed().Read(V(end + 5, bass: bad), end + 5, true).Active, "bad band");
            Check(!new AudioFeed().Read(V(end + 6, attack: bad), end + 6, true).Active, "bad event");
        }
        feed = new AudioFeed();
        Check(feed.Read(V(Start), Start, true).Active, "clock active");
        Check(!feed.Read(V(end + 1), end + 1, true).Active, "stalled clock");
        var restarted = feed.Read(V(end + 2, .26, 10), end + 2, true);
        Check(restarted.Active && restarted.Onset == 0, "clock restart");
        Check(new AudioFeed().Read(V(Start, .125, bars: long.MaxValue), Start, true).Beat64 == 60.5,
            "large counter keeps fraction");
    }

    static void FocusAndReset()
    {
        var feed = new AudioFeed();
        GameAudio Packet(int ms, long id, long index, long eventAt, double phase) =>
            new GameAudio(2, Ms(ms), id, 0, phase, .4f, .5f, .7f, .8f, index, eventAt);
        feed.Read(Packet(0, 3, 100, 92, .1), Start, true);
        var strike = Packet(10, 4, 110, 108, .11);
        var edge = feed.Read(strike, Ms(10), true);
        Check(edge.Fired && edge.Onset > 0, "emit one edge on new measurement");
        for (int i = 0; i < 10; ++i)
        {
            var repeat = feed.Read(strike, Ms(10 + i), true);
            Check(!repeat.Fired && repeat.Active && repeat.Onset > 0 && repeat.Onset <= edge.Onset &&
                repeat.Beat64 == edge.Beat64, "hold and decay without a second edge");
        }
        feed.Close(Ms(20));
        Check(!feed.HasCapture && feed.LastInput.CaptureTicks == 0, "clear cache on focus loss");
        Check(!feed.Read(strike, Ms(30), true).Active, "old attack after focus loss");
        // The game sends a second time fence on regain to cover a suspended render loop.
        feed.Reset(Ms(60));
        Check(!feed.Read(Packet(55, 7, 150, 140, .15), Ms(61), true).Active, "suspended packet");
        Check(!feed.Read(Packet(60, 7, 160, 140, .16), Ms(62), true).Active, "resume fence inclusive");
        var primed = feed.Read(Packet(65, 7, 170, 140, .17), Ms(65), true);
        Check(primed.Active && !primed.Fired && primed.Onset == 0, "first post-focus packet primes");
        var late = feed.Read(Packet(70, 8, 180, 155, .18), Ms(70), true);
        Check(late.Active && !late.Fired && late.Onset == 0, "late old beat with a fresh ID");
        Check(!feed.Read(Packet(75, 8, 190, 185, .19), Ms(75), true).Fired, "consumed ID held");
        Check(feed.Read(Packet(80, 9, 200, 195, .2), Ms(80), true).Fired, "new post-focus beat");
        Check(!feed.Read(Packet(85, 10, 210, 221, .21), Ms(85), true).Active, "event ahead of audio");
        Check(!feed.Read(Packet(90, 10, 195, 190, .22), Ms(90), true).Active, "audio sample rollback");
        Check(!feed.Read(Packet(95, 10, 220, 218, .19), Ms(95), true).Active, "phase rollback");
        feed.Reset(Ms(100));
        Check(!feed.Read(Packet(99, 0, 5, -1, 0), Ms(101), true).Active, "pre-reset sample");
        var fresh = feed.Read(Packet(102, 0, 8, -1, 0), Ms(102), true);
        Check(fresh.Active && !fresh.Fired && fresh.Beat64 == 0, "reset permits fresh lower counters");
        Check(feed.Read(Packet(110, 1, 12, 9, .01), Ms(110), true).Fired, "after reset trigger");
        Check(!feed.Read(Packet(110, 1, 12, 9, .01), Ms(361), true).Active, "stale after reset");
        var restart = feed.Read(Packet(362, 30, 400, 390, .5), Ms(362), true);
        Check(restart.Active && !restart.Fired && restart.Onset == 0, "no stale catch-up");
        Check(feed.Read(Packet(375, 31, 410, 405, .51), Ms(375), true).Fired, "real beat after stale");
    }

    static void Cadence(int hz)
    {
        var feed = new AudioFeed();
        // Two beats/s, 25 measurement packets/s. Simulate 36 seconds across a wrap.
        int hits = 0;
        for (int i = 0; i <= 36 * hz; i++)
        {
            long now = Start + i * Stopwatch.Frequency / hz;
            int packet = i * 25 / hz;
            long stamp = Start + packet * Stopwatch.Frequency / 25;
            int n = packet / 50;
            double phase = (packet % 50) / 50d;
            var x = feed.Read(V(stamp, phase, packet / 25, bars: (1L << 55) + n), now, true);
            Check(x.Active && Math.Abs(x.Beat64 - (2d * packet / 25) % 64) < 1e-12, "beat drift");
            Check(x.Fired == (i > 0 && i % hz == 0), "one edge, never a repeated held level");
            if (x.Fired) ++hits;
            if (i > hz && i % hz == hz / 2)
                Check(Math.Abs(x.Onset - .8 * Math.Exp(-.5 / .12)) < .00001, "tail by time");
        }
        Check(hits == 36, "one attack per event");
        Console.WriteLine($"{hz} Hz, 25 packets/s, {hits} attacks, 64-beat wrap OK");
    }

#if SDK
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CheckShaderClock(int hz)
    {
        var mix = new ScanMix();
        var preset = QuestEffectMix.Create(QuestFieldPattern.VoxelWave, QuestFieldPattern.Oil);
        var field = typeof(QuestSplatField).GetField("Clock",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Check(field != null, "shader clock contract");
        if (field == null) return;
        float last = -1;
        int attacks = 0;
        for (int i = 0; i < hz * 4; ++i)
        {
            long now = Start + Stopwatch.Frequency * i / hz;
            int capture = i * 25 / hz;
            long stamp = Start + Stopwatch.Frequency * capture / 25;
            double bar = 15 + capture / 50.0;
            var input = V(stamp, bar - (long)bar, capture / 25, bars: (long)bar);
            double beat = 60 + i * 2.0 / hz;
            var live = new MusicPosition((long)(beat / 4), (beat % 4) / 4);
            Check(mix.TryFrame(input, now, true, 1, preset, default, out var output, live) &&
                output.Field.Active && output.Field.Painting == QuestFieldPattern.Oil, "live field and paint");
            if (mix.LastSignal.Fired) ++attacks;
            // Inspect the actual value consumed by the shader, including wrap at beat 64.
            var clock = (Vector4)field.GetValue(output.Field);
            Check(Math.Abs(clock.x - (float)(beat % 64)) <= .000005 && clock.x != last,
                "live transport to field");
            last = clock.x;
        }
        Check(attacks == 3, "live mixer keeps the first observation silent");
        Console.WriteLine($"{hz} Hz, live transport to field, {attacks} attacks, {hz * 4} frames");
    }

    static void Mixer()
    {
        var link = new ScanMix();
        var preset = QuestEffectMix.Create(QuestFieldPattern.VoxelWave, QuestFieldPattern.Oil);
        preset.Lighting = QuestMixLight.Ring;
        preset.MotionFrom = QuestMixInput.Bass;
        preset.LightFrom = QuestMixInput.Beat;
        var origin = new Vector3(1, 2, 3);
        bool Empty(QuestMixFrame f) => !f.Field.Active && !f.Wave.Active && f.HandGain == 0;
        Check(link.TryFrame(V(Start), Start, true, .5f, preset, origin, out var a), "prepare");
        Check(a.Field.Pattern == preset.MotionPattern && a.Field.Painting == preset.PaintPattern &&
            a.Field.QuietRadius == 2 && !a.Wave.Active && a.HandGain > 0, "layer binding");
        Check(link.TryFrame(V(Ms(10), .26, 10), Ms(10), true, .5f, preset, origin, out a) &&
            a.Wave.Active && Math.Abs(a.HandGain - .5f * (.35f + .65f * .8f)) < .00001,
            "onset light and single master gain");
        preset.Muted = QuestMixMute.Paint;
        Check(link.TryFrame(V(Ms(20), .27, 10), Ms(20), true, 1, preset, origin, out a) &&
            a.Field.Painting == QuestFieldPattern.Off && a.Field.Pattern == preset.MotionPattern,
            "paint-only mute");
        preset.Muted = QuestMixMute.All;
        Check(link.TryFrame(V(Ms(30)), Ms(30), true, 1, preset, origin, out a) && Empty(a), "all mute");
        preset.Muted = QuestMixMute.None;
        Check(link.TryFrame(V(Ms(30)), Ms(35), true, 1, preset, origin, out a) && Empty(a), "mute fence");
        Check(link.TryFrame(V(Ms(40), .3, 11), Ms(40), true, 1, preset, origin, out a) &&
            a.Field.Active && !a.Wave.Active, "resume without old event");
        Check(link.TryFrame(V(Ms(45)), Ms(45), false, 1, preset, origin, out a) && Empty(a), "gate");
        Check(link.TryFrame(V(Ms(50)), Ms(50), true, 0, preset, origin, out a) && Empty(a), "zero weight");
        Check(link.TryFrame(V(Ms(60)), Ms(400), true, 1, preset, origin, out a) && Empty(a), "dropout");
        Check(!link.TryFrame(V(Ms(410)), Ms(410), true, float.NaN, preset, origin, out a) && Empty(a),
            "invalid gain fails closed");
        Check(!link.TryFrame(V(Ms(420), .4, 12), Ms(420), true, 1, preset,
            new Vector3(float.NaN, 0, 0), out a) && Empty(a), "invalid anchor fails closed");
        Check(preset.TrySample(origin, 0, default, 0, out a) && a.Field.Pattern == QuestFieldPattern.Oil &&
            a.HandGain > 0, "zero inputs alone retain paint and hands");
        link = new ScanMix();
        link.TryFrame(V(Start), Start, true, 1, preset, origin, out a);
        var hit = V(Ms(10), .26, 10);
        Check(link.TryFrame(hit, Ms(10), true, 1, preset, origin, out a) && a.Wave.Active &&
            link.LastSignal.Fired, "one mixer attack");
        Check(link.TryFrame(hit, Ms(10), true, 1, preset, origin, out a) && a.Wave.Active &&
            !link.LastSignal.Fired && link.LastInput.CaptureTicks == Ms(10), "same render time, no new edge");
        var zero = new GameAudio(2, Ms(30), 10, 1, .3, 0, 0, 0, 0);
        Check(link.TryFrame(zero, Ms(30), true, 1, preset, origin, out a) && Empty(a) &&
            !link.LastSignal.Active, "zero clears pigment, hands and light");
        Check(link.TryFrame(V(Ms(35), .31, 11), Ms(35), true, 1, preset, origin, out a) &&
            a.Wave.Active && link.LastSignal.Fired, "next beat works after measured silence");
        Check(link.TryFrame(V(Ms(35), .4, 11), Ms(40), true, 1, preset, origin, out a) &&
            Empty(a) && !link.LastSignal.Fired, "inconsistent duplicate clears complete mix");
        Check(link.TryFrame(V(Ms(45), .32, 12), Ms(45), true, 1, preset, origin, out a) &&
            !a.Wave.Active && a.Field.Active, "mixed recovery primes");
        Check(link.TryFrame(V(Ms(70), .33, 13), Ms(55), true, 1, preset, origin, out a) &&
            Empty(a), "future packet clears complete mix");
        Check(link.TryFrame(V(Ms(70), .33, 13), Ms(75), true, 1, preset, origin, out a) &&
            Empty(a), "future packet remains invalid");
        foreach (int hz in new[] { 72, 90 })
        {
            link = new ScanMix();
            int pulses = 0;
            bool lit = false;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i <= 2 * hz; i++)
            {
                long now = Start + i * Stopwatch.Frequency / hz;
                int packet = i * 25 / hz;
                var input = V(Start + packet * Stopwatch.Frequency / 25, packet % 50 / 50d,
                    packet / 25, bars: 15 + packet / 50);
                Check(link.TryFrame(input, now, true, 1, preset, origin, out a)
                    && a.Field.Pattern == QuestFieldPattern.VoxelWave && a.Field.QuietRadius == 2,
                    "continuous mixer across phase wrap");
                if (!lit && a.Wave.Active) ++pulses;
                lit = a.Wave.Active;
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(pulses == 2, "one light attack per second");
            Check(allocated == 0, "no allocation in warm managed path");
            Console.WriteLine($"{hz} Hz, {pulses} light attacks, {allocated} allocated bytes");
        }
        Console.WriteLine("Managed mixer OK, no scene or device");
    }
#endif

    public static int Main(string[] args)
    {
        Discontinuities();
        Transport();
        RenderClock(72);
        RenderClock(90);
        ClockBoundaries();
        Bounds();
        FocusAndReset();
        Cadence(72);
        Cadence(90);
#if SDK
        if (args.Length != 2)
        {
            Console.Error.WriteLine("Expected paths to UnityEngine.CoreModule.dll and SplatXRToolkit.Runtime.dll.");
            return 2;
        }
        AssemblyLoadContext.Default.LoadFromAssemblyPath(System.IO.Path.GetFullPath(args[0]));
        AssemblyLoadContext.Default.LoadFromAssemblyPath(System.IO.Path.GetFullPath(args[1]));
        Mixer();
        CheckShaderClock(72);
        CheckShaderClock(90);
#endif
        Console.WriteLine(failures == 0 ? $"PASS {checks} checks" : $"FAIL {failures} of {checks} checks");
        return failures == 0 ? 0 : 1;
    }
}
