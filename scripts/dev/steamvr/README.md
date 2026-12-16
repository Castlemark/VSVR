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
then uses the latest flags and presentation count per new index. Both focus and last renderer must
match before and after sampling, and totals must identify the same game PID.
Polling cannot exclude brief intervening focus switches. Missing indices,
resets, state changes, interruptions or uncovered edges over 250 ms compromise
whole-window evidence. Do not extrapolate partial segments.

`PresentCounts` groups the last observed `m_nNumFramePresents` for each
frame into `Zero`, `Once` and `Repeated` (two or more). `ExtraPresents`
counts presentations beyond the first. Recent frames may still be in flight.
Older captures without these counts report `null`. A repeated PC presentation
does not establish Motion Smoothing or what the headset displayed.

Read `MotionTriggers / Observed` as host timing records with bit `0x08`,
not synthesized frames. `Supported` and `Enabled` are separate queries.
`ReprojectionReasons` counts records with CPU/GPU reason bits, not async mode.
`ThrottledFrames` sums the throttle nibble, not its cause. `Delta` shows
submits, presents (including reprojections), generic reprojections and drops
from cumulative counters independently. `observed` describes sampling only:
zero triggers cannot exclude headset synthesis. Wireless delivery is unverified.

ABI reference: Valve [C table and layouts](https://github.com/ValveSoftware/openvr/blob/89a78f2224fae83a99334ee87609be92daed17f1/headers/openvr_capi.h)
and [flags and semantics](https://github.com/ValveSoftware/openvr/blob/89a78f2224fae83a99334ee87609be92daed17f1/headers/openvr.h).

## Matched wireless Steam Frame comparison

Only with approval, collect the above files into separate fresh directories for
Native and Half-Rate Rendering. Use one [candidate](../../../docs/bootstrap-and-installation.md#repeatable-windows-test-builds),
the normal Windows profile, SteamVR OpenXR and the same disposable world save,
view, warm-up, profiling, eye sizes, graphics and wireless stream configuration.
Restart for each mode. Record available [per-game controls](../../../docs/settings-reference.md)
and values separately: no manual limit for Native, half the confirmed Hz where
offered for Half-Rate Rendering; record Motion Smoothing independently. Note
unavailable controls rather than assuming they took effect. Confirm the log's
60-second total against `Host.Game.StereoSubmissions` and check dropped rows.

Save `run.json` per directory with these string fields (replace example values):

```json
{
  "Scene": "save, position, heading, time and weather",
  "Graphics": "build, profile, eye extents, settings and profiling",
  "Streaming": "SteamVR version, Steam Frame link, codec, resolution and bitrate",
  "Controls": "Frame Limit / Throttling Behavior; Motion Smoothing",
  "Stability": "untested",
  "Fallbacks": "untested",
  "DeliveryEvidence": "unverified"
}
```

Run offline from the repository root in PowerShell 7; this replays each raw
`steamvr.jsonl` against its own `xr-pacing.csv`, without connecting to SteamVR:

```powershell
dotnet build .\scripts\dev\steamvr
.\scripts\dev\steamvr\compare.ps1 .\artifacts\native .\artifacts\half > .\artifacts\pair.json
```

`Setup` compares the first three declarations exactly, not machine state.
Don't draw matched conclusions from missing or different settings. Compare
`ObservedHz` across arms too: different active rates confound a mode-only
comparison. These are periodic runtime readings, not requests or predicted
periods. `Inputs` counts successful world submissions by actual left/right
chain (Color, Depth, EXT or FB) and Valve call result (blank: no call).
These don't prove the runtime used an input. Use this build's CSV; older
traces lack mode evidence. Missing polls leave host evidence unverified.

`MeanMs`, nearest-rank `P95Ms` and `MaxMs` use successive successful world
`observed_qpc` timestamps, spanning skipped rows. Compare with one period for
Native and two for Half-Rate Rendering. `Pacing` fails if either submissions
per 60 seconds expressed as FPS or reciprocal mean rate misses by over 5%.
Require one known stable refresh, at least 32 intervals, no dropped rows and
59.5–60 seconds of trace coverage; otherwise unverified. An on-target average
can hide stalls. Inspect host issues and segments separately.

Outside the stationary sample, record headset world and panel drift during
head-only motion, walking, smooth/snap turns, teleports, loading, menu, HUD,
dialog and pause transitions. Where available repeat with refresh fallback
and missing inputs; explicitly list untested cases including EXT and FB.
Attach independent time-aligned stream or headset evidence separately.
Neither this comparison nor host counters verify wireless delivery or V1
Native Cadence. Never count repeats, reprojections or synthesized substitutes.
