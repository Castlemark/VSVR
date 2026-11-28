# 03: Secondary-click and scroll with the Menu Pointer

**What to build:** Use the left bumper above the trigger for stock secondary-click actions and the left thumbstick to scroll or zoom the eligible control under the ray.

**Blocked by:** 02: Use and drag between open dialogs.

**Status:** implemented; focused input tests and simulated Map scroll passed. Physical bindings remain part of ticket 04.

- [ ] Verify the actual left bumper binding on SteamVR. Availability can be investigated early; do not silently substitute a face button.
- [ ] A left bumper press and release perform a stock secondary-click action and obey the same focus and modal rules as the primary pointer. Existing gameplay bindings remain unchanged.
- [ ] Vertical thumbstick input reaches only the eligible control under the ray. Demonstrate Map zoom without scrolling a dialog behind it or unrelated gameplay.
- [ ] Focused tests verify secondary click and scroll routing, including blocked targets and inactive workspace frames.
