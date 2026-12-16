#requires -Version 7
param([Parameter(Mandatory)] [string]$Native, [Parameter(Mandatory)] [string]$ReprojectionData)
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
    if ($mode -ceq 'ReprojectionData' -and $first.mode -ceq 'HalfRate') { $mode = 'HalfRate' }
    $frequency = [long]$first.qpc_frequency
    $last = 0L
    $previous = 0L
    $gaps = [Collections.Generic.List[double]]::new()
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

    $mean = $p95 = $max = $null
    if ($gaps.Count) {
        $gaps.Sort()
        $mean = ($gaps | Measure-Object -Average).Average
        $p95 = [math]::Round($gaps[[math]::Ceiling(.95 * $gaps.Count)-1], 2)
        $max = [math]::Round($gaps[-1], 2)
    }
    $span = ($last - [long]$first.observed_qpc) / $frequency
    $complete = $span -ge 59.5 -and $span -le 60 -and $first.dropped_rows -eq '0'
    $fps = $report.Game.StereoSubmissions / 60
    [ordered]@{
        Mode=$mode; Operator=$notes; Inputs=$paths; Host=$report
        SpanSeconds=$span; DroppedRows=$first.dropped_rows
        SubmissionFps=if ($complete) { [math]::Round($fps,2) }
        MeanMs=if ($mean) { [math]::Round($mean,2) }; P95Ms=$p95; MaxMs=$max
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
