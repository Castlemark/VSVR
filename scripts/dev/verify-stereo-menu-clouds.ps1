param([Parameter(Mandatory)][string]$Run)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$frames = Join-Path $Run 'frames'
$result = Get-Content -LiteralPath (Join-Path $frames 'scenario-result.json') -Raw | ConvertFrom-Json
if ($result.id -cne 'stereo-menu-clouds' -or -not $result.success -or -not $result.hidden -or
    $result.worldReady -or $result.pairedScenarioCaptures -ne 3) {
    throw 'Expected one successful hidden menu-only cloud scenario with three completed captures.'
}

$names = 'clouds-off-before', 'clouds-volumetric', 'clouds-off-after'
foreach ($eye in 0, 1) {
    $images = [Collections.Generic.List[Drawing.Bitmap]]::new()
    try {
        foreach ($name in $names) {
            $image = [Drawing.Bitmap]::new((Resolve-Path -LiteralPath (Join-Path $frames "$name-menu-eye-$eye.png")).Path)
            $images.Add($image)
            if ($image.Width -ne 960 -or $image.Height -ne 960) {
                throw "Eye ${eye}: expected composed 960x960 captures."
            }
        }
        $before, $on, $after = $images
        # Exposed sky above the stock panel at the neutral pose.
        $changed = $restored = 0
        for ($y = 24; $y -lt 235; $y += 3) {
            for ($x = 30; $x -lt 930; $x += 3) {
                $a = $before.GetPixel($x, $y)
                $b = $on.GetPixel($x, $y)
                if ($a -ne $after.GetPixel($x, $y)) { $restored++ }
                if ([Math]::Abs($a.R - $b.R) + [Math]::Abs($a.G - $b.G) + [Math]::Abs($a.B - $b.B) -ge 18) { $changed++ }
            }
        }
        if ($changed -lt 500 -or $restored -ne 0) {
            throw "Eye ${eye}: expected substantial sky change and exact Off recovery (changed=$changed, Off differences=$restored)."
        }
        # Compare scenery without the animated stock panel, below the neutral eye's horizon.
        foreach ($name in $names[0, 1]) {
            $images.Add([Drawing.Bitmap]::new((Resolve-Path -LiteralPath (Join-Path $frames "$name-menu-backdrop-$eye.png")).Path))
        }
        for ($y = 540; $y -lt 650; $y += 3) {
            for ($x = 30; $x -lt 930; $x += 3) {
                if ($images[3].GetPixel($x, $y) -ne $images[4].GetPixel($x, $y)) {
                    throw "Eye ${eye}: Clouds changed backdrop pixels below the neutral horizon at ($x,$y)."
                }
            }
        }
        # Stable stock button column in the composed curved panel, not the animated title.
        $x0 = if ($eye -eq 0) { 260 } else { 126 }
        $colors = [Collections.Generic.HashSet[int]]::new()
        for ($y = 407; $y -lt 535; $y++) {
            for ($x = $x0; $x -lt $x0 + 65; $x++) {
                $a = $before.GetPixel($x, $y)
                [void]$colors.Add($a.ToArgb())
                if ($a -ne $on.GetPixel($x, $y) -or $a -ne $after.GetPixel($x, $y)) {
                    throw "Eye ${eye}: Menu Panel controls changed at ($x,$y)."
                }
            }
        }
        if ($colors.Count -lt 16) { throw "Eye ${eye}: controls probe is unexpectedly flat." }
        "Eye ${eye}: $changed sky samples changed; Off restored; below-horizon backdrop and 8320 Menu Panel control pixels identical."
    }
    finally {
        foreach ($image in $images) { $image.Dispose() }
    }
}
