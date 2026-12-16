# 02: Choose and save the Primary Hand

**What to build:** Let players use the Menu Pointer alone to select either Primary Hand and keep that choice across restarts and controller changes.

**Blocked by:** 01: Drive the Menu Pointer from shared tracking

**Status:** claimed

Worktree: C:\Users\Marc\Git\vsxr-7207-02

- [ ] Default to left. Changing Primary Hand moves pointing and the selected aim pose, not physical button or stick assignments. Save the choice independently of Controller Layouts.
- [ ] Prefer native Steam Frame for Windows streaming; retain Touch and Simple Controller fallback bindings for both hands. Use select where no trigger exists.
- [ ] While the pointer owns input, the pointing trigger or select always produces one primary UI click, never a duplicate. Preserve supported secondary and scroll controls.
- [ ] Changing hand or profile cancels affected presses and drags. A held control cannot activate the new target until released and pressed again. Tracking loss never switches hands automatically.
- [ ] For deferred bridge verification, switch hands while held, reload preferences and check click delivery on native and fallback profiles. Real binding acceptance requires user headset verification.
