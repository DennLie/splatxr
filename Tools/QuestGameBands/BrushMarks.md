# Brush marks on an isolated scan

Programs 61 through 80 can draw strokes attached to the original surface.
This layer is optional. The ordinary colour and shape changes still work
when no brush data is loaded. Keep a serialized reference to
`Hidden/SplatXR/QuestBrushMarks` in the player.

## Loading

Use a separate SXRB stream and a trusted manifest for each prepared scan.
Read the stream on a worker with a cancellation token. Check both the
requested generation and the content ID after a scene change. The caller
owns the stream. The reader verifies the complete archive and the restored
payload even when only a subset will be drawn.

```csharp
using var member = entry.Open();
if (entry.Length != storedBytes) throw new InvalidDataException();
var data = QuestBrushSet.Read(member, storedBytes, sceneId, payloadSha256,
    archiveSha256, originalAnchorCount, 16384, QuestBrushLevels.All, token);
```

On the main thread, after the matching scan has been published, attach
the set once. Release the host reference to the set afterwards.

```csharp
if (generation == currentGeneration && library.PrepareBrushLayer(shader, data))
{
    var layer = library.BrushLayer;
    layer.Width = isSingleObject ? .63f : .94f;
    layer.MaxHalfWidth = 40f;
    layer.Limit = 8192;
    layer.Follow(preset);
}
```

The scene owns the buffers and materials. Binding starts with the layer
disabled. Call `Follow` whenever the mix changes, including changes to
mute and motion gain. A beat with no motion must not briefly enable extra
strokes in a mixed program. For standalone paint, set `Enabled` directly
and apply `WithQuietZone(2f)` to the field. Setting `Enabled` to false or
`Limit` to zero cancels the extra draw on the next submission. Changing
scenes releases the old layer.

## Limits and measurement

* Use the focused, isolated scan path on Vulkan or Direct3D 11. The
  brush layer requires a single painting field, at least two metres of
  quiet radius and an unmodified scan mesh. Grouped scans, shadow mode,
  cropping, temporary coverage and deformation use their normal paths.
* A stable spatial subset keeps lower limits from removing a whole side
  of the subject. Both eyes use the same order. Each eye projects the
  strokes separately. The horizontal distance test includes the stroke
  extent around the viewer. Keep the scene upright with uniform scale.
* Strokes are sorted against other strokes and composited over the
  painted scan before the existing focus resolve. They have no separate
  depth test against individual Gaussians or room geometry. Thin silhouettes
  and overlapping surfaces can show through. Physics, source selection
  and shadow receivers continue to use the scan.
* Each resident anchor consumes 32 bytes of GPU data and a four-byte
  index, plus the CPU order, point data and two histograms. Rotating
  can require a CPU sort and index upload. The draw increases fragment
  work even though the render target is shared. `MaxHalfWidth` caps
  both projected axes before final perspective and focus mapping.
* Read `library.SubmittedBrushCount` in the main camera callback for the
  current frame. The count is measured before GPU visibility tests.
  Compare identical views with the layer off and on, at fixed scan limit,
  focus, hit state, motion, music and target rate. Separate cold switches
  from continuous head turns and report both app frames and GPU times.
