# SteamVR host evidence for timed OpenXR validation

Build the independent .NET 10 tool before the run. `.\scripts\dev\steamvr\test-report.ps1`
builds and replays fixtures without initializing OpenVR. Nothing ships with the game.

For an approved Windows x64 benchmark, set `VULKANSTORY_OPENXR_TIMED_VALIDATION=1`
and `VULKANSTORY_OPENXR_PACING_TRACE` to a fresh absolute `xr-pacing.csv` path
under `artifacts` in the game process. Use the normal installation and profile.
With SteamVR already running, attach during warm-up. In PowerShell 7 set `$gamePid`
to the game PID, `$openVr` to the absolute path of a trusted, already installed
x64 `openvr_api.dll`, and `$run` to the directory containing the trace.

```powershell
$tool = '.\scripts\dev\steamvr\bin\Debug\net10.0\SteamVr.dll'
dotnet $tool observe $gamePid $openVr > "$run\steamvr.jsonl"
# After the timed save and exit, replay on the same run's CSV:
Get-Content "$run\steamvr.jsonl" | dotnet $tool report "$run\xr-pacing.csv" > "$run\report.json"
```

`observe` is a separate background client, not a scene owner. It polls until
process exit. If unavailable, retain the game's original CSV and log; an empty
poll file also yields an unverified report. Check the game log for dropped CSV
rows. `Game.StereoSubmissions` counts submitted rows, not headset frames.

Only polls wholly between first and last game `observed_qpc` are considered.
Segment Start/End are QPC ticks. Each segment discards initial timing history,
then uses the latest flags per new index. Both focus and last renderer must
match before and after sampling, and totals must identify the same game PID.
Polling cannot exclude brief intervening focus switches. Missing indices,
resets, state changes, interruptions or uncovered edges over 250 ms compromise
whole-window evidence. Do not extrapolate partial segments.

Read `MotionTriggers / Observed` as host timing records with bit `0x08`,
not synthesized frames. `Supported` and `Enabled` are separate queries.
`ReprojectionReasons` counts records with CPU/GPU reason bits, not async mode.
`ThrottledFrames` sums the throttle nibble, not its cause. `Delta` shows
submits, presents (including reprojections), generic reprojections and drops
from cumulative counters independently. `observed` describes sampling only:
zero triggers cannot exclude headset synthesis. Wireless delivery is unverified.

ABI reference: Valve [C table and layouts](https://github.com/ValveSoftware/openvr/blob/89a78f2224fae83a99334ee87609be92daed17f1/headers/openvr_capi.h)
and [flags and semantics](https://github.com/ValveSoftware/openvr/blob/89a78f2224fae83a99334ee87609be92daed17f1/headers/openvr.h).
