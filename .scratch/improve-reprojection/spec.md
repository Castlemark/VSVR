# Improve reprojection

Status: ready-for-agent

## Problem Statement

A wireless Steam Frame player may want a 120 Hz display even when their Windows PC cannot render 120 fresh stereo frames per second. A frame cap alone cannot make SteamVR synthesize intermediate frames. Without accurate scene depth and player movement, the world and nearby panels can appear to move incorrectly. Game FPS alone cannot tell the player whether Motion Smoothing actually ran.

## Solution

Add **Half-Rate Rendering** as a saved, restart-required option on the VR tab. Keep Native as the default. Request 120 Hz and target one fresh stereo frame per two actual headset refreshes. Let SteamVR pace the game and control Motion Smoothing. Supply valid reprojection inputs throughout the session, even when pacing misses the target. Show the target, measured game performance and what SteamVR can verify separately.

## User Stories

1. As a player, I want Native selected by default so that upgrading preserves my current experience.
2. As a player, I want a saved VR setting with a restart notice so that I know when the change takes effect.
3. As a player, I want to return to Native so that I can compare modes without changing my graphics settings.
4. As a Steam Frame player, I want 60 fresh stereo frames per second at 120 Hz so that the game has more time to render each frame.
5. As a player at 90 or 72 Hz, I want a target of 45 or 36 FPS respectively so that the target follows my display.
6. As a player, I want instructions for SteamVR's per-game controls so that I can configure throttling and smoothing independently.
7. As a player, I want to see when half-rate pacing is inactive so that I do not mistake my selection for an achieved result.
8. As a player, I want valid reprojection inputs to remain available when pacing misses its target so that I can still benefit from them.
9. As a player, I want each eye's depth to match its image so that nearby objects remain at the correct distance.
10. As a player, I want walking and turning represented separately from head tracking so that my head movement is not applied twice.
11. As a player, I want teleports treated as discontinuities so that SteamVR does not extrapolate a trip across the world.
12. As a player, I want menus, loading screens, the Gameplay HUD and dialogs to use their visible depth so that panels do not drift with the scenery behind them.
13. As a player, I want gameplay to continue when optional inputs are unavailable so that unsupported extensions do not prevent VR use.
14. As a player with a compatible runtime, I want each eye's motion vectors used so that moving objects can contribute to reconstruction.
15. As a tester, I want refresh, frame times, throttling, reprojections, drops and smoothing triggers reported separately so that I can diagnose missed targets.
16. As a tester, I want missing evidence marked unverified so that host activity is not mistaken for wireless delivery.
17. As a maintainer, I want synthesized frames excluded from Native Cadence so that V1 comparisons remain meaningful.

## Implementation Decisions

- **Settings and pacing.** Apply the saved mode at startup. Native preserves existing behavior. In Half-Rate Rendering, request 120 Hz through `XR_FB_display_refresh_rate` when supported. Recalculate the target whenever confirmed refresh changes. If refresh is unknown, report the target as unknown rather than assuming the request succeeded or deriving panel Hz from `xrWaitFrame`.
- **Player feedback.** Retain runtime pacing through `xrWaitFrame`. Explain SteamVR's per-application Frame Limit / Throttling Behavior and separate Motion Smoothing control where available. Show selected mode, active refresh, target, measured game cadence and frame times. For example, 90 FPS at 90 Hz means "Target: 45 FPS - Half-rate not active." Distinguish a mismatch from insufficient evidence. Do not disable valid inputs on a mismatch.
- **Stereo depth.** Across gameplay, the Gameplay HUD, Dialog Workspace, Pause Panel, Menu Panel and loading screens, submit `XR_KHR_composition_layer_depth` when valid. Match each final color view's eye, image rectangle, array index, projection and depth encoding. Never substitute the other eye's depth or scenery behind a panel. Omit invalid inputs and dependent metadata, preserve valid color submission and report the limitation.
- **Movement.** On the depth path with `XR_VALVE_app_space_delta_pose`, call `xrSetAppSpaceDeltaPoseVALVE` once per eligible frame between `xrWaitFrame` and `xrEndFrame`, using the first projection layer's space and the frame's display time. Submit inverse(previous) * current app space. Include locomotion and smooth or snap turns; exclude tracked head motion. Use identity for teleports and absent history. Rebase after discontinuities; never reuse stale movement or make a layer-specific call on an empty frame.
- **Motion vectors.** Select from capabilities of the connected PC runtime and valid Eye Temporal State. Prefer `XR_EXT_frame_synthesis`, then `XR_FB_space_warp`. Use that extension's movement input instead of a separate Valve call. If neither path is usable, fall back to valid depth with Valve movement where available, then depth alone or color alone.
- **Validation telemetry.** Collect SteamVR evidence alongside the timed OpenXR benchmark. The proposed collector is a separate OpenVR background observer. Verify game process attribution, deduplicate frame records, flag gaps and separate focus changes or counter resets. Record `VRCompositor_ReprojectionMotion` (`0x08`) triggers against observed records, not as a count of synthesized display frames. Separate support, enabled state, throttling, generic reprojections and drops. Unavailable or unreliable evidence is unverified, not zero.

## Testing Decisions

- **Test observable outcomes.** Reuse the VR settings and panel composition tests and simulated XR harness for persistence, restart behavior, mode selection, paired-eye output and UI transitions. Do not assert private helper structure.
- **Check the actual submission contract.** Simulation alone cannot prove native OpenXR submission. Capture outgoing frame calls at the OpenXR boundary to check extension selection, depth alignment, display time, space, movement and call order. Cover unequal eye rectangles, missing inputs, head-only movement, locomotion, smooth and snap turns, teleports, first frames, session resets and discarded projections.
- **Check the report.** Feed known timing samples into benchmark reporting. Cover 120/90/72 Hz, denied or unknown refresh, rate changes, full-rate mismatch, enabled-but-not-triggered smoothing, duplicate records, missing samples and wrong-process data.
- **Compare on hardware.** Use matched Native and Half-Rate Rendering runs on wireless Windows SteamVR with the same scene, graphics and streaming settings. Record active refresh and game frame intervals; compare against two refresh periods per fresh frame. Check motion and panel stability in the headset. Verify SteamVR controls and observer attribution on this connection. Report pacing, smoothing and wireless delivery independently. A measured mismatch is not a pass; missing evidence is unverified. Only independent stream or headset evidence can establish wireless delivery.

## Out of Scope

No game-side limiter, alternate-frame skipping, automatic SteamVR preference changes, replacement compositor, desktop frame generation, standalone port or change to V1 Native Cadence. No guarantee that selecting the mode forces synthesis.

## Further Notes

The tested Windows runtime advertised Valve movement but neither motion-vector extension. Availability of wireless per-app throttling, host smoothing telemetry and headset delivery evidence remains open. The [pacing research](pacing-research.md) documents the evidence and limitations. No hardware results are claimed.
