# Rendering

## The game-facing adapter

Vintage Story supplies scene content, visibility decisions and pass order through
its own per-draw path. Terrain, entities, particles, menus and post-processing
retain their game-side call order. Harmony routing redirects
graphics consumers into `GameGraphicsAdapter`. The adapter translates game
meshes, textures, programs, state and framebuffer operations into the renderer's
contracts. `VulkanDevice` owns the Vulkan objects and recording work.

The SDL window and device survive returning to the main menu. World references,
motion history and temporal history attach and detach when worlds change. This
separation avoids keeping a previous world's camera or entities alive through
process-level rendering objects.

```mermaid
flowchart TD
    Game[Game draw calls] --> Routes[Harmony graphics routes]
    Routes --> Adapter[GameGraphicsAdapter]
    Adapter --> Contracts[Texture, mesh, state and pass contracts]
    Contracts --> Device[VulkanDevice]
    Device --> Graph[Streaming frame graph]
    Graph --> Commands[Vulkan command buffers]
    Commands --> GPU[GPU queues]
    GPU --> Display[Swapchain or provider presenter]
```

## Frame order

The graph below is the logical image flow. Some effects have their own subpasses
and optional targets; it is not a promise that every box runs for every frame.

```mermaid
flowchart TD
    Input[Poll SDL input and capture frame policy] --> Shadow[Shadow passes]
    Shadow --> Scene[Opaque world, depth, normals and motion]
    Scene --> OIT[Transparency accumulation and revealage]
    OIT --> AO[SSAO or GTAO composition]
    AO --> Select{Reconstruction}
    Select --> TAA[Native TAA]
    Select --> SR[DLSS, FSR or XeSS]
    Select --> Scale[Ordinary scene or spatial scaling]
    TAA --> Post[Display-resolution post-processing]
    SR --> Post
    Scale --> Post
    Post --> Hudless[HUD-free scene]
    Hudless --> UI[Separate UI composition]
    UI --> Final[Final composition]
    Hudless --> FG[Frame-generation scene input]
    UI --> FG
    Scene --> FG
    Final --> Present{Presentation owner}
    FG --> Present
    Present --> Swapchain[Ordinary Vulkan presentation]
    Present --> Generated[Provider-controlled generated presentation]
```

World composition readiness prevents the loading screen from disappearing before
the first completed world frame. Frame-generation preparation can inspect current
inputs during a composition hold, but generation remains paused while the held
loading image is presented.

## Scene submission and occlusion

Gameplay scene content uses the game's per-draw path through `GameGraphicsAdapter`.
The game walks terrain pools and entity renderers, supplies visibility and draw
inputs, and VulkanStory records the corresponding Vulkan commands. Entity
skinning and warps remain in the vertex shaders. Native replacements and runtime
translated shaders use this same submission path.

Particles retain the game's CPU simulation, size/opacity/colour evolution and
instance-buffer production. Vertex shaders render particle geometry. CPU history
tracks each spawn's previous rendered transform and supplies it to the particle
vertex shaders for motion vectors.

`TerrainOcclusionCull` and `EntityOcclusionCull` add conservative CPU queries to
the game's main-camera visibility decisions. After opaque terrain, a compute pass
reduces its depth to maximum-depth tiles. Frame-slot readback supplies a CPU depth
pyramid with the captured view, projection and camera position. Queries expand
bounds for camera movement and keep uncertain cases visible. Shadows retain
their own visibility decisions. See [performance](performance.md#visibility-and-shadows).

## Compute passes

The renderer records compute work for these existing features:

| Feature | Compute work |
| --- | --- |
| PERF-03 occlusion | `occlusion/reduce.comp` reduces opaque terrain depth; frame-slot readback feeds the CPU depth pyramid and visibility queries |
| GTAO | Depth prefilter, visibility evaluation and edge-aware denoising |
| GL compatibility | Packed stencil-buffer transforms for scaled, mirrored and clipped blits |
| Provider inputs | FSR reactive/composition-mask extraction and clearing; XeSS input/output orientation conversion |

Reconstruction and frame-generation SDKs execute their own GPU work through the
provider integrations. World generation and chunk meshing use the game's CPU
paths; particle rendering uses CPU-produced instances and vertex shaders.
The device enables `shaderFloat64` only when available; none of these paths
requires it.

## Stereo rendering

OpenXR uses Multiview for compatible world draws with tracked poses and asymmetric
projections. Shared simulation, animation, particle ticks and other stock world
updates advance once per logical frame. Visibility and occlusion history remain
per eye. Different eye sizes and independent upscaler contexts do not disable
Multiview. Both eyes share completed shadow cascades in the same frame when
they use the same live depth target. Outside reused shadow stages, render
callbacks still run for the second eye with zero delta time; arbitrary mod side
effects need an explicit view-aware contract.

Scene presentation and overlays draw directly into each acquired eye, including
during per-eye replay. A reversed viewport keeps the result upright without a
finished-image copy. The main menu, world selection, and loading screens render
once into an offscreen texture at the game window's drawable resolution.
The headset projects that image and aspect ratio into both eye views.
The OpenXR panel starts upright at eye height, 2 m in front of the player, and
stays fixed in the room as the player turns. The panel is 2.5 m wide along
the arc.
The VR main menu draws the unlit curved panel and left-controller pointer against a solid light sky blue.
It does not initialize a world or open a save for scenery. The shared panel composer
draws the menu and tracked pointer directly into each acquired eye image.
A recoverable failure discards both eyes, cancels any held VR menu gesture, and logs
the panel, operation and renderer reason before retrying on the next frame.
There is no substitute XR layer.
When the OpenXR runtime supplies supported controller models, the interactive
menu also draws them at their tracked poses and uses the runtime's visibility
and animation for model parts, such as buttons, triggers, and thumbsticks.
The motion is visual only and does not change menu input. Missing assets or
tracking leave the panel and pointer usable.
Models are loaded from the runtime, not shipped.
Main Menu and Pause share the controller asset cache and GPU resource lifetime.
An invalid or unsupported asset is logged once and hides only that model; a
replacement can still load. Partial uploads are released, and renderer faults
surface separately from asset rejection.
Pointer input and controller visuals request separate samples. A menu can show
tracked controllers without enabling the pointer. The requests share one menu
action sync per frame; gaze sampling for foveation keeps its existing timing.
Passive loading and world frames without a menu do not request either sample.
On Steam Frame, the menu shows four small, closely spaced round battery
indicators near the tip of each grip when OpenXR provides a valid reading
for that hand. A high-resolution mask preserves the round edges at that size.
Unlit dots are nearly black; a single lit dot is muted red, and two or more
lit dots are muted green. Missing readings leave the grip unmarked.
The SteamVR dashboard's gamepad badge is not shown.

The pointer is hidden when its aim is untracked and on passive loading screens.
If the VR pointer owned the menu before the SteamVR dashboard opened, it returns
when tracked aim resumes without requiring controller movement.
Depth testing keeps the blue ray visible where it is in front of the panel.
The beam keeps a constant width and fades toward its tip, fading over a
shorter distance for nearby hits. A round blue dot with a dark rim marks the
intersection. It faces the viewer and scales with headset-to-hit distance to keep its apparent size
roughly constant. The ray and marker are not drawn into the desktop image.

An active world without completed output submits no layer unless the loading
transition still has a retained front-end image, which is projected into both eyes.
In gameplay the game anchors the first valid
heading and ignores head-center translation. Valid OpenXR LOCAL-space rotations
are applied from the first frame whose predicted display time reaches the
change time, even across a gap in tracking. The correction affects the game
camera and eye separation; the compositor receives the
original runtime poses. Late pose sampling remains planned. Stereo supports native TAA
and FXAA. Qualified upscalers follow the saved Image choice, with separate
contexts per eye. Native AA runs at the Recommended Eye Size.
Frame generation and vendor latency pacing remain inactive in VR.

Native TAA reconstructs the world before stock UI, HUD and Dialog Workspace
composition. Both eyes use one eight-sample jitter phase sequence; each applies
the offset in its own render pixels. Camera and object motion use each eye's
own previous unjittered view and matching model history. Equal-size eyes share
raster targets, not their resolved histories or finite sample windows.

Multiview shades each eye using its own gaze map where layered shading rates
are available. Otherwise one map preserves the finer rate on each axis for
both eyes. Without tracking, each eye uses its fixed center. A lost sample
keeps shared draws and that eye's effects at full rate. Layer insertion runs
at full rate so coverage, depth, G-buffer and motion reach the matching
eye's post-effects without spreading across edges.

History can carry forward only after Vulkan submits both finished eye images
and the XR runtime accepts the world projection at end-frame. This confirms
submission, not delivery to the headset. A missing eye, suppressed frame or
failed resolve invalidates the pair. A world, session, mode, camera cut or
incompatible projection/extent change restarts both at phase zero; ordinary
tracking motion does not. If a native TAA eye cannot resolve, that pair is
discarded and the next pair renders spatially before retrying TAA. A failed
upscaler instead restores native dimensions for both eyes, with fresh native
TAA history if available. If TAA isn't requested or can't be prepared for both eyes, both
use non-temporal rendering.

### VR V1 Medium Quality Profile

Use these pins only for the Windows x64 Vintage Story 1.22.7
acceptance profile. This is a per-control profile, not the game's global
**Medium** preset. `clientsettings.json` keys and quality-label mappings were
checked against the official library identified by
[`vs-1.22.7-win-x64.json`](../profiles/vs-1.22.7-win-x64.json); the numbers
without a Medium choice are explicit acceptance pins.

| Stock control | Setting |
| --- | --- |
| Shadow quality / smooth shadows | Medium (`shadowMapQuality=2`); `smoothShadows=true` |
| Screen-space ambient occlusion | Medium (`ssaoQuality=1`) |
| Native resolution / anti-aliasing | `ssaa=1.0`; `fxaa=true` |
| View distance / terrain LOD | `viewDistance=256` blocks; `lodBias=0.33`; `lodBiasFar=0.67` |
| Lighting / bloom / god rays | `maxDynamicLights=10`; `bloom=true`; `ambientBloomLevel=0.2`; `godRays=1` (on) |
| Clouds / waving foliage / liquid effects | `cloudRenderMode=1` (volumetric); `wavingStuff=true`; `liquidFoamAndShinyEffect=true` |
| Particles | `particleLevel=100`; `renderParticles=true`; `ambientParticles=true` |

For the VulkanStory acceptance profile, enable `OpenXr`, use `RenderScale=1.0`,
`AmbientOcclusion=vanilla`, and disable `Taa`, upscaling, frame generation,
and diagnostic views. Do not use dynamic resolution or application-side
foveation. Set `HandheldShadowTier=false`, `GodRaysSampleCap=false`,
`ShadowFarFoliage=false`, `EntityShadowCull=false`, `ParticleBudgets=false`,
`ParticleDistanceGate=false`, and `DroppedItemCull=false` to avoid substituting
reduced effects for the stock workload. At Medium, the ordinary path requests
4096×4096 for both shadow cascades. `HandheldShadowTier=true` instead uses
1024×1024 far and 2048×2048 near targets, compact depth if supported, and a
separate shader define; it does not qualify for this profile.

Record the effective settings and verify the effects in both eyes on the
acceptance run. Static settings and allocation policy do not verify the live
profile, post-processing path, headset mode, or frame delivery.

### Desktop presentation during OpenXR

While a real OpenXR session is running, the primary desktop window stays open
but stops refreshing. VulkanStory skips desktop-only dialog composition,
held-frame copies, and primary swapchain acquire, blit, and present. This also
applies to menus, loading, and frames without a headset submission. The headset
still uses its stock UI textures and retained loading panel. Desktop presentation
resumes when the session stops; non-XR and simulated XR are unchanged.

Timed OpenXR profiling reports the number of skipped desktop presents.
`StereoEndFrameToNextWait` measures app-thread elapsed time from completion of
stereo end-frame bookkeeping to entry into the next `xrWaitFrame`, including
auxiliary output and intervening loop work. Neither metric measures headset
delivery.

## Streaming frame graph

The renderer records passes in the order the imperative game calls arrive.
`PassDeclaration` names the framebuffer, color slots, sampled texture IDs,
transient slots and sampling policy. This is a streaming graph, not a scheduler
that rearranges the game's passes.

`ResourceStateTracker` tracks image usage; `BarrierBatcher` emits required
transitions. A render-target image must be in the appropriate attachment layout
while written and a shader-readable layout while sampled. Feedback sampling can
require a copy or scope split instead of reading a live writable attachment.

`FramePlan` reuses information from prior matching frames to choose load behavior.
The graph retains two plans because temporal history banks alternate. A cached
plan is used only while the recorded prefix matches; changing pass order or
attachments declines that optimization. Store operations stay conservative
because later uses are not yet known when a streaming pass opens.

Clears issued outside an open pass are deferred. If the next use attaches the
image, the clear can become a render-pass load clear. If another use touches it
first, a standalone clear is recorded. Declared mod passes participate in this
same tracking; they do not bypass synchronization.

## Shaders and pipelines

There are two shader paths:

| Path | Input | Compilation |
| --- | --- | --- |
| Native replacement | Maintained GLSL under `shaders/native` | Compiled offline into SPIR-V and packaged in `shaders-vk.pak` |
| Runtime program | Game shader source, compatible mod overrides, and renderer-owned GLSL (such as the menu projection) | Rewritten for Vulkan and compiled with shaderc at runtime |

The native pack contains an index, shader manifest and hashed blobs. A loose
`shaders-vk/` directory is a development fallback when the pack is absent.
`ShaderOverridePolicy` checks asset overrides before selecting a retained native
replacement. A changed asset is not silently treated as the original shader.

Programs, descriptor state, render-target formats and draw state determine
pipeline selection. Runtime shader binaries and the persistent Vulkan pipeline
cache live under `<game cache>/vulkanstory-vulkan`. Asynchronous pipeline creation
reduces synchronous compilation work in normal use; harness captures can request
synchronous creation for reproducible captures.

## Resource ownership and GPU completion

CPU disposal and GPU completion are separate events. A mesh or image that is no
longer referenced by game code may still be referenced by submitted commands.
VulkanStory defers destruction until those commands finish.

`FrameTimeline` owns graphics and transfer timeline semaphores. Values are reserved
before recording and marked submitted only after an accepted submission. Waits
are bounded by submitted values so the renderer does not wait for a value that
no queue will signal. Swapchain presentation uses binary semaphores separately.

```mermaid
sequenceDiagram
    participant CPU
    participant Retire as Retirement queue
    participant GPU
    CPU->>CPU: Reserve frame value N
    CPU->>GPU: Submit commands, signal N
    CPU->>Retire: Release resource used by N
    Retire->>GPU: Observe completed timeline
    GPU-->>Retire: Completed value reaches N
    Retire->>Retire: Destroy resource
```

VMA handles allocation and suballocation through `VulkanStoryVma`. The renderer
keeps purpose/type pool policy, staging behavior, provider headroom and heap
budget checks. Common frame targets, desktop TAA sample banks and possible GTAO
workspace reserve capacity before competing geometry allocations grow. For XR,
reserve each distinct raster target set before allocating either; equal eye
extents share one set and are counted once. For vendor reconstruction reserve
the HDR primary, motion and full-size composite plus each eye's prepared motion
and output. Only a layered primary needs standalone SDK color and depth copies.
With XR TAA, reserve primary motion,
quad motion with depth and sharpen once per raster set, but two history targets
per eye. Drop temporal estimates and credits together on stereo fallback that
disables TAA allocations. Sum the outstanding estimates after
crediting live allocations against their own set, not against the other eye's
estimate. Framebuffer rebuilds retire the old sets before replacing their
size-dependent targets.

These mechanisms describe ownership, not a claim that all memory defects are
resolved. Reported framebuffer allocation stalls and resource growth remain
tracked in the roadmap.

## Temporal inputs and coordinate conventions

`GameTemporalOwner` and `TemporalFrameState` capture camera and history state for
one real frame. `TemporalProviderFrame` carries jitter in render pixels, reset,
frame duration, camera planes and FOV, world camera position and the inverse view.
Providers receive this explicit snapshot rather than reading unrelated globals.

Motion is `previousPixel - currentPixel`, in render pixels, from unjittered
projections. World and first-person hand projections have distinct history.
Object, instance, held-item, particle and liquid producers supplement camera
reprojection for moving content. Sky motion has its own pass.

The motion-writer texture contains:

| Channel | Meaning |
| --- | --- |
| R/G | Previous minus current pixel position |
| B | Reactive amount in 0–1 |
| A | Writer depth, including the draw's depth offset |

Provider adapters convert motion layout, orientation and camera conventions where
needed. For example, Streamline input images are flipped into presentation
orientation; its motion and jitter signs are converted with the images. A provider
must not consume depth from one orientation and motion from another.

Frame identity, input extent and reset state must agree. Resize, world changes,
provider transitions and gaps in valid producers invalidate history. Missing
current inputs are not replaced with tags from a preceding world frame.

## Native TAA

The native TAA implementation uses a finite sample window. Two alternating banks
transport seven preceding scene/glow samples; the current frame supplies the
eighth sample. Resolved output history is not fed back as a cached input sample.
This keeps the history window distinct from a recursive blend of prior outputs.

```mermaid
flowchart LR
    Current[Current color, glow, depth and motion] --> Transport[Reproject and validate old samples]
    Old[Previous sample bank] --> Transport
    Transport --> New[New sample bank and valid sample count]
    Current --> Resolve[Resolve finite sample window]
    New --> Resolve
    Resolve --> Sharpen[Optional sharpening]
    Sharpen --> Output[Scene output]
    New -. next real frame .-> Old
```

Reprojection uses the inverse current jittered world view-projection and the
previous unjittered projection. Depth, motion and count data decide whether
history remains usable. First use, missing targets, a camera mismatch or an
invalid temporal window causes reset or refusal. `TaaReadiness` records why the
resolve did not run.

`TaaSharpness` controls the subsequent sharpen pass. `TaaMipBias` controls the
extra terrain texture bias. `TaaDebugView` selects diagnostic output. Native TAA
is selected only when an active vendor reconstruction path does not own temporal
reconstruction. The game FXAA path is suppressed when the effective temporal
pipeline owns that work.

## GTAO

GTAO estimates ambient visibility from scene depth and normals. It does not trace
world geometry or replace direct lights and shadow maps.

1. Prefilter the primary depth into five view-space depth levels.
2. Evaluate the visibility term and packed edge information.
3. Denoise with edge-aware passes.
4. Multiply visibility into the scene, with composition handling water, fog and
   transparency attenuation.

```mermaid
flowchart LR
    Depth[Primary depth] --> Mips[Five-level depth prefilter]
    Mips --> Main[GTAO visibility and edges]
    Normals[View-space normals] --> Main
    Noise[Hilbert sampling lookup] --> Main
    Main --> Denoise[Edge-aware denoise]
    Denoise --> Compose[Scene AO composition]
    Compose --> Temporal[Temporal reconstruction]
```

The visibility output is at render resolution. Sky and hand-view pixels have
visibility 1, so AO does not darken them. Low/medium/high/ultra select GTAO presets;
the game's AO and post-processing policy still controls whether the stage exists.
Allocation or program failure is reported instead of pretending GTAO ran.

## Upscaling backends

All reconstruction providers implement `IUpscalerBackend`: announce device
requirements, bring up against the selected device, plan input/output dimensions,
evaluate matching frame inputs, retire feature resources, and shut down.

| Setting | Backend | Main integration |
| --- | --- | --- |
| `dlss` | NVIDIA NGX | Vulkan resources through the NGX bridge |
| `fsr3` | FidelityFX FSR 3.1 | Vulkan reconstruction |
| `fsr4` | FidelityFX FSR 4 | DX12 runtime with Vulkan shared images/fences |
| `xess` | Intel XeSS | Vulkan reconstruction |

Providers prepare requirements before device creation. Later selection changes
replace plan-dependent resources and reset history; the window is not recreated
just to switch reconstruction providers. A missing runtime or unsupported feature
marks that provider unavailable. The requested setting remains distinct from the
effective plan, render scale and refusal reason.

The upscaler plan determines render width/height from output dimensions and
quality. Input color, depth, motion and optional transparency revealage belong
to the same real frame. The output is display-resolution color. Quality labels
are interpreted by the backend; do not assume every SDK uses identical ratios.

## Frame generation and presentation

Frame generation consumes a completed HUD-free scene, separate UI, depth, motion
and current camera data. `RuntimeFrameGeneration` supplies those inputs and
settings to ReScaleFrame's `FrameGenerationSession`, which owns provider selection
and per-frame eligibility. VulkanStory supplies resource/presentation operations;
ReScaleFrame and its native bridges own SDK execution.

| Provider | Presentation path |
| --- | --- |
| DLSS-G | Streamline swapchain integration and tagged inputs |
| FSR 3 FG | FidelityFX proxy, or direct presentation when proxy queues are unavailable |
| XeSS-FG | DX12 presentation with Vulkan image/fence interop |

Only one presentation owner and pacing authority can control a frame. FSR 4
reconstruction and XeSS-FG use shared NT image handles and cross-API fences; both
sides must retain resources until the consumer has completed.

```mermaid
stateDiagram-v2
    [*] --> Off
    Off --> Waiting: Provider selected
    Waiting --> Ready: Current camera, motion, scene and presenter ready
    Ready --> Waiting: Menu, pause, resize or missing inputs
    Ready --> Waiting: Composition hold
    Waiting --> Failed: Provider unavailable or checked failure
    Ready --> Failed: Provider failure
    Ready --> Off: Off selected
    Waiting --> Off: Off selected
    Failed --> Waiting: Different provider selected
```

`PreparedThisFrame` means inputs passed preparation. It does not prove that the
SDK generated images or that the monitor displayed them. Configured output
multiplier is also separate from observed presentation counters. FSR 3's Vulkan
path supports 2×; DLSS-G and XeSS-FG consult their reported capabilities for
generated-image limits. The settings range of 2–6 is a request, not a guarantee.

```mermaid
flowchart LR
    A[Real frame A] --> G[Interpolated presentation image]
    G --> B[Real frame B]
    A -. simulation and input update .-> B
```

This illustrates 2× presentation. It adds no intermediate simulation tick.
Generating more images therefore cannot repair an unstable real-frame cadence.

## Latency and frame pacing

The latency integrations include Streamline Reflex/PCL, AMD Anti-Lag and XeLL.
Input, simulation, rendering and presentation markers describe stages of the
same real frame. SDK sleep and ordinary limiting must respect the selected
presentation owner; independently sleeping several subsystems would distort
cadence and latency.

`LowLatencyMode` requests off/on/boost. The active provider decides what that
request means on the available runtime. PCL markers describe timing; they do not
by themselves imply interpolation is active. VSync and frame caps remain part
of captured frame policy and can affect whether a presenter is ready.

## Source map

| Topic | Source |
| --- | --- |
| Game frame/session | [GameRenderSession](../src/VulkanStory.Game/GameRenderSession.cs) and its partial files |
| Scene submission | [Mesh routing](../src/VulkanStory.Game/MeshConsumerPatches.cs), [mesh recording](../src/VulkanStory.Render.Vulkan/Core/MeshManager.cs) |
| Occlusion | [Game capture and source](../src/VulkanStory.Game/GameRenderSession.Occlusion.cs), [depth reduction and CPU pyramid](../src/VulkanStory.Render.Vulkan/Culling/OcclusionDepth.cs) |
| Stereo | [Per-eye replay](../src/VulkanStory.Game/GameRenderSession.OpenXr.cs), [shared world updates](../src/VulkanStory.Game/OpenXrConsumerPatches.cs) |
| Temporal state | [TemporalFrameState](../src/VulkanStory.Game/TemporalFrameState.cs), [TemporalProviderFrame](../sdk/rescaleframe/runtime/managed/ReScaleFrame.Contracts/TemporalProviderFrame.cs) |
| TAA | [TAA resolve](../src/VulkanStory.Game/GameGraphicsAdapter.Taa.cs), [sample banks](../src/VulkanStory.Game/GameGraphicsAdapter.TaaFir.cs) |
| AO | [GtaoRenderer](../src/VulkanStory.Render.Vulkan/AmbientOcclusion/GtaoRenderer.cs) |
| Pass tracking | [FrameGraph](../src/VulkanStory.Render.Vulkan/Graph/FrameGraph.cs) |
| Reconstruction contract | [IUpscalerBackend](../sdk/rescaleframe/runtime/managed/ReScaleFrame.Vulkan/Upscale/IUpscalerBackend.cs) |
| Generation policy | [RuntimeFrameGeneration](../src/VulkanStory.Game/RuntimeFrameGeneration.cs) |
| GPU lifetime | [FrameTimeline](../src/VulkanStory.Render.Vulkan/Frame/FrameTimeline.cs) |

The [architecture](architecture.md) covers process startup and routing; the
[mod integration guide](mod-integration.md) covers third-party renderers.
