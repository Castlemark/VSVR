# Improve reprojection

Status: ready-for-agent

## Problem Statement

A wireless Steam Frame player may want a 120 Hz display even when their Windows PC cannot render 120 fresh stereo frames per second. A frame cap alone cannot make SteamVR synthesize intermediate frames. Without accurate scene depth and player movement, the world and nearby panels can appear to move incorrectly. Game FPS alone cannot tell the player whether Motion Smoothing actually ran.

## Solution

**Submit reprojection data** is a saved, restart-required option on the VR tab, off by default. The user's revised scope supersedes the original half-rate requirement. Supply valid inputs throughout the session at any cadence. SteamVR owns refresh, pacing and Motion Smoothing.

## User Stories

1. As a player, I want Native selected by default so that upgrading preserves my current experience.
2. As a player, I want a saved VR setting with a restart notice so that I know when the change takes effect.
3. As a player, I want to return to Native so that I can compare modes without changing my graphics settings.
4. As a player, I want to submit reprojection data without changing or targeting a frame rate.
9. As a player, I want each eye's depth to match its image so that nearby objects remain at the correct distance.
10. As a player, I want walking and turning represented separately from head tracking so that my head movement is not applied twice.
11. As a player, I want teleports treated as discontinuities so that SteamVR does not extrapolate a trip across the world.
12. As a player, I want menus, loading screens, the Gameplay HUD and dialogs to use their visible depth so that panels do not drift with the scenery behind them.
13. As a player, I want gameplay to continue when optional inputs are unavailable so that unsupported extensions do not prevent VR use.
14. As a player with a compatible runtime, I want each eye's motion vectors used so that moving objects can contribute to reconstruction.
15. As a tester, I want to distinguish actual submitted inputs from downstream runtime behavior.
16. As a tester, I want missing evidence marked unverified so that host activity is not mistaken for wireless delivery.
17. As a maintainer, I want synthesized frames excluded from Native Cadence so that V1 comparisons remain meaningful.

## Implementation Decisions

- **Settings.** Apply the saved preference at startup. Preserve existing opt-ins. Keep `xrWaitFrame` and omit refresh negotiation, polling and target checks.
- **Stereo depth.** Across gameplay, the Gameplay HUD, Dialog Workspace, Pause Panel, Menu Panel and loading screens, submit `XR_KHR_composition_layer_depth` when valid. Match each final color view's eye, image rectangle, array index, projection and depth encoding. Never substitute the other eye's depth or scenery behind a panel. Omit invalid inputs and dependent metadata, preserve valid color submission and report the limitation.
- **Movement.** On the depth path with `XR_VALVE_app_space_delta_pose`, call `xrSetAppSpaceDeltaPoseVALVE` once per eligible frame between `xrWaitFrame` and `xrEndFrame`, using the first projection layer's space and the frame's display time. Submit inverse(previous) * current app space. Include locomotion and smooth or snap turns; exclude tracked head motion. Use identity for teleports and absent history. Rebase after discontinuities; never reuse stale movement or make a layer-specific call on an empty frame.
- **Motion vectors.** Select from capabilities of the connected PC runtime and valid Eye Temporal State. Prefer `XR_EXT_frame_synthesis`, then `XR_FB_space_warp`. Use that extension's movement input instead of a separate Valve call. If neither path is usable, fall back to valid depth with Valve movement where available, then depth alone or color alone.
- **Validation telemetry.** Collect SteamVR evidence alongside the timed OpenXR benchmark. The proposed collector is a separate OpenVR background observer. Verify game process attribution, deduplicate frame records, flag gaps and separate focus changes or counter resets. Record `VRCompositor_ReprojectionMotion` (`0x08`) triggers against observed records, not as a count of synthesized display frames. Separate support, enabled state, throttling, generic reprojections and drops. Unavailable or unreliable evidence is unverified, not zero.

## Testing Decisions

- **Test observable outcomes.** Reuse the VR settings and panel composition tests and simulated XR harness for persistence, restart behavior, mode selection, paired-eye output and UI transitions. Do not assert private helper structure.
- **Check the actual submission contract.** Simulation alone cannot prove native OpenXR submission. Capture outgoing frame calls at the OpenXR boundary to check extension selection, depth alignment, display time, space, movement and call order. Cover unequal eye rectangles, missing inputs, head-only movement, locomotion, smooth and snap turns, teleports, first frames, session resets and discarded projections.
- **Check the report.** Verify per-eye inputs and movement results independent of timing. Host diagnostics are optional and cannot establish wireless delivery.
- **Compare on hardware.** Keep the same launch method, scene, graphics, streaming and runtime controls for both settings. Check submitted data and visual stability, not a cadence target.

## Out of Scope

No game-side limiter, alternate-frame skipping, automatic SteamVR preference changes, replacement compositor, desktop frame generation, standalone port or change to V1 Native Cadence. No guarantee that selecting the mode forces synthesis.

## Further Notes

The tested Windows runtime advertised Valve movement but neither motion-vector extension. Availability of wireless per-app throttling, host smoothing telemetry and headset delivery evidence remains open. The [pacing research](pacing-research.md) documents the evidence and limitations. No hardware results are claimed.
