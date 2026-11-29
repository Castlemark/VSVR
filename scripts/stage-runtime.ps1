<#
.SYNOPSIS
Assembles a fresh runtime staging tree from existing managed, native, shader, and license inputs.
.DESCRIPTION
Resolves the explicit payload inventory, required XML documentation sidecars, controller assets/notices, and the shader pack index, blob hashes and manifest coverage before copying. Writes VulkanStory/package.json with SHA256 inventory and unverified acceptance. It neither builds inputs nor installs/launches the game; copy failure can leave a partial fresh tree.
.PARAMETER Configuration
Build configuration used to locate existing managed DLL/XML and bootstrap outputs.
.PARAMETER NativeDirectory
Directory containing every binary required by packaging/native-<RuntimeIdentifier>.json. Linux optional components are copied only when their complete input set exists.
.PARAMETER NativeLicensesDirectory
Nonempty notice tree copied under VulkanStory/licenses/native.
.PARAMETER ManagedLicensesDirectory
Nonempty managed notice tree copied under VulkanStory/licenses/managed.
.PARAMETER ShaderPack
Compiled shader corpus as one VSSHPAK1 container (shaders-vk.pak beside the shaders-vk directory the shader tool's --build writes, e.g. artifacts/runtime-shaders/Release/shaders-vk.pak). It must hold schema-one shaders.manifest.json and exactly the SPIR-V entries the manifest names. Staged as VulkanStory/shaders-vk.pak; no loose shader files are staged.
.PARAMETER OutputDirectory
Fresh staging root; existing destinations are rejected rather than merged.
.PARAMETER RuntimeIdentifier
win-x64 or linux-x64, defaulting to the current host. Selects the official profile, native inventory, activation helpers and managed output layout.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [Parameter(Mandatory)][string]$NativeDirectory,
    [Parameter(Mandatory)][string]$NativeLicensesDirectory,
    [Parameter(Mandatory)][string]$ManagedLicensesDirectory,
    [Parameter(Mandatory)][string]$ShaderPack,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateSet('win-x64','linux-x64')][string]$RuntimeIdentifier = $(if ($IsLinux) { 'linux-x64' } else { 'win-x64' })
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$profileId = "vs-1.22.7-$RuntimeIdentifier"
$managedSuffix = if ($RuntimeIdentifier -eq 'linux-x64') { 'net10.0/linux-x64' } else { 'net10.0' }
$stage = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $stage) { throw 'Choose a fresh output directory; staging never merges or deletes packages.' }
$sources = [ordered]@{}
<#
.SYNOPSIS
Registers one verified staging source.
.DESCRIPTION
Rejects absent files/duplicate destinations, then records an absolute path in the script-owned sources map without copying.
.PARAMETER relative
Package-relative destination key.
.PARAMETER source
Existing input file.
#>
function Add-Payload([string]$relative, [string]$source) {
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "Missing package input: $source" }
    if ($sources.Contains($relative)) { throw "Duplicate package destination: $relative" }
    $sources[$relative] = [IO.Path]::GetFullPath($source)
}
<#
.SYNOPSIS
Registers a nonempty recursive input tree.
.DESCRIPTION
Enumerates files through Add-Payload beneath the destination prefix. Missing/empty trees or duplicate destinations throw.
.PARAMETER relative
Package-relative destination prefix.
.PARAMETER directory
Existing nonempty source directory.
#>
function Add-Tree([string]$relative, [string]$directory) {
    $root = [IO.Path]::GetFullPath($directory)
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw "Missing input directory: $root" }
    $files = @(Get-ChildItem -LiteralPath $root -File -Recurse)
    if ($files.Count -eq 0) { throw "Empty input directory: $root" }
    foreach ($file in $files) {
        Add-Payload "$relative/$([IO.Path]::GetRelativePath($root, $file.FullName).Replace('\','/'))" $file.FullName
    }
}
if ($RuntimeIdentifier -eq 'win-x64') {
    $proxy = @(
        (Join-Path $projectRoot "artifacts/native-bootstrap/$Configuration/hostfxr.dll"),
        (Join-Path $projectRoot 'artifacts/native-bootstrap/hostfxr.dll')
    ) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (-not $proxy) { throw 'Build the native hostfxr proxy first.' }
    Add-Payload 'hostfxr.dll' $proxy
    Add-Payload 'VulkanStory/native/win-x64/VulkanStory.CrashMonitor.exe' (Join-Path (Split-Path $proxy -Parent) 'VulkanStory.CrashMonitor.exe')
    Add-Payload 'VulkanStory/native/win-x64/VulkanStory.CrashReport.ps1' (Join-Path $projectRoot 'native/bootstrap/VulkanStory.CrashReport.ps1')
}
Add-Payload 'VulkanStory/loader.ini' (Join-Path $projectRoot 'packaging/loader.ini')
$readme = if ($RuntimeIdentifier -eq 'linux-x64') { 'packaging/README-linux-client.txt' } else { 'packaging/README-client.txt' }
Add-Payload 'VulkanStory/README.txt' (Join-Path $projectRoot $readme)
Add-Tree 'VulkanStory/tools/performance' (Join-Path $projectRoot "tools/VulkanStory.PerformanceHarness/bin/$Configuration/net10.0")
if ($RuntimeIdentifier -eq 'win-x64') {
    Add-Payload 'VulkanStory/tools/deploy-runtime.ps1' (Join-Path $projectRoot 'scripts/deploy-runtime.ps1')
    Add-Payload 'VulkanStory/tools/remove-runtime.ps1' (Join-Path $projectRoot 'scripts/remove-runtime.ps1')
    Add-Payload 'VulkanStory/tools/runtime-payload-policy.ps1' (Join-Path $projectRoot 'scripts/runtime-payload-policy.ps1')
} else {
    Add-Payload 'VulkanStory/tools/install-linux-runtime.sh' (Join-Path $projectRoot 'scripts/install-linux-runtime.sh')
    Add-Payload 'VulkanStory/tools/remove-linux-runtime.sh' (Join-Path $projectRoot 'scripts/remove-linux-runtime.sh')
}
foreach ($project in @('Bootstrap','Contracts','Game','Input','Platform.Sdl','Render.Vulkan')) {
    Add-Payload "VulkanStory/managed/VulkanStory.$project.dll" (Join-Path $projectRoot "src/VulkanStory.$project/bin/$Configuration/$managedSuffix/VulkanStory.$project.dll")
    Add-Payload "VulkanStory/managed/VulkanStory.$project.xml" (Join-Path $projectRoot "src/VulkanStory.$project/bin/$Configuration/$managedSuffix/VulkanStory.$project.xml")
    if ($Configuration -eq 'Debug') {
        Add-Payload "VulkanStory/managed/VulkanStory.$project.pdb" (Join-Path $projectRoot "src/VulkanStory.$project/bin/$Configuration/$managedSuffix/VulkanStory.$project.pdb")
    }
}
# Explicit dependency inventory matches BootstrapDependencies; game/Harmony assemblies are excluded.
foreach ($name in @('ReScaleFrame.Contracts', 'ReScaleFrame.Vulkan')) {
    $shared = Join-Path $projectRoot "sdk/rescaleframe/runtime/managed/$name/bin/$Configuration/$managedSuffix"
    Add-Payload "VulkanStory/managed/$name.dll" (Join-Path $shared "$name.dll")
    Add-Payload "VulkanStory/managed/$name.xml" (Join-Path $shared "$name.xml")
    if ($Configuration -eq 'Debug') {
        Add-Payload "VulkanStory/managed/$name.pdb" (Join-Path $shared "$name.pdb")
    }
}
$backend = Join-Path $projectRoot "src/VulkanStory.Render.Vulkan/bin/$Configuration/$managedSuffix"
foreach ($name in @('SDL3-CS','Silk.NET.Core','Silk.NET.Shaderc','Silk.NET.Vulkan',
    'Silk.NET.Vulkan.Extensions.EXT','Silk.NET.Vulkan.Extensions.KHR',
    'Silk.NET.OpenXR','Silk.NET.OpenXR.Extensions.KHR','Silk.NET.Maths',
    'Microsoft.DotNet.PlatformAbstractions','Microsoft.Extensions.DependencyModel')) {
    Add-Payload "VulkanStory/managed/$name.dll" (Join-Path $backend "$name.dll")
}
Add-Payload "VulkanStory/managed/profiles/$profileId.json" (Join-Path $projectRoot "profiles/$profileId.json")
Add-Payload 'Mods/vulkanstory/VulkanStory.Mod.dll' (Join-Path $projectRoot "src/VulkanStory.Mod/bin/$Configuration/$managedSuffix/VulkanStory.Mod.dll")
Add-Payload 'Mods/vulkanstory/VulkanStory.Mod.xml' (Join-Path $projectRoot "src/VulkanStory.Mod/bin/$Configuration/$managedSuffix/VulkanStory.Mod.xml")
Add-Payload 'Mods/vulkanstory/modinfo.json' (Join-Path $projectRoot 'src/VulkanStory.Mod/modinfo.json')
# The ordinary server-only mod also loads in the integrated single-player server.
# Its shared Input DLL comes from the same build as the early payload, preserving
# assembly identity. Dedicated servers receive the separate companion archive.
foreach ($name in @('VulkanStory.Input.Companion','VulkanStory.Input')) {
    Add-Payload "Mods/vulkanstoryinput/$name.dll" (Join-Path $projectRoot "src/$name/bin/$Configuration/$managedSuffix/$name.dll")
    Add-Payload "Mods/vulkanstoryinput/$name.xml" (Join-Path $projectRoot "src/$name/bin/$Configuration/$managedSuffix/$name.xml")
    Add-Payload "optional-server/vulkanstoryinput/$name.dll" (Join-Path $projectRoot "src/$name/bin/$Configuration/$managedSuffix/$name.dll")
    Add-Payload "optional-server/vulkanstoryinput/$name.xml" (Join-Path $projectRoot "src/$name/bin/$Configuration/$managedSuffix/$name.xml")
}
Add-Payload 'Mods/vulkanstoryinput/modinfo.json' (Join-Path $projectRoot 'src/VulkanStory.Input.Companion/modinfo.json')
Add-Payload 'optional-server/vulkanstoryinput/modinfo.json' (Join-Path $projectRoot 'src/VulkanStory.Input.Companion/modinfo.json')
Add-Payload 'VulkanStory/assets/gamecontrollerdb.txt' (Join-Path $projectRoot 'src/VulkanStory.Platform.Sdl/assets/gamecontrollerdb.txt')
Add-Payload 'VulkanStory/licenses/SDL_GameControllerDB-LICENSE.txt' (Join-Path $projectRoot 'src/VulkanStory.Platform.Sdl/assets/SDL_GameControllerDB-LICENSE.txt')
Add-Tree 'VulkanStory/licenses/PromptFont' (Join-Path $projectRoot 'packaging/notices/promptfont')
Add-Tree 'VulkanStory/licenses/source-provenance' (Join-Path $projectRoot 'packaging/notices/source-provenance')
Add-Tree 'optional-server/vulkanstoryinput/licenses/source-provenance' (Join-Path $projectRoot 'packaging/notices/source-provenance')
Add-Tree 'Mods/vulkanstoryinput/licenses/source-provenance' (Join-Path $projectRoot 'packaging/notices/source-provenance')
Add-Tree 'VulkanStory/licenses/native' $NativeLicensesDirectory
Add-Tree 'VulkanStory/licenses/managed' $ManagedLicensesDirectory
Add-Payload 'VulkanStory/licenses/dependency-notice-sources.json' (Join-Path $projectRoot 'packaging/notices/sources.json')
$nativeInventoryPath = Join-Path $projectRoot "packaging/native-$RuntimeIdentifier.json"
$nativeInventory = Get-Content -LiteralPath $nativeInventoryPath -Raw | ConvertFrom-Json
if ($nativeInventory.schema -ne 1 -or $nativeInventory.rid -ne $RuntimeIdentifier) { throw 'Native inventory RID/schema mismatch.' }
foreach ($notice in $nativeInventory.requiredNotices) {
    if (-not (Test-Path -LiteralPath (Join-Path $NativeLicensesDirectory $notice) -PathType Leaf)) { throw "Missing required native notice: $notice" }
}
foreach ($expected in $nativeInventory.sha256.PSObject.Properties) {
    $binary = Join-Path $NativeDirectory $expected.Name
    if ((Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash -ine $expected.Value) { throw "Native runtime input identity mismatch: $($expected.Name)" }
}
foreach ($component in $nativeInventory.components.PSObject.Properties) {
    foreach ($required in $component.Value) {
        Add-Payload "VulkanStory/native/$RuntimeIdentifier/$required" (Join-Path $NativeDirectory $required)
    }
}
foreach ($component in $nativeInventory.optionalComponents.PSObject.Properties) {
    $present = @($component.Value | Where-Object { Test-Path -LiteralPath (Join-Path $NativeDirectory $_) -PathType Leaf })
    if ($present.Count -ne 0 -and $present.Count -ne @($component.Value).Count) { throw "Incomplete optional native component: $($component.Name)" }
    foreach ($optional in $present) { Add-Payload "VulkanStory/native/$RuntimeIdentifier/$optional" (Join-Path $NativeDirectory $optional) }
}
Add-Payload 'VulkanStory/native-inventory.json' $nativeInventoryPath
# Shader pack layout (NativeShaderPack.cs): "VSSHPAK1", u32 version 1, u32 entry count; per entry u16 name
# length, UTF-8 name, u64 offset, u64 length, SHA-256; 4-byte aligned blobs after the index. Little-endian.
$shaderPack = [IO.Path]::GetFullPath($ShaderPack)
if (-not (Test-Path -LiteralPath $shaderPack -PathType Leaf)) { throw "Missing shader pack: $shaderPack" }
if (-not [BitConverter]::IsLittleEndian) { throw 'Shader pack checks require a little-endian host.' }
$packBytes = [IO.File]::ReadAllBytes($shaderPack)
if ($packBytes.Length -lt 16 -or [Text.Encoding]::ASCII.GetString($packBytes, 0, 8) -cne 'VSSHPAK1') { throw "Not a VSSHPAK1 shader pack: $shaderPack" }
if ([BitConverter]::ToUInt32($packBytes, 8) -ne 1) { throw 'Unsupported shader pack format version.' }
$entryCount = [BitConverter]::ToUInt32($packBytes, 12)
if ($entryCount -gt ($packBytes.Length - 16) / 51) { throw 'Shader pack entry count exceeds the file.' }
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$packEntries = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
$position = 16
for ($index = 0; $index -lt $entryCount; $index++) {
    if ($position + 2 -gt $packBytes.Length) { throw 'Shader pack index is truncated.' }
    $nameLength = [int][BitConverter]::ToUInt16($packBytes, $position)
    $position += 2
    if ($nameLength -eq 0 -or $position + $nameLength + 48 -gt $packBytes.Length) { throw 'Shader pack index is truncated or has an empty name.' }
    $name = $utf8.GetString($packBytes, $position, $nameLength)
    $position += $nameLength
    $entry = [pscustomobject]@{
        Name = $name
        Offset = [BitConverter]::ToUInt64($packBytes, $position)
        Size = [BitConverter]::ToUInt64($packBytes, $position + 8)
        Sha256 = [Convert]::ToHexString($packBytes, $position + 16, 32)
    }
    $position += 48
    if ($packEntries.ContainsKey($name)) { throw "Duplicate shader pack entry: $name" }
    if ($entry.Offset -gt [uint64]$packBytes.Length -or $entry.Size -gt ([uint64]$packBytes.Length - $entry.Offset)) { throw "Shader pack entry runs past the end of the file: $name" }
    if ($entry.Offset % 4 -ne 0) { throw "Unaligned shader pack entry: $name" }
    $packEntries[$name] = $entry
}
$previousEnd = [uint64]$position
$hasher = [Security.Cryptography.SHA256]::Create()
try {
    foreach ($entry in @($packEntries.Values | Sort-Object Offset)) {
        if ($entry.Offset -lt $previousEnd) { throw "Shader pack entry overlaps the index or another entry: $($entry.Name)" }
        $previousEnd = $entry.Offset + $entry.Size
        $actual = [Convert]::ToHexString($hasher.ComputeHash($packBytes, [int]$entry.Offset, [int]$entry.Size))
        if ($actual -ine $entry.Sha256) { throw "Shader pack blob hash mismatch: $($entry.Name)" }
    }
} finally { $hasher.Dispose() }
if (-not $packEntries.ContainsKey('shaders.manifest.json')) { throw 'Shader pack has no shaders.manifest.json.' }
$manifestEntry = $packEntries['shaders.manifest.json']
$manifest = $utf8.GetString($packBytes, [int]$manifestEntry.Offset, [int]$manifestEntry.Size).TrimStart([char]0xFEFF) | ConvertFrom-Json
if ($manifest.schemaVersion -ne 1) { throw 'Unsupported shader manifest schema.' }
$expected = @(Get-ChildItem -LiteralPath (Join-Path $projectRoot 'shaders/native') -Filter '*.glsl' -File | Select-Object -ExpandProperty BaseName)
foreach ($name in $expected) {
    if (-not (@($manifest.programs.name) -ccontains $name)) { throw "Incomplete shader corpus: $name" }
}
$referenced = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
[void]$referenced.Add('shaders.manifest.json')
foreach ($program in $manifest.programs) {
    if (@($program.variants).Count -eq 0) { throw "Shader has no variants: $($program.name)" }
    foreach ($variant in $program.variants) {
        if (@($variant.stages).Count -eq 0) { throw "Shader has no stages: $($program.name)" }
        foreach ($stageEntry in $variant.stages) {
            if ([string]::IsNullOrWhiteSpace($stageEntry.spirv)) { throw 'Invalid shader blob name.' }
            if (-not $packEntries.ContainsKey($stageEntry.spirv)) { throw "Shader pack lacks a manifest blob: $($stageEntry.spirv)" }
            # The index hash was checked against the blob above; it must also be the manifest's.
            if ($packEntries[$stageEntry.spirv].Sha256 -ine $stageEntry.sha256) { throw "Shader blob hash mismatch: $($stageEntry.spirv)" }
            [void]$referenced.Add($stageEntry.spirv)
        }
    }
}
foreach ($name in $packEntries.Keys) {
    if (-not $referenced.Contains($name)) { throw "Shader pack entry not named by the manifest: $name" }
}
$packBytes = $null
Add-Payload 'VulkanStory/shaders-vk.pak' $shaderPack
# All inputs are resolved before the fresh staging directory is created.
$inventory = [ordered]@{}
foreach ($relative in $sources.Keys) {
    $destination = Join-Path $stage $relative
    New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force | Out-Null
    Copy-Item -LiteralPath $sources[$relative] -Destination $destination
    $inventory[$relative] = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash
}
[ordered]@{ schema=1; product='VulkanStory'; profile=$profileId; rid=$RuntimeIdentifier; acceptance='unverified'; files=$inventory } |
    ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $stage 'VulkanStory/package.json') -Encoding utf8
Write-Host "Staged runtime at $stage. No installation, game launch or release acceptance was performed."
