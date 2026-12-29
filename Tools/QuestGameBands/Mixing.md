# Combining music effects on a packed scan

Use the [field catalogue](Fields.md) to choose one of 140 motion programs
and one of 20 spatial paintings. A preset can also carry a light wave and
up to two local radial contacts. A single time and a single sample drive
both eyes. This API has no game, playback or tracking dependencies.

## Scene setup

Add `SplatAudioResponse` to the same object as the packed renderer.
Use the standard SplatXR material and a uniform world scale. Supply
`QuestScanProjection.compute` as a serialized reference. After each
successful scene load, call the following once on the main thread.

```csharp
bool canLayerPaint = library.PreparePaintLayer(projectionCompute, 400000);
```

This optional allocation lasts until the scene is released. Allow room for
the largest published order, including any overlapping LoD levels. Each
entry reserves 12 bytes, or 4.8 MB for 400,000 entries. The writer copies
the selected index and adds two packed words for pigment and brush shape.
It dispatches once for the current order when both layers are active.
The original sorting buffers are never overwritten. Both the regular
vertex path and shared stereo projection can read the result.

A missing compute asset, unsupported API or oversized order keeps the
motion and omits the second layer. Standalone paintings work without
preparation. Inspect `renderer.QuestLastSubmission.GameField` and
`GamePainting` on a fresh submission. A standalone painting appears in
both fields. When layering succeeds, the first is the motion and the
second is the painting. A queued submission does not prove visibility
or frame rate.

## Per-frame input

The three band envelopes are bass, middle and high, in that order. Onset
is a separate normalized beat envelope. Let the game own the clock,
smoothing and any slider ramps. Supply absolute beats for repeatable
seeks. Use one writer per receiver.

```csharp
using SplatXR;
using UnityEngine;

public sealed class MusicMix
{
    public QuestEffectMix Preset = QuestEffectMix.Create(
        QuestFieldPattern.VoxelWave, QuestFieldPattern.Oil);

    public MusicMix()
    {
        Preset.MotionFrom = QuestMixInput.Bass;
        Preset.PaintFrom = QuestMixInput.High;
        Preset.Lighting = QuestMixLight.Sweep;
        Preset.LightFrom = QuestMixInput.Mid;
        Preset.HandsFrom = QuestMixInput.Beat;
        Preset.Paint = .65f;
    }

    public bool Submit(SplatAudioResponse receiver, Vector3 anchor,
        double beats, Vector3 bands, float onset,
        QuestLocalPulse left = default, QuestLocalPulse right = default)
    {
        if (!receiver || !Preset.TrySample(anchor, beats, bands, onset,
            out var frame, quietMetres: 2f)) return false;
        return receiver.SetMixFrame(frame, left, right);
    }

    public bool Restore(string json)
    {
        if (!QuestEffectMix.TryLoad(json, out var saved)) return false;
        Preset = saved;
        return true;
    }
}
```

* Drive `Master`, `Motion`, `Paint`, `Light` and `Hands` between zero and one.
  `Muted |= QuestMixMute.Paint` silences the layer while preserving its gain.
  Set `Lighting` to Off, Ring, Shell or Sweep. LightColor is linear RGB.
* Each input can take all four envelopes or solo one of them. The solo
  envelope feeds all four shader lanes. Silence stops motion and light.
  Paint keeps its stationary pigments. An active hand retains 35% of its
  selected gain in silence. No hit means no hand effect.
* Use `frame.WithField(frame.Field.WithInfluence(center, radius))` to
  limit both field layers, or apply an existing game palette or emitter.
  The anchor, contacts and size use scan-local units after material scale.
  A moving hand can send a new `QuestLocalPulse` every frame. Pass
  `default` immediately on release, tracking loss or focus loss.
* `SetMixFrame` replaces legacy envelopes and overrides contacts for one
  frame. It accepts radial contacts, rejects twists and scales both
  together when their combined motion exceeds the sorting bound.
  The caller should keep using a single API throughout a song.
* The default two-metre horizontal safety zone follows the viewer,
  including behind and below them. The host chooses the radius at
  sampling time. Saved presets cannot change it. When a requested
  guard cannot be evaluated the renderer suppresses local motion and
  light. Other materials and external transforms remain the host's
  responsibility.
* Set `CellOpacity` (7), `SparkOpacity` (22) and `FanOpacity` (121)
  independently from 0 to 1 after [preparing the surface layer](SurfaceMotion.md).
  The mix applies the selected value to the sampled field. A value of zero
  hides only the attached geometry. Keep `Motion` above zero to animate
  the underlying scan.
* To tune the scale of a motion pattern on a large location, call
  `Preset.TrySetMotionGrid(registeredDepth, ratio)` once per scene change
  or slider edit. Pass the fixed distance from the registered start to
  the pivot in scan units after material scale. Use zero for single objects.
  The user ratio ranges from 0.25 to 4. A rejected edit leaves the mix
  intact. For the PC settings use `Size = 1.2f` and ratio 1 as the default.
  The three attached surface programs have their own registration.
* The resulting optional `MotionSize` (0 inherits Size) and `RoomWeight`
  (0 through 1) travel with the preset. Set both to zero to clear the
  override. Reapply the grid on a different scan. Existing JSON without
  these values keeps the original motion. Light, paint, prepared fragments,
  local contacts and quiet radius retain their own scale.
* Between 10 and 24 scan units the automatic grid blends toward 20% of
  registered depth, capped at 15 before the ratio. This also reduces the
  geometric gain by up to 25%. Beyond 21 world metres the displacement cap
  can increase toward 3% of depth up to 80 m. The extra range fades near
  either axis of the shared view boundary. Only the cap follows the live
  eye. The grid and song position stay fixed when the viewer steps closer.
* Save `Preset.Save()` when committing a preset, outside the render loop.
  The current format is version 1. `TryLoad` validates the version, IDs,
  levels and supported routing. Keep input JSON local and trusted.
  Version 1 stores optional `CellFade`, `SparkFade` and `FanFade`
  as one minus opacity. Existing presets without these fields retain full
  opacity. Older runtimes ignore the extra fields and draw full surfaces.

The optional paint writer requires Vulkan or D3D11 and compute support.
The shared stereo projection has further restrictions. Contacts and
lighting can select the regular vertex path. Measure each intended mix
at the actual target resolution on the target device.

## Recognising motion in a mix

Start with paint, light and hand input at zero. Keep a fixed origin while
the beat advances. A fixed camera helps separate the response of the
scan from parallax. Use a hard edge on a prop or a wall as a landmark.

| ID | Motion | What to look for |
| --- | --- | --- |
| 027 | Zipper | A moving slider parts staggered teeth on the two sides of each seam. |
| 032 | Fern | Pairs of leaves peel away from a stem at different times. |
| 036 | Veins | A pulse travels along the branches and pushes the sides apart. |
| 046 | Embers | Successive curling fronts lift points with small vertical tongues of flame. |
| 048 | Spotlight | Two swinging cones carry material in different directions. |
| 053 | WaveTrain | Two crossing wave trains lift the surface and push the flanks sideways. |
| 128 | Vinyl | Adjacent grooves slide in opposite directions beneath a travelling stylus. |

These programs operate on the scan itself. They require no prepared
surface layer. The same saved IDs and input channels now produce stronger
travel. Check the motion gain of older presets before playing a show.
Keep the quiet zone enabled when testing in a headset.
