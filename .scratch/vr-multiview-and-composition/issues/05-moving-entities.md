# 05: Draw moving entities once

**What to build:** Draw eligible moving entities from one animation update for both eyes, including entities visible around an edge to only one eye.

**Blocked by:** 03

**Status:** ready-for-agent

- [ ] Renderer-owned entity geometry and eye-indexed inputs yield one GPU draw across both views for each compatible stock draw.
- [ ] A moving entity has the same animation pose in both eyes, correct stereo separation and independent visibility as it crosses an occluder.
- [ ] Motion is relative to each eye's previous view. Geometry changes and removal leave no stale or duplicate entity in either eye.
- [ ] Incompatible draws retain their appearance and ordering with reported replay reasons.
