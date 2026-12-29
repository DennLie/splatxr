# Motion attached to a scan

The optional surface layer uses the same [SXRB anchors](BrushMarks.md)
as the brush renderer. The field moves the scan itself. Three programs
also draw geometry sampled from that scan. In rooms, neighbouring samples
coordinate their motion. Cells unfold in pairs, sparks travel in staggered
waves and fans curl towards shared scan landmarks. Isolated objects
retain their own choreography.

| Pattern | Shape | Initial limit |
| --- | --- | ---: |
| `VoxelWave` (7) | Coloured cells that open along local hinges | 1,792 |
| `Fireworks` (22) | Separate launches at up to six surface sites with drag and gravity | 1,024 |
| `Strings` (121) | Scan-centred vortices in rooms, translucent fans on single subjects | 192 |

Each room anchor follows the closest of six landmarks sampled from the
scan. Its starting point stays attached to the displaced splat. The rotation
axis comes from the projected direction to that landmark. The bass changes
the sweep, the last 13 music samples shape the trail, and the long axis of
the source splat turns the fold. Reversing the sign of that axis leaves the
orbit unchanged. Nearby surfaces breathe together without a new point
buffer or a per-frame CPU search.

For a single subject the same program follows the original tangent frame.
Set the room or subject flag when preparing the anchors. Switching the
palette or the surface opacity does not change this choice. The quiet
cylinder applies to every corner of the moving surface in both modes.

## Prepare once per scan

Keep serialized shader references to `Hidden/SplatXR/QuestBrushMarks` and
`Hidden/SplatXR/QuestScanWings`. Keep the projection shader, compute kernels
and drawing materials from the same package version. Build and verify the
brush set off the main thread as described in the brush guide. Check the
scene ID and generation. Then publish it on the main thread.

```csharp
if (library.PrepareBrushLayer(brushShader, data, stageWings: true))
{
    var brush = library.BrushLayer;
    if (brush.PrepareWings(surfaceShader, isObject, pivot, span))
    {
        brush.Wings.CellLimit = 1024;
        brush.Wings.SparkLimit = 768;
        brush.Wings.FanLimit = 128;
    }
}
```

Supply a pivot in **unscaled scan coordinates**. For an isolated subject
use its centre and a positive characteristic half extent. For a room use
the authored focal point. For its span pass 0.318 times the distance
from the **initial** eye to that point, in the same scan units. Keep this
calibration fixed during travel. The room field also uses each sample's
distance from the scan origin. Centre imported geometry on the starting
camera before packing and keep the model upright with uniform scale.

In large rooms the fixed 45 cm displacement cap makes faraway activity
hard to see. For these three programs its limit increases smoothly beyond
21 m, up to 4.5% of the distance and at most 3.6 m before projection.
The adjustment fades out near screen edges with the same head-centred
projection for both eyes. Check edge coverage separately with asymmetric
or portal cameras. Isolated objects retain the original limit.

The two-argument brush loader omits the CPU data needed to build these
attachments. With staging enabled the brush retains the source set until
preparation succeeds or the scene is released. The layers share the GPU
anchor buffer. Releasing the scene disposes of both layers. Prepare outside
the music loop to avoid allocation and shader setup during playback.

## Drive and inspect

* Assign a matching field with `WithQuietZone(2f)` or a larger radius.
  Both eyes share the pose, the music samples and the cylinder about the
  live head position. A custom field palette affects both layers. A field
  emitter directs a subset of launches toward the chosen start point.
* Use `field.WithSurfaceOpacity(0.35f)` to draw fainter patches for one
  sample. The renderer multiplies the value by `Wings.Opacity` and the
  material transparency. Zero skips the surface and its
  occlusion pass. The scan keeps moving. [Game mixes](Mixing.md) can retain three levels
  independently.
* The wing layer starts enabled. Brush visibility is independent. Use
  `Wings.Reset()` after explicit seeks and track changes. The history
  samples the previous 375 ms. Reset it on a hard mute and omit that
  field. A gradual release can use the normal signal decay.
* For comparisons set `Wings.Opacity` to zero or the matching limit to zero
  to retain the surface motion and skip the additional draw. Disabling
  `Wings.Enabled` opts out of the surface version of the program. Without
  a prepared layer the existing field and fragment behaviour apply on
  single scans. On a prepared layer a disabled surface controls motion
  without restoring the older decorative fragments.
* The extra draw needs the isolated single-scan path, a compatible forward
  camera and a renderable D16 depth buffer. With an active surface field
  and no compatible depth target the new base motion can still run alone.
  Both occlusion modes estimate depth from a subset of scan samples.
  Thin edges can show gaps. Attachments have no separate colliders,
  selection targets or shadow casters. Groups can use the surface field
  on a scan but omit attachments and legacy pieces for these three modes.
* `Wings.SoftOcclusion` defaults to true. For room sparks and fans, up to
  6,144 surface samples build an 88 by 88 R8 depth estimate per eye.
  Five filtered lookups soften occlusion around silhouettes. This can
  attenuate a visible spark or leave a trace beyond an object edge.
  Set the flag to false to compare against hard D16 occlusion. Cells,
  isolated objects, older materials and devices without the required R8
  rendering, blending and filtering support use the D16 path.
* `Wings.FullResolution` defaults to false. For wide translucent fans, set
  it to true to project their triangles directly in the final eye raster.
  This avoids interpolating a straight edge across the nonlinear focus
  transition. The final draw blends in linear light on the camera colour
  target. Hard occlusion uses a private full-sized D16 target. Soft
  occlusion keeps the small R8 estimate. Neither path writes to camera
  depth. Compare coverage and GPU cost at each focus level. Shaders without
  the matching target tag retain the isolated path.
* Read `library.SubmittedWingCount` and `library.SubmittedBrushCount` in
  the camera callback. Both counts precede GPU visibility tests. Compare
  the same view, effect time, scan limit, thermal state and focus level.
  Record app frames, GPU times and switch costs separately. The limits
  count different shapes with different costs. They imply no frame rate.
