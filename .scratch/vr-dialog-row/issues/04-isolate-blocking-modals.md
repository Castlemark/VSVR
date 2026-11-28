# 04: Show blocking modals alone and restore the row

**What to build:** Give a blocking modal the view to itself. When it closes, return the other panels to the row where the player left them.

**Blocked by:** 02: Arrange multiple panels in a centered row.

**Status:** Implemented and integrated (`6695531`, reviewed at `2b41b38`); simulated stereo passed.

- [ ] Opening Pause over Inventory and a chest shows only the centered active modal. The hidden panels cannot receive Menu Pointer input, and stock modal priority and keyboard handling still work.
- [ ] Opening Settings from Pause replaces the contents of the same slot instead of adding a panel or taking a new anchor.
- [ ] Dismissing the modal restores the underlying row's relative order and pre-modal anchor, even if the player turned while the modal was open. A held press cannot click through to the restored row.
- [ ] Verify isolation, page replacement, and restoration in simulated stereo. Preserve the stock Save & Leave regression check.
