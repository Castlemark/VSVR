<#
.SYNOPSIS
Installs or updates an owned runtime candidate with an external backup and installation receipt.
.DESCRIPTION
Verifies package/game hashes and ownership, rejects reparse traversal/collisions/running client processes, and preserves an owned loader.ini. Backs up overwritten files and receipt and writes dependencies before activation. On failure it restores the prior payload. Supports WhatIf. No game launch occurs.
.PARAMETER GameDirectory
Existing official game installation matching the package profile.
.PARAMETER PackageDirectory
Candidate tree containing VulkanStory/package.json and all client payload files.
.PARAMETER BackupDirectory
Fresh backup root outside both game and package directories; retains deployment metadata and recovery files.
.PARAMETER Clean
Moves unchanged, previously owned files absent from the new package into the backup. Refuses the deployment if any such file was modified.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$GameDirectory,
    [Parameter(Mandatory)][string]$PackageDirectory,
    [Parameter(Mandatory)][string]$BackupDirectory,
    [switch]$Clean
)
$ErrorActionPreference = 'Stop'
$gameRoot = (Resolve-Path -LiteralPath $GameDirectory).Path
$packageRoot = (Resolve-Path -LiteralPath $PackageDirectory).Path
$backupRoot = [IO.Path]::GetFullPath($BackupDirectory)
if (Test-Path -LiteralPath $backupRoot) { throw 'Choose a fresh backup directory.' }
foreach ($root in @($gameRoot,$packageRoot)) {
    if ($backupRoot.Equals($root, [StringComparison]::OrdinalIgnoreCase) -or
        $backupRoot.StartsWith($root.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Backups must be outside the game and package directories.'
    }
}
<#
.SYNOPSIS
Resolves a payload path without traversal or reparse points.
.DESCRIPTION
Rejects rooted/parent paths, verifies lexical containment, and inspects existing ancestry for reparse points. Returns an absolute path without writing.
.PARAMETER root
Absolute package/game/backup root.
.PARAMETER relative
Relative inventory path beneath the root.
#>
function Resolve-Child([string]$root, [string]$relative) {
    if ([IO.Path]::IsPathRooted($relative) -or $relative.Replace('\','/').Split('/') -contains '..') { throw "Invalid payload path: $relative" }
    $path = [IO.Path]::GetFullPath((Join-Path $root $relative))
    if (-not $path.StartsWith($root.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Payload path escapes directory: $relative"
    }
    $node = $path
    while ($node) {
        if (Test-Path -LiteralPath $node) {
            if (((Get-Item -LiteralPath $node -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Payload path traverses a reparse point: $node"
            }
        }
        $parent = Split-Path $node -Parent
        if ($parent -eq $node) { break }
        $node = $parent
    }
    return $path
}
function Is-OwnedPath([string]$relative) {
    return $relative -eq 'hostfxr.dll' -or $relative.StartsWith('VulkanStory/', [StringComparison]::Ordinal) -or
        $relative.StartsWith('Mods/vulkanstory/', [StringComparison]::Ordinal) -or
        $relative.StartsWith('Mods/vulkanstoryinput/', [StringComparison]::Ordinal)
}
$package = Get-Content -LiteralPath (Join-Path $packageRoot 'VulkanStory/package.json') -Raw | ConvertFrom-Json
if ($package.schema -ne 1 -or $package.product -ne 'VulkanStory' -or $package.profile -ne 'vs-1.22.7-win-x64') { throw 'Unsupported runtime package.' }
$sources = [ordered]@{}
foreach ($entry in $package.files.PSObject.Properties) {
    if ($entry.Name.StartsWith('optional-server/', [StringComparison]::Ordinal)) { continue }
    if (-not (Is-OwnedPath $entry.Name)) { throw "Unexpected client payload path: $($entry.Name)" }
    $source = Resolve-Child $packageRoot $entry.Name
    if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ine $entry.Value) { throw "Package hash mismatch: $($entry.Name)" }
    $sources[$entry.Name] = $source
}
foreach ($required in @('hostfxr.dll','VulkanStory/native/win-x64/VulkanStory.CrashMonitor.exe',
    'VulkanStory/native/win-x64/VulkanStory.CrashReport.ps1','VulkanStory/loader.ini','VulkanStory/managed/VulkanStory.Bootstrap.dll',
    'VulkanStory/managed/VulkanStory.Game.dll','VulkanStory/managed/VulkanStory.Input.dll',
    'VulkanStory/managed/profiles/vs-1.22.7-win-x64.json','Mods/vulkanstory/modinfo.json',
    'Mods/vulkanstoryinput/modinfo.json','Mods/vulkanstoryinput/VulkanStory.Input.Companion.dll','Mods/vulkanstoryinput/VulkanStory.Input.dll')) {
    if (-not $sources.Contains($required)) { throw "Incomplete client package: $required" }
}
# Managed runtime and mod assemblies share a load context; native tools may
# intentionally ship architecture-specific binaries with the same filename.
$managedDlls = $package.files.PSObject.Properties | Where-Object {
    $_.Name -match '^(VulkanStory/managed/|Mods/vulkanstory(?:input)?/).+\.dll$'
}
foreach ($group in $managedDlls | Group-Object { Split-Path $_.Name -Leaf }) {
    if (@($group.Group.Value | Sort-Object -Unique).Count -gt 1) {
        throw "Packaged copies of $($group.Name) must be byte-identical: $($group.Group.Name -join ', ')"
    }
}
$sources['VulkanStory/package.json'] = Join-Path $packageRoot 'VulkanStory/package.json'
$profile = Get-Content -LiteralPath $sources['VulkanStory/managed/profiles/vs-1.22.7-win-x64.json'] -Raw | ConvertFrom-Json
foreach ($entry in $profile.files.PSObject.Properties) {
    $accepted = @($entry.Value)
    if ($profile.fileAlternatives) { $accepted += @($profile.fileAlternatives.PSObject.Properties[$entry.Name].Value) }
    if ($accepted -inotcontains (Get-FileHash -LiteralPath (Resolve-Child $gameRoot $entry.Name) -Algorithm SHA256).Hash) {
        throw "Game profile reference mismatch: $($entry.Name)"
    }
}
if (Get-Process -Name 'Vintagestory','VintagestoryServer','VSCrashReporter' -ErrorAction SilentlyContinue) { throw 'Close game, server and crash reporter before deployment.' }
$receiptRelative = 'VulkanStory/install.json'
$receiptPath = Join-Path $gameRoot $receiptRelative
$previousReceipt = if (Test-Path -LiteralPath $receiptPath) { $receiptPath }
    elseif (Test-Path -LiteralPath (Join-Path $gameRoot 'VulkanStory/b0-install.json')) { Join-Path $gameRoot 'VulkanStory/b0-install.json' }
    else { $null }
$owned = @{}
if ($previousReceipt) {
    $previous = Get-Content -LiteralPath $previousReceipt -Raw | ConvertFrom-Json
    if ($previous.schema -ne 1 -or $previous.product -notin @('VulkanStory','VulkanStory-B0')) { throw 'Unknown existing installation receipt.' }
    foreach ($entry in $previous.files.PSObject.Properties) {
        if (-not (Is-OwnedPath $entry.Name)) { throw "Invalid installation ownership: $($entry.Name)" }
        $owned[$entry.Name] = $entry.Value
    }
} elseif (Test-Path -LiteralPath (Join-Path $gameRoot 'VulkanStory/package.json') -PathType Leaf) {
    # A first install by ZIP extraction has a package inventory but no updater
    # receipt. Adopt it only after checking its complete client payload.
    $installedManifestPath = Join-Path $gameRoot 'VulkanStory/package.json'
    $installedPackage = Get-Content -LiteralPath $installedManifestPath -Raw | ConvertFrom-Json
    if ($installedPackage.schema -ne 1 -or $installedPackage.product -ne 'VulkanStory' -or
        $installedPackage.profile -ne $package.profile) { throw 'Unknown extracted installation inventory.' }
    foreach ($required in @('hostfxr.dll','VulkanStory/managed/VulkanStory.Bootstrap.dll','VulkanStory/managed/VulkanStory.Game.dll','Mods/vulkanstory/modinfo.json')) {
        if ($null -eq $installedPackage.files.PSObject.Properties[$required]) { throw "Extracted inventory is incomplete: $required" }
    }
    foreach ($entry in $installedPackage.files.PSObject.Properties) {
        if ($entry.Name.StartsWith('optional-server/', [StringComparison]::Ordinal)) { continue }
        if (-not (Is-OwnedPath $entry.Name)) { throw "Invalid extracted installation path: $($entry.Name)" }
        $installedFile = Resolve-Child $gameRoot $entry.Name
        if (-not (Test-Path -LiteralPath $installedFile -PathType Leaf)) { throw "Extracted installation file is missing: $($entry.Name)" }
        $actual = (Get-FileHash -LiteralPath $installedFile -Algorithm SHA256).Hash
        # User edits to the documented loader switch survive an update.
        if ($entry.Name -ne 'VulkanStory/loader.ini' -and $actual -ine $entry.Value) {
            throw "Extracted installation file changed: $($entry.Name)"
        }
        $owned[$entry.Name] = $actual
    }
    $owned['VulkanStory/package.json'] = (Get-FileHash -LiteralPath $installedManifestPath -Algorithm SHA256).Hash
}
$writes = [ordered]@{}
foreach ($relative in $sources.Keys) {
    $destination = Resolve-Child $gameRoot $relative
    if (Test-Path -LiteralPath $destination) {
        # Preserve the existing loader configuration, including development roots/bypass.
        if ($relative -eq 'VulkanStory/loader.ini' -and $owned.ContainsKey($relative)) { continue }
        $actual = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash
        if (-not $owned.ContainsKey($relative) -or $actual -ine $owned[$relative]) { throw "Existing file is not an unchanged owned payload: $relative" }
        if ($actual -eq (Get-FileHash -LiteralPath $sources[$relative] -Algorithm SHA256).Hash) { continue }
    }
    $writes[$relative] = $sources[$relative]
}
$obsolete = [ordered]@{}
if ($Clean) {
    foreach ($relative in $owned.Keys | Sort-Object) {
        if ($sources.Contains($relative)) { continue }
        $existing = Resolve-Child $gameRoot $relative
        if (-not (Test-Path -LiteralPath $existing)) { continue }
        if (-not (Test-Path -LiteralPath $existing -PathType Leaf) -or
            (Get-FileHash -LiteralPath $existing -Algorithm SHA256).Hash -ine $owned[$relative]) {
            throw "Obsolete owned file has changed; clean deployment cannot proceed: $relative"
        }
        $obsolete[$relative] = $owned[$relative]
    }
}
if (-not $PSCmdlet.ShouldProcess($gameRoot, "Deploy $($writes.Count) files and back up $($obsolete.Count) obsolete files to $backupRoot")) { return }
$versionPath = Join-Path $gameRoot 'version.dll'
$versionHash = if (Test-Path -LiteralPath $versionPath) { (Get-FileHash -LiteralPath $versionPath -Algorithm SHA256).Hash } else { $null }
New-Item -ItemType Directory -Path $backupRoot | Out-Null
$backedUp = [ordered]@{}
foreach ($relative in @($writes.Keys) + @($receiptRelative)) {
    $existing = Resolve-Child $gameRoot $relative
    if (-not (Test-Path -LiteralPath $existing -PathType Leaf)) { continue }
    $backup = Resolve-Child $backupRoot $relative
    New-Item -ItemType Directory -Path (Split-Path $backup -Parent) -Force | Out-Null
    Copy-Item -LiteralPath $existing -Destination $backup
    $backedUp[$relative] = (Get-FileHash -LiteralPath $backup -Algorithm SHA256).Hash
}
[ordered]@{ schema=1; gameDirectory=$gameRoot; previousReceipt=$previousReceipt; backups=$backedUp; plannedWrites=@($writes.Keys); obsolete=$obsolete } |
    ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $backupRoot 'deployment.json') -Encoding utf8
# Dependencies and shaders precede Game, Bootstrap and finally the activation proxy.
$last = @('VulkanStory/managed/VulkanStory.Game.dll','VulkanStory/managed/VulkanStory.Bootstrap.dll','hostfxr.dll')
$order = @($writes.Keys | Where-Object { $_ -notin $last }) + @($last | Where-Object { $writes.Contains($_) })
$newFiles = [ordered]@{}
$retired = [ordered]@{}
$receiptTemporary = $receiptPath + '.tmp'
if (Test-Path -LiteralPath $receiptTemporary) { throw 'A receipt temporary file already exists; preserve it before retrying deployment.' }
try {
    foreach ($relative in $obsolete.Keys) {
        $existing = Resolve-Child $gameRoot $relative
        $retiredPath = Resolve-Child $backupRoot ('obsolete/' + $relative)
        if ((Get-FileHash -LiteralPath $existing -Algorithm SHA256).Hash -ine $obsolete[$relative]) {
            throw "Obsolete file changed during deployment: $relative"
        }
        New-Item -ItemType Directory -Path (Split-Path $retiredPath -Parent) -Force | Out-Null
        Move-Item -LiteralPath $existing -Destination $retiredPath
        $retired[$relative] = $retiredPath
    }
    foreach ($relative in $order) {
        $destination = Resolve-Child $gameRoot $relative
        New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force | Out-Null
        if (-not (Test-Path -LiteralPath $destination)) {
            $newFiles[$relative] = (Get-FileHash -LiteralPath $writes[$relative] -Algorithm SHA256).Hash
        }
        [IO.File]::Copy($writes[$relative], $destination, $true)
    }
    $installed = [ordered]@{}
    foreach ($relative in $sources.Keys) {
        $installed[$relative] = (Get-FileHash -LiteralPath (Resolve-Child $gameRoot $relative) -Algorithm SHA256).Hash
        if ($relative -notin @('VulkanStory/loader.ini','VulkanStory/package.json') -and
            $installed[$relative] -ine $package.files.PSObject.Properties[$relative].Value) {
            throw "Installed hash mismatch: $relative"
        }
    }
    # Files omitted by a newer package remain owned until explicitly removed.
    foreach ($relative in $owned.Keys) {
        if (-not $installed.Contains($relative) -and (Test-Path -LiteralPath (Resolve-Child $gameRoot $relative) -PathType Leaf)) {
            $installed[$relative] = $owned[$relative]
        }
    }
    if (Test-Path -LiteralPath $versionPath) {
        if ((Get-FileHash -LiteralPath $versionPath -Algorithm SHA256).Hash -ne $versionHash) { throw 'Existing version proxy changed during deployment.' }
    } elseif ($versionHash) { throw 'Existing version proxy disappeared during deployment.' }
    [ordered]@{ schema=1; product='VulkanStory'; profile=$package.profile; acceptance=$package.acceptance; files=$installed;
        backupDirectory=$backupRoot; existingVersionProxySha256=$versionHash } |
        ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $receiptTemporary -Encoding utf8
    Move-Item -LiteralPath $receiptTemporary -Destination $receiptPath -Force
} catch {
    # Retire only unchanged new bytes from this batch; preserve them for diagnosis.
    foreach ($relative in $newFiles.Keys) {
        $created = Resolve-Child $gameRoot $relative
        if ((Test-Path -LiteralPath $created -PathType Leaf) -and
            (Get-FileHash -LiteralPath $created -Algorithm SHA256).Hash -eq $newFiles[$relative]) {
            $failedCopy = Resolve-Child $backupRoot ('failed/' + $relative)
            New-Item -ItemType Directory -Path (Split-Path $failedCopy -Parent) -Force | Out-Null
            Move-Item -LiteralPath $created -Destination $failedCopy
        }
    }
    if (Test-Path -LiteralPath $receiptTemporary -PathType Leaf) {
        Move-Item -LiteralPath $receiptTemporary -Destination (Resolve-Child $backupRoot 'failed-install.json')
    }
    foreach ($relative in $retired.Keys) {
        Move-Item -LiteralPath $retired[$relative] -Destination (Resolve-Child $gameRoot $relative)
    }
    # Restore dependencies and receipt before restoring activation.
    $restoreOrder = @($backedUp.Keys | Where-Object { $_ -notin $last }) + @($last | Where-Object { $backedUp.Contains($_) })
    foreach ($relative in $restoreOrder) { Copy-Item -LiteralPath (Resolve-Child $backupRoot $relative) -Destination (Resolve-Child $gameRoot $relative) -Force }
    throw
}
Write-Host "Installed candidate in $gameRoot. Backups: $backupRoot. No game launch or runtime acceptance occurred."
