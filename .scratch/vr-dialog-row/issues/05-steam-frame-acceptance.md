# 05: Verify the complete Dialog Row on Steam Frame

**What to build:** Verify the combined row, modal, animation, and input behavior in simulated stereo and with a physical Steam Frame.

**Blocked by:** 03: Animate reflow and target moving panels; 04: Show blocking modals alone and restore the row.

**Status:** Awaiting physical Steam Frame test; not deployed.

- [x] Pass the existing Dialog Workspace harness at 3504 x 3504 per eye using the normal installation and profile and the designated disposable save. Cover settled and moving placement, pointer targeting, modal restoration, Inventory/chest transfers, Map zoom, and Save & Leave. All 44 checks passed at `2b41b38`.
- [ ] With separate approval for deployment or launch, verify on Steam Frame that one panel opens ahead, unequal panels form a readable row, and turning before another open recenters it with a comfortable slide. Turn toward panels outside the initial view to confirm they remain readable and reachable.
- [ ] Verify physical pointer alignment, Pause and Settings behavior, item transfers, secondary click, and thumbstick scroll. Interrupt a held gesture with a layout change or dashboard focus loss and confirm no click or drop until a fresh press.
- [ ] Verify that the front-end Menu Panel, passive HUD, and stock non-VR behavior are unchanged. No OpenXR desktop mirror acceptance check.
- [ ] Once the Dialog Row ships, update the post-V1 Dialog Workspace description in the VR V1 spec to replace the first-open-only anchoring rule.
