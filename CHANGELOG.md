# Changelog

All notable changes to this package are documented in this file.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and the package uses [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- **Profiler › Impostors** module and Render-category counters for what impostor renderers draw for Game cameras and
  their shadow passes: *Mesh LOD Triangles*, *Mesh LOD Vertices*, *Impostor LOD Triangles*, *Impostor LOD Vertices*,
  *Mesh LOD Instances* and *High*, *Medium* and *Low LOD Impostor Instances*. The Statistics window can't count
  indirect draws, whose instance counts stay on the GPU; culling knows them, so the counters are exact for the
  submitted geometry, once per shadow split. Scene view, preview and picking views are left out. Development Players can read them with
  `ProfilerRecorder`. The package now lists `com.unity.profiling.core` as a dependency.
- **Impostor › Impostor tiers.** A bar like a `LODGroup`'s splits the impostor's range into High, Medium and Low (quad)
  tiers at **Medium below** and **Low (quad) below** (5% and 1.2% of screen height by default). Each tier draws its
  own strip rows (up to 8, 4 and 1) with its own material: High keeps parallax and three blended views; Medium drops
  parallax and fades from three views to the heaviest one toward the Low transition; Low reads only the heaviest view
  and sun frame with its plane hit interpolated from the vertex stage. The Medium and Low materials are Material
  Variants of the impostor material, embedded in the prefab, that only override the tier, so every material setting
  carries over while the tier's keyword (`_IMPOSTOR_TIER_MEDIUM`, `_IMPOSTOR_TIER_LOW`) compiles the unused work out
  and the shader needs fewer registers. Changing a transition rebakes only the strip rows; **Tools > Impostors >
  Update Impostor Tiers** updates outdated prefabs, and builds warn about them. Benchmarks at base clocks, depth /
  impostor shading, frame: pit bottom 10.53 / 6.00 -> 8.5 / 4.95 ms, 20.65 -> 17.2 ms; pit 800 m 7.11 / 8.17 ->
  4.85 / 6.51 ms, 17.5 -> 13.5 ms; valley top-down (850k trees, far thinning off) 5.56 / 7.80 -> 5.06 / 5.7-6.6 ms,
  16.95 -> 14.3-15.2 ms. Valley shading alternates between two states from frame to frame with an identical image.
  Mean image difference 0.3-0.75 levels, from edges and parallax in the Medium range.

- **Impostor material › Optimizations › Receive shadows**, on by default. Off compiles forward shading without the
  main light's and additional lights' realtime shadow lookups, for impostors beyond the shadow distance; the baked
  self-shadow volume still shades them. **Impostor › Cast shadows**, on by default, decides per prefab whether its
  impostors render into shadow maps; they still cast only when every LOD renderer does. Pit benchmark at base clocks
  with both off, impostor shading: 7.5 -> 7.0 ms at the bottom and 10.9 -> 9.9 ms at 800 m. Screenshots of both views
  match, as no shadow map reaches the impostors there; casting showed no measurable GPU cost.
- **Owner IDs.** The impostor depth pass also writes which tree won each
  pixel (a visibility buffer, after Burns and Hunt 2013), and impostors then shade in the feature's own pass
  after URP's opaque pass. That pass tests Less Equal against the final depth and exports no depth, so the hardware
  rejects every proxy behind the visible surface before shading; the owner IDs keep only the pixels each tree won.
  Under URP's primed Equal test every proxy fragment ran the shader, and every tree whose strip covered a pixel
  reconstructed it fully before failing the depth match. Pit benchmark at base clocks, impostor shading: 16.9 -> 8.6 ms
  at the bottom and 19.0 -> 11.0 ms at 800 m; the depth pass is unchanged. Where two trees' surfaces tie within the
  depth tolerance (about 0.1% of pixels), the pixel now always shows the depth pass's winner. This is the only
  shading path of Game and Scene View cameras, with or without depth priming, camera MSAA or impostor
  normals. Where URP doesn't prime depth, a full-screen pass first brings impostor depth into the camera's depth
  attachment. Crossfading impostors stay in URP's opaque pass, as do impostors in XR, with
  deferred rendering, and on devices that can't render to 32-bit integers.
- **Impostors Renderer Feature › Impostor Normals Mode**, *Disabled* by default. Disabled impostors write depth only:
  effects that need normals, such as SSAO, are not visible at the distances impostors are usually used at. *Auto*
  draws impostor normals whenever URP's prepass writes the normals texture. Where URP's own prepass draws impostors,
  Disabled writes a normal facing the viewer instead of reading baked normals. GPU frame time in the valley benchmark
  fell by about 5% (pit 20.6 to 19.4 ms), with an unchanged image.
- **Strip proxies** are the only impostor proxy. Each impostor draws a camera-facing card cut into rows that follow
  the outline it can draw from the current view: up to 8 near, 4 in the middle distance and 1 far. The bake picks
  each level's row count per prototype for the fewest shaded lanes, counting the geometry of every row, and the level's
  mesh has exactly that many rows (the pines use 3–4, 2–3 and 1). Every impostor bake bakes the rows, and a
  definition without them is invalid, like one without its textures. Camera GPU time in the pit and valley
  benchmarks fell by 10-28% against hulls. The strip meshes are shared by every prototype and renderer.
- **Impostor Definition › Far thinning min/max distance and remaining.** Game cameras leave out instances between the
  two distances, each at its own stable random distance, so the share kept falls from all to *remaining* at the max.
  The vertex shader drops single instances; with *remaining* at 0, culling drops whole chunks past the max. Thinned
  trees pop rather than fade, and shadows keep every tree. **Impostors Renderer Feature › Far Thinning** turns it off
  globally.
- **Impostors Renderer Feature › Occluded Depth Rejection**, on by default. When URP's prepass renders straight into
  the camera depth texture, impostor depth and normals are drawn by the feature right after it, and quads hidden
  behind opaque geometry are skipped before reconstruction. Impostors write per-pixel depth, and HLSLcc drops
  `SV_DepthLessEqual` on Vulkan, so hardware early-Z never rejected hidden impostor fragments there.
- **Impostors Renderer Feature › Spatial Cell Size** replaces the fixed 128 m chunk cells. Changing it regroups
  every instance at runtime, including entities baked with another size.
- **Impostors Renderer Feature › Hull Detail** picks the plane set of the hull proxies: Low (about 44 triangles),
  Medium (84, default) or High (300). Medium measured fastest; High's extra triangles cost more than the few percent
  of pixels they save.
- **Impostors Renderer Feature › Reduced Hull Below** and **Quad Below**: impostors shorter than these fractions
  of the screen height (defaults 0.06 and 0.02) draw with a hull one detail step lower, then as a single quad that the
  vertex shader turns towards the camera or light. On the million-tree Valley benchmark this cut impostor GPU time
  from 161 ms to 41 ms, because 1-2 pixel trees drawn as 84-triangle hulls were bound by triangle setup.
- **Impostors Renderer Feature › Buffer MSAA** replaces the MSAA toggle with Off, 2×, 4× (default) and 8×, clamped to
  what the device supports. Assets saved with the toggle off migrate to Off.
- Experimental **Occlusion Culling**: culls instances hidden behind a coarse farthest-depth map of the Game camera,
  read back asynchronously. Off by default; trees revealed by fast camera motion can appear one to three frames late.

### Changed

- The impostor material's **Distance optimization** section (*Full detail above*, *Lowest detail below*, *Single view
  at lowest detail*) is gone: the Impostor component's tiers replace it, and detail is measured as screen height like
  LOD selection instead of pixels. Strip levels with equal row counts are no longer merged, since each tier draws with
  its own material. Strips baked before this version are outdated and need **Update Impostor Tiers**.
- Impostor views read their atlas mapping from a per-prototype frame table (three rows per frame, written by the
  instance state compute) instead of fetching the frame rectangle and rebuilding the frame's octahedral direction and
  basis at every pixel. The per-pixel atlas size query is gone: the coverage mip clamp never depended on the atlas
  width. With **Single view at lowest detail**, the vertex stage also hands those trees their plane hit as one
  perspective-interpolated float4 (u*W, v*W, W, D, all affine in the proxy position, so exact), and their pixels skip
  the frame lookup and ray-plane setup. Benchmarks at base clocks, depth / impostor shading: valley top-down (850k
  trees, far thinning off) 6.17 / 9.54 -> 5.56 / 7.82 ms, frame 19.2 -> 17.0 ms; pit bottom 12.32 / 6.70 -> 10.53 /
  6.00 ms; pit 800 m 8.98 / 9.44 -> 7.13 / 8.17 ms. Images match within rounding (0.4% of pixels at 800 m, 98% of them
  within 2 levels).
- **Impostor material › Single view at lowest detail** now also keeps only the self-shadow volume's heaviest sun
  frame, so trees at the lowest detail sample the volume once instead of blending three frames. The instance state
  compute now applies the view weights' detail focus and this pick once per instance, so impostor passes no longer
  redo them at every pixel. The shadow caster still blends every light view at full detail. Benchmarks at base clocks, depth / impostor
  shading: valley top-down (850k trees, far thinning off) 6.20 / 9.77 -> 6.16 / 9.54 ms; pit bottom
  12.52 / 6.94 -> 12.32 / 6.70 ms; pit 800 m 9.10 / 9.84 -> 8.98 / 9.44 ms. Self-shadowing of small trees no longer
  blends between sun directions; average image brightness is unchanged.
- In the Owner Ids shading pass, lanes of pixels another tree won only supply the derivatives their neighbours need and
  skip every texture read. Pit benchmark at base clocks, impostor shading: 6.96 -> 6.94 ms at the bottom and
  9.90 -> 9.83 ms at 800 m, with an unchanged image.
- Impostor forward shading builds the screen-space ambient occlusion factor once for subsurface transmission and URP's
  lighting, like the main light's shadow. No measurable change in the pit benchmark.
- Impostor forward shading reads the main light's shadow once for both subsurface transmission and URP's lighting,
  skips self-shadow frames without weight, issues instance-state loads before the early tests and queries the atlas
  size once per pixel. Pit opaque pass with owner IDs in URP's pass: 13.4 -> 12.7 ms at the bottom, 16.8 -> 15.0 ms at
  800 m; image identical.
- Camera views order their chunks nearest first with parallel distance keys and a radix sort instead of a
  single-threaded comparison sort. The order is the same, which the depth pass needs: Unity does not sort opaque draws
  by distance, and unsorted chunks cost 0.3-1.1 ms of GPU time. With 11,653 chunks for 1M trees, the sort fell from
  2.6 to 0.4-0.5 ms, and the main thread's wait for culling from 2.2-2.9 to 0.1-0.9 ms. Frame interval in the valley
  benchmark: looking at the sky 10.8 to 9.5 ms, close view 12.1 to 11.1 ms, rim 11.7 to 10.9 ms.
- Camera views emit one draw range again, since nothing filters them by depth bucket anymore.
- **Impostor material › Single view at lowest detail**, off by default. Trees below *Lowest detail below (px)* read
  only their heaviest view, which skips the other two views' fetches: 0.26-0.39 ms less camera time in the pit,
  close and rim valley views at render scale 0.6. They switch views instead of blending as the camera moves. The
  setting survives rebakes.
- Impostor fragments skip the frame rectangle and ray setup of views without weight, which single view and the frame
  focus leave at low detail. In the depth-normals pass, trees at the lowest detail write a normal facing the viewer
  instead of reading baked normals. GPU frame time fell by 9% in the pit, 5% close and 3% at the rim of the valley
  benchmark, with an unchanged image.
- **Occluded Depth Rejection** also skips quads hidden behind impostors drawn earlier in the same pass. The feature's
  depth pass keeps its opaque depth copy as an `R32_UInt` read-write image (`_IMPOSTOR_DEPTH_IMAGE`). Every impostor
  fragment that survives the alpha clip writes its depth to it with an atomic, and later quads test against it before
  they reconstruct. The image is unchanged. Pit view at render scale 0.6: impostor depth 14.6 to 12.8 ms, camera
  -1.9 ms. Close and rim views are unchanged to +0.2 ms. XR keeps the plain copy.
- Re-baking strips alone rewrites the definition's strip texture in place, so the bake's artifact list keeps
  pointing at it.
- Hull proxies are removed, with **Impostors Renderer Feature › Hull Detail**, **Reduced Hull Below**, **Quad Below**
  and **Strip Proxies**, `ImpostorHullDetail`, the `_IMPOSTOR_VERTEX_VIEW` keyword and the fragment 14-DOP ray clip.
  `ImpostorDefinition.Proxy` (the 14-DOP mesh) is replaced by `DiagonalMin` and `DiagonalMax`, which with `Bounds` hold
  the volume the strip bake clips rays to. Definition version 4: older definitions must be rebaked.
- **Impostors Renderer Feature › Visibility Keys** is removed. The per-tree keys let the offscreen shade skip trees
  hidden behind hull proxies, which lay far in front of the surface. Strips are tight enough that few such fragments
  remain, and the keys cost more than they saved: 1.0 ms on the Valley close view and 1.4 ms in the pit view.

- Main light shadow casters are assigned only to the cascades they can shadow, using the light-space culling spheres
  like Unity's own shadow culling (Entities Graphics' receiver sphere culler). Plane tests alone put every caster into
  every cascade. Impostors crossfading with a mesh LOD also cast from a single representation instead of both. On the
  Valley benchmark's close view the main light shadow pass fell from 13.1 to 7.3 ms.
- Impostor camera, depth and shadow passes compile with DXC on Vulkan, which keeps their conservative depth output
  (`SV_DepthLessEqual` as SPIR-V `DepthLess`); HLSLcc dropped it, so the GPU shaded every hidden impostor fragment
  before testing its depth. Impostor depth and shading passes also keep their nearest-first draw order instead of
  URP's material sorting. On the Valley benchmark's close view the camera's GPU time fell from 66 to 54 ms, with the
  impostor depth pass from 18 to 11.4 ms; shadow-heavy views gain about 14%. To compile with DXC, fragment stages take
  their DOTS instance from the vertex stage and derive inverse transforms from the object-to-world matrix, since
  impostors only have uniform scale.

- Impostor view selection moved out of the vertex shader. A compute pass writes each visible impostor's view frames,
  grid position, detail and self-shadow frames once per camera, and once for the main light's shadow caster, before
  the camera's shadows render. Reduced hulls and quads read it per pixel and output only a position, instead of
  rebuilding it at every proxy vertex and interpolating ten attribute slots; full hulls, which cover many pixels each,
  read it per vertex. On the million-tree Valley benchmark the camera's GPU time fell by about half in the far view
  (35 to 17 ms) and the fully occluded view (12.5 to 6.3 ms), and by 5 to 15% in close views. State costs 64 bytes per
  instance slot. Cameras without the renderer feature, punctual light shadows, picking and bake captures keep the
  per-vertex path, and the image is unchanged.

- Impostors leave URP's depth and depth-normals prepasses for cameras whose impostor depth the renderer feature draws
  itself. They used to be transformed there only to be discarded, which cost as much as the impostor depth pass.
- Hull proxies are indexed for the vertex cache, which halves their vertex shader invocations.

- Impostors are drawn as a convex hull fitted to all of the prototype's mesh LOD vertices, with planes concentrated
  near the horizon, instead of a camera-facing bounding rectangle. On conifers it covers 55% of the rectangle's
  pixels, which cuts impostor depth, shadow and shading overdraw. When no mesh LOD can be read, the baked 14-DOP is
  drawn instead.
- `ImpostorProxy.BuildCameraQuad`, `CAMERA_QUAD_VERTEX_COUNT` and `CAMERA_QUAD_TRIANGLE_COUNT` are removed, and
  `ConfigureCameraProxy` is renamed `ConfigureProxyVolume`. `ImpostorProxy.BuildPrototypeHull` builds a prototype's
  drawn proxy. Benchmark reports carry `HullProxy` in place of `CameraFacingProxy`.

- Camera depth buckets span half an octave of distance instead of a full octave, and each bucket is its own draw range.

### Removed

- **Impostors Renderer Feature › Render Scale**, **Sharpness** and **Buffer Msaa**, with the offscreen buffer, its
  composite, the silhouette pass after the skybox and the stencil mask. Since owner IDs each pixel shades one tree, so
  a smaller buffer saved too little to be worth its quality, above all in forests of trees a few pixels
  wide. Impostors always shade at the camera's resolution; URP's own render scale still applies to the whole camera.
- **Impostors Renderer Feature › Owner Ids**, **Occluded Depth Rejection** and **Primed Stencil Bit**. Owner IDs are
  always used. Cameras without a depth prepass now get one. Camera MSAA no longer smooths impostor silhouettes, except those
  of trees crossfading with a mesh LOD.
- **Impostor Bake Settings › Optimization Flags › Compact Depth**. Every bake now stores depth at half resolution in a
  BC4 array, a sixteenth of the full-resolution R16 array's memory. Settings that had the flag cleared drop it on load
  and bake compact depth from then on; existing bakes keep their depth array until they are rebaked.
- **Impostor Bake Settings › Optimization Flags › Disable Impostor Additional Lights**. Forward+ clusters already keep
  lights away from impostors they don't reach, and the renderer feature still drops the light loop for cameras without
  additional lights. Settings that had the flag drop it on load, and materials baked with it light normally again.

### Fixed

- Cameras whose renderer has no active Impostors Renderer Feature could lose their impostors after a camera that has one
  rendered. Every camera now starts with impostors in URP's own passes.
- Depth refinement rebuilt the depth array at full resolution in R16, even for a bake with compact depth. It now
  writes the same half-resolution BC4 chain as a bake.
- The Editor no longer hangs on Vulkan when it loses and regains focus or zooms the Scene view over a large forest.
  Culling passes locked recycled upload buffers in the middle of rendering, judged free by GPU fences, and Vulkan
  waited there for a frame the blocked main thread could not finish. Upload buffers now follow Entities Graphics'
  lifetime: `ImpostorUploadFrameSystem` locks them once per frame, at the end of the presentation group, and a buffer
  is locked again only `NumFramesInFlight` + 1 frames after its upload. Culling passes take chunks from a pool shared
  by all views of a renderer; a pass that needs more than the frame locked gets a new buffer, which nothing can be
  pending on. Main-thread upload time fell slightly (0.83 instead of 0.92 ms in the pit), and the pools hold 2-8 MiB.
- Distant forests no longer render as a sky-coloured checkerboard. Hardware alpha-to-coverage dithers on single-sample
  targets and gives overlapping trees the same samples, so impostors looked see-through. Depth passes now clip,
  and the colour passes write their own per-instance decorrelated `SV_Coverage` mask instead of `AlphaToMask On`.
- Forests of trees one or two pixels tall kept only about half their canopy and looked see-through in every pass,
  shadows included. Their alpha came from the 2×2 and 1×1 mips, which cannot hold a partial silhouette at a 0.5 cutoff;
  coverage, and the depth it is tested with, now read no coarser mip than one where a frame spans 16 texels. On the
  Valley benchmark seen from 6 km the native-resolution forest went from 54% to 16% sky, against 17.5% up close.
- Players drew every impostor with the High hull, and grouped instances with the default spatial cell size, whatever
  the renderer feature said. The ECS system creates renderers before URP creates the feature, so renderers now read
  the active pipeline's feature settings themselves, and changing **Hull Detail** rebuilds live renderers.

- The impostor shader no longer keeps per-view state in local arrays. They compiled to indexable temps, which
  Vulkan drivers placed in scratch memory, making every impostor fragment roughly 15 times more expensive in all passes.
- Forward impostor shading skips quads behind the prepass depth and discards reconstructed
  surfaces that lie behind it before lighting, so overlapping impostors no longer pay for PBR, self-shadowing and
  the additional-light loop of every hidden layer.

- **Mesh LOD Generator** no longer copies the source model root's position into the generated LODs.
  A model exported away from its origin, such as an FBX whose object sat off-centre in Blender, placed its LODs
  and impostor far from the prefab pivot, so painted or spawned instances appeared far from where they were placed.
  Existing generated prefabs show as outdated; regenerate them, then rebake the impostor.

## [0.1.0-exp.1] - 2026-11-20

First experimental release.
APIs, serialized data and bake formats may change in later releases.

### Added

- Prefab impostor baking from the **Impostor** inspector or **Tools > Impostors > Baker**.
  Bakes embed the definition, texture arrays, proxy, materials and an optional self-shadow volume
  into the source prefab.
  Capture uses a node-enabled Universal Lit graph with a local static `_ImpostorCaptureEnabled` keyword.
  Mesh LOD materials keep their original shaders.
- **Mesh LOD Generator**, which builds a prefab's mesh LODs and `LODGroup` from one model
  with Unity's Mesh LOD simplifier. Set the LOD count and the reduction per LOD, with optional per-LOD overrides.
  **Create > Impostors > Impostor Prefab from Model** sets up a new prefab from a model in one step.
- Capture-ready `Impostors/ImpostorLit` and `Impostors/ImpostorFoliage` Shader Graphs.
  ImpostorFoliage adds two-sided normals, alpha clipping, wind and sun transmission.
- ECS-owned BatchRendererGroup rendering through `ImpostorRenderingSystem`, without Entities Graphics.
  `Impostor` prefabs bake natively from a SubScene or `GetEntity()`.
  They spawn at runtime through `CreatePrefab` and batched `Instantiate`.
- Indirect camera and shadow draws, nearest-first view order, and screen-size based detail reduction.
- Forward+ lighting with a realtime-to-baked sunlight handoff, realtime receiver bias,
  and optional subsurface scattering (`_IMPOSTOR_SUBSURFACE`).
- **Impostors Renderer Feature** for prototype self-shadow lighting.
- **Entity Painter** (**Tools > Entity Painter**), which paints any baked prefab as entities
  into a `PaintedEntities` component inside an open SubScene.
  It uses separate `EntityPainter*` assemblies that do not depend on Impostors.
- **Benchmark** sample with two primitive props, a 100-placement scene, a Forward+ URP pipeline,
  and scaling, measurement and build tools.
  Import it from the Package Manager **Samples** tab.

[0.1.0-exp.1]: https://github.com/Fire-Aalt/com.firealt.impostors/tree/main
