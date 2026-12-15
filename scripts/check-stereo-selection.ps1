<#
.SYNOPSIS
Checks eight attempts from one fresh simulated stereo temporal capture.
.DESCRIPTION
Use the capture procedure in docs/headless-harness.md with 1440x1600 left,
1536x1472 right and desktop frame generation requested. Supply the expected
desktop choices independently. Check off and an unverified provider without
a fault, then repeat the latter with upscaler-unavailable and -Unavailable.
Check client-main.log for the provider, quality and decline reason on changes.
These captures cannot qualify a provider.
.EXAMPLE
.\scripts\check-stereo-selection.ps1 -Directory artifacts\runs\unavailable -Provider fsr3 -Quality quality -FrameGeneration fsr3 -Unavailable
#>
param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][string]$Provider,
    [Parameter(Mandatory)][string]$Quality,
    [Parameter(Mandatory)][ValidateSet('dlss','fsr3','xess')][string]$FrameGeneration,
    [switch]$Unavailable
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
foreach ($attempt in 0..7) {
    $prefix = 'stereo-temporal-{0:D4}' -f $attempt
    $pair = Get-Content -Raw -LiteralPath (Join-Path $Directory "$prefix.json") | ConvertFrom-Json
    if ($pair.requestedFrameGeneration -ne $FrameGeneration -or
        $pair.desktopFrameGenerationAfter -ne $FrameGeneration -or
        $pair.stereoFrameGeneration -ne 'off' -or $pair.effectiveFrameGeneration -ne 'off' -or
        $pair.hostGeneratedPresents -ne 0) {
        throw "$prefix desktop frame generation changed or leaked into stereo"
    }
    if ($Provider -eq 'off') {
        if ($Unavailable -or $pair.stereoUpscalerRequested -or $null -ne $pair.declineReason) {
            throw "$prefix unexpected request or refusal"
        }
    } elseif (!$pair.stereoUpscalerRequested -or $pair.declineReason -notmatch 'not verified for VR' -or
        ($Unavailable -and $pair.declineReason -notmatch 'simulated provider unavailable')) {
        throw "$prefix missing fallback diagnostic"
    }
    if ($pair.desktopUpscalerAfter -ne $Provider -or $pair.desktopQualityAfter -ne $Quality) {
        throw "$prefix desktop selection changed"
    }
    if ($pair.requestedUpscaler -ne $Provider -or $pair.requestedQuality -ne $Quality -or
        $pair.selectedUpscaler -ne 'off' -or $pair.renderedEyes -ne 2 -or
        $pair.submitted -ne ($attempt -ne 5)) {
        throw "$prefix unexpected desktop choice, selection or submission"
    }
    foreach ($eye in 0,1) {
        $image = $pair.eyes[$eye]
        $width = @(1440,1536)[$eye]
        $height = @(1600,1472)[$eye]
        if ($image.internalWidth -ne $width -or $image.internalHeight -ne $height -or
            $image.Width -ne $width -or $image.Height -ne $height -or $image.upscaled -ne $false) {
            throw "$prefix eye $eye was not native"
        }
        $path = Join-Path $Directory "$prefix-eye$eye.png"
        $stream = [IO.File]::OpenRead((Resolve-Path -LiteralPath $path).Path)
        try {
            $header = New-Object byte[] 24
            if ($stream.Read($header, 0, 24) -ne 24 -or
                [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($header, 16)) -ne $width -or
                [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($header, 20)) -ne $height) {
                throw "$prefix eye $eye unexpected PNG extent"
            }
        } finally { $stream.Dispose() }
    }
}
