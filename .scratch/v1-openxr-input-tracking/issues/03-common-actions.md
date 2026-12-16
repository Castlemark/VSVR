# 03: Report common stock actions

**What to build:** Make common controller actions available alongside tracking, even with no panel open. Jump reports input transitions without moving the player.

**Blocked by:** 01: Drive the Menu Pointer from shared tracking

**Status:** claimed

Worktree: C:\Users\Marc\Git\vsxr-7207-03

- [ ] Check supported physical controls on native Steam Frame, Touch and Simple Controller. Keep stock action meanings in the game layer, not the renderer or providers.
- [ ] Where available, map left stick to movement, right stick to turning, right and left triggers to primary and secondary world actions respectively, and available face buttons to jump, sneak, sprint and inventory in that order.
- [ ] The game input bridge reports analog values and distinct pressed, held, released and cancelled states. Unsupported inputs stay unbound; losing a source cancels affected actions without replaying held presses on recovery.
- [ ] Pointer-owned clicks do not also report a world activation. Keyboard, mouse, SDL gamepad and tracked input remain available together.
- [ ] For deferred bridge verification, compare held and released Jump, continuous stick values and interrupted input with and without a panel. No locomotion or world action executes.
