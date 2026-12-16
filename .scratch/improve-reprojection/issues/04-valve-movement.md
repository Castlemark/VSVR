# 04: Report player movement to Valve

**What to build:** Keep the world stable during locomotion and turns without applying tracked head movement twice or extrapolating a teleport.

**Blocked by:** 03

**Status:** claimed

Worktree: C:\Users\Marc\Git\VSVR-reproject-04

- [ ] With valid depth and XR_VALVE_app_space_delta_pose, capture exactly one xrSetAppSpaceDeltaPoseVALVE call per eligible frame between xrWaitFrame and xrEndFrame, using the first projection layer's space and the frame's display time.
- [ ] Verify inverse(previous) times current app space for combined translation and rotation, smooth turns and snap turns. Head-only movement contributes identity.
- [ ] Use identity on first use, missing history and teleports. Rebase after discontinuities and session resets; verify the next movement is not stale.
- [ ] Empty or discarded projections issue no layer-specific call. Missing Valve support leaves valid depth intact.
