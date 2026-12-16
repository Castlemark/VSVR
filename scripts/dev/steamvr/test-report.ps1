$ErrorActionPreference = 'Stop'
dotnet build $PSScriptRoot --nologo -v:q
if ($LASTEXITCODE) { throw 'Fixture build failed' }

function Replay($samples) {
    $report = $samples | ForEach-Object { ConvertTo-Json $_ -Compress -Depth 5 } |
        dotnet "$PSScriptRoot\bin\Debug\net10.0\SteamVr.dll" report "$PSScriptRoot\fixture.csv"
    if ($LASTEXITCODE) { throw 'Replay failed' }
    $report | ConvertFrom-Json
}

function Poll($qpc, $frames, $count) {
    @{ Start=$qpc; End=($qpc+1); Focus=42; Renderer=42; Supported=$true; Enabled=$true
       Stats=@{ Pid=42; Submits=$count; Presents=($count*3); Reprojected=$count; Dropped=$count }
       Frames=$frames }
}

function Check($ok, $message) { if (!$ok) { throw $message } }

$start = Poll 100 @(@{Index=10; Flags=8}) 10
$next = Poll 150 @(@{Index=10; Flags=8}, @{Index=11; Flags=517}, @{Index=12; Flags=4}) 12
$r = (Replay @($start,$next)).Segments[0]
Check ($r.Supported -and $r.Enabled -and $r.MotionTriggers -eq 0 -and $r.Observed -eq 2) 'Enabled but inactive; exclude initial history'
Check ($r.ThrottledFrames -eq 2 -and $r.ReprojectionReasons -eq 1) 'Separate throttle, async and CPU flags'
Check ($r.Delta.Submits -eq 2 -and $r.Delta.Presents -eq 6 -and $r.Delta.Reprojected -eq 2 -and $r.Delta.Dropped -eq 2) 'Independent cumulative totals'
$last = Poll 190 @(@{Index=12; Flags=12}, @{Index=13; Flags=10}) 13
$outside = Poll 200 @(@{Index=14; Flags=8}) 14
$r = (Replay @($start,$next,$last,$outside)).Segments[0]
Check ($r.Observed -eq 3 -and $r.MotionTriggers -eq 2) 'Latest flags per index within QPC window'
$r = Replay @($start,$last)
Check ($r.Status -eq 'unverified' -and $r.Segments[0].Missing -eq 1 -and $r.Segments[0].Observed -eq 2) 'Missing index'
$foreign = Poll 165 @(@{Index=13; Flags=8}) 13
$resume = Poll 175 @(@{Index=14; Flags=8}) 14
$end = Poll 195 @(@{Index=15; Flags=0}) 15
foreach ($field in 'Focus','Renderer') {
    $foreign[$field] = 7
    $r = Replay @($start,$next,$foreign,$resume,$end)
    Check ($r.Status -eq 'unverified' -and $r.Segments.Count -eq 2 -and $r.Segments[1].Observed -eq 1 -and $r.Segments[1].MotionTriggers -eq 0) "Rebaseline after wrong $field"
    $foreign[$field] = 42
}
$last.Stats.Pid = 7
$r = Replay @($start,$next,$last)
Check ($r.Status -eq 'unverified' -and $r.Segments[0].Delta.Submits -eq 2) 'Reject foreign cumulative stats'
$reset = Poll 175 @(@{Index=13; Flags=0}) 1
$r = Replay @($start,$next,$reset,(Poll 190 @(@{Index=14; Flags=8}) 2))
Check ($r.Issues -contains 'counter reset' -and $r.Segments[1].Delta.Submits -eq 1) 'Counter reset'
foreach ($bad in @(@{}, $start, (Poll 110 @() 9), $outside)) {
    $r = Replay @($bad)
    Check ($r.Status -eq 'unverified' -and !$r.Segments.Count -and $r.Game.StereoSubmissions -eq 2) 'Unavailable evidence preserves game measurements'
}
$r = Replay @($start,$next,(Poll 175 @(@{Index=1; Flags=8}) 14))
Check ($r.Issues -contains 'index reset') 'History reset'
$tool = "$PSScriptRoot\bin\Debug\net10.0\SteamVr.dll"
$r = dotnet $tool observe $PID relative-path-not-a-library | dotnet $tool report "$PSScriptRoot\fixture.csv" | ConvertFrom-Json
Check ($r.Issues -contains 'observer unavailable') 'Missing library does not block game report'
$r = Replay @($start,(Poll 140 @(@{Index=11; Flags=0}) 10))
Check ($r.Status -eq 'unverified' -and $null -eq $r.Segments[0].Delta) 'Stale counters are not zero totals'
