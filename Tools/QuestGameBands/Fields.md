# Audio-reactive fields

A field moves splats or paints their surfaces in three dimensions. Programs
use one song clock and one set of band values for both eyes. The component
does not play audio or open an input device. Feed it the levels from an
existing game or the [optional band meter](README.md). For independent
motion, pigment, light and hand controls see [Mixing](Mixing.md).
See [Scan transitions and shader warmup](Passages.md) for beat-driven
scene changes and preparing a field during loading. See [Drawing a room
and movable scans together](Grouping.md) for a shared stereo pass.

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
            bands, attack, amount, size: 1f, radius: 0f).WithQuietZone();
        return receiver.SetFieldFrame(sample);
    }
}
```

The sample protects a two-metre horizontal radius around the current
viewer, even while walking or turning away. `WithQuietZone(metres)` uses
world up, so the floor directly beneath the player stays still even in
a rotated scan. It also checks the footprint of each resting Gaussian
and the full swept segment of each flying piece. Inside this zone
only a small, slow color wash may vary with time. The next 1.35 metres
ease into the full motion. The separate influence sphere still sets
the outer limit. This control acts on the packed music field and its
two optional contacts. It cannot limit animation by an unrelated
component or a different material.

The default for a direct legacy `Sample` call is zero. Set the quiet
zone each frame on the final sample, before `SetFieldFrame`. Zero
restores the original behavior. A negative, nonfinite or greater
than ten metre radius disables that field for this frame.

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
- Zero intensity, an invalid sample, or `default` clears the field.
  Silence clears a motion program and keeps a painting stationary.
  A field also expires when its writer misses the next Unity frame.
  `ResetSignals()` clears the other envelopes as well.
- The boolean result acknowledges receipt. Inspect
  `renderer.QuestLastSubmission.InFrame(Time.frameCount)` and
  `renderer.QuestLastSubmission.GameField` after drawing. An inactive or
  unsupported draw reports `Off`. These values do not measure display rate.

## Let the player walk through the pattern

Keep `localCenter` at a fixed point in the scan if the cells should stay
aligned with walls or furniture. Apply a second position to the sample
before passing it to `SetFieldFrame`. The player can now light up nearby
cells without changing the grid, orbit phase or launch positions.

```csharp
if (!tracked) sample = default;
else
{
    var t = receiver.transform;
    float metresPerUnit = t.TransformVector(Vector3.right).magnitude;
    var player = t.InverseTransformPoint(trackedBody.position);
    sample = sample.WithInfluence(player, 8f / metresPerUnit);
}
```

Use a nonzero, uniform transform and a valid tracked pose. Both positions
are already in local space after material scaling. The radius in this
example is eight world metres. Use a smaller radius for a local response
around a distant object. Near the player's head the renderer fades
movement independently, so a small sphere around the player can miss
every visible surface. This controls the surrounding scan. It does not
create a tracked avatar.

`WithInfluence` replaces the previous spherical mask. At half radius
the mask multiplies the effect level by 0.5625. At or beyond the radius
the mask is zero. Radius zero explicitly restores full range. An invalid
center, a negative radius, or a positive radius outside 0.01 to 10,000
local units clears the field. Submit a default field on tracking loss.
If the optional emitter sits outside the mask its accent disappears too.
The free pieces use their launch point for this test.

Use the renderer and both field includes from the same package. The three
unused fourth components of the palette uniforms carry the local offset
from the fixed origin. A zero offset preserves the original response.

## Program IDs

| Family | First three | Next three |
| --- | --- | --- |
| Waves | 1 `Shockwave`, 2 `Tide`, 3 `Equalizer` | 4 `Heartbeat`, 5 `Aurora`, 6 `Plasma` |
| Cells | 7 `VoxelWave`, 8 `Mosaic`, 9 `Checker` | 10 `PixelDust`, 11 `Glitch`, 12 `Rain` |
| Orbit | 13 `Vortex`, 14 `Helix`, 15 `Gravity` | 16 `Lotus`, 17 `Harp`, 18 `Crystal` |
| Bursts | 19 `Comets`, 20 `Fountain`, 21 `Supernova` | 22 `Fireworks`, 23 `Shards`, 24 `Fireflies` |

| IDs | Family | Programs in ID order |
| --- | --- | --- |
| 25–30 | Mechanics | `Fan`, `Paperfold`, `Zipper`, `Hourglass`, `Letterpress`, `VaultDial` |
| 31–36 | Nature | `Honeycomb`, `Fern`, `Coral`, `Pearl`, `Bubbles`, `Veins` |
| 37–42 | Optics | `Lens`, `Moire`, `NeonCut`, `Radar`, `Caustics`, `Cyanotype` |
| 43–48 | Stage | `Curtain`, `Ribbon`, `Ink`, `Embers`, `Weave`, `Spotlight` |
| 49–54 | Sculpture | `Turbulence`, `Fracture`, `Terraces`, `Smear`, `WaveTrain`, `Triad` |
| 55–60 | Resonance | `Crown`, `Strata`, `ResonantGlass`, `Membrane`, `Drop`, `ResonantSphere` |
| 61–70 | Studio | `Oil`, `Impression`, `Wash`, `Stipple`, `Knife`, `Woodcut`, `Charcoal`, `Engraving`, `Screenprint`, `Blueprint` |
| 71–80 | Canvas | `LeadGlass`, `Kintsugi`, `Tessera`, `Fresco`, `LoomGobelin`, `Cubist`, `Cutout`, `PopDots`, `Fauve`, `NegativeSpace` |
| 81–90 | Kinetic | `Concertina`, `Pendulum`, `Escapement`, `Carousel`, `Typewriter`, `Elevator`, `Gyroscope`, `Drawbridge`, `Windmill`, `Scissors` |
| 91–100 | Earth | `Avalanche`, `Dunes`, `Geyser`, `Fault`, `Lava`, `Sinkhole`, `Basalt`, `Geode`, `Fossil`, `Quicksand` |
| 101–110 | Space | `SolarFlare`, `Pulsar`, `Eclipse`, `Meteor`, `GravityLens`, `StarMap`, `Satellite`, `SolarSail`, `Nebula`, `Quasar` |
| 111–120 | Swarm | `FrogHop`, `Moth`, `Jelly`, `Kelp`, `Flock`, `Pawprints`, `Caterpillar`, `Peacock`, `Shell`, `Cactus` |
| 121–130 | Band | `Strings`, `Drumsticks`, `Bell`, `Breath`, `Bow`, `Keys`, `Reed`, `Vinyl`, `Conductor`, `Orchestra` |
| 131–140 | Illusion | `Kaleidoscope`, `Infinity`, `Hypnotic`, `OpTunnel`, `Prism`, `Truchet`, `Spiro`, `Rorschach`, `Lissajous`, `Tachyon` |
| 141–150 | City | `BlueprintRise`, `Archway`, `Shutters`, `Escalator`, `Canopy`, `Vault`, `Domino`, `Stadium`, `Crane`, `Metropolis` |
| 151–160 | Physics | `Pinball`, `Magnetic`, `Elastic`, `Rope`, `Slinky`, `Droplet`, `Billiards`, `TarPit`, `Compass`, `Sailboat` |

All 160 IDs refer to separate shader programs. Each family shares one
variant and its own uniform program selector. The prepared path has 21
kernels for a single page and 21 for multiple pages, including the two
plain drawing kernels. Keep the updated shader includes, standard material
shader and compute asset together. A first draw of each variant can incur
driver compilation time. Test cold transitions separately from steady use.

### Paint a stationary scan

IDs 61 through 80 change the pigment and shape of each Gaussian. The
brush follows the broad face of the splat. The grain is anchored in
scan space and the same for both eyes. Keep calling the input during
silence for a walkable painting. Use `default` to remove it.

```csharp
var art = QuestSplatField.Sample(QuestFieldPattern.Oil, localCenter,
    0.0, Vector3.zero, 0f, amount: .8f).WithQuietZone();
receiver.SetFieldFrame(art);
```

With a song, use the same smoothed levels as for the motion programs.
The quiet cylinder disables brush stretching and audio modulation there.
The stationary pigment remains visible. The paint recipes take their
pigment from the source color and their own material rules. A replacement
palette applies to the motion programs.

Radial hits from `SetPulseFrame` can accompany a field. A nonzero local
twist takes precedence. Light waves and hit masks use the original
positions. Spatial tint, directional color and the analytic sphere shadow
follow the displaced surface at the current pose. Other material effects,
orthographic cameras and unpacked draws retain their original paths.
A different effect shader can temporarily suppress the field.

## Optional geometry

Reference the shader **SplatXR/QuestFieldFragments** from a serialized
shader field in the player scene so it is included in builds. After a
successful library scene change, call
`int anchors = library.PrepareFieldFragments(shader, entry)` on the main
thread. Use the loaded scan coordinates for `entry` (X already reflected),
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

Trails in Comets, Fountain and Fireworks keep both end faces. The four
transparent walls do not need rasterization. Supernova still uses its
whole cube while charging.

### Share flight work across both eyes

Assign **QuestFieldFlights.compute** (next to the fragment shader) to a
serialized `ComputeShader` field, for example `flightShader`. To opt in on
scene load, use
`int anchors = library.PrepareSharedFieldFragments(shader, entry, flightShader)`.
Keep both shader assets referenced for the lifetime of the scene.

The scan command buffer evaluates one trajectory per piece just before
the scan. Both eyes still project and clip the moving corners separately.
Each active camera submission records its own beat, colors and origin.
The GPU holds 32 bytes of source and 80 bytes of scratch space per piece
(up to 526,848 bytes per prepared mesh). It does not read back trajectories.
A portal pair, an ordinary direct draw or a device without the required
compute and vertex buffer support uses vertex animation. Passing a null
compute shader keeps that path available as well. The original two-argument
method continues to use vertex animation.

`QuestSubmission.PreparedFlight` indicates that the shared calculation was
queued for this scan. Measure it together with `FragmentCount` and the
actual presentation cadence. Removing or replacing the mesh takes effect
on the next submission. An already queued scan or pair finishes with the
previous geometry. Source opacity at or below half an 8-bit step is suppressed
so a faint fragment cannot leave color behind when alpha rounds to zero.

### Optional first use during loading

To exercise the prepared draw once, request `library.RequestFieldWarmup()`
in an early `Update` during loading, after the mesh is ready. This can add
work to that frame. Use a flag to call it only once. If a loading coroutine
resumes after the renderer's `Update`, set the flag there and consume it in
the following early `Update`. Use a script execution order earlier than the
renderer, such as `[DefaultExecutionOrder(-500)]`.

The call returns whether the request was accepted. It expires in the same
frame. A live field takes precedence. A normal idle scan uses the shared
kernel and a capped mesh with zero music and zero motion strength. A direct
or portal submission uses no warmup. In the intended camera's post-render
callback, check the current frame's `QuestSubmission.FlightWarmup` and
`library.HasAttachedWarmup(camera)` together. See the [loading example](Passages.md#preparing-effects-during-loading).
`PreparedFlight` and `FragmentCount` still refer to active animation.
Presentation and driver residency require separate measurements.

## Optional projection of both eyes

An isolated scan can evaluate each entry once and store both screen
ellipses before drawing its quads. This works independently of the flight
mesh. Keep explicit references to **QuestScanEyes.shader**,
**QuestScanProjection.compute** and **QuestScanPrepared.shader** in the
player. For example, on a component with these three serialized fields,
call the method once after a successful load has finished.

```csharp
[SerializeField] Shader eyeShader, projectedShader;
[SerializeField] ComputeShader projectionShader;

bool PreparePair(QuestSceneLibrary library)
{
    // Allow up to 400,000 entries and 80 simultaneous transition entries.
    return library.PrepareScanProjection(eyeShader, projectionShader, projectedShader, 400080);
}
```

A successful call enables the path for the current scan. Size the buffer
for the physical list, including any pairs used to fade between detail
levels. It takes 64 bytes per entry (24.42 MiB in the example), independent
of the source scan size. Replacing the scan releases its resources. Setting
`library.UseScanProjection = false` keeps the allocation and switches
back on the next submission. Setting it to true reuses the allocation.
A second preparation for the same scan returns false.

For each eligible submission the camera records its projection and view
columns to a 9 × 1 floating point array with a slice per eye. A compute
pass projects the list using the two sets of matrices, even when the eye
directions differ. It reads no pixels back to the CPU. Per-eye clipping,
the Gaussian falloff, the sorted order and the full-size composite remain
part of drawing. Both eyes use the same full-precision trim value. Clipping
and the warp at the edge of the focus region are per eye. Proxy coverage
is stored losslessly as a 10-bit index derived from the proxy's original
opacity, before transparency or level transitions. Layout 3 keeps the
upper 24 bits of each RGB component with round-to-nearest-even after the
music tint. This preserves all finite source half colors. Alpha keeps its
existing half precision. The compact record still uses 64 bytes per entry.
Check quality and frame times on the target device.

Update the projection compute and display shader assets together. The
renderer checks the kernel names and the display shader's layout tag
before using the buffer. With older assets it keeps the vertex path.

The path requires Vulkan or D3D11, a linear built-in forward renderer,
a packed scan with dense proxies and edge trimming, and an isolated
focused scan without shared camera depth. Keep the existing scan
composite assigned and set `questIsolatedScanSide` below both target
dimensions, for example 704 for 1042 × 1092. Use isolation only when the
scan can safely ignore all opaque scene depth. Portals, a cropped list,
temporary coverage, custom color controls, directional colors, local
hits, sphere shadows, thin-splat filtering and corrected shape rendering
continue to use the other paths. All 160 programs can use the
prepared projection. A compatible view and list are checked again on
each submission. Exceeding capacity keeps the whole list on the vertex
path. `QuestSubmission.PreparedProjection` reports what was queued.
A subsequent camera change can cancel that submission or switch to
vertex drawing before culling.

## Place a field with a controller

The same preparation builds a finer grid for pointing. It holds at most
18,816 original slot indices, independent of the current LoD. For the
common case of unit material scale and a rigid scan transform, add this
method to `MusicSurface` and pass a tracked controller ray.

```csharp
public static bool Aim(QuestSceneLibrary scan, Ray worldRay,
    out Vector3 localCenter, out int sourceIndex)
{
    localCenter = default;
    sourceIndex = -1;
    if (!scan) return false;
    var root = scan.transform;
    var ray = new Ray(root.InverseTransformPoint(worldRay.origin),
        root.InverseTransformDirection(worldRay.direction));
    return scan.TryFindFieldAnchor(ray, .9f, 18f, 7f, out localCenter, out sourceIndex);
}
```

The example accepts a point 0.9 to 18 scan units from the controller,
within 7 degrees. The smallest angle wins, with distance as the tiebreaker.
Call on the main thread. The function returns false during a load, without
a prepared grid or when no candidate qualifies. Do not retain the old
source index across a change of scene. The controller does not need to
remain tracked once a placement has been confirmed.

To reject targets close to the headset or outside the view, pass a cached
`Predicate<Vector3>` before the two `out` arguments. The filter receives
scan-local centers and runs synchronously on potential improvements only.
A rejected point leaves other candidates in the cone eligible. This matters
when the controller is held close to the body. Keep the filter free of scene
changes and use the same test again on release.

All query values are in the loaded scan before material scale. Do not
mirror X a second time. For a positive uniform material scale other than
one, divide the local ray origin and local ranges by that scale. Multiply
the returned point by that scale before passing it to `Submit`.

Show a reticle at the proposed point. Reject a release after tracking
loss. Fade motion down, move the field origin while its gain is zero,
then fade up. The origin controls the spatial pattern. This query is sparse
and can select a point behind another surface. Use a collider for a gameplay hit.

To launch an accent at the confirmed point, call
`receiver.SetFieldFrame(sample.WithEmitter())` instead of passing the
unmodified sample in `Submit`. Reuse the confirmed origin until the next
placement. For the 13 programs with prepared pieces this redirects up to
128 of them (one sixth rounded up, capped at 128). Preparation creates two immutable
materials sharing one mesh. A draw uses just one of them. Fireworks
launch two shells two beats apart,
while other clusters remain distributed across the scan. An unchanged
sample or `WithEmitter(false)` restores the original distribution.
Changing the palette preserves the choice. This option is inert in
silence and in all programs without optional flying pieces.

The range and opacity tests still apply to the point. In particular,
an accent fades out within 1.58 metres of the current view position and disappears
at 0.95 metres. A point close to the controller can be closer still to
the viewer. Show a distance cue if direct feedback is essential.

## Spatial limits and selection

The field starts from the current shared eye. It limits each displacement
to 9 percent of the current distance and 0.45 world units before reprojection.
The resulting ray meets a sphere centered on the eye that sorted this list.
Its radius is the original point's distance from that sorting eye. This
keeps the radial key while the next selection is pending. For a presorted
transition the key belongs to the captured eye.

At the same head pose and beat, replacing an order can still slightly
change stereo disparity. Lighting uses the live surface before this depth
correction. It stays in place through a sort handoff. Motion fades near
the viewer and at the edge of the shared view. If the two eyes used for
the live pose and the order differ by 30 to 40 percent of a point's current
distance, the field also fades the displacement for that point. Larger
jumps suppress it until a sufficiently recent order arrives. Color remains
active. The unsorted flight mesh uses the current head position and has
independent bounds. Neither path drives the camera.

The shared order remains an approximation for each individual eye. Smooth
waves and the vortex transform local axes. Piecewise motion and spatial
gain are local approximations. A proxy and its children may fall on opposite
sides of a cell border. A source ID remains the ID of an original point.
Selection, physics, culling and CPU queries use the resting scan. For precise
picking, fade the motion out, clear hit overrides and wait for an unmodified
submission before aiming. Use a matching visible object and collider for a
moving gameplay target.
