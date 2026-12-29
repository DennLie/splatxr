<p align="center">
    <!-- doc badges -->
    <a href="https://splatxr.github.io/docs/index.html">
        <img alt="Documentation" src="https://img.shields.io/badge/docs-splatxr.github.io-ff6a3d.svg"></a>
    <!-- license badge -->
    <a href="LICENSE">
        <img alt="License" src="https://img.shields.io/badge/License-MIT-blue.svg"></a>
</p>

<h1 align="center">SplatXR</h1>

<p align="center"> Unity toolkit for AR/VR 3D Gaussian Splatting </p>

<p align="center">
    <a href="https://splatxr.github.io"><b>Project Page</b></a> ·
    <a href="https://splatxr.github.io/docs/index.html"><b>Documentation</b></a> ·
    <a href="https://arxiv.org/abs/2610.26338"><b>Paper</b></a> ·
    <a href="https://github.com/splatxr/splatxr/releases"><b>Releases</b></a>
</p>

<p align="center">
    <img alt="SplatXR demo" src="https://splatxr.github.io/static/images/SplatXR_gif_optimized.gif" width="350">
</p>

# About

SplatXR is an open-source Unity toolkit for building XR (AR/VR/MR) applications with 3D Gaussian Splatting (3DGS). This toolkit is described in our UIST 2026 paper, [*SplatXR: A Toolkit for Multi-Layered Extended Reality via On-Headset 3D Gaussian Splatting*](https://arxiv.org/abs/2610.26338).

The toolkit is structured around a **modular building block system**:

- **Rendering**: optimized, standalone on-headset visualization of Gaussian splats.
- **Physics**: collision detection and physical interaction through mesh-augmented splats.
- **Effects**: shader-based effects such as disintegration, radial reveal, and digital rain.
- **Blending**: portal-like compositing between virtual splat scenes and real passthrough.

Building blocks are added from the **SplatXR Building Blocks Panel** in the Unity editor and can be applied to splat GameObjects.

SplatXR was developed at Princeton University's Situated Interactions Lab (PSI Lab).

### Platform Support

| Platform        | Status                                                                 |
| --------------- | ---------------------------------------------------------------------- |
| Meta Quest 3    | Fully supported                                     |
| Apple Vision Pro | Mostly supported for rendering in VR and AR      |
| Other Unity XR headsets | Likely to work; contributions welcome                          |

# Quickstart

## 1. Installation

### Prerequisites

- Unity **2022.3** or newer (tested on Unity 6.2)
- An XR project set up for your target headset (e.g. the Meta XR SDK for Quest 3)

### Install the Unity package

1. Download the latest release from the [Releases page](https://github.com/splatxr/splatxr/releases) and unzip it (or clone this repository).
2. Open your Unity project and go to **Window > Package Manager**.
3. Click the **+** button in the top-left corner and select **Add package from disk...**.
4. Select the `package.json` file inside the `SplatXRToolkit` folder.
5. The package appears in the Package Manager under **In Project**.
6. Open **SplatXR > Building Blocks Panel** from the Unity menu.

### Install the meshing tool (optional, needed for Splat Physics)

The [Splat Physics](https://splatxr.github.io/docs/building-blocks/physics.html) block uses a separate meshing tool to generate collision meshes. The release may already include the meshing tool in `SplatXRToolkit/Runtime/SplatXRBuildingBlocks/Physics/`. If it isn't there, download it for your platform:

- **Windows:** [splatxr_meshing.exe](https://github.com/splatxr/splatxr/releases)
- **macOS:** [splatxr_meshing_mac](https://github.com/splatxr/splatxr/releases)

Place it in `SplatXRToolkit/Runtime/SplatXRBuildingBlocks/Physics/` (or your project's `Assets` folder) without renaming it. On macOS, the first run may be blocked; allow it under **System Settings > Privacy & Security > Open Anyway**.

See the [Installation guide](https://splatxr.github.io/docs/installation.html) for more detail.

## 2. Add your first splat

Don't have a splat yet? [Download a sample splat](https://drive.google.com/file/d/1jSminyShIB1PNanPwkbY0LOUug2h0wm9/view?usp=sharing).

1. Open **SplatXR > Building Blocks Panel**.
2. Select the **Splat Renderer** building block.
3. Enter an **Object Name** and keep **Renderer** set to **Base Renderer**.
4. Click **Browse** next to **Input Splat File (PLY)** and choose your `.ply` file.
5. Click **Add to Scene**.

Your splat is now rendered in the scene and ready for the other building blocks: physics, effects, and blending.

## 3. Build to your headset

Build and deploy as you normally would for your XR platform. The existing mesh renderer has a guideline of roughly **200k** visible splats (see the [FAQ](https://splatxr.github.io/docs/faq.html)).

### Experimental Quest renderer

Select **Base Renderer** and check **Quest Renderer (Experimental)** in the building block panel. For an existing object, enable **Quest Renderer** on its **Base Renderer Splat XR** component. The option defaults to off. Edit mode keeps the mesh preview. In Play Mode, look for **Quest Renderer · Active** in the Inspector.

- Use the standard SplatXR shader, Radial Reveal, Disintegrate, Digital Rain, Grow or Pulse. Assign a camera tagged `MainCamera` and a graphics API with instancing and vertex-stage structured buffers. Start with Vulkan on Quest. Unsupported configurations fall back to the mesh path. The optional Built-in portal pair has its own setup below. Turn the option off for other multi-camera setups or per-renderer material overrides.
- **Quest Require Buffered** is off by default. For large scenes, enable it to hide the object instead of allocating the full mesh when the Quest path cannot draw it. This includes unsupported shaders or an excluded main camera. It also prevents a full-detail upload from a stale assigned LoD. Rebuild a stale asset and reload it before use. Leave this option off for effects and portal views that depend on the legacy path.
- **Effects.** The standard shader and `SplatXR/SplatEffectRadialReveal`, `SplatXR/SplatEffectDisintegrate`, `SplatXR/SplatEffectDigitalRain` and `SplatXR/SplatEffectGrow` share the GPU buffers. Use the existing Effects building block and select Grow as a custom effect. Include a material reference for each shader you switch to at runtime so the build keeps it. Other effects can require a full mesh and substantially more memory. Switch back to a supported shader to resume buffered drawing.
- **Animation and budgets.** Radial Reveal and Grow use the full-size visibility bounds. Even hidden splats can count toward the budget. Grow keeps its glow across the full disc. Disintegrate expands visibility and draw bounds by 0.87 world units for the entire animated or paused pose. It may keep the previous static pose while the new order is being prepared. Stop and set the time to zero to reset. As with the mesh renderer, sorting and crop tests use the original centers, so overlapping moving splats can blend in the wrong order. Changing LoD can change the displacement pattern. The pixel budget estimates the resting geometry.
- **Pulse.** Use the Pulse material directly. Its displacement follows the scaled local position and the splat size changes over the cycle. Visibility covers the entire oscillation for both eyes. Increasing intensity may wait for a new selection. Like the mesh effect, sorting uses resting centers, so nearby translucent layers can change order visually during large pulses. The LoD pixel estimate is based on the resting shape.
- **Digital Rain.** Visibility covers the whole fall path in world space, including the streak and any increase in splat scale. Paired portal cameras share one selection for the two views. Until the first selection covers the fall, the effect stays transparent. A tall fall can bring many more cells into the budget. The renderer still sorts, crops and prioritizes by the original positions. Streaks can blend out of order or change columns as the LoD changes. If you animate direction, height, scale or streak length, those settings can lag behind the current effect time by one selection. The completed and stopped effect returns to rest.
- **Quest Precise Room Sort** is off by default. It retains the same 65,536 distance bins, concentrating more precision between 0.125 and 16 world units. This can reduce ordering changes on nearby overlapping surfaces during movement. The tradeoffs are lower precision outside that range and possible extra CPU time. Test close-ups and distant backgrounds.
- **Quest Sort Interval** sets the minimum time between updates when the view changes (default 0.033 seconds). The last completed order is drawn while a worker computes the next one. **Quest Frustum Padding** adds a margin in world units (default 0.1) to cover head motion. Increase it if splats appear late at the edges during fast turns.
- **Dense LoD Proxies** is off by default. Try it on dense surfaces that develop gaps at coarse detail levels. It increases coverage away from the peak for proxies with source alpha above 0.70. It keeps the center opacity and the same submission count. Original splats are unchanged. During fades the optional edge trim leaves more room for the brighter tails. Inspect thin features, layered transparency, background crops and fades. Edges may appear thicker and the extra fragment work can increase GPU time.
- **Quest Trim Edges** is off by default. It draws smaller rectangles for faint splats, preserving the Gaussian profile inside each rectangle. It can omit individual contributions below 0.5/255 alpha after material transparency. Many small contributions can add up, so check both eyes in motion, especially around thin details and translucent surfaces. Compare GPU time with the same view and budgets. The option works with both buffer formats, leaves selection and sorting unchanged, and adds vertex work. The pixel budget still estimates the full rectangles.
- **Quest Backdrop Start** is an additional, stronger crop under **Quest Trim Edges**. Leave it at zero unless the asset has a dense, overlapping shell of background splats, with a clear radial gap from the rest of the scan. Use the center distance from the converted asset origin, before material and GameObject scaling. For example, if all scene detail is inside radius 50 and a sky shell is at 100, try 80. Check the original splats and the baked levels. Beyond this radius, a center alpha of 0.98 or higher limits each side of the projected rectangle to 60% of its original length. The extra crop loosens as alpha falls to 0.90. During a material fade this can briefly brighten individual edge pixels. This can remove visible contributions up to about 0.24 alpha and expose hard edges, gaps or shimmer in sparse backgrounds. Test both eyes, all viewing directions, fades and the lowest supported detail level. This setting does not reduce instance counts or change the pixel budget estimate.
- **Quest Turn Mode** applies to a perspective main camera with baked LoD. **Standard** keeps the configured interval. **Faster Updates** shortens the minimum interval to 20 ms during quick head turns if it was longer. A busy worker still finishes before the next selection starts. **Anticipate** also extends the leading edge of each eye's selection area and detail priority after two consistent motion samples. Drawing always uses the current camera projection.
- Start with **Standard**. Compare **Faster Updates** and **Anticipate** on the same route, including stops and quick reversals. Watch order age, submitted instances, GPU time and stale frames on the headset. Faster updates can increase CPU load. Anticipation can reduce detail elsewhere, and an in-flight selection can still favor the previous direction briefly. The modes are experimental and leave the device refresh rate unchanged.
- The Inspector reports **Submitted / Loaded**, CPU **Selection Time** and **Order Age**. Submitted counts the entries in the shared list. A portal pair submits this list twice. The shader may still discard splats. Order age measures time since the view snapshot and can grow while stationary.

The renderer uploads static attributes once in chunks of up to 16,384 records. A worker checks blocks of up to 256 against both eye frusta, tests individual bounds and cropping, then uses a stable 16-bit counting sort on distance from the head. Only the resulting 32-bit IDs are uploaded to alternating buffers. For the main camera, one instanced quad draw uses the same order for both eyes and projects each eye separately.

#### Prepare scenes in Unity and switch files on the headset

For PlayCanvas SOG v2, use the optional [offline SOG to PLY converter](Tools/SogToPly/README.md) on your PC first. It accepts a local `.sog` archive or its unpacked scene. It needs Python, NumPy and Pillow only on the PC. Keep the original file for view-dependent color. The converter exports base color and warns when it drops higher spherical harmonics.

1. Open **SplatXR > Prepare Quest Scenes**. Drag files or folders into the window. Choose the source up axis, scale and offset. The batch shares this transform. Use separate batches for different coordinate systems. Inspect a known direction and object size before shipping.
2. Select an output folder outside `Assets` and `Packages`, for example `Build/QuestScenes`. Choose **Prepare .sxrq Packages**. Each input gets a separate file with packed originals, three spatial detail levels, local priorities, raster estimates and the original index mapping. Existing files are preserved. A failed input does not discard other completed files.
3. Add **Quest Scene Library** to the GameObject with **Base Renderer Splat XR**. Assign a supported SplatXR material on the Mesh Renderer and use a camera tagged `MainCamera`. The library always uses packed buffered rendering. The inspector CSV or binary is optional and can provide a starting scene. Its separate Quest Renderer toggle and baked assets still work independently.
4. Start the app once to create `Application.persistentDataPath/SplatXR`. Copy the completed packages there. For Quest builds, this is typically `/sdcard/Android/data/<application-id>/files/SplatXR`. Example for an app installed on your own development headset, replacing `com.example.viewer` with its Android application ID. Copy to a temporary name and rename after transfer so the file list only shows complete packages. Use a fresh name for every revision.

```sh
adb push orchard.sxrq /sdcard/Android/data/com.example.viewer/files/SplatXR/orchard.part
adb shell mv -n /sdcard/Android/data/com.example.viewer/files/SplatXR/orchard.part /sdcard/Android/data/com.example.viewer/files/SplatXR/orchard.sxrq
```

5. Choose **Initial File** (a file name only) or leave **Load First On Enable** on for the first file in ordinal name order. Bind controller or UI events to `NextScene()`, `PreviousScene()` or `LoadScene(string fileName)`. In Play Mode the library inspector shows the local folder, files and status. `Refresh()` updates `Files`. Copying files into the app directory needs no app rebuild. Keep your original exports outside the app directory.

**Building the scene list in Unity**

1. Place the trusted .sxrq exports and any matching .sxrv and .sxrh files in one folder. Match the names exactly, including case.
2. Select **Assets > Create > SplatXR > Quest Scene Catalog**. In the Inspector, click **Rebuild from Prepared Folder**, choose the folder and save the project. The editor checks each package and its companions. Cancellation or an invalid package leaves the previous list in place. The Inspector warns about stray companion files.
3. Reference the catalog asset from your scene. It stores file names, original counts and IDs. Copy the files separately to the device folder used by `QuestSceneLibrary`. Disable **Load First On Enable** and clear **Initial File** for a catalog-driven menu.
4. Use `catalog[i].FileName`, `OriginalCount`, `HasViews` and `HasColors` for the menu. The list uses ordinal file name order. Resolve saved selections by name after rebuilding, as indices may change.

```csharp
if (catalog.Count > 0)
    catalog.LoadScene(library, 0);
```

Call this on the main thread with the library enabled. Wait for `sceneChanged` before updating interactions. Use this method for every selection in the menu. The library's own folder navigation remains available and does not consult the catalog.

**Loading a known build of a scene**

For a catalog bundled with your app, set **Load First On Enable** off and leave **Initial File** empty. Call the following method on the active library from the main thread.

```csharp
library.LoadVerifiedScene("orchard.sxrq", sceneId, detailId, directionalId);
```

Record the IDs from the trusted, uncompressed exports during the build. Each file has its own ID, written as 64 lowercase hexadecimal digits. Compute SHA-256 over all bytes except the last 32 and verify that those 32 bytes equal the computed digest. Store the resulting IDs with the app. A hash of the whole file includes the trailer and has a different value. The scene ID embedded in a companion identifies the parent scene.

The reader checks the actual bytes against the trailer and the supplied ID during one pass per file. Supply `sceneId` for the geometry and an optional `detailId` for the .sxrv file. When specified, the views are required even if rendering live. On a mismatch the current scene stays visible and `LastError` describes the failure. An optional `directionalId` selects the .sxrh companion when directional colors or their preload are enabled. A missing or mismatched color file falls back to the scene colors and sets `DirectionalColorWarning`. Omit either companion ID to ignore that file.

Wait for `sceneChanged` to confirm publication, including on a reload of the same name. `CurrentFile` continues to refer to the displayed scene while a replacement is loading. The IDs follow the selected scene through suspension. Use a verified request for every catalog switch. Ordinary `LoadScene`, `NextScene` and `PreviousScene` continue to accept independently prepared files.

**Storing prepared scenes in less space**

Use **SplatXR > Compress Prepared Quest Scenes** once the scene, views and colors are final. Select the prepared folder and a parent for a new `<folder>-Portable` directory. Pick a location outside the Unity project. Each input must have a distinct name and every companion needs a matching scene. The command checks all outputs before publishing a new directory. It leaves the original exports in place. Keep the originals for rebaking and for older players.

The catalog and scene library accept the resulting files alongside ordinary exports. The extensions stay the same. The optional SXRC v1 envelope stores checked blocks of up to 1 MiB and restores the original bytes during a forward read. Compression reduces storage for many scenes and adds decoding work at load time. Measure both on the target device. The decoded scene still needs its usual RAM and GPU buffers.

**Reading bundled files directly**

For a trusted local ZIP or APK with files at `assets/orchard.sxrq`, `assets/orchard.sxrv` and `assets/orchard.sxrh`, use the verified archive entry point. Pass an absolute path to the archive and the IDs from the original exports or the checked catalog.

```csharp
library.LoadVerifiedArchive(archivePath, "orchard.sxrq", sceneId, detailId, directionalId);
```

The loader reads each entry in turn without extracting a second copy into the scene folder. Use exact case and a unique entry for each name. The same companion and error rules apply as for `LoadVerifiedScene`. A request stays with the same archive on resume. The archive must be available as a local file throughout the load. For split Android installs, check which archive actually contains the assets. A streaming-assets URL is not a file path.

**Supported inputs**

| Input | Interpretation |
|---|---|
| Binary little-endian 3DGS PLY | XYZ, DC color, log scales, WXYZ rotation and logit opacity. An explicit `opacity_linear` takes precedence. |
| PlayCanvas compressed PLY | Chunk ranges and packed position, rotation, scale and color. |
| Headerless `.splat` | 32-byte records with XYZ, linear scales, RGBA and byte-coded WXYZ. |
| SplatXR `.csv` or `.bytes` | Existing SplatXR columns or binary snapshot in source space, with covariance and linear opacity. |

This workflow renders base color. It skips higher spherical harmonics and preserves faint originals. The transform rotates and scales the ellipsoid as well as its center, followed by SplatXR's X reflection exactly once. The Unity decoders add no external libraries. For ASCII PLY, SPZ or KSPLAT, export to a supported format first. Check the rights to each source scan separately.

**Runtime behavior**

- The reader validates sizes, layout, values, index mapping and SHA-256 on a worker. Use trusted data. The digest detects copying errors and does not authenticate a publisher. `Upload Budget Ms` is a soft per-frame target for uploading packed chunks. Buffer allocation, GC and the first order can still cause longer frames.
- The previous view stays active during preparation. A failed or cancelled load keeps it. The latest request wins. Watch `IsLoading`, `PendingFile`, `CurrentFile` and `LastError`. A valid camera and supported material are required for the switch. `CancelLoad()` abandons the request and `ClearScene()` releases the prepared scene. The `sceneChanged` event carries the file name when the first selection is ready, even if the current view contains zero visible splats. Use it to change matching collision meshes and other scene objects. Packages contain only splat data. Portal cameras and effects use the same renderer settings as the inspector path.
- The file uses about 52 MB per million originals. It loads fully into memory. During a switch the current scene and incoming scene can coexist, including CPU arrays and GPU buffers. Check peak memory on the device. Lowering the visible budget only reduces selection and draw costs. The file format allows at most 12,582,912 packed records including proxies across three 128 MiB pages. The actual device and available memory may impose smaller limits.
- Start at **300,000** submitted splats, compare 200,000 and 400,000, and check estimated pixels, both eyes and frame times over several different scenes. The active count includes LoD proxies. `TryGetSourceIndex` maps an original's spatial slot to its zero-based input row. A merged proxy represents more than one source row.

#### Game-controlled light and movement

Add [SplatAudioResponse](SplatXRToolkit/Runtime/SplatXRBuildingBlocks/Effects/SplatAudioResponse.cs) to a packed scan. A game can supply normalized bass, mid, high and beat envelopes with `SetFrame`. For independently timed hits, use `SetBandFrame` and `HitAt`. The [game input examples](Tools/QuestGameBands/README.md) include a silent signal source. They need no microphone.

An optional [light wave](SplatXRToolkit/Runtime/SplatXRBuildingBlocks/Effects/QuestLightWave.cs) adds a bright shell, a height-limited horizontal ring or a moving band to the same draw. Send one `SetWaveFrame` before rendering. It can coexist with the music tint and local hits. The light is sampled in the undeformed scan after material scale. It changes no positions, opacity, depth order or visibility bounds. It also works on the five supported packed effect materials. Check `QuestLastSubmission.GameWave` on a fresh submission to see whether it was queued. A queued light may miss the visible surface.

#### Optional adaptive LoD budget

Enable **Quest Adaptive Budget** on a renderer with LoD and a positive splat or pixel limit. The current XR display rate sets the time available for one frame. The setting does not request a refresh-rate change or change render resolution. It starts at the configured limits and scales both positive limits together. A limit set to zero stays unlimited.

- The controller samples [application GPU time](https://docs.unity.com/en-us/engine/6000.3/script-reference/unityengine/xr/xrdisplaysubsystem/trygetappgputimelastframe) and [display refresh rate](https://docs.unity.com/en-us/engine/6000.0/script-reference/unityengine/xr/xrdisplaysubsystem) from Unity XR once per frame. Providers can omit these statistics. Without valid measurements the last requested scale is retained. The inspector reports unavailable timing as a waiting state.
- Three samples above 86% of the frame interval in eight matching frames reduce the scale. Reductions target 78% and are limited to 25 percentage points at a time. The selection must apply the revised limits and render six more measured frames before another change. Forty-five consecutive samples below 70% restore five percentage points. The permitted scale is 25–100%. These thresholds are experimental.
- The GPU statistic includes the entire application. Other GPU work can also lower the splat budget. It cannot detect all CPU stalls, compositor misses, thermal issues or expensive loads. Multiple adaptive renderers respond to the same measurement. Start with one main renderer and test head turns and effects on the target device. The coarsest visible cells can exceed a limit to maintain coverage.
- Use `QuestAppGpuMs`, `QuestDisplayHz` and `QuestBudgetScale` for telemetry. `QuestAppliedSplatBudget` and `QuestAppliedPixelBudget` (absolute estimated pixels across both eyes) describe the last published selection. They can lag the request while a worker finishes. `QuestSubmittedCount` is the actual splat count submitted from that selection. Disable adaptation for controlled comparisons.

#### Optional stereo depth backdrop

**Use this experimental path for a static, forward-facing part of a scan.** By default it captures one perspective view per eye from a fixed anchor. Keep the original file and a complete 3D scene for unrestricted movement. The regular scene baker, effects and portal settings are unchanged.

1. Choose **SplatXR > Prepare Depth Backdrop (Experimental)** in a project using Linear color. Use the same input formats as **Prepare Quest Scenes**. Convert SOG v2 to PLY first. Set the up axis, scale, offset and viewing orientation. At the aligned origin the camera looks along +Z. All outputs share that coordinate system.
2. Choose a start distance and three representative depths, ordered from near to far. All distances use the transformed scene units. Check the scale before using a 0.064 eye separation. Use a field of view wider than the expected camera view to allow some head rotation. The square capture does not cover the whole sphere.
3. By default the baker keeps every original with center Z below the start distance in a new near `.sxrq`. Select an output folder outside `Assets` and `Packages` when prompted. A background-only source needs no near package. Everything at or beyond the start is captured into a new Unity asset in `Assets`. The two intermediate boundaries use midpoints in inverse depth. The material contains three premultiplied stereo layers and one RGB inverse-depth map per eye. At 1056 square the eight RGBA8 slices require about 34 MiB before driver overhead.
4. Put **Quest Depth Backdrop** on an object at the anchor, with positive uniform scale. Assign the asset and one active perspective **Target Camera**. The object's layer must be visible to the camera. The two stereo eye images are selected automatically. Mono Eye chooses one baked eye for desktop preview.
5. For a split scene, use **Quest Scene Library** as described above to load the near package. Align the near renderer with the anchor at unit material scale. Assign the library to the backdrop and set **Near File** to its exact file name, including `.sxrq`. The backdrop draws only when that file is current. Leave both fields empty for a standalone backdrop. The Unity asset must be included in the application. Copying a new near file to the headset does not install its companion asset. Do not draw the full original over its own backdrop.

**Optional inner view.** Enable **Add a sharper inner view** for a static scene that needs more detail near the original viewing direction. Try an outer field of 110° and an inner field of 75° at 1056 pixels per side. The two captures share the anchor, depth ranges and effect box. The material uses the inner view where the projected ray fits and blends into the outer view in a narrow overlap. This detail stays fixed to the capture, so turning your head moves it away from the screen center. The outer field still limits coverage.

The editor shows raw texture storage for both eyes. At 1056 pixels the optional second capture raises this from 34.03 to 68.06 MiB, plus driver and runtime overhead. The blend region samples both sets of textures. Compare it with a single wider capture for your scene and profile the complete app. Existing single-view assets use their original material settings.

**Keep one region live.** Enable **Save an effect region as a separate 3D package** and place the cyan box in the aligned, X-reflected coordinate system of the capture. The Scene view draws the box at the world origin's coordinate frame, with no additional renderer transform. It selects centers inside the box, including its faces, before applying the depth split. These originals go to the separate `_Effect.sxrq` file. They appear in neither the near package nor the backdrop. The editor rejects an empty selection or a split with no background. A box can cut through an object or include unrelated geometry. Inspect its edges and allow for volume and motion.

Load the effect file on a second aligned renderer with its own Quest Scene Library and a supported material, for example Pulse. Set **Initial File** explicitly on each library. Both libraries see every package in the shared folder, including the effect file. Use explicit `LoadScene` calls to switch the pair and disable the effect renderer when leaving the scene. The two libraries load independently, so check both **CurrentFile** values before starting an effect. If only an effect file and backdrop were produced, pair the backdrop with that file. Budget the two renderers together. They have separate selections and transparent draw orders. Check overlaps visually.

Keep animated, interactive and physically simulated objects in separate live 3D layers. Baking flattens the distant records in the chosen source. Individual baked splats cannot be animated, hit-tested or recovered from the textures. The near package uses its own source indices. Keep original IDs and bindings on any objects that need them. The background draws before transparent splats and writes no depth. Objects crossing the split or interleaved with a background surface can show incorrect occlusion. Portals and other cameras need their own view or the original 3D renderer.

For music-responsive lighting, connect an existing float event to `QuestDepthBackdrop.SetIntensity(float)` or animate **Intensity**, **Tint** (including opacity) and **Layer Intensity** (near, middle, far). These inputs change the instance without editing its shared material. No audio listener or microphone capture is added. Drive individual splat movement through the live SplatXR effects.

The shader projects the current eye ray into each nominal plane, samples that layer's inverse depth at the estimated source position and reprojects the color. This approximates parallax near the anchor. It cannot reveal hidden surfaces. Out-of-view regions are transparent. Check both eyes after translation, rotation and scene changes. Measure the complete application on the intended device before choosing a refresh rate.

#### Optional portal pair in the Built-in Render Pipeline

1. Set up the Blending portal as usual. Keep its two enabled perspective cameras as direct children of the camera tagged `MainCamera`, with one `BlendingPortalCamera` per eye. Include the splat layer in both eye cameras and exclude it from the main camera.
2. On the splat object, enable **Quest Renderer** and **Quest Use Portal Pair**. In Edit Mode click **Set Up Portal Pair**. This assigns the two references, sets **Target Eye** to **None** on the texture cameras and places their depth values two and one units below the main camera. The operation supports Undo and leaves layer masks unchanged. Disabling the option later leaves those camera settings in place.
3. In Play Mode check both portal textures, the composited view and any overlay camera. Temporarily excluding the layer on one eye or assigning invalid references disables the pair. In this mode the renderer never switches to a full mesh, even for an unsupported effect. Use one of the supported buffered shaders listed above.

A pair shares one upload, one set of LoD budgets and one depth order based on the main camera. Both eye frusta contribute to selection. Each texture camera draws the shared list with its own projection. The main and overlay cameras receive no direct splat draw. The two eye textures, their anti-aliasing and the final compositing pass still cost GPU time. Inspect close transparent surfaces for sorting artifacts. This path is experimental and needs validation on your target headset.

#### Optional binary loading

With the original CSV assigned, click **Bake Quest Binary** in the Inspector outside Play Mode. This assigns a new `.bytes` snapshot and rebuilds any assigned Quest LoD. It stores the five arrays of parsed float32 attributes directly (52 bytes per splat plus a 48-byte header). Loading skips CSV decoding and parsing. This affects startup and leaves the GPU format independent.

Keep the original CSV and its Unity metadata in the project for physics conversion and **Rebuild Quest Binary**. After editing the CSV, rebuild the snapshot explicitly. Each bake preserves earlier files. Undo restores the previous assignment. To return to text input, assign the CSV and rebake any LoD. Check other references and `Resources` folders if both files are included in a player build.

**Binary Preparation (ms)** defaults to zero for synchronous setup. A positive value spreads packing and buffer uploads over multiple frames while the rest of the scene runs. Try 3 ms per renderer and compare the longest frame with the time to the first visible splats. With baked LoD, a background job builds cell bounds from the uploaded centers and radii. Without LoD, bounds are prepared in small batches on the main thread. CSV loading and Edit Mode previews are unchanged.

This is a soft main-thread budget. Source validation, memory allocation, a single batch or a driver call can exceed it. The entire dataset must still fit in memory. Budgets add up when several renderers start together. Returning the setting to zero finishes any remaining upload synchronously on the next update. An already running bounds job finishes in the background.

While `QuestInitializing` is true the renderer stays hidden, including in portal cameras. `QuestRendererActive` turns true when the complete dataset is ready for selection. Wait for `QuestSubmittedCount > 0` in a visible view before starting a short reveal effect. The effect clock keeps advancing during preparation. Disabling the component or changing the source discards partial work. Call `LoadFromCSV()` to explicitly restart after modifying a source or hierarchy in place.

In Play Mode the Quest path packs GPU records directly from the snapshot. It also reads the LoD proxy records in place. The five managed input arrays are allocated only if the legacy mesh path needs them. For one million original splats this avoids a 52 MB copy of input attributes. The snapshot itself remains resident. Use the `SplatXR.Quest.PackAndUpload` profiler marker to inspect initialization.

#### Spatial detail and memory options

1. Select the Base Renderer with **Quest Renderer** enabled. Click **Bake Quest LoD** outside Play Mode. This creates a separate Unity asset beside the assigned CSV or binary snapshot, or in `Assets` for a package source. Keep the source assigned. Rebake after changing its contents. A mismatched asset falls back to original splats unless **Quest Require Buffered** is enabled. In that case the object stays hidden until you assign a valid asset, reload the fixed source or change the policy.
2. Start with **Splat Budget** at 300,000 and **Pixel Budget (MP)** at 0. Tune the budgets in Play Mode. Each setting applies per renderer. Zero disables that limit. Clear **Quest LoD** for the original unbudgeted order. The existing distance-based LoD Renderer remains separate.
3. Optionally enable **Packed GPU Data** before entering Play Mode. This halves the attribute stride from 64 to 32 bytes. Positions retain float32 precision. Colors and opacity use half precision. A scaled triangular factor represents the covariance. Compare image quality and GPU time on the target device because decoding costs additional vertex operations.

The bake groups nearby centers into cells, each with original splats and three coarser levels. Each group of 4, 16 or 64 originals contributes one representative. Coarse levels can lose isolated details, and transitions can be visible. The runtime starts with one coarse level per visible cell, then refines according to projected spacing in the more demanding eye. It sorts all chosen splats together. The count target reserves entire cells before individual rejection, so the submitted count can be lower. When even minimum coverage exceeds a target, the Inspector warns and the renderer retains coverage.

When preparing a Quest scene or baking a Quest LoD asset, the editor first fits one proxy per group of 4, 16 or 64 originals. It then tests whether nearby groups would represent colors and geometry more faithfully by exchanging some of their members. Each comparison stays within four neighboring groups at one level in one cell. The editor keeps the proxy count, original order and file layout unchanged. This costs extra preparation time. Existing assets continue to work and need a new bake to benefit.

**Prioritize Local Detail** is optional and off by default. Bake Quest LoD again to use it with older scenes. For each of the three refinement steps the baker estimates color variation in the original spatial bins before this refinement. It uses projected area relative to cell size and average opacity to adjust the priority. Each cell needs 12 additional bytes. No additional per-splat colors are stored for selection. Older assets and missing or invalid priority data use the original selection.

You can toggle this option during Play Mode. It changes which cells receive detail within the existing count and pixel targets. It can favor transparent layers, so check both eyes and look for visible changes during motion, especially with a low pixel limit.

**Peripheral Priority** controls where a limited budget buys more detail in perspective views. The default of 1 keeps the usual distribution. Try 0.3, then compare the edges while looking sideways. At 0.1 the tradeoff is stronger. Priority falls smoothly between roughly 15 and 35 degrees from the center of each eye image. A cell can qualify for higher detail in either eye. This changes refinement only. It preserves coarse coverage and the pixel cost estimate for each level. It uses no eye tracking and is independent of hardware foveated rendering. Changes take effect on the next selection update. A tighter center can cost more GPU time if those splats overlap heavily.

**Pixel Budget (MP)** estimates overlapping quad megapixels summed across the eyes. It uses covariance, cell extent, projection and viewport clipping. When a cell crosses the near plane, the estimate counts the fraction of its bounding sphere in front of that plane for each eye. Unevenly distributed centers and large splats can still cause overestimates or underestimates. If you have tuned a nonzero pixel budget, check it again after upgrading. The same limit can now allow more detail. With the pixel budget disabled this estimate only affects diagnostics. A very low budget can noticeably degrade the image. Monitor on-device GPU time when tuning it.

With baked LoD, the CPU sort arrays grow to fit the selected cells before individual splat culling. The two GPU order buffers grow independently on upload. Capacity rounds up to a power of two, capped at the original count. Even the coarsest visible cells can exceed the requested budget. Lowering a budget keeps the previous capacity for reuse until the renderer reloads. Changing budgets can cause allocations, so include both warm-up and budget transitions in tests.

For example, when both buffers hold 524,288 entries, the two GPU index lists use 4.19 MB combined and the three CPU sorting arrays use 5.24 MB combined. The GPU still stores all attributes and the CPU keeps all centers and radii. Without a hierarchy the order arrays retain full capacity.

The buffered renderer uses up to 128 consecutive quads per mesh instance. Both eyes use the same sorted IDs. Slots beyond the last submitted ID are skipped before reading the order buffer. The SplatXR counter and budget still count individual splats. A graphics debugger counts the smaller number of mesh instances.

The renderer checks [Unity's per-buffer byte limit](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/SystemInfo-maxGraphicsBufferSize.html) against all records, including baked proxies. If they exceed one buffer, it automatically uses two or three data buffers and keeps one global draw order. This preserves back-to-front blending across buffers, including during Radial Reveal. The multi-buffer shader needs four vertex-stage storage inputs. Smaller scenes keep the single data buffer and require two inputs including the order.

For example, a 128 MiB limit allows 4,194,304 packed records or 2,097,152 full-precision records per buffer. A scene with 3,224,604 originals and 1,058,074 proxies needs two packed buffers or three full-precision buffers. Splitting storage keeps all data resident. Reducing the visible budget only changes selection and order capacity. If the source exceeds three buffers or device memory, enable **Packed GPU Data** or reduce the source before reloading. Check the fallback policy above before using large assets.

| GPU buffers for one million originals with full order capacity | Full precision | Packed |
|---|---:|---:|
| Original data only | 72 MB | 40 MB |
| With all three proxy levels | ~93 MB | ~50.5 MB |

These are decimal MB for the buffers alone. CPU arrays, the source asset, baked LoD, import scratch space and driver memory are additional. The entire dataset still loads at startup. The CSV parser scans spans without allocating per-field strings. The legacy PLY importer accepts unpacked little-endian float32 vertices. It treats `opacity` as a logit, and prefers `opacity_linear` when present. Linear alpha is clamped to [0, 1], which can change the appearance of merged splats. The separate Prepare Quest Scenes workflow accepts both ordinary and PlayCanvas compressed PLY files.

#### Validation

Add `"testables": ["com.psilab.splatxr"]` to the host project's `Packages/manifest.json` alongside `dependencies`, or extend its existing testables list. Run the package EditMode and PlayMode tests in Unity Test Runner. The PlayMode pixel test needs a graphics device.

For a headset comparison, keep the same asset, camera path, refresh rate and eye resolution. Compare the default path with the experimental path at 200k, 300k and 400k submitted splats. Capture app CPU/GPU frame times, dropped frames, order age during movement, memory and thermal behavior. Profiler markers are `SplatXR.Quest.SelectAndSort`, `SplatXR.Quest.UploadOrder` and `SplatXR.Quest.Submit`. Check edges in both eyes during quick turns. Sustained performance above 200k on Quest 3 still needs on-device validation.

# Building Blocks

| Block | What it does | Docs |
| ----- | ------------ | ---- |
| **Splat Renderer** | On-device rendering of Gaussian splats from `.ply` files. **Base Renderer** for a single splat, **LoD Renderer** for distance-based detail levels in larger scenes. | [Renderer](https://splatxr.github.io/docs/building-blocks/renderer.html) |
| **Splat Physics** | Generates collision meshes from splats for rigid body dynamics and shadow casting. **Object** mode for detailed objects, **Space** mode for rooms and environments. | [Physics](https://splatxr.github.io/docs/building-blocks/physics.html) |
| **Splat Effects** | Shader-based effects (Disintegrate, Radial Reveal, Digital Rain), plus a template for writing your own custom effect shaders. | [Effects](https://splatxr.github.io/docs/building-blocks/effects.html) |
| **Splat Blending** | Portal windows that show a splat space blended with passthrough reality, with adjustable edge softness. | [Blending](https://splatxr.github.io/docs/building-blocks/blending.html) |


# Repository Structure

- [`SplatXRToolkit/`](SplatXRToolkit): the Unity package. Install it through the Package Manager using its `package.json`. See its [README](SplatXRToolkit/README.md) for a short overview, and the [documentation](https://splatxr.github.io/docs/index.html) for the full reference of each building block.
- [`Meshing/`](Meshing): the Python source for the splat-to-mesh meshing tool used by the Splat Physics block. These scripts are what the bundled meshing tool (`splatxr_meshing.exe` / `splatxr_meshing_mac`) is packaged from as a standalone executable.

# Learn More

| Section | Description |
| ------- | ----------- |
| [Project Page](https://splatxr.github.io) | Overview, videos, and paper |
| [Documentation](https://splatxr.github.io/docs/index.html) | Guides for every building block |
| **Getting Started** | |
| [Installation](https://splatxr.github.io/docs/installation.html) | Install the package and meshing tool |
| [Quickstart](https://splatxr.github.io/docs/quickstart.html) | Import your first Gaussian splat in a few minutes |
| [FAQ / Known Issues](https://splatxr.github.io/docs/faq.html) | Splat count limits, editor performance, and more |
| **Paper** | |
| [Paper](https://arxiv.org/abs/2610.26338) | *SplatXR*, UIST 2026 |

# Contributing

We welcome contributions from the community! Technical support and maintenance from the original authors will be limited, so we encourage you to:

- Contribute features, fixes, or support for new XR platforms via pull requests.
- Improve or add to the documentation.
- Answer questions and help triage issues.

Please open an issue or pull request on [GitHub](https://github.com/splatxr/SplatXR).

# Citation

If you use SplatXR in your research, please consider citing our [paper](https://arxiv.org/abs/2610.26338):

```bibtex
@inproceedings{vachha2026splatxr,
author = {Vachha, Cyrus and Kari, Mohamed and Abtahi, Parastoo},
title = {SplatXR: A Toolkit for Multi-Layered Extended Reality via On-Headset 3D Gaussian Splatting},
year = {2026},
publisher = {Association for Computing Machinery},
url = {https://doi.org/10.1145/3830398.3830681},
doi = {10.1145/3830398.3830681},
booktitle = {Proceedings of the 39th Annual ACM Symposium on User Interface Software and Technology},
series = {UIST '26}
}
```

# Authors and Acknowledgements

SplatXR is developed by [Cyrus Vachha](https://cvachha.github.io/research-profile.html), [Mohamed Kari](https://mkari.de/), and [Parastoo Abtahi](https://parastooabtahi.com/) at Princeton University. Corresponding author: Cyrus Vachha (cvachha[at]princeton.edu).

We thank [Szymon Rusinkiewicz](https://www.cs.princeton.edu/~smr/) for advice and assistance with the object meshing algorithm, Simon Bethke for providing the [botanical garden dataset](https://www.kaggle.com/datasets/simonbethke/botanical-garden-america), and members of the PSI Lab for their advice. This research was supported by the Princeton NextG Innovation Grant.

The splat rendering shaders are adapted from [GaussianSplats3D](https://github.com/mkkellogg/GaussianSplats3D) by Mark Kellogg (MIT License). See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

# License

SplatXR is released under the [MIT License](LICENSE).
