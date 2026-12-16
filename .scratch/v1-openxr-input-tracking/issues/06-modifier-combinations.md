# 06: Bind modifier combinations

**What to build:** Let players use a button alone and with a held modifier for different actions, without triggering both.

**Blocked by:** 04: Edit and recall Controller Layouts

**Status:** claimed

Worktree: C:\Users\Marc\Git\vsxr-7207-06

- [ ] The Menu Pointer can assign, replace and clear modifier combinations for compatible actions. Combinations persist in the selected Controller Layout and use the same conflict confirmation as plain bindings.
- [ ] A held modifier plus button takes precedence over the plain binding. Releasing the modifier first never fires the plain action; a fresh unmodified button press still works.
- [ ] Either release order leaves no stuck action. Loss of an affected input cancels the combination without a phantom press on recovery. The reserved pointing-hand UI click remains available exactly once.
- [ ] For deferred bridge verification, replay plain and modified presses, both release orders and interruption while held after reloading a saved combination.
