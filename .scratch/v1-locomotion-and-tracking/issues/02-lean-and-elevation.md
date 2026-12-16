# 02: Lean and follow ground elevation

**What to build:** Let a standing player look around a corner without moving their feet and retain their physical posture on stairs. See [head pivot and Lean Distance references](../references.md#physical-movement-and-leaning).

**Blocked by:** None (can start immediately)

Status: claimed
Worktree: C:\Users\Marc\Git\vs-loco02

- [ ] Use the shared OpenXR pose to track the viewpoint directly. Estimate the head pivot separately so looking down does not turn into a step.
- [ ] Provide a temporary VR Lean Distance slider from 0 to 40 cm in 1 cm steps, initially 20 cm. Retain it until headset tuning establishes a fixed value.
- [ ] At the default, holding a 10 cm lean for 10 seconds causes no travel. While planted, only displacement beyond the allowance moves the body, subject to stock collision. At zero the body follows immediately.
- [ ] Stepping onto or down from stairs and blocks changes elevation once while preserving standing or crouched head height relative to the ground.
