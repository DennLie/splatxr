# Game music input for packed Quest scans

Use normalized values from the game, simulate them before the integration
is ready, or measure the game's own Unity `AudioSource`. The examples drive
the existing SplatXR color and displacement shaders. Use just one input
writer per scan. None of the examples needs a microphone, an audio asset,
a native plug-in or a change to the playback buffer.

If your game already supplies bands and a playback clock, the
[game audio example](GameAudio.md) combines motion, painting, lights and
two hand contacts. The song position can update on every displayed frame
even when the analyser delivers fewer measurements.

## Moving whole surfaces and fragments

For a packed scan using the base shader, [choose a field](Fields.md) and
sample it at the absolute beat position. All 160 programs work with the packed
splats alone. The 20 paintings also work while the music is silent.
A prepared library can also launch
small cubes, tiles or trails from original scan points.

## Switching large prepared scenes during a set

Enable **Stream Packed Data** on `QuestSceneLibrary` before starting a load.
It is off by default. Existing scenes, the on-disk format, selection IDs and
the audio interface stay the same. For example, when the caller already has
the trusted IDs for a scene in the library folder, use this sequence.

```csharp
library.streamPackedData = true;
library.uploadBudgetMs = 2f;
library.LoadVerifiedScene(fileName, sceneId, detailId, directionalId);
```

The same switch applies to `LoadVerifiedArchive` and ordinary library loads.
Keep the library and renderer updating until the scene is ready. Poll
`IsLoading` and check `LastError` on the main thread. Blocking the main thread
until decompression finishes can stall a load once the queue fills.
`CancelLoad()` cancels a pending switch and preserves the visible scene.
The option is sampled when the worker starts. Changing it later affects the
next worker.

One worker checks records in order and publishes at most eight reusable
blocks of 16,384 records each. At 32 bytes per record the packed queue holds
up to 4 MiB. A scan with 7,600,254 records including its LoD tree would
otherwise need a temporary array of about 232 MiB for those records. The
centers, radii, IDs, selection metadata, optional companions, new GPU pages
and previously visible scene still need their own memory. Disk usage is
unchanged.

Only the main thread creates and fills GPU pages. A block can cross a page
boundary. Each write finishes before the worker can reuse that block. The
pages stay unbound until the scene digest, selection data and required
companions pass validation. Failure discards the pending pages. The upload
budget is checked between writes. It cannot interrupt a driver call, so
measure slow frames and scene readiness on the target device before using a
particular budget for transitions.

## Silent test before connecting the game

Copy [ScanSignalSetup.cs](ScanSignalSetup.cs),
[ScanSignalDemo.cs](ScanSignalDemo.cs) and
[ScanSignalSimulator.cs](ScanSignalSimulator.cs) into the same runtime
assembly with a reference to `SplatXRToolkit.Runtime`. Keep the optional
checks outside the runtime assembly. Add `ScanSignalSimulator` to an object
that already has the packed `BaseRendererSplatXR`. It requires
`SplatAudioResponse` on that same object. Assign a visible transform on
the scan to the response's `focus`. The central hit follows this point.
Leave `colorRadius` at zero for full-scan color.

To add color only at the two example contacts, raise `hitColorMix`
on the simulator. The default zero leaves the music colors alone.
Use 0.4 for a subtle accent or 1 for the full selected mix at the
peak of a 0.4-strength hit. This changes neither radius nor motion.
`firstHitColor` follows the expanding contact and `secondHitColor`
follows the contracting one, even when only that contact is active.
In `Game` mode, the game supplies its own contact positions and hues
with `SetPulseFrame` as shown below.

For the preview's test at a uniform scale, use `pulseRadius = .96`,
`colorMix = .70`, `motion = .82` and turn off `twist`. Radius and the
offsets of the paired example hits are in local scan units. This example
places the hits at (0.29, 0, 0) and (−0.17, 0.14, 0) relative to the focus,
with radii of 0.65 and 0.50. Adjust the placement for your scene. A focus
that points into empty space cannot move visible splats.

Press Play. The default `Sequence` repeats every 12 seconds.

| Time | Input | Expected response |
| --- | --- | --- |
| 0–3 s | Bass, mid, high for one second each | One color at a time, no motion |
| 3–6 s | A beat every 0.5 s | Motion at the focus over a slower color change |
| 6–9 s | Alternating hits | One region expands, the other contracts |
| 9–11 s | Paired hits 40 ms apart | Both movements overlap |
| 11–12 s | Silence | No tint or movement |

Choose an individual band or motion program for isolation. The standalone
motion programs send no tint. `Silence` leaves the response armed. The
clock uses unscaled time and samples only the current value after a stall.
It never plays sound. Switching the source, losing focus or pausing clears
the test input. `Restart()` starts the sequence again. `SampleAt(seconds)`
evaluates a test frame immediately. Automatic playback continues on the
next update.

When your game is ready, select `Game` or switch once from code. Send
all four normalized levels every update on Unity's main thread before
drawing, including zero on release.

```csharp
// At handover
simulator.Source = ScanSignalDemo.Program.Game;

// Each update
bool accepted = simulator.SubmitGameFrame(low, mid, high, beat);
```

With a single volume envelope, choose a color channel, for example
`SubmitGameFrame(level, 0, 0, beat)`. `accepted` indicates receipt.
Check the renderer's `QuestPulseReady` after submission to assess motion.
Selecting `Game` prevents simulated values from overwriting the submitted
frame. Disabling the component clears its input and restores the previous
color and motion routes. For direct use without the simulator, use the
same four inputs with `SplatAudioResponse.SetFrame` below.

The [simulator checks](Checks/ScanSignalDemoChecks.cs) use Unity Play Mode
with the three scripts above. They cover release boundaries, silence,
source changes and sample counts at 72 and 90 Hz. These are input tests,
independent of headset rendering speed.

## When the game already has band levels

For direct input, skip all optional sample components. Add `SplatAudioResponse` to a packed scan with
`BaseRendererSplatXR`. Assign the hit marker as `focus`. On the Unity main
thread, before drawing, submit normalized values from 0 to 1.

```csharp
response.SetBandFrame(low, mid, high);
if (hitThisFrame) response.Hit(strength);
```

This replaces the three bands even when they fall, leaving the beat free
to decay. Use `HitAt(strength, elapsedSeconds)` for a late marker from the
game clock. Pass nonnegative real seconds since the event and submit each
event once. Keep future events in the game. Use `SetFrame` if the game
controls all four envelopes, including the beat. That call overwrites
individual hits. Use one band writer per response.

## Separating color and movement

A sustained bass line can mask a hit if both use the same pulse. To keep
music in the palette and give movement exclusively to gameplay hits, copy
[ScanSignalSetup.cs](ScanSignalSetup.cs) into the game assembly. Call
`ScanSignalSetup.MusicColorsAndHitMotion(response)` once per response.
Use `Hit` or `HitAt` with either of the band inputs described here. The
color mask and motion source can also be chosen in the inspector. Use
`None` for no color or set `motion` to zero for no displacement.

For a game that owns the song timeline and all four levels, a second
option is to send this each frame, including during silence.

```csharp
ScanSignalSetup.SongFrame(response, low, mid, high,
    songSeconds, lastHitSeconds, hitStrength);
```

Use a single clock in seconds. Pass zero strength until the first hit.
Use the last cue that has started, clear that cue on a seek and submit
a zero frame on stop. This curve rises for 50 ms and falls for 75 ms.
A new cue replaces the last one. For overlapping hits the game can
combine `HitLevel` values before calling `SetFrame`. Keep `SongFrame`
separate from the automatic music reader, `Hit` and `SetBandFrame`.

## Known hit times and musical accents

A collision that just happened can call `response.Hit(strength)` directly.
For a planned event, copy [ScanBeatTrack.cs](ScanBeatTrack.cs) and
[ScanSignalSetup.cs](ScanSignalSetup.cs) into the same game assembly.
The sample has no music data, audio callback or platform clock dependency.
Choose one of the following timing paths per response.

### Trigger a hit at a known time

Create a track once. Give the cues and `Dispatch` times in seconds on the
same clock advancing in real time. Times must be sorted, and strengths
must be greater than zero and at most one. Equal times are valid.

```csharp
var track = new ScanBeatTrack(
    new ScanBeatTrack.Cue(firstHitSeconds, firstStrength),
    new ScanBeatTrack.Cue(secondHitSeconds, secondStrength));
ScanSignalSetup.MusicColorsAndHitMotion(response);
response.focus = hitMarker;
response.ResetSignals();
bool armed = track.Arm(response);
```

Store the track and the armed flag between frames. Once per frame on the
main thread, after updating the focus and before drawing, dispatch with
the current time.

```csharp
if (armed) armed = track.Dispatch(nowSeconds);
```

The cursor advances only when `HitAt` accepts a cue. One slow frame may
deliver several cues. Each carries its age so the strongest remaining
response wins. This path can coexist with one band writer and immediate
gameplay hits. `response.CanAcceptSignals` checks whether input is currently accepted.
A true `Dispatch` result means the stream is valid, including frames
with nothing due. Check `NextIndex` for progress. Neither value proves a
hit was visible. The track does not wait for an off-screen scan or a
renderer that is still loading.

The optional second argument is a signed lead in real seconds. Start at
zero and calibrate it for the output route. A positive lead advances the
visual hit. The third argument grants extra early delivery, zero by
default. Supply at most half the expected **app** frame interval for a
nearest-frame policy if the app can sustain that cadence. This can cause
early hits. Keep both parameters independent from scoring and collisions.

- Before pausing, save `track.NextIndex` and call `track.Stop()`. This
  releases the target. Call `response.ResetSignals()` to silence it.
  After resuming on the same timeline, update the clock origin, then call
  `track.Arm(response, savedIndex)`. This preserves already delivered cues
  even if the song paused during an early delivery window.
- On a seek or loop, stop and reset the response. Arm again at
  `track.FirstAtOrAfter(newTimeSeconds)` or the explicit first desired cue.
  For a large forward seek, do this before calling `Dispatch`.
- A reset, disabled component, changed focus reference, rejected hit or
  backwards clock disarms the stream. Set the focus, reset the response
  and arm again. Moving the same focus transform is fine. If the game
  pools markers, treat reuse as a new target even when the transform
  reference is unchanged.
- For a changing tempo, convert cue positions to due times on the game
  clock first, or use the following curve with song time.

### Peak on the marker

Use this option when the game sets all four values itself. Supply cue
positions and the current position in song seconds. No arming is needed.
Keep the same normalized bands as in the direct input example.

```csharp
float hit = track.PeakLevel(songSeconds, leadSeconds, playbackRate);
response.SetFrame(low, mid, high, hit);
```

The rise starts 50 ms of song time before the marker. The release ends
75 ms after it. Overlapping curves combine by maximum. The lookup is
stateless and works after seeking in either direction. A positive
`playbackRate` converts real lead seconds to song seconds. Pass zero lead
if the supplied position is already predicted for display time. Send a
zero frame on stop or reset. Keep this path separate from `Dispatch`,
`Hit`, the automatic reader and other input writers.

The [timing tests](Checks/ScanBeatTrackChecks.cs) use Unity's Play Mode
test runner. Put that file and the two sample scripts into a test
assembly referencing `SplatXRToolkit.Runtime`. Keep the test file outside
the player. It checks missed updates, repeated timestamps, pauses, seeks,
target changes, signed offsets, overlapping peaks and invalid input.

## Two targets on the same scan

Use `SplatAudioResponse.SetPulseFrame` if two targets can respond in a
single frame, for example the two hands of a player. Keep hits anchored
to the scan by saving each hit point in renderer-local units once, at
the time of the hit. Radius uses the same local units, after material
scale. The shared music color can remain global or follow `focus`.

Set up the response once. This example leaves ordinary motion disabled
between frames and reserves the palette for the music.

```csharp
ScanSignalSetup.MusicColorsAndHitMotion(response);
response.motion = 0f;
response.colorRadius = 0f;
```

Call on the main thread before the scan draws. The two levels in this
example are independent envelopes in [0, 1]. For known timelines, each
can come from a different `ScanBeatTrack.PeakLevel`. For physical hits,
use the two event times on the gameplay clock. `HitLevelAt` checks the
end time before subtracting the start. Pass zero strength for an empty
slot.

```csharp
float levelA = ScanSignalSetup.HitLevelAt(now, startA, strengthA);
float levelB = ScanSignalSetup.HitLevelAt(now, startB, strengthB);
response.SetBandFrame(low, mid, high);
bool accepted = response.SetPulseFrame(
    new SplatXR.QuestLocalPulse(localA, .65f, .4f * levelA),
    new SplatXR.QuestLocalPulse(localB, .5f, -.4f * levelB));
```

For a separate color on each radial hit, use the five-argument
constructor in the same call. Here green follows the expanding hand
and blue follows the contracting hand. Replace the three-argument
pair above with this one and keep sending the music bands.

```csharp
bool accepted = response.SetPulseFrame(
    new SplatXR.QuestLocalPulse(localA, .65f, .4f * levelA, UnityEngine.Vector3.up, 1f),
    new SplatXR.QuestLocalPulse(localB, .5f, -.4f * levelB, UnityEngine.Vector3.forward, 1f));
```

The last arguments select a linear RGB hue and color gain. The center
mix is `clamp01(colorGain * clamp01(abs(strength)))`, followed by the
squared radial falloff. In this example gain 1 gives a peak mix of 0.4.
Use gain 2.5 on both hands to reach a full mix without increasing motion.
A white hue desaturates the area. Zero or negative gain, a nonfinite
gain or an invalid hue leaves the motion intact. The packed base shader must
support the two hit color properties.

A hit takes local priority over the shared music tint. Outside its
radius, only the music tint remains. In an overlap, both hands share
the common strength equally, so swapping them gives the same local
color. Equal hues keep the stronger mix. Equal and opposite motion
can still leave a visible accent. Accents never multiply opacity or
introduce a second splat draw. They clear with the one-frame hits.

When using the automatic reader below, omit the `SetBandFrame` call.
The positive hit expands its neighborhood and the negative one pulls
inward. Both use the same undeformed scan and ordering. The music color
is evaluated independently. The motion override lasts one Unity frame
across cameras. Send it every frame while active. Omitting the second
hit clears that slot. `SetPulseFrame(default)` silences both movements
for this frame without changing the music or the beat envelope.
`ResetSignals()` clears everything.

- Keep each absolute strength at or below 0.5 for a guaranteed pair
  within the existing displacement and stretch bounds. Valid radii
  range from 0.01 to 100. Invalid constructor inputs can yield an
  unarmed pulse. Use finite positions and levels.
- The paired input supports radial pulses. For a single twist use
  `response.twist` and the ordinary motion signal instead. An invalid
  combination returns false and keeps the last accepted pair on a valid
  target. Never reinterpret rejection as a missed gameplay hit.
- An accepted input can still be waiting for a suitable visible order.
  Check `QuestPulseReady` after submission. A loaded, visible packed
  base scan with live detail is the best starting point. At view edges,
  during loading or on a prepared static view, a short event can expire
  before the order is ready. Keep a separate gameplay marker for timing
  feedback. A zero-strength pair requests no motion. Returning to a
  static view can still update the order after an edge hit.
- Only a pair of covered, active hits needs the additional shader variant.
  If just one is ready, its gain occupies `GameMotionGain`. A simultaneous
  second movement appears in `GameMotionGain2`. These values describe
  the queued draw. Visibility of the target and headset presentation
  require separate checks.
- For a new impact on just one side of the same scan, replace that side's
  point, start and strength. Continue sending both levels. Resetting the
  response would also stop the other side and clear the music bands.
  On scene, song or receiver changes stop the sender, reset the response
  and clear the saved hit times.

## Moving light from the game clock

Add a light to the same packed draw with `SetWaveFrame`. The light is
independent of the tint envelope and geometry. A fresh call replaces
the previous light for this Unity frame. The next frame is unlit unless
the game supplies another one. The shader needs no song clock of its own.

For example, sample a beat on the main thread before the renderer updates.
Use elapsed seconds since the event on the game's playback clock.
The example uses a one-second wave and coordinates in local scan units
after the material scale. For a world hit on an unanimated scan, use
`response.transform.InverseTransformPoint(worldHit)` once when the event
occurs. Use a uniform scene transform for a spherical result in world space.

```csharp
using SplatXR;
using UnityEngine;

public static class ScanBeatLight
{
    public static bool Send(SplatAudioResponse response, Vector3 localHit,
        Vector3 levels, float beat, double age, float strength)
    {
        if (!response || !response.SetFrame(levels.x, levels.y, levels.z, beat))
            return false;
        QuestLightWave light = default;
        if (age >= 0 && age < 1)
        {
            float t = (float)age;
            float fade = Mathf.SmoothStep(0, 1, (1 - t) * 4);
            light = QuestLightWave.Shell(localHit, 2 * t, .3f,
                new Vector3(1f, .22f, .03f), strength * fade);
        }
        return response.SetWaveFrame(light);
    }
}
```

- `Shell` lights a spherical surface around the hit. `Ring` measures radius
  in local XZ with an additional half-height above and below the origin.
  `Band` lights a plane through a point with the supplied normal. Move the
  point to sweep across the scan. Use a nonzero normal.
- Distance is in local units, measured before game or material deformation.
  Width is the **half-width**. The weight peaks on the front and fades
  smoothly to zero one half-width away. Width and ring half-height must
  be between 0.001 and 10000. Use a finite nonnegative radius, linear RGB
  and strength in [0,1]. Zero strength, black or invalid input disables the
  light. RGB and positive strength are clamped to one.
- Use `SetWaveFrame(default)` to clear the light earlier in the same frame.
  Call `ResetSignals()` on a seek, song change or change of target. Discard
  stale event state held by the game as well. If the game owns band levels
  but only sends single beat events, use `SetBandFrame` and `HitAt` in
  place of the four-level setter.
- A game without the component can set
  `scan.QuestColor = tint.WithWave(light)` each frame. Clear this value
  explicitly, as direct assignments persist. Avoid competing writers.
- The six supported packed materials share the color path. A light adds
  vertex work when enabled. Local geometry hits still need the packed
  base material and an eligible selection. Check
  `scan.QuestLastSubmission.InFrame(Time.frameCount)`, then `GameWave`
  and the motion gains independently. A queued wave does not guarantee
  that the light reaches a visible splat.

For the silent test, copy [ScanLightDemo.cs](ScanLightDemo.cs) together
with [ScanSignalDemo.cs](ScanSignalDemo.cs) and
[ScanSignalSetup.cs](ScanSignalSetup.cs). In your own main-thread writer,
after applying the ordinary demo, call
`response.SetWaveFrame(ScanLightDemo.Sample(elapsed, localHit, size))`
with the same elapsed seconds and a positive size multiplier. Do not
also run the simulator on that scan. The first three seconds isolate the
band colors. A shell expands in seconds 3–6, a horizontal ring follows in
seconds 6–9, and a rising band accompanies paired hits in seconds 9–11.
The last second is silent. The loop is a visual exercise, not a detector.

### When the game exposes a musical clock

Use [ScanBarLight.cs](ScanBarLight.cs) for a repeating light synchronized
to a four-beat bar. Supply an integer bar index starting at zero and the
current fractional position within that bar. Keep absolute time and the
beat detector in the game. This helper has no history. The same position
always gives the same front, including after a seek or a missed frame.

```csharp
using SplatXR;
using UnityEngine;

public static class ClockedScan
{
    // Call once per frame before rendering. Levels already include the
    // desired gain. Supply zero levels and no light during silence.
    public static bool Apply(SplatAudioResponse target, Vector3 levels,
        float hit, bool clockReady, long bar, float barPhase,
        Vector3 ringCenter, Vector3 linearColor)
    {
        if (!target || !target.SetFrame(levels.x, levels.y, levels.z, hit))
            return false;
        QuestLightWave light = clockReady
            ? ScanBarLight.Sample(ScanBarLight.Pattern.Ring, bar, barPhase,
                ringCenter, linearColor, levels.x, beatsPerWave: 2)
            : default;
        return target.SetWaveFrame(light);
    }
}
```

- `Shell` moves outward in every direction. `Ring` moves in local XZ
  around the center you supply. Place it at the floor height yourself.
  `Sweep` travels along a nonzero `sweepNormal`. `Off` produces no light.
- Choose 1, 2, 4 or 8 beats per wave. At 120 BPM the default spans one
  second. The example fades at both ends. With two beats per wave,
  bar phases 0 and 0.5 are dark. Phase 0.25 puts a size-one shell at
  radius 1.075, a ring at 1.15 or a sweep through its center.
- `size` scales distances and widths together. Positions use local
  scan units after material scale. Brightness comes from `strength`
  and a linear RGB color. Invalid inputs return an inactive light.
- Keep the wave off until the clock is ready. An estimated beat grid may
  drift relative to authored cues. For precise hit events, use the song
  time example above. Reset the target and discard pending hand markers
  on a source change, pause or seek.

## Reading the game's own music source

1. Use the toolkit from the same commit, with the packed Quest renderer
   and `SplatAudioResponse` on the scan. Set `focus` to a moving target or
   leave it empty to use the scan origin. Choose the four palette colors
   and the two release times in the inspector.
2. Copy [SplatBandMeter.cs](SplatBandMeter.cs) and
   [SplatMusicInput.cs](SplatMusicInput.cs) into the same game assembly
   under Assets. Reference `SplatXRToolkit.Runtime` if using a custom
   assembly definition. Keep Unity's Audio module enabled.
3. Put `SplatMusicInput` on a dedicated GameObject with a single
   `AudioSource`. Keep the listener and sound effects on separate objects.
   Assign the response in the inspector. Use a regular music clip and leave
   Play On Awake off for explicit startup. This filter reads the samples at
   its position in Unity's filter chain. Source and mixer volume, spatial
   processing and the headset volume can differ from the measured signal.
4. After setting the clip and unmuting, call `input.ResetTrack()` before
   `source.Play()` for a new song. This clears the beat and the bands on
   success. For a restart, seek or resume that should preserve gameplay
   hits, use `input.PreparePlayback()` immediately before playing instead.
   Both return false if the input cannot be armed. Playback is owned by
   the game and can continue independently. Keep calling `response.Hit`
   or `HitAt` from your game.
5. On a scan change clear old game markers, call `response.ResetSignals()`
   and prepare the input again for the new target. For a same-frame
   stop/restart or seek on the same clip, call the chosen preparation
   method explicitly. The automatic checks run once per Update. Avoid
   preparing every frame because each preparation creates a fresh queue.

For a first local effect try `colorRadius = 0.8` in world units,
`pulseRadius = 0.6` in scan-local units, `colorMix = 0.35` and
`motion = 0.4`. By default the larger of bass and hit drives the pulse. Negative motion contracts the shape. For a scene-wide color
effect set both radii to zero. A concurrent shape animation takes priority
over this extra displacement. Physics uses the resting mesh. A live target
can move every frame. Replacing it discards pending band input. To cancel
a gameplay hit as well, call `ResetSignals` explicitly. A destroyed target
clears the effect.

## Timing, calibration and diagnostics

The analyzer uses second-order Butterworth splits at 180 and 2400 Hz.
It averages channel powers, so stereo channels with opposite signs still
register. Windows are 20 ms for bass and 10 ms for the other bands, stepped
every 5 ms. The windows overlap and the bands have gradual crossovers.
The default RMS levels for full response are 0.20, 0.12 and 0.06.
Lower them to increase sensitivity. Start with a noise floor of 0.001.
Keep each full-scale value above the floor.

The mixer queues measurements for the main thread. A measurement starts
at its window midpoint relative to callback availability. To age unread
measurements we also count the samples delivered since that window. This
prevents an old bass peak from appearing current when several callbacks
arrive together. The counter keeps advancing even on queue overflow.
The reader keeps the largest decayed value in each band and rejects new
packets older than 250 ms. This estimates input age. Audio buffering,
display delay and events already sent to a scan are outside this estimate.
Use the game's timed events for precise hits. The adapter measures
energy, with no beat detection or automatic lip sync.

A fully silent block after a gap of at least one 20 ms window clears the
filter history. A gap exceeding 100 ms beyond the block's duration also
discards queued measurements unless prior samples account for the wait
and audio continues. The timing check allows up to 250 ms of buffered
samples and one 5 ms step of jitter. Short unannounced pauses followed
by nonzero audio can look like delayed callbacks. Use `PreparePlayback`
or `ResetTrack` before restarting. Neither timing check changes audio
or the game's hit clock.

This sample assumes one audio producer and one main-thread reader. It
supports 1 to 8 channels and 8 to 192 kHz output. The queue holds 64
messages. An overloaded writer drops new measurements without waiting.
Inspect `DroppedPackets` and `RejectedBlocks` on the main thread while
playing. Both counters belong to the current meter and restart when it is
replaced. Muting the source, losing focus, a detected pause or a device
change discards prior band input. Explicitly rearm after changing targets
or sources to capture the first intended callback. A frame gap can hide a
brief pause from Update.

See the [toolkit setup](../../SplatXRToolkit/README.md) and Unity's
[OnAudioFilterRead documentation](https://docs.unity.com/en-us/engine/6000.6/script-reference/unityengine/monobehaviour/onaudiofilterread)
for the audio thread rules. The optional [single pulse example](../QuestAudioPulse/README.md)
is independent. Do not have both scripts drive the same scan's pulse.

## Reproducing the meter checks

With the .NET 10 SDK or a compatible later SDK, run the following from
this directory. Only the optional checks use this SDK. The Unity adapter
does not need it.

```sh
dotnet run --project Checks/MeterChecks.csproj -c Release
```

The [checks](Checks/MeterChecks.cs) use generated numeric buffers, with
no audio device. They cover regular and delayed blocks, active input
after prebuffering, silent gaps, overflow, channel layout changes,
concurrent queue access and allocations after warmup. Timing output
describes the computer running the checks. Copy only the adapter scripts
into Unity. The test project stays outside the game.
