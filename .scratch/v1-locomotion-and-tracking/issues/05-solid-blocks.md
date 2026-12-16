# 05: Prevent seeing through solid blocks

**What to build:** Let players peek through real openings without seeing through walls, doors or chiseled partitions. See [world collision references](../references.md#world-collision-and-visibility).

**Blocked by:** [02: Lean and follow ground elevation](02-lean-and-elevation.md)

Status: claimed
Worktree: C:\Users\Marc\Git\vs-loco05

- [ ] Check the head and estimated torso separately against actual solid block shapes. Torso overlap alone does not obscure the view. Leaning over a low wall remains possible.
- [ ] Fade to black on head penetration, including crossing a thin barrier between samples. Remain black on the far side until withdrawal or clearance, including when the door opens.
- [ ] Do not push the player back, alter stock movement physics or change incoming hit detection.
