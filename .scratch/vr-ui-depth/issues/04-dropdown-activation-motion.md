# 04: Animate dropdowns with their lists attached

**What to build:** Make a stock dropdown lift on hover and tilt open without its list visually detaching or its selection behavior changing.

**Blocked by:** 01 - Lift and depress a Menu Panel button.

**Status:** implemented; focused simulated stereo acceptance passed at 3504 x 3504 per eye.

- [x] The closed face lifts as one unit. Opening gives it a slight tilt with the list attached in both eye views.
- [ ] Existing popup stacking and clipping rules still apply. Disabled options remain unavailable, and selection, dismissal, and reopening work as before.
- [x] The simulated stereo harness opens the dropdown, selects an option through stock input, and checks that the visible list and resulting value follow the same gesture.

Evidence: [Dropdown harness result](../../../../VulkanStoryVR-ui-depth-integration/artifacts/front-depth-20261126-203853645/menu-control-depth-result.json). The focused run covers stock selection, reopening and dismissal, not every clipping and disabled-option variant.
