# 04: Verify the complete Dialog Workspace on Steam Frame

**What to build:** Verify the generic dialog path end to end on Steam Frame without installing a mod or adding per-dialog integrations.

**Blocked by:** 03: Secondary-click and scroll with the Menu Pointer.

**Status:** Steam Frame acceptance blocked; normal-profile simulated stereo harness passed. Both `cb9d50f` and the backed-up pre-workspace runtime hit the same SteamVR lock-order assertion. The candidate was restored and hash verified after the comparison.

- [x] With separate approval for deployment or launch, use the normal Vintage Story installation and existing profile. Build `cb9d50f` was backed up and deployed, and native OpenXR initialized at the main menu.
- [ ] In Pause and nested settings, check both-eye clarity, Menu Pointer alignment, and applicable physical keyboard shortcuts and text entry. Confirm that turning the head, opening another dialog, and resizing the desktop don't unexpectedly shift or scale the workspace.
- [ ] With Inventory and a chest open, check item transfers, overlap and modal order, a stock secondary-click action, and deliberate outside presses versus interrupted gestures. Return from the SteamVR dashboard with the trigger held and verify that no action occurs until a fresh press.
- [ ] In Map, check thumbstick zoom or scroll under the ray and confirm that unrelated controls are unaffected.
- [ ] Check that the front-end Menu Panel, passive HUD, and ordinary gameplay still work. No mod compatibility run or desktop mouse compatibility guarantee is required.
