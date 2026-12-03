# 02: Show survival meters with shallow stereo relief

**What to build:** Add health, satiety and other meters attached to the stock hotbar to the Gameplay HUD so the player can check survival status without opening a dialog.

**Blocked by:** 01: Show the stock hotbar in a torso-anchored stereo HUD.

**Status:** resolved

**Worktree:** `C:\Users\Marc\Git\VulkanStoryVR-hotbar-02`

- [x] Meters follow stock values and visibility; changing a stock value updates the corresponding meter.
- [x] Meters sit in shallow stereo relief relative to the HUD surface without obscuring their readings or the hotbar.
- [x] The final composed images from both simulated eyes show live stock updates and meter depth distinguishable from flat or duplicated-eye output.

## Result

Landed as `037ad172`. The verified Windows package showed health and satiety updates and oxygen visibility in both eyes, with 540 px of meter disparity versus 534 px at the hotbar surface. Receipts are in the main checkout under `artifacts/hotbar-ticket-02-merge`. Physical headset acceptance remains in ticket 05.
