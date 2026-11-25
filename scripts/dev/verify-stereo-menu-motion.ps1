param(
    [Parameter(Mandatory)][string]$Run,
    [ValidateSet('Clouds','Foliage','Both')][string]$Motion = 'Both'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$frames = Join-Path $Run 'frames'
$result = Get-Content -LiteralPath (Join-Path $frames 'scenario-result.json') -Raw | ConvertFrom-Json
if ($result.id -cne 'stereo-menu-motion' -or -not $result.success -or -not $result.hidden -or
    $result.worldReady -or $result.pairedScenarioCaptures -ne 2) {
    throw 'Expected a successful hidden menu-only scenario with two completed captures.'
}

function Measure-Region($Before, $After, $Region) {
    $x, $y, $width, $height = $Region
    $changed = $visible = 0
    $colors = [Collections.Generic.HashSet[int]]::new()
    for ($j = $y; $j -lt $y + $height; $j++) {
        for ($i = $x; $i -lt $x + $width; $i++) {
            $a = $Before.GetPixel($i, $j)
            $b = $After.GetPixel($i, $j)
            [void]$colors.Add($a.ToArgb())
            if ($a -ne $b) { $changed++ }
            if ([Math]::Abs($a.R - $b.R) + [Math]::Abs($a.G - $b.G) + [Math]::Abs($a.B - $b.B) -ge 18) { $visible++ }
        }
    }
    [pscustomobject]@{ Pixels = $width * $height; Changed = $changed; Visible = $visible; Colors = $colors.Count }
}

$failures = @()
foreach ($eye in 0, 1) {
    $images = [Collections.Generic.List[Drawing.Bitmap]]::new()
    try {
        foreach ($stage in 'backdrop', 'eye') {
            foreach ($name in 'motion-start', 'motion-later') {
                $image = [Drawing.Bitmap]::new((Resolve-Path -LiteralPath (Join-Path $frames "$name-menu-$stage-$eye.png")).Path)
                $images.Add($image)
                if ($image.Width -ne 960 -or $image.Height -ne 960) { throw 'Expected 960x960 captures.' }
            }
        }
        $before, $after, $composedBefore, $composedAfter = $images
        $panelX = if ($eye -eq 0) { 260 } else { 126 }
        # The two eye frusta project each landmark into different image columns.
        $sunX = if ($eye -eq 0) { 526 } else { 406 }
        $houseX = if ($eye -eq 0) { 233 } else { 115 }
        $traderX = if ($eye -eq 0) { 680 } else { 790 }
        $regions = [ordered]@{
            Clouds = @(0, 20, 350, 160)
            Foliage = @(740, 519, 143, 102)
            Sun = @($sunX, 444, 21, 21)
            Homestead = @($houseX, 352, 125, 72)
            Trader = @($traderX, 405, 30, 74)
            Menu = @($panelX, 407, 65, 128)
        }
        foreach ($name in $regions.Keys) {
            $stats = if ($name -eq 'Menu') { Measure-Region $composedBefore $composedAfter $regions[$name] }
                     else { Measure-Region $before $after $regions[$name] }
            "Eye $eye $name`: $($stats.Changed)/$($stats.Pixels) changed, $($stats.Visible) with RGB delta >= 18"
            if ($name -in @('Clouds','Foliage')) {
                if (($Motion -eq 'Both' -or $name -eq $Motion) -and $stats.Visible -lt 100) {
                    $failures += "Eye $eye $name did not visibly move"
                }
            } elseif ($stats.Changed -ne 0 -or ($name -in @('Homestead','Trader','Menu') -and $stats.Colors -lt 16)) {
                $failures += "Eye $eye $name was not stable"
            }
        }
    }
    finally { foreach ($image in $images) { $image.Dispose() } }
}
if ($failures.Count) { throw ($failures -join '; ') }
