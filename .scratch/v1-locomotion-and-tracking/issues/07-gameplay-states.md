# 07: Handle swimming, climbing and dialogs

**What to build:** Keep Room-scale Movement available where the player can travel freely without pulling them off a ladder. See [gameplay state decisions](../references.md#travel-in-different-gameplay-states).

**Blocked by:** [03: Walk naturally alongside joystick travel](03-room-scale-walking.md)

Status: claimed
Worktree: C:\Users\Marc\Git\vs-loco07

- [ ] Physical steps still move the player while swimming alongside stock swimming controls.
- [ ] While climbing, allow looking and leaning but use only stock controls for travel. On exit, resume from the current stance without replaying steps taken while climbing.
- [ ] Opening inventory or another active-world dialog preserves physical travel. The dialog retains ownership of captured controls and a paused world stays paused.
