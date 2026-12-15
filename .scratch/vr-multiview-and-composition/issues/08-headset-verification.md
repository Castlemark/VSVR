# 08: Verify the combined headset path

**What to build:** Establish that the integrated renderer removes duplicate work without changing the headset experience, and report its measured cost against baseline.

**Blocked by:** 02, 04, 05, 06, 07

**Status:** ready-for-agent

- [ ] Use simulated stereo captures for asymmetric visibility, unequal eye sizes, motion, temporal independence and UI. Exercise isolated and full replay, checking ordering, diagnostics and once-only updates.
- [ ] GPU captures show one draw across both views for eligible stock terrain and entities, and no finished-image flip or copy in menus, gameplay or replay.
- [ ] Confirm clear initialization failure for unsupported output and no projection for an incomplete pair.
- [ ] Confirm real headset parity for orientation, SDR color, depth, transparency, motion, gaze and UI alignment. Simulation alone cannot establish parity.
- [ ] Compare timed OpenXR baseline and candidate runs in **foggy village story** with matched viewpoint, movement, eye sizes, quality, runtime and profiling settings. Report CPU render times, GPU timings and submission FPS. Require work reduction and visual parity, not a fixed FPS gain.
- [ ] Follow the full build and scripted deployment rules. Use only the normal installation and existing profile with explicit permission for deployment, game runs and save or settings changes. Report blocked checks rather than claiming a pass.
