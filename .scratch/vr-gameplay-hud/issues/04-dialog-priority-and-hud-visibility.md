# 04: Preserve HUD visibility and dialog priority

**What to build:** Keep the Gameplay HUD usable beside Inventory and chests without competing with the Dialog Workspace for space or input. Hide it on screens where gameplay status does not belong.

**Blocked by:** 01: Show the stock hotbar in a torso-anchored stereo HUD.

**Status:** resolved

**Worktree:** `C:\Users\Marc\Git\VulkanStoryVR-hotbar-04`

- [x] Exactly one HUD remains visible beside Inventory and chests when stock visibility allows it.
- [x] Each eye draws the world, then the HUD, then dialogs. An overlapping dialog takes visual priority without moving the HUD; the Menu Pointer never targets HUD slots.
- [x] Pause, nested settings, loading and the front end show no Gameplay HUD. Returning to gameplay uses current stock visibility, not stale state.
- [x] Verify visibility and overlaps in the actual composed stereo output and check that a pointer gesture over an overlap reaches the intended dialog. Preserve the existing Menu Panel, Dialog Workspace and desktop interactions.

## Result

Landed as `9759f33`. The verified package passed all four simulated stereo scenarios. Inventory and the chest retained the HUD; Pause, Settings, loading and the main menu hid it. The dialog occluded the HUD in both eyes and the intended pointer click fired once. Receipts are in the main checkout under `artifacts/hotbar-ticket-04-merge`.
