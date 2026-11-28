# 05: Add steady inventory Depth Shelves

**What to build:** Place an inventory grid at a shallow, steady stereo depth distinct from its In-game Dialog Panel.

**Blocked by:** 03 - Bring Control Depth to stock and modded in-game dialogs.

**Status:** implemented in `bd5caf1`; focused stereo acceptance passed at 3504 x 3504 per eye.

- [x] The inventory grid is visibly separate from the panel in both eye views, without changing its layout or lifting the entire grid as the Menu Pointer moves between slots.
- [x] Eligible child controls move relative to the Depth Shelf, while ordinary layout groups are not promoted to shelves.
- [x] An existing inventory transfer scenario exercises stock input with the shelf enabled and confirms that the transfer completes without an unintended drop.

Evidence: [Inventory Shelf harness result](../../../../VulkanStoryVR-ui-depth-integration/artifacts/inventory-shelf-20261126-203405/dialog-workspace-result.json).
