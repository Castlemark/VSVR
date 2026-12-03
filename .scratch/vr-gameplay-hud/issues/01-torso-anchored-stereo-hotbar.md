# 01: Show the stock hotbar in a torso-anchored stereo HUD

**What to build:** During gameplay, show the stock hotbar as the first part of the display-only Gameplay HUD. Use a compact, level layout starting about 1 metre away and 20 degrees below character forward. Stock icons, counts and selection make it usable before item depth is added.

**Blocked by:** None (can start immediately).

**Status:** resolved

**Worktree:** `C:\Users\Marc\Git\VulkanStoryVR-hotbar-01`

- [x] Show the stock hotbar contents, stack counts and active slot in both eyes. Changes made through existing controls appear without adding new HUD input.
- [x] The HUD follows character facing, not head-only rotation or animated torso sway. A downward glance can bring it into view without changing its anchor.
- [x] Composite each eye's HUD viewport over the world without world-depth occlusion; a nearby wall cannot hide the hotbar.
- [x] Preserve the stock desktop HUD layout and input behavior.
- [x] Verify state updates, head-only versus character turns, and the wall case in final composed stereo output using the existing simulated OpenXR harness.

## Result

Landed as `bdde565`. The merged source matched the full Windows package tested by the simulated OpenXR harness (9/9 checks). Receipt in the main checkout: `artifacts/hotbar-ticket-01-merge/hotbar-ticket-01-retry/dialog-workspace-result.json`. Physical headset acceptance remains in ticket 05.
