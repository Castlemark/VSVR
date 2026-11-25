# Run stereo-menu-backdrop.json twice with VULKANSTORY_HEADLESS_MENU_EYES=1,
# changing only clientsettings.json intSettings.cloudRenderMode (0 vs. 1).
param(
    [Parameter(Mandatory)][string]$CloudsOff,
    [Parameter(Mandatory)][string]$CloudsOn
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function Count-SkyPixels($Path) {
    $image = [Drawing.Bitmap]::new((Resolve-Path -LiteralPath $Path).Path)
    try {
        $count = 0
        # The upper third is clear sky apart from the sunlit white cloud silhouettes.
        for ($y = 0; $y -lt [int]($image.Height / 3); $y += 2) {
            for ($x = 0; $x -lt $image.Width; $x += 2) {
                $pixel = $image.GetPixel($x, $y)
                if ($pixel.R -ge 225 -and $pixel.G -ge 225 -and $pixel.B -ge 225) { $count++ }
            }
        }
        $count
    }
    finally { $image.Dispose() }
}

foreach ($run in @($CloudsOff, $CloudsOn)) {
    if (-not (Get-Content (Join-Path $run 'audio-mute.json') -Raw | ConvertFrom-Json).silent) {
        throw "Missing silent-run evidence: $run"
    }
    if (Get-ChildItem (Join-Path $run 'data') -Filter '*.vcdbs' -Recurse) {
        throw "Unexpected save in main-context run: $run"
    }
    $eyeHashes = 0, 1 | ForEach-Object { (Get-FileHash (Join-Path $run "frames/menu-eye-$_.png")).Hash }
    if ($eyeHashes[0] -eq $eyeHashes[1]) { throw "Expected distinct eye images: $run" }
}

foreach ($eye in 0, 1) {
    $off = Count-SkyPixels (Join-Path $CloudsOff "frames/menu-eye-$eye.png")
    $on = Count-SkyPixels (Join-Path $CloudsOn "frames/menu-eye-$eye.png")
    if ($off -ge $on) { throw "Eye ${eye}: clouds off must remove white sky pixels (off=$off, on=$on)." }
    "Eye ${eye}: white sky samples off=$off, on=$on"
}

# The panel/mirror share an unlit target. Compare the stock button column,
# excluding the title art, which has its own animation and random splash text.
foreach ($name in 'menu-before-resize', 'menu-after-resize') {
    $relative = "frames/scenario-captures/$name/$name.png"
    $off = [Drawing.Bitmap]::new((Resolve-Path (Join-Path $CloudsOff $relative)).Path)
    $on = $null
    try {
        $on = [Drawing.Bitmap]::new((Resolve-Path (Join-Path $CloudsOn $relative)).Path)
        if ($off.Size -ne $on.Size) { throw "Panel/mirror dimensions changed: $name" }
        for ($y = [int]($off.Height * .33); $y -lt $off.Height * .72; $y++) {
            for ($x = 0; $x -lt $off.Width * .16; $x++) {
                if ($off.GetPixel($x, $y) -ne $on.GetPixel($x, $y)) {
                    throw "Backdrop clouds changed the stock controls at (${x},${y}): $name"
                }
            }
        }
        "${name}: stock controls pixel-identical ($($off.Width)x$($off.Height) source)"
    }
    finally {
        if ($null -ne $on) { $on.Dispose() }
        $off.Dispose()
    }
}
