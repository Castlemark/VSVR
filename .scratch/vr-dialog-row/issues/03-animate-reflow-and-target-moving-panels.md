# 03: Animate reflow and target moving panels

**What to build:** Slide surviving panels into their new slots and keep the Menu Pointer aligned with what the player actually sees.

**Blocked by:** 02: Arrange multiple panels in a centered row.

**Status:** Implemented and integrated (`729005a`, reviewed at `2b41b38`); simulated stereo passed. Overlap hit-testing uses recent pixel coverage and falls back to GUI bounds when no sample is available, so exact same-frame alpha matching is not guaranteed.

- [ ] New panels appear immediately in their target slots. Survivors move from their current visible world poses to their new slots over roughly 150 ms, including when opening a dialog re-anchors the row.
- [ ] A second layout change during motion starts from the visible poses at that moment, without snapping back. Same-frame opens animate once to the final layout.
- [ ] Both eyes and the Menu Pointer use the same animated layout. Hover and a fresh press reach the visible stock control during the slide. When panels cross under the ray, the nearest visible panel wins, without clicking through it or bypassing stock modal priority.
- [ ] Verify intermediate and settled poses, interruption, a turn followed by an open, and pointer targeting at an overlap in simulated stereo. Check that held-gesture cleanup does not create an accidental click or drop.
