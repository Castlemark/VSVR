# 08: Compare Native and Half-Rate Rendering wirelessly

**What to build:** Give the player a matched comparison on wireless Steam Frame from Windows SteamVR that distinguishes game pacing, host Motion Smoothing and headset delivery.

**Blocked by:** 02, 04, 05

**Status:** claimed

- [ ] With user authorization, compare both modes using the same scene, graphics and streaming settings. Record active refresh, available per-app controls, selected input path and measured game intervals against two refresh periods per fresh frame.
- [ ] Check world and UI stability in the headset during movement, turns, teleports and panel transitions. Exercise refresh fallback and missing inputs where available. Exercise EXT or FB when supported and implemented; record untested paths explicitly.
- [x] Check host attribution and timing coverage. Report throttling, triggers, reprojections and drops separately. Only independent stream or headset evidence establishes wireless delivery.
- [x] Record measured mismatches as failures to meet the target and missing evidence as unverified. Do not count repeated, reprojected or synthesized substitutes toward V1 Native Cadence.

## Comments

At 120 Hz with unchanged SteamVR controls, Native submitted 5,328 stereo frames in 60 seconds (88.8 FPS). The initial Half-Rate run submitted 5,283 color-only frames. The fullscreen stock UI draw invalidated both eyes' world depth. After pairing stock UI color and depth, all 5,225 measured submissions included both eyes' depth and a successful Valve call (87.08 FPS, mean 11.48 ms, p95 14.93 ms). The 60 FPS pacing target failed.

The host observer attributed 5,222 records to the fixed run with no index gaps; it reported smoothing unsupported and disabled, zero triggers, throttling, generic reprojections and drops. This does not verify wireless delivery or headset synthesis. The baseline predates the fix; the setup match is unverified. Per-app control availability, visual stability, fallback refresh and live EXT/FB paths remain unverified. Local evidence: `artifacts/runs/reprojection-ui1-comparison.json` and the corresponding `reprojection-7b4b8f9-native` and `reprojection-ui1-half` run directories.

SteamVR's VulkanStory controls were subsequently inspected: Throttling Behavior offered Auto (selected) and Limit, and Motion Smoothing showed Not Supported. Repeating with Auto at 120 Hz yielded 5,270 stereo depth submissions with successful Valve calls in 60 seconds (87.83 FPS, not half-rate). The updated observer recorded exactly one presentation for each of 5,263 attributable host frame indices, no index gaps, no repeated presentations and no smoothing triggers. The observer window excludes the initial history and incomplete edge polls. This does not establish what the headset displayed between submissions. Evidence: `artifacts/runs/reprojection-ui1-auto-presents/report.json`, raw polls and game trace alongside it. Native restored after automatic exit.

Selecting Limit at 60 FPS in SteamVR's VulkanStory profile did not constrain the directly launched benchmark. At 120 Hz the game submitted 5,298 frames in 60 seconds (88.30 FPS, mean 11.33 ms), all with stereo depth and successful Valve calls. The host recorded 5,292 single presentations with zero repeats, throttling, smoothing triggers, generic reprojections or drops. The UI selection does not establish that SteamVR applied that profile to the benchmark process. Evidence: `artifacts/runs/reprojection-ui1-limit60/report.json` and adjacent game trace. The game profile was restored to Native.

SteamVR's `vrserver.txt` confirmed different application keys: direct launch (PID 788) used `system.generated.openxr.vulkanstory.vintagestory.exe`; manual Steam launch (PID 36360) used the intended `steam.app.3977888881`. In `artifacts/runs/steam-manual-36360/steamvr.jsonl`, all 410 polls matched the game. Over 25.54 seconds the host counted 2,420 submissions (94.76/s), each presented once, with no timing gaps, throttling, smoothing triggers, reported reprojections or new drops. This host-only sample did not verify the active limit after attempted Auto restoration, game mode, refresh or headset output.

The user confirmed Auto for that sample, then selected manual 60 FPS in the same Steam session. All 415 polls matched PID 36360. The host counted 1,548 submissions in 25.86 seconds (59.86/s, mean 16.70 ms), with one throttle interval and one presentation per frame, no index gaps, smoothing triggers, reported reprojections or new drops. SteamVR pacing worked on the Steam profile; this does not verify headset synthesis or the game's enhanced inputs. Evidence: `artifacts/runs/steam-manual-36360-limit60/steamvr.jsonl`.
