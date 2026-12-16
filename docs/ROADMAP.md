# Roadmap

Current release: [v0.1.5](https://github.com/KillerPixelCrew/VulkanStory/releases/tag/v0.1.5) (Windows x64, Vintage Story 1.22.7).

## Done

- Vulkan renderer, SDL3 window and input
- TAA, render scale, SSAO / GTAO
- Upscaling: DLSS, FSR 3.1, FSR 4 (INT8 path on NVIDIA and Intel), XeSS
- OpenXR follows the Image upscaler and quality settings with independent per-eye histories, full-resolution UI and native fallback for both eyes.
- **VR Menu Pointer:** Stronger smoothing steadies fine aim in menus and dialogs. Larger movements get less smoothing, and button presses are not delayed.
- Stable geometry boundaries against sky and clouds with TAA and upscaling
- Frame generation: DLSS-G (up to 6×), FSR 3 FG, XeSS-FG
- Low latency: Reflex / PC Latency, Anti-Lag, XeLL
- ReScaleFrame integration: shared SR, frame-generation and latency owners with live provider switching. VulkanStory supplies scene/camera/motion/HUD inputs and Vulkan resource operations; the pinned native and managed dependencies ship with the runtime.
- Options menu integration, with clipped scrolling, upscaler/quality and frame-generation/multiplier dropdowns that grey out unavailable choices, and live DLSS model preset selection (Default, J, K, L, M)
- Controllers (remapping, radial menu, glyphs, analog movement + server companion), touch
- Screenshot, timelapse and AVI capture
- Render-pass extension points for other mods
- Core mod API resilience: selected shader stages/includes, compiled motion-output checks, camera/depth SDK motion, shader-certified animated pose/model history, rigid entity and inventory-slot transforms with stable identities, managed dependency filenames, repeated priority hotkey registration, metadata-only outfit discovery, owner-scoped legacy Harmony cleanup, and map renderer recreation on shader reload.
- Windows install, update and removal
- Exact-hash support for Serpih's 1.22.7 Windows game-library variant, retaining required file identities and startup compatibility checks.
- **REN-11: AMD startup compatibility:** process-only relaxed continuation validation prevents the Windows CET rejection of legacy AMD context restores; hardware shadow stacks and official game files are preserved.
- Automatic Windows crash reports from the early loader: managed exceptions, native fast-fail parameters, thread stacks and bundled logs/settings.
- Loading screen stays up until the first world frame is complete
- **VR map relief:** World-anchored terrain sampling and mesh reduce wobble while dragging. Older color-only map tiles stay flat until their elevation is captured by revisiting the terrain in OpenXR.
- Shaders ship as one container, `shaders-vk.pak`
- **PERF-01: Smoothness ports** (ideas from Optimum, rebuilt as optional Harmony patches; each has a switch on the Performance settings page, all on by default)
  - Culling: skip foliage in the far shadow cascade, entity shadow distance cull, the occlusion culler's rays precomputed into one shared ray tree, particle and dropped-item distance gates
  - Chunk streaming: skip unchanged upload-queue sorting, tessellator mesh-part pool, parallel raw chunk reads in singleplayer
  - Entities: allocation-free animation checks, falling-block mesh fix, villager/trader outfit shape cache with outfit textures pre-inserted gradually after world load
  - Worldgen (singleplayer): the game's own CPU generation and per-pass workers, made safe with column footprint leases, a shared Vegetation/sunlight lock, per-generator locks and atomic entity ids, with a fallback to the chunk thread alone when other mods touch worldgen or a worker fails
- **PERF-03: Depth-based occlusion culling** (two switches on the Performance settings page, on by default)
  - Terrain chunk parts and entities hidden behind opaque terrain are left out of the main camera's draws. GPU depth reduction and frame-slot readback supply a CPU max-depth pyramid from a recent opaque terrain pass, with separate histories for each stereo eye.
  - Test boxes grow by the camera's movement since that depth was captured; boxes outside the captured view or crossing its near plane are always drawn; players are never culled
  - Shadow passes keep their own culling
- **PERF-04: Additional Optimum ports** (runtime controls on the Performance settings page)
  - Inventory render-info reuse, wind sample caching without slowing smoothing, dynamic-light scans and nearest selection, animated-block LOD without freezing distant machines, entity retessellation budgeting, BFS visibility, pathfinding node pooling with independent returned paths, entity light batching and SIMD frustum tests with full coefficient refresh and original precision.
  - Outfit animator caching with separate mutable poses per entity, parallel Terrain columns with independent workspaces and a reusable worldgen worker pool, dedicated chisel LOD pools with live distance control, bounded Vulkan world-map pages with a compressed disk cache, and physics collection reuse with reader leases and activation capacity batching without delaying simulation.
- **PERF-05: Performance inspection harness**: bounded EventPipe captures from `.vulkanstory profile start [seconds]`, stop/status; per-thread call stacks, sampled allocations, frame/system timings, searchable offline flame graphs and Speedscope export. GPU execution time is not measured.
- **PERF-06: Profile-driven optimizations**
  - Recurring costs: reusable occlusion hierarchy storage, descriptor and stencil state comparisons without boxing, unboxed Vulkan format classification, reuse of matching framebuffer formats and blend snapshots, reusable terrain, generic, celestial and final composition pass requests, reusable pipeline requests for those paths and entities, reusable raster pass signature storage, stack-backed texture reads for final composition and typical generic and celestial draws, short chunk-map membership snapshots with visibility work outside the shared lock, indexed flood-fill traversal, and private coordinate reuse in the stock FluffyClouds updater. Optional algorithms have live controls.
  - Loading and streaming: background outfit metadata preparation, translation resolution caching with language/reload invalidation, bounded mesh-part capacity classes, independent static-shape templates for fruiting bushes, and pooled PCM accumulation with the original decoder and runtime unmute behavior.

- **PERF-07: Drop and particle budgets** (ideas from RAM-Garbage-Collector, rebuilt as optional patches)
  - Earlier merging of settled matching drops in singleplayer, with bounded work, player ownership checks and the game's automatic stack/collectible rules.
  - Live particle density, per-spawn and per-pool limits for cubes, quads and mod providers. Defaults: 50% density, 256 per spawn and 8,192 per pool; effects marked to ignore user configuration are preserved. Both features have live switches on the Performance page. No forced GC.

- **GL-02 / GL-03: Managed OpenGL compatibility**
  - The shared bridge routes supported operations from both OpenTK GL namespaces, including depth/culling/color-mask state and float vector uniforms. Game-created shader programs can be queried through a borrowed GL view; uniform writes retain the game adapter's motion handling. OpenAL procedure lookups are excluded from graphics refusal.
  - Shared framebuffer names/views, independent read/draw bindings, attachment queries and output routing, mip attachment views/clears, and 2D readback with pack/unpack row layout are implemented. Temporary pass and motion scopes retain complete draw-buffer routing state.
  - Supported generic memory wrappers route through metadata-checked native table entries, sharing the same implementation as managed overloads. Native callback failures produce GL errors and diagnostics; table restoration and callback lifetimes are owned by the routing group.
  - Framebuffer blits/copies retain attachment mips/layers, output routing, clipping transforms and nearest/linear filtering. Same-image snapshots are bounded to the sampled rectangle. `DrawArrays` shares raw-mesh submission without changing element-buffer state; internal blit draws do not count toward occlusion queries.
  - Mutable 2D/3D definitions and uploads retain public names, sampler state and compatible mips, with timeline retirement and attachment invalidation. Volume depth/mips, typed unit bindings, row/slice unpack conversion and declared-level queries/completeness share the core resource path.
  - Indexed blend/color masks drive pipeline state and scissored/masked clear programs. Program-owned public uniform locations are shared by game/direct GL calls, with array ranges, retained metadata/value queries and direct program/int-vector writes. Core string/float queries, sampler binding and debug-group state are routed.
  - Timestamp/elapsed queries use real GPU ticks with timeline-owned pools, availability polling and blocking result reads. Occlusion queries share the sample-query ring; `Finish` waits on submitted GL work. Polygon offset enters cached dynamic raster state with separate mode enables.
  - User clip-plane equations, enable bits and queries belong to each GL context. Native and translated shaders emit enabled clipping distances at vertex/geometry output; clears and blits suspend that state for their internal draws. Shader-provided distances retain their equations. Legacy modelview remains identity while its matrix entry points are unsupported.
  - Compiled SPIR-V resource use controls frame-buffer descriptor binding, including private fields injected by the renderer. Geometry-stage resources and push constants use the enabled device stages. Shader array extents resolve preceding global scalar integer constants.
  - Native procedure exports use the same command implementation and shipped OpenTK ABI metadata, including wrappers that marshal string arrays and string outputs. GLFW and Windows native-library procedure loading are routed; Windows import hooks are restricted to inspected mod-library roots and retain module ownership. Shader-source, info-log and uniform-name parameters preserve the C UTF-8/pointer ABI with bounded outputs and optional length pointers.
  - Extension strings, indexed names and counts share one capability list. VAO names acquire identity on first bind; identity, attribute and pointer queries retain per-context state, including layouts after buffer deletion. `GL_ARB_vertex_array_object` is advertised by the common bridge.
  - Renderbuffers retain shared names, storage, attachment references and queried sample counts. Multisample images and pipelines carry matching sample counts; color resolves use Vulkan image resolves. Depth/stencil attachments, separate front/back stencil operations, masked/scissored stencil clears, constant blend colors and rasterizer discard enter the shared draw path. Depth clears preserve stencil contents. Pixel pack/unpack buffers use the retained buffer storage with checked offsets and pixel-store layout.
  - sRGB draw, clear and blit state selects compatible linear views, matching pipeline formats and pass transitions. Bindless descriptor keys include the image view. Full linear clears use rendering load operations, including outside a frame; disabled-sRGB color resolves use bounded UNORM storage. Image/view lifetimes share the texture timeline.
  - GL draws, scaled blits and partial color/depth/stencil clears outside a display frame use fenced graphics slots with shared descriptor, uniform and retirement ownership. These batches submit without presenting, advancing display counters or starting provider render markers.
  - Texture base/max levels select rebased sampling views and relative sampler LOD limits, including immutable-range clamps and incomplete mutable mip placeholders. Mip generation starts at the effective base; framebuffer attachments and blits retain physical image levels and completeness rules. Feedback copies retain the source sampling range.
  - Bound depth sampling can coexist with stencil writes through the core mixed depth/stencil layout. Attachment state, descriptors and barriers share that choice; depth writes while sampling remain refused. Immutable depth/stencil texture storage retains both aspects, with depth-only sampling views and depth readback.
  - Single-sample stencil scaling, mirroring and clipped blits use packed GPU buffers and a compute transform. Destination clipping retains the source mapping; only stencil is copied. Tiling bounds descriptor ranges and scratch storage, with shared fenced compute descriptors and deferred buffer retirement.
  - Multisample depth/stencil resolves use core sample-zero rendering resolves with explicit color-output-stage synchronization. Bounded scratch tiles preserve translated, mirrored and scissored mappings; depth-only/stencil-only copies preserve the other destination aspect.
  - Equal-sample color/depth/stencil mirroring preserves individual samples through bounded row/column image copies. Single-sample stencil broadcasts use packed byte transfers and stencil bit-plane draws, preserving destination depth without optional stencil-export support.
  - Mutable texture levels retain independent dimensions/formats and zero-size definitions. Matching sampling ranges are assembled on the GPU; attachments, uploads, readback, copies and mip generation retain logical level identity and deferred resource retirement.

## Known defects


- **Third-party shader conflict:** With PrismForge 0.1.0 and Simple Water Tweaks 1.3.0 together, RainReflections rejects PrismForge's replacement `final.fsh` and disables its effect. PrismForge's HDR code targets game 1.22.5 and does not apply on 1.22.7.

- **REN-08:** TAA / temporal reconstruction sometimes drops completely during play.
- **VR TAA:** Headset testing reported a substantial frame-rate drop and visible trails on foreground weeds against an exposed dirt face, even with the headset held still.
- **REN-09:** Allocation crashes and severe stalls during framebuffer rebuilds, with device-local use above its reported budget and excessive process RAM. The reserved workspace covers full-resolution scene/OIT, TAA and GTAO targets before geometry growth; terrain pools share immutable quad indices, and abandoned game meshes retire through the GPU timeline. The reported lag and RAM growth remain open.
- **REN-10:** Additional Vulkan correctness defects in supported attachment, shader translation, mod API and provider transition paths.
- **VR map relief:** Slight wobble was reported with the full-color map on the older viewport-aligned build. This report does not cover the world-anchored build.
- **VR block selection (deferred to VR-01 native controls):** Losing desktop window focus releases mouse capture. Stock cursor picking then uses the headset-driven view, so turning your head can change the selected block without moving the mouse.

## Planned

The existing OpenXR stereo path uses runtime-sized eye swapchains on the renderer's Vulkan device, tracked eye views, runtime FOVs and predicted frame timing. A running real OpenXR session skips primary desktop presentation. Compatible world draws use Multiview even with unequal eye sizes. Shared world updates advance once per frame and occlusion and built-in TAA histories stay separate per eye. Eligible shadow cascades are shared. Enable OpenXR on the VulkanStory **VR** tab and restart with the headset connected. Frame generation and vendor latency pacing stay off; saved desktop requests are retained.

**VR-01: OpenXR VR** includes the sequential V1 single-player gameplay and UI items and the additional VR work below. See the [Wayfinder map](../.scratch/v1-gameplay-ui/map.md) for the agreed scope and decisions. Mod-added gameplay actions, seated play, teleport and multiplayer are outside this V1 route.

### V1 locomotion and tracking

Support standing room-scale and joystick locomotion together, physical crouch and button sneak, physical facing, and remappable snap or smooth turning. [Locomotion decision](../.scratch/v1-gameplay-ui/issues/03-locomotion-and-tracking.md).

### V1 controller-aimed vanilla world actions

Use controller-directed targeting, equivalent swing and button primary actions, and point-and-trigger interactions while preserving stock reach, targeting and action rules. [Interaction decision](../.scratch/v1-gameplay-ui/issues/04-gameplay-input-and-interaction.md).

### V1 local avatar pose

Drive the local head and arms from tracked poses with a grounded root, plausible facing, crouching and travel-based walking. Handle partial controller tracking loss without hiding or freezing the whole avatar. [Avatar decision](../.scratch/v1-gameplay-ui/issues/10-v1-local-avatar-pose-from-headset-and-controllers.md).

### V1 stock menu and dialog interaction

Complete controller-pointer and button workflows, including a runtime-independent in-game VR keyboard, stock editing and inventory behavior, and standard game and mod widgets with correct modal focus. [Menu and dialog decision](../.scratch/v1-gameplay-ui/issues/05-menus-and-dialogs.md).

### V1 gameplay HUD interaction

Allow ray selection of hotbar slots without also triggering a world action, and preserve stock click-and-drag inventory interactions. Other HUD elements remain display-only. [HUD decision](../.scratch/v1-gameplay-ui/issues/06-gameplay-hud.md).

### VR comfort options

Explore vignette and seated play beyond the V1 single-player route.

### VR multiplayer pose streaming

Provide a server companion mod that streams head and hand poses so other players see VR players' tracked movement, with fallback to normal animation for players without it.

### VR frame timing

- Align client interpolation with OpenXR's predicted display time without changing the authoritative server or physics tick clock.
- Sample poses again near submission using synchronized per-frame uniform buffers so the CPU never overwrites matrices the GPU is still using.

### Improve reprojection

Offer an optional mode targeting 60 fresh stereo frames per second at 120 Hz on Steam Frame streamed wirelessly from Windows SteamVR. Keep native rendering as the default. Reprojected frames do not count toward the [V1 Native Cadence target](vulkanstory-vr-v1-spec.md).

- Submit per-eye depth through `XR_KHR_composition_layer_depth`, matching each final color view's image rectangle and array index.
- Pair depth with `XR_VALVE_app_space_delta_pose` when available. Call `xrSetAppSpaceDeltaPoseVALVE` once between `xrWaitFrame` and `xrEndFrame` using the first projection layer's space and the frame's display time. Report the current app space relative to the previous one (`inverse(previous) * current`). Include locomotion and smooth or snap turns, exclude tracked head motion and use identity for teleports. See [Valve's reprojection guide](https://partner.steamgames.com/doc/steamhardware/steamframe/reprojection) and [Unity reference implementation](https://github.com/ValveSoftware/Unity/commit/f72d988f4e2bfac4f9b8a7ef16ce3edba02a6a42).
- Request 120 Hz through `XR_FB_display_refresh_rate` when available and use SteamVR's half-rate pacing where supported. Report active refresh rate, game frame times and actual motion smoothing separately where observable. A 60 FPS cap alone cannot force SteamVR to synthesize frames.
- Reuse per-eye motion vectors only when the connected PC runtime supports `XR_EXT_frame_synthesis` (preferred) or `XR_FB_space_warp`. Submit player movement through that extension instead of making a separate Valve delta-pose call. The tested Windows SteamVR runtime advertised the Valve extension but neither motion-vector extension.

### OpenXR diagnostics and recovery

- Enable optional `XR_EXT_debug_utils` object names and messages when renderer diagnostics are requested.
- Reconnect through a fresh OpenXR instance and session only after revalidating the Vulkan device binding.

### RT-01: Vulkan ray tracing and reconstruction

  1. Design renderer-owned geometry for KHR acceleration structures covering terrain, entities and animated blocks, with incremental updates for edits, animation, streaming and world transitions. Retain material, alpha-test and mod-geometry behavior.
  2. Integrate ray-traced lighting effects, including shadows, reflections and indirect illumination, into the real game render path with live controls and a raster path when tracing is disabled or unavailable.
  3. Supply current depth, motion, normals, roughness, albedo and hit-distance guides for temporal reconstruction and compute denoising. Keep the reconstruction path vendor-neutral, with vendor-specific backends optional.

### VR-02: Stereo ray tracing

  1. Combine completed VR-01 and RT-01 paths: share geometry and scene acceleration structures across eyes, with separate eye rays, depth, motion, reconstruction guides and temporal histories.
  2. Integrate tracing and denoising into OpenXR frame timing and submission, with bounded GPU work and live quality controls that preserve stereo consistency and headset responsiveness.

### MOD-01: General mod compatibility

  1. Extend motion histories to independently moving custom subobjects and procedural geometry using actual producer identities and previous deformation inputs.

### PACK-01: Shader packs

  1. Pack contract: replaceable programs, provided uniforms/samplers, readable and writable attachments, pass order, options. Decide which internal layouts become public API.
  2. Loader: `shaderpacks/` folder, pack selection and per-pack options in the Options menu, hot reload; compiled at runtime with the shipped shaderc.
  3. Per-program fallback to the built-in shaders on compile/link errors, with in-game error reporting.
  4. Pipeline cache keyed by the active pack.
  5. Pack-declared composite/deferred passes in the frame graph.

## Deferred

- **TEST-01:** Tests.
- **LINUX-01:** Linux release.
