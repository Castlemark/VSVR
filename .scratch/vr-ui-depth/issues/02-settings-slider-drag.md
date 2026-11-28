# 02: Tilt a settings slider through a drag

**What to build:** Make a stock settings slider in the Pause Panel lift and tilt as the player drags it, without changing how its value is set.

**Blocked by:** 01 - Lift and depress a Menu Panel button.

**Status:** implemented; focused simulated stereo acceptance passed at 3504 x 3504 per eye.

- [x] Hover lifts the track and thumb together. Press starts level, movement tilts in the drag direction, reversal reverses the tilt, and a stationary hold eases back toward level without ending the drag.
- [x] A held slider stays engaged outside its hit area. Stock release or cancellation ends the animation without an extra input event, value change, or stale state.
- [x] The simulated stereo harness drives stock input and verifies both the rendered motion and the resulting slider value. The Menu Pointer marker and hit area stay fixed.

Evidence: [Pause slider harness result](../../../../VulkanStoryVR-ui-depth-integration/artifacts/world-depth-all-20261126-203917/dialog-workspace-result.json).
