# Scan transitions and shader warmup

A passage can release a large source before opening the destination. A
world-space ribbon remains visible during the gap. It has a fixed mesh of
1,536 camera-facing beads. The host chooses the archives, moves their
roots, handles errors and keeps drawing the ribbon while the loader is
busy. There is no correspondence map between unrelated scans.

## Drawing

Keep a single `PassageClock` as a field for the viewer. Keep the same
instance across loads and retries so old tickets cannot match a new load.
Create a `PassageRibbon` with a serialized reference to
`Hidden/SplatXR/PassageRibbon` so the shader survives stripping. Dispose
the ribbon when its owner shuts down.

Use the packed base renderer. Both eyes need the same anchor, clock and
levels. Store the head midpoint in world metres once at the beginning.
Sample the live midpoint every frame. Leave the anchor in the room as
the user moves. Do not recenter on either scan during the passage.

```csharp
// Update before the renderer. Absolute beats include completed loops.
if (requested && !clock.Active && clock.Begin(absoluteBeats))
    anchor = head;

if (clock.Active)
{
    if (musicAvailable)
        clock.Advance(absoluteBeats, bass, treble);
    else
        clock.AdvanceWithoutAudio(deltaSeconds);

    var f = clock.Frame;
    if (clock.Active)
        ribbon.Draw(eyes, anchor, head, f, layer);

    if (scanBound)
    {
        var local = scanRoot.InverseTransformPoint(anchor);
        var field = clock.Active
            ? QuestSplatField.Passage(local, f.Beat64, f.U, f.Bass, f.Treble)
            : default;
        bool accepted = signal.SetFieldFrame(field);
        // Inspect the submission from this camera before releasing a scene.
    }
}
```

Use a uniform transform and a local anchor in the coordinates after
material scaling. Include the ribbon layer in the camera mask. The two
four-beat phases begin on whole beats. Each call changes coverage by at
most 1/48. Keep supplying the clock while loading. When the audio clock
ends, use elapsed seconds once per frame. If music returns, rebase its
beat count to continue from `clock.Beat`. Negative or decreasing inputs
are rejected. The field uses FLOW slot 6. The ordinary programs in slots
0 through 5 keep their IDs. In the submission check `Passage` and
`PassagePhase`, since the shared family reports `GameField = Shockwave`.

Use this mode by itself. Suspend music field, lighting, hand inputs,
secondary objects and portal draws until the exchange is complete. A
passage clears stale colour and pulse overrides at submission. Within
the near cylinder the geometry stays fixed and the image fades with
coverage. Outside it the splats curl toward the light strands.

## One resident archive

1. Save the verified source and destination IDs, source pose and original
   material opacity. Check that the independent ribbon is available
   before starting. Keep submitting the passage at `U = 1` in
   `Covered`. Require a current covered scan submission with a positive
   count and an independently drawn ribbon. A queued draw is insufficient
   evidence that the headset presented the image. Let the host finish a
   covered frame before proceeding.
2. Protect the incoming scan with zero opacity on its private material.
   Call `library.ClearScene()` to release the source. Call
   `clock.ReleaseConfirmed()` once. Only a nonzero ticket starts a
   load. Bind this ticket to the specific request and call
   `LoadVerifiedArchive` or `LoadVerifiedScene`. A regular library
   switch alone keeps the old archive in use until the new one is ready.
3. Check ticket, file name, content ID, load status, errors and the new
   camera submission. Once the incoming scan has the fully covered
   field, restore the saved opacity behind it. Wait for another covered
   frame. Call `clock.Ready(ticket, clock.Beat)` on success. A stale
   ticket cannot reveal an unrelated scene.
4. At `Idle`, clear the field and resume normal controls in the same
   frame. For an emergency stop with a valid resident scan,
   `FinishResident()` returns true. Restore opacity and clear the field.

Before release, `Abort()` reveals the original scan from its current
coverage. During loading, stop the old request and use the fresh
`Pending` ticket to restore the previous archive. On failure call
`Failed(ticket)`. A destination failure requests restoration. A failed
restoration leaves the ribbon active in `RetryRequired`. Show a retry
control and use `Retry()` to issue the next restoration request.

## Preparing effects during loading

A first use may compile a shader variant on the driver. To exercise the
real scan path, publish a packed scan, prepare the selected rendering
path and draw an ordinary isolated scan without a field, game tint,
wave, hit, shadow, directional colour or temporary coverage. Request
one probe per frame before rendering. Keep the requested view size and
page layout consistent with gameplay.

```csharp
// Shared projection requires PrepareScanProjection. A second style
// requires PreparePaintLayer with capacity for this draw.
bool accepted = library.RequestScanWarmup(QuestFieldPattern.VoxelWave,
    sharedProjection: true, painting: QuestFieldPattern.Oil);

// In Camera.onPostRender, where camera is the scan's main camera
QuestScanWarmup sample = library.LastScanWarmup;
bool queued = library.HasAttachedWarmup(camera) &&
    sample.InFrame(Time.frameCount) && sample.SharedProjection &&
    sample.Pattern == QuestFieldPattern.VoxelWave &&
    sample.Painting == QuestFieldPattern.Oil;
```

Use `Off` alone for the base draw. Cover one representative per required
family and the mixed style families in use. The probe draws an opaque
private sample to a small isolated target and leaves the visible list
untouched. An incompatible or missed draw consumes the request. Retry
on another frame with compatible settings. If both vertex and shared
projection are selectable, request each family on both paths before
moving to the next one. Bound the total loading time and retries per
path. Record which slots were confirmed if the deadline expires.

`HasAttachedWarmup` looks for the scan command on this camera at
`BeforeForwardAlpha` in the current frame. The check queries the command
list, so limit it to the loading callbacks. It also covers the separate
[flight warmup](Fields.md#optional-first-use-during-loading). This is
evidence of a queued probe only. Measure actual first-use time, dropped
frames and steady cadence on the target device.

### Prepare the optional surface and brush passes

The field probe above covers the scan. [Brush marks](BrushMarks.md)
and [attached motion](SurfaceMotion.md) have their own graphics passes.
Wait until the brush archive and any wings are installed. Use a single
isolated packed scan before binding a group. Keep the same camera and
colour format as playback. Schedule these probes on separate frames
from flight and ordinary scan requests.

```csharp
// A room with soft occlusion, the four-pass surface shader and the
// camera-resolution surface option. Request once before rendering.
bool accepted = library.RequestLayerWarmup(QuestFieldPattern.Fireworks,
    sharedProjection: true, fullResolution: true);

// In Camera.onPostRender for the intended view, on the same frame.
QuestScanWarmup result = library.LastScanWarmup;
bool prepared = accepted && result.InFrame(Time.frameCount) &&
    result.Pattern == QuestFieldPattern.Fireworks && result.SharedProjection &&
    result.Layer == QuestWarmupLayer.Soft && result.FullLayer &&
    library.HasAttachedWarmup(camera);
```

| Request | Expected layer |
| --- | --- |
| `Oil`, `Woodcut`, `LeadGlass`, `Cubist` | `Brush` for one representative per brush program. Always use `fullResolution: false`. |
| `VoxelWave` | `Solid` when the archive supplied cells. |
| `Fireworks`, `Strings` | `Soft` for a room with supported and enabled soft occlusion. Otherwise `Solid`. |

For surfaces, request the resolution setting you plan to use. The probe
selects the corresponding attachment format on a private 16 × 16 tile.
The soft route also draws the occlusion envelope. A probe uses a single
index and private motion history. It can run with the live layer muted.
It leaves the live limits and opacity intact. A `None` result can mean
that only the scan probe was recorded. Count each pass independently,
use a separate time limit for the extras, and keep loading if an
optional pass is unavailable. The receipt cannot certify GPU completion
or hitch-free switches.
