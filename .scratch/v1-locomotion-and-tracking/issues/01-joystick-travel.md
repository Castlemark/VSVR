# 01: Move with the joystick, jump and sprint

**What to build:** Walk, jump and sprint through the existing Controller Layout. Choose whether stick travel follows the movement controller or the player's body. See [facing references](../references.md#facing-turning-and-crouch).

**Blocked by:** None (can start immediately)

Status: claimed
Worktree: C:\Users\Marc\Git\vs-loco01

- [ ] Remapped movement, jump and sprint reach stock controls through the game input bridge. Respect input ownership and cancellation. Keep locomotion state and physics outside the renderer.
- [ ] Controller Facing defaults to the horizontal direction of the controller supplying movement, regardless of Primary Hand. Switching to Player Facing follows physical body turns without steering on a brief sideways glance.
- [ ] A vertical or untracked movement controller retains its last reliable heading while stick input is valid. Without a previous heading, use Player Facing. Losing stick input stops stick travel.
- [ ] Jump requires a button action. A physical hop alone never triggers a game jump.
