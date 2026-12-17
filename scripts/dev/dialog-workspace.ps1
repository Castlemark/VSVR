<#
.SYNOPSIS
Runs the stock Dialog Workspace smoke scenario in the normal Vintage Story client.
.DESCRIPTION
Uses a staged startup hook, the normal profile and installed mods, and the explicitly
designated disposable save. Both simulated eyes are 3504x3504. The child is hidden.
Pass -PreflightOnly to validate inputs without creating a run or starting the game.
Pass -LocomotionHz 90 or 120 to replay timed headset and controller samples.
Pass -PauseSlider to include the stock Graphics gamma slider drag scenario.
Pass -ControlDepthOnly to skip unrelated workspace geometry and inventory checks.
Pass -InventoryShelf by itself to run only the stock inventory shelf transfer checks.
Pass -MapReliefOnly to check stock zoom, stereo alignment, and world-anchored relief during a scripted pan.
Add -HighResolutionMapMesh to check the experimental 192 x 192 mesh without changing saved settings.
Pass -CreativeShelfOnly to check the stock clipped Creative Inventory shelf.
Pass -CharacterPreviewOnly to check the stock Character preview in stereo.
Pass -CharacterEquipmentOnly to check per-slot rendered depth on stock Character armor.
Pass -GameplayHotbarOnly to check the stock Gameplay HUD, its unset distance default,
and tracked-gaze and headset-fallback visibility in the composed stereo eyes.
Pass -GameplayHudPriorityOnly to check Gameplay HUD visibility, dialog priority and pointer input.
Pass -PassiveChatOnly to check stock chat channels, character anchoring, and dialog priority in both composed eyes.
Pass -MinimapOnly to check stock minimap gaze, map transitions, dialog priority, terrain disparity,
Map Height, world alignment after a scripted pan, and the flat fallback for missing elevation in both composed eyes.
Pass -GameplayCrosshairOnly to check stock reticle hit depth, clipping, and visibility in both composed eyes.
Pass -AimPromptsOnly to check stock target information and action hints in both composed eyes.
Pass -GameplayHotbarStockIconsOnly to check stationary stock icons, decorations, and independence from Inventory item lift.
Pass -GameplaySurvivalMetersOnly to check stock survival values, visibility, and depth shared with the hotbar.
Pass -DesktopHotbarOnly to check desktop scroll and reticle visibility with simulated mouse grab and OpenXR off.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageDirectory,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateRange(60,900)][int]$TimeoutSeconds = 300,
    [switch]$PreflightOnly,
    [ValidateSet(90,120)][int]$LocomotionHz,
    [switch]$DialogButtonsOnly,
    [switch]$FlightOnly,
    [switch]$OcclusionOnly,
    [switch]$PauseSlider,
    [switch]$ControlDepthOnly,
    [switch]$InventoryShelf,
    [switch]$MapReliefOnly,
    [switch]$HighResolutionMapMesh,
    [switch]$CreativeShelfOnly,
    [switch]$CharacterPreviewOnly,
    [switch]$CharacterEquipmentOnly,
    [switch]$GameplayHotbarOnly,
    [switch]$DesktopHotbarOnly,
    [switch]$GameplayHudPriorityOnly,
    [switch]$PassiveChatOnly,
    [switch]$MinimapOnly,
    [switch]$GameplayCrosshairOnly,
    [switch]$AimPromptsOnly,
    [Alias('GameplayHotbarItemDepthOnly')][switch]$GameplayHotbarStockIconsOnly,
    [switch]$GameplaySurvivalMetersOnly
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\stereo-harness-common.ps1"
$hudRoutes = @($DesktopHotbarOnly, $GameplayHotbarOnly, $GameplayHotbarStockIconsOnly,
    $GameplaySurvivalMetersOnly, $GameplayHudPriorityOnly, $PassiveChatOnly, $MinimapOnly,
    $GameplayCrosshairOnly, $AimPromptsOnly, $LocomotionHz, $DialogButtonsOnly, $FlightOnly, $OcclusionOnly | Where-Object { $_ })
if ($hudRoutes.Count -gt 0 -and
    ($PauseSlider -or $ControlDepthOnly -or $InventoryShelf -or $MapReliefOnly -or $CreativeShelfOnly -or
     $CharacterPreviewOnly -or $CharacterEquipmentOnly -or $hudRoutes.Count -gt 1)) {
    throw 'Run each Gameplay HUD check separately from the other focused routes.'
}
if ($HighResolutionMapMesh -and -not $MapReliefOnly) { throw 'Use -HighResolutionMapMesh with -MapReliefOnly.' }
if (($CharacterPreviewOnly -or $CharacterEquipmentOnly) -and
    ($CreativeShelfOnly -or $InventoryShelf -or $ControlDepthOnly -or $PauseSlider -or $MapReliefOnly -or
        ($CharacterPreviewOnly -and $CharacterEquipmentOnly))) {
    throw 'Run the Character preview and equipment checks separately from each other and the other focused routes.'
}
if ($InventoryShelf -and ($ControlDepthOnly -or $PauseSlider)) {
    throw 'Run -InventoryShelf separately from -ControlDepthOnly and -PauseSlider.'
}
if ($MapReliefOnly -and ($InventoryShelf -or $ControlDepthOnly -or $PauseSlider)) {
    throw 'Run -MapReliefOnly separately from the other focused routes.'
}
if ($CreativeShelfOnly -and ($InventoryShelf -or $ControlDepthOnly -or $PauseSlider -or $MapReliefOnly)) {
    throw 'Run -CreativeShelfOnly separately from the other focused routes.'
}
$save = 'PCVR_Disposable_Test_2026-11-06'
$game = Join-Path $env:APPDATA 'Vintagestory'
$profile = Join-Path $env:APPDATA 'VintagestoryData'
$artifacts = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\artifacts'))
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$managed = Join-Path ($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PackageDirectory)) 'VulkanStory\managed'
$hook = Join-Path $managed 'VulkanStory.Bootstrap.dll'
$integration = Join-Path $managed 'VulkanStory.Game.dll'
$mode = 'VULKANSTORY_DIALOG_WORKSPACE_HARNESS'

if (-not [Environment]::Is64BitProcess) { throw 'Use 64-bit PowerShell.' }
Assert-FreshStereoHarnessOutput $artifacts $output
foreach ($file in @($hook, $integration, (Join-Path $managed 'profiles\vs-1.22.7-win-x64.json'),
        (Join-Path $game 'Vintagestory.dll'), (Join-Path $game 'Vintagestory.runtimeconfig.json'),
        (Join-Path $game 'Vintagestory.deps.json'), (Join-Path $profile "Saves\$save.vcdbs"))) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required file is missing: $file" }
}
# An older package must never start the stock world without the process-local guards.
foreach ($assembly in @($hook, $integration)) {
    $bytes = [IO.File]::ReadAllBytes($assembly)
    if (-not [Text.Encoding]::Unicode.GetString($bytes).Contains($mode) -and
        -not [Text.Encoding]::Unicode.GetString($bytes, 1, $bytes.Length - 1).Contains($mode)) {
        throw "Stage a candidate with Dialog Workspace harness support: $assembly"
    }
    if (($InventoryShelf -or $CharacterEquipmentOnly -or $hudRoutes.Count -gt 0) -and
        $assembly -eq $integration) {
        $marker = if ($DialogButtonsOnly) { 'VULKANSTORY_DIALOG_BUTTONS' }
            elseif ($FlightOnly) { 'VULKANSTORY_FLIGHT' }
            elseif ($OcclusionOnly) { 'VULKANSTORY_OCCLUSION' }
            elseif ($LocomotionHz) { 'VULKANSTORY_LOCOMOTION_HZ' }
            elseif ($GameplayHudPriorityOnly) { 'VULKANSTORY_GAMEPLAY_HUD_PRIORITY_HARNESS' }
            elseif ($PassiveChatOnly) { 'VULKANSTORY_PASSIVE_CHAT_HARNESS' }
            elseif ($MinimapOnly) { 'VULKANSTORY_MINIMAP_HARNESS' }
            elseif ($GameplayCrosshairOnly) { 'VULKANSTORY_GAMEPLAY_CROSSHAIR_HARNESS' }
            elseif ($AimPromptsOnly) { 'VULKANSTORY_AIM_PROMPTS_HARNESS' }
            elseif ($DesktopHotbarOnly) { 'VULKANSTORY_DESKTOP_HOTBAR_HARNESS' }
            elseif ($GameplayHotbarStockIconsOnly) { 'VULKANSTORY_GAMEPLAY_HOTBAR_ITEM_DEPTH_HARNESS' }
            elseif ($GameplaySurvivalMetersOnly) { 'VULKANSTORY_GAMEPLAY_SURVIVAL_METER_HARNESS' }
            elseif ($GameplayHotbarOnly) { 'VULKANSTORY_GAMEPLAY_HOTBAR_HARNESS' }
            elseif ($CharacterEquipmentOnly) { 'VULKANSTORY_CHARACTER_EQUIPMENT_HARNESS' }
            else { 'VULKANSTORY_INVENTORY_SHELF_HARNESS' }
        if (-not [Text.Encoding]::Unicode.GetString($bytes).Contains($marker) -and
            -not [Text.Encoding]::Unicode.GetString($bytes, 1, $bytes.Length - 1).Contains($marker)) {
            throw "Stage a candidate with $marker support: $integration"
        }
    }
}
$database = Get-Item -LiteralPath (Join-Path $profile "Saves\$save.vcdbs")
if (($database.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    ($database.Directory.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    ($database.Directory.Parent.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Disposable save and profile must not be reparse points.'
}
$dotnet = (Get-Command dotnet.exe -CommandType Application).Source
Assert-NoStereoHarnessGame
if ($PreflightOnly) {
    $eyeSize = if (-not $DesktopHotbarOnly) { '3504x3504' }
    [ordered]@{ pass = $true; childStarted = $false; world = $save; eyeSize = $eyeSize; input = 'simulated' } |
        ConvertTo-Json -Compress
    return
}

$mutex = [Threading.Mutex]::new($false, 'Local\VulkanStory.DialogWorkspaceHarness')
$ownsMutex = $false
$child = $null
$locks = [Collections.Generic.List[IO.FileStream]]::new()
try {
    $ownsMutex = $mutex.WaitOne(0)
    if (-not $ownsMutex) { throw 'Another Dialog Workspace harness owns the normal profile.' }
    Assert-NoStereoHarnessGame
    # Do not read settings contents. Hold read-sharing handles against direct writes/replacements
    # of existing settings, mod config, and unrelated world databases.
    $protected = @(Get-ChildItem -LiteralPath $profile -File | Where-Object { $_.Extension -in '.json','.bkp' })
    $protected += @(Get-ChildItem -LiteralPath (Join-Path $profile 'ModConfig') -File -Recurse)
    $protected += @(Get-ChildItem -LiteralPath (Join-Path $profile 'Saves') -File |
        Where-Object { $_.Name -notin @("$save.vcdbs","$save.vcdbs-wal","$save.vcdbs-shm","$save.vcdbs-journal") })
    foreach ($file in $protected) {
        $locks.Add([IO.File]::Open($file.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read))
    }
    New-Item -ItemType Directory -Path $output | Out-Null
    $logs = Join-Path $output 'game-logs'
    New-Item -ItemType Directory -Path $logs | Out-Null
    $info = [Diagnostics.ProcessStartInfo]::new($dotnet)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.WorkingDirectory = $game
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    # All arguments are fixed paths or a fixed save basename, not user-supplied game options.
    $info.Arguments = 'exec --runtimeconfig "{0}\Vintagestory.runtimeconfig.json" --depsfile "{0}\Vintagestory.deps.json" "{0}\Vintagestory.dll" --logPath "{1}" --openWorld "{2}"' -f $game,$logs,$save
    foreach ($name in @($info.EnvironmentVariables.Keys)) {
        if ($name -match '^(VULKANSTORY_|DOTNET_STARTUP_HOOKS$)') { $info.EnvironmentVariables.Remove($name) }
    }
    $info.EnvironmentVariables['DOTNET_STARTUP_HOOKS'] = $hook
    $info.EnvironmentVariables[$mode] = '1'
    if ($LocomotionHz) { $info.EnvironmentVariables['VULKANSTORY_LOCOMOTION_HZ'] = "$LocomotionHz" }
    if ($DialogButtonsOnly) { $info.EnvironmentVariables['VULKANSTORY_DIALOG_BUTTONS'] = '1' }
    if ($FlightOnly) { $info.EnvironmentVariables['VULKANSTORY_FLIGHT'] = '1' }
    if ($OcclusionOnly) { $info.EnvironmentVariables['VULKANSTORY_OCCLUSION'] = '1' }
    if ($PauseSlider) { $info.EnvironmentVariables['VULKANSTORY_PAUSE_SLIDER_HARNESS'] = '1' }
    if ($MapReliefOnly) {
        $info.EnvironmentVariables['VULKANSTORY_MAP_RELIEF_HARNESS'] = '1'
        $info.EnvironmentVariables['VULKANSTORY_VULKAN_STATS'] = Join-Path $output 'map-vulkan-stats.log'
        if ($HighResolutionMapMesh) { $info.EnvironmentVariables['VULKANSTORY_HIGH_RESOLUTION_MAP_MESH_HARNESS'] = '1' }
    }
    if ($CreativeShelfOnly) { $info.EnvironmentVariables['VULKANSTORY_CREATIVE_SHELF_HARNESS'] = '1' }
    if ($CharacterPreviewOnly) { $info.EnvironmentVariables['VULKANSTORY_CHARACTER_PREVIEW_HARNESS'] = '1' }
    if ($CharacterEquipmentOnly) { $info.EnvironmentVariables['VULKANSTORY_CHARACTER_EQUIPMENT_HARNESS'] = '1' }
    if ($GameplaySurvivalMetersOnly) { $info.EnvironmentVariables['VULKANSTORY_GAMEPLAY_SURVIVAL_METER_HARNESS'] = '1' }
    if ($GameplayHotbarOnly) { $info.EnvironmentVariables['VULKANSTORY_GAMEPLAY_HOTBAR_HARNESS'] = '1' }
    if ($GameplayHudPriorityOnly) { $info.EnvironmentVariables['VULKANSTORY_GAMEPLAY_HUD_PRIORITY_HARNESS'] = '1' }
    if ($PassiveChatOnly) { $info.EnvironmentVariables['VULKANSTORY_PASSIVE_CHAT_HARNESS'] = '1' }
    if ($MinimapOnly) { $info.EnvironmentVariables['VULKANSTORY_MINIMAP_HARNESS'] = '1' }
    if ($GameplayCrosshairOnly) { $info.EnvironmentVariables['VULKANSTORY_GAMEPLAY_CROSSHAIR_HARNESS'] = '1' }
    if ($AimPromptsOnly) { $info.EnvironmentVariables['VULKANSTORY_AIM_PROMPTS_HARNESS'] = '1' }
    if ($GameplayHotbarStockIconsOnly) { $info.EnvironmentVariables['VULKANSTORY_GAMEPLAY_HOTBAR_ITEM_DEPTH_HARNESS'] = '1' }
    if ($ControlDepthOnly) { $info.EnvironmentVariables['VULKANSTORY_DIALOG_CONTROL_DEPTH_ONLY'] = '1' }
    if ($InventoryShelf) { $info.EnvironmentVariables['VULKANSTORY_INVENTORY_SHELF_HARNESS'] = '1' }
    $info.EnvironmentVariables['VULKANSTORY_HEADLESS'] = '1'
    if ($DesktopHotbarOnly) {
        $info.EnvironmentVariables['VULKANSTORY_DESKTOP_HOTBAR_HARNESS'] = '1'
        $display = 'desktop, OpenXR off'
    } else {
        $info.EnvironmentVariables['VULKANSTORY_HEADLESS_STEREO'] = '1'
        $info.EnvironmentVariables['VULKANSTORY_HEADLESS_STEREO_SIZE'] = '3504x3504'
        $display = 'simulated 3504x3504 per eye'
    }
    $info.EnvironmentVariables['VULKANSTORY_HEADLESS_TIMEOUT'] = "$($TimeoutSeconds - 20)"
    $info.EnvironmentVariables['VULKANSTORY_HEADLESS_FRAMES'] = $output
    $info.EnvironmentVariables['VULKANSTORY_HEADLESS_EXIT_WHEN_DONE'] = '1'
    $info.EnvironmentVariables['VULKANSTORY_BOOTSTRAP_LOG'] = Join-Path $output 'bootstrap.jsonl'
    $info.EnvironmentVariables['VULKANSTORY_CRASH_DIRECTORY'] = Join-Path $output 'crash'
    Assert-NoStereoHarnessGame
    $child = [Diagnostics.Process]::Start($info)
    $stdout = $child.StandardOutput.ReadToEndAsync()
    $stderr = $child.StandardError.ReadToEndAsync()
    Write-Host "Dialog Workspace PID $($child.Id): normal profile, $save, $display."
    try {
        if (-not $child.WaitForExit($TimeoutSeconds * 1000)) {
            Stop-Process -Id $child.Id
            $null = $child.WaitForExit(10000)
            throw "Owned game process exceeded ${TimeoutSeconds}s."
        }
    } finally {
        if ($stdout.Wait(5000)) { [IO.File]::WriteAllText((Join-Path $output 'stdout.txt'), $stdout.Result) }
        if ($stderr.Wait(5000)) { [IO.File]::WriteAllText((Join-Path $output 'stderr.txt'), $stderr.Result) }
    }
    if ($child.ExitCode -ne 0) { throw "Owned game exited $($child.ExitCode); see $output." }
    $receipt = Join-Path $output 'dialog-workspace-result.json'
    $result = Read-StereoHarnessResult $receipt 'Dialog Workspace'
    if ($OcclusionOnly -and @($result.checks | Where-Object { $_.scenario -like 'Occlusion/*' -and $_.status -eq 'pass' }).Count -ne 22) {
        throw "Missing stereo occlusion evidence in $receipt."
    }
    if ($FlightOnly) {
        foreach ($phase in 'Single','Toggle','Forward','Backward','Restore') {
            if (@($result.checks | Where-Object { $_.scenario -eq "Flight/$phase" -and $_.status -eq 'pass' }).Count -ne 1) {
                throw "Missing flight evidence for $phase in $receipt."
            }
        }
    }
    if ($DialogButtonsOnly) {
        foreach ($button in 'Inventory','WorldMap','Character','Pause') {
            foreach ($action in 'Open','Close') {
                if (@($result.checks | Where-Object { $_.scenario -eq "DialogButtons/$button/$action" -and $_.status -eq 'pass' }).Count -ne 1) {
                    throw "Missing dialog evidence for $button/$action in $receipt."
                }
            }
        }
    }
    if ($LocomotionHz) {
        $motion = @($result.checks | Where-Object { $_.scenario -eq 'Locomotion' -and $_.status -eq 'pass' })
        if ($motion.Count -ne 1 -or $motion[0].detail.hz -ne $LocomotionHz -or
            $motion[0].detail.frames -ne 218 * $LocomotionHz / 10) { throw "Incomplete locomotion evidence: $receipt" }
        foreach ($phase in 'Stand','Lean','Centre','Step','Sneak','DesktopRelease','Both','Crouch','Rise',
            'Reverse','Unwind','HeadTurn','Snap','Blind','Clear','Offset','Lost','Found','Hold','Unfocused',
            'Refocus','Neutral','Fresh','Jump','Climb','Dismount','Stick','Combined','ThinDoor','Torso',
            'NearClip','Layout300','Layout479','Layout480','Layout720') {
            if (@($result.checks | Where-Object { $_.scenario -eq "Locomotion/$phase" -and $_.status -eq 'pass' }).Count -ne 1) {
                throw "Missing locomotion evidence for $phase in $receipt."
            }
        }
    }
    if ($DesktopHotbarOnly) {
        $check = @($result.checks | Where-Object { $_.scenario -eq 'DesktopHotbar' -and $_.status -eq 'pass' })
        if ($check.Count -ne 1 -or $check[0].detail.before -eq $check[0].detail.after -or
            $check[0].detail.desktopBeforeAim -lt 45 -or $check[0].detail.desktopAfterAim -lt 45 -or
            $null -eq $check[0].detail.hiddenAim -or $check[0].detail.hiddenAim -gt 20) {
            throw "Desktop hotbar selection or crosshair evidence missing; see $receipt."
        }
        foreach ($step in @('before', 'after', 'ungrabbed')) {
            if (-not (Test-Path -LiteralPath (Join-Path $output "desktop-hotbar-$step.png") -PathType Leaf)) {
                throw "Desktop hotbar $step capture is missing."
            }
        }
    }
    if ($GameplayHotbarOnly) {
        foreach ($stage in @('FixedLayout', 'Farther', 'GazeAway', 'GazeHeld', 'HiddenAgain', 'HeadFallback',
                'Recenter', 'SlowHold', 'SlowFade', 'SlowHidden')) {
            $check = @($result.checks | Where-Object { $_.scenario -eq "GameplayHotbar/$stage" -and $_.status -eq 'pass' })
            if ($check.Count -ne 1 -or
                ($stage -in @('FixedLayout', 'HeadFallback') -and (@($check[0].detail.defaultLayout.eye) -join ',') -ne '0,1')) {
                throw "Gameplay HUD stereo evidence missing for $stage; see $receipt."
            }
        }
    }
    if ($GameplayHudPriorityOnly) {
        foreach ($stage in @('Gameplay', 'Loading', 'Pause', 'Settings', 'ResumeHidden', 'Resume', 'Inventory',
                'Chest', 'Overlap', 'Gesture', 'Pointer', 'MainMenu')) {
            $check = @($result.checks | Where-Object {
                $_.scenario -eq "GameplayHudPriority/$stage" -and $_.status -eq 'pass'
            })
            if ($check.Count -ne 1) { throw "Gameplay HUD priority evidence missing for $stage; see $receipt." }
        }
    }
    if ($GameplayCrosshairOnly -or $AimPromptsOnly) {
        $prefix = if ($AimPromptsOnly) { 'AimPrompts' } else { 'GameplayCrosshair' }
        if ($GameplayCrosshairOnly) {
            $clip = @($result.checks | Where-Object { $_.scenario -eq 'GameplayCrosshair/PartialClip' })
            if ($clip.Count -ne 1 -or $clip[0].status -ne 'pass' -or
                $clip[0].edge.outside -notin 2..5 -or $clip[0].edge.edgePixels -le 0 -or
                @($clip[0].locations).Count -ne 2 -or $clip[0].locations[1].X -le 0 -or $clip[0].locations[1].Y -le 0) {
                throw "Expected partial clipping in the left eye and a full reticle in the right eye; see $receipt."
            }
        }
        foreach ($stage in @('NearBlock', 'OffsetBlock', 'FarBlock', 'NearEntity', 'HelpBehind', 'HelpCenter', 'HeadTurn', 'TooNear', 'Offscreen', 'Miss',
                'Dialog', 'Hidden', 'Pause', 'Settings', 'loading', 'front end')) {
            $check = @($result.checks | Where-Object { $_.scenario -eq "$prefix/$stage" })
            if ($check.Count -ne 1 -or $check[0].status -ne 'pass') {
                throw "Expected one passing stereo receipt for $prefix/$stage; see $receipt."
            }
            if ($AimPromptsOnly) {
                if ($check[0].glyphEvidenceVersion -ne 4) {
                    throw "Expected current Aim Prompts glyph evidence for $stage; see $receipt."
                }
                if ($stage -in @('NearEntity', 'HeadTurn')) {
                    $changes = @($check[0].targetChange)
                    if ($changes.Count -ne 2 -or ($changes.eye -join ',') -ne '0,1' -or
                        @($changes | Where-Object { $_.glyphDifference -gt 0.2 -and $_.glyphDifference -le 2 }).Count -ne 2) {
                        throw "Expected changed Aim Prompts glyphs in both eyes for $stage; see $receipt."
                    }
                }
                if ($stage -in @('Dialog', 'Pause', 'Settings', 'loading', 'front end')) {
                    $samples = @($check[0].suppression)
                    if ($samples.Count -ne 2 -or ($samples.eye -join ',') -ne '0,1' -or
                        @($samples | Where-Object {
                            $_.infoAbsent -eq $true -and $_.helpAbsent -eq $true -and $_.alternateHelpAbsent -eq $true
                        }).Count -ne 2) {
                        throw "Expected Aim Prompts suppression evidence in both eyes for $stage; see $receipt."
                    }
                }
                if ($stage -in @('loading', 'front end')) { continue }
                foreach ($kind in @('info', 'help')) {
                    $samples = @($check[0].$kind)
                    if ($samples.Count -ne 2 -or @($samples | Where-Object {
                        $null -ne $_.X -and $null -ne $_.Y -and $null -ne $_.Width -and $null -ne $_.Ink
                    }).Count -ne 2) {
                        throw "Expected two populated Aim Prompts $kind samples for $stage; see $receipt."
                    }
                }
            }
        }
        if ($AimPromptsOnly) {
            $mirror = @($result.checks | Where-Object { $_.scenario -eq 'AimPrompts/MirrorTargetInfo' })
            if ($mirror.Count -ne 1 -or $mirror[0].status -ne 'pass' -or $mirror[0].mirrorInk -le 35 -or
                ($mirror[0].stereoStockInk -join ',') -ne '0,0') {
                throw "Expected stock target information in the mirror only at its flat coordinates; see $receipt."
            }
            $faded = @($result.checks | Where-Object { $_.scenario -eq 'AimPrompts/HelpCenter' })[0].help
            $normal = @($result.checks | Where-Object { $_.scenario -eq 'AimPrompts/NearEntity' })[0].help
            for ($eye = 0; $eye -lt 2; $eye++) {
                if ($faded[$eye].Ink -le 35 -or $faded[$eye].Ink -ge [math]::Floor($normal[$eye].Ink / 2)) {
                    throw "Expected visible, attenuated hint ink in both eyes; see $receipt."
                }
            }
        }
    }
    if ($MinimapOnly) {
        foreach ($stage in @('UnmarkedControl', 'Loading', 'Menu')) {
            $check = @($result.checks | Where-Object { $_.scenario -eq "GameplayMinimap/$stage" })
            $samples = @($check[0].transition)
            if ($check.Count -ne 1 -or $check[0].status -ne 'pass' -or $samples.Count -ne 2 -or
                ($samples.eye -join ',') -ne '0,1' -or @($samples | Where-Object {
                    $_.reference -le 100 -or $null -eq $_.matches -or $_.matches -lt 0 -or $_.matches -gt $_.reference -or
                    ($stage -eq 'UnmarkedControl' -and $_.matches * 4 -lt $_.reference * 3) -or
                    ($stage -ne 'UnmarkedControl' -and $_.matches * 20 -ge $_.reference)
                }).Count -ne 0) {
                throw "Expected qualified unmarked minimap artwork evidence for $stage; see $receipt."
            }
        }
        foreach ($stage in @('ReliefFlat', 'ReliefLow', 'ReliefHigh', 'ReliefMissing', 'ReliefMixed', 'ReliefPannedFlat', 'ReliefPannedHigh',
                'Hotbar', 'BeforeMapOnly', 'MapOnlyGlance', 'TurnHead', 'TurnCharacter', 'UnmarkedHidden', 'UnmarkedMap', 'StockOff', 'ReturnOff',
                'SettingEnabledWhileOpen', 'SettingDisabledWhileOpen',
                'BeforeFallback', 'Fallback', 'FullMap', 'FirstGlance', 'BriefGlance', 'BriefHold', 'BeforeExpiry', 'Leaving',
                'DepthBaseline', 'DepthBacking', 'Depth', 'GazeBoundaryMiss', 'GazeBoundaryHit', 'BeforePause', 'Pause', 'Settings')) {
            $check = @($result.checks | Where-Object { $_.scenario -eq "GameplayMinimap/$stage" })
            if ($check.Count -ne 1 -or $check[0].status -ne 'pass' -or @($check[0].eyes).Count -ne 2 -or
                ($stage -like 'Relief*' -and @($check[0].levelEyes).Count -ne 2) -or
                ($stage -notlike 'Relief*' -and $stage -notin @('TurnHead', 'TurnCharacter', 'Fallback', 'GazeBoundaryMiss', 'GazeBoundaryHit', 'BeforePause', 'Pause', 'Settings') -and
                    (@($check[0].artwork).Count -ne 2 -or @($check[0].hotbar).Count -ne 2))) {
                throw "Expected one passing two-eye receipt for GameplayMinimap/$stage; see $receipt."
            }
            if ($stage -in @('Hotbar', 'BeforeMapOnly', 'MapOnlyGlance')) {
                $probe = $check[0]
                $visible = $stage -ne 'BeforeMapOnly'
                $matchesVisibility = { $null -ne $_ -and (($visible -and $_ -gt 100) -or (-not $visible -and $_ -eq 0)) }
                $mapMatch = @($probe.artwork | Where-Object $matchesVisibility)
                $hotbarMatch = @($probe.hotbar | Where-Object $matchesVisibility)
                if ($null -eq $probe.hotbarDistanceCm -or $probe.hotbarDistanceCm -lt 10 -or $probe.hotbarDistanceCm -gt 80 -or
                    $mapMatch.Count -ne 2 -or $hotbarMatch.Count -ne 2) {
                    throw "Expected shared two-eye visibility at the settings-driven HUD distance for $stage; see $receipt."
                }
            }
            if ($stage -in @('SettingEnabledWhileOpen', 'SettingDisabledWhileOpen')) {
                $enabled = $stage -eq 'SettingEnabledWhileOpen'
                $matching = @($check[0].artwork | Where-Object { if ($enabled) { $_ -gt 100 } else { $_ -eq 0 } })
                if ($check[0].openHudSetting -isnot [bool] -or $check[0].openHudSetting -ne $enabled -or $matching.Count -ne 2) {
                    throw "Expected the open minimap to draw only with its stock setting enabled; see $receipt."
                }
            }
            if ($stage -eq 'BeforeFallback' -and @($check[0].artwork | Where-Object {
                $null -ne $_ -and $_ -eq 0
            }).Count -ne 2) {
                throw "Expected a fully dark minimap region in both eyes before headset fallback; see $receipt."
            }
            if ($stage -eq 'FullMap' -and (@($check[0].fullMapEyes).Count -ne 2 -or
                ($check[0].artwork -join ',') -ne '0,0' -or $null -eq $check[0].zoom.Before -or
                $check[0].zoom.After -le $check[0].zoom.Before -or $check[0].zoom.Retained -ne $check[0].zoom.After)) {
                throw "Expected a full map with retained stock zoom and no passive minimap artwork; see $receipt."
            }
            if ($stage -in @('GazeBoundaryMiss', 'GazeBoundaryHit') -and @($check[0].eyes | Where-Object {
                $null -ne $_.Count -and (($stage -eq 'GazeBoundaryMiss' -and $_.Count -lt 4) -or
                    ($stage -eq 'GazeBoundaryHit' -and $_.Count -gt 10))
            }).Count -ne 2) {
                throw "Expected composed gaze-origin evidence in both eyes for $stage; see $receipt."
            }
            if ($stage -in @('ReliefFlat', 'ReliefHigh', 'ReliefMixed') -and (@($check[0].seamEyes).Count -ne 2 -or
                @($check[0].seamEyes | Where-Object { $_.Count -gt 10 -and $null -ne $_.X -and $null -ne $_.Y }).Count -ne 2)) {
                throw "Expected visible mixed-elevation seam evidence in both eyes for $stage; see $receipt."
            }
            if ($stage -eq 'BeforePause' -and @($check[0].eyes | Where-Object { $_.Strength -ge 220 }).Count -ne 2) {
                throw "Expected a visible map marker in both eyes before Pause; see $receipt."
            }
            if ($stage -in @('Pause', 'Settings') -and (@($check[0].pauseSamples).Count -ne 4 -or
                @($check[0].pauseSamples | Where-Object { $_.Count -eq 2 -and
                    $null -ne $_[0] -and $null -ne $_[1] -and $_[0] -le 8 -and $_[1] -le 8 }).Count -ne 4)) {
                throw "Expected no residual map marker in either eye starting on the first composed $stage frame; see $receipt."
            }
            if (($stage -eq 'FirstGlance' -and @($check[0].fade).Count -ne 4) -or
                ($stage -eq 'BriefGlance' -and @($check[0].fade).Count -ne 1) -or
                ($stage -eq 'BriefHold' -and @($check[0].fade).Count -ne 4) -or
                ($stage -eq 'Leaving' -and @($check[0].fade).Count -ne 7) -or
                ($stage -like 'Depth*' -and @($check[0].aim).Count -ne 2)) {
                throw "Expected composed minimap fade or fixed aim evidence for $stage; see $receipt."
            }
        }
    }
    if ($PassiveChatOnly) {
        foreach ($stage in @('Closed', 'Loading', 'FirstMessage', 'AlternateChannel', 'Updated', 'HeadTurn',
                'CharacterTurn', 'Near', 'Thick', 'Focused', 'Unfocused', 'OverlapReference', 'DesktopMirror', 'Overlap', 'PointerSetup', 'Gesture',
                'Pause', 'Settings', 'Menu')) {
            $check = @($result.checks | Where-Object { $_.scenario -eq "PassiveChat/$stage" -and $_.status -eq 'pass' })
            if ($check.Count -ne 1) { throw "Passive chat stereo evidence missing for $stage; see $receipt." }
        }
    }
    if ($GameplayHotbarStockIconsOnly) {
        foreach ($stage in @('Empty', 'Items', 'Stationary', 'Counts', 'SelectFirst', 'FirstSelectedStationary',
                'SelectSecond', 'SecondSelectedStationary', 'StockReference', 'ZeroLift')) {
            $check = @($result.checks | Where-Object { $_.scenario -eq "GameplayHotbarItemDepth/$stage" -and $_.status -eq 'pass' })
            if ($check.Count -ne 1 -or $check[0].detail.left.Eye -ne 0 -or $check[0].detail.right.Eye -ne 1) {
                throw "Gameplay HUD stock icon evidence missing for $stage; see $receipt."
            }
        }
    }
    if ($GameplaySurvivalMetersOnly) {
        $check = @($result.checks | Where-Object { $_.scenario -eq 'GameplaySurvivalMeters' -and $_.status -eq 'pass' })
        if ($check.Count -ne 1 -or $check[0].detail.low.Count -ne 2 -or $check[0].detail.high.Count -ne 2) {
            throw "Survival meter evidence missing from the final stereo eyes; see $receipt."
        }
    }
    if ($InventoryShelf) {
        foreach ($stage in @('Take', 'MoveToInventory', 'Retake', 'Return')) {
            $check = @($result.checks | Where-Object { $_.scenario -eq $stage -and $_.status -eq 'pass' })
            if ($check.Count -ne 1 -or -not $check[0].detail.shelf.noDroppedStack -or
                $check[0].detail.shelf.disparity -le 0 -or
                ($stage -eq 'Return' -and -not $check[0].detail.serverReturnVerified)) {
                throw "Inventory Shelf evidence missing for $stage; see $receipt."
            }
        }
    }
    if ($CharacterEquipmentOnly) {
        $check = @($result.checks | Where-Object { $_.scenario -eq 'Character' -and $_.status -eq 'pass' })
        if ($check.Count -ne 1 -or $check[0].detail.kind -ne 'equipment-stereo') {
            throw "Rendered Character Equipment evidence missing; see $receipt."
        }
        $detail = $check[0].detail
        $fixture = [ordered]@{
            armorSlotsHead = 'armor-head-plate-tinbronze'
            armorSlotsBody = 'armor-body-lamellar-copper'
            rightSlots = 'clothes-hand-heavy-leather-gloves'
        }
        if ($detail.centered.frameId -le 0 -or $detail.oblique.frameId -le $detail.centered.frameId -or
            $detail.obliqueOffset -lt 0.20 -or $detail.obliqueYaw -lt 0.20) {
            throw "Distinct Character Equipment poses missing; see $receipt."
        }
        foreach ($poseName in @('centered', 'oblique')) {
            $pose = $detail.$poseName
            if ($pose.pose -ne $poseName -or @($pose.source.slots).Count -ne $fixture.Count -or
                -not $pose.source.precisionSufficient -or -not $pose.source.monoControlRejected -or
                -not $pose.source.unequalControlRejected -or @($pose.composedEyes).Count -ne 2) {
                throw "Character Equipment source/eyes missing at $poseName; see $receipt."
            }
            foreach ($slot in $fixture.Keys) {
                $source = @($pose.source.slots | Where-Object { $_.Slot -eq $slot -and $_.Item -eq $fixture[$slot] })
                if ($source.Count -ne 1) { throw "Character Equipment source missing for $poseName/$slot; see $receipt." }
                foreach ($eye in @(0, 1)) {
                    $composed = @($pose.composedEyes[$eye].slots | Where-Object { $_.Slot -eq $slot -and $_.Item -eq $fixture[$slot] })
                    if ($pose.composedEyes[$eye].eye -ne $eye -or $composed.Count -ne 1 -or -not $composed[0].omitted.Pass -or
                        ($eye -eq 1 -and -not $composed[0].duplicate.Pass)) {
                        throw "Composed Character Equipment missing for $poseName/$slot eye $eye; see $receipt."
                    }
                }
            }
        }
    }
    Get-Content -LiteralPath $receipt -Raw
} finally {
    if ($child) {
        if (-not $child.HasExited) { Stop-Process -Id $child.Id; $null = $child.WaitForExit(10000) }
        $child.Dispose()
    }
    foreach ($lock in $locks) { $lock.Dispose() }
    if ($ownsMutex) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
