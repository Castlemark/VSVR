function Resolve-Child([string]$root, [string]$relative) {
    if ([IO.Path]::IsPathRooted($relative) -or $relative.Contains(':') -or
        $relative.Replace('\','/').Split('/') -contains '..') {
        throw "Invalid payload path: $relative"
    }
    $path = [IO.Path]::GetFullPath((Join-Path $root $relative))
    if (-not $path.StartsWith($root.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Payload path escapes directory: $relative"
    }
    Assert-PayloadAncestry $path
    return $path
}

function Assert-PayloadAncestry([string]$path) {
    for ($node = [IO.DirectoryInfo]::new($path); $node; $node = $node.Parent) {
        if ((Test-Path -LiteralPath $node.FullName) -and
            ((Get-Item -LiteralPath $node.FullName -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Payload path traverses a reparse point: $($node.FullName)"
        }
    }
}

function Is-OwnedPath([string]$relative) {
    return $relative -eq 'hostfxr.dll' -or $relative.StartsWith('VulkanStory/', [StringComparison]::Ordinal) -or
        $relative.StartsWith('Mods/vulkanstory/', [StringComparison]::Ordinal) -or
        $relative.StartsWith('Mods/vulkanstoryinput/', [StringComparison]::Ordinal)
}

function Test-OwnedPayloadEntry($entry) {
    return (Is-OwnedPath $entry.Name) -and $entry.Value -is [string] -and $entry.Value -match '^[0-9a-fA-F]{64}$'
}
