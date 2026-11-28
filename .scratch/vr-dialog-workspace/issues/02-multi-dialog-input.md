# 02: Use and drag between open dialogs

**What to build:** Use Inventory and a chest together in the Dialog Workspace. The Menu Pointer follows stock GUI input rules, including when moving items between dialogs or clicking outside them.

**Blocked by:** 01: Open standard dialogs automatically in the Dialog Workspace.

**Status:** implemented; passed the stock chest-to-inventory round trip in the normal-profile stereo harness.

- [ ] Inventory and a chest remain visible and usable together without moving the workspace or requiring either dialog to be registered individually.
- [ ] Stock modal rules block underlying controls. Where non-modal dialogs overlap, the topmost eligible control receives input, and padding only blocks input where the stock GUI would block it.
- [ ] Left-trigger press, hold, movement, and release support a stock item transfer between dialogs. Item ownership and drop decisions stay with the game.
- [ ] A deliberate outside press goes through the stock drop path when eligible. Losing tracking or focus, closing a dialog, and releasing the trigger do not synthesize an outside press. Interrupted gestures receive applicable stock cleanup and require a fresh press.
- [ ] Focused tests cover modal and overlapping targets, cross-dialog gestures, and deliberate outside presses versus interruption.
