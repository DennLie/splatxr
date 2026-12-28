# Audio-reactive fields

A field moves the packed splat centers and changes their color. Programs
use one song clock and one set of band values for both eyes. The component
does not play audio or open an input device. Feed it the levels from an
existing game or the [optional band meter](README.md).

## One call per frame

Use the packed Quest path with the standard SplatXR shader on a uniformly
scaled hierarchy. Attach `SplatAudioResponse` to the scan. Call this from
the main thread before the renderer draws, using the same writer each frame.

```csharp
using SplatXR;
using UnityEngine;

public static class MusicSurface
{
    public static bool Submit(SplatAudioResponse receiver, QuestFieldPattern effect,
        Vector3 localCenter, double songBeats, Vector3 bands, float attack, float amount)
    {
        if (!receiver) return false;
        QuestSplatField sample = QuestSplatField.Sample(effect, localCenter, songBeats,
            bands, attack, amount, size: 1f, radius: 0f);
        return receiver.SetFieldFrame(sample);
    }
}
```

- `songBeats` is the nonnegative absolute position, including the fraction
  of the current beat. For a constant tempo this is song seconds times BPM
  divided by 60. Use the game's actual timeline across tempo changes.
- `bands` contains bass, midrange and treble envelopes in that order.
  `attack` is an onset envelope. Both accept values between 0 and 1.
  Use smoothed envelopes for sustained motion. A one-frame onset alone
  produces a one-frame movement. Do not square the overall level a second time.
- `amount` is the independent visual intensity in [0, 1]. Try 0.35 before
  increasing it. Ease it down before changing the pattern, then back up.
  Fade to zero around a seek or a discontinuous music loop.
- `localCenter`, `size` and `radius` use local coordinates after the
  material scale. To follow a game target in world space, call
  `scan.transform.InverseTransformPoint(target.position)` each frame.
  Size sets the wavelength and spatial scale. Radius zero covers the scan.
  A positive radius applies a soft spherical mask around the target.
- `sample.WithPalette(cold, middle, hot)` returns a new sample. Supply
  linear RGB vectors. The two-stop overload interpolates the middle.
- Silence, zero intensity, an invalid sample, or `default` clears the field.
  A field also expires when its writer misses the next Unity frame.
  `ResetSignals()` clears the other envelopes as well.
- The boolean result acknowledges receipt. Inspect
  `renderer.QuestLastSubmission.InFrame(Time.frameCount)` and
  `renderer.QuestLastSubmission.GameField` after drawing. An inactive or
  unsupported draw reports `Off`. These values do not measure display rate.

## Program IDs

| Family | First three | Next three |
| --- | --- | --- |
| Waves | 1 `Shockwave`, 2 `Tide`, 3 `Equalizer` | 4 `Heartbeat`, 5 `Aurora`, 6 `Plasma` |
| Cells | 7 `VoxelWave`, 8 `Mosaic`, 9 `Checker` | 10 `PixelDust`, 11 `Glitch`, 12 `Rain` |
| Orbit | 13 `Vortex`, 14 `Helix`, 15 `Gravity` | 16 `Lotus`, 17 `Harp`, 18 `Crystal` |
| Bursts | 19 `Comets`, 20 `Fountain`, 21 `Supernova` | 22 `Fireworks`, 23 `Shards`, 24 `Fireflies` |

Radial hits from `SetPulseFrame` can accompany a field. A nonzero local
twist takes precedence. Light waves and hit masks use the original
positions. Spatial tint and the analytic sphere shadow follow the displaced
world centers. Other material effects, orthographic cameras and unpacked
draws retain their original paths. A different effect shader can therefore
temporarily suppress the field.

## Optional geometry

Reference the shader **SplatXR/QuestFieldFragments** from a serialized
shader field in the player scene so it is included in builds. After a
successful library scene change, call
`int anchors = library.PrepareFieldFragments(shader, entry)` on the main
thread. Here `entry` is the viewpoint in the original dataset coordinates
**before** material scale. Prepare once at load time. Use
`library.ClearFieldFragments()` to release the mesh early. A scene swap
also releases it. Invalid preparation clears an existing mesh and returns 0.

The mesh has at most 4,704 pieces. It samples up to 65,536 original points
into a sparse cube map around the entry position and keeps the nearest
sample per occupied bin. Each firework group launches from a member of its
own cluster. This is an entry-view approximation. The splats do not write
a surface depth map, so pieces may overlap nearer splats after walking.
The pieces have no physics colliders, harmonic lighting or sphere shadow.

Only programs 7–12 and 18–24 submit the optional draw. It is skipped on
cropped views, temporary coverage, a fully transparent scan and backdrop
draws. `QuestSubmission.FragmentCount` counts submitted mesh pieces per
scan pass before visibility and lifetime tests. It is separate from the
splat budget. The focused scan path composites the scan first and draws
the pieces at camera resolution. Portal commands include both layers.
A larger fragment count or brighter image is no guarantee of higher quality.
Profile application frame times on the target headset.

## Spatial limits and selection

The vertex shader maps centers back to their original distance from the
published sort eye. The displacement before radial reprojection is bounded
by 9 percent of that distance and 0.45 world units. Motion fades near the
viewer and at the edge of the selected view. The extra mesh has independent
flight bounds. Neither path drives the camera.

The shared order remains an approximation for each individual eye. Smooth
waves and the vortex transform local axes. Piecewise motion and spatial
gain are local approximations. A proxy and its children may fall on opposite
sides of a cell border. A source ID remains the ID of an original point.
Selection, physics, culling and CPU queries use the resting scan. For precise
picking, fade the motion out, clear hit overrides and wait for an unmodified
submission before aiming. Use a matching visible object and collider for a
moving gameplay target.
