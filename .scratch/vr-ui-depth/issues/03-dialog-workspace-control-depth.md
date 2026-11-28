# 03: Bring Control Depth to stock and modded in-game dialogs

**What to build:** Make the same stock control behave the same way in stock and modded In-game Dialog Panels, without requiring the mod to register its dialog.

**Blocked by:** 01 - Lift and depress a Menu Panel button.

**Status:** implemented; focused simulated stereo acceptance passed at 3504 x 3504 per eye.

Evidence: [Dialog-only harness result](../../../../VulkanStoryVR-ui-depth-integration/artifacts/dialog-depth-only-20261126-202318/dialog-workspace-result.json).

- [ ] A stock button in a stock dialog and a stock button in a mod dialog lift and depress through the same shared path in simulated stereo, each preserving its stock action.
- [ ] Covered, disabled, and scrolled-off controls do not lift through modals or outside their clipping bounds. Closing or replacing a dialog during a gesture leaves no stale lifted control or extra activation.
- [ ] An inseparable custom-drawn control stays flat and usable without duplicated or missing pixels. The passive HUD and loading screens are unchanged.
