# Settings reference

Renderer settings are stored at `<data>/ModConfig/vulkanstory.json`.
SDL gamepad profiles are separate, in `vulkanstory-controllers.json`; their
processing is described in [window and controllers](window-and-input.md).

Defaults below are the `RendererSettings` source defaults for a missing property.
Existing player settings are retained. A default value does not establish that
the requested provider or feature is available on the selected device.

## Applying settings

```mermaid
flowchart LR
    UI[Options or chat command] --> Draft[Validated settings snapshot]
    Draft --> Queue[Runtime control queue]
    Queue --> Owner[Entry-thread application]
    Owner --> Simple[Live input, pacing or performance policy]
    Owner --> Rebuild[Provider retirement and target rebuild when needed]
    Draft --> Save[Save to ModConfig]
```

The UI uses a draft with preview. Save persists the selected values; Cancel
restores the prior preview. Commands edit typed properties and call the runtime's
apply/persist callback. Numeric normalization rejects nonfinite input or clamps
values to supported ranges, depending on the entry point.

| Change | Takes effect |
| --- | --- |
| `Enabled`, `NativeShaders`, `Streamline`, `OpenXr`, `OpenXrSubmitReprojectionData`, `OpenXrFoveation` | Next game launch |
| `OpenXrFoveatedGodRays` | Live while OpenXR foveation is active |
| VR crosshair and HUD position settings | Live in VR |
| `ParallelChunkReads` | Next world load |
| Reconstruction provider/quality, DLSS model preset, render scale, TAA/AO | Live; may rebuild targets and reset history |
| Generation provider | Live; resets previous presentation/provider state |
| Generation multiplier | Live, bounded by active SDK capability |
| Input, FPS counter and latency policy | Live |
| Performance switches and distances | Live policy reads; world-created pools remain owned by that world |
| `WorldgenWorkers` | Live admission policy using the existing world pool |

Changing restart settings writes the next-launch request. It does not recreate the
process runtime immediately. Changing a performance switch generally retains
installed hooks and changes the path they choose, allowing a return to the
ordinary behavior without repeatedly patching methods.

Native and translated shaders use the same game-driven per-draw submission path.
`TerrainOcclusionCull` and `EntityOcclusionCull` query a CPU depth pyramid captured
from opaque terrain through GPU reduction and readback. Stereo keeps separate
occlusion histories for each eye.

## Choices

**Steam Frame inputs** in **VR → Controller Layouts** include D-pad directions,
grip pressure, separate grip and trigger clicks, capacitive touches and System
buttons. These additional inputs start unassigned. SteamVR can reserve System
controls; the live editor only offers inputs reported by the runtime. Use the
control list for touch signals and separate clicks. **Press a control** ignores
resting fingers and prefers pressure when a click and pressure arrive together.
Touch, pressure and click can fire together if mapped to different actions.
The editor groups controls by family. Relative assignments show which physical
control they currently use. Swapping sticks or changing Primary Hand updates
that resolution without rewriting the saved assignment.
Use **Add modifier** for a two-button shortcut. Before confirming, review both
direct replacements and assignments that would stop working indirectly.
Indirectly affected assignments stay saved. Snap turning accepts one waiting
turn while a turn is in progress. A third push while both are occupied is ignored.

In non-modal world dialogs, assigned shortcuts can open other dialogs, drop
items, switch hotbar slots, open the handbook for a selection, start chat or
toggle the minimap. The game handles the current keyboard mappings. Menu
bindings take priority. A conditional override does not remove the gameplay
assignment. **Game hotkey unavailable** means the action needs a keyboard
binding in the game's controls. The VR assignment stays saved.
Actions without VR handling cannot be newly assigned. Hold
Shift-click or Ctrl-click while pointing and clicking a slot. Middle click
uses the same pointer as primary and secondary clicks. Confirm and Back send
Enter and Escape respectively.

**Enable VR** on the **VR** tab enables headset stereo. Connect the
headset to the selected PC OpenXR runtime before restarting the game. VR renders
two eye views with tracked head position/orientation and the runtime's eye FOVs.
Compatible world draws use Multiview. Other draws replay per eye, while shared
stock world updates advance once per frame. Eligible shadow cascades are shared
between the eyes.
Eye resolution comes from the runtime's recommendations and is independent of
desktop resizing or minimization. The stock HUD and in-world dialogs appear in
the headset. The main menu, world selection, and loading screens use a curved
stereo panel. The desktop window stays open but does not refresh while a real
OpenXR session is running.
In standing single-player VR, walk and use the movement stick together.
By default, forward follows the controller supplying movement, not the
Primary Hand. Enable **Use Player Facing for movement** to steer with your
body instead. Keyboard, mouse and ordinary controllers remain available.
Supported VR menus accept the Menu Pointer from either Primary Hand. The
pointing trigger or select button remains reserved for clicking while the
pointer owns input. Both RGBA and
BGRA sRGB runtimes are supported.

The **VR** tab groups settings under **Headset**, **Live adjustments**, **World map**, **Panels and
controls**, and **Items and previews**. Passive chat is centered above the
hotbar and is 1.5 times its previous size. It tilts toward neutral eye level,
and its visibility does not depend on the hotbar. The minimap is centered
just below the hotbar's lower edge on a horizontal base, with terrain relief and 3D pins rising
from it. The fixed frame stays below the hotbar while the map and pins rotate
with your character's heading, keeping your arrow pointed forward. The view
is cropped to keep the corners filled as it turns. Head movement doesn't
rotate the map, and the full map and desktop minimap stay unchanged.
It fades with the hotbar when the stock minimap is enabled. Both panels
move with the hotbar; the old independent placement settings are ignored.
Interactive chat and the full map do not move with the hotbar.
Block Aim Prompts are centered over the selected block's top, independent of
where the cursor hits it. They face the headset's position: upright through
35 degrees of viewing elevation, tilted 45 degrees above that, and flat from
60 degrees. Turning your head in
place does not move or rotate them. Block action hints do not fade based on headset
direction. Desktop mouse hover over the hotbar does not show
an item description in the headset.
**HUD distance** moves the 90 cm-wide hotbar row from 10 to 80 cm forward
(default 30 cm), keeping its center
about 65 cm below eye level and its curvature unchanged. The curved HUD faces neutral
eye level; its position and tilt are fixed relative to the character, not the
live head pose. The hotbar uses the shared panel
thickness and recession settings. The meters and flat stock icons sit on the
same curved surface as the row. **Inventory item lift** does not affect the
hotbar. Looking at the hotbar, survival meters, or an enabled minimap reveals
the shared HUD over 100 ms. When you look away from all of them,
it waits two seconds, then fades out over 150 ms. Looking back restarts the delay.
It uses eye tracking when available and headset direction otherwise. Pause
hides the HUD immediately. **Panel thickness** sets the depth of
the shaded edges behind the panel artwork; it does not move the pointer
surface. **3D map and elevation cache** turns relief and capture on or off
together without deleting recorded heights. **Terrain relief** sets the vertical
scale from 10 to 40 cm (default 10 cm). Existing settings below 10 cm clamp to
10 cm; use the 3D map and elevation cache switch to turn relief off.
**High resolution map mesh (experimental)** uses a 192×192 mesh instead of
96×96 where the panel layout allows it. It is off by default and does not
change the height texture resolution.

FXAA and built-in TAA are available in VR. VR follows `Upscaler` and
`UpscalerQuality` for both eyes; Native AA keeps the recommended dimensions.
Frame generation and vendor latency pacing are inactive in VR; their saved desktop requests are
retained. The OpenXR runtime owns headset frame pacing; no primary desktop
swapchain image is acquired while the real session runs.
While the OpenXR session is running, the Graphics page's Max FPS slider shows
Unlimited and does not change the saved desktop limit. In 2D the slider and
frame limiter use the player's saved setting.
Headset loss or missing tracking submits no
scene layer; runtime session exit returns to desktop presentation.

**Submit reprojection data** under **Headset** takes effect after restart. It sends valid per-eye
depth, player movement and motion vectors where supported. It is off by default.
Status reports the last submitted inputs, not whether the headset used them.
The runtime controls refresh rate, throttling and Motion Smoothing independently.
No frame limit is required. Existing `OpenXrHalfRate` preferences carry over
to `OpenXrSubmitReprojectionData` on the next save.

Foveation is on by default in OpenXR. To disable it, turn off **Foveated rendering**
on the **VR** tab and restart the game. With OpenXR eye tracking,
the rings follow gaze; without it, they are fixed at each eye image's center.
On Steam Frame, enable eye tracking and allow Steam Link to share eye tracking
with PC applications. This is separate from foveated streaming.
Opaque and transparent world draws and raster post-processing
(including SSAO, bloom, god rays, and final composition) use 1x1 shading around
gaze and progressively coarser rates (1x2/2x1, 2x2, 2x4/4x2, then 4x4) away
from it. The ring boundaries are 15%, 23%, 32%, and 43% of the shorter target
dimension, measured from gaze to the nearest point of each tile. Eye resolution is
unchanged. If the GPU lacks the required rates or an eye temporarily loses
tracking, the affected eye stays at 1x1. Shadow maps, depth-only
targets, luma/FXAA inputs, lookup textures, compute work, exact copies, UI, and
desktop output are not foveated.
Gaze is not logged.

OpenXR foveation also combines pairs of god-ray samples in the outer ring by
default, without changing the eye resolution or the god-ray buffer size. It
uses the same per-eye gaze or fixed center as VRS, keeps a guard band at the
ring boundary, and uses the ordinary taps at texture edges or when foveation
is inactive. To keep global VRS but disable this optimization, turn off
**Reduce peripheral god-ray samples** on the **VR** tab. This does not change
`GodRaysSampleCap`.

| Property | Values |
| --- | --- |
| `Upscaler` | `off`, `dlss`, `xess`, `fsr3`, `fsr4` |
| `UpscalerQuality` | `dlaa`, `quality`, `balanced`, `performance`, `ultraperformance` |
| XeSS quality additions | `ultraqualityplus`, `ultraquality` |
| `DlssPreset` | `default`, `j`, `k`, `l`, `m` |
| `FrameGeneration` | `off`, `dlss`, `xess`, `fsr3` |
| `LowLatencyMode` | `off`, `on`, `boost` |
| `AmbientOcclusion` | `auto`, `vanilla`, `gtao` |
| `AmbientOcclusionPreset` | `low`, `medium`, `high`, `ultra` |
| `WorldgenWorkers` | `auto`, `off`, `1`, `2`, `3` |

`dlaa` is displayed as Native AA. Quality choices are interpreted by the selected
backend. `fsr3` is the settings identifier for FSR 3.1 reconstruction; generation
has its own independent provider property.

Upscaler, quality, frame-generation provider and multiplier use dropdowns.
Unavailable choices remain visible in grey and cannot be selected. XeSS-only
quality choices are grey for other providers. Multiplier limits follow SDK
reports as they become available; FSR 3 FG supports 2x.

The DLSS preset selector appears when DLSS reconstruction is selected. Default
uses the runtime's model choice; J, K, L and M request the corresponding NGX model
hint. Changing it retires the old feature and applies the hint on the next DLSS
feature without restarting. Save retains it and Cancel restores the previous hint.

## Numeric ranges

| Property | Range | Default | Unit |
| --- | --- | --- | --- |
| `RenderScale` | 0.25–1 | 1 | Fraction of each output dimension |
| `VrMapHeightCm` | 10–40 | 10 | Centimeters of terrain relief scale |
| `VrHudDistanceCm` | 10–80 | 30 | Centimeters forward to the hotbar row, which anchors chat and the minimap |
| `TaaSharpness` | 0–1 | 0.2 | Sharpen strength |
| `TaaMipBias` | -2–0 | -0.5 | Extra terrain mip bias |
| `UpscalerLodBiasOffset` | 0–1 | 1 | Strength of provider LOD bias |
| `FrameGenerationMultiplier` | 2–6 | 2 | Requested total output images per real frame |
| `EntityShadowDistance` | 16–256 | 80 | Blocks, horizontal distance |
| `DroppedItemDistance` | 16–256 | 64 | Blocks, horizontal distance |
| `ChiselLodDistance` | 16–256 | 48 | Blocks |
| `ParticleQuantityPercent` | 0–100 | 50 | Requested spawn quantity percentage |
| `ParticleSpawnLimit` | 0–4096 | 256 | Particles per spawn call; 0 disables this limit |
| `ParticlePoolLimit` | 0–65536 | 8192 | Living particles per configurable pool; 0 disables this limit |
| `TaaDebugView` | Nonnegative integer | 0 | Diagnostic view index |

Generation multipliers remain requests: FSR 3's path is 2×; other providers query
their actual limits. An active reconstruction plan overrides ordinary render
scale. GTAO also depends on the game's AO quality and compatible scene shaders.

## Command examples

```text
.vulkanstory set Upscaler xess
.vulkanstory set UpscalerQuality quality
.vulkanstory set DlssPreset k
.vulkanstory set FrameGeneration xess
.vulkanstory set FrameGenerationMultiplier 2
.vulkanstory set AmbientOcclusion gtao
.vulkanstory set AmbientOcclusionPreset medium
.vulkanstory set ParticleQuantityPercent 75
.vulkanstory set TerrainOcclusionCull false
.vulkanstory status
```

Use the Options UI to inspect availability and save previews. A JSON property
alone records the request; `.vulkanstory status` describes the runtime result.
Do not edit the settings file concurrently with an open dialog that may save over
it. Editing while the game is closed avoids that conflict.

## Complete property inventory

The descriptions and defaults below follow the declarations in
[RendererSettings.cs](../src/VulkanStory.Game/RendererSettings.cs). Supported
choice and range definitions live in
[RendererChoices.cs](../src/Shared/RendererChoices.cs).

| Property | Type | Default | Behavior |
| --- | --- | --- | --- |
| `Enabled` | bool | `true` | Whether early startup should create the Vulkan/SDL session; disabling takes effect at the next launch. |
| `OpenXr` | bool | `false` | Enables the initial OpenXR headset stereo path on the next launch. |
| `VrRightPrimaryHand` | bool | `false` | Live pointing and aim selection. Off uses the left hand. Primary and secondary world actions default to **Primary Trigger** and **Secondary Trigger**, which follow handedness. Explicit **Left Trigger** and **Right Trigger** assignments stay fixed and take priority on conflict. |
| `VrControllerLayouts` | object | `null` | Live OpenXR assignments by interaction profile. Under **VR → Controller Layouts → Common**, Y toggles Inventory, Left Menu toggles Pause and Right Menu toggles World map during gameplay where supported. For dialog toggles, release and press the assigned button again while that dialog is in front. Menu clicks take priority over conflicting shortcuts. On Steam Frame, Left Menu is the View button. Touch exposes only Left Menu; Simple Controller exposes both Menu buttons but no Y. Existing assignments take priority; cleared commands stay unbound. **Movement Stick Click** and **Turning Stick Click** follow their assigned sticks. **Left Stick Click** and **Right Stick Click** stay fixed. Sprint defaults to Movement Stick Click: click while moving to sprint, click again or center the stick to stop. Other buttons, including the X fallback when no click is available, use hold-to-sprint. Turning Stick Click starts unassigned. |
| `VrPlayerFacing` | bool | `false` | Horizontal movement direction: Controller Facing (`false`) follows the movement hand; Player Facing (`true`) follows the body. While swimming or flying in unrestricted Creative mode, forward and backward joystick travel follow the headset's up/down angle. Strafing stays horizontal. While gliding, looking up or down affects lift and speed even with the stick centered. |
| `VrLeanDistanceCm` | float | `20` | Temporary tuning slider (0–40 cm). How far you can lean with feet planted, not an offset while walking. |
| `VrSneakEnterCm` | float | `20` | Drop below your standing height to start sneaking (5–60 cm). |
| `VrSneakReleaseCm` | float | `10` | Rise to within this distance of standing to stop physical sneak (1–59 cm, always at least 1 cm below Enter sneak). Holding sneak keeps it active. The border follows game sneak. The added eye-height offset eases over 125 ms without delaying physical head movement. |
| `OpenXrSubmitReprojectionData` | bool | `false` | Submit supported reprojection data from the next launch. |
| `OpenXrFoveation` | bool | `true` | Enables OpenXR foveation on the next launch; uses fixed rings when eye tracking is unavailable. |
| `OpenXrFoveatedGodRays` | bool | `true` | Reduces god-ray taps in the outer ring while OpenXR foveation is active. |
| `VrMapRelief` | bool | `true` | Enables the 3D world map and elevation capture in OpenXR. |
| `VrHighResolutionMapMesh` | bool | `false` | Uses the experimental 192×192 world-anchored mesh instead of 96×96. |
| `VrShowCrosshair` | bool | `false` | **VR → Panels and controls → Show VR crosshair** displays the reticle at the gameplay aim point. Aim Prompts, the stock block outline, and the desktop crosshair are unaffected. |
| `VrMapHeightCm` | float | `10f` | Terrain relief scale in centimeters, clamped to 10 through 40. |
| `VrHudDistanceCm` | float | `30f` | Moves the hotbar, passive chat, and minimap together, clamped to 10 through 80 cm forward to the hotbar row. |
| `RenderScale` | float | `1f` | Requested ordinary render fraction, normalized to 0.25 through 1; an active SR plan supplies its own scale. |
| `Taa` | bool | `false` | Requests native TAA when SR does not replace it and session readiness permits it. |
| `TaaSharpness` | float | `.2f` | Native TAA sharpening strength, normalized to zero through one. |
| `TaaMipBias` | float | `-.5f` | Additional native TAA terrain mip bias, normalized to -2 through zero. |
| `TaaDebugView` | int | `0` | Nonnegative native TAA diagnostic view index. |
| `TaaJitterDev` | bool | `false` | Development option requesting the temporal jitter window independently of the normal TAA/SR selection. |
| `Upscaler` | string | `"off"` | Requested SR provider identifier; effective availability is tracked separately by RendererSettingsState. |
| `UpscalerQuality` | string | `"quality"` | Requested SR quality identifier; allowed names are normalized against the requested provider. |
| `DlssPreset` | string | `"default"` | NGX reconstruction model hint, applied when the DLSS feature is created. |
| `UpscalerLodBiasOffset` | float | `1f` | Requested blend between provider-recommended and ordinary terrain mip bias, normalized to zero through one. |
| `FrameGeneration` | string | `"off"` | Requested FG provider identifier; per-frame eligibility and effective activation are tracked separately. |
| `FrameGenerationMultiplier` | int | `2` | Requested total output multiplier, normalized to 2 through 6; actual provider limits may be lower. |
| `ShowFpsCounter` | bool | `false` | Displays sampled real/generated presentation-counter rates in the game UI. |
| `LowLatencyMode` | string | `"on"` | Requested latency policy identifier: off, on or boost; the active provider owns pacing. |
| `AmbientOcclusion` | string | `"auto"` | Requested AO policy: auto, vanilla or gtao. |
| `AmbientOcclusionPreset` | string | `"medium"` | Requested GTAO quality preset: low, medium, high or ultra. |
| `AmbientOcclusionDebugView` | bool | `false` | Requests an AO diagnostic output instead of ordinary final shading where supported. |
| `GodRaysSampleCap` | bool | `false` | Enables the retained reduced god-rays sample policy. |
| `HandheldShadowTier` | bool | `false` | Requests the retained reduced shadow allocation/shader policy. |
| `NativeShaders` | bool | `true` | Enables compatible precompiled native shader paths; asset overrides may decline individual programs. |
| `Streamline` | bool | `true` | Requests Streamline initialization for supported NVIDIA latency/frame-generation features. |
| `ControllerEnabled` | bool | `true` | Enables controller polling and session game/UI bindings. |
| `TouchEnabled` | bool | `true` | Enables session touch-to-mouse handling. |
| `ShadowFarFoliage` | bool | `true` | Skips foliage (BlendNoCull terrain) in the far shadow cascade. |
| `EntityShadowCull` | bool | `true` | Skips entity shadows beyond EntityShadowDistance blocks. |
| `EntityShadowDistance` | int | `80` | Horizontal entity shadow distance in blocks. |
| `UploadQueueSortSkip` | bool | `true` | Skips re-sorting the chunk upload queue while nothing that orders it changed. |
| `AnimationLinqFree` | bool | `true` | Replaces the per-entity LINQ collision-box animation check with an allocation-free loop. |
| `FallingBlockMeshFix` | bool | `true` | Fixes the falling-block mesh buffer reuse and duplicate upload. |
| `MeshPartPool` | bool | `true` | Recycles the custom attribute parts of tessellated chunk meshes. |
| `ParticleDistanceGate` | bool | `true` | Skips particle spawns whose emitter lies beyond the view distance. |
| `ParticleBudgets` | bool | `true` | Applies live density, burst and resident limits to configurable client particles. |
| `ParticleQuantityPercent` | int | `50` | Percentage of the requested particle quantity, including fractional-count sampling. |
| `ParticleSpawnLimit` | int | `256` | Maximum particles per spawn call; zero disables this limit. |
| `ParticlePoolLimit` | int | `8192` | Maximum living configurable particles in each client pool; zero disables this limit. |
| `EarlyItemMerge` | bool | `true` | Merges settled matching dropped stacks sooner in the integrated server. |
| `DroppedItemCull` | bool | `true` | Skips drawing dropped items beyond DroppedItemDistance blocks. |
| `DroppedItemDistance` | int | `64` | Horizontal dropped-item draw distance in blocks. |
| `OutfitShapeCache` | bool | `true` | Caches assembled villager/trader outfit shapes and texture sets, and pre-inserts outfit textures gradually after world load. |
| `ChunkVisibilityWalk` | bool | `true` | Walks the occlusion culler's own rays from a precomputed shared tree instead of recomputing each ray. |
| `TerrainOcclusionCull` | bool | `true` | Leaves terrain chunk parts hidden behind opaque terrain out of main-camera draws using a CPU depth pyramid from recent GPU depth reduction/readback, per eye in stereo. |
| `EntityOcclusionCull` | bool | `true` | Skips render preparation and draws of entities hidden behind opaque terrain using the same CPU occlusion depth, per eye in stereo. |
| `ParallelChunkReads` | bool | `true` | Reads a chunk column's raw chunk data in parallel in singleplayer; applies at the next world load. |
| `WorldgenWorkers` | string | `"auto"` | Live singleplayer worldgen worker policy: off, auto, 1, 2 or 3. |
| `GuiItemRenderInfoReuse` | bool | `true` | Reuses render-info scratch objects only inside synchronous GUI item rendering. |
| `WeatherWindSampleCache` | bool | `true` | Caches wind samples for at most 50 ms while smoothing continues every frame. |
| `BfsChunkVisibility` | bool | `true` | Uses a face-connectivity flood instead of the ray tree for chunk visibility. |
| `AnimatedBlockLod` | bool | `true` | Staggers distant animated-block evaluation while retaining accumulated animation time. |
| `DynamicLightScanCache` | bool | `true` | Bounds dynamic-light membership scans to 100 ms with movement and population invalidation. |
| `NearestLightSelection` | bool | `true` | Selects the nearest dynamic lights without allocating a LINQ sort. |
| `EntityRetessellationBudget` | bool | `true` | Spreads existing entity shape rebuilds across frames with an eight-frame maximum deferral. |
| `PathfindingNodePool` | bool | `true` | Reuses temporary pathfinding nodes while keeping returned paths independent of later searches. |
| `EntityLightBatch` | bool | `true` | Batches visible entity light reads by chunk under the game's original chunk lock. |
| `SimdFrustumTests` | bool | `true` | Evaluates frustum planes in SIMD vectors with the game's original precision and LOD thresholds. |
| `OutfitAnimatorCache` | bool | `true` | Caches outfit pose layouts with separate mutable pose graphs for each entity. |
| `ParallelTerrainGeneration` | bool | `true` | Allows idle worldgen workers to generate Terrain columns with independent generator workspaces. |
| `PhysicsCollectionReuse` | bool | `true` | Reuses physics client lists only when queued readers have released them. |
| `PhysicsActivationBatch` | bool | `true` | Reserves activation-list capacity in one batch; all entities still activate in the original tick. |
| `ChiselMeshLod` | bool | `true` | Uses a majority-material proxy for distant chisel geometry while retaining full geometry for live toggles. |
| `ChiselLodDistance` | int | `48` | Distance in blocks at which chisel chunk parts switch to the proxy. |
| `WorldMapPageCache` | bool | `true` | Caches world-map pages on disk and renders resident pages with a Vulkan array texture. |
| `OcclusionStorageReuse` | bool | `true` | Reuses CPU occlusion depth and hierarchy storage without changing visibility tests. |
| `TranslationLookupCache` | bool | `true` | Caches raw translation resolution with language reload invalidation; formatting remains live. |
| `AudioDecodeBufferReuse` | bool | `true` | Uses pooled PCM segments in the original Vorbis decoder. |
| `ShapeParseCache` | bool | `true` | Caches private static-shape templates for fruiting-bush tessellation, with independent caller data. |
| `OutfitMetadataPreparation` | bool | `true` | Prepares outfit shape metadata on owned background inputs; atlas insertion stays on the owner thread. |
| `IndexedChunkVisibility` | bool | `true` | Uses loaded-chunk indices and precomputed neighbor edges for flood-fill visibility. |
| `CloudCoordinateReuse` | bool | `true` | Reuses private tile-position scratch vectors in the stock cloud updater. |
