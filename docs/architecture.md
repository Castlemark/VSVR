# VulkanStory architecture

VulkanStory replaces Vintage Story's OpenGL client renderer with Vulkan and its GLFW
window with SDL3. It runs inside the game's own .NET 10 process, started
from the normal shortcut, and builds against the unmodified official game assemblies
(profile `vs-1.22.7`). The Windows profile additionally accepts one exact compatible
game-library variant; file identities and startup checks remain enforced. Feature
status is tracked in the [roadmap](ROADMAP.md); activation and
packaging are described in [bootstrap and installation](bootstrap-and-installation.md).

Start with the [documentation index](README.md) for the player guide and detailed
subsystem references. [Rendering](rendering.md), [window and controllers](window-and-input.md),
[performance](performance.md), and [mod integration](mod-integration.md) describe
the contracts behind the overview below.

Design rules:

- No launcher, copied game directory, modified or cached game assemblies, or
  injected members. Additional state lives in VulkanStory objects: static
  helpers, side tables keyed by game instance (`ConditionalWeakTable`), our own
  per-worker instances, or VulkanStory-owned subclasses swapped in where the game
  creates the instance.
- Game assemblies are referenced at compile time with `Private=false` and are never
  shipped.
- Game internals and Harmony stay in `VulkanStory.Game`. Renderer, SDL and provider
  code is game-independent.
- No graphics initialization while the OS loader lock is held.
- Third-party dependencies retain their own notices and license terms.

## Components

```mermaid
flowchart TD
    E[Vintagestory.exe] --> N[hostfxr.dll proxy]
    N --> B[VulkanStory.Bootstrap startup hook]
    B --> G[VulkanStory.Game: ProcessRuntime, Harmony patches]
    M[VulkanStory.Mod ModSystem] -. AppContext delegates .-> G
    G --> R[VulkanStory.Render.Vulkan]
    G --> W[VulkanStory.Platform.Sdl]
    G --> O[ReScaleFrame.Vulkan: SR, FG, latency]
    R --> O
    O --> P[Native provider bridges]
    R --> W
```

| Project | Responsibility | References |
| --- | --- | --- |
| `VulkanStory.Bootstrap` | Startup-hook entry: process/profile checks, dependency resolver, loads the game integration | Framework only |
| `VulkanStory.Contracts` | Game-independent renderer contracts, with forwarded temporal/provider types preserving their public names | ReScaleFrame.Contracts |
| `VulkanStory.Platform.Sdl` | SDL3 window, Vulkan surface support, event pump, window coordinates | `ppy.SDL3-CS` |
| `VulkanStory.Render.Vulkan` | Vulkan device, resources, frame graph, pipelines, shader translation, and provider resource/presentation adapters | Contracts, Platform.Sdl, ReScaleFrame.Vulkan, Silk.NET Vulkan/Shaderc |
| `ReScaleFrame.Vulkan` | SR/FG controllers, SDK wrappers, runtime provider transitions, latency tokens/markers and generated-present pacing | ReScaleFrame.Contracts, Silk.NET Vulkan |
| `VulkanStory.Game` | Process runtime, startup routing, Harmony patches, graphics/platform adapters, temporal state, controller input, mod pass API | All of the above, official game assemblies, game-shipped Harmony and Mono.Cecil |
| `VulkanStory.Mod` | Ordinary client `ModSystem`: settings dialog, `.vulkanstory` command, FPS HUD, world lifecycle callbacks | `VintagestoryAPI` only |
| `VulkanStory.Installer.Mod` | Separate client mod: first-world prompt, release download and fresh runtime extraction | `VintagestoryAPI` and framework libraries |
| `VulkanStory.Input` | Analog movement protocol shared by client and server | `VintagestoryAPI` |
| `VulkanStory.Input.Companion` | Optional server mod for negotiated analog movement | Input, `VintagestoryAPI`, Harmony |
| `src/Shared` | Settings choices and settings panel compiled into more than one project | — |

Other source trees:

| Path | Contents |
| --- | --- |
| `native/bootstrap` | Windows `hostfxr.dll` proxy (CMake) |
| `native/vma`, `sdk/vma` | Required allocation bridge and unmodified Vulkan Memory Allocator 3.4.0 submodule |
| `sdk/rescaleframe/runtime/vulkan` | ReScaleFrame-owned C/C++ provider bridges and guarded SDK corrections; existing native ABI names are retained during migration |
| `shaders/native` | Maintained GLSL corpus for native (non-translated) pipelines |
| `tools/VulkanStory.Shaders.Compiler` | Compiles `shaders/native` to SPIR-V plus `shaders.manifest.json`, packed into `shaders-vk.pak` |
| `tools/VulkanStory.GameProfile` | Verifies an installation against the startup and Dialog Workspace IL profiles and writes an operand inventory |
| `tools/VulkanStory.Preflight` | Standalone Vulkan/SDL device, surface and swapchain preflights |
| `tools/VulkanStory.PerformanceHarness` | External EventPipe collector and offline per-thread flame graph, allocation and frame/system timing reports |
| `profiles/` | Supported game profiles: file hashes per platform and the startup IL profile |
| `sdk/` | Vendor SDKs as pinned git submodules |

The performance harness is an external .NET process shipped under
`VulkanStory/tools/performance`. `.vulkanstory profile start 30` records a
30-second capture; `profile stop` ends it early and `profile status` reports its
output directory and completion. Captures are saved under
`%LOCALAPPDATA%/VulkanStory/Performance`. Open the capture's `report.html` for
per-thread flame graphs, method search, time-range filtering, sampled allocation
types, frame intervals, render/system duration percentiles, process CPU/memory
samples and GC events. `capture.speedscope.json` supports
other flame-graph viewers; `capture.nettrace` retains the original events.
Monitor-contention events include waiting threads, lock identities, owner thread
IDs when available, and elapsed waits. Stack samples alone do not identify a lock's owner.

For an independently selected game/server process, run
`dotnet VulkanStory.PerformanceHarness.dll capture <pid> <seconds> <fresh-output-directory>`.
Rebuild a report from a retained trace with
`dotnet VulkanStory.PerformanceHarness.dll report <capture.nettrace> <output-directory>`.
Timing hooks are dormant until an EventPipe session enables the
`VulkanStory-Performance` provider. The collector combines these events with CLR
managed/external stack samples and GC allocation ticks. External samples include
waiting/native execution, sampled allocations are estimates, measured spans may
overlap, and these captures do not measure GPU execution time.
Capture duration is 1–300 seconds. Report processing happens in the collector,
outside the game process. Hidden harness captures also include a 33ms frame throttle,
screenshots and scripted-command work; those intervals are not an unthrottled FPS benchmark.

## Runtime ownership

`VulkanStory.Game.RuntimeBootstrap` creates one `ProcessRuntime` per process. It owns
the `StartupRoutingTransaction`, the original `ClientPlatformWindows` reference and
the `GameRenderSession` (SDL window, Vulkan device, adapters). All runtime
transitions run on the game's entry thread.

The ordinary mod never loads the renderer itself. `VulkanStory.Mod` references only
`VintagestoryAPI` and reaches the runtime through framework-typed delegates that the
runtime publishes in `AppContext` under `VulkanStory.Runtime.*` (settings, status,
FPS, world ready/left, controller panel). If the early runtime is missing or
bypassed, the mod still loads and reports that state.

Lifetimes:

- **Process:** SDL window, Vulkan device, menu rendering, pipeline caches. They live
  from the first window request until application shutdown.
- **World:** temporal histories, motion histories, mod pass registrations and
  game-state references. `WorldReady`/`WorldLeft` are queued to the owner thread and
  attach/detach world state without recreating the device.
  VR Dialog Workspace pointer events use stock GUI dispatch once before the stereo
  draw, so dialog callbacks can close dialogs or leave the world without disposing
  resources from inside an eye's render pass.
  The Dialog Row centers its middle panel or middle gap one metre ahead at eye
  height when a dialog opens. Each dialog is captured once with its stock GUI
  coordinates, then translated as a unit for both eyes. The Menu Pointer maps
  each panel hit back to that dialog's canvas and releases held gestures on reflow.
  Panel composition and hit testing read the same ordered workspace layout,
  including modal isolation.
  The first blocking dialog in stock input order takes a centered slot of its own.
  The underlying row is hidden from both eyes and the Menu Pointer until the modal
  closes; it returns to its prior anchor. Stock keyboard dispatch is unchanged.
  Opt-in Control Depth separates eligible stock widgets at the GUI composition
  and draw boundaries, including stock widgets used by mods. Switches and
  toggleable buttons lean toward the resulting state, vertical scrollbars
  pitch along the drag, and editable fields lift farther when the VR press
  gives them stock focus. Idle controls sit flush on their support.
  At the default setting, hover adds 5.2 cm of settled travel with 150% visual scale;
  a soft shadow stays on the surface beneath the actively lifted artwork.
  Opacity correction applies to painted artwork only, not transparent gaps.
  Raised artwork draws above flat neighbors on its own panel, without
  changing the order of separate panels or modal precedence. Later non-control
  overlays that already overlap the control at rest retain their stock order.
  Press depth eases inward, sliders yaw with horizontal drag, and scrollbars
  pitch about the panel's local horizontal tangent with vertical drag.
  The Menu Pointer tests the same curved or flat face strips used to draw
  the presented control, and maps its hits back
  to stock input coordinates. An already hovered control also retains hover
  while the pointer still hits its original stock area, so an oblique ray can
  cross the gap between the resting and lifted faces without flicker.
  Disabled, unsupported, or clipped controls
  stay flat and use ordinary stock hit testing.
  Slider drags follow the projected track without changing the value on
  stationary aim. The pulled end tips away from the viewer and stays tilted while the
  pointer pulls past either end; the stock value remains clamped.
  The stock widget still owns every input event and callback.
  Singleplayer world and Multiplayer server rows lift their main area and
  Edit action independently, using the stock click boundary and callbacks.
  Partially clipped rows stay flat at the edge of the scroll viewport.

  VulkanStory's settings body hosts stock controls in its own clipped composer.
  Control Depth can capture fully visible widgets there without removing the
  viewport scissor. The selected VulkanStory tab keeps its stock selected
  styling, without idle lift. Only the active control can use the control
  capture pair; no other control competes with it. When a list is open,
  the panel's widgets stay on their stock surfaces and the list keeps its
  stock clipping, input and draw order.

  VR settings group headset, world map, panels and controls, and items and
  previews. Panel thickness (0-5 cm, default 1 cm) adds shaded edges behind the
  artwork without moving the face or its hit targets. Each stock dialog
  composer gets walls around its painted frame, not the larger bounds of
  attached controls. Separate depth settings
  expose panel protrusion and recession (0-5 cm each, default
  2.6 cm), control hover lift
  (0-9 cm, default 5.2 cm), item lift (0-5 cm, default 2 cm), character preview
  lift (0-10 cm, default 4 cm), transparency removal for raised artwork
  (0-100%, default 100%), and map height (10-40 cm, default 10 cm).
  Stock dialog title bars rest at the raised depth, while borders stay flush
  with the panel body. The relief mesh connects adjacent face depths and
  closes exposed painted edges to the backing. Body and title share this rule,
  so their joint does not get an interior backing wall. Exposed edges sample
  inside the painted raster.
  Relief reprojects the composed region, including
  its contents and clipping. Panels and separable controls share shaded side
  walls. A control's walls are anchored at the resting panel surface and follow
  the moving face as it lifts, presses, or tilts. Transparent artwork edges
  do not generate opaque sides. Only the faces are pointer targets. Hover
  lift starts from that face. Stock tab backings can be recognized by their
  authored rounded rectangle enclosing a group of tab toggles; unrelated
  custom artwork is not assigned depth. Raised regions, inventory shelves,
  and animated controls use the same feathered shadow pass.
  World capture and stereo composition share a resolved panel relief;
  shelves and previews use it to place their specialized per-eye artwork.
  Menu projection can restore opacity on raised buttons and panels without
  changing their color or filling fully transparent pixels. The correction is
  masked by the projected mesh's vertex alpha. Sliders, scrollbars, dropdowns
  and toggles keep their stock opacity when captured separately.
  An inventory grid inside a recessed scroll viewport can lift off the well,
  retaining the stock clip and never rising past the panel face.
  Raised stock grids rasterize their existing item meshes from each eye's
  position. Character equipment with captured mesh bounds aligns its front
  geometry at 2.5 times the configured item lift above the highest equipment
  shelf (50 mm at the default setting), along the fixed slot normal rather
  than the viewer's ray. The bounds
  follow the actual mesh reference, including stock wearable replacements
  that the game uploads and caches separately from default inventory meshes.
  Equipment retains its mesh thickness behind the shared front, scaled down
  only if needed to fit between that front and its own shelf.
  Equipment meshes turn upright once every 60 seconds. Both eyes use the same
  capture angle, and the rotated mesh bounds determine the shared front.
  Ordinary inventory keeps its stock slot anchor and uncapped mesh relief.
  Models without captured bounds retain their slot-origin projection. The stock
  GUI runs once, recording the original grid for the
  desktop mirror and as a fallback. VR captures slot chrome separately from the
  eye-specific item meshes and their stock counts and unavailable marks.
  Only elevated mesh draws can extend past the individual slot clip; all
  captures retain the enclosing scroll clip. The item images compose above
  dialog bodies and previews, before the tracked controllers and pointer. Custom item draw callbacks
  do not receive the stereo projection.
  GUI entity previews use the same per-eye projection, including the stock
  Character menu and character creator. The projection preserves clip depth
  ordering and aligns the lifted anchor with each eye ray on curved panels.
  Wide previews still approximate the panel's curvature away from that anchor.
  Animation and interaction still run once through the stock preview renderer.

  The map viewport samples the client map chunks' rain height field over the
  stock map's current view bounds. This is the elevation source the stock map
  uses before applying colors and shading, and includes the water surface
  rather than the lake bed. Relief interpolates between block centers, including
  across chunk boundaries, so a fractional pan does not snap to whole-block
  heights. A world-anchored 96-by-96 relief mesh samples a padded, world-anchored
  192-by-192 height texture. The panel shader shifts the mesh grid as the view
  moves, filters the height texture linearly, and clamps its edges, without
  changing how it samples the map artwork. Height tapers to zero in the outer
  0.5% of the viewport, sampled on the existing mesh without extra subdivisions.
  The heading-up minimap applies its rotation after that same world-grid
  alignment, then clips the projected terrain to the fixed frame. Pinnable
  markers use the source grid for height and the same rotation for placement.
  The experimental mesh option uses 192-by-192 subdivisions with the same
  height texture. Player and waypoint icons are rigid badges on stems
  anchored to the relief; the coordinate tooltip is a flat overlay positioned
  2 cm above the highest terrain in its own footprint on the map.
  During OpenXR play, newly loaded and changed
  columns feed a separate per-world elevation cache even with the map closed.
  Sampling prefers live heights and uses cached heights for unloaded columns.
  The 3D map and elevation cache switch controls both relief and capture
  independently of Control Depth. Off preserves recorded heights on disk.
  Cache reads, compression, and writes run off the render thread. Old tiles
  with only cached imagery stay flat until their elevation is captured. Map
  picking stays on its resting surface so stock interactions retain their
  original coordinates.

  The game thread captures height columns, the worker interpolates and encodes
  pixels, and Vulkan uploads remain on the render thread. A padded texture
  can serve subsequent pans at the same sampling pitch; views outside its
  valid footprint render flat until a matching texture is ready. Layouts whose
  panel cuts cannot safely support the moving grid also stay flat.

  Control Depth keeps the following artwork flat:
  - Disabled or hidden controls, ambiguous composer overlaps, controls behind a
    modal, and controls whose drawing is constrained by an outer scissor.
    Moving that artwork could expose clipped or covered pixels.
    The VulkanStory settings body can lift fully visible controls under its
    own scroll scissor, including closed renderer choices that use stock
    drawing. Open lists and controls cut by scrolling stay flat.
  - Custom drawing and subclasses, other virtualized cells, and config lists:
    their draw can combine child controls, overlays, popup content, or
    mod-owned drawing without an isolated stock control surface.
  - Individual tabs in batched tab strips and individual cells in skill grids:
    their stock draw does not isolate a single hit target for hover animation.
  - Color/icon pickers and independently embedded list menus: their draw can
    include tooltips or popup/selection artwork outside the widget's surface.
    Closed stock dropdowns can lift; expanded lists use stock panel drawing.
  - Legacy sliders, rich-text links and composite text controls such as chat:
    their baked frame, text, or nested content has no verified isolated
    artwork path. Static labels, decorations, and passive HUD aren't controls.
  - Baked artwork is recorded only with Control Depth enabled. When a composer
    built before opt-in first needs it, the panel uses stock recomposition
    before capture, without refocusing or interrupting a gesture or open popup.
    Artwork stays flat when composition is due inside the draw, uses straight
    alpha, or later static drawing overlaps the tracked region.
- **Shutdown:** stop frames, drain GPU work, release providers and resources,
  destroy device and surface, destroy the SDL window, remove patches, clear the
  `AppContext` delegates. Nothing runs from `DLL_PROCESS_DETACH`.

Settings that affect device or window creation, such as the renderer switch,
native shaders and Streamline, apply at the next launch. Parallel chunk reads
apply when the next world loads. Worldgen workers reuse a pool created at world
startup; admission and Terrain assistance follow the current settings without
restarting the world. Other settings apply live through the runtime's control queue.

## Startup routing

```mermaid
stateDiagram-v2
    [*] --> Prepared: Profile and patch targets verified
    Prepared --> Vanilla: Disabled or pre-commit failure
    Prepared --> Active: First window request commits SDL and Vulkan
    Active --> Menu: No world attached
    Menu --> World: WorldReady queued
    World --> Menu: WorldLeft queued
    Menu --> Stopping: Application shutdown
    World --> Stopping: Application shutdown
    Stopping --> Released: GPU drained, providers and device released
    Released --> [*]
```

The diagram describes lifecycle transitions. Provider availability is separate
from process activation; a missing optional provider need not bypass the renderer.

The startup hook runs before `Main`. `RuntimeBootstrap.Install` binds the 1.22.7
profile (`VersionProfile1227`), including the original `VSEssentials` and
`VSSurvivalMod` assemblies, and prepares a `StartupRoutingTransaction` with six
mandatory patch groups:

| Group | Purpose |
| --- | --- |
| `platform-construction` | Platform constructor side effects |
| `window-creation` | Replace GLFW window/context creation with the SDL session |
| `window-consumers` | Focus, size, cursor, clipboard, IME, fullscreen, close handling |
| `graphics-api` | Composite of the graphics subgroups: textures, shaders, shader sources, meshes, states, framebuffers, queries/capture, platform, temporal, motion uniforms, UI, menu settings, controller hints/analog, scene, post-processing, mod compatibility |
| `frame-loop` | Hand the game's frame delegate to the SDL loop |
| `shutdown` | Drain and tear down in order |

The transaction validates every target (exact signatures, IL anchors from the
embedded startup IL profile) before mutating anything, then installs all groups.
Patches stay dormant (`RoutingEnabled == false`) until commit. Any install failure
removes the attempted groups in reverse order.

At the game's first window request:

1. The runtime reads the game's data path, the mod manager's disabled list and
   `ModConfig/vulkanstory.json`. If VulkanStory is disabled, routing is removed
   and the original OpenGL startup continues.
2. Otherwise it creates the SDL window and Vulkan device, then sets routing active.
   A failure before commit releases the partial session, removes the patches and
   continues original startup. After commit, no OpenGL call is ever made against
   Vulkan resources.

The original `ClientPlatformWindows` instance stays intact. `GamePlatformAdapter`
associates it with the SDL host through a `ConditionalWeakTable`. An SDL window is
never cast into a `GameWindowNative` or GLFW pointer; platform window queries go
through the adapter.

Patches use the game's own `Lib/0Harmony.dll`
([patching guide](https://wiki.vintagestory.at/Modding:Monkey_patching)). They
target concrete methods or the call sites that touch native or GL state. Accessors
are bound once, so draw paths do no reflection or patch discovery.

## Performance patches

Game-side smoothness ports (`VulkanStory.Game/Performance`) are not part of the
startup transaction, because every group there is mandatory. `PerformancePatchSet`
installs them after the renderer commits, before any world loads, and removes them
at shutdown. Each `PerformanceFeature` has its own Harmony owner
(`vulkanstory.performance.<name>`), validates its signatures and IL anchors, and
installs on its own. A refused feature is logged, listed as unavailable in
`.vulkanstory status` and on the Performance settings page, and leaves the others
running.

Patched calls read their switch from the current settings snapshot, so disabling
one restores its unoptimized behavior without unpatching. Some keep bookkeeping
or retained meshes to make live transitions safe. A
port that needs a hook inside a startup group (the far-cascade foliage skip in
`ChunkConsumerPatches`) is armed by its feature instead. Server-side ports apply
only to the integrated singleplayer server in this process; dedicated servers are
untouched. With `VULKANSTORY_RUNTIME_DIAGNOSTICS`, the per-second jsonl also carries
game frame work-time percentiles and the per-feature counters.

The Performance page includes inventory render-info reuse, weather/light caches,
animated-block and chisel LOD, entity mesh budgets, pathfinding nodes, entity lighting,
SIMD frustum tests, outfit shape/animator caches, parallel Terrain generation,
physics collections, and world-map pages. Mutable poses and returned paths are
kept independent; budgets retain overdue work instead of starving it.

Profile-driven changes include direct descriptor-handle comparisons, exact-capacity
mesh-part pools bounded by count and bytes, reload-aware raw translation resolution,
independent fruiting-bush shape templates, and pooled PCM accumulation inside the
original Vorbis decoder. Outfit metadata is prepared from owned snapshots off-thread;
texture-atlas insertion remains on the owner thread. FluffyClouds is part of the
official `VSEssentials.dll`; its coordinate scratch is private to each renderer/update.

Visibility culling copies membership under the chunk-map lock, then resets, walks
and counts the snapshot outside that lock. Indexed BFS precomputes loaded-chunk
neighbors and stores face arrivals in arrays. Runtime diagnostics compare its
visible set with the coordinate BFS using the same snapshot and traversability data.

Occlusion culling splits across the game/renderer boundary. Right after the
game's opaque terrain pass, the session asks `VulkanDevice.OcclusionDepth` to reduce the primary depth to
8×8-pixel max-depth tiles (`shaders/native/occlusion/reduce.comp`) and copy them
into a readback buffer owned by that frame slot. When the slot comes round again,
the tiles become a CPU max-depth pyramid together with the view, projection and
camera position they were captured with. The renderer exposes it only as the
game-independent `IOcclusionTest` (`VulkanStory.Contracts`). `TerrainOcclusionCull`
adds the box test after the game's main-camera visibility check for each chunk part;
`EntityOcclusionCull` sends hidden entities down the game's own outside-the-frustum
branch.
CPU hierarchy storage is recycled only after it is no longer published and its
query leases have ended. Publication and query access are guarded so storage
cannot be overwritten while a reader uses it; size changes and world resets
rebuild or discard storage. Visibility math stays unchanged.

Stereo maintains separate depth captures and CPU pyramids for each eye. Capture
and visibility queries select the same eye's history and use its physical camera
position, so head movement participates in conservative movement padding.

## Rendering

`GameGraphicsAdapter` implements the game's graphics API surface (meshes, textures,
framebuffers, shaders, uniforms and UBOs, samplers, state, queries, readback) on top
of `VulkanDevice`. GL-shaped IDs used by game and mod code are owned by the adapter;
the same registry serves the game and third-party `RenderAPI` users, so an ID
created on one path resolves on another.

The game supplies visibility, materials, poses and per-draw calls for all scene
content. The adapter routes those calls into Vulkan recording in their original
pass order, for both native and translated shaders. Entity skinning and warps
remain in the vertex shaders. Occlusion queries above can omit hidden terrain
parts and entity preparation from the main-camera path.

World generation and chunk meshing use the game's CPU paths, including the
singleplayer worker and parallel Terrain ports described above. Particle physics,
visual evolution and instance-buffer production also stay on the game's CPU path.
VulkanStory tracks previous rendered particle transforms on the CPU and supplies
them to vertex shaders for motion vectors. Compute remains in occlusion depth
reduction, GTAO, GL stencil transforms and provider work; see
[compute passes](rendering.md#compute-passes).

Shaders:

- Game GLSL is parsed, rewritten to Vulkan GLSL and compiled with shaderc at
  runtime. Results and the Vulkan pipeline cache live in
  `<game cache>/vulkanstory-vulkan`.
- Programs with a native replacement use precompiled SPIR-V (built from
  `shaders/native`), selected through `shaders.manifest.json`. The package ships
  both in one container, `VulkanStory/shaders-vk.pak` (`NativeShaderPack`: indexed
  entries with a SHA-256 each); a loose `shaders-vk/` directory is the development
  fallback when no pack is present. `VULKANSTORY_VK_SHADER_SOURCE` compiles a source
  tree at device start instead.
- `ShaderOverridePolicy` tracks shader assets changed by mods or resource packs and
  only uses a retained source where the original asset is unchanged.
- Staged sources use weak stage identities, so shader reloads release obsolete
  source text while live stages remain reusable across links.

`VulkanAllocator` delegates suballocation, memory blocks and mapping to VMA through
the private native bridge. Purpose/type pools retain the renderer's image, buffer,
staging and ReBAR policies; physical heap budget checks govern new memory blocks,
including provider headroom. Resource destruction still follows submitted GPU
timeline values. Framebuffer replacement releases the previous set and completes
its submitted retirements before allocating another set.

Frame data is passed explicitly rather than read from global settings:
`TemporalProviderFrame` carries jitter (render pixels), reset, frame time, camera
planes/FOV, position and the inverse view. Motion vectors are
`previousPixel - currentPixel` in render pixels from unjittered positions. World
and first-person hand views keep separate projection history.

Scene order: shadows and opaque world, transparency/OIT, AO (SSAO or GTAO),
temporal reconstruction (TAA or vendor SR), display-resolution post-processing,
HUD-free scene capture, separately composited UI, final composition, presentation
or frame generation. Screenshots read the completed composition.

OpenXR replays the world path per eye except for shared draws. Eligible shadow cascades
are shared by default; remaining shadow draws are replayed. Shared
world updates, animation and particle ticks advance once per logical frame;
view-dependent visibility and drawing use each eye's pose and projection. The
second replay uses zero delta time for render callbacks. World presentation,
overlays and front-end panels draw directly into a borrowed UNORM view of
each acquired, ready sRGB eye image. Mutable-format swapchains preserve blending
in encoded RGB while OpenXR still receives sRGB. Only the acquired target
reverses viewport Y, scissor and winding.
A running real OpenXR session skips
primary desktop presentation, even on frames without a submitted layer.
Gameplay HUD artwork capture owns one retained target per stock artwork slot
and shares framebuffer state restoration with Dialog Workspace capture.
Headset visibility does not decide whether stock-layout desktop mirror
artwork is captured. One world-eye composer orders the minimap, hotbar and
meters, passive chat, gameplay aim, and Dialog Workspace before submission,
without merging their depth scopes. The workspace owns the layout revision
used to reject stale pointer samples; ordinary slide animation does not
invalidate it. The minimap and full map share elevation publication and pruning,
and each projected sample keeps its texture, bounds and grid phase together
without sharing visibility or layout policy.
Built-in TAA uses separate eye histories and carries them forward only after
a complete world pair is submitted. In stereo, one resolve per eye writes
color, glow and linear depth into that eye's ping-pong targets. The stereo shader
gathers depth neighborhoods and skips constant history channels. Color uses
nine filtered Catmull-Rom taps on strong edges and a normalized five-tap cross
on low-contrast footprints. Glow uses one bilinear tap. Both share the
motion/depth guide and bound history to the current raster footprint. At matching
eye and output dimensions, sharpening writes directly to the presentation target
after late overlays. Scaled presentation keeps separate filtering. The
eight jitter phases do not require eight stored samples. Only desktop uses
the finite-window sample banks and separate cache passes. Normal VR uses the
Image provider and quality through a separate stereo pair, not the desktop
context. DLSS SR, FSR 3.1, FSR 4 and XeSS passed headset qualification. A failed
plan stays native until the request, world readiness or eye sizes change. Frame generation
and vendor latency pacing stay inactive. VR requires Vulkan Multiview and `drawIndirectFirstInstance`.
For native and reconstructed eyes, stock depth-writing terrain pools (including cutouts, topsoil, liquid
depth and liquid motion) draw into two layers with separate visibility.
For ordinary stock pools, one traversal evaluates each part against both
frusta and their respective occlusion snapshots. Both tests start from the
same stock LOD flag and retain its union for the next traversal. Visible
parts emit indexed indirect commands in pool order. Adjacent triangle ranges
with the same view mask coalesce, leaving stock per-part bookkeeping intact.
Camera movement padding is computed once per eye per paired traversal.
Special dimensions and custom transforms keep the game's own traversal.
Liquid depth accumulates directly in a two-layer depth image. When the complete
stock pool sequence and target match, a single clear initializes both layers
before drawing. The right eye selects its layer instead of clearing again,
retaining the framebuffer transitions, viewport and atlas updates. Foreign
patches on the traversal detected at pair start select ordered terrain replay.
At equal sizes each eye samples its layer directly. For unequal sizes the
two layers use the larger width and height, with each eye's projection mapped
to its own pixel rectangle. The liquid prepass floors each dimension independently.
Only the active rectangles are copied to the exact-size eye targets. Per-eye
jitter and motion use the unpadded sizes. Padded draws use full shading rate.

Equal-size eyes share a two-layer primary framebuffer even during SDK trials.
The SDK receives single-layer copies of color and depth, separate prepared motion
and separate outputs. Each eye retains named references for the lifetime of
the framebuffer set; selecting a layer never swaps entries in the game's list.
The per-eye display and raster sizes determine workspace sharing, jitter scale
and liquid-depth dimensions. Only successful reconstruction publishes scene color;
the full-size composition destination is distinct from the SDK output.
Color, glow, optional
G-buffer, motion and depth expose one layer to ordinary eye passes. Transparent
rendering follows the same depth layer. A full primary clear can initialize
both layers. Stock sky and celestial callbacks still run in each eye; their
eligible meshes use one Multiview draw with eye-indexed cameras. This gives blended
terrain a background in both eyes. Compatible opaque terrain then draws directly
into both layers in pool order with the original attachment blend state.
The right traversal checks background identity, pool order and draw state.
Each terrain entry carries its own direct draw state. Only consumption of the
last direct pool opens the right body stage. Primary and liquid framebuffer
views borrow their attachments; intermediate layers own theirs. Only those
intermediate paths require the layer resolve shader. Background and body
variants validate the stock record layout and map push fields by name at link
time rather than assuming a fixed sampler offset.
A late disagreement withholds the pair and disables direct pairing until
framebuffer recreation. Outside this prefix, compatible replacement draws
can still resolve at their original position; blended draws replay in order.
Missing liquid inputs select pool replay. Transparent OIT color
draws stay in each eye's original order: overlapping fragments require that
eye's completed scene depth, unavailable for the right eye during left rendering.
Stock animated bodies draw directly into layered Primary with scene blending
and independent depth. When occlusion is enabled, both terrain depth snapshots
precede the bodies. The scheduler filters left-visible animated shapes against
the right frustum and available occlusion data without invoking preparation
callbacks again. This predicts eligibility only: excluded draws render normally
and each candidate starts left-only. Its ordered right callback can
enable the second view before submission if mesh revision, textures, material,
pose, camera and history match. For static meshes with a verified single-int
joint stream the pose comparison covers the matrices indexed by the mesh,
not unused slots left behind by another animation upload. An unknown layout
or subsequent geometry write requires full pose equality. Overlapping bodies
need no screen rectangles.
Earlier stock standard and animated meshes (including first-person hands)
can reserve disabled right-layer draws before the first body. Only matching
right callbacks supply their private uniform records and enable them. The
right traversal can skip unused left-only reservations, never going back
across an enabled command. The first scheduled right body closes the prefix.
A partial submission seals these commands. A mismatch or an intervening
right scene draw leaves subsequent bodies on ordered per-eye rendering.
Stereo registration snapshots determine replay policy and Luma dependencies
once per registry revision. Attachment and motion plans are retained per
framebuffer set and motion slot, not rebuilt on every eye switch.
Final composition can sample the independent stereo TAA result directly when
no registered pass needs Luma. FXAA and scenes that alias the final destination
retain the materialized Luma pass. Stereo SSAO retains compact position-depth
taps to reduce bandwidth across the sampling kernel.
Bloom combines neighboring Gaussian taps for aligned full, half and quarter
resolution inputs; irregular footprints retain the original sample positions.
Standard shadow filtering skips both cascades at zero shadow intensity.
Late pose sampling remains planned. See
[stereo rendering](rendering.md#stereo-rendering) and the
[simulated stereo harness](headless-harness.md#simulated-stereo).

## Providers

Native provider source and the managed SR, frame-generation and latency controllers
live in the pinned ReScaleFrame submodule. The game adapter produces scene, camera,
motion and HUD inputs. The renderer implements resource, queue and presentation
operations through host interfaces; provider policy and SDK contexts live in ReScaleFrame.

| Kind | Providers |
| --- | --- |
| Anti-aliasing / scaling | TAA, render scale, FSR 1 (EASU scaling, RCAS sharpening) |
| Ambient occlusion | Vanilla SSAO, GTAO |
| Upscaling | DLSS (NGX), FSR 3.1, FSR 4 (DX12 interop), XeSS |
| Frame generation | DLSS-G (Streamline), FSR 3 FG, XeSS-FG (DX12 interop) |
| Latency | Reflex / PC Latency (Streamline), AMD Anti-Lag, XeLL |

- Providers request instance/device extensions through
  `IDeviceRequirementContributor` before Vulkan creation. Unsupported extensions
  are refused and reported, never named in the create info.
- A missing optional runtime disables only that provider.
- Exactly one presentation owner and one frame-pacing authority are active at a time.
- FSR 4 and XeSS-FG run on DX12 and exchange images and fences with Vulkan through
  shared NT handles (`IDx12SharedRuntime`). That interop stays inside the renderer
  and the bridges.
- Native bridges and vendor runtimes load from `VulkanStory/native/<rid>`. A
  deployed payload never falls back to similarly named DLLs elsewhere.
- Quality modes and frame-generation multipliers come from SDK capability queries.

## SDL window and input

`SdlWindowHost` owns window creation, Vulkan surface requirements,
resize/minimize/fullscreen, cursor capture, clipboard, text input, and destruction.
`SdlEventPump` runs once per frame on the owner thread. `GameInputBridge` converts
SDL events into the game's normal input handlers, including DPI conversion, IME
composition, focus-loss resets and close cancellation.
Desktop focus loss releases keyboard, mouse, touch and SDL gamepad input without
interrupting held OpenXR actions while the headset retains focus. OpenXR focus
loss cancels VR actions independently. Shutdown releases both input sources.
`GameInputBridge` resolves OpenXR ownership before dispatch. Menus and binding
capture take priority over gameplay. Gameplay requires headset focus, tracked
orientation and an active, living, unmounted single-player character with
camera updates enabled. Stock input hooks use `OwnsGameplay(client)` instead
of inferring VR ownership from mouse capture. Physical tracking is separate
so room-scale movement can continue in an active world behind a dialog.
Non-modal in-game dialogs accept registered dialog, inventory, hotbar, handbook,
chat and minimap shortcuts without restoring movement or world actions. Menu
bindings take precedence. The editor and input resolver use the same physical
binding and menu override decisions. Switching between eligible dialogs preserves
held modifiers, not clicks. Paused or modal dialogs keep UI actions and their own
toggle. A published stock toggle takes precedence over the remembered controller
opener. Binding capture and focused text editing suppress world shortcuts.
Text focus in a non-modal, unpaused dialog does not release physical sneak.
Native key taps preserve the VR hover target. Only an actual ownership change
interrupts travel. Pointer modifiers apply during stock GUI dispatch, not as
held movement keys.

`VrLocomotion` samples posture, facing and physical travel before simulation.
An anchor-relative heading and stock yaw orient both physics and the stereo
camera. No rendered matrix feeds the next movement tick. Tracking suspension,
pause and climbing replant the movement origin on return. Sneak uses the tracked
height at entry, independent of later standing-height calibration.
The stock physics hook applies a single combined step and turn request, restores
stock motion and reports displacement. After interpolation the first camera
callback finalizes one shared pose and independent eye masks. Each eye tests
its own movement for solid crossings. The eye shader masks rays that hit a
solid collision box before the near plane, leaving clear pixels unchanged.
The broad-phase query can include nearby shapes, but the shader uses exact
eye-relative bounds. Multiple shapes share a draw; a batch limit must never
discard geometry.
Only the artificial height offset eases; headset motion remains
direct. Collision shapes are reused within that observation, never across frames.

Controller support (gamepad mapping, GUI cursor navigation, radial menu, on-screen
keyboard, PromptFont glyphs, touch-as-mouse) lives in `VulkanStory.Game/Input`, not
in the SDL library. Analog movement is negotiated with the server: the
`vulkanstoryinput` companion mod provides it in the integrated single-player server
and optionally on dedicated servers. Servers without it get digital movement.

## Compatibility with other mods

| Mod rendering path | Behavior |
| --- | --- |
| Game `RenderAPI` | Routed through the ordinary Vulkan adapter |
| VulkanStory pass API | `VulkanStory.Game.ModRendering`: declared passes at fixed stages, named attachments, motion writers, lifetime-bound registration |
| Direct OpenGL / OpenTK, native GL, GL proc-address loaders | Supported operations use the shared compatibility bridge; detected unsupported operations are refused |

The `graphics-mod-compatibility` group hooks the game's mod loader. While the Vulkan
renderer is active, before an enabled third-party client code mod is loaded or
compiled, `ModGlUsage` scans its
assembly metadata with Cecil for direct GL calls and native graphics imports,
without executing it. A mod with unsupported operations is refused through the
game's own mod-loading error path, so dependency handling and the mod manager behave
normally. `.vulkanstory status` lists the decisions. The shared bridge routes its
supported GL operations into the Vulkan adapter; operations outside that capability
set require additional integration. A scan with no refused operations does not
establish compatibility for an arbitrary mod.

## Files and diagnostics

| Path | Contents |
| --- | --- |
| `<data>/ModConfig/vulkanstory.json` | Renderer settings |
| `<data>/ModConfig/vulkanstory-controllers.json` | Controller profiles |
| `<data>/ModConfig/gamecontrollerdb.txt` | Optional custom SDL controller mappings |
| `<data>/ModConfig/vulkanstory-ngx` | NGX data directory |
| `<game cache>/vulkanstory-vulkan` | Shader binaries and pipeline cache |
| `%LOCALAPPDATA%/VulkanStory/Logs/bootstrap-*.jsonl` | Native and managed bootstrap events |
| `<data>/Logs/client-main.log` | Runtime and provider messages |
| `%LOCALAPPDATA%/VulkanStory/Performance/<capture>/` | Trace, offline report, Speedscope data and process metrics |
