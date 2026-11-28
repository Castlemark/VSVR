# 06: Animate switches, scrollbars, and remaining stock control types

**What to build:** Extend shared hover lift and control-specific Activation Motion to the remaining eligible stock widgets, including when mods use them.

**Blocked by:** 02 - Tilt a settings slider through a drag; 03 - Bring Control Depth to stock and modded in-game dialogs; 04 - Animate dropdowns with their lists attached.

**Status:** implemented; focused simulated stereo acceptance passed at 3504 x 3504 per eye on `565ea9c`.

- [x] A switch moves toward its resulting state rather than acting like a momentary button. A scrollbar responds along its drag axis while stock scrolling and release behavior remain unchanged.
- [x] Check the remaining stock control types against the shared behavior: each identifiable, enabled control that can be safely separated lifts on hover and has activation feedback appropriate to its type.
- [x] Record any controls left flat and why safe separation was not possible. Verify representative switch, scrollbar, and remaining-control interactions using the simulated stereo harness, without menu-specific patches.

Evidence: [Stock control motion and dialog dropdown harness result](../../../../VulkanStoryVR-ui-depth-integration/artifacts/review-depth-world-20261126-210017/dialog-workspace-result.json).
