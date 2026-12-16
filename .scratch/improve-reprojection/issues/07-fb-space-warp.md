# 07: Support FB space warp

**What to build:** Allow a connected PC runtime with usable XR_FB_space_warp to receive motion-assisted frames when the preferred EXT path is unavailable or unusable.

**Blocked by:** 04

**Status:** claimed

Worktree: C:\Users\Marc\Git\VSVR-reproject-07

- [ ] Capture FB submissions on an FB-only runtime fixture with matching depth and distinct motion from each eye's valid Eye Temporal State.
- [ ] Verify movement through FB alone for locomotion, turns, head-only motion and teleports. Never send a duplicate Valve delta.
- [ ] Test selection with both paths marked usable: FB must yield to EXT. Exercise FB when EXT is unusable and verify safe fallback to Valve with depth, depth alone or color alone when neither path can supply valid inputs.
