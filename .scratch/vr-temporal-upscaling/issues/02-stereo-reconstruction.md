# 02: Reconstruct a stereo pair in the test harness

**What to build:** Exercise the real world-to-submission path with a test-only temporal provider so a tester can distinguish reconstruction from native fallback or stretching.

**Blocked by:** 01

**Status:** resolved

- [x] Capture unequal Recommended Eye Sizes, quality-derived reduced Internal Eye Sizes and exact final dimensions for both eyes.
- [x] Across moving frames, demonstrate distinct projections and independent contexts using each eye's color, depth, motion and history. Share world state and predicted display time; matching jitter phases are valid.
- [x] Compare captured views with native output to verify the Gameplay HUD, Menu Pointer and panels are composed at full resolution after reconstruction.
- [x] The test provider cannot be selected in normal play or qualify a vendor.

## Comments

Normal client, disposable save: artifacts/runs/sr02-{native,quality,performance}. Both reconstruction comparisons passed, including pre-UI scene correlation against a stretched control.
