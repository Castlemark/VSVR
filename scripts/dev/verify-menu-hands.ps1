param([Parameter(Mandatory)][string]$FrameDirectory)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function Get-HandPixels([string]$Phase, [int]$Eye) {
    $path = Join-Path $FrameDirectory "menu-hands-$Phase-eye-$Eye.png"
    if (!(Test-Path -LiteralPath $path)) { throw "Missing stereo capture: $path" }
    $image = [Drawing.Bitmap]::new((Resolve-Path -LiteralPath $path).Path)
    try {
        if ($image.GetPixel(0, 0).A -ne 0) { throw "Eye $Eye overlays the panel with an opaque clear." }
        $left = @(0, 0, 0); $right = @(0, 0, 0)
        for ($y = 0; $y -lt $image.Height; $y++) {
            for ($x = 0; $x -lt $image.Width; $x++) {
                $p = $image.GetPixel($x, $y)
                if ($p.A -lt 128) { continue }
                # Detect the original warm skin palette, excluding the cool cuff.
                if ($p.R -lt 95 -or $p.R -le 1.25 * $p.G -or $p.G -le 1.12 * $p.B) { continue }
                $hand = if ($x -lt $image.Width / 2) { 'left' } else { 'right' }
                $sum = Get-Variable -Name $hand -ValueOnly
                $sum[0]++; $sum[1] += $x; $sum[2] += $y
            }
        }
        return @{ Left = $left; Right = $right }
    }
    finally { $image.Dispose() }
}

$both = @(foreach ($eye in 0, 1) { Get-HandPixels 'both' $eye })
foreach ($eye in 0, 1) {
    $sample = $both[$eye]
    if ($sample.Left[0] -lt 50 -or $sample.Right[0] -lt 50) { throw "Eye $eye needs two visible hands." }
}
foreach ($hand in 'Left', 'Right') {
    $x0 = $both[0][$hand][1] / $both[0][$hand][0]
    $x1 = $both[1][$hand][1] / $both[1][$hand][0]
    if ([Math]::Abs($x0 - $x1) -lt 2) { throw "$hand hand has no stereo disparity." }
}
foreach ($eye in 0, 1) {
    $leftLost = Get-HandPixels 'left-lost' $eye
    $rightLost = Get-HandPixels 'right-lost' $eye
    $back = Get-HandPixels 'recovered' $eye
    if ($leftLost.Left[0] -ne 0 -or $rightLost.Right[0] -ne 0) { throw "Eye $eye retained a stale hand." }
    foreach ($pair in @(@('Left', $rightLost), @('Right', $leftLost))) {
        $hand = $pair[0]
        $original = $both[$eye][$hand]
        $unaffected = $pair[1][$hand]
        $recovered = $back[$hand]
        if ($original[0] -ne $unaffected[0] -or $original[1] -ne $unaffected[1] -or $original[2] -ne $unaffected[2]) {
            throw "Eye $eye moved the still-tracked $hand hand."
        }
        if ($recovered[0] -lt 50 -or [Math]::Abs($original[2] / $original[0] - $recovered[2] / $recovered[0]) -lt 8) {
            throw "Eye $eye did not show $hand recovery at the new pose."
        }
    }
}
'Both eyes show independent hand placement, loss, and recovery at new poses.'
