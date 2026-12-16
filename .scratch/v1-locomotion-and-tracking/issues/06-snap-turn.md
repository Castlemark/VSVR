# 06: Snap turn around the head

**What to build:** Turn in limited space with one short, visible rotation per remapped stick push. See [turning and room origin references](../references.md#facing-turning-and-crouch).

**Blocked by:** [02: Lean and follow ground elevation](02-lean-and-elevation.md)

Status: claimed
Worktree: C:\Users\Marc\Git\vs-loco06

- [ ] Each left or right deflection interpolates a 45-degree turn over 100 ms. Holding does not repeat. Centering allows the next turn. No continuous smooth-turn mode.
- [ ] In open space the view rotates around the current head without sideways displacement, even when leaning away from the tracking origin. Physical turning remains available.
- [ ] Apply normal collision and ledge physics to body travel. A blocked body can shift the viewpoint during a turn; a turn near an edge can cause a fall.
