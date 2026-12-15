# 04: Extend Multiview across terrain

**What to build:** Extend shared drawing to remaining eligible stock terrain, including cutouts and transparent surfaces, without changing what is visible through them.

**Blocked by:** 03

**Status:** ready-for-agent

- [ ] GPU evidence identifies shared draws for each eligible terrain category and reports the scope and reason for exceptions.
- [ ] Compare stereo views through cutouts and overlapping transparent surfaces during motion. Preserve depth, blending, ordering and each eye's occlusion history.
- [ ] When eye-specific ordering prevents sharing, replay only the affected pass if safe; otherwise select full replay before drawing. Do not repeat world updates.
