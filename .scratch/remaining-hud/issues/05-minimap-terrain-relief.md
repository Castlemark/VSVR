# 05: Reuse full-map terrain relief in the minimap

**What to build:** Give the headset minimap the same world-anchored stereo terrain relief and Map Height setting as the full map, while keeping it passive and gaze-revealed.

**Blocked by:** [04: Show the gaze-revealed minimap on the right](04-gaze-revealed-minimap.md).

**Status:** claimed

**Worktree:** `C:\Users\Marc\Git\VulkanStoryVR-remaining-hud-05`

- [ ] Minimap terrain shows elevation in both eyes, aligned to the stock map content and orientation as the player moves. Map Height changes the terrain relief independently of panel depth.
- [ ] Tiles without elevation data remain visible and flat. Full-map terrain rendering and interaction stay unchanged.
- [ ] Verify relief disparity, response to Map Height, and a flat tile fallback in the final composed eye images with checks that reject duplicated-eye output.
