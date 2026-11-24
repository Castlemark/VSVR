# 05: Decide V1 from the Native Cadence acceptance run

**What to build:** Deliver a reproducible 90 Hz pass, fail, or unverified decision for the complete VR candidate on the pinned wireless setup. Report 120 Hz separately if evaluated. Follow the [V1 specification](../../../docs/vulkanstory-vr-v1-spec.md).

**Blocked by:** [02: Render at each eye's Recommended Eye Size](./02-recommended-eye-size.md), [03: Look around with Rotation-only Head Tracking](./03-rotation-only-head-tracking.md), and [04: Show the Medium Quality Profile in both eyes](./04-medium-quality-in-both-eyes.md).

**Status:** done (owner accepted current performance)

The original unfoveated 90 Hz fresh-frame gate was waived, not verified.
120 Hz remains a stretch goal.

- [ ] At verified 90 Hz, take three 60-second samples in each pinned view, each after 30 seconds of warm-up, at exact eye size and the Medium Quality Profile. Each passing sample must deliver fresh game frames in at least 99% of headset refresh intervals with no three consecutive misses.
- [ ] Use compositor and wireless delivery evidence; count repeated, reprojected or generated substitutes as misses. Mark the numerical gate unverified if freshness cannot be established. Record invalid or interrupted runs and why; do not discard slow runs. Visible repeat judder prevents a pass even when PC timings look good.
- [ ] Obtain the user's focused headset verification of stereo, tracking, visible stock effects, and normal world entry, desktop menu transition, save, and exit. A verified 90 Hz pass completes V1 without an OpenGL comparison, 120 Hz, or Application-side Foveation.
- [ ] If a verified performance miss remains, profile it and test one measured optimization at a time. Keep and combine improvements only with matched before/after evidence and no quality or pacing regression. Stop for review if no bounded, measured optimization remains or if a compatibility or measurement blocker has no bounded fix.
