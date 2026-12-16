# 05: Make every stock action assignable

**What to build:** Let players find, bind and receive input for every stock single-player command, not just the common defaults or SDL gamepad subset.

**Blocked by:** 04: Edit and recall Controller Layouts

**Status:** claimed

Worktree: C:\Users\Marc\Git\vsxr-7207-05

- [ ] Reconcile the editor with the supported game's stock controls and hotkeys plus non-hotkey pointer, navigation and continuous commands. Cover movement, turning, jump, sprint, sneak, world actions, hotbar, inventory, menus, dialogs and editing.
- [ ] Include visibly unbound commands. Exclude mod-only actions, individual widgets and typed characters. Distinguish missing controls from intentionally cleared bindings.
- [ ] Every command accepts compatible bindings, persists per Controller Layout and reports appropriate transitions or analog values alongside tracking. Preserve reserved UI click and conflict handling.
- [ ] For deferred bridge verification, compare the listed commands with the stock inventory and exercise saved bindings for a non-default hotkey, a non-hotkey command and a continuous action. Do not implement downstream gameplay or new UI workflows.
