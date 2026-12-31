# Drawing a room and movable scans together

Use one `QuestSceneLibrary`, base renderer and transform for each scan.
Bind them to one `QuestScanGroup` before the renderer updates. Its first
member supplies the shared eye data, projection buffer, isolated scan
and composite pass. Every member keeps its own selection, colour,
LoD blend, field and object transform. Set local budgets before binding.

For example, to move a 24,000-splat prop around a 200,000-entry room
view, reserve 24,000 of the 200,000 entries for the prop. Start with the
prop hidden. Load both archives and select packed splats, precise room
sorting, trim edges and dense proxies. Use a linear built-in forward
camera with MSAA disabled. Prepare shared projection on the room before
the first draw.

```csharp
const int maxTotal = 400000, budget = 200000, propCount = 24000;
int capacity = QuestScanGroup.RequiredEntries(maxTotal);
bool ready = room.PrepareScanProjection(eyes, project, prepared, capacity);
if (ready)
{
    room.UseScanProjection = true;
    roomRenderer.questScanComposite = composite;
    roomRenderer.questIsolatedScanSide = 592;
    roomRenderer.questSplatBudget = budget - propCount;
    propRenderer.questSplatBudget = propCount;
    if (QuestScanGroup.TryCreate(room, maxTotal, out var group, prop))
    {
        group.Limit = budget;
        activeGroup = group;
        propMesh.enabled = true;
    }
    else roomRenderer.questSplatBudget = budget;
}
```

The example assumes a new projection. If the room already has a
projection prepared at the required capacity, reuse it. For additional
props, pass their libraries in the same order on each bind. Subtract
each reservation from the room. Keep the member instances enabled and
retain the group for the duration of the shared view. Use a transform
whose pivot is on the object's base for placement on a support plane.
A scan group supplies drawing only. The host still owns interaction,
colliders, tracking, anchors and placement constraints.
The [placement example](Placement.md) adds two-controller picking,
movement, height alignment and rollback for multiple upright models.

## Visibility and cost

* After all renderers have updated, inspect `QueuedInFrame(Time.frameCount)`,
  `Count` and `Status`. A queued pass can still be rejected if the
  camera changes before execution. Per-renderer counters remain local.
* All sources supply their latest accepted lists. On first bind the
  group may wait for a new selection. An active prop outside the view
  can submit an empty list. A missing participant cannot substitute an
  empty list. A partial composite would give the wrong depth order.
* Decrease the local budgets first and wait for accepted counts before
  reducing `Limit`. Over-capacity frames suppress the whole group. If
  setup fails, disable the prop mesh, dispose the group and restore the
  original room budget. Follow the same sequence before replacing an
  archive or leaving grouped rendering.
* A common 16-bit radial key orders splats across sources, then member
  order and local traversal break ties. This is a shared stereo
  approximation. The two eyes retain separate projected positions and
  ellipses. Moving the head or a model can require a new order. At
  400,000 entries, the GPU target map needs another 1,600,000 bytes
  in the projection buffer. The extra CPU buffers and the prop's own
  resident data also need space. Measure both CPU and GPU time.

The first member alone can submit flying fragments. To use a combined
motion and painting, prepare the local paint layer on each participating
scan that needs it. Return to ordinary rendering for portals, directional
colour, a sphere shadow, radial hit effects, temporary coverage and other
incompatible settings. Release the group before a [passage](Passages.md).

## Keep the room visible while a group waits

For two compatible scans, check `QuestScanGroup.SupportsPair(camera, room, prop)`
before displaying the prop. After both renderers have updated, an isolated
room may use `group.TryQueueWaitingRoom(camera, room, prop)` once in the same
frame if the group reports `Waiting`. The room keeps its own verified order
and settings. The group count remains zero. Read the room submission for
what was drawn. No second selection runs.

With several movable scans, cache the same array for admission, binding
and fallback. For two 24,000-entry props at 300,000 total, give the room
252,000 entries. Wait for the room's accepted list to fit the smaller
budget before binding, then enable both prop meshes. The example uses
the prepared projection and maximum capacity from above.

```csharp
const int groupBudget = 300000;
var props = new[] { first, second };
if (QuestScanGroup.SupportsGroup(camera, room, props) &&
    QuestScanGroup.TryCreate(room, maxTotal, out var group, props))
{
    group.Limit = groupBudget;
    activeGroup = group;
    firstMesh.enabled = secondMesh.enabled = true;
}

// In LateUpdate, after the room and both props have submitted their offers.
if (activeGroup != null && activeGroup.Status == QuestScanGroupStatus.Waiting)
    activeGroup.TryQueueWaitingRoomForGroup(camera, room, props);
```

All members must match their original binding and this frame's transforms.
A waiting frame draws the room alone. No subset of the props is merged.
Missing offers, a changed view or material, over-capacity and incompatible
modes reject the request. A later change of camera can remove the queued
command before rendering. Restore standalone room mode on a persistent
failure. Disable any [extra brush marks](BrushMarks.md) while in the group.

## Moving through a detail transition

A freshly published precise selection can reuse its spatial traversal
and depth keys. During a compatible detail fade, the group restores
each outgoing parent before its four incoming children, then checks
the entire order against the published indices and bucket ends. A
stale worker, incompatible layout or failed check falls back to the
ordinary capture path. The fade still counts towards the shared limit.
Group order is recomputed for the current transforms.

For a performance comparison keep both prop budgets, their transforms,
the music sample and the view sequence fixed. Separate still frames,
head translation, prop motion and active detail fades. Check the
submitted counts, the per-source target map and frames with a missing
room before comparing CPU time. A faster group sort cannot establish
the headset frame rate.
