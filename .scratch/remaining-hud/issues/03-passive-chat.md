# 03: Show passive chat on the left

**What to build:** Present stock passive chat on a character-anchored VR surface to the left of the central aim area, without a gaze gesture.

**Blocked by:** None (can start immediately).

**Status:** resolved

**Worktree:** `C:\Users\Marc\Git\VulkanStoryVR-remaining-hud-03`

- [ ] Passive chat retains stock channels, message history, updates, and visibility. A head-only turn does not move the panel with the headset; character turns carry it.
- [ ] The panel uses existing VR thickness, protrusion, and recession settings without adding sliders or pointer targets.
- [ ] Focused chat replaces the passive panel and remains in the Dialog Workspace. Passive chat stays eligible behind unrelated dialogs but never appears during Pause, nested settings, loading, or the front end.
- [ ] Verify stock chat and focus transitions, shared panel depth, and dialog layering in both final composed eyes. A Menu Pointer gesture over overlapping HUD still reaches the foreground dialog. Desktop and existing hotbar and survival behavior stay unchanged.
