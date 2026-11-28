# 01: Lift and depress a Menu Panel button

**What to build:** Add an opt-in VR UI depth feature and demonstrate it on a stock button on the front-end Menu Panel. Use a shared path that can also serve Pause and the Dialog Workspace.

**Blocked by:** None (can start immediately).

**Status:** Implemented and integrated (`ed1fa4e`, `cbc1456`); stock button scenario passed in simulated stereo at 3504 × 3504 per eye. Physical acceptance is tracked in ticket 07.

- [ ] With depth enabled, the button face and label lift together on Menu Pointer hover and depress on press. The simulated stereo harness shows real depth relative to the Menu Panel in both eye views, not just a size change.
- [ ] The hit area and pointer marker stay put, the stock action fires exactly once, and leaving or canceling the gesture clears the visual state.
- [ ] Disabled buttons stay put. With depth off, the existing capture and input behavior are unchanged. The feature starts off, and keyboard and mouse do not trigger the new motion.
- [ ] No menu-specific patch is needed to identify the button or dispatch its action.
