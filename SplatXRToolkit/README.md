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

**Local detail when baking a scene.** A color channel above one or slightly below zero can occur when evaluating spherical harmonics. The baker now bounds finite RGB values to [0, 1] only for measuring local contrast. It leaves the original colors and the renderer unchanged. Invalid opacity or non-finite color still yields neutral priorities for that cell. Rebuild the scene and any matching detail views together to use the new priorities. Existing packages retain their original selection data.

**Balance Cell Size** is an optional setting in the Quest scene baker. It uses relative cell size, projected coverage and local color variation to reduce the advantage of cells that span large parts of the scene. The option starts off. Compare a rebaked copy along the same route with **Prioritize Local Detail** enabled. Sparse background details can become coarser. Neither the number of source records nor the runtime package layout changes. The companion views must match the new package ID.

**Stabilize Live LoD** reduces visible changes when rotating your head. It tapers refinement near the padded view edge and keeps a previous level when two choices have similar scores. A large change in importance can still replace it. The option starts off, applies to live selection and uses the same count and pixel limits. It does not blend two levels or change the eye resolution. Detail near the edges or immediately after turning can differ from a fresh view. Compare the same camera path with and without this option. Prepared view lists are unchanged.

**Refine Room Sort** (`questRefineRoomSort`, off by default) adds a second stable sorting pass to live selection with **Precise Room Sort** enabled. This can reduce shimmer when moving past overlapping splats. The pass reuses the existing arrays and spends more CPU time on each new list. Compare moving and turning separately. The setting preserves the existing splat and pixel budgets. Prepared view lists, merged scan groups and scans above 16,777,136 entries including proxies keep their existing order policy. No package rebuild is required.

**Fill Visible LoD** (`questFillVisible`, experimental) can spend unused slots from per-splat visibility tests on one finer level of completely visible 256-splat cells. The extra center weighting tapers smoothly from 15 to 35 degrees. This uses the camera direction. The number of original splats depends on the view. The original and proxy counts can both change. The existing limit and any reserved transition slots still apply. The planner retains recent upgrades separately from the base selection. A fuller list costs more to sort, upload and draw.

**Exact Distance** (`questExactDistance`, experimental) sorts by all significant bits of the computed positive float squared distance to the common viewpoint in three stable CPU passes. It requires Refine Room Sort and at most 16,777,136 entries including proxies. Its working arrays occupy 16 bytes per allocated slot plus 36,864 bytes for histograms, about 4.8 MiB at a 300k limit after rounding up. They replace the other sorting scratch. The result is a common order of centers. Overlapping translucent volumes can still change their apparent order on screen.

Both options are independent and disabled by default. Use a single live, packed scene in perspective with the base shader, a positive splat limit, no pixel budget, and Precise Room Sort. Enable `questStabilizeLod`, `questSkipPixelEstimate`, `questDenseProxies` and `questTrimEdges`. Disable prepared detail views and cropping. Leave the background start distance at zero and the reserve inactive. Portal pairs and scan groups use their existing paths. Changing an option requests a fresh list even at a stationary pose. A compatible previous list can remain on screen while the worker is busy.

Check `QuestFilledVisibleCount` for additional submitted entries and `QuestUsesExactDistance` for the order of the published list. `QuestExactScratchBytes` reports CPU working storage after synchronization. Check both memory and frame times on the target device. Compare identical camera paths, changing one setting at a time. Neither option changes the package format.

**Blend Central LoD** (`questBlendLod`, off by default) softens live upgrades from 4 to 16 or 16 to 64 proxies in complete 256-splat cells. Use a prepared Quest scene with the packed base shader, a perspective camera, a positive splat limit and zero pixel budget. Enable `questStabilizeLod`, `questPreciseRoomSort`, `questTrimEdges`, `questDenseProxies` and `questSkipPixelEstimate`. Use live selection without a companion view list or disable those views. There is no package format change or rebake requirement.

By default a qualifying old and new proxy pair must lie within the central 15 degrees for both eyes before and after the change. The two eyes share the order. The new group starts at one quarter weight, then advances to half, three quarters and full weight on separate submitted Unity frames. A small opacity correction on outgoing groups containing a proxy below half opacity can reduce the background showing through. Local game pulses, twist and game color can continue on these 3D splats. Keep gameplay hit IDs and collision positions independent of the selected proxies.

**Allow One Wider Blend** (`questBlendLodFallback`, experimental, off by default) needs Blend Central LoD. If the live selection has no ongoing or eligible central transition that fits, it can start one upgrade within 30 degrees. The same parent and child must qualify in both eyes at both poses. Central groups keep their 15-degree scores. An upgrade already in progress can finish after you switch the option off. This uses the existing submission schedule and spare budget. Extra fades may take GPU time and compete for slots on later lists. Compare the same motion and lighting on your headset before enabling this in a scene.

Up to five groups and 80 outgoing IDs can use spare slots inside the current splat budget. `QuestBlendingGroups` counts unfinished groups on a draw. `QuestAdditionalProxies` includes outgoing IDs still in the order at zero weight. The extra IDs require vertex work, sorting and temporary CPU storage. Compare the same camera path with the option off and on, including a bright background and an active game effect. Measure actual app frames on device.

A switch to prepared views, portal pairs, a cropped or backdrop draw or a separate effect shader uses the regular path. A smaller budget can end a transition early. Partial cells, downgrades and the last step to original splats can still change abruptly. No screen resolution, physics mesh or hit test is modified by this option.

**Blend Original Detail** (`questBlendOriginals`, experimental, off by default) extends Blend Central LoD to the last step from 64 proxies to 256 originals. It needs both **Precise Room Sort** and **Refine Room Sort**, the other live blend settings above and one scan. This mode handles all three upgrade steps. It replaces the 15-degree rule and Allow One Wider Blend while active. At least one outgoing proxy with packed opacity of at least 1/255 must project within 18 degrees in both eyes at both poses. The direction follows the camera. It requires no eye tracking.

The renderer keeps ongoing transitions first, then prioritizes upgrades to original detail over the smaller steps. It can use up to 1,024 spare slots inside the requested budget. For example, 300,000 target entries leave no space at a 300,000 limit. A selection of 299,936 entries leaves room for one complete 64-to-256 upgrade. New detail fades in over four submitted frames even when the sort worker is busy. Multiple submissions in one Unity frame do not advance the same transition twice. A hidden selection alone does not advance it. The counters above include parents still held at zero weight. A mode change or loss of spare capacity can terminate a fade.

Keep the toolkit shaders, includes and projection assets together. For scans above 16,772,096 entries including proxies, older projection readers, merged scans and ineligible draws the renderer uses the existing paths. Only the internal live draw order carries temporary signed IDs. The source package, picking IDs and physics data stay unchanged. Compare image stability and both CPU and GPU cost under motion before enabling this in a build. Extra sorting, temporary order storage and overlapping splats cost time and memory. This option cannot restore details missing from the original scan.

**Filter Thin Splats** is an optional screen-space filter for the packed base shader. When the smaller projected variance is below 0.18 square pixels, the filter widens that axis, shortens the other and reduces peak opacity. This can reduce shimmer when moving past thin details such as leaves. It can also soften fine edges and increase GPU work. Start with it off and compare the same view in motion. It takes effect on the next draw, including prepared views. With the switch off, the thin-axis adjustment is skipped. Selection, depth order, effect shaders and unpacked draws stay unchanged. Pixel estimates still use the original footprint.

**Quest Correct Splat Shape** keeps projected circles round in the packed base shader. It can reduce flashes from tiny splats during head motion. To avoid brightening dense layers, it lowers peak opacity when the footprint grows. Some very small splats that previously disappeared can become visible. Compare fine lines and highlights in motion. The option defaults to off and takes effect on the next draw. With it on, the minimum variance already exceeds the threshold used by **Filter Thin Splats**. Selection, effect shaders, portal pairs, unpacked draws and mesh rendering keep their existing behavior.

**Quest Filter Reference Height** sets a minimum height in pixels for the Gaussian filter in the packed base shader. Zero keeps the current target height. To test a smaller render target, enter the height of your full-resolution view for one eye. A target 1,056 pixels tall and a reference of 1,704 use the same angular filter size as a 1,704-pixel target with the same projection. The target resolution stays unchanged. The value is capped at 8,192. It applies on the next draw to live and prepared selections. Effect shaders, portal pairs, mesh rendering and unpacked draws keep their usual filter size.

**Quest Match View Filter** extends the reference height to packed effects
and both portal cameras. It is off by default. Turn it on when switching
to an effect or a smaller portal target produces a sudden blur. The value
is still a minimum, so larger targets keep their native filter. The two
views retain their own matrices. No change to ordering, LoD budgets,
directional color support or the optional thin-splat filter is implied.
Use one reference height per scene and check close-up details while moving.

A larger reference can preserve contrast in dense layers. It also narrows the minimum filter footprint and the maximum extent of very large splats. Check fine features, gaps and shimmer in motion before enabling it. **Filter Thin Splats** uses the same reference height when both options are enabled. The planner still estimates the original footprint at the target resolution.

If **Pixel Budget (MP)** is zero, enable **Skip Pixel Estimate** on the renderer to reduce CPU work during movement. The planner still chooses and sorts the same splats for both eyes. This switch starts off. It only skips the quad area calculation for live LoD. A positive pixel budget always enables that calculation. The inspector shows **Skipped** for orders without an estimate. Scripts can check `QuestPixelEstimateSkipped` before using `QuestEstimatedPixels`, which returns zero for those orders. Prepared views retain their baked reference cost and temporary coverage still has no estimate.

## Opening a standalone scan at a useful starting view

For scans with unrelated origins, call `QuestSceneLibrary.LoadFramedScene(name, sceneId, detailId, directionalId)` or `LoadFramedArchive(archivePath, name, sceneId, detailId, directionalId)`. Provide trusted payload IDs as for the verified loaders. The two companion IDs are optional. Keep the existing verified loaders for aligned content such as props or a second room already positioned at a portal.

Use a separate, unparented renderer at unit scale with no inspector CSV or binary source. Use the packed base shader, a positive material scale and an active perspective main camera that can see the renderer's layer. Keep the material, crop and effects steady while loading. Disable portal-pair mode on this renderer. The scan can move and turn around the vertical axis. The rig, horizon and scale stay under the application's control.

The loader samples up to 4,096 originals spread across the file. It tries a usable primary view from the loaded detail file, then the origin facing +Z. Otherwise it frames a sample near the coordinate medians using the 95th percentile of the distances from that sample. This heuristic cannot determine walkable space or the artistic intent of the capture. Author the preferred start when it matters.

A switch uses a live order at the proposed pose. The loader checks a source sample against the crop, opacity and camera, then checks up to 256 slices of the actual first order for a qualifying center visible to the camera in both eyes when stereo is active. The opacity check reuses the ID permutation scratch, one bit per packed record. A valid submission is required before the new pose and file replace the old ones. An occluder, a later effect or a failed presentation can still hide that draw. An unusually sparse scan may need an authored pose or the regular verified loader.

Wait for `sceneChanged` to acknowledge the new file. On failure check `LastError` when `IsLoading` clears. `CancelLoad()` abandons the request and keeps the previous room. `ClearScene()` also forgets the room saved while disabled. Budget for both rooms during a switch. Once framed, `TryFrameCurrent(camera)` explicitly reapplies the start relative to that camera and returns false if the placement check fails. Resuming the same file preserves the current pose.

After a successful framed load, call `TryGetFramedAnchor(out Vector3 point, out int slot, out int sourceIndex)` to target the scan in a game effect. The point is in scan coordinates before the material's scale, including the X reflection performed when packing the source. Do not reflect it again. The packed slot and the original source index can differ. The loader samples up to 256 depth ranges of the first live order and records a qualifying original near the proposed view target. This identifies a submitted center inside the camera frustum, including both eyes in stereo. Later movement, occlusion and changing detail levels can hide it.

Do not reuse a previous scene's point if the method returns false. It returns false while loading, on a clear, after a load without framing and if no original was confirmed. Visible proxies can suffice for the view but cannot provide a source index. A change to the crop or an opacity threshold stricter than the one confirmed at load time may also disable the anchor. A resume of the same verified file retains the anchor. Wait for the new `sceneChanged` event before restarting a local effect.

## Quest detail views (experimental)

An optional `.sxrv` file stores compact lists of 3D splats for selected viewpoints. Unity prepares the lists from the matching `.sxrq` scene. Both eyes use the same membership. The renderer projects the splats from the current eye positions and reorders them as the viewer moves. Each list favors visible detail near the prepared forward direction. No eye tracking or background texture is required.

1. Prepare a package with **SplatXR > Prepare Quest Scenes**. In **SplatXR > Prepare Quest Detail Views (Experimental)** select the same package and define one or more positions. Use **Use Scene view** to copy a perspective camera pose. Supply the renderer root and material scale for transformed scenes. Positions and distances are in package coordinates, including the import reflection. Convert eye separation, movement radius and clipping distances to the same units. Keep the scene transform uniformly scaled and right-handed.
2. Set a vertical field of view and aspect ratio that contain both eye frusta plus a small rotation margin. Check the actual headset projection, including its off-axis edges. A square 120° preparation is a starting point. The 75° square comparison is specific to the test cameras. The preparation uses a pinhole model and estimates overdraw at the supplied resolution.
3. Choose a **Splat limit** and a **Candidate limit** at least as large. For example, try 235,000 and 400,000.

   Select **Keep complete LoD groups** if reducing an indoor scan leaves gaps in large surfaces such as walls or tables. The editor picks one detail level per visible cell, clips individual records against both eyes and saves an independent list for each limit. It uses stabilized priorities with a peripheral weight of 0.40 and starts each trial with no history. When clipping frees space it tries larger candidate counts up to twice the current limit, bounded by **Candidate limit**. Whole groups may leave some slots unused. If even the coarsest visible cells exceed a limit, increase it or narrow the prepared view. A failed export leaves the previous file intact.

   In this mode, **Stereo fill (MP)**, **Temporary parent limit** and **Pack lower levels (v2)** are unavailable. The editor reports estimated quad area before clipping. Broad proxies can increase overdraw or soften close details. Compare the result against the live selection in both eyes and measure the GPU cost on the headset. A set of three poses at 400,000, 300,000, 235,000 and 180,000 uses at most 3,345,000 IDs in the standard version 1 file.

   **Filter weak and hidden splats** optionally tests each complete list before saving it. Try this on static rooms with significant occlusion. Both eyes contribute at the anchor and, for a positive movement radius, at 14 additional head positions. The editor keeps a record that contributes in either eye and checks the accumulated contribution of weak layers. It applies a tighter threshold near the head direction. The result remains a standard 3D list with the same camera limits. A filtered list that already fits the next limit is reused. The preparation can take several minutes per viewpoint and limit. The source scene is unchanged.

   This is a sampled approximation. Keep the radius small, use matching near and far planes, and compare the unfiltered view in both eyes during turns and side steps. Check thin surfaces, transparency and disocclusion. Fewer entries need not cost less to draw, especially for foliage. The reported fill is an estimate of clipped disk hits in both eyes. Disable the filter and export again to keep complete selections.

   With the default selection, **Stereo fill (MP)** sets a separate estimate of the number of covered disk pixels across both eyes, including overlaps. Zero selects an empirical estimate from scene coverage. A lower value can open holes. Review thin edges and side steps. This setting gives no frame-time guarantee. The inspector reports the baked *quad* estimate separately from the disk limit.
   Set **Temporary parent limit** to a value above the splat limit and at or below the candidate limit to refine the first saved list, even if it is the only one. Unity starts from that many splats and estimates the visible change in color and coverage before reducing the list. Only the smaller result and any lower levels are saved. The stereo fill target applies to the parent. For example, with 400,000 candidates, a temporary parent of 400,000, a splat limit of 300,000 and a stereo fill of 72 MP, the first saved list gets a target of 54 MP if the parent contained 400,000 entries at 72 MP. If the parent already fits the splat limit, the editor keeps it. Use zero to skip the extra preparation. This option leaves room for more viewpoints in the same file. It increases editor work and can remove some detail. Check the result using the intended headset projection.
4. Optionally select **Add lower limit** to prepare lighter versions of each pose. Supply positive, decreasing limits. For example, use 300,000 with additional limits of 235,000 and 180,000. In the default mode each lower level keeps a subset of the previous one. Before reducing the first list, the editor estimates the visible change in color and coverage from removing each remaining splat. It uses both eyes and guard views to protect high-contrast detail. When checking coverage in lower levels, the editor counts only the inner half of each radius for ellipses whose projected major radius exceeds the focal length in pixels. This reduces the risk of losing a nearby detail behind the faint tail of a large splat when you move. In both eyes the editor also samples one pixel per complete 8 × 8 block. This helps protect bright local features even when overlapping dim splats leave no black pixels. The coverage checks influence priority. The final trim can still discard a feature to stay within the limits. Rendering and area estimates still use the full footprint. The disk target for each level scales by the requested count divided by the previous list's actual count. With a fill target the editor also tries to scale the quad area by the same fraction. Disk area takes priority if the estimates conflict. The area estimates refer to the prepared projection. A different field of view can change the number of covered pixels. A level is skipped if its parent already fits. Check the lowest level for missing coverage.
5. Choose **Prepare views beside scene**. In the default mode the editor scores visibility from several views. When it expands a proxy group it removes all surviving siblings together, even if some siblings were culled. The lower levels reuse that work and each gets a separate coverage check. This can take minutes and substantial desktop memory on large scans. Each pose and limit combination counts towards the 32-list maximum. Each list can contain up to 1,048,576 entries. The file can hold up to 16 MiB of IDs and masks. With the default version 1 format this allows 4,194,304 IDs. The existing scene package remains unchanged.

   With the default selection, use **Pack lower levels (v2)** to save space when using several limits per pose. The editor keeps the first spatial ID list at each pose and stores nested subsets as bit masks when that saves space. For example, 400,000, 300,000, 235,000 and 180,000 slots at eight poses need 3,500,000 32-bit words with masks and 8,920,000 with explicit IDs. Both eyes see exactly the same selections as before packing. Only a change of active level or pose requires expanding a mask on the sorting worker. Version 2 files require a player with mask support. Leave this option off for older players. If no masks save space the editor still writes version 1.
6. Copy both files with matching stems, e.g. `orchard.sxrq` and `orchard.sxrv`, to the app's `SplatXR` folder under `Application.persistentDataPath`. Complete file transfers before loading. Enable **Use Prepared Detail Views** on **Quest Scene Library** and load or reload the package. Choose **SplatShader** or an inactive supported effect. Keep transparency 1, **Trim Edges**, **Dense Proxies** and **Precise Room Sort**. Use a positive splat budget large enough for a view and below the source count. Set the runtime pixel budget and backdrop start to zero.
7. In Play Mode check **Prepared views** and **Selection**. In code use `PreparedDetailViewCount`, `UsingPreparedDetailView` and `DetailViewWarning` on the library. `QuestUsesPreparedDetail` on the renderer tells you when `QuestEstimatedPixels` refers to the baked stereo estimate. Test turns, side steps, scene switches and effects. Compare both eyes against live LoD and a full reference on the target device.

For a wider path, prepare overlapping positions and rotations. At equal positions, try a 6° yaw step with a 5° rotation limit if both eyes still fit in the overlap. When more than one view fits, the renderer scores displacement relative to the radius and rotation relative to the angle limit. The more rotated eye determines the angular cost. A small preference for the current view helps avoid rapid switching. A switch can start while the current order is still valid. If that order expires while the next one finishes, the renderer can use the completed result immediately when it matches the current stereo selection. Fast movements and gaps between views can still trigger a live selection.

To start in live LoD and switch to prepared views during the same session, enable **Preload Detail Views** on **Quest Scene Library** before loading. Leave **Use Prepared Detail Views** off until you want to switch. Set `usePreparedDetailViews` to true to use compatible lists, then back to false for live selection. Preloading reads the same optional file and uses the same memory as loading with prepared views enabled. With both options off, the loader skips the companion file.

For turns that cross the whole overlap between two frames, enable **Pre Sort Detail Transitions** (`QuestSceneLibrary.preSortDetailTransitions`) before loading a package. This optional setting requires **Use Prepared Detail Views** or **Preload Detail Views**, plus a positive splat limit. The loading worker sorts the largest fitting tier for each capture at the saved camera center. Seven 300,000-entry orders take 8.4 MB. The cache holds at most 16 MiB of IDs per loaded scene, plus temporary sorting memory while loading. When switching scenes, the previous scene can still be resident. The file format stays the same.

If the old view expires before the worker is ready, the renderer can draw the newly selected list in its saved distance order. Both eyes must fit, and the camera center must be within half the recorded eye separation of that capture. The actual eye matrices always drive projection. The worker sorts again at the actual head position, so overlapping translucent splats can still change briefly. Changing the budget does not rebuild the cache until the next load. Other tiers and uncached poses keep the usual handoff. Compare repeated turns on the device and check both frame times and changes in image detail.

For head motion within one prepared list, **Reuse Nearby Detail Order** (`QuestSceneLibrary.reuseNearbyDetailOrder`) can defer a new distance sort and index upload. It starts disabled. The two eyes still use their current projection. The offset is measured from the last sort request, so consecutive small steps add up. The limit is the smallest of 0.008 world units, one eighth of the prepared eye separation and a quarter of the preparation radius, with the latter two scaled to world space. This extra delay ends 40 ms after the last request. The configured sort interval and background worker can still delay a new order. A different list or model matrix bypasses the shortcut. Live selection, animation and portal drawing follow the existing paths. Check close, overlapping translucent splats for brief changes when the order catches up.

The renderer chooses a pose and uses the largest prepared list for that exact pose and lens that fits the current splat limit. **Prepared views** includes every level. With GPU timing enabled the renderer can retain the current valid list while sorting a lower level for the same pose. The application's explicit splat limit still applies. If the timing target falls below every available list, the renderer returns to live LoD. Recheck the live path on the headset as it can have very different overdraw.

The renderer starts with a live selection. A missing, invalid or mismatched companion leaves live LoD available. Both eyes must fit the current prepared view. Larger movements, incompatible transforms, crop, portal pairs, active effects and active pixel limits use live selection. Pulse, Digital Rain, Grow, Radial Reveal and Disintegrate can reuse prepared levels while their effect is off. Pausing Disintegrate at a positive effect time retains a displaced pose and keeps live selection. Reset its time to zero before returning to prepared levels. If the last live selection no longer covers the head pose, a separate worker can refresh it while the prepared view is active. The live selection can then cover small steps until a newer selection is available. This may occupy another CPU core briefly. For larger jumps the static renderer can show a temporary distance-sorted view of the whole scan. It selects one proxy per 4, 16 or 64 originals, aiming for at most 180,000 entries and 75% of the smallest prepared list. The coarsest level may exceed these targets. Temporary coverage always respects the application's explicit splat limit. It can briefly exceed the adaptive target if the coarsest level needs more entries. `UsingTemporaryCoverage` identifies this state. It has no projected area estimate. This adds a temporary sort on the main thread. For a switch to Pulse or Disintegrate, the renderer can show the static proxies while the live order is prepared. It pauses the effect only on its private draw material. A crop, a smaller explicit limit than the coarse list needs or an incompatible shader can still leave a gap until live LoD is ready. Details hidden during preparation may become visible while moving. Check for holes and popping before increasing the default 0.12-unit radius or 5° rotation allowance. The feature starts disabled and leaves ordinary packages and interaction data intact.

With stabilized live LoD, the planner can keep the pre-Pulse selection history for a stationary view. It stores one byte per cell on demand. When Pulse ends under the same camera, projection, transform and selection settings, the next live job can plan from that history. It still recomputes visibility and ordering. Allow the worker to finish before comparing the result. Motion, a different selection budget, a crop, prepared views and buffered portal draws can prevent this restoration.

## Quest proxy colors (experimental)

Use **SplatXR > Refine Quest Proxy Colors (Experimental)** when coarse splats introduce a color shift or reduce contrast. This optional editor step fits the RGB of existing proxy splats to images of the original scan. The calibrated package works with live LoD and prepared views. It uses the same number of splats and requires no new runtime shader.

1. Prepare an `.sxrq` scene with a matching `.sxrv` as described above. For a first test, select **Keep complete LoD groups** and place a view where people are likely to move. The selected list must contain proxies.
2. Select the scene, choose a **Target splat limit** and enter a new folder name under an existing directory. The editor uses the largest list with proxies under or at the limit for the first eligible viewpoint. **Fit every viewpoint** repeats the fit for each eligible pose and combines corrections by visible contribution.
3. Choose **Create calibrated copy**. This can take several minutes and requires memory for the scan, a verification copy and temporary visibility data. The editor verifies the new pair before publishing the folder. Keep the two new files together. To try continuous live selection, leave **Use Prepared Detail Views** off.
4. Compare both eyes and move beyond the prepared area. Check nearby objects, other budgets, effects and portals. To revert, load the original pair.

Each fit samples both eyes at the saved pose and two nearby poses when motion is allowed. It estimates contributions using the base material and adjusts each supported proxy color channel in the normal range by up to 0.20 before half-precision rounding. Signed and high dynamic range channels outside that range are preserved. Original splats, opacity, shape, camera records, list membership and source IDs stay intact. All views share the new proxy colors. A better match near a prepared pose can make a different view less accurate. The fit cannot recover missing geometry or prevent abrupt list switches.

## Quest live detail calibration (experimental)

Use **SplatXR > Calibrate Quest Live Detail (Experimental)** to spend more of a live selection on visible surfaces in a static scan. This optional editor step adjusts the existing three refinement priorities of each complete 256-splat cell. All packed originals, proxies, source IDs, shapes, colors, radii, raster weights and prepared selections stay intact. The player reads the same package format and performs no additional visibility pass.

1. Choose an `.sxrq` scene. Enter a representative head position and rotation in local splat coordinates after import. Zero faces +Z. Match the vertical field of view, per-eye resolution, eye separation and clipping distances to the target. Alternatively enable **Use .sxrv viewpoints** to take the distinct cameras from the matching sidecar. Multiple budgets for the same pose count once.
2. Both eyes and two wider side views contribute. **Sample a step ahead** also checks two positions about 1.15 m forward and 0.25 m to either side at 64 mm eye separation. Distances scale with the configured eye separation. Choose views on both sides of important surfaces when people can walk around them.
3. Enter a new folder name under an existing directory and select **Create calibrated copy**. Allow memory for the scene, a verification copy and temporary visibility data. A matching `.sxrv`, if present, is rebound to the new package. Keep it with that copy. Leave **Use Prepared Detail Views** off to test the live selection.
4. Inspect both eyes while walking and turning at the intended budgets. Check side paths, rear views, effects and portals. To revert or recalibrate, start from the original package. Reapplying calibration to a copy can compound the priority changes.

The editor samples at most 360,000 rays per view and estimates each cell's opacity before and after occlusion. It reduces refinement priority only when the cell has little visible contribution in every sampled view. Cells with no observations and incomplete cells retain their priorities. Priorities stay at or above 0.5. This is a fixed estimate for the sampled region. A surface revealed by movement or animation may initially get fewer details. The option does not change the live splat limit or guarantee a frame rate.

## Quest scan colors (experimental)

Use **Quest Scan Composite** for a single scan whose colors were authored for display-space blending. The default field is empty. The scan keeps its 3D geometry, live sorting, level selection and opacity. This setting adds a temporary 8-bit RGBA image per eye and a fullscreen pass. At 1,704 square pixels per eye, the two color images need about 22.2 MiB together, before alignment or driver allocations.

1. Enable the Quest renderer and packed records. Use the built-in forward renderer and linear project color space. Set the camera to a full, perspective viewport without MSAA or dynamic resolution. Use a single-pass stereo texture array with both eyes, or a mono render texture with depth.
2. Drag `Runtime/SplatXRBuildingBlocks/Renderer/Shaders/QuestScanComposite.shader` into **Quest Scan Composite**. Keep the base splat shader, default color controls, disabled ASC CDL and zero backdrop distance. Assigning the shader also references it for player builds.
3. Compare a close object, an opaque occluder, shadows in the scan, and the same view in motion. Profile the complete application at the intended eye resolution on the target headset. Clear the shader field to restore the usual path.

By default, the scan blends into a cleared UNorm texture using camera depth. The last pass recovers straight RGB, decodes sRGB, restores premultiplication and blends over the camera just before forward transparency. Very dark colors, thin edges and HDR highlights may lose precision. Transparent objects drawn later appear in front of this layer. Use a single scan on that camera when exact interleaving with other transparent geometry is unnecessary.

Effect shaders, portal pairs, edited color grading and unsupported camera targets retain the ordinary draw. Switching paths can change the appearance. The optional pass has no knowledge of directional color beyond the values already stored in the scan. Verify per-eye rendering, performance and comfort on device before enabling it in a release.

### Isolated scan with a fixed center (experimental)

Only use this mode when the scan has **no opaque occluders**. It renders
the selected 3D splats again for each view. The camera can still translate
and rotate. No background is baked into the scan.

Set `questIsolatedScanSide` to 592 or 704 before the renderer updates.
Keep `questScanComposite` assigned. A temporary color target of that
approximate size is used per eye. Its width and height can each lose one
pixel so the central samples align with the destination. The requested
side must be smaller than both target dimensions and the aligned sides
must be at least 384 pixels. Read `QuestFocusedScanSize` after LateUpdate
to see the dimensions queued this frame. Zero means no isolated draw.

The middle 320 × 320 pixels use the destination pixel spacing. A 32-pixel
transition on each side connects this region to a coarser periphery.
Wide footprints use the two existing triangles to approximate that bend.
This is a fixed screen-space center. Detail and opacity can change near
the edges, especially with broad, translucent splats over a bright
background. Compare against the same selection with the side set to zero.
Test small head turns and the blend over a light background before
choosing a size. Lowering this value does not reduce the number of
selected splats or guarantee a particular frame rate.

**Depth is the caller's responsibility.** The smaller target cannot share
the camera's depth buffer. Set the side to zero before showing any object
that should occlude the scan, including a ball with its shadow disabled.
The ordinary full-sized scan pass then uses camera depth again. Portal
pairs and special effect materials retain their own paths. The packed base
shader can still use game tint, pulse and twist during an isolated draw.

## Compact Quest source files (experimental)

For a smaller PC input, [encode a SOG v2 scan](../Tools/SogToPly/README.md#compact-unity-sources-experimental) as a single `.tbsh` with a 256-entry directional palette or a `.tb29` with static colors. In **SplatXR > Prepare Quest Scenes**, add the compact file and set the source orientation and scale. For `.tbsh`, enable **Directional Colors** during preparation and on **Quest Scene Library**. The editor reads the compact file directly. Deploy the resulting `.sxrq` and any matching `.sxrh`. The source size limit applies only to the compact PC file.

## Quest directional colors (experimental)

Use view-dependent color for a scene that has spherical harmonic (SH) coefficients. This feature is opt-in. The base scene, visibility decisions, splat geometry, per-eye projections and the shared sort order are unchanged.

For SOG v2 with directional coefficients, [convert with `--sh-sidecar`](../Tools/SogToPly/README.md#optional-directional-colors-for-unity-preparation). Keep the generated `.ply` and `.sogsh` together on the preparation machine. Select the PLY in step 1 and enable **Directional Colors**. The editor verifies both files using the declaration in the PLY. Unmarked PLY files ignore neighboring sidecars. The headset uses the same baked `.sxrh` as for embedded coefficients.

1. In **SplatXR > Prepare Quest Scenes**, select a `.tbsh` or a raw binary little-endian Gaussian PLY. Enable **Directional Colors**. For embedded PLY coefficients, the importer accepts contiguous channel-major `f_rest_0` through `f_rest_8`, `f_rest_23` or `f_rest_44` for SH degrees 1, 2 or 3. It reads the property names even if the columns were reordered. See the [PLY layout](https://developer.playcanvas.com/user-manual/gaussian-splatting/formats/ply/). Lower degrees are zero-padded. Packed PLY, `.tb29`, CSV, binary snapshots and PLY files without embedded or declared directional data keep their static colors.
2. Keep the matching `.sxrh` file next to the `.sxrq` file, with the same name stem. The existing `.sxrv` file remains optional. Finish transferring all files before loading. The scene ID, original count, basis, table bounds, data and checksum are checked on load. The live detail and proxy color calibration tools carry the companion into the output directory after verifying that original records and their order remain unchanged.
3. On **Quest Scene Library**, enable **Use Directional Colors** before loading. To start with static colors and switch later, enable **Preload Directional Colors** before loading. Flip `useDirectionalColors` while the scene is active to compare. If the file was not loaded, reload the scene. Check `HasDirectionalColors`, `UsingDirectionalColors` and `DirectionalColorWarning` to distinguish a resident table from a draw that actually uses it.
4. Start with the packed base shader and a single main camera. Each original uses a direction from the current eye, transformed back to source coordinates. LoD proxies retain their fitted colors. Effect shaders and buffered portal pairs use static colors by default. To extend directional colors to these draws, enable both `useDirectionalColors` and `useDirectionalColorsInEffectsAndPortals`. The five built-in packed effects evaluate the direction at the displaced center. Buffered portal draws use the eye supplied to each draw. Measure the extra vertex work on your target headset. An absent, invalid or unsupported companion falls back to the base scene. The optional scan color pass controls blending independently.

The companion has 160 bytes of header and checksum, 16 bytes per pair of originals rounded up, and 48 bytes per palette entry (up to 65,536). The GPU table excludes the header and checksum. Loading temporarily keeps both CPU and GPU data. It requires a free vertex buffer binding. Blocks store signed half-precision base RGB and a 16-bit palette index in spatial order. Each channel stores 15 quantized coefficients with a shared exponent. Above the palette limit the editor groups similar entries, which introduces additional error. Compare color and stability at near and far viewpoints in both eyes.

Validation uses Unity Edit Mode, Play Mode on desktop Vulkan and D3D11, Android Vulkan compilation and fixed-view captures. No additional runtime package is required. Measure GPU time, frame delivery and memory in your application on the headset before enabling this in production.

## Quest surface anchors (experimental)

Use **SplatXR > Prepare Quest Brushes** after finalizing the scale, orientation and calibration of a scene. Select the finished `.sxrq` outside Assets and Packages. Both raw and portable scenes are supported. Choose **Room** for an environment or **Single object** for an isolated subject. The editor writes `.sxrb` next to the scene and checks the result with the runtime reader before publishing it. Existing files are never replaced. Rebuild the companion for a different scene ID.

Each anchor refers to an original splat and describes a position, stroke direction, size, pigment and detail level. The same file can drive brush marks and moving surfaces. The subject choice changes how anchors are prepared. Version 1 of the file does not record an object pivot or a scene type. Keep those settings in the application if needed.

In editor tools, call `QuestBrushBaker.Export(scenePath, maxAnchors: 32768, isolatedObject: false)`. The result includes the file path, count, byte length, scene ID and the SHA-256 digests of the payload and archive. Preserve these values from a trusted export for the application. The editor writes 32 bytes per anchor plus an 80-byte header and four bytes per block of up to 8,192 anchors. At 32,768 anchors the companion is 1,048,672 bytes. **Compress Prepared Quest Scenes** checks the association and copies these bytes unchanged. The optional file keeps its own block format.

The scene catalog covers geometry, directional colors and prepared views. Loading a scene alone leaves brushes disabled. For a selected scene, read the matching file with `QuestBrushSet.Read` using the expected count and hashes. On the main thread, check the scene identity again and call `QuestSceneLibrary.PrepareBrushLayer` before enabling the marks for a painting program. For additional moving surfaces, pass `stageWings: true` and initialize `BrushLayer.PrepareWings` with the correct scan-local pivot and span. Limit active marks and measure both eyes on the target device.

## Quest game signals and audio response (experimental)

Add `SplatAudioResponse` to an object with a packed `BaseRendererSplatXR`.
Use a small set of game signals to drive the visible splats, including
proxies. The component has no audio dependencies. It neither plays music
nor records sound.

1. Assign `focus` to a persistent transform at the target. An unset
   reference uses the renderer origin. Set `colorRadius` in world units
   for a soft spot, or leave it at zero to tint the whole scan.
   Destroying the tracked transform clears the effect. Assign a new
   target or explicitly set `focus = null` to return to the origin.
2. Set `pulseRadius` in renderer-local units to arm the movement envelope.
   Arm before showing the scene if possible. Keep the radius and
   `motion` enabled between hits. Use a negative `motion` for contraction.
   Set either to zero for color alone. In live LoD mode an interior
   pulse can use the existing selection, preserving the detail at rest.
   Near the boundary, a wider selection can redistribute detail.
3. On the main thread, send normalized band levels once per frame and
   call `Hit` once per accent. Run the sender before the renderer's
   `Update`. The bridge runs at execution order -50. It takes the peak
   of simultaneous events, then releases according to the half-lives
   in seconds. By default, the stronger of bass and beat drives motion
   and all four levels contribute to color.
4. Call `ResetSignals()` before seeking, changing scenes or switching
   targets. Stop sending values and reset on an in-game pause. Application
   pause clears the levels and ignores incoming hits until resume.
   Disabling the component releases its two renderer properties.

```csharp
using SplatXR;
using UnityEngine;

[DefaultExecutionOrder(-100)]
public sealed class ScanGameInput : MonoBehaviour
{
    public SplatAudioResponse response;

    // Call these from the game's main-thread update before drawing.
    public void Levels(float low, float mid, float high)
        => response.SetBands(low, mid, high);

    public void Hit(float strength) => response.Hit(strength);

    public bool TryScheduledHit(float strength, double now, double marker)
        => response.HitAt(strength, now - marker);

    public bool TryDelayedLevels(float low, float mid, float high, double ageSeconds)
        => response.SetBandsAt(low, mid, high, ageSeconds);

    public bool GameFrame(float low, float mid, float high, float beat)
        => response.SetFrame(low, mid, high, beat);

    public void ResetTrack() => response.ResetSignals();
}
```

**Separate the palette from movement.** Set `motionFrom` and `colorFrom`
in the Inspector or on the main thread. For a rhythm game, let the three
bands control the palette while hits alone drive motion. A hit can then
move a spot even during sustained bass without changing the hue.

```csharp
response.motionFrom = SplatAudioResponse.MotionSignal.Beat;
response.colorFrom = SplatAudioResponse.ColorSignals.Bass
                   | SplatAudioResponse.ColorSignals.Mid
                   | SplatAudioResponse.ColorSignals.High;
```

`motionFrom` also accepts `Bass`, `Mid`, `High` and the default
`BassOrBeat`. The peak and weighted hue use only the selected color
signals. `ColorSignals.None` disables the tint. A zero `motion` or
`pulseRadius` disarms movement. Switching a signal keeps the current
envelopes, so the new choice can take effect immediately. Call
`ResetSignals()` first to start from silence.

**Optional local twist.** Set `response.twist = true` to turn a region
around the line through the hit and the common camera position used for
the latest visible sort. A positive or negative `motion` sets the direction.
With direct control use `QuestLocalPulse.Twist(localHit, .5f, strength)`.
The default remains radial. Keep the hit location steady during a peak.
A newly published order can change the axis when you step sideways or
rotate the scan. Use a short hit on a stable target. Avoid twisting a
rapidly turning object when a world-fixed axis matters.

Use a uniformly scaled packed base scan and a sphere fully within the
guarded live view. A single eye can supply the coverage in a shared stereo
list. The turn fades in the last quarter radius of clearance. Cropped or
temporary views, nonuniform scaling, a center at the ordering eye and
incomplete coverage suppress the turn. The independent tint can continue.
Check `QuestPulseReady` after switching shapes. A zero amplitude restores
the ordinary projection. Arming either motion can still switch a prepared
view to live selection even at strength zero. Arm once before gameplay,
wait for `QuestPulseReady` on a visible target and keep the radius and
motion setting enabled across silent beats. Disarm after the song to
allow prepared levels again. The twist deforms the rendered splats only.
Physics and its collision meshes stay at rest.

For scheduled hits and delayed spectra, use real elapsed seconds on
one clock. Keep future markers in the game and submit each event once
when due. A late event starts partway through its release. Queue data
from audio callbacks and consume it on the main thread. After a stall,
call `SetBandsAt` for each packet with its own age. For example, with a
70 ms half-life a low band of 1 received 100 ms late contributes about
0.37 even if a fresh high band arrives on the same frame. The automatic
release drops each band and beat independently below 0.001. `SetFrame`
keeps explicit values below that threshold for the supplied update.

If the game controls playback speed or already computes the full
envelope, call `SetFrame` once per update instead. It replaces the three
bands and beat together, including lower levels and silence. Without a
new frame, release resumes in unscaled Unity time. Pause or seek with
`ResetSignals` and discard queued samples from the previous segment.

If the game computes the band envelopes and sends hits separately, call
`SetBandFrame(low, mid, high)` before rendering. It replaces only the three
bands, so a falling bass can reach zero immediately without erasing a hit.
A beat submitted on the same frame can come before or after this call.
Check `ResetVersion` for changes on the main thread to discard pending
packets after a reset, reactivation or app pause. When retargeting a
queued spatial effect also compare the target reference.

The optional [game audio sample](../Tools/QuestGameBands/README.md) meters
a dedicated Unity AudioSource in the game and sends these band frames.
The renderer itself has no dependency on Unity's Audio module.

### Direct control

If you own the envelopes in your game, leave the bridge disabled and
assign the properties yourself before drawing.

```csharp
scan.QuestColor = QuestSplatColor.Spot(worldHit, 0.8f,
    new Vector3(0f, 0.35f, 1f), 0.6f);
scan.QuestPulse = new QuestLocalPulse(
    scan.transform.InverseTransformPoint(worldHit), 0.65f, strength);
```

- `QuestSplatColor.Global(linearRgb, amount)` and `Spot` select a hue
  from linear RGB. Neutral gray desaturates. The shader mixes toward
  that hue at the graded splat's linear luminance before the sphere shadow.
  It leaves opacity alone. Final pixel luminance can still change with
  transfer functions, blending and quantization. Color works in the
  packed base and five packed animation shaders, including portal draws.
- `QuestLocalPulse` moves the packed base shader's centers and deforms
  their projected ellipses. Use local coordinates after the material
  scale. The effect tapers to zero at the radius. Strength is clamped
  to [-1, 1]. A radius in [0.01, 100] with zero strength keeps conservative
  culling active. To synchronize the first visible motion, check
  `scan.QuestPulseReady` before starting a track. It reports a recent
  submission for the same target and radius, including portal draws.
  An interior pulse reuses live LoD only when the affected centers fit
  in one eye of both the requested and the published view. After a jump,
  wait for a fresh draw before relying on readiness. A cropped scan or
  an active prepared-view mode still needs a wider live order. Color can
  respond while that order is pending or another shader controls motion.
- This is a visual effect. Physics, picking and depth order use the
  resting geometry. Large overlapping splats can still change their
  appearance during head movement. No per-hit sorting, additional
  render target or per-splat audio buffer is required.
- Direct properties can persist across a library scene switch. Set
  either property to `default` to release it. Compare the effect
  in both eyes and measure the full application's frame times on
  your target device.

## Quest group contact (experimental)

A prepared group of exactly two scans can show one soft contact on a
horizontal virtual support. Put the room in slot 0 and the placed object in
slot 1. This optional shading affects the final projected RGB of nearby
room splats in the group. It leaves coverage, depth order, opacity and
the placed scan unchanged. It does not create a collider, determine a
surface, or cast a directional shadow.

Call `group.SetManualSpot(new Vector4(foot.x, foot.y, foot.z, amount))`
on the main thread before group submission in **each** frame after the
player confirms the foot position. Use world coordinates in metres and
a positive linear-light attenuation up to 0.28. The disc fades from a
4.5 cm core to a 10.5 cm radius, with a vertical tolerance below 1.2 cm.
Apply this only when the scan represents a horizontal support at that
height. The test uses splat centres. Large footprints, gaps or adjacent
objects at the same height can make the result look misplaced.

The host owns the match between the point, the placed pose, tracking
and both scene publications. Omit the call or pass `Vector4.zero` as
soon as those conditions change, including while grabbing the prop.
A missing or invalid spot has no effect. The group also rejects
incompatible offers, active pulses, probes, passages or warmup. A room
with an active field must keep the entire support disc inside a quiet
zone of at least two metres. The field must leave each affected point
still. Solo renders and waiting-room views receive no contact.

Use the matching projection compute asset. An older asset without the
`SplatXRManualSpotV1` marker cannot apply the contact. Verify the effect
and frame time on the target headset before enabling it in a scene.

## Quest sphere shadow (experimental)

The optional sphere shadow lets a moving virtual object darken a scanned
surface in the packed base shader. It works with a prepared scene loaded by
`QuestSceneLibrary`. It starts disabled.

1. Assign an enabled `SphereCollider` to `shadowCaster`. Keep its transform
   free of shear. Its world center and maximum absolute axis scale determine
   the shadow. A trigger works as well.
2. Set `shadowDirection` to the world-space direction **from** the light
   toward the scan. Use `shadowDistance` to bound the effect in world units
   measured from the sphere center. The outer rim, the start and the last
   quarter of the range fade. Adjust `shadowStrength` from zero to one.
3. Clear the collider reference or disable the collider to stop the effect.
   Read `UsingSphereShadow` alongside the submission report. Test the cost
   on your target headset.

The vertex shader evaluates each original or proxy at its world center
for every quad corner. The factor attenuates the final linear RGB after
grading and game lighting. On a scan target the shader encodes that result
before blending. Signed and over-range channels retain their previous
multiplication. Quantization and display-space blending can affect the
result for overlapping splats. Opacity, coverage, ordering and visibility
selection stay unchanged. Both portal cameras use the same
world-space shadow. Packed animation shaders omit this effect. There is no
additional texture or shadow render pass. Large splats can soften the
boundary. A single sphere approximates light occlusion along a single
direction. The scan does not supply a shadow map, bounced light or surface
normals. The Physics block's mesh can cast Unity shadows separately.

## Quest portal cameras and draw reports

For Built-in stereo portals, keep both cameras as direct children of the
tracked main camera. Use one mono camera for each eye, ordered before the
main camera. Include the scan layer on both portal cameras and exclude it
from the main camera. Keep the portal surface out of its own capture.
Assign both eyes and enable the buffered portal pair on the renderer.

- Enable `questPortalCommands` on a renderer that has two dedicated
  cameras and one scan. Each camera must see **only** the scan layer.
  This opt-in path attaches a draw to both cameras at
  `CameraEvent.BeforeForwardAlpha`. It detaches on a missed submission or a
  change of target or layer mask. Use it when automatic portal cameras
  miss a camera-specific draw even though a manual render shows the scan.
  Leave it off for shared cameras or if the scan must sort together with
  other transparent meshes.
- On both `BlendingPortalCamera` components, enable `matchHeadsetView` to
  pair each XR projection with the corresponding eye pose. Use an unscaled
  camera rig. A missing or non-rigid eye transform suppresses the buffered
  pair. With this option off, the existing +/- 3 cm eye offsets are used.
- Enable `matchEyeTextureSize` on both cameras to follow the current XR eye
  texture dimensions. The default XR size stays at 1680 by 1760. Desktop
  controls stay at 488 by 512. Changing XR resolution can reallocate the
  targets. Avoid changing it continuously during a session.
- The vignette material accepts straight alpha by default. For splats drawn
  over transparent black, clear both cameras to solid `Color.clear` and turn
  on **Premultiplied Eye Textures**. All sources in these targets must use
  compatible alpha. A softness of zero gives the aperture a hard edge.
  Use a separate material instance for this pair.
- Attach `QuestPortalSurface` to the aperture's MeshRenderer and assign the
  buffered source for that pair. It hides the aperture unless both cameras
  completed their offscreen passes this frame. It owns `forceRenderingOff`
  and keeps the surface hidden when disabled. This guard targets one source
  per pair. Its render callbacks require the Built-in pipeline.

After the renderer's LateUpdate, inspect `QuestLastSubmission` on
`BaseRendererSplatXR`. Check `InFrame(Time.frameCount)` before counting a
draw. `Splats` counts the shared list once, `Budget` is the applied splat
limit, and `Order` identifies the published order within this renderer.
`Passes` is two for two portal draws and one for an instanced stereo draw
or a queued scan pass. `ScanPass` identifies the latter. An order can stay
available through `QuestSubmittedCount` when drawing is suspended. Commands
can still be culled or dropped. Use headset telemetry for delivered frames.

`GameColor` reports a queued game tint. `GameMotionGain` is the signed
shader gain after motion coverage checks. It is zero on silent frames or
when the renderer suppressed the deformation. `GameTwist` is true on a
draw with a nonzero twist. These values can describe a draw even when the
effect's target is off screen. Count them on each fresh submission. Use
`QuestPulseReady` separately to check whether the current order can accept
a pulse before triggering the first beat.

The optional editor mesher now runs in an isolated temporary folder.
A new mesh gets a fresh OBJ name when a previous OBJ or its metadata exists.
The editor checks the source again after the external job. It tests a
representative ray against a temporary collider before applying changes
as one undoable step. This catches empty or collapsed meshes, but cannot
verify every surface or the scene's transform. Inspect collisions and the
resulting shadow separately in your scene.
No mesher executable or new license is included.

## License

The SplatXR Toolkit is released under the [MIT License](LICENSE.md).

Portions of the splat shaders are adapted from GaussianSplats3D by Mark Kellogg (MIT License). See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
