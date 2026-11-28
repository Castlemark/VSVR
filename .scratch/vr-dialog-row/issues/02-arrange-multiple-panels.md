# 02: Arrange multiple panels in a centered row

**What to build:** Keep several open dialogs side by side in a predictable order. Opening a dialog brings the Dialog Row into the player's current horizontal viewing direction; closing or resizing a panel rearranges the row in place.

**Blocked by:** 01: Center a single In-game Dialog Panel.

**Status:** Implemented and integrated (`0d29783`); simulated stereo passed.

- [ ] Align vertical midpoints and leave a 5 cm edge-to-edge gap at the shared physical scale. Center the middle panel for odd counts and the midpoint of the middle gap for even counts, including with unequal panel widths.
- [ ] Put the newest panel in the middle slot or immediately left of the middle gap, preserving survivors' relative order. Opening A, B, C, then D yields `[A]`, `[B, A]`, `[B, C, A]`, then `[B, D, C, A]`.
- [ ] Batch same-frame opens in stock opening order into one visible layout. An open re-anchors the row; closing or resizing preserves the anchor. A page or composer change preserves the dialog's slot.
- [ ] Wide rows stay full-size without wrapping or hiding panels; players can turn their head to reach the ends.
- [ ] Stock Inventory and chest item transfers still work. A reflow during a held gesture requires a fresh press without creating a click or an outside drop; an item already on the cursor stays there.
- [ ] Verify settled layout and pointer behavior for one through four panels of different sizes in the simulated stereo harness.
