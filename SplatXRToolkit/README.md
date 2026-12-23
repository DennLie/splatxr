# SplatXR Toolkit

**Version:** 0.1.0  
**Unity Version:** 2022.3 or higher (tested in Unity 6.2)  
**Author:** Princeton's Situated Interactions Lab  
**Documentation:** [splatxr.github.io/docs](https://splatxr.github.io/docs/index.html)  
**Paper:** [SplatXR, UIST 2026](https://splatxr.github.io/static/paper/splatxr_uist26_paper.pdf)

Unity toolkit for building XR (AR/VR/MR) applications with 3D Gaussian Splatting. See the [documentation](https://splatxr.github.io/docs/index.html) for full guides on every building block.

## Installation

1. Open your Unity project and go to **Window > Package Manager** (**Window > Package Management > Package Manager** in Unity 6).
2. Click the **+** button in the top-left corner and select **Add package from disk...** (**Install package from disk...** in Unity 6).
3. Select the `package.json` file in this folder.
4. (Optional, required for the Splat Physics block) The SplatXR meshing tool is included in the release zip. If you installed from the GitHub source, download it from the [Releases page](https://github.com/splatxr/splatxr/releases) and place it in this package's `Runtime/SplatXRBuildingBlocks/Physics` folder or your project's `Assets` folder, keeping its file name (`splatxr_meshing.exe` on Windows, `splatxr_meshing_mac` on macOS).

See the [Installation guide](https://splatxr.github.io/docs/installation.html) for more detail.

## Quick Start

1. Open **SplatXR > Building Blocks Panel** from the Unity menu.
2. Select the **Splat Renderer** building block.
3. Enter an **Object Name** and keep **Renderer** set to **Base Renderer**.
4. Click **Browse** next to **Input Splat File (PLY)** and select your `.ply` file.
5. Click **Add to Scene**.

## Building Blocks

| Block | What it does |
| ----- | ------------ |
| [Splat Renderer](https://splatxr.github.io/docs/building-blocks/renderer.html) | On-device rendering of Gaussian splats, with Base and LoD renderers. |
| [Splat Physics](https://splatxr.github.io/docs/building-blocks/physics.html) | Collision meshes from splats for physics interactions and shadow casting. |
| [Splat Effects](https://splatxr.github.io/docs/building-blocks/effects.html) | Shader effects such as Disintegrate, Radial Reveal, and Digital Rain, plus custom effects. |
| [Splat Blending](https://splatxr.github.io/docs/building-blocks/blending.html) | Portal windows that blend splat spaces with passthrough reality. |

Known issues and performance tips are in the [FAQ](https://splatxr.github.io/docs/faq.html).

## Live LoD on Quest

If **Pixel Budget (MP)** is zero, enable **Skip Pixel Estimate** on the renderer to reduce CPU work during movement. The planner still chooses and sorts the same splats for both eyes. This switch starts off. It only skips the quad area calculation for live LoD. A positive pixel budget always enables that calculation. The inspector shows **Skipped** for orders without an estimate. Scripts can check `QuestPixelEstimateSkipped` before using `QuestEstimatedPixels`, which returns zero for those orders. Prepared views retain their baked reference cost and temporary coverage still has no estimate.

## Quest detail views (experimental)

An optional `.sxrv` file stores compact lists of 3D splats for selected viewpoints. Unity prepares the lists from the matching `.sxrq` scene. Both eyes use the same membership. The renderer projects the splats from the current eye positions and reorders them as the viewer moves. Each list favors visible detail near the prepared forward direction. No eye tracking or background texture is required.

1. Prepare a package with **SplatXR > Prepare Quest Scenes**. In **SplatXR > Prepare Quest Detail Views (Experimental)** select the same package and define one or more positions. Use **Use Scene view** to copy a perspective camera pose. Supply the renderer root and material scale for transformed scenes. Positions and distances are in package coordinates, including the import reflection. Convert eye separation, movement radius and clipping distances to the same units. Keep the scene transform uniformly scaled and right-handed.
2. Set a vertical field of view and aspect ratio that contain both eye frusta plus a small rotation margin. Check the actual headset projection, including its off-axis edges. A square 120° preparation is a starting point. The 75° square comparison is specific to the test cameras. The preparation uses a pinhole model and estimates overdraw at the supplied resolution.
3. Choose a **Splat limit** and a **Candidate limit** at least as large. For example, try 235,000 and 400,000. **Stereo fill (MP)** sets a separate estimate of the number of covered disk pixels across both eyes, including overlaps. Zero selects an empirical estimate from scene coverage. A lower value can open holes. Review thin edges and side steps. This setting gives no frame-time guarantee. The inspector reports the baked *quad* estimate separately from the disk limit.
   Set **Temporary parent limit** to a value above the splat limit and at or below the candidate limit to refine the first saved list, even if it is the only one. Unity starts from that many splats and estimates the visible change in color and coverage before reducing the list. Only the smaller result and any lower levels are saved. The stereo fill target applies to the parent. For example, with 400,000 candidates, a temporary parent of 400,000, a splat limit of 300,000 and a stereo fill of 72 MP, the first saved list gets a target of 54 MP if the parent contained 400,000 entries at 72 MP. If the parent already fits the splat limit, the editor keeps it. Use zero to skip the extra preparation. This option leaves room for more viewpoints in the same file. It increases editor work and can remove some detail. Check the result using the intended headset projection.
4. Optionally select **Add lower limit** to prepare lighter versions of each pose. Supply positive, decreasing limits. For example, use 300,000 with additional limits of 235,000 and 180,000. Each lower level keeps a subset of the previous one. Before reducing the first list, the editor estimates the visible change in color and coverage from removing each remaining splat. It uses both eyes and guard views to protect high-contrast detail. When checking coverage in lower levels, the editor counts only the inner half of each radius for ellipses whose projected major radius exceeds the focal length in pixels. This reduces the risk of losing a nearby detail behind the faint tail of a large splat when you move. In both eyes the editor also samples one pixel per complete 8 × 8 block. This helps protect bright local features even when overlapping dim splats leave no black pixels. The coverage checks influence priority. The final trim can still discard a feature to stay within the limits. Rendering and area estimates still use the full footprint. The disk target for each level scales by the requested count divided by the previous list's actual count. With a fill target the editor also tries to scale the quad area by the same fraction. Disk area takes priority if the estimates conflict. The area estimates refer to the prepared projection. A different field of view can change the number of covered pixels. A level is skipped if its parent already fits. Check the lowest level for missing coverage.
5. Choose **Prepare views beside scene**. The editor scores visibility from several views. When it expands a proxy group it removes all surviving siblings together, even if some siblings were culled. The lower levels reuse that work and each gets a separate coverage check. This can take minutes and substantial desktop memory on large scans. Each pose and limit combination counts towards the 32-list maximum. Each list can contain up to 1,048,576 entries. The file can hold up to 16 MiB of IDs and masks. With the default version 1 format this allows 4,194,304 IDs. The existing scene package remains unchanged.

   Select **Pack lower levels (v2)** to save space when using several limits per pose. The editor keeps the first spatial ID list at each pose and stores nested subsets as bit masks when that saves space. For example, 400,000, 300,000, 235,000 and 180,000 slots at eight poses need 3,500,000 32-bit words with masks and 8,920,000 with explicit IDs. Both eyes see exactly the same selections as before packing. Only a change of active level or pose requires expanding a mask on the sorting worker. Version 2 files require a player with mask support. Leave this option off for older players. If no masks save space the editor still writes version 1.
6. Copy both files with matching stems, e.g. `orchard.sxrq` and `orchard.sxrv`, to the app's `SplatXR` folder under `Application.persistentDataPath`. Complete file transfers before loading. Enable **Use Prepared Detail Views** on **Quest Scene Library** and load or reload the package. Choose **SplatShader** or an inactive supported effect. Keep transparency 1, **Trim Edges**, **Dense Proxies** and **Precise Room Sort**. Use a positive splat budget large enough for a view and below the source count. Set the runtime pixel budget and backdrop start to zero.
7. In Play Mode check **Prepared views** and **Selection**. In code use `PreparedDetailViewCount`, `UsingPreparedDetailView` and `DetailViewWarning` on the library. `QuestUsesPreparedDetail` on the renderer tells you when `QuestEstimatedPixels` refers to the baked stereo estimate. Test turns, side steps, scene switches and effects. Compare both eyes against live LoD and a full reference on the target device.

For a wider path, prepare overlapping positions and rotations. At equal positions, try a 6° yaw step with a 5° rotation limit if both eyes still fit in the overlap. When more than one view fits, the renderer scores displacement relative to the radius and rotation relative to the angle limit. The more rotated eye determines the angular cost. A small preference for the current view helps avoid rapid switching. A switch can start while the current order is still valid. If that order expires while the next one finishes, the renderer can use the completed result immediately when it matches the current stereo selection. Fast movements and gaps between views can still trigger a live selection.

For turns that cross the whole overlap between two frames, enable **Pre Sort Detail Transitions** (`QuestSceneLibrary.preSortDetailTransitions`) before loading a package. This optional setting requires **Use Prepared Detail Views** and a positive splat limit. The loading worker sorts the largest fitting tier for each capture at the saved camera center. Seven 300,000-entry orders take 8.4 MB. The cache holds at most 16 MiB of IDs per loaded scene, plus temporary sorting memory while loading. When switching scenes, the previous scene can still be resident. The file format stays the same.

If the old view expires before the worker is ready, the renderer can draw the newly selected list in its saved distance order. Both eyes must fit, and the camera center must be within half the recorded eye separation of that capture. The actual eye matrices always drive projection. The worker sorts again at the actual head position, so overlapping translucent splats can still change briefly. Changing the budget does not rebuild the cache until the next load. Other tiers and uncached poses keep the usual handoff. Compare repeated turns on the device and check both frame times and changes in image detail.

The renderer chooses a pose and uses the largest prepared list for that exact pose and lens that fits the current splat limit. **Prepared views** includes every level. With GPU timing enabled the renderer can retain the current valid list while sorting a lower level for the same pose. The application's explicit splat limit still applies. If the timing target falls below every available list, the renderer returns to live LoD. Recheck the live path on the headset as it can have very different overdraw.

The renderer starts with a live selection. A missing, invalid or mismatched companion leaves live LoD available. Both eyes must fit the current prepared view. Larger movements, incompatible transforms, crop, portal pairs, active effects and active pixel limits use live selection. Pulse, Digital Rain, Grow, Radial Reveal and Disintegrate can reuse prepared levels while their effect is off. Pausing Disintegrate at a positive effect time retains a displaced pose and keeps live selection. Reset its time to zero before returning to prepared levels. If the last live selection no longer covers the head pose, a separate worker can refresh it while the prepared view is active. The live selection can then cover small steps until a newer selection is available. This may occupy another CPU core briefly. For larger jumps the static renderer can show a temporary distance-sorted view of the whole scan. It selects one proxy per 4, 16 or 64 originals, aiming for at most 180,000 entries and 75% of the smallest prepared list. The coarsest level may exceed these targets. Temporary coverage always respects the application's explicit splat limit. It can briefly exceed the adaptive target if the coarsest level needs more entries. `UsingTemporaryCoverage` identifies this state. It has no projected area estimate. This adds a temporary sort on the main thread. For a switch to Pulse or Disintegrate, the renderer can show the static proxies while the live order is prepared. It pauses the effect only on its private draw material. A crop, a smaller explicit limit than the coarse list needs or an incompatible shader can still leave a gap until live LoD is ready. Details hidden during preparation may become visible while moving. Check for holes and popping before increasing the default 0.12-unit radius or 5° rotation allowance. The feature starts disabled and leaves ordinary packages and interaction data intact.

## License

The SplatXR Toolkit is released under the [MIT License](LICENSE.md).

Portions of the splat shaders are adapted from GaussianSplats3D by Mark Kellogg (MIT License). See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
