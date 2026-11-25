param([Parameter(Mandatory)][string]$Run)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$frames = Join-Path $Run 'frames'
$result = Get-Content -LiteralPath (Join-Path $frames 'scenario-result.json') -Raw | ConvertFrom-Json
$proof = Get-Content -LiteralPath (Join-Path $Run 'menu-presentation-run.json') -Raw | ConvertFrom-Json
if ($result.id -cne 'stereo-menu-presentation' -or -not $result.success -or -not $result.hidden -or
    $result.focused -or $result.stagedModLoaded -or $result.worldReady -or $result.pairedScenarioCaptures -ne 1 -or
    $proof.profile -cne 'normal' -or $proof.handoff -ne $false -or $proof.inputSha256 -cne $result.inputSha256) {
    throw 'Expected a completed, hidden normal-profile presentation capture without loading a world or module.'
}

$desktop = Join-Path $frames 'scenario-captures\presentation\presentation.png'
$stock = Join-Path $frames 'presentation-desktop-before-xr.png'
if ((Get-FileHash -LiteralPath $desktop).Hash -cne (Get-FileHash -LiteralPath $stock).Hash) {
    throw 'The desktop mirror input differs from the stock desktop raster of the same frame.'
}
"Same-frame stock desktop and desktop mirror input are byte-identical: $((Get-FileHash -LiteralPath $desktop).Hash)"

foreach ($eye in 0, 1) {
    $images = [Collections.Generic.List[Drawing.Bitmap]]::new()
    try {
        foreach ($stage in 'backdrop', 'panel', 'eye') {
            $images.Add([Drawing.Bitmap]::new((Resolve-Path -LiteralPath (Join-Path $frames "presentation-menu-$stage-$eye.png")).Path))
        }
        $backdrop, $panel, $composed = $images
        foreach ($image in $images) {
            if ($image.Width -ne 960 -or $image.Height -ne 960) { throw 'Expected 960x960 stereo images.' }
        }
        $ray = $left = $right = $scenery = 0
        $firstRayX = $panel.Width; $lastRayX = -1
        for ($y = 0; $y -lt $panel.Height; $y++) {
            for ($x = 0; $x -lt $panel.Width; $x++) {
                $base = $panel.GetPixel($x, $y)
                $p = $composed.GetPixel($x, $y)
                $scene = $backdrop.GetPixel($x, $y)
                if ($scene.R -or $scene.G -or $scene.B) { $scenery++ }
                if ($base -eq $p -or $base -eq $scene) { continue }
                # Count only changes on the visible panel, not hands and ray beside it.
                if ($p.R -eq 36 -and $p.G -eq 255 -and $p.B -eq 227) {
                    $ray++
                    $firstRayX = [Math]::Min($firstRayX, $x)
                    $lastRayX = [Math]::Max($lastRayX, $x)
                }
                elseif ($p.R -ge 95 -and $p.R -gt 1.25 * $p.G -and $p.G -gt 1.12 * $p.B) {
                    if ($x -lt $panel.Width / 2) { $left++ } else { $right++ }
                }
            }
        }
        if (($proof.blackControl -and $scenery -ne 0) -or (-not $proof.blackControl -and $scenery -lt 1000)) {
            throw "Eye ${eye}: unexpected backdrop for this control ($scenery non-black pixels)."
        }
        # The small cyan hit marker cannot by itself span this many pixels at the fixture pose.
        $span = $lastRayX - $firstRayX + 1
        if ($ray -lt 20 -or $span -lt 32 -or $left -lt 50 -or $right -lt 50) {
            throw "Eye ${eye}: expected ray shaft and both hands in front of the panel (ray=$ray, span=$span, left=$left, right=$right)."
        }
        "Eye ${eye}: ray=$ray (span=$span), left hand=$left, right hand=$right visible pixels over the panel; backdrop non-black=$scenery."
    }
    finally { foreach ($image in $images) { $image.Dispose() } }
}
