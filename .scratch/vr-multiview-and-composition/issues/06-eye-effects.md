# 06: Preserve eye-specific effects

**What to build:** Apply post-effects and Application-side Foveation to Multiview output using the correct inputs and Eye Temporal State for each eye.

**Blocked by:** 03

**Status:** ready-for-agent

- [ ] Paired captures during motion show correct eye-specific depth and post-effects, including at an edge visible to only one eye.
- [ ] History, motion vectors and applied jitter remain eye-specific even with a common jitter phase. No image from one eye leaks into the other across frames or replay transitions.
- [ ] Gaze-driven and fixed foveation remain aligned with each eye's image, including when gaze tracking becomes unavailable.
