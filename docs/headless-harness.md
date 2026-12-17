# Headless renderer harness

For automated stereo validation, use the normal-client routes below and follow
[AGENTS.md](../AGENTS.md#workflow). The legacy `scripts/dev/headless-capture.ps1`
requires an isolated profile and is not a supported route for this workflow.

For in-world stereo scenarios, use `scripts/dev/dialog-workspace.ps1` with a
fresh `-OutputDirectory` under `artifacts/runs` and a compatible staged
`-PackageDirectory`. `-PreflightOnly` does not start the game. This separate
entry point always uses the normal client, profile, and installed mods, and
opens only the designated `PCVR_Disposable_Test_2026-11-06` save. It may
save that world through the normal exit path. It records stock Pause,
nested Settings, Inventory/chest and Map checks using two simulated
3504×3504 eyes and writes `dialog-workspace-result.json`. The harness places a
stock chest on a dry, empty tile in reach and moves its test stack into the
Inventory and Crafting dialog and back via the Menu Pointer. It temporarily
switches the disposable player to Survival if needed, then restores the original
game mode and empty tile. The Map checks require zoom to persist for at least 15
rendered stereo frames and 150 ms, a stock layer tab to toggle with Map alone
and beside Character, the row to reserve room for the protruding tabs, and
Prospecting to reflow one-, two-, and three-panel rows without jumping or moving
panels whose horizontal position does not change.
Dialog Row checks sample an interrupted
slide in both eyes, verify the nearer panel blocks the rear button, and
exercise a fresh press on a moving stock button. Failures are not skipped.
The same run opts into Control Depth during dedicated steps for stock Pause
and an unregistered mod-style dialog. It checks lifted and pressed disparity
against the flat panel in both eyes, stock click outcomes, modal coverage,
disabled and clipped buttons, composer replacement, and flat custom artwork.
The harness does not verify physical headset output or controller bindings.

For the front-end Menu Panel control-depth scenario, use the normal Windows
client and profile with the staged startup hook and **only** `--logPath`
as a game argument. Set `VULKANSTORY_HEADLESS=1`,
`VULKANSTORY_HEADLESS_STEREO=1`, `VULKANSTORY_MENU_CONTROL_DEPTH_HARNESS=1`, and
`VULKANSTORY_HEADLESS_FRAMES` to a fresh absolute output directory. Do not use
the isolated capture script or combine this with the Dialog Workspace run.
This scenario never opens a world, suppresses stock settings saves, and exits
after writing `menu-control-depth-result.json` and one PPM per stage and eye.
It drives the stock Settings button with simulated Menu Pointer samples,
measures projected button disparity against its owning panel, and requires one
stock action after the successful release and none on tracking loss.
It then visits the stock Mouse settings tab, selects a different item collection
mode through the dropdown, and checks for stereo lift on the closed face and
stock panel drawing while the list is open. It verifies one stock selection, followed by reopening and
dismissing without a second selection. Settings saves remain suppressed.

Pass `-PauseSlider` to `scripts/dev/dialog-workspace.ps1` to
also exercise the stock Graphics gamma slider inside Pause Settings. The
`PauseSlider` entry in `dialog-workspace-result.json` records both-eye depth
and tilt checks, fixed pointer targeting, and stock values and callback counts
through reversal, stationary hold, outside release, and tracking loss. The
scenario restores the in-process gamma value and uses the existing save guard.
Use `-ControlDepthOnly` to run the dialog control checks without the broader
workspace layout and inventory scenarios. Combine it with `-PauseSlider` to
include the gamma slider checks in the focused run.

The focused run also includes a mod-style fixture with a stock switch,
vertical scrollbar, toggle button, and dropdown. It builds the fixture with
Control Depth off and compares the flat and lifted switch after live opt-in
with the same pointer hit, checks opposite switch motion for on and off in
both eyes, drags the scrollbar down and back up outside its hit area, checks
that scrolling stops on release, and requires one stock toggle selection that
persists after release. The dropdown checks require the open list to draw on the
stock panel and the stock selection to happen once before closing.
These checks are the `Stock*` stages in the same JSON report.

Run `-InventoryShelf` separately from `-ControlDepthOnly` and `-PauseSlider`.
It runs only the stock chest-to-inventory-and-back transfer with Depth Shelves,
then restores the fixture and uses the stock Save & Leave path. Each pickup
and placement checks the target grid's stereo disparity against its flat
panel and requires that the tagged stack did not drop into the world. The
final return is also verified on the integrated server. The result is recorded
in `dialog-workspace-result.json`.

Use `-CharacterEquipmentOnly` separately to check stock Character equipment
without opening a chest or placing anything in the world. The focused run
holds the equipment turn at its stock orientation so the two poses compare
the same silhouettes. It
temporarily supplies stock heavy leather gloves, a bronze plate helmet and
a copper lamellar cuirass only during client GUI capture; it sends no
inventory changes or settings writes. It requires a positive panel raise and
at least 1.5 cm of item lift in the existing settings. Both centered and
off-axis stereo pairs must have visible item pixels in each eye. The oracle
matches rendered pixel neighborhoods and triangulates their depth. It checks
front alignment across all three slots separately from the visible near-to-far
depth of the cuirass and gloves, which must each exceed 5 mm and their
measurement uncertainty. The absolute lift comparison is inconclusive if the error measured by imposing known
subpixel shifts on the same captured silhouettes is too large to resolve the
requested lift. A forced mono comparison must recover the shelf surface, and
a deliberately shifted item must fail the same cross-slot depth comparison.
Actual composed eye pixels must match the correct slot contribution rather
than an omitted item or, in the right eye, a reused left capture. The JSON
report records both checks by item and pose. The game can still autosave or
save the designated disposable world during normal shutdown; the scenario
does not disable world persistence or write equipment to that save.

Use `-GameplayHotbarOnly` to check the stock Gameplay HUD in the final
composed eye images. The receipt includes both eyes before and after stock
item, stack count and selection changes, a headset-only turn, a character
turn at fixed headset yaw, and a nearby stock wall. The stock-camera
fixtures use wider framing. The layout and gaze stages use the production
curve and check the unset 30 cm default, 80 cm placement, backing walls,
the look-away hold from the first observed miss at normal and slow frame cadences, quick gaze return,
headset-direction fallback, and stable HUD placement after a rotational recenter.
The scenario restores its stock selection and client-side fixtures. It
does not change settings or measure headset comfort.

Run `-GameplayHotbarStockIconsOnly` for stationarity, decorations, and
independence from Inventory item lift. Run `-GameplaySurvivalMetersOnly`
for stock meter values, visibility, and depth shared with the row.

Run `-GameplayHudPriorityOnly` separately to check the Gameplay HUD beside
stock Inventory and a chest, and its absence during Pause, nested Settings,
loading and the main menu. The receipt samples both composed eyes and verifies
that a simulated Menu Pointer gesture over an overlapping HUD reaches a stock
button in the foreground test dialog. The run uses the same disposable-save
and settings guards as the other Dialog Workspace checks.

Run `-GameplayCrosshairOnly` and `-AimPromptsOnly` separately to verify stock
aim placement, stereo disparity, and gameplay visibility in the composed eyes.
The Aim Prompts receipt requires per-eye glyph comparisons at target changes
and checks for both recorded action hints in dialogs, loading, and the front end
without allowing unrelated ink to hide a matching glyph shape.
It also checks that stock center fading leaves visible, aligned hint ink in
both eyes without the staging shader's fade offset, and that an active stock
target label keeps its flat coordinates in the simulated desktop mirror
without a flat duplicate in either eye when gameplay mouse grab is released.
The mirror probe clears the backdrop after the scene blit, before stock UI
composition, so the final eye capture cannot hide a flat label leak.
The crosshair-only run requires a surviving reticle arm at the left eye's
viewport edge when its center is outside, and a full reticle at the projected
position in the right eye.
The reticle checks detect both neutral and hostile colors, and the chat, reticle,
and prompt checks sample the first composed Pause and nested Settings frames.
Run `-PassiveChatOnly` for passive and focused chat transitions and to verify
stock chat and the foreground dialog in the simulated desktop mirror. Use
`-MinimapOnly` for shared HUD gaze, fade samples at 25 ms intervals, and a
fresh headset-direction reveal after the map region returns to black in both eyes.
The checks use the production HUD layout. Glancing at either surface reveals
both in each eye; before glancing at just the map, both sampled regions
must return to black, with no tolerance for faint pixels.
An offset gaze origin reveals the minimap with a direction that misses from
the headset midpoint. The minimap keeps the existing gaze tolerance.
It verifies that a one-frame glance finishes fading in during the look-away hold,
and checks for even faint minimap marker color in the first composed frame of
Pause and nested Settings.
Loading and front-end checks match colored stock minimap pixels rather than a
fixture marker. A second visible unmarked frame qualifies that reference in
both eyes before the harness checks for its absence on the transition screens.
The minimap scenario also checks the exposed passive footprint while the full
map is open and verifies that stock Menu Pointer zoom persists after promotion.
With the HUD map still open and gaze unchanged, it verifies that turning off
the stock minimap setting removes the visible map from both eyes.
It checks backing thickness and crosshair placement in the same eye images,
and that a previously raised landmark returns to the flat face when its elevation
data is missing beside raised terrain. A narrow strip on the missing side of
the seam must match the flat reference in each eye after a known-elevation
control shows that the strip can rise. Both passive-panel scenarios require a
simulated controller ray that intersects the passive face before reaching the
foreground button, then verify that the gesture activates it exactly once.
The chat backing comparison uses the supported 5 cm thickness.
Run `-DesktopHotbarOnly` with OpenXR off to
verify that stock scroll changes the selected slot and that the centered
stock crosshair appears and disappears as the harness toggles simulated mouse
grab. The run saves the before, after, and ungrabbed desktop frames; it does not
exercise SDL mouse capture. These scenarios use the same normal client and
disposable save. Headset comfort and legibility require a headset run.

## Legacy isolated capture reference

The remaining sections describe the historical isolated launcher, not options
for `dialog-workspace.ps1`. Do not use that launcher for current validation.

### Capture options

| Parameter | Default | Meaning |
| --- | --- | --- |
| `-OutputDirectory` | required | Run directory; it must not exist yet |
| `-World` | `disposable world save` | Save name under `<SourceDataDirectory>\Saves` |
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
| `-KeepSave` | off | Retain the run's save snapshots and backups after the child stops |
| `-MainMenuOptions` | off | Open the Options dialog from the main menu without loading a world (`-OptionsPage`, `-MainOptionsAction open\|save\|cancel`) |
| `-SettingsOverrides` | — | JSON renderer settings for the run, including settings read at world load (for example `WorldgenWorkers`). Renderer, upscaler, frame-generation and input switches stay under their own parameters |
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
save snapshot in the existing process. Scheduled ticks/captures pause during the
transition; the global timeout stays active. Completion requires a fresh client
on the same platform before the remaining actions resume.
The launcher validates inputs before starting a child. Controller/touch enable
flags require the deferred child-owned input profile and are refused when it is absent.

### Capture inputs

- **World:** `snapshot-world.py` copies the save with SQLite's backup API, opening
  the source read-only. The copy includes committed WAL content but not unsaved
  in-memory changes.
- **Settings:** a copy of `clientsettings.json` with all six audio levels at 0
  (recorded in `audio-mute.json`), VSync, fullscreen and pause-on-focus-loss off,
  and only `vulkanstory`/`vulkanstoryinput` removed from `disabledMods`. Renderer
  settings go to the run's `ModConfig/vulkanstory.json`. Controller and touch
  input are off.
- **Mods:** the source user `Mods` and `ModConfig` contents are copied into the
  run's data directory, then the staged `vulkanstory` and `vulkanstoryinput`
  replace their corresponding folders. Disabled choices are preserved. The game's installed VulkanStory folders
  are removed from discovery. Base game modules still load from the installation.
- **Process:** `dotnet exec` runs the official `Vintagestory.dll` with its own
  runtimeconfig and deps files. `DOTNET_STARTUP_HOOKS` loads the staged bootstrap
  instead of the installed `hostfxr.dll` proxy. The
  child runs at BelowNormal priority but shares the GPU with everything else.
- **No fallback:** with `VULKANSTORY_HEADLESS=1`, a bootstrap failure, a disabled
  renderer or a window failure ends the run with an error. The client never falls
  back to a visible OpenGL window or the crash-reporter GUI.

### Window modes

- **Hidden (default):** the window stays hidden. Show, raise, fullscreen,
  minimize/restore, mouse capture and warp, cursor changes and IME are suppressed.
  Frames are throttled to about 30 fps.
- **`-Visible`:** the window is shown and focused, with no throttling. DLSS frame
  generation presents generated frames only to a visible, focused window.

### Simulated stereo

With the same disposable-save permission, `-DialogButtonsOnly` on
`scripts\dev\dialog-workspace.ps1` replays Steam Frame Y, right Menu and left
View with their defaults and Right Bumper + Right X mapped to Character
inventory in memory. An unmodified X must not trigger the shortcut, and a
covered Inventory must not consume its toggle. The replay also opens Inventory
and World map in both orders and Character inventory from Inventory. Temporary
D-pad assignments cycle the hotbar forward and back in Inventory and send Escape.
A detached pointer fixture checks middle-click capture and modifier restoration.
Physical crouch crosses Inventory transitions without holding keyboard Shift.
Each button must open its stock dialog on the first tap and return to gameplay
on the second. This checks Inventory, World map, Character inventory and Pause,
not hardware delivery through SteamVR.

`-OcclusionOnly` requires the same disposable-save permission. It sweeps a
synthetic wall across both eyes and checks final pixels against the projected
edge, including full coverage, single-eye penetration and clearance. Angled
views use an asymmetric lens and adjacent thin boxes. Expected coverage comes
from the unexpanded wall silhouette, not the renderer's clipping bounds.

`-FlightOnly` requires the same permission and a Creative player with flight
allowed and default Jump and Fly bindings. It replays one VR Jump, then two
separate double taps, checking that flight stays unchanged, toggles and returns
to its original state. While flying, each level forward and backward stick
movement must travel over 10 cm in the requested direction with less than
2 cm altitude drift. Pitched runs also check vertical direction and use
detached positions for stock swim and glide calculations, not actual water or
a deployed glider.

With explicit permission to save `PCVR_Disposable_Test_2026-11-06`, run
`scripts\dev\dialog-workspace.ps1 -PackageDirectory <stage> -OutputDirectory <fresh-output> -LocomotionHz 90`
and repeat separately with `120` and a new output folder. This uses the same
protected normal profile as the workspace scenario. `dialog-workspace-result.json`
records named phases with elapsed times, stereo observations, physical travel,
turning, sneak, jump, tracking recovery and visibility-query costs. The replay
repositions the disposable player on a nearby level 7×7 area with normal
walking speed and four blocks of clearance. It fails if the measured path
is obstructed. It compares combined travel with stick-only travel to measure
the added 50 cm physical step, regardless of net direction, and checks camera and body
continuity on dismount. It exercises the controller resolver separately with
synthetic input. It injects the climbing signal at the
physics seam and supplies in-memory door and torso collision shapes, not actual
world fixtures. Layout checks cover narrow, intermediate and wide panels and
check widget bounds, not glyph pixels. Controller fixtures compare menu priority
with the binding preview and exercise held modifiers across dialog changes,
capture and focus loss. Use the
default Touch layout and movement thresholds. The frequency
controls sample time, not actual GPU throughput or headset refresh.

For in-process locomotion scenarios, call `SimulatedXrRuntime.ReplayTracking`
before the first frame to replay a sequence of `XrRuntime.TrackingFrame` samples.
Supply increasing display times in nanoseconds, session and space IDs, focus,
tracked head and hand poses, profiles, sticks and button values. Start neutral
to arm controls. Each simulated frame consumes one sample through normal input
resolution and physics. End with a neutral sample; exhaustion clears input.
Use the same physical path at 90 and 120 Hz and compare the resulting player
position, body yaw, sneak state and stereo view. This is an in-process interface,
not a replacement for real controller validation. Existing fixed-eye scenarios do not opt into locomotion.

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
once. Each eye captures and queries its own CPU occlusion history. Eligible
shadows and Multiview draws feed both eyes even at unequal extents. Ordered
effects retain per-eye draws.
With unequal extents the desktop mirror uses the left eye;
mirror captures do not provide right-eye visual evidence. PNG/PPM files contain the window-sized
desktop mirror; stats and scenario `renderWidth`/`renderHeight` describe the
mirrored eye's render target, while `displayWidth`/`displayHeight` describe the
mirror window. Scene draw counters
include both eye passes. Stereo uses the saved provider and quality unless
overridden by a trial or simulated fault. Frame generation and vendor latency
pacing remain inactive. The game's `MaxFps`/`FrameSleep` frame
cap is not applied while XR is running; the hidden harness's 33ms throttle remains.

#### Per-eye TAA capture

For an approved run of the normal installed client and existing profile, set
these variables in the launching environment; do not use the legacy isolated
capture script or pass an alternate `--dataPath`.

```powershell
$env:VULKANSTORY_HEADLESS = '1'
$env:VULKANSTORY_HEADLESS_VISIBLE = '1'
$env:VULKANSTORY_HEADLESS_STEREO = '1'
$env:VULKANSTORY_HEADLESS_STEREO_SIZE = '1440x1600'
$env:VULKANSTORY_HEADLESS_FRAMES = Join-Path (Get-Location).Path 'artifacts\runs\stereo-taa-equal'
$env:VULKANSTORY_STEREO_TEMPORAL_CAPTURE = '1'
```

In **disposable world save**, look toward nearby geometry and a moving object.
Capture with the existing TAA setting enabled, and repeat with a fresh output
directory and `VULKANSTORY_HEADLESS_STEREO_RIGHT_SIZE=1536x1472`. Repeat with TAA
off and without simulated stereo for the spatial and desktop controls. Do not
change the saved setting without approval.

By default the probe writes up to eight numbered attempts. Each has a pair
outcome JSON and PNGs of the finished eyes that reached composition. It supplies small
simulated head turns, requests a camera-cut reset on attempt 3, and drops the
right-eye copy acknowledgement on attempt 5. Attempts 1 and 2 also export each
resolved eye's motion and depth inputs. Check both images and their native
extents, different asymmetric projections, same phase and pixel jitter, and
the previous unjittered view-projection matching that eye's earlier capture.
Use motion/depth around the moving object and nearby geometry to distinguish
object motion from camera-only reprojection. Both eyes should report a reset at
phase zero on attempts 3 and 6; attempt 5 must not submit or make history
reusable. On submitted TAA pairs both eyes must have `motionValid: true` and
`presentation` must contain `TAA resolve: completed; motion: current`. On
attempt 5 both eyes still have valid motion, but presentation must say
`TAA resolve: off; motion: unavailable` and `VR reconstruction: no world pair submitted`.
In the TAA-off control neither eye should resolve or make history reusable,
and submitted spatial pairs must say `TAA resolve: off; motion: unavailable`.
These files describe renderer/simulated submission, not headset delivery.

Optional faults use the same simulated-client seam. Set
`VULKANSTORY_STEREO_TEMPORAL_FAULT` to one value per run and use a fresh output directory:

- `missing-terrain` (matching eye sizes, direct stock terrain): from attempt 2
  onward omit the last direct right-eye terrain pool whenever it is requested.
  With unchanged framebuffers, check the eight receipts:

  ```powershell
  $pairs = 0..7 | ForEach-Object {
      Get-Content -Raw (Join-Path $env:VULKANSTORY_HEADLESS_FRAMES ('stereo-temporal-{0:D4}.json' -f $_)) |
          ConvertFrom-Json
  }
  if (!$pairs[1].submitted -or $pairs[2].injectedStereoEyeFault -ne 'missing-terrain' -or
      $pairs[2].submitted -or $pairs[2].reusable) { throw 'Missing pool was not exercised and withheld' }
  foreach ($pair in $pairs[3..7]) {
      if (!$pair.submitted -or $pair.renderedEyes -ne 2 -or $pair.injectedStereoEyeFault) {
          throw 'Ordered replay did not sustain stereo submission'
      }
  }
  ```

- `motion-incomplete` (TAA enabled): withdraw right-eye motion coverage before
  the real resolve on attempt 1. Expect rejection on 1, spatial pairs on 2–3,
  a TAA restart on 4, and history reuse on 5.
- `taa-decline` (TAA enabled): decline the right-eye resolve on attempts 1 and 4.
  Expect rejections on 1 and 4, spatial pairs on 2–3 and 5–8, a TAA restart on 9,
  and history reuse on 10. This variant captures eleven attempts.

  In both recovery runs, all receipts must have `injectedCut: false` and
  `injectedDrop: false`. Attempt 0 may submit a spatial pair while TAA is warming
  up; if it uses TAA, both eyes must resolve with reusable history.
  Each rejection must record the fault name in `injectedStereoEyeFault` and have
  `selectedTaa: true`, `submitted: false`, `reusable: false`,
  `renderedEyes: 1`, a resolved left eye, and a null right eye. Presentation must
  report motion unavailable and no submitted world pair. Each spatial pair must
  submit two eyes with `selectedTaa: false`, `reusable: false` and both eyes'
  `taa` and `motionValid` false; presentation must report spatial and motion
  unavailable. On restart and reuse, require `submitted`, `selectedTaa`, and
  `reusable` true, both eyes resolved with valid motion, and presentation reporting
  completed TAA and current motion. Both eyes must report `resetHistory: true`
  and `jitterPhase: 0` on restart, then `resetHistory: false` and `jitterPhase: 1`
  on reuse.
- `first-world`: with `VULKANSTORY_HEADLESS_COMPOSITION_HOLD=1`, watch the visible
  mirror during loading. It should keep the loading image while the gate is
  held, even if a world eye has already rendered. The probe drops the first
  copied world pair after the hold. In `stereo-temporal-first-world.jsonl`, the
  failed submission must retain the loading panel; the first confirmed world
  submission must retire it. The regular captures still observe composed output
  rather than the held presentation image.

For controlled vendor comparisons only, set `VULKANSTORY_STEREO_SR_TRIAL` to
`dlss`, `fsr3`, `fsr4` or `xess` for one process with no temporal fault. Quality defaults
to `quality` (`VULKANSTORY_STEREO_SR_QUALITY`). Check that both eyes actually
submitted reduced plans in the client log. Use the simulated capture variables
above for diagnosis only. For real OpenXR, omit all simulated capture variables
and compare against a fresh launch without the trial. No trial qualifies a
provider without visual headset checks.

For an automated comparison, first capture `simulated-native` with no vendor
trial, then remove the fault variable and run one vendor per fresh directory.
Use the asymmetric dimensions above, leave the HUD visible and wait for the
automatic inventory comparison (`panel-eye1-after.png`). With Python, NumPy
and Pillow, run:

```powershell
python scripts\check-stereo-reconstruction.py --vendor fsr4 NATIVE_DIRECTORY TRIAL_DIRECTORY
python scripts\check-stereo-reconstruction.py --vendor fsr4 --failure FAILURE_DIRECTORY
```

For a separate upward-facing daylight capture with bright clouds and no
foreground in the upper 47% of each eye, run
`python scripts\check-stereo-reconstruction.py --clouds TRIAL_DIRECTORY`.
This checks the primary color before reconstruction on pairs 1–3. Do not use
night, clear-sky or obstructed views as a cloud regression fixture.

For the second run only, keep the trial selected and set
`VULKANSTORY_STEREO_TEMPORAL_FAULT=vendor-right-failure`. The second eye is
rejected after SDK dispatch on attempt 1. The next pair must be native.
Use `--mode` for non-default quality. The vendor check requires independent
SDK images and a submitted pair whose right eye consumed Multiview terrain
and liquid depth. For equal eye sizes, supply only the
trial directory to skip the asymmetric UI comparison. Use nearby textured
geometry: the equal-size check requires each SDK result to match its own
world input more closely than the opposite eye. A distant or flat scene
can be inconclusive and will fail this check. FSR 4 receipts check
separate timelines and slot reuse, not GPU execution times. Never use these
capture runs as headset benchmarks.

To test missing motion on the first vendor pair, keep the trial selected,
enable TAA for native recovery and set
`VULKANSTORY_STEREO_TEMPORAL_FAULT=vendor-first-motion`. Run
`python scripts\check-stereo-reconstruction.py --vendor dlss --mode balanced --first-motion TRIAL_DIRECTORY`
with the matching provider and mode. Attempt 0 must be withheld and attempt 1
must submit both eyes at native size with fresh histories.

For paired upscaler fallback, run `upscaler-unavailable`,
`upscaler-unavailable-spatial`, and `upscaler-right-failure` as separate simulated
client launches with the same capture variables and a fresh output directory for
each. These modes supply an unsaved stereo-only upscaler request. The spatial
variant makes pair TAA preparation unavailable; the failure variant rejects
the second eye on attempt 1 after the first eye has completed a simulated
reduced resolve. It captures 13 attempts, including native recovery and a
quality change. Run `scripts/check-stereo-reconstruction.py` on its directory
with the asymmetric sizes above. These fault probes never dispatch a vendor.
Leave the normal world's offscreen rendering and post effects enabled.

For each approved launch, set `$env:VULKANSTORY_STEREO_TEMPORAL_FAULT` to the
probe name, then use `Start-Process -FilePath (Join-Path $game 'Vintagestory.exe') -WorkingDirectory $game`
with `$game` set to the normal installed client directory. Load the same world
and wait for the capture before closing the client.

After each run, in the same PowerShell session that set the capture variables:

```powershell
function Read-Pair($attempt) {
    Get-Content -Raw (Join-Path $env:VULKANSTORY_HEADLESS_FRAMES ('stereo-temporal-{0:D4}.json' -f $attempt)) |
        ConvertFrom-Json
}
function Assert-Pair($attempt, $taa) {
    $pair = Read-Pair $attempt
    if (!$pair.submitted -or !$pair.stereoUpscalerRequested -or $pair.renderedEyes -ne 2 -or
        $pair.selectedTaa -ne $taa -or $pair.reusable -ne $taa) { throw "Unexpected pair $attempt" }
    foreach ($eye in 0,1) {
        $png = 'stereo-temporal-{0:D4}-eye{1}.png' -f $attempt, $eye
        if (!(Test-Path (Join-Path $env:VULKANSTORY_HEADLESS_FRAMES $png)) -or
            $null -eq $pair.eyes[$eye] -or $pair.eyes[$eye].taa -ne $taa) { throw "Invalid eye $eye on pair $attempt" }
    }
}
$fault = $env:VULKANSTORY_STEREO_TEMPORAL_FAULT
Assert-Pair 2 ($fault -ne 'upscaler-unavailable-spatial')
if ($fault -eq 'upscaler-right-failure') {
    $failed = Read-Pair 1
    if ($failed.submitted -or $failed.reusable -or !$failed.injectedUpscalerFailure -or
        $failed.renderedEyes -ne 1 -or !$failed.eyes[0].taa -or $null -ne $failed.eyes[1]) {
        throw 'Partial pair was not rejected after the left-eye resolve'
    }
    foreach ($eye in (Read-Pair 2).eyes) {
        if (!$eye.resolve.resetHistory -or $eye.resolve.jitterPhase -ne 0) { throw 'History did not restart' }
    }
}
```

Inspect both submitted eye PNGs. Repeat with asymmetric eye extents. To verify
desktop isolation, compare the renderer settings file hash before and after the
probes and compare requested/evaluated upscaling and TAA status in a desktop
world run before and after; unset the stereo and fault variables for desktop.
An existing profile with TAA off also verifies that the upscaler request alone
is enough for fallback TAA. A hash comparison does not require saving options.

#### God-ray residual coverage probe

The throwaway `-GodRayCoverageFrame <n>` probe is off by default and requires
hidden `-Stereo`, native masked god rays, and fragment subgroup basic and ballot
support. `<n>` is the renderer's device frame ID (including startup), **not**
the world frame selected by `-First`. The launcher disables GPU timestamps and
requires one `frames/god-ray-coverage.json` with both eyes at that device frame.

The coverage shader is built with `GODRAY_COVERAGE_PROBE` and the package
inventory must match the shader pack. A missing selected frame, disabled effect,
unsupported subgroup or mismatched pack is not a zero result. An odd eye extent
tests grid placement; distinct sun placement, not eye size alone, distinguishes
the two views for a coverage comparison.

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

### Outputs

| Path | Contents |
| --- | --- |
| `frames/frame-NNNNNN.ppm`, `.png` | Scheduled frames. PPM is bottom-up (GL row order), PNG is top-down |
| `frames/headless-result.json` | Completion record; scenario runs add `scenario-result.json` and `scenario-events.jsonl` |
| `frames/scenario-checkpoints.jsonl` | Named scenario checkpoints, with observed fields and their frame/session provenance |
| `attachments/` | `<slot>-<name>-<color<i>\|depth>-<format>.{ppm,pgm,pfm}`. Names come from `EnumFrameBuffer`, `SlotN` for extra targets, slots 40–43 for AO |
| `status/runtime-<pid>.jsonl` | Provider counters (SR frames, prepared FG frames, SDK-reported presents), game frame work-time percentiles (`frameWorkMs`) and performance-port counters (`performance`) |
| `bootstrap.jsonl`, `stdout.log`, `stderr.log` | Bootstrap events and child output |
| `data/` | Run data and logs |

After the child stops and result checks finish (including failures), cleanup removes only `data/Saves`, `data/Backups` and `data/BackupSaves`; use `-KeepSave` to retain them for save-related diagnostics.

`verify-headless-result.ps1` runs after the child exits. It checks the exit code,
timeout, frame counts, that the staged mod copy was the one loaded, world readiness
and the window state. If any check fails, the launcher fails. Passing means the
artifacts are complete, not that the images are correct, so inspect the PNGs. Later
frames show the world after chunk streaming has finished.

`python scripts/dev/ssim.py <dir-a> <dir-b> [--threshold 0.98] [--allowlist f.md]`
compares two attachment dumps by SSIM and mean absolute difference (requires
numpy).

### Scene draw observations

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

### Performance captures

Command scripts can use the packaged collector without adding a separate game launcher:

```text
@60 .vulkanstory profile start 10
@180 .vulkanstory set CloudCoordinateReuse false
@300 .vulkanstory set CloudCoordinateReuse true
@800 .vulkanstory profile status
```

Keep the session alive beyond the requested capture duration (for example, capture
world frame 900). Reports go to `%LOCALAPPDATA%\VulkanStory\Performance`, not the
run directory. The collector writes `capture.nettrace`, `report.json`,
`report.html`, `capture.speedscope.json`, process metrics and target identity.

Hidden frames deliberately wait up to a 33ms cadence. Screenshots, injected chat
commands and settings changes can also create frame-time spikes. Warm asset loading
and chunk streaming before comparing steady-state performance, use equivalent
camera/workload conditions, and distinguish those harness costs from game work.
Nested timing spans overlap; allocation ticks are estimates. Monitor events report
elapsed waits, while external/native stack samples are not CPU milliseconds.
No GPU execution timing is collected.
