# 03: Give hotbar items stationary 3D depth

**What to build:** Show occupied hotbar slots as stationary 3D items, with the look of inventory Depth Shelves where practical. Unsupported items retain their stock icons rather than appearing absent.

**Blocked by:** 01: Show the stock hotbar in a torso-anchored stereo HUD.

**Status:** resolved

**Worktree:** `C:\Users\Marc\Git\VulkanStoryVR-hotbar-03`

- [x] Supported items show stereo depth relative to the slot face and remain stationary within the slot, with no rotation, hover or press animation.
- [x] An unsupported item falls back to its stock icon in that slot without disabling 3D items in other slots.
- [x] Counts and active-slot markers stay legible in both the 3D and fallback cases.
- [x] Verify both cases in the final composed images from both simulated eyes. Depth evidence distinguishes correct stereo meshes from flat icons or duplicated-eye output.

## Result

Landed as `fc92d12`. Both eyes passed the stationarity, stock icon fallback, count, selection, and meter regression checks on the verified Windows package. Simulated disparity was 544 px for the mesh, 540 px for the slot face, and 534 px for the fallback. Receipts are in the main checkout under `artifacts/hotbar-ticket-03-merge`. Physical headset acceptance remains in ticket 05.
