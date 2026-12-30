# Drive a scan from game audio

When the game already measures the music, copy [GameAudio.cs](GameAudio.cs)
and [ScanMix.cs](ScanMix.cs) into a runtime assembly that references
`SplatXRToolkit.Runtime`. Use a packed scan with one `SplatAudioResponse`
and a single writer. These files only consume the game's numerical values.

Call the mixer on the main thread once per rendered frame before the stereo
draw. Keep the same instance for a given receiver. In this example the game
supplies a new band measurement about 25 times per second and an absolute
song position at the display rate.

```csharp
using SplatXR;
using SplatXR.GameInput;
using UnityEngine;

public sealed class ScanDriver
{
    readonly ScanMix mix = new ScanMix();

    public bool Render(SplatAudioResponse receiver, in GameAudio capture,
        long bars, double phase, bool allowed, float gain, QuestEffectMix preset,
        Vector3 anchor, QuestLocalPulse left, QuestLocalPulse right)
    {
        return mix.Push(receiver, capture, allowed, gain, preset, anchor,
            left, right, new MusicPosition(bars, phase));
    }

    public void Stop(SplatAudioResponse receiver) => mix.Stop(receiver);
}
```

[Choose a mix](Mixing.md) before calling `Render`. For example,
`QuestEffectMix.Create(QuestFieldPattern.VoxelWave, QuestFieldPattern.Oil)`
combines motion and painting. Prepare the paint layer after each load as
described in the mixing guide. The example uses a two-metre quiet radius.
Pass local scan coordinates after material scaling. Pass `default` for each
hand as soon as the corresponding contact ends.

## Two clocks, one event stream

| Input | Meaning |
| --- | --- |
| `GameAudio.Stream` | Nonnegative source revision. Increase it on seek, source change or analyser reset. |
| `CaptureTicks` | Original positive capture time from the same process clock as `Stopwatch.GetTimestamp()`. Keep the entire packet immutable between measurements. |
| `Bars`, `BarPhase` | Zero-based bar and fractional bar at capture. Phase must be in [0, 1). The example assumes four beats per bar. |
| `Bass`, `Mid`, `High`, `Attack` | Finite normalized values from zero to one. Four zeroes clear the active mix and the onset tail. |
| `EventId` | Nondecreasing event counter. A fresh event needs a larger ID and positive attack. The first valid observation primes the counter. |
| `Sample`, `EventSample` | Optional positions in a common timeline. A new onset falls after the preceding sample and at or before this sample. Leave both at −1 if the producer filters stale events itself. |
| `MusicPosition` | Optional current bar and phase from the game's playback clock. Within a stream the displayed position must advance or hold and cannot predate the packet. |

The render clock can advance between measurements. It cannot change an
event ID or extend the lifetime of a packet. Omitting the optional clock
holds the captured position until a new packet arrives. Use that mode if
the game only supplies one clock. Changing modes must not rewind the
position. Keep the original song counter for scene cues. The visual shader
uses a cycle of 64 beats.

`LastSignal.Fired` belongs to one update. `LastSignal.Onset` is its
decaying envelope with a time constant of 120 ms. Share the result across
both eyes. This example handles the latest measured onset per update.
Queue events in the game if several distinct actions must survive a
single interval.

## Stopping and resuming

- Drive `allowed` from playback, tracking, focus and scene availability.
  Apply the approved gain from zero to one once. A cleared frame is a
  successful submission. Use `LastSignal.Active` to check the input.
- Call `Stop` on pause, focus loss and teardown, including when updates stop.
  Call it again at resume to exclude packets captured while suspended.
  The next observation must be newer than that call.
- Missing clock progress or a capture older than 250 ms clears the mix.
  A backward clock, changed payload under one timestamp, invalid samples
  or a future timestamp also suppress input. The feed remembers the eight
  most recently rejected distinct future timestamps. Keep one process
  timebase and reject timestamps from other clocks at the source.
- For a custom receiver, `AudioFeed.Read` takes the same capture plus the
  current stopwatch ticks and gate. Use `Close` to retain counters across a
  pause or `Reset` to accept a restarted transport. Neither rewinds time.

## Run the synthetic checks

Run from the repository root with the .NET 10 runtime and a compatible SDK.

```sh
dotnet run -c Release --project Tools/QuestGameBands/Checks/AudioFeedChecks.csproj
```

To check the mixed field, supply paths to compatible local managed
assemblies as MSBuild properties and runtime arguments. The second test
also checks the shader clock at 72 and 90 simulated frames per second.

```sh
dotnet run -c Release --project Tools/QuestGameBands/Checks/AudioFeedChecks.csproj \
    -p:UnityCore="$UNITY_CORE" -p:SplatRuntime="$SPLAT_RUNTIME" \
    -- "$UNITY_CORE" "$SPLAT_RUNTIME"
```

These checks use synthetic signal values. They do not play audio, start
the Unity editor or measure application frame rate.
