# Placing multiple scan objects

[ScanPropPlacement.cs](ScanPropPlacement.cs) is an optional Unity input helper.
Copy it into the host project with the example below. It uses UnityEngine,
with no XR package or specific input provider. Drawing is separate.
Set up [a shared scan group](Grouping.md) for depth ordering and keep the
same slots for as long as each model is registered.

Use world metres. Put each scan under its own upright pivot, at the centre
of the footprint at floor level. Keep the scan's native scale, rotation
and origin correction on its child. Give each pivot a clear radius around
the whole object and measure the height from its base. The proxy is a
vertical cylinder, so it remains valid at any yaw. Avoid nonuniform parent
scale. The root must remain stationary outside this controller. Re-register
the pose after moving a separate anchor.

## One room, three independent props

This is the host adapter used by the desktop three-object test. It keeps
a fixed slot per object and changes only the selected transform.

```csharp
using UnityEngine;
using SplatXR.GameInput;

// Each root is a yaw-only pivot at the centre of its object's footprint.
// Keep the original scan orientation and scale on a child.
public sealed class PlacementHost
{
    readonly Transform[] roots;
    readonly ScanPropPlacement edit;
    public int Selected => edit.Selected;
    public bool Busy => edit.Editing || edit.Draining;

    public PlacementHost(int slots)
    {
        edit = new ScanPropPlacement(slots);
        roots = new Transform[slots];
    }

    // Register a loaded prop, without affecting the other roots.
    public bool Add(int slot, Transform root, ScanPropPlacement.Item pose)
    {
        if (!root || (uint)slot >= roots.Length || roots[slot]) return false;
        foreach (var other in roots)
            if (other && (other == root || root.IsChildOf(other) || other.IsChildOf(root))) return false;
        if (!edit.TrySet(slot, pose)) return false;
        roots[slot] = root;
        Apply(slot);
        return true;
    }

    // Unbind the active scan group before unloading its members.
    public bool Remove(int slot)
    {
        if (!edit.Remove(slot)) return false;
        roots[slot] = null;
        return true;
    }

    public ScanPropPlacement.Change Step(double seconds, bool tracked, Vector3 eye,
        in ScanPropPlacement.Hand left, in ScanPropPlacement.Hand right)
    {
        int prior = edit.Selected;
        var change = edit.Step(seconds, tracked, eye, left, right);
        Apply(edit.Editing ? edit.Selected : prior);
        return change;
    }

    // Also use on a focus loss or when leaving the placement tool.
    public void Cancel()
    {
        int prior = edit.Selected;
        if (edit.Cancel()) Apply(prior);
        edit.Step(0, false, default, default, default);
    }

    void Apply(int slot)
    {
        if (edit.TryGet(slot, out var item) && roots[slot])
            roots[slot].SetPositionAndRotation(item.Foot, item.Rotation);
    }
}
```

For example, after loading three archives and checking the calibrated
dimensions, register the three pivot transforms in a fixed order.

```csharp
var controller = new PlacementHost(3);
bool registered =
    controller.Add(0, jugPivot,   new ScanPropPlacement.Item(jugBase,   .138f, .50f)) &&
    controller.Add(1, skullPivot, new ScanPropPlacement.Item(skullBase, .188f, .162f, 11f)) &&
    controller.Add(2, fruitPivot, new ScanPropPlacement.Item(fruitBase, .093f, fruitHeight, -11f));
```

These example measurements describe a particular scale. Use the actual
sizes and foot positions of your own assets. Add is per slot. If the
sequence fails, unwind the accepted slots and leave the room visible.
Register at load time. Do not construct the controller or bind a group
on every frame. For item selection before grabbing, use
`ScanPropPlacement.TryHit` in your own adapter. It returns the nearest
hit and a world-space point, with ties going to the lower slot.

## Input and ownership

* Pass unscaled, monotonic seconds, world-space head position, head tracking
  validity and one hand record per controller to `Step` from Update.
  Apply the transform before the renderer updates. Use the default hand
  value for an absent controller. Use stable device IDs and normalized
  aim rays. Pass an untracked hand with `tracked: false` on tracking loss.
* Pass continuous grip and trigger values from 0 to 1, each stick axis from
  -1 to 1, and the current button mask. Use `Hand.Confirm` for A/X and
  `Hand.Cancel` for B/Y. Derive the mask from the levels, including
  held buttons. Route input to the placement tool while it is active.
  Suppress locomotion, menus, music gestures and shortcuts that would use
  the same input. Wait for `Change.Ready` after confirming or cancelling.
* Let go of the controls before the first grab. Aim and grip to acquire
  the nearest object. Move with the hand. The vertical stick axis changes
  distance and the horizontal axis turns the object. The index trigger
  holds the base level of the nearest other prop, sampled at grab time.
  With just one object it holds that object's initial base level.
* Release to leave a tentative pose, then confirm. The previous pose is
  retained until confirmation, including across a second grab. Cancel
  restores it. If tracking jumps or the input gap exceeds 100 ms, the helper releases
  the hold and leaves the tentative pose available. Call `Cancel()` when
  the application loses focus or exits the placement tool. Feed neutral
  input on return. Unbind before unloading or replacing models.
* To preview a new model or recall a distant one from the host UI, use
  `ScanPropPlacement.TryPreview` with a valid target in reach. On cancel,
  remove the host-side model if the slot was originally empty. This action
  is separate from the sample adapter above.

## Geometry and rendering limits

The grab check uses a finite cylinder including its caps. Supply the ray
distance to the nearest opaque room hit as `Hand.clip` if the host has
a room collider. The default positive infinity means that a wall cannot
mask a grab. This distance affects picking only. The helper does not
infer real surfaces from the scan, constrain motion against room geometry,
or provide physical simulation. Horizontal footprints remain disjoint
throughout each accepted step even at different heights. Stacking is
intentionally excluded. The minimum horizontal clearance from the head
to the footprint is 0.65 m. The pivot stays within 4 m horizontally and
from 1.90 m below to 0.20 m above the head during editing.

For two 24k reservations and a 48k reservation, the room selection has
104k, 204k or 304k slots at a total limit of 200k, 300k or 400k. A
reservation limits the submitted list. A large source can still cost
memory and load time. The 255-slot API limit describes indices. Choose
a much smaller active set based on measurements on the target device.
The helper supplies no scene streaming, durable anchors, shaders or
automatic frame-rate guarantee.

## Checks

With the companion file and [test source](Checks/ScanPropPlacementChecks.cs)
in a Unity test assembly, call `SplatXR.Tests.PlacementChecks.Run()`.
It throws with the failed condition, or returns the number of assertions
including loop iterations. The checks cover picking and clipping,
controller replacement, tracking interruptions, confirmation, rollback,
alignment, obstacle crossings, travel limits and slot reuse.
