# 08: Compare Native and Half-Rate Rendering wirelessly

**What to build:** Give the player a matched comparison on wireless Steam Frame from Windows SteamVR that distinguishes game pacing, host Motion Smoothing and headset delivery.

**Blocked by:** 02, 04, 05

**Status:** claimed

Worktree: C:\Users\Marc\Git\VSVR-reproject-08

- [ ] With user authorization, compare both modes using the same scene, graphics and streaming settings. Record active refresh, available per-app controls, selected input path and measured game intervals against two refresh periods per fresh frame.
- [ ] Check world and UI stability in the headset during movement, turns, teleports and panel transitions. Exercise refresh fallback and missing inputs where available. Exercise EXT or FB when supported and implemented; record untested paths explicitly.
- [ ] Check host attribution and timing coverage. Report throttling, triggers, reprojections and drops separately. Only independent stream or headset evidence establishes wireless delivery.
- [ ] Record measured mismatches as failures to meet the target and missing evidence as unverified. Do not count repeated, reprojected or synthesized substitutes toward V1 Native Cadence.
