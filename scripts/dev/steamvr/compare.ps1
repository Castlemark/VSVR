#requires -Version 7
param([Parameter(Mandatory)] [string]$Native, [Parameter(Mandatory)] [string]$HalfRate)
$ErrorActionPreference = 'Stop'
$tool = "$PSScriptRoot\bin\Debug\net10.0\SteamVr.dll"

function Read-Arm($dir, $mode) {
    $notes = if (Test-Path -LiteralPath "$dir\run.json") {
        Get-Content -LiteralPath "$dir\run.json" -Raw | ConvertFrom-Json
    }
    $csv = "$dir\xr-pacing.csv"
    $rows = @(Import-Csv -LiteralPath $csv)
    if (!$rows.Count) { throw "Empty trace: $csv" }
    $first = $rows[0]
    $frequency = [long]$first.qpc_frequency
    $last = 0L
    $previous = 0L
    $gaps = [Collections.Generic.List[double]]::new()
    $rates = [Collections.Generic.HashSet[string]]::new()
    $frame = 0
    foreach ($row in $rows) {
        $time = [long]$row.observed_qpc
        $frame++
        if ($row.mode -cne $mode -or $row.pid -ne $first.pid -or [uint]$row.pid -eq 0 -or
            $frequency -le 0 -or $row.qpc_frequency -ne $first.qpc_frequency -or $time -le $last -or
            [int]$row.frame -ne $frame -or $row.stereo_submitted -notin '0','1') {
            throw "Invalid $mode trace at row $frame in $csv"
        }
        $last = $time
        [void]$rates.Add($row.active_hz)
        if ($row.stereo_submitted -eq '1') {
            if ($previous) { $gaps.Add(1000.0 * ($time - $previous) / $frequency) }
            $previous = $time
        }
    }
    $paths = @($rows | Where-Object stereo_submitted -eq '1' |
        Group-Object left_input,right_input,valve_result | ForEach-Object {
            $sample = $_.Group[0]
            [ordered]@{ Left=$sample.left_input; Right=$sample.right_input; Valve=$sample.valve_result; Count=$_.Count }
        })
    $polls = "$dir\steamvr.jsonl"
    $report = $(if (Test-Path -LiteralPath $polls) { Get-Content -LiteralPath $polls } else { 'null' }) |
        dotnet $tool report $csv | ConvertFrom-Json
    if ($LASTEXITCODE -or !$report) { throw "Observer replay failed for $dir" }

    $target = $interval = $mean = $p95 = $max = $null
    if ($rates.Count -eq 1 -and [double]$first.active_hz -gt 0 -and [double]::IsFinite([double]$first.active_hz)) {
        $target = [double]$first.active_hz
        if ($mode -eq 'HalfRate') { $target /= 2 }
        $interval = [math]::Round(1000 / $target, 2)
    }
    if ($gaps.Count) {
        $gaps.Sort()
        $mean = ($gaps | Measure-Object -Average).Average
        $p95 = [math]::Round($gaps[[math]::Ceiling(.95 * $gaps.Count)-1], 2)
        $max = [math]::Round($gaps[-1], 2)
    }
    $verdict = 'unverified'
    $span = ($last - [long]$first.observed_qpc) / $frequency
    $complete = $span -ge 59.5 -and $span -le 60 -and $first.dropped_rows -eq '0'
    $fps = $report.Game.StereoSubmissions / 60
    if ($complete -and $target -and $gaps.Count -ge 32) {
        $verdict = if ([math]::Abs($fps - $target) -gt .05 * $target -or
                       [math]::Abs(1000 / $mean - $target) -gt .05 * $target) { 'failed' } else { 'on target' }
    }
    [ordered]@{
        Mode=$mode; Operator=$notes; ObservedHz=@($rates); Inputs=$paths; Host=$report
        SpanSeconds=$span; DroppedRows=$first.dropped_rows; TargetFps=$target; TargetMs=$interval
        SubmissionFps=if ($complete) { [math]::Round($fps,2) }
        MeanMs=if ($mean) { [math]::Round($mean,2) }; P95Ms=$p95; MaxMs=$max; Pacing=$verdict
    }
}

$a = Read-Arm $Native Native
$b = Read-Arm $HalfRate HalfRate
$setup = 'operator matched'
foreach ($key in 'Scene','Graphics','Streaming') {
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
[ordered]@{ Setup=$setup; Native=$a; HalfRate=$b; WirelessDelivery='unverified'; NativeCadence='unverified' } |
    ConvertTo-Json -Depth 12
