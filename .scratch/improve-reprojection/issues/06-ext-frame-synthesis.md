# 06: Use EXT frame synthesis

**What to build:** Let compatible PC runtimes use each eye's motion vectors and player movement through the preferred XR_EXT_frame_synthesis path.

**Blocked by:** 04

**Status:** claimed

Worktree: C:\Users\Marc\Git\VSVR-reproject-06

- [ ] Capture outgoing EXT submissions with distinct per-eye motion from valid Eye Temporal State and matching depth. Verify EXT selection when the runtime advertises both vector extensions and EXT is usable.
- [ ] Verify locomotion, turns, head-only motion and teleports follow the movement contract through EXT with no separate Valve call.
- [ ] Test missing EXT support, unusable motion history and recovery. Without another usable vector path, retain valid depth with Valve movement where available, then depth alone or color alone. Never submit stale vectors.
