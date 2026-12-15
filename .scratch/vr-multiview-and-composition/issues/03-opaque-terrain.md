# 03: Draw opaque terrain once for both eyes

**What to build:** Render one stock opaque terrain path with Multiview while preserving the distinct view around an obstruction from each eye.

**Blocked by:** None (can start immediately)

**Status:** resolved

- [ ] VR requires basic Vulkan Multiview. Renderer-owned geometry and eye-indexed terrain inputs produce one GPU draw across both views for each eligible draw, not two replays. Keep game-specific adaptation outside the renderer.
- [ ] Shared updates advance once. Visible terrain includes candidates from either eye; asymmetric projections and independent occlusion show a one-eye-only surface in the correct eye.
- [ ] Preserve other passes in order. For incompatible eye layouts, select full replay before drawing and report why. Check unequal Recommended Eye Sizes without stretching either image.
- [ ] Demonstrate the draw reduction and composed stereo result independently of Direct Composition.

## Comments

Implementation reviewed and compiled. Runtime acceptance deferred to 08 by agreement. Confirm a replacement-compatible stock pool actually shares draws; alpha-blended pools replay to preserve fragment order.
