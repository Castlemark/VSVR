# Capture stereo-menu-stock.json with -Stereo -StereoEyeSize 960x960 and
# VULKANSTORY_HEADLESS_MENU_EYES=1, VULKANSTORY_HEADLESS_MENU_COMPOSED=1.
# Use the neutral pose and otherwise identical settings (clouds off),
# changing only intSettings.shadowMapQuality (0 vs. an enabled tier).
param(
    [Parameter(Mandatory)][string]$ShadowsOff,
    [Parameter(Mandatory)][string]$ShadowsOn
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

# Same meadow locations in the two neutral eye views. Probe the projected
# shadows on grass/path, not the dark sides of buildings or foliage.
$sites = @(
    @{ name = 'homestead shadow across the path'; left = @(436, 650, 510, 735); right = @(315, 650, 385, 735) },
    @{ name = 'stall shadow on the lawn'; left = @(872, 565, 955, 675); right = @(772, 575, 847, 635) },
    @{ name = 'oak shadow on the lawn'; left = @(20, 720, 185, 900); right = @(0, 720, 90, 900) }
)

$failures = [Collections.Generic.List[string]]::new()
foreach ($eye in 0, 1) {
    $off = [Drawing.Bitmap]::new((Resolve-Path "$ShadowsOff/frames/menu-eye-$eye.png").Path)
    $on = $null
    try {
        $on = [Drawing.Bitmap]::new((Resolve-Path "$ShadowsOn/frames/menu-eye-$eye.png").Path)
        if ($off.Width -ne 960 -or $off.Height -ne 960 -or $off.Size -ne $on.Size) {
            throw "Eye ${eye}: expected matching 960x960 captures."
        }

        foreach ($site in $sites) {
            $x0, $y0, $x1, $y1 = if ($eye -eq 0) { $site.left } else { $site.right }
            $dark = $samples = 0
            for ($y = $y0; $y -lt $y1; $y += 2) {
                for ($x = $x0; $x -lt $x1; $x += 2) {
                    $a = $off.GetPixel($x, $y)
                    $b = $on.GetPixel($x, $y)
                    if ($a.G - $b.G -ge 10 -and $a.R - $b.R -ge 5) { $dark++ }
                    $samples++
                }
            }
            "Eye ${eye}, $($site.name): $dark/$samples samples darkened"
            if ($dark -lt .75 * $samples) {
                $failures.Add("Eye ${eye}: expected $($site.name).")
            }
        }

        # A nearby unobstructed stretch of the path must remain sunlit.
        $x0 = if ($eye -eq 0) { 650 } else { 530 }
        for ($y = 800; $y -lt 900; $y += 2) {
            for ($x = $x0; $x -lt $x0 + 100; $x += 2) {
                if ($off.GetPixel($x, $y) -ne $on.GetPixel($x, $y)) {
                    throw "Eye ${eye}: shadows changed unobstructed path at ($x,$y)."
                }
            }
        }

        # The stable stock button column on the *composed* curved panel,
        # excluding animated title art and the tracked hands.
        $x0 = if ($eye -eq 0) { 260 } else { 126 }
        for ($y = 407; $y -lt 535; $y++) {
            for ($x = $x0; $x -lt $x0 + 65; $x++) {
                if ($off.GetPixel($x, $y) -ne $on.GetPixel($x, $y)) {
                    throw "Eye ${eye}: shadows changed Menu Panel controls at ($x,$y)."
                }
            }
        }
        "Eye ${eye}: Menu Panel controls pixel-identical"
    }
    finally {
        $off.Dispose()
        if ($null -ne $on) { $on.Dispose() }
    }
}
if ($failures.Count) { throw ($failures -join "`n") }
