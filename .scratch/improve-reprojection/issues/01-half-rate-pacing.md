# 01: Select Half-Rate Rendering and see actual pacing

**What to build:** Let players opt into Half-Rate Rendering on the VR tab and see whether the game is meeting its target without changing SteamVR settings.

**Blocked by:** None (can start immediately)

**Status:** claimed

Worktree: C:\Users\Marc\Git\VSVR-reproject-01

- [ ] Settings tests cover Native by default, saving either mode, the restart notice and applying changes only at startup. Returning to Native restores existing behavior without changing graphics settings.
- [ ] Request 120 Hz through XR_FB_display_refresh_rate when supported in Half-Rate Rendering. Follow confirmed refresh changes, including after a refused request. Verify 60/120, 45/90 and 36/72; unknown refresh means unknown target, not an estimate from xrWaitFrame.
- [ ] Show selected mode, active refresh, target, measured stereo game cadence and frame times. Known timing samples distinguish insufficient evidence from a mismatch such as 90 FPS at 90 Hz against a 45 FPS target. Do not infer Motion Smoothing.
- [ ] Explain SteamVR per-application throttling and separate Motion Smoothing controls. Keep runtime pacing without an app cap, alternate-frame skipping or automatic preference edits.
