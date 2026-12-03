# 03: Give hotbar items stationary 3D depth

**What to build:** Show occupied hotbar slots as stationary 3D items, with the look of inventory Depth Shelves where practical. Unsupported items retain their stock icons rather than appearing absent.

**Blocked by:** 01: Show the stock hotbar in a torso-anchored stereo HUD.

**Status:** claimed

**Worktree:** `C:\Users\Marc\Git\VulkanStoryVR-hotbar-03`

- [ ] Supported items show stereo depth relative to the slot face and remain stationary within the slot, with no rotation, hover or press animation.
- [ ] An unsupported item falls back to its stock icon in that slot without disabling 3D items in other slots.
- [ ] Counts and active-slot markers stay legible in both the 3D and fallback cases.
- [ ] Verify both cases in the final composed images from both simulated eyes. Depth evidence distinguishes correct stereo meshes from flat icons or duplicated-eye output.
