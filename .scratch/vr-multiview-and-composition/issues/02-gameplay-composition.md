# 02: Direct Composition for gameplay

**What to build:** Finish the world and its overlays directly in the headset images, independently of how the scene was drawn.

**Blocked by:** 01

**Status:** ready-for-agent

- [ ] Gameplay, pause and transitions to and from menus produce upright, correctly paired eyes with unchanged sRGB SDR color and gaze alignment.
- [ ] The Gameplay HUD, Pause Panel and In-game Dialog Panels retain depth, transparency and pointer alignment.
- [ ] GPU evidence shows final writes to the acquired images even during per-eye replay. Remove the old finished-image flip and copy from all XR scenes, retaining necessary intermediate effects.
- [ ] A failed eye withholds the pair. Desktop presentation remains unchanged.
