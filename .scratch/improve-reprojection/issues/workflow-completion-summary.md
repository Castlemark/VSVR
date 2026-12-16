# Improve reprojection

## Delivered

- **Submit reprojection data** replaces the half-rate target. The VR setting is off by default and requires a restart. SteamVR controls refresh, pacing and Motion Smoothing.
- **OpenXR inputs:** Per-eye depth follows the world and visible UI. Compatible runtimes receive motion vectors and player movement through EXT frame synthesis or FB space warp. Otherwise, the game sends valid depth with Valve movement when available, or color alone.
- **History resets:** The game withholds stale vectors until compatible eye history returns, preserving valid depth and movement.

## Verification

- **77 focused tests passed** (19 Vulkan, 58 game). Both vector reset and recovery cases failed before the fix and passed afterward. Re-review found no blockers.
- **SteamVR:** Offline telemetry fixtures and trace replay passed. An earlier [wireless capture](08-wireless-comparison.md) recorded stereo depth and successful Valve movement calls on all 5,225 submissions.

## Caveats

- **Hardware:** The user approved the visuals on `0f3d833`. The tested runtime offered neither vector extension. Live EXT/FB operation and headset-side synthesis remain unverified.
- **Deployment:** The installed build is `80ae30a`. The reviewed history fix `796b537` has not been deployed.
