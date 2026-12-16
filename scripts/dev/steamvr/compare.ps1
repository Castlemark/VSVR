#requires -Version 7
param([Parameter(Mandatory)] [string]$Native, [Parameter(Mandatory)] [string]$ReprojectionData)
$ErrorActionPreference = 'Stop'
$tool = "$PSScriptRoot\bin\Debug\net10.0\SteamVr.dll"

function Read-Arm($dir, $mode) {
    $notes = if (Test-Path -LiteralPath "$dir\run.json") {
        Get-Content -LiteralPath "$dir\run.json" -Raw | ConvertFrom-Json
    }
    $csv = "$dir\xr-pacing.csv"
    $polls = "$dir\steamvr.jsonl"
    $report = $(if (Test-Path -LiteralPath $polls) { Get-Content -LiteralPath $polls } else { 'null' }) |
        dotnet $tool report $csv | ConvertFrom-Json
    if ($LASTEXITCODE -or !$report) { throw "Observer replay failed for $dir" }

    $game = $report.Game
    if ($game.Mode -cne $mode) { throw "Expected $mode trace in $dir" }
    [ordered]@{
        Mode=$mode; Operator=$notes; Inputs=$game.Inputs; Host=$report
        SpanSeconds=$game.SpanSeconds; DroppedRows=$game.DroppedRows
        SubmissionFps=$game.SubmissionFps
        MeanMs=$game.MeanMs; P95Ms=$game.P95Ms; MaxMs=$game.MaxMs
    }
}

$a = Read-Arm $Native Native
$b = Read-Arm $ReprojectionData ReprojectionData
$setup = 'operator matched'
foreach ($key in 'Scene','Graphics','Streaming','Controls') {
    $left = $a.Operator.$key
    $right = $b.Operator.$key
    if ([string]::IsNullOrWhiteSpace($left) -or [string]::IsNullOrWhiteSpace($right) -or
        $left -in 'unknown','unverified' -or $right -in 'unknown','unverified') {
        $setup = 'unverified'
    } elseif ($left -cne $right) {
        $setup = 'mismatch'
        break
    }
}
[ordered]@{ Setup=$setup; Native=$a; ReprojectionData=$b; WirelessDelivery='unverified'; NativeCadence='unverified' } |
    ConvertTo-Json -Depth 12
