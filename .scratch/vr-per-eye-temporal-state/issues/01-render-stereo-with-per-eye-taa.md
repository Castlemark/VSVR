# 01: Render stereo with per-eye TAA

**What to build:** When built-in TAA is requested, render both OpenXR world views with independent Eye Temporal State. Use the stereo pair as the unit of history continuity, so that a broken frame cannot leave one eye reconstructing from newer history than the other.

**Blocked by:** None (can start immediately)

**Status:** ready-for-agent

- [ ] With TAA active, each eye reconstructs from only its own previous image and uses camera and object motion in its own unjittered render-pixel coordinates (`previousPixel - currentPixel`). Both eyes use the same phase per stereo frame but apply and record jitter in their own render pixels.
- [ ] Define the history-reuse boundary for a complete usable pair. When a pair is incomplete, neither eye's update is reused; both histories and the shared jitter phase restart on the next usable pair.
- [ ] Camera cuts, world or XR session changes, incompatible eye-size or projection changes, and temporal-mode changes restart the pair. Ordinary tracking motion does not.
- [ ] With no temporal mode requested, both eyes still render without temporal reconstruction. Preserve once-per-frame world updates, existing HUD and dialog composition, and desktop mono behavior. Vendor providers remain disabled in stereo in this slice.
- [ ] At the normal-client simulated stereo-pair seam, inspect both eyes with equal and unequal extents, asymmetric projections, moving views and objects, a discontinuity, and an incomplete pair. Reuse existing capture and scenario facilities where possible; add only the narrow observation or fault trigger needed at that seam.
