# 01: Show the stereo gameplay crosshair

**What to build:** Show the stock crosshair in the headset at the point the player is actually aiming at, without changing targeting or controls.

**Blocked by:** None (can start immediately).

**Status:** resolved

**Worktree:** `C:\Users\Marc\Git\VulkanStoryVR-remaining-hud-01`

- [ ] The crosshair projects at the stock block or entity hit in both eyes, independent of headset center and the Menu Pointer. A miss uses a finite far point on the stock aim ray and does not imply a hit.
- [ ] Near and off-screen hits clip naturally without recentering or changing depth.
- [ ] Respect stock crosshair visibility. Hide it when a dialog takes over aiming even if mouse capture is unchanged, and during Pause, nested settings, loading, and the front end.
- [ ] Verify near, far, miss, clipping, head-only turns, and dialog takeover in final composed eye images that distinguish correct stereo from duplicated eyes. Preserve desktop crosshair behavior.
