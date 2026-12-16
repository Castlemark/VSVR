# Player guide

## What is installed

VulkanStory runs inside Vintage Story. On Windows, a `hostfxr.dll` shim beside
`Vintagestory.exe` activates it before the game creates its first window. The
runtime lives in `VulkanStory/`; two small game mods live in `Mods/`.
Installation adds these files alongside the official game files.

The current release targets Vintage Story 1.22.7 on Windows x64. Check the
[release page](https://github.com/KillerPixelCrew/VulkanStory/releases) for the
package you are installing. Multiplayer and compatibility with arbitrary mods
should not be assumed from singleplayer use.

## Install through the installer mod

1. Place `VulkanStory-Installer-0.1.5.zip` in the game's Mods folder, or your
   Vintage Story data directory's Mods folder. Leave the ZIP compressed.
2. Start the game and enter a world. The prompt runs after world loading finishes;
   it does not appear on the initial main menu.
3. Choose **Install**. The installer fetches GitHub's latest release metadata,
   downloads `VulkanStory-win-x64.zip`, checks its size and SHA256, and extracts
   the runtime into the folder containing the game executable.
4. Wait for the installed message, then close the game normally and start it again.
5. Remove the installer mod if you no longer need it.

Choose **Later** to keep playing without installing. Run `.vulkanstoryinstall`
in chat to reopen the dialog. Automatic prompting is limited by the mod instance;
an existing `VulkanStory/package.json` suppresses it.

The download requires internet access and write permission to the game directory.
The installer is for a fresh installation. It refuses to overwrite existing files,
including an existing `hostfxr.dll`. It does not update a running VulkanStory
installation or restart the game for you.

```mermaid
sequenceDiagram
    participant Player
    participant Mod as Installer mod
    participant GitHub
    participant Disk as Game folder
    Player->>Mod: Enter world
    Mod->>Player: Install or Later
    Player->>Mod: Install
    Mod->>GitHub: Latest release metadata
    GitHub-->>Mod: Windows archive URL, size, SHA256
    Mod->>GitHub: Download archive
    Mod->>Mod: Verify and validate destinations
    Mod->>Disk: Extract runtime, write shim last
    Mod->>Player: Close and restart the game
    Player->>Disk: Next normal launch activates runtime
```

## Install manually

1. Close the game, dedicated server and crash reporter.
2. Download the Windows client ZIP from the release page.
3. Extract it into the folder containing `Vintagestory.exe`, keeping the archive's
   directory structure. Do not extract the full client package into `Mods`.
4. Start the game with your usual shortcut.

The client archive and installer mod ZIP are different packages. The former
contains the whole runtime; the latter contains only the download dialog.

## Options and commands

Open **Options → VulkanStory** for VulkanStory settings. **VulkanStory** is a
top-level tab immediately after **Graphics**. Its settings use two columns when
there is room, and the active subtab stays pressed like the stock tabs. In a loaded
world, `.vulkanstory settings` opens the settings dialog and
`.vulkanstory controller` opens controller settings.

| Command | Purpose |
| --- | --- |
| `.vulkanstory status` | Show runtime and provider state, including unavailable features |
| `.vulkanstory settings` | Open renderer settings |
| `.vulkanstory controller` | Open controller configuration |
| `.vulkanstory set Upscaler xess` | Select XeSS reconstruction |
| `.vulkanstory set UpscalerQuality quality` | Select reconstruction quality |
| `.vulkanstory set FrameGeneration xess` | Request XeSS frame generation |
| `.vulkanstory set Taa true` | Request native TAA when vendor reconstruction is not active |
| `.vulkanstory profile start 30` | Record a 30-second performance capture |
| `.vulkanstory profile stop` | End an active capture early |
| `.vulkanstory profile status` | Show capture state and output location |
| `.vulkanstoryinstall` | Open the separate installer mod's dialog |

Setting names are case-insensitive in the command parser. Boolean values are
`true` and `false`; numeric values use a decimal point. Provider identifiers are
`off`, `dlss`, `fsr3`, `fsr4` and `xess` for reconstruction, and `off`, `dlss`,
`fsr3` and `xess` for frame generation.

The settings dialog previews changes. In Options, a note to the left of the
buttons explains what they do: **Save** persists changes and
**Cancel** restores the earlier preview state. Renderer enablement, native shaders, Streamline and OpenXR
initialization need a restart. Parallel chunk reads apply on the next world load.
Provider and quality changes otherwise apply through the runtime's control queue.
They can rebuild resources and briefly stall; initializing FSR or XeSS can take
several seconds.

## Understand the graphics controls

**Render scale** changes the size of the scene's internal render targets. It is a
fraction of width and height, not pixel count. At 0.5 scale, the scene has one
quarter as many pixels. An active upscaler chooses its own input dimensions from
the requested quality mode.

**TAA** combines jittered samples over successive real frames to reduce aliasing.
Vendor reconstruction performs its own temporal reconstruction, so native TAA is
not stacked over an active vendor upscaler.

**Frame generation** adds interpolated presentation images between real rendered
frames. It does not accelerate world simulation or make input updates occur at
the generated display rate. The real/generated counter reports renderer/provider
presentation counters, not a measurement of the monitor's physical scanout.

**GTAO** estimates local shadowing from depth and normals. The game's AO quality
must also permit AO; choosing GTAO does not force AO on when the relevant game
post-processing path is disabled.

See the [settings reference](settings-reference.md) for defaults and limits, and
[rendering](rendering.md) for the image flow behind these controls.

Terrain and entities follow the game's own draw path through VulkanStory. The
Performance page's terrain and entity occlusion switches are on by default and
apply live. They skip content hidden behind opaque terrain using a CPU depth
pyramid captured from a recent frame. Stereo keeps a separate history for each eye.

Particles use the game's CPU simulation and visual evolution, with vertex shaders
rendering geometry and motion vectors. Particle density and pool limits remain
live controls on the Performance page.

World generation and chunk meshing use the game's CPU paths. Singleplayer worldgen
can use per-pass workers with column leases and parallel Terrain columns with
independent workspaces, controlled by the Performance page.

**Enable VR** on the VulkanStory **VR** tab enables headset stereo after restarting with a
connected runtime. World rendering replays for each eye while shared world updates
advance once per frame. Built-in TAA uses a separate history for each eye.
**Submit reprojection data** optionally sends supported depth, player movement
and motion vectors after restart. It does not change SteamVR's frame rate settings.
Choose DLSS, FSR 3.1, FSR 4 or XeSS and quality under **Image** for both
desktop and VR. If unavailable, both eyes use native resolution without changing
your choice. Frame generation and vendor latency pacing stay off in VR. The stock HUD
appears in the headset. Main menus, world selection, and loading screens use a
curved stereo headset panel. Point with the left controller by default. To switch,
open **VR → Panels and controls → Use right hand as Primary Hand**. The pointing
hand's trigger (or select button) always clicks. Other assignments stay on their
physical controllers. If tracking drops mid-drag, release and press again.

Open **VR → Controller Layouts** and pick a controller and category. Select the
assignment next to an action. An asterisk marks a custom binding. In the editor,
choose **Press a control**, release held controls and follow the prompt, or pick
a control and optional modifier from the lists. Check which action would lose
its binding before confirming a replacement. Use the list for the pointing
trigger, which stays available for menu clicks. **Apply** previews a binding.
**Clear** leaves it unbound; **Restore default** returns to the standard layout
for that action. Confirm any replacement, then **Save** to keep your changes
or **Cancel** to restore your previous settings. Layouts are saved separately
for each controller type. Hold the modifier before pressing the other button.
If two combinations match the same press, neither activates.
Bindings live in VulkanStory, not in SteamVR Input's list of named actions.
Simple Controller supports Menu on either hand. Touch supports the left Menu
button, both squeezes and both stick clicks when the runtime exposes them.
Menu clicks and scrolling use the layout now. Gameplay bindings report input
but do not yet drive the player; use keyboard, mouse or gamepad for gameplay.

## Controllers and multiplayer

SDL discovers controllers and loads the bundled mapping database. Per-controller
profiles control axes, deadzones, gestures, radial actions, glyphs and optional
feedback. A local mapping file can supply corrections for an unrecognized device.

The client runtime is enough for digital controller movement. Analog movement
negotiates with the `vulkanstoryinput` companion on the server. The client package
includes it for the integrated singleplayer server. A dedicated server can install
the separate companion ZIP into its Mods directory. If negotiation is absent,
movement falls back to digital controls.

For a mapping report, include controller name/model, connection type, whether
Steam Input is involved, which action is wrong, and the mapping/profile used.
See [window and controllers](window-and-input.md).

## Disable, update and remove

Disabling VulkanStory in the mod manager takes effect on the next game launch.
Alternatively, set `Enabled=0` under `[Bootstrap]` in `VulkanStory/loader.ini`.
That bypasses the managed startup hook.

Close the game before updating or removing the runtime. The packaged tools can
verify ownership, make backups and preserve modified files:

```powershell
# Use actual absolute paths for your installation, extracted package and backup.
./VulkanStory/tools/deploy-runtime.ps1 -GameDirectory <game> -PackageDirectory <package> -BackupDirectory <fresh-backup>
./VulkanStory/tools/remove-runtime.ps1 -GameDirectory <game> -BackupDirectory <fresh-backup>
```

The backup must be a fresh directory outside the game directory. Removal detaches
the activation shim first and retains modified files. Saves and player settings
are not runtime payload and are left in place. Removing only the ordinary
`vulkanstory` mod folder does not remove the early runtime.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| No installer prompt | Enter a world; check that the installer mod is enabled and that `VulkanStory/package.json` is absent; try `.vulkanstoryinstall` |
| Download fails | Internet access, GitHub rate limits, available disk space and the displayed error |
| Installer refuses a file | Existing deployment or another shim; the installer will not overwrite it |
| Installed, but renderer unchanged | Close and restart; check the game version, mod enabled state, `loader.ini` and startup log |
| A provider is unavailable | `.vulkanstory status`, runtime DLLs, device capability and driver; requested selection is not proof that it is active |
| Brief hang on provider change | Allow initialization to finish; include logs if it fails or does not recover |
| Frame generation pauses | Menu/loading/pause, incomplete camera or motion data, resize, swapchain readiness or provider restrictions |
| Mod refused while Vulkan is active | Direct OpenGL/OpenTK use can be incompatible; see [mod integration](mod-integration.md) |
| Controller movement is always full-speed | Check companion negotiation; digital fallback does not carry analog magnitude |

For renderer problems, provide game and VulkanStory versions, GPU/driver, selected
settings, reproduction steps, and these logs:

- `%LOCALAPPDATA%/VulkanStory/Logs/bootstrap-*.jsonl`
- `<Vintage Story data directory>/Logs/client-main.log`

For Windows crashes, attach the report ZIP from
`%LOCALAPPDATA%/VulkanStory/Crashes`. It includes crash details and matching logs;
review it for private information before sharing.

For stutter or CPU problems, include a performance capture. A screenshot alone
does not explain stalls; a CPU trace alone does not establish GPU rendering cost.
Current reported defects belong in the [roadmap](ROADMAP.md).
