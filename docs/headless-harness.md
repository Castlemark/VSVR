# Headless renderer harness

To capture the simulated Menu Hands, set `VULKANSTORY_HEADLESS_MENU_HANDS=1`
and run `scripts/dev/scenarios/stereo-menu-backdrop.json` with `-Stereo` and
`-First 60 -Count 1`. In Windows PowerShell, run
`scripts/dev/verify-menu-hands.ps1 -FrameDirectory <run>\frames` to verify
independent placement, loss and recovery in both eyes. Repeat with
`VULKANSTORY_HEADLESS_NO_MEADOW=1` for the panel-only fallback. Neither run
verifies native compositor behavior or physical controller alignment.

Use `VULKANSTORY_HEADLESS_MENU_POINTER=1` with `stereo-menu-pointer.json` to add
simulated left aim to those overlay captures. The four phases show a hit,
left tracking loss, a miss with the left hand tracked, and a recovered aim
near Settings on the full-size main-menu fixture.
The cyan ray is in the two eye overlays, and the marker is in the XR-only
panel image. Neither is baked into the desktop capture. Use `-StereoEyeSize`
below to force panel downscaling.

Use `VULKANSTORY_HEADLESS_MENU_TRIGGER=1` with `stereo-menu-trigger.json`,
`-Stereo -First 80 -Count 1` to test
the left trigger against the stock Settings button. The scenario checks that
neither tracking recovery while held nor release after recovery or mouse
takeover opens Settings, then checks that a fresh squeeze and release opens it.
It drags the stock gamma slider, leaves the panel while held, releases
off-panel, and verifies that re-entering the slider without pressing does not
change its value. Repeat with `VULKANSTORY_HEADLESS_NO_MENU_OVERLAY=1` for
the two-layer path or `VULKANSTORY_HEADLESS_PANEL_ONLY=1` for panel-only XR.
No headset, visible window, or save is required. The fixture resizes the
client and drags the game's gamma slider; the game may persist these changes
when run against a non-disposable profile.

For stock backdrop captures, set `VULKANSTORY_HEADLESS_MENU_EYES=1` and run
`stereo-menu-stock.json` with hidden `-Stereo -First 60 -Count 1`. Inspect
both `menu-eye-*.png` files for the scenery before the panel is drawn. Repeat
with `VULKANSTORY_HEADLESS_NO_MEADOW=1` for the black control, or
`VULKANSTORY_HEADLESS_MENU_LEAN=0.25` for a 25 cm simulated lean.
For a composed preview, add `VULKANSTORY_HEADLESS_MENU_COMPOSED=1` and
`VULKANSTORY_HEADLESS_MENU_POINTER=1` to capture the panel, hands and pointer.
Use `VULKANSTORY_HEADLESS_STOCK_MENU_FAIL=1` instead of the black control to
exercise failure recovery after the left eye has drawn the stock scenery.

For the cast-shadow A/B, use `stereo-menu-stock.json` with
`-Stereo -StereoEyeSize 960x960 -First 60 -Count 1` and both menu-eye capture
variables (`VULKANSTORY_HEADLESS_MENU_EYES` and `VULKANSTORY_HEADLESS_MENU_COMPOSED`)
set to `1`. Keep the pose neutral, leave simulated hands/pointer off, and use
matching isolated profiles with clouds off and `intSettings.shadowMapQuality`
set to `0` and `2`, respectively. Run `scripts/dev/verify-stereo-menu-shadows.ps1
-ShadowsOff <off-run> -ShadowsOn <on-run>` to check the three cast-shadow
locations, a sunlit reference and the unlit stock control column in both eyes.

For the live stock Clouds check, prepare an offline `clientsettings.json`
that can reach the main menu, with `boolSettings.showMoreGfxOptions` set to
`true` and `intSettings.cloudRenderMode` set to `0` (Off). Supply that file
via `-StockMenuCloudFixture` and run `scripts/dev/scenarios/stereo-menu-clouds.json`
with `-Stereo -StereoEyeSize 960x960 -First 110 -Count 1`. Use the neutral pose
without simulated hands or pointer. The scenario resizes the hidden fixture
window so the stock Graphics dropdown is reachable. The harness copies only the fixture into
fresh run data; it does not use or change the normal profile. The scenario
selects Volumetric and then Off through the stock Graphics dropdown, capturing
both composed eyes from the same session at each state. Run
`scripts/dev/verify-stereo-menu-clouds.ps1 -Run <run>` to check the sky change,
Off recovery, unchanged backdrop samples below the neutral horizon, and
unchanged stock panel control pixels in both eyes.
This fixture check does not cover Classic or count as normal-profile evidence.
Do not use the normal profile for this mutating scenario: the harness has no
guaranteed stock-menu rollback if the client exits before the restore click.

For the fixed-viewpoint motion check, use `stereo-menu-motion.json` with
`-UseNormalProfileForStockMenuProof -Stereo -StereoEyeSize 960x960 -First 85
-Count 1`. Use a profile with Volumetric clouds and Waving Foliage already
enabled. Leave simulated lean, hands and pointer off. The scenario only
captures; it does not change settings or open a world. Run
`scripts/dev/verify-stereo-menu-motion.ps1 -Run <run>` to check both eyes at
0 and 8 seconds of backdrop motion. The checker uses exposed cloud and
foliage regions, fixed sun and building regions, and the stock control
column (excluding stock title animation). The `motion-start` and
`motion-later` composed eye PNGs are for visual review. The live Clouds
A/B fixture above keeps both cloud drift and foliage sway frozen.

For the Stock Menu Backdrop menu check against the usual login, use
`-UseNormalProfileForStockMenuProof`, `-Stereo`, and an explicit main-context
scenario. Close any running client first. This
opt-in uses the normal profile in place and leaves audio settings alone.
The game can see real saves and may write its normal
settings; the harness does not copy, edit, or clean up the profile. It does not
open a world unless `-StockMenuHandoffFixture` is supplied. Routine harness
runs still use isolated data.

For a read-only presentation check, set `VULKANSTORY_HEADLESS_MENU_POINTER=1`
and use `stereo-menu-presentation.json` with `-UseNormalProfileForStockMenuProof
-Stereo -StereoEyeSize 960x960 -First 55 -Count 1`. Run
`scripts/dev/verify-stereo-menu-presentation.ps1 -Run <run>`. It compares the
same frame's stock desktop raster before the XR copies with the desktop mirror
input after XR composition, including the same stock hover state in both
samples. Separate runs need not match because the menu animates. The checker verifies
that the ray shaft and both hands visibly cover
panel pixels in each composed eye by comparing backdrop, panel, and final
images of that frame. Repeat with `VULKANSTORY_HEADLESS_NO_MEADOW=1` for the
black control. This scenario does not resize the window or activate any stock
control, and it does not inspect the desktop swapchain or native headset.

For the Stock Menu Backdrop handoff, pass `-StockMenuHandoffFixture` an offline
disposable `.vcdbs` outside the normal profile, and run
`stereo-menu-stock.json`. The launcher copies the fixture into the run
directory. Only after the menu scenario passes does the hidden client load
that copy through stock singleplayer startup. The check requires a presented
stock backdrop in the frame that deliberately skips the right gameplay eye,
followed by submission of both gameplay eyes and a restored stock backdrop
after the stock soft exit. This check does not verify filesystem isolation.

For loading handoff, set `VULKANSTORY_HEADLESS_LOADING_HANDOFF=1` and
`VULKANSTORY_HEADLESS_MENU_POINTER=1` with `-Stereo`. The trace in `stdout.log`
reports the screen, overlay, and submitted layer set. Run the main-context
`stereo-menu-backdrop.json` scenario without a save for startup and resize.
For the explicit gameplay transition, omit the main-context scenario and use
an isolated copy of the approved world. The fixture skips one right-eye copy:
expect the loading panel (without an overlay) on `IncompleteGameplayPair`,
followed by a complete stereo scene with no panel. Repeat with
`VULKANSTORY_HEADLESS_NO_MEADOW=1` to check the panel-only handoff.

`scripts/dev/headless-capture.ps1` runs the official client with the VulkanStory
runtime from a staged package. It uses an isolated data directory and a snapshot of
an existing world, captures frames and attachments, and verifies the result.
Rendering uses a real SDL window, Vulkan swapchain and provider presentation. The
user's installation, settings and any running game are not touched.

Requirements: Windows x64, the official 1.22.7 installation (default
`%APPDATA%\Vintagestory`), `dotnet.exe` (.NET 10) on `PATH`, Python with `sqlite3`,
and a staged package from `scripts/stage-runtime.ps1`
([building a package](bootstrap-and-installation.md#building-a-package)).

## Running

```powershell
./scripts/dev/headless-capture.ps1 -PackageDirectory artifacts\headless-stage `
  -OutputDirectory artifacts\headless-run-001 -Upscaler dlss -First 180 -Count 3 -Stride 30 -ParityDump
```

| Parameter | Default | Meaning |
| --- | --- | --- |
| `-OutputDirectory` | required | Run directory; it must not exist yet |
| `-World` | `foggy village story` | Save name under `<SourceDataDirectory>\Saves` |
| `-First` / `-Count` / `-Stride` | 180 / 3 / 30 | Capture schedule in world frames; `-Frames '180,240'` gives an explicit list instead |
| `-FixedDt` | 0.0166667 | Simulation step in seconds; `0` uses wall time |
| `-Upscaler` | `off` | `dlss`, `fsr3`, `fsr4`, `xess` |
| `-FrameGeneration` | `off` | `dlss`, `fsr3`, `xess` |
| `-Commands`, `-CommandFrame` | —, 30 | Unscheduled lines run at that frame; `@<frame>` lines run at their declared world frame |
| `-Scenario` | — | Scenario JSON (see below) |
| `-ParityDump`, `-ParityFrame` | off, `-First` | Dump every framebuffer attachment at one frame |
| `-AoOutputs` | off | Also dump AO working/edges/depth/output |
| `-AsyncPipelines` | off | Asynchronous pipeline creation; the default compiles synchronously so captures are deterministic |
| `-CompanionMode` | `present` | `absent` leaves out the input companion |
| `-Visible`, `-KeepOpen` | off | Show a focused window; `-KeepOpen` keeps the client running after capture |
| `-Stereo` | off | Run per-eye world rendering with a simulated XR runtime; no headset required |
| `-StereoEyeSize` | empty | Optional per-eye `WxH`, each axis 128..8192; empty uses the renderer default |
| `-KeepSave` | off | Retain isolated saves and backups after the child stops; otherwise remove only those data folders |
| `-MainMenuOptions` | off | Open the Options dialog from the main menu without loading a world (`-OptionsPage`, `-MainOptionsAction open\|save\|cancel`) |
| `-SettingsOverrides` | — | JSON file of renderer settings merged into the isolated `vulkanstory.json` before launch, for settings read at world load (for example `WorldgenWorkers`). Renderer, upscaler, frame-generation and input switches stay under their own parameters |
| `-MaxWorldgenThreads` | 0 | Above 0, copies the source `servermagicnumbers.json` with the game's own `MaxWorldgenThreads` set, as the vanilla multi-threaded worldgen reference |
| `-TimeoutSeconds` | 300 | After this, the launcher kills its own child process |
| `-PreflightOnly` | off | Validate inputs and print JSON without starting a run |

**Command scripts:** lines starting with `.` go to the client command dispatcher
(for example `.vulkanstory set Upscaler xess`). Other lines are sent as chat, so
server `/` commands work too. Lines starting with `#` are comments. A line written
as `@<frame> <command>` runs at that world frame instead of `-CommandFrame`. Harness
directives reach paths no stock command does. Through the integrated server,
`!sand <dx> <dy> <dz>` places sand at that offset from the player and wakes it so it
falls, and `!drop <dx> <dz> <count>` spawns dropped flint on the surface at that offset.
`!occluder <distance>` builds a granite wall across the camera's view at that
distance, with four traders behind it and two in front of it (an entity occlusion
scene). On the client, `!fallingsource` makes every later falling block act as a mod block
that supplies its own falling mesh (`IFallingBlockMeshSource`), which no stock block
does.

**Scenarios** (`scripts/dev/scenarios/schema-v1.json`): up to 128 actions, each with
an `id`, a `tick` and a `kind`. The kinds are `settings` (apply renderer settings),
`options` (dialog operations), `camera` (world yaw/mode), `resize` (drawable dimensions),
`world-cycle` (leave/re-enter the save), `capture` (a named frame, optionally with
attachments), `checkpoint`, and `assert`
(check a runtime field such as `hidden`, `focused`, `worldReady`,
`effectiveUpscaler` or `realPresents`). `native-baseline.v1.json` is the reference
example.

Options actions use `operation` (`open`, `toggle-taa`, `save`, `cancel`, `back`,
`resume`, `close`) and optionally `page` when opening. Camera actions use
`yawDeltaDegrees` in -180..180 and optionally `mode` (`FirstPerson`, `ThirdPerson`,
`Overhead`); resize actions use `width`/`height` in 128..8192.

`world-cycle` accepts only `id`, `tick` and `kind`, requires world context, and
must be the sole action at its tick. It exits through the official menu path,
waits for server shutdown and detached world state, then reconnects the same
isolated save in the existing process. Scheduled ticks/captures pause during the
transition; the global timeout stays active. Completion requires a fresh client
on the same platform before the remaining actions resume.
The launcher validates inputs before starting a child. Controller/touch enable
flags require the deferred child-owned input profile and are refused when it is absent.

## Isolation

- **World:** `snapshot-world.py` copies the save with SQLite's backup API, opening
  the source read-only. The copy includes committed WAL content but not unsaved
  in-memory changes. The world can stay open in the game. Use the foggy village
  story save for world loading and representative rendering.
- **Settings:** a copy of `clientsettings.json` with all six audio levels at 0
  (recorded in `audio-mute.json`), VSync, fullscreen and pause-on-focus-loss off,
  and only `vulkanstory`/`vulkanstoryinput` removed from `disabledMods`. Renderer
  settings go to the isolated `ModConfig/vulkanstory.json`. Controller and touch
  input are off.
- **Mods:** the source user `Mods` and `ModConfig` contents are copied into the
  isolated data directory, then the staged `vulkanstory` and `vulkanstoryinput`
  replace their corresponding folders. Copied user mod paths point at the isolated
  folder; disabled choices are preserved. The game's installed VulkanStory folders
  are removed from discovery. Base game modules still load from the installation.
- **Process:** `dotnet exec` runs the official `Vintagestory.dll` with its own
  runtimeconfig and deps files, `--dataPath <run>/data`, and `DOTNET_STARTUP_HOOKS`
  set to the staged bootstrap. The installed `hostfxr.dll` proxy is not used. The
  child runs at BelowNormal priority but shares the GPU with everything else.
- **No fallback:** with `VULKANSTORY_HEADLESS=1`, a bootstrap failure, a disabled
  renderer or a window failure ends the run with an error. The client never falls
  back to a visible OpenGL window or the crash-reporter GUI.

## Window modes

- **Hidden (default):** the window stays hidden. Show, raise, fullscreen,
  minimize/restore, mouse capture and warp, cursor changes and IME are suppressed.
  Frames are throttled to about 30 fps.
- **`-Visible`:** the window is shown and focused, with no throttling. DLSS frame
  generation presents generated frames only to a visible, focused window, so run
  `-FrameGeneration dlss` checks in this mode.

## Simulated stereo

`-Stereo` runs the two-eye render path against a simulated XR runtime with fixed
eye poses and asymmetric FOVs. No headset is needed and nothing is displayed on a
headset; the desktop mirror window still presents and stays hidden by default.
`-StereoEyeSize '1440x1600'` selects each eye's dimensions (128..8192 per axis);
omit it or pass an empty string for the renderer default. These options set
`VULKANSTORY_HEADLESS_STEREO` and `VULKANSTORY_HEADLESS_STEREO_SIZE`. Stereo works
with world scenarios, command scripts and settings overrides, and cannot combine
with `-MainMenuOptions`.

For an asymmetric extent check, set `VULKANSTORY_HEADLESS_STEREO_RIGHT_SIZE`
in the launching environment (for example, `1536x1472` with
`-StereoEyeSize '1440x1600'`). It uses the same bounds as the left size and
defaults to the left size when omitted. The renderer refuses a mismatched
finished image before copying it into either simulated eye. This check does not
exercise OpenXR projection submission or headset output.

World frames, timed commands, scenario ticks and completion advance once per
stereo frame. Shared stock world updates, animation and particle ticks also advance
once; visibility and draws replay per eye, including shadows. Each eye captures
and queries its own CPU occlusion history. Eligible shadows are shared at equal
extents; the two eyes reuse the same raster target set sequentially. Live
multiview remains planned. With unequal extents the desktop mirror uses the left eye;
mirror captures do not provide right-eye visual evidence. PNG/PPM files contain the window-sized
desktop mirror; stats and scenario `renderWidth`/`renderHeight` describe the
mirrored eye's render target, while `displayWidth`/`displayHeight` describe the
mirror window. Scene draw counters
include both eye passes. Stereo uses raster rendering with desktop temporal
providers, frame generation and vendor latency pacing inactive. The game's `MaxFps`/`FrameSleep` frame
cap is not applied while XR is running; the hidden harness's 33ms throttle remains.

### God-ray residual coverage probe

The throwaway `-GodRayCoverageFrame <n>` probe is off by default and requires
hidden `-Stereo`, native masked god rays, and fragment subgroup basic and ballot
support. `<n>` is the renderer's device frame ID (including startup), **not**
the world frame selected by `-First`. The launcher disables GPU timestamps and
requires one `frames/god-ray-coverage.json` with both eyes at that device frame.

For a separate validation turn, build the Release game project against the
official game (`$game`). Use fresh destinations for the copied shader tree
(`$native`) and compiler output (`$compiled`) under ignored `artifacts\`:

```powershell
dotnet build src\VulkanStory.Game -c Release "-p:VintageStoryPath=$game"
Copy-Item -Recurse shaders\native $native
$stock = Get-Content -LiteralPath "$native\godrays.glsl" -Raw
$probe = $stock -replace '\A#version 450\r?\n', "#version 450`n#define GODRAY_COVERAGE_PROBE 1`n"
[IO.File]::WriteAllText("$native\godrays-coverage-probe.glsl", $probe)
dotnet run -c Release --project tools\VulkanStory.Shaders.Compiler -- --build $native $compiled
```

Validate `$compiled\shaders-vk\godrays{,-coverage-probe}.{vert,frag}.spv`
(all four files) with `spirv-val --target-env vulkan1.3 --scalar-block-layout`.
In a fresh isolated staging directory (`$stage`), use the matching
Game/Render.Vulkan Release DLLs and `$compiled\shaders-vk.pak`, and refresh and
verify the package inventory hashes.
With no other renderer experiment flags inherited, run:

```powershell
.\scripts\dev\headless-capture.ps1 -PackageDirectory $stage -OutputDirectory $run `
  -GameDirectory $game -SourceDataDirectory $source -World 'foggy village story' -Stereo `
  -StereoEyeSize '3504x3504' -GodRayCoverageFrame 600 -First 660 -Count 1 -TimeoutSeconds 150
```

Here `$source` is an isolated source-save directory; use the approved pinned
midday snapshot if the foggy village fixture is unavailable. Check the usual
hidden, six-channel mute, clean exit and unchanged source-save receipts. A
missing selected frame, disabled effect, unsupported subgroup or mismatched
pack is not a zero result. A control with the same staged binaries but no
`-GodRayCoverageFrame` must produce no coverage receipt. If those runs pass,
repeat the probe in a fresh directory at an odd eye extent (for example
`3505x3499`) to check grid placement. For the coverage comparison, use the
recommended eye size in two fixed views with distinct sun placement (one can
use a camera yaw action at scenario tick 0). Confirm the views differ in the
captured images; changing eye size alone is not a second view.

Per eye, the probe replays the native raster shader with the same inputs,
samplers, full-size viewport scale, uniform values, mask test, and seed and loop
fetches. It translates and scissors that viewport into 16×16 patches centered
in the cells of a 12×12 grid over the ray target, packed into a 192×192 scratch
atlas. The receipt includes each axis's patch origins. The stock output is not
replaced. The probe counts exact zero after GPU filtering, and at each tap counts
one event per nonempty ballot of active non-helper mask survivors. The denominators
are `survivorLaneTaps` and `activeSubgroupTaps` respectively; both include the
seed and loop. `repeatEdgeFallbackRays` counts padded mask-bound declines on at
least one repeat-addressed axis, not individual wrap taps. Declined rays still
contribute as survivors. Verify 36,864 sampled rays per eye, rejected + survivors
= sampled, edge ≤ survivors, and zero counts ≤ their respective denominators.

GPU reduction reads back only ten aggregate counters per eye. Report both eyes
and views separately, including mask rejection, exact-zero survivor lane taps,
and all-active-zero subgroup taps. These are stratified samples, not a census;
the translated viewport, scissor, subgroup scheduling and probe shader can
change interpolation rounding or lane membership relative to the stock draw.
The grid also does not target border pixels, so use separate edge cases in
same-input, both-eye attachment parity checks before timing a candidate.

## Outputs

| Path | Contents |
| --- | --- |
| `frames/frame-NNNNNN.ppm`, `.png` | Scheduled frames. PPM is bottom-up (GL row order), PNG is top-down |
| `frames/headless-result.json` | Completion record; scenario runs add `scenario-result.json` and `scenario-events.jsonl` |
| `frames/scenario-checkpoints.jsonl` | Named scenario checkpoints, with observed fields and their frame/session provenance |
| `attachments/` | `<slot>-<name>-<color<i>\|depth>-<format>.{ppm,pgm,pfm}`. Names come from `EnumFrameBuffer`, `SlotN` for extra targets, slots 40–43 for AO |
| `status/runtime-<pid>.jsonl` | Provider counters (SR frames, prepared FG frames, SDK-reported presents), game frame work-time percentiles (`frameWorkMs`) and performance-port counters (`performance`) |
| `bootstrap.jsonl`, `stdout.log`, `stderr.log` | Bootstrap events and child output |
| `data/` | Isolated data path |

After the child stops and result checks finish (including failures), cleanup removes only `data/Saves`, `data/Backups` and `data/BackupSaves`; use `-KeepSave` to retain them for save-related diagnostics.

`verify-headless-result.ps1` runs after the child exits. It checks the exit code,
timeout, frame counts, that the staged mod copy was the one loaded, world readiness
and the window state. If any check fails, the launcher fails. Passing means the
artifacts are complete, not that the images are correct, so inspect the PNGs. Later
frames show the world after chunk streaming has finished.

`python scripts/dev/ssim.py <dir-a> <dir-b> [--threshold 0.98] [--allowlist f.md]`
compares two attachment dumps by SSIM and mean absolute difference (requires
numpy).

## Scene draw observations

The game drives all scene content through VulkanStory's per-draw path.
`NativeShaders=false` selects translated shaders at launch on that same path.
Scenario `settings` actions can toggle `TerrainOcclusionCull` and
`EntityOcclusionCull` live to compare CPU depth-pyramid visibility queries.

Scenario checkpoints and assertions expose cumulative renderer fields:

| Field | Meaning |
| --- | --- |
| `sceneDrawCommandsTerrain`, `sceneDrawCommandsEntity`, `sceneDrawCommandsParticle` | Vulkan draw commands recorded in each named scene category |
| `sceneDrawCommandsCompat` | Commands outside those three categories |

Scene draw counters count commands rather than instances or visible objects and
include both eye passes in stereo. They do not measure GPU execution time. The
attachment dump switches `-ParityDump`/`-ParityFrame` capture framebuffer images
for comparison. See [performance](performance.md#scene-submission) for submission
and occlusion behavior.

## Performance captures

Command scripts can use the packaged collector without adding a separate game launcher:

```text
@60 .vulkanstory profile start 10
@180 .vulkanstory set CloudCoordinateReuse false
@300 .vulkanstory set CloudCoordinateReuse true
@800 .vulkanstory profile status
```

Keep the session alive beyond the requested capture duration (for example, capture
world frame 900). Reports go to `%LOCALAPPDATA%\VulkanStory\Performance`, not the
isolated run directory. The collector writes `capture.nettrace`, `report.json`,
`report.html`, `capture.speedscope.json`, process metrics and target identity.

Hidden frames deliberately wait up to a 33ms cadence. Screenshots, injected chat
commands and settings changes can also create frame-time spikes. Warm asset loading
and chunk streaming before comparing steady-state performance, use equivalent
camera/workload conditions, and distinguish those harness costs from game work.
Nested timing spans overlap; allocation ticks are estimates. Monitor events report
elapsed waits, while external/native stack samples are not CPU milliseconds.
No GPU execution timing is collected.
